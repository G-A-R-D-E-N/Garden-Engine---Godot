using System;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct AudioStreamFormat(int SampleRate, int Channels, int BitsPerSample)
{
    public int FrameBytes => IsValid ? Channels * (BitsPerSample / 8) : 0;

    public bool IsValid => SampleRate > 0 && Channels is >= 1 and <= 2 && BitsPerSample is 8 or 16;

    public double FrameToSeconds(long frames) => SampleRate > 0 && frames > 0 ? frames / (double)SampleRate : 0;

    public long SecondsToFrame(double seconds) =>
        SampleRate > 0 && double.IsFinite(seconds) && seconds > 0 ? (long)Math.Round(seconds * SampleRate) : 0;
}

public sealed record AudioStreamingOptions(int ChunkFrames = 4096, int RingBytes = 1 << 18, long ShortClipByteThreshold = 4L * 1024 * 1024)
{
    public static AudioStreamingOptions Default { get; } = new();

    public bool RequiresStreaming(long totalBytes) => totalBytes > ShortClipByteThreshold;
}

public interface IAudioPcmChunkSource
{
    AudioStreamFormat Format { get; }

    long FrameCount { get; }

    int ReadPcm(long frameOffset, Span<byte> destination);
}

public sealed class ArrayPcmChunkSource(byte[] pcm, AudioStreamFormat format) : IAudioPcmChunkSource
{
    private readonly byte[] _pcm = pcm ?? throw new ArgumentNullException(nameof(pcm));

    public AudioStreamFormat Format { get; } = format;

    public long FrameCount => Format.IsValid ? _pcm.Length / Format.FrameBytes : 0;

    public int ReadPcm(long frameOffset, Span<byte> destination)
    {
        if (!Format.IsValid || frameOffset < 0 || frameOffset >= FrameCount || destination.Length == 0) return 0;
        long start = frameOffset * Format.FrameBytes;
        int count = (int)Math.Min(destination.Length, _pcm.Length - start);
        _pcm.AsSpan((int)start, count).CopyTo(destination);
        return count / Format.FrameBytes;
    }
}

public interface IAudioStreamingService
{
    ChunkedAudioStreamBuffer Open(IAudioPcmChunkSource source, AudioStreamingOptions? options = null);

    bool TryOpen(string? path, bool loop, out ChunkedAudioStreamBuffer? buffer);

    bool ShouldStream(IAudioPcmChunkSource source, AudioStreamingOptions? options = null)
    {
        if (source is null || !source.Format.IsValid) return false;
        var resolved = options ?? AudioStreamingOptions.Default;
        return resolved.RequiresStreaming(source.FrameCount * source.Format.FrameBytes);
    }

    bool IsShortSource(IAudioPcmChunkSource source, AudioStreamingOptions? options = null) =>
        source is not null && source.Format.IsValid && !ShouldStream(source, options);
}

public sealed class AudioStreamingService(Func<string, IAudioPcmChunkSource?>? openSource = null) : IAudioStreamingService
{
    public static AudioStreamingService Shared { get; } = new();

    public ChunkedAudioStreamBuffer Open(IAudioPcmChunkSource source, AudioStreamingOptions? options = null) =>
        new(source, options);

    public bool TryOpen(string? path, bool loop, out ChunkedAudioStreamBuffer? buffer)
    {
        buffer = null;
        if (string.IsNullOrWhiteSpace(path) || openSource is null) return false;
        var source = openSource(path);
        if (source is null) return false;
        try
        {
            buffer = new ChunkedAudioStreamBuffer(source) { Loop = loop };
            return true;
        }
        catch (Exception e) when (e is ArgumentException or ArgumentOutOfRangeException)
        {
            (source as IDisposable)?.Dispose();
            buffer = null;
            return false;
        }
    }
}

public sealed class ChunkedAudioStreamBuffer : IDisposable
{
    public const int MaxChunkFrames = 1 << 20;
    public const int MaxRingBytes = 1 << 28;

    private readonly IAudioPcmChunkSource _source;
    private readonly byte[] _ring;
    private long _windowStartFrame;
    private int _windowFrames;
    private long _cursorFrame;
    private bool _disposed;

    public ChunkedAudioStreamBuffer(IAudioPcmChunkSource source, AudioStreamingOptions? options = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        Options = options ?? AudioStreamingOptions.Default;
        if (Options.ChunkFrames <= 0 || Options.ChunkFrames > MaxChunkFrames)
            throw new ArgumentOutOfRangeException(nameof(options), Options.ChunkFrames, "Chunk frames must be within the supported range.");
        if (Options.RingBytes <= 0 || Options.RingBytes > MaxRingBytes)
            throw new ArgumentOutOfRangeException(nameof(options), Options.RingBytes, "Ring bytes must be within the supported range.");
        if (Options.ShortClipByteThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(options), Options.ShortClipByteThreshold, "The short clip threshold cannot be negative.");
        Format = source.Format;
        if (!Format.IsValid)
            throw new ArgumentException("The PCM source format is not supported.", nameof(source));
        if (source.FrameCount < 0)
            throw new ArgumentOutOfRangeException(nameof(source), source.FrameCount, "The PCM frame count cannot be negative.");
        CapacityFrames = Math.Max(Options.ChunkFrames, Options.RingBytes / Format.FrameBytes);
        _ring = new byte[CapacityFrames * Format.FrameBytes];
    }

    public AudioStreamingOptions Options { get; }

    public AudioStreamFormat Format { get; }

    public long FrameCount => _source.FrameCount;

    public int CapacityFrames { get; }

    public long TotalBytes => FrameCount * Format.FrameBytes;

    public int MaxBufferedBytes => _ring.Length;

    public int BufferedFrames => _windowFrames;

    public int BufferedBytes => _windowFrames * Format.FrameBytes;

    public long PositionFrames => _cursorFrame;

    public double PositionSeconds => Format.FrameToSeconds(_cursorFrame);

    public double DurationSeconds => Format.FrameToSeconds(FrameCount);

    public long RemainingFrames => Math.Max(0, FrameCount - _cursorFrame);

    public bool IsShortClip => Options.RequiresStreaming(TotalBytes) == false;

    public bool Loop { get; set; }

    public long LoopCount { get; private set; }

    public bool IsAtEnd => FrameCount == 0 || _cursorFrame >= FrameCount;

    public bool HasMore => _cursorFrame < FrameCount;

    public int ReadPcmFrames(Span<byte> destination)
    {
        ThrowIfDisposed();
        int requestedFrames = destination.Length / Format.FrameBytes;
        if (requestedFrames == 0) return 0;
        int total = 0;
        while (total < requestedFrames)
        {
            int copied = CopyFromWindow(destination.Slice(total * Format.FrameBytes));
            if (copied > 0)
            {
                total += copied;
                continue;
            }
            if (!AdvancePastEnd()) break;
        }
        return total;
    }

    public int PrefetchWindow()
    {
        ThrowIfDisposed();
        EnsureWindow();
        return _windowFrames;
    }

    public void SeekFrame(long frame)
    {
        ThrowIfDisposed();
        _cursorFrame = Math.Clamp(frame, 0, FrameCount);
        _windowStartFrame = _cursorFrame;
        _windowFrames = 0;
    }

    public void SeekSeconds(double seconds) => SeekFrame(Format.SecondsToFrame(seconds));

    public void Reset() => SeekFrame(0);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        (_source as IDisposable)?.Dispose();
    }

    private int CopyFromWindow(Span<byte> destination)
    {
        EnsureWindow();
        long offset = _cursorFrame - _windowStartFrame;
        if (offset < 0 || offset >= _windowFrames) return 0;
        int count = Math.Min(_windowFrames - (int)offset, destination.Length / Format.FrameBytes);
        int countBytes = count * Format.FrameBytes;
        _ring.AsSpan((int)offset * Format.FrameBytes, countBytes).CopyTo(destination);
        _cursorFrame += count;
        return count;
    }

    private bool AdvancePastEnd()
    {
        if (FrameCount == 0) return false;
        if (_cursorFrame < FrameCount)
        {
            LoadWindow(_cursorFrame);
            return _windowFrames > 0;
        }
        if (!Loop) return false;
        LoopCount++;
        _cursorFrame = 0;
        LoadWindow(0);
        return _windowFrames > 0;
    }

    private void EnsureWindow()
    {
        if (_windowFrames > 0 && _cursorFrame >= _windowStartFrame && _cursorFrame < _windowStartFrame + _windowFrames) return;
        LoadWindow(_cursorFrame);
    }

    private void LoadWindow(long startFrame)
    {
        _windowStartFrame = startFrame;
        _windowFrames = 0;
        if (startFrame < 0 || startFrame >= FrameCount) return;
        int framesRead = _source.ReadPcm(startFrame, _ring.AsSpan());
        _windowFrames = Math.Clamp(framesRead, 0, CapacityFrames);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}

public sealed class ChunkedPlaybackDrainTracker
{
    public int CapacityFrames { get; private set; }

    public ChunkedPlaybackDrainTracker(int initialCapacityFrames = 0)
    {
        CapacityFrames = Math.Max(0, initialCapacityFrames);
    }

    public void Reset(int initialCapacityFrames)
    {
        CapacityFrames = Math.Max(0, initialCapacityFrames);
    }

    public void ObserveAvailable(int framesAvailable)
    {
        if (framesAvailable > CapacityFrames)
            CapacityFrames = framesAvailable;
    }

    public int QueuedFrames(int framesAvailable)
    {
        ObserveAvailable(framesAvailable);
        return Math.Clamp(CapacityFrames - Math.Max(0, framesAvailable), 0, CapacityFrames);
    }

    public double PlayedPositionSeconds(long bufferFramePosition, AudioStreamFormat format, int framesAvailable)
    {
        int queued = QueuedFrames(framesAvailable);
        long playedFrames = Math.Max(0L, bufferFramePosition - queued);
        return format.FrameToSeconds(playedFrames);
    }

    public bool HasDrained(bool sourceAtEnd, bool loop, int framesAvailable, bool playing)
    {
        if (!sourceAtEnd || loop) return false;
        return !playing || QueuedFrames(framesAvailable) <= 0;
    }
}
