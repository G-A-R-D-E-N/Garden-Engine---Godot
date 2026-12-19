using System;
using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

public sealed class MusicPlaybackHandle
{
    private readonly AudioStreamPlayer? _cached;
    private readonly ChunkedStreamPlayer? _streamed;

    private MusicPlaybackHandle(AudioStreamPlayer? cached, ChunkedStreamPlayer? streamed)
    {
        _cached = cached;
        _streamed = streamed;
    }

    public static MusicPlaybackHandle Cached(AudioStreamPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return new MusicPlaybackHandle(player, null);
    }

    public static MusicPlaybackHandle Streamed(ChunkedStreamPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return new MusicPlaybackHandle(null, player);
    }

    public float? PositionSeconds
    {
        get
        {
            if (_streamed is not null && GodotObject.IsInstanceValid(_streamed)) return _streamed.PositionSeconds;
            if (_cached is not null && GodotObject.IsInstanceValid(_cached)) return _cached.GetPlaybackPosition();
            return null;
        }
    }

    public float VolumeDb
    {
        get => _streamed?.VolumeDb ?? _cached?.VolumeDb ?? 0f;
        set
        {
            if (_streamed is not null) _streamed.VolumeDb = value;
            else if (_cached is not null && GodotObject.IsInstanceValid(_cached)) _cached.VolumeDb = value;
        }
    }

    public void Seek(float seconds)
    {
        if (_streamed is not null) _streamed.Seek(seconds);
        else if (_cached is not null && GodotObject.IsInstanceValid(_cached)) _cached.Seek(seconds);
    }

    public void Subscribe(IMusicFinishedListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        if (_streamed is not null) _streamed.FinishedCallback = listener.Finished;
        else if (_cached is not null && GodotObject.IsInstanceValid(_cached)) _cached.Finished += listener.Finished;
    }

    public void Unsubscribe(IMusicFinishedListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        if (_streamed is not null && _streamed.FinishedCallback == listener.Finished) _streamed.FinishedCallback = null;
        else if (_cached is not null && GodotObject.IsInstanceValid(_cached)) _cached.Finished -= listener.Finished;
    }

    public void Release()
    {
        if (_streamed is not null && GodotObject.IsInstanceValid(_streamed)) _streamed.Stop();
        else if (_cached is not null && GodotObject.IsInstanceValid(_cached)) _cached.QueueFree();
    }

}
