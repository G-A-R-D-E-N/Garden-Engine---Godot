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

    public Action? Unplayable { get; init; }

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
        else if (_count > 0)
        {
            _host.Exhausted();
            Unplayable?.Invoke();
        }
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

public sealed record ScriptMusicType(string Key, int Priority, bool PlaysOnce, IReadOnlyList<string> Tracks, bool Stinger = false, Action? Unplayable = null);

public sealed class ScriptMusic
{
    public const uint PlaysOneSelectionFlag = 0x01;

    public static ScriptMusic Shared { get; } = new();

    private readonly List<ScriptMusicType> _newestFirst = [];

    public ScriptMusicType? Top => Strongest(stinger: false);

    public ScriptMusicType? TopStinger => Strongest(stinger: true);

    public IReadOnlyList<ScriptMusicType> OldestFirst() => Enumerable.Reverse(_newestFirst).ToArray();

    public bool OnlyStingers => _newestFirst.TrueForAll(type => type.Stinger);

    public string[] SavedKeys() => OldestFirst().Where(type => !type.Stinger).Select(type => type.Key).ToArray();

    public bool Add(ScriptMusicType type)
    {
        if (_newestFirst.Exists(active => Same(active, type.Key))) return true;
        _newestFirst.Insert(0, type);
        var top = Strongest(type.Stinger);
        _newestFirst.RemoveAll(active => active.Stinger == type.Stinger && active.PlaysOnce && !ReferenceEquals(active, top));
        return !type.PlaysOnce || ReferenceEquals(type, top);
    }

    public bool Admit(bool stinger, Predicate<string> sameMusic, out ScriptMusicType? replacedStinger)
    {
        replacedStinger = null;
        if (stinger && _newestFirst.Exists(active => active is { Stinger: false, PlaysOnce: true })) return false;
        if (_newestFirst.Find(active => sameMusic(active.Key)) is not { } held) return true;
        if (stinger) return held.Stinger;
        if (held.Stinger) replacedStinger = held;
        return true;
    }

    public void Remove(string key) => _newestFirst.RemoveAll(active => Same(active, key));

    public void Remove(ScriptMusicType type) => _newestFirst.RemoveAll(active => ReferenceEquals(active, type));

    public void Clear() => _newestFirst.Clear();

    private ScriptMusicType? Strongest(bool stinger) => _newestFirst.Where(type => type.Stinger == stinger).MinBy(type => type.Priority);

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
