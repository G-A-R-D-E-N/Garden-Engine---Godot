namespace OpenCommonwealth.Services.Audio;

public sealed class ExteriorAudioLifecycle<T> where T : class
{
    private readonly Action<T> _release;
    private T? _audio;

    public ExteriorAudioLifecycle(Action<T> release) => _release = release;

    public static void Start(bool recordsAvailable, Action ensurePapyrus, Action startStreaming)
    {
        if (recordsAvailable) ensurePapyrus();
        startStreaming();
    }

    public void Attach(Func<T?> attach) => _audio ??= attach();

    public TCell? LoadInterior<TCell>(Func<TCell?> load) where TCell : class
    {
        var cell = load();
        if (cell is not null) Clear();
        return cell;
    }

    public void Clear()
    {
        if (_audio is not { } audio) return;
        _audio = null;
        _release(audio);
    }
}

public static class CellAudioTransition
{
    public static bool ShouldSwitchTrack(bool started, string? current, string? next, bool activePlayerValid) =>
        !started || !string.Equals(current, next, StringComparison.OrdinalIgnoreCase) || (next is not null && !activePlayerValid);

    public static bool ShouldSwitchMusicKey(bool started, string? currentKey, string? nextKey) =>
        !started || !string.Equals(currentKey, nextKey, StringComparison.OrdinalIgnoreCase);

    public static float AmbienceVolumeDb(SoundShot? spaceShot) => spaceShot?.VolumeDb ?? 0f;
}
