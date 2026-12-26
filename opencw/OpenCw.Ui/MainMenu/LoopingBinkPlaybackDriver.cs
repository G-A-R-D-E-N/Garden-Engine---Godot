using System;
using System.Diagnostics;
using System.IO;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public readonly record struct LoopingPlaybackStep(
    bool FrameDecoded,
    bool Looped,
    bool Stopped,
    string? FailureReason = null);

public sealed class LoopingBinkPlaybackDriver : IDisposable
{
    public const int MutedAudioTrackIndex = -1;
    private const double DefaultFramesPerSecond = 30.0;

    private IBinkVideoDecoderFactory? _factory;
    private string? _videoPath;
    private string? _libraryPath;
    private IBinkVideoSession? _session;
    private byte[] _rgbaBuffer = Array.Empty<byte>();
    private double _frameDuration = 1.0 / DefaultFramesPerSecond;
    private double _accumulator;
    private bool _started;
    private bool _stopped;
    private bool _disposed;

    public BinkVideoInfo Info { get; private set; }

    public bool IsActive => _started && !_stopped && !_disposed && _session != null;

    public bool IsStopped => _stopped;

    public int FramesDecoded { get; private set; }

    public int LoopCount { get; private set; }

    public string? StartFailure { get; private set; }

    public byte[] RgbaFrameBuffer => _rgbaBuffer;

    public ReadOnlySpan<byte> RgbaFrame => _rgbaBuffer;

    public bool TryStart(IBinkVideoDecoderFactory factory, string? videoPath, string? libraryPath = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (_disposed || _started || _stopped) return false;
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            StartFailure = "video path not found";
            Stop();
            return false;
        }

        try
        {
            if (!factory.IsRuntimeAvailable(libraryPath))
            {
                StartFailure = "Bink 2 runtime not available";
                Stop();
                return false;
            }

            _session = factory.OpenFile(videoPath, libraryPath, MutedAudioTrackIndex);
            var info = _session.GetInfo();
            if (info.Width == 0 || info.Height == 0)
            {
                StartFailure = "video reported zero dimensions";
                Stop();
                return false;
            }

            Info = info;
            _rgbaBuffer = new byte[info.RgbaFrameByteCount];
            var fps = info.FramesPerSecond > 0d ? info.FramesPerSecond : DefaultFramesPerSecond;
            _frameDuration = 1.0 / fps;
            _accumulator = _frameDuration;
            _factory = factory;
            _videoPath = videoPath;
            _libraryPath = libraryPath;
            _started = true;
            return true;
        }
        catch (Exception ex)
        {
            StartFailure = ex.Message;
            Stop();
            return false;
        }
    }

    public LoopingPlaybackStep Step(double deltaSeconds)
    {
        if (_stopped || _disposed || _session == null)
            return new LoopingPlaybackStep(false, false, true);

        if (deltaSeconds > 0d)
            _accumulator += deltaSeconds;

        if (_accumulator < _frameDuration)
            return new LoopingPlaybackStep(false, false, false);

        _accumulator -= _frameDuration;
        if (_accumulator > _frameDuration * 2d)
            _accumulator = 0d;

        try
        {
            if (_session.DecodeNextFrame(_rgbaBuffer, Span<byte>.Empty, out _))
            {
                FramesDecoded++;
                return new LoopingPlaybackStep(true, false, false);
            }

            if (TryRewindAndDecodeFirstFrame())
            {
                LoopCount++;
                FramesDecoded++;
                return new LoopingPlaybackStep(true, true, false);
            }

            Stop();
            return new LoopingPlaybackStep(false, false, true, "video reached EOF and could not loop");
        }
        catch (Exception ex)
        {
            Stop();
            return new LoopingPlaybackStep(false, false, true, ex.Message);
        }
    }

    public void Stop()
    {
        _stopped = true;
        DisposeSession();
    }

    private bool TryRewindAndDecodeFirstFrame()
    {
        if (_session != null)
        {
            try
            {
                _session.SeekFrame(0);
                if (_session.DecodeNextFrame(_rgbaBuffer, Span<byte>.Empty, out _))
                    return true;
            }
            catch (Exception ex) when (RadicleSwfGateway.IsRadicleException(ex) || ex is InvalidOperationException or NotSupportedException or IOException)
            {
                Trace.TraceWarning($"Bink rewind failed, reopening file: {ex.Message}");
            }
        }

        if (_factory == null || string.IsNullOrWhiteSpace(_videoPath))
            return false;

        DisposeSession();
        var reopened = _factory.OpenFile(_videoPath, _libraryPath, MutedAudioTrackIndex);
        _session = reopened;
        var info = reopened.GetInfo();
        if (info.Width != Info.Width || info.Height != Info.Height)
        {
            DisposeSession();
            return false;
        }

        return _session.DecodeNextFrame(_rgbaBuffer, Span<byte>.Empty, out _);
    }

    private void DisposeSession()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopped = true;
        DisposeSession();
    }
}
