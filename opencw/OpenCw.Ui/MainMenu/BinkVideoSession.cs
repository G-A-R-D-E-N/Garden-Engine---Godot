using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Radicle.Interop;
using Radicle.Interop.Native;

namespace OpenCommonwealth.Services.Ui.MainMenu;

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
    public bool IsRuntimeAvailable(string? libraryPath = null)
    {
        try
        {
            using var decoder = Bink2Decoder.OpenMemoryNative(new byte[] { 0 });
            return true;
        }
        catch (RadicleException ex) when (ex.Status == Status.ParseError)
        {
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or RadicleAbiMismatchException or TypeInitializationException
            or RadicleException)
        {
            return false;
        }
    }

    public IBinkVideoSession OpenFile(string path, string? libraryPath = null, int audioTrackIndex = 0) =>
        new Session(Bink2Decoder.OpenFileNative(path, audioTrackIndex));

    public IBinkVideoSession OpenMemory(ReadOnlySpan<byte> bytes, int audioTrackIndex = 0) =>
        new Session(Bink2Decoder.OpenMemoryNative(bytes, audioTrackIndex));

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

    private sealed class Session(Bink2Decoder decoder) : IBinkVideoSession
    {
        public BinkVideoInfo GetInfo() => ToVideoInfo(decoder.GetInfo());

        public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten) =>
            decoder.DecodeNextFrame(rgbaBuffer, pcmBuffer, out pcmBytesWritten);

        public void SeekFrame(uint frameIndex) => decoder.SeekFrame(frameIndex);

        public void Dispose() => decoder.Dispose();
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
