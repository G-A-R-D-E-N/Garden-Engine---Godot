using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;

namespace OpenCommonwealth.Services.Audio;

public static class RadioSignalHost
{
    public static double? SignalStrength(RadioStation station, double distanceFo4Units) =>
        double.IsFinite(distanceFo4Units) && distanceFo4Units >= 0 ? station.SignalStrength(distanceFo4Units) : null;

    public static bool IsAudible(RadioStation station, double distanceFo4Units) => station.IsAudibleAt(distanceFo4Units);

    public static double? ListenerDistanceFo4(Vector3 listener, Vector3 transmitter) =>
        listener.DistanceTo(transmitter) * (double)WorldScale.UnitsPerMeter;

    public static double? SignalStrengthAt(RadioBroadcaster radio, Vector3 listener, Vector3 transmitter) =>
        radio.Tuned is { } tuned && radio.StationOf(tuned) is { } facts
            && ListenerDistanceFo4(listener, transmitter) is { } distance
            ? RadioSignal.Strength(facts, distance)
            : null;

    public static RadioRoute RouteAt(RadioBroadcaster radio, string? quest, double? distanceFo4Units) =>
        distanceFo4Units is { } distance ? radio.RouteAt(quest, distance) : radio.Route(quest);

    public static void SyncModel(RadioModel model, Vector3 listener, Func<string, Vector3?> transmitterPosition)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Playing is not { } station || transmitterPosition(station.Id) is not { } position)
        {
            model.SetListenerDistance(null);
            return;
        }
        model.SetListenerDistance(ListenerDistanceFo4(listener, position));
    }

    public static void SyncModel(RadioModel model, double? distanceFo4Units) => model.SetListenerDistance(distanceFo4Units);

    public static bool ShouldStreamTrack(string? soundFile, AudioStreamingOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(soundFile)) return false;
        var buffer = GameAudio.OpenStream(soundFile, false, options);
        if (buffer is null) return false;
        using (buffer)
        {
            return !buffer.IsShortClip;
        }
    }

    public static bool ShouldStreamTrack(RadioBroadcastTrack? track, AudioStreamingOptions? options = null) =>
        track?.SoundId is { } soundId && ResolveTrackFile(soundId) is { } file && ShouldStreamTrack(file, options);

    public static ChunkedAudioStreamBuffer? OpenTrackStream(RadioBroadcastTrack? track, bool loop, AudioStreamingOptions? options = null) =>
        track?.SoundId is { } soundId && ResolveTrackFile(soundId) is { } file ? GameAudio.OpenStream(file, loop, options) : null;

    public static string? ResolveTrackFile(string? soundId)
    {
        if (string.IsNullOrWhiteSpace(soundId)) return null;
        if (!PlayRecordAccess.HasRecords || !GameLoader.TryParseKey(soundId, out var key)) return soundId.Contains('/') || soundId.Contains('\\') ? soundId : null;
        return PlayRecordAccess.TryReadActiveRecords<string?>(records =>
        {
            if (records.Winner(key) is not { } sound) return null;
            var facts = SoundDescriptors.ReadSound(records, sound);
            return facts is not null ? SoundDescriptors.Plan(facts)?.File : null;
        }, out var file, _ => GD.PushWarning($"[Audio] radio track {soundId} could not be resolved.")) ? file : null;
    }
}
