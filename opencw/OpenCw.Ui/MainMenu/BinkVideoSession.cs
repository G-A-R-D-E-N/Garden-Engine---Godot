using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using OpenCommonwealth.Services.Ui.Records;
using Bink2DecoderInfo = global::Radicle.Interop.Bink2DecoderInfo;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public readonly record struct BinkVideoInfo(
    uint Width,
    uint Height,
    uint FrameCount,
    uint CurrentFrame,
    uint FpsNum,
    uint FpsDen,
    bool HasAlpha,
    uint AudioTrackCount,
    int ActiveAudioTrack,
    uint AudioSampleRate,
    ushort AudioChannels,
    ushort AudioBitsPerSample,
    uint AudioMaxPacketSize)
{
    public double FramesPerSecond => FpsDen > 0 ? (double)FpsNum / FpsDen : 0d;

    public int RgbaFrameByteCount => checked((int)Width * (int)Height * 4);
}

public interface IBinkVideoSession : IDisposable
{
    BinkVideoInfo GetInfo();

    bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten);

    void SeekFrame(uint frameIndex);
}

public interface IBinkVideoDecoderFactory
{
    bool IsRuntimeAvailable(string? libraryPath = null);

    IBinkVideoSession OpenFile(string path, string? libraryPath = null, int audioTrackIndex = 0);
}

public sealed class RadicleBinkVideoDecoderFactory : IBinkVideoDecoderFactory
{
    public bool IsRuntimeAvailable(string? libraryPath = null) => BinkGateway.RuntimeAvailable();

    public IBinkVideoSession OpenFile(string path, string? libraryPath = null, int audioTrackIndex = 0)
    {
        if (!string.IsNullOrWhiteSpace(libraryPath) && File.Exists(libraryPath))
        {
            try
            {
                return new PrefetchingBinkVideoSession(new Session(BinkGateway.OpenFileExternal(path, libraryPath, audioTrackIndex)));
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
                or BadImageFormatException or global::Radicle.Interop.RadicleException)
            {
                System.Diagnostics.Trace.TraceWarning($"[Bink] external Bink2 runtime open failed ({ex.Message}); falling back to native decoder.");
            }
        }
        return new PrefetchingBinkVideoSession(new Session(BinkGateway.OpenFileNative(path, audioTrackIndex)));
    }

    public IBinkVideoSession OpenMemory(ReadOnlySpan<byte> bytes, int audioTrackIndex = 0) =>
        new PrefetchingBinkVideoSession(new Session(BinkGateway.OpenMemoryNative(bytes.ToArray(), audioTrackIndex)));

    public static BinkVideoInfo ToVideoInfo(Bink2DecoderInfo info) => new(
        info.Width,
        info.Height,
        info.FrameCount,
        info.CurrentFrame,
        info.FpsNum,
        info.FpsDen,
        info.HasAlpha,
        info.AudioTrackCount,
        info.ActiveAudioTrack,
        info.AudioSampleRate,
        info.AudioChannels,
        info.AudioBitsPerSample,
        info.AudioMaxPacketSize);

    private sealed class Session(global::Radicle.Interop.Bink2Decoder decoder) : IBinkVideoSession
    {
        public BinkVideoInfo GetInfo() => ToVideoInfo(BinkGateway.Info(decoder));

        public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten) =>
            decoder.DecodeNextFrame(rgbaBuffer, pcmBuffer, out pcmBytesWritten);

        public void SeekFrame(uint frameIndex) => decoder.SeekFrame(frameIndex);

        public void Dispose() => decoder.Dispose();
    }
}

public sealed class PrefetchingBinkVideoSession : IBinkVideoSession
{
    public const int DefaultDepth = 3;

    private sealed class Slot(int rgbaBytes, int pcmBytes)
    {
        public readonly byte[] Rgba = new byte[rgbaBytes];
        public readonly byte[] Pcm = new byte[pcmBytes];
        public int PcmBytes;
        public bool HasFrame;
        public ExceptionDispatchInfo? Error;
    }

    private readonly IBinkVideoSession _inner;
    private readonly object _innerGate = new();
    private readonly Slot[] _slots;
    private BlockingCollection<Slot> _free = new();
    private BlockingCollection<Slot> _ready = new();
    private CancellationTokenSource? _cts;
    private Thread? _worker;
    private Slot? _end;
    private bool _disposed;

    public PrefetchingBinkVideoSession(IBinkVideoSession inner, int depth = DefaultDepth)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        try
        {
            var info = inner.GetInfo();
            var pcmBytes = checked((int)info.AudioMaxPacketSize);
            _slots = Enumerable.Range(0, Math.Max(1, depth))
                .Select(_ => new Slot(info.RgbaFrameByteCount, pcmBytes))
                .ToArray();
        }
        catch
        {
            inner.Dispose();
            throw;
        }

        StartWorker();
    }

    public BinkVideoInfo GetInfo()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_innerGate)
            return _inner.GetInfo();
    }

    public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = _end ?? _ready.Take();
        if (!slot.HasFrame)
        {
            _end = slot;
            pcmBytesWritten = 0;
            slot.Error?.Throw();
            return false;
        }

        pcmBytesWritten = 0;
        try
        {
            slot.Rgba.CopyTo(rgbaBuffer);
            pcmBytesWritten = Math.Min(slot.PcmBytes, pcmBuffer.Length);
            slot.Pcm.AsSpan(0, pcmBytesWritten).CopyTo(pcmBuffer);
        }
        finally
        {
            _free.Add(slot);
        }
        return true;
    }

    public void SeekFrame(uint frameIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        StopWorker();
        try
        {
            _inner.SeekFrame(frameIndex);
        }
        finally
        {
            StartWorker();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWorker();
        _inner.Dispose();
    }

    private void StartWorker()
    {
        _free = new BlockingCollection<Slot>(new ConcurrentQueue<Slot>(_slots));
        _ready = new BlockingCollection<Slot>();
        _end = null;
        var cts = _cts = new CancellationTokenSource();
        _worker = new Thread(() => Run(cts.Token)) { IsBackground = true, Name = "Bink decode-ahead" };
        _worker.Start();
    }

    private void StopWorker()
    {
        _cts?.Cancel();
        _worker?.Join();
        _cts?.Dispose();
        _free.Dispose();
        _ready.Dispose();
        _cts = null;
        _worker = null;
    }

    private void Run(CancellationToken token)
    {
        try
        {
            while (true)
            {
                var slot = _free.Take(token);
                try
                {
                    lock (_innerGate)
                        slot.HasFrame = _inner.DecodeNextFrame(slot.Rgba, slot.Pcm, out slot.PcmBytes);
                    slot.Error = null;
                }
                catch (Exception ex)
                {
                    slot.HasFrame = false;
                    slot.Error = ExceptionDispatchInfo.Capture(ex);
                }

                _ready.Add(slot, token);
                if (!slot.HasFrame) return;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }
}

public sealed record BinkMediaPaths(string? VideoPath, string? LibraryPath);

public static class BinkMediaLocator
{
    public const string IntroRelativePath = "Video/Intro.bk2";
    public const string MainMenuLoopRelativePath = "Video/MainMenuLoop.bk2";
    public const string RuntimeLibraryName = "bink2w64.dll";
    private static readonly char[] PathSeparators = ['/', '\\'];

    public static string? ScriptVideoRelativePath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var segments = fileName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || fileName.StartsWith('/') || fileName.StartsWith('\\')
            || segments.Any(segment => segment is "." or ".." || segment.Contains(':'))) return null;
        return segments[0].Equals("Video", StringComparison.OrdinalIgnoreCase)
            ? string.Join('/', segments)
            : "Video/" + string.Join('/', segments);
    }

    public static BinkMediaPaths LocateIntro(
        IEnumerable<string>? dataRoots,
        string? fallout4Root = null,
        Func<string, bool>? fileExists = null) =>
        Locate(IntroRelativePath, dataRoots, fallout4Root, fileExists);

    public static BinkMediaPaths LocateMainMenuLoop(
        IEnumerable<string>? dataRoots,
        string? fallout4Root = null,
        Func<string, bool>? fileExists = null) =>
        Locate(MainMenuLoopRelativePath, dataRoots, fallout4Root, fileExists);

    public static BinkMediaPaths Locate(
        string relativeVideoPath,
        IEnumerable<string>? dataRoots,
        string? fallout4Root = null,
        Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        var roots = (dataRoots ?? Array.Empty<string>())
            .Where(static root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(fallout4Root))
        {
            var vanillaData = Path.Combine(fallout4Root, "Data");
            if (!roots.Contains(vanillaData, StringComparer.OrdinalIgnoreCase))
                roots.Add(vanillaData);
        }

        var pathSegments = string.IsNullOrWhiteSpace(relativeVideoPath)
            ? Array.Empty<string>()
            : relativeVideoPath.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);

        string? videoPath = null;
        if (pathSegments.Length > 0)
        {
            foreach (var root in roots)
            {
                var candidate = root;
                foreach (var segment in pathSegments)
                    candidate = Path.Combine(candidate, segment);
                if (exists(candidate))
                {
                    videoPath = candidate;
                    break;
                }
            }
        }

        string? libraryPath = null;
        var libraryDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(fallout4Root))
            libraryDirs.Add(fallout4Root);

        foreach (var root in roots)
        {
            if (Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } parent
                && !libraryDirs.Contains(parent, StringComparer.OrdinalIgnoreCase))
            {
                libraryDirs.Add(parent);
            }
        }

        foreach (var dir in libraryDirs)
        {
            var candidate = Path.Combine(dir, RuntimeLibraryName);
            if (exists(candidate))
            {
                libraryPath = candidate;
                break;
            }
        }

        return new BinkMediaPaths(videoPath, libraryPath);
    }
}
