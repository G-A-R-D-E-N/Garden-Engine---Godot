using System;
using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

public sealed partial class ChunkedStreamPlayer : Node
{
    public const string NodeName = "ChunkedStreamPlayer";
    private const float GeneratorBufferSeconds = 2f;
    private const int MaxPushIterations = 32;

    private AudioStreamPlayer? _player;
    private AudioStreamGeneratorPlayback? _playback;
    private ChunkedAudioStreamBuffer? _buffer;
    private readonly ChunkedPlaybackDrainTracker _drain = new();
    private Vector2[] _frames = Array.Empty<Vector2>();
    private Action? _onFinished;
    private bool _finishedFired;
    private bool _disposed;

    public string Path { get; private set; } = string.Empty;

    public float VolumeDb
    {
        get => _player?.VolumeDb ?? 0f;
        set
        {
            if (_player is not null && GodotObject.IsInstanceValid(_player)) _player.VolumeDb = value;
        }
    }

    public float PitchScale
    {
        get => _player?.PitchScale ?? 1f;
        set
        {
            if (_player is not null && GodotObject.IsInstanceValid(_player)) _player.PitchScale = value;
        }
    }

    public bool Playing => _player is not null && GodotObject.IsInstanceValid(_player) && (_player.Playing || _player.StreamPaused);

    public float PositionSeconds
    {
        get
        {
            if (_buffer is null) return _player?.GetPlaybackPosition() ?? 0f;
            int available = _playback is not null ? _playback.GetFramesAvailable() : _drain.CapacityFrames;
            return (float)_drain.PlayedPositionSeconds(_buffer.PositionFrames, _buffer.Format, available);
        }
    }

    public Action? FinishedCallback { get; set; }

    public static ChunkedStreamPlayer? Play(Node parent, string path, bool loop, float volumeDb, string bus, Action? onFinished = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var buffer = GameAudio.OpenStream(path, loop);
        if (buffer is null) return null;
        return Play(parent, buffer, path, volumeDb, bus, onFinished);
    }

    public static ChunkedStreamPlayer? Play(Node parent, ChunkedAudioStreamBuffer buffer, string path, float volumeDb, string bus, Action? onFinished = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (string.IsNullOrWhiteSpace(path)) { buffer.Dispose(); return null; }
        var node = new ChunkedStreamPlayer { Name = NodeName };
        parent.AddChild(node);
        if (!node.Start(buffer, path, volumeDb, bus, onFinished))
        {
            node.QueueFree();
            return null;
        }
        return node;
    }

    public bool Start(ChunkedAudioStreamBuffer buffer, string path, float volumeDb, string bus, Action? onFinished = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        StopInternal();
        _disposed = false;
        _buffer = buffer;
        Path = path ?? string.Empty;
        _onFinished = onFinished;
        _finishedFired = false;
        var format = buffer.Format;
        var generator = new AudioStreamGenerator { MixRate = format.SampleRate, BufferLength = GeneratorBufferSeconds };
        generator.SetMeta(CategoryVoices.SoundPathMeta, Path);
        if (AudioSpatialPolicy.IsBypassBus(bus))
            AudioRayTelemetry.Shared.RecordNonDiegeticBypass(AudioSpatialPolicy.ClassifyBypassBus(bus));
        _player = new AudioStreamPlayer
        {
            Stream = generator,
            VolumeDb = volumeDb,
            Bus = MixBuses.Of(bus),
            ProcessMode = ProcessModeEnum.Always,
        };
        AddChild(_player);
        _player.StreamPaused = false;
        _player.Play();
        _playback = _player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        if (_playback is null)
        {
            StopInternal();
            return false;
        }
        _drain.Reset(Math.Max(_playback.GetFramesAvailable(), (int)Math.Round(format.SampleRate * GeneratorBufferSeconds)));
        Pump();
        return _player.Playing;
    }

    public void Seek(float seconds)
    {
        if (_buffer is null || _playback is null) return;
        _buffer.SeekSeconds(seconds);
        _playback.ClearBuffer();
        _drain.ObserveAvailable(_playback.GetFramesAvailable());
        Pump();
    }

    public void SeekFrame(long frame)
    {
        if (_buffer is null || _playback is null) return;
        _buffer.SeekFrame(frame);
        _playback.ClearBuffer();
        _drain.ObserveAvailable(_playback.GetFramesAvailable());
        Pump();
    }

    public void SetVolumeDb(float volumeDb) => VolumeDb = volumeDb;

    public void Stop()
    {
        StopInternal();
        if (GodotObject.IsInstanceValid(this))
            QueueFree();
    }

    public override void _Process(double delta)
    {
        if (_buffer is null || _playback is null || _player is { StreamPaused: true }) return;
        Pump();
        if (_drain.HasDrained(_buffer.IsAtEnd, _buffer.Loop, _playback.GetFramesAvailable(), Playing))
        {
            if (Playing) _player?.Stop();
            FireFinished();
        }
    }

    public override void _ExitTree()
    {
        StopInternal();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) StopInternal();
        base._Notification(what);
    }

    private void Pump()
    {
        if (_buffer is null || _playback is null || _disposed) return;
        for (int i = 0; i < MaxPushIterations; i++)
        {
            int available = _playback.GetFramesAvailable();
            if (available <= 0) return;
            int want = Math.Min(available, _buffer.Options.ChunkFrames);
            EnsureFrames(want);
            var slice = _buffer.ReadPcmFrames(_framesRaw.AsSpan(0, want * _buffer.Format.FrameBytes));
            if (slice <= 0)
                return;
            int pushed = PushFrames(slice);
            if (pushed <= 0) return;
        }
    }

    private int PushFrames(int frameCount)
    {
        if (_playback is null || frameCount <= 0) return 0;
        var format = _buffer!.Format;
        if (format.BitsPerSample == 16)
        {
            Push16(frameCount, format.Channels);
        }
        else
        {
            Push8(frameCount, format.Channels);
        }
        return frameCount;
    }

    private void Push16(int frameCount, int channels)
    {
        for (int i = 0; i < frameCount; i++)
        {
            int at = i * channels * 2;
            float left = ReadS16(at) / 32768f;
            float right = channels > 1 ? ReadS16(at + 2) / 32768f : left;
            _frames[i] = new Vector2(left, right);
        }
        _playback!.PushBuffer(_frames.AsSpan(0, frameCount));
    }

    private void Push8(int frameCount, int channels)
    {
        for (int i = 0; i < frameCount; i++)
        {
            int at = i * channels;
            float left = (sbyte)ReadU8(at) / 128f;
            float right = channels > 1 ? (sbyte)ReadU8(at + 1) / 128f : left;
            _frames[i] = new Vector2(left, right);
        }
        _playback!.PushBuffer(_frames.AsSpan(0, frameCount));
    }

    private short ReadS16(int offset) => (short)(_framesRaw[offset] | (_framesRaw[offset + 1] << 8));

    private byte ReadU8(int offset) => _framesRaw[offset];

    private byte[] _framesRaw = Array.Empty<byte>();

    private void EnsureFrames(int frames)
    {
        if (_frames.Length >= frames && _framesRaw.Length >= frames * _buffer!.Format.FrameBytes) return;
        _frames = new Vector2[frames];
        _framesRaw = new byte[Math.Max(frames * _buffer!.Format.FrameBytes, _framesRaw.Length)];
    }

    private void FireFinished()
    {
        if (_finishedFired) return;
        _finishedFired = true;
        _onFinished?.Invoke();
        FinishedCallback?.Invoke();
    }

    private void StopInternal()
    {
        if (_disposed) return;
        _disposed = true;
        if (_player is not null && GodotObject.IsInstanceValid(_player))
        {
            _player.Stop();
            _player.QueueFree();
        }
        _player = null;
        _playback = null;
        _buffer?.Dispose();
        _buffer = null;
    }
}
