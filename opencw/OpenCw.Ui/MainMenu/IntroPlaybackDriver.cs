using System;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public enum IntroSkipInput
{
    None,
    Escape,
    Space,
    Enter,
    KeypadEnter,
    GamepadA,
    GamepadB,
    GamepadStart,
}

public readonly record struct IntroPlaybackStep(
    bool FrameDecoded,
    bool Finished,
    int PcmBytesWritten,
    string? FailureReason = null);

public sealed class IntroPlaybackDriver : IDisposable
{
    private const double DefaultFramesPerSecond = 30.0;

    private IBinkVideoSession? _session;
    private byte[] _rgbaBuffer = Array.Empty<byte>();
    private byte[] _pcmBuffer = Array.Empty<byte>();
    private double _frameDuration = 1.0 / DefaultFramesPerSecond;
    private double _accumulator;
    private bool _started;
    private bool _finished;
    private bool _skipped;
    private bool _disposed;

    public BinkTriggerController Triggers { get; } = new();

    public BinkVideoInfo Info { get; private set; }

    public bool IsActive => _started && !_finished && _session != null;

    public bool IsFinished => _finished;

    public bool WasSkipped => _skipped;

    public int FramesDecoded { get; private set; }

    public string? StartFailure { get; private set; }

    public ReadOnlySpan<byte> RgbaFrame => _rgbaBuffer;

    public ReadOnlySpan<byte> PcmBuffer => _pcmBuffer;

    public bool TryStart(IBinkVideoDecoderFactory factory, string videoPath, string? libraryPath = null, int audioTrackIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (_disposed || _started || _finished) return false;
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            Finish(skipped: false);
            return false;
        }

        try
        {
            if (!factory.IsRuntimeAvailable(libraryPath))
            {
                Finish(skipped: false);
                return false;
            }

            _session = factory.OpenFile(videoPath, libraryPath, audioTrackIndex);
            var info = _session.GetInfo();
            if (info.Width == 0 || info.Height == 0)
            {
                Finish(skipped: false);
                return false;
            }

            Info = info;
            _rgbaBuffer = new byte[info.RgbaFrameByteCount];
            _pcmBuffer = info.AudioMaxPacketSize > 0 ? new byte[checked((int)info.AudioMaxPacketSize)] : Array.Empty<byte>();
            var fps = info.FramesPerSecond > 0d ? info.FramesPerSecond : DefaultFramesPerSecond;
            _frameDuration = 1.0 / fps;
            _accumulator = _frameDuration;
            _started = true;
            return true;
        }
        catch (Exception ex)
        {
            StartFailure = ex.Message;
            Finish(skipped: false);
            return false;
        }
    }

    public bool HandleSkipInput(IntroSkipInput input, bool interruptible = true)
    {
        if (!interruptible || input == IntroSkipInput.None || _finished) return false;
        Skip();
        return true;
    }

    public void Skip()
    {
        if (_finished) return;
        Finish(skipped: true);
    }

    public IntroPlaybackStep Step(double deltaSeconds)
    {
        if (_finished || _session == null)
            return new IntroPlaybackStep(false, true, 0);

        if (deltaSeconds > 0d)
            _accumulator += deltaSeconds;

        if (_accumulator < _frameDuration)
            return new IntroPlaybackStep(false, false, 0);

        _accumulator -= _frameDuration;
        if (_accumulator > _frameDuration * 2d)
            _accumulator = 0d;

        try
        {
            var hasFrame = _session.DecodeNextFrame(_rgbaBuffer, _pcmBuffer, out var pcmBytes);
            if (!hasFrame)
            {
                Finish(skipped: false);
                return new IntroPlaybackStep(false, true, 0);
            }

            FramesDecoded++;
            var clampedPcm = pcmBytes > 0 && pcmBytes <= _pcmBuffer.Length ? pcmBytes : 0;
            return new IntroPlaybackStep(true, false, clampedPcm);
        }
        catch (Exception ex)
        {
            Finish(skipped: false);
            return new IntroPlaybackStep(false, true, 0, ex.Message);
        }
    }

    private void Finish(bool skipped)
    {
        _skipped = _skipped || skipped;
        _finished = true;
        Triggers.Complete(out _);
        DisposeSession();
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
        _finished = true;
        DisposeSession();
    }
}
