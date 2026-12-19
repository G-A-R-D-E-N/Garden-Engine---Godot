namespace OpenCommonwealth.Services.Audio;

public interface IMusicFinishedListener
{
    void Finished();
}

public interface IMusicLifecycleHost<T> where T : class
{
    T? Play(int index);
    void Subscribe(T player, IMusicFinishedListener listener);
    void Unsubscribe(T player, IMusicFinishedListener listener);
    void Release(T player);
    void Exhausted();
}

public sealed class MusicLifecycle<T> : IMusicFinishedListener where T : class
{
    private sealed class CallbackHost : IMusicLifecycleHost<T>
    {
        private readonly Func<int, T?> _play;
        private readonly Action<T, Action> _subscribe;
        private readonly Action<T, Action> _unsubscribe;
        private readonly Action<T> _release;
        private readonly Action? _exhausted;

        public CallbackHost(Func<int, T?> play, Action<T, Action> subscribe, Action<T, Action> unsubscribe,
            Action<T> release, Action? exhausted)
        {
            _play = play;
            _subscribe = subscribe;
            _unsubscribe = unsubscribe;
            _release = release;
            _exhausted = exhausted;
        }

        public T? Play(int index) => _play(index);
        public void Subscribe(T player, IMusicFinishedListener listener) => _subscribe(player, listener.Finished);
        public void Unsubscribe(T player, IMusicFinishedListener listener) => _unsubscribe(player, listener.Finished);
        public void Release(T player) => _release(player);
        public void Exhausted() => _exhausted?.Invoke();
    }

    private readonly int _count;
    private readonly IMusicLifecycleHost<T> _host;
    private T? _current;
    private int _index;

    public bool PlaysOnce { get; init; }

    public MusicLifecycle(int count, IMusicLifecycleHost<T> host)
    {
        _count = count;
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public MusicLifecycle(int count, Func<int, T?> play, Action<T, Action> subscribe, Action<T, Action> unsubscribe,
        Action<T> release, Action? exhausted = null)
        : this(count, new CallbackHost(play, subscribe, unsubscribe, release, exhausted))
    {
    }

    public void Start(int index)
    {
        Stop();
        _index = MusicTracks.PlayFirstAvailable(_count, index, candidate =>
        {
            _current = _host.Play(candidate);
            return _current is not null;
        });
        if (_current is { } current) _host.Subscribe(current, this);
        else if (_count > 0) _host.Exhausted();
    }

    public void Stop()
    {
        if (_current is not { } current) return;
        _current = null;
        _host.Unsubscribe(current, this);
        _host.Release(current);
    }

    void IMusicFinishedListener.Finished()
    {
        if (_current is null) return;
        if (!PlaysOnce)
        {
            Start(MusicTracks.Advance(_count, _index));
            return;
        }
        Stop();
        _host.Exhausted();
    }
}

public sealed record ScriptMusicType(string Key, int Priority, bool PlaysOnce, IReadOnlyList<string> Tracks);

public sealed class ScriptMusic
{
    public const uint PlaysOneSelectionFlag = 0x01;

    public static ScriptMusic Shared { get; } = new();

    private readonly List<ScriptMusicType> _newestFirst = [];

    public ScriptMusicType? Top => _newestFirst.MinBy(type => type.Priority);

    public IReadOnlyList<ScriptMusicType> OldestFirst() => Enumerable.Reverse(_newestFirst).ToArray();

    public void Add(ScriptMusicType type)
    {
        if (_newestFirst.Exists(active => Same(active, type.Key))) return;
        _newestFirst.Insert(0, type);
        var top = Top;
        _newestFirst.RemoveAll(active => active.PlaysOnce && !ReferenceEquals(active, top));
    }

    public void Remove(string key) => _newestFirst.RemoveAll(active => Same(active, key));

    public void Clear() => _newestFirst.Clear();

    private static bool Same(ScriptMusicType type, string key) => type.Key.Equals(key, StringComparison.OrdinalIgnoreCase);
}

public static class MusicTracks
{
    public static int PlayFirstAvailable(int count, int start, Func<int, bool> play)
    {
        if (count <= 0) return -1;
        start = ((start % count) + count) % count;
        for (int offset = 0; offset < count; offset++)
        {
            int index = (start + offset) % count;
            if (play(index)) return index;
        }
        return -1;
    }

    public static int Advance(int trackCount, int current)
    {
        if (trackCount <= 0) return 0;
        if (trackCount == 1) return 0;
        int next = current;
        while (next == current)
            next = Random.Shared.Next(trackCount);
        return next;
    }
}
