using System.Diagnostics;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class OrderedBatchQueue
{
    private const int CeilingBytesPerSourceByte = 128;

    private sealed class Entry
    {
        public required Task<Action> Bake { get; init; }
        public required int Threads { get; init; }
        public required long Bytes { get; init; }
        public int LogMark { get; set; }
    }

    private readonly List<Entry> _running = [];
    private readonly List<string> _log;
    private readonly long _byteBudget;
    private long _bytesInUse;

    public OrderedBatchQueue(int threads, long byteBudget, List<string> log)
    {
        Threads = Math.Max(1, threads);
        _byteBudget = byteBudget;
        _log = log;
    }

    public int Threads { get; }

    public TimeSpan Waited { get; private set; }

    public static int ThreadLimit(int requested, int processors) =>
        Math.Max(1, requested > 0 ? Math.Min(requested, processors) : processors);

    public static long ByteBudget(long maxMemoryMb) =>
        (maxMemoryMb > 0 ? maxMemoryMb : ConvertSettings.DefaultMemoryCeilingMb) * 1024 * 1024 / CeilingBytesPerSourceByte;

    // bake runs off the calling thread and must not touch shared state; the action it returns runs on the calling thread, in submission order.
    public void Run(int items, long bytes, bool alone, Func<Action> bake)
    {
        if (alone || Threads == 1)
        {
            Drain();
            long since = Stopwatch.GetTimestamp();
            var apply = bake();
            Waited += Stopwatch.GetElapsedTime(since);
            apply();
            return;
        }
        int cost = Math.Clamp(items, 1, Threads);
        while (_running.Count > 0)
        {
            var baking = _running.Where(entry => !entry.Bake.IsCompleted).ToArray();
            if (_bytesInUse + bytes > _byteBudget || _running.Any(entry => entry.Bake.IsFaulted)) ApplyOldest();
            else if (baking.Sum(entry => entry.Threads) + cost > Threads) WaitForABake(baking);
            else break;
        }
        _running.Add(new Entry
        {
            Bake = Task.Factory.StartNew(bake, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default),
            Threads = cost,
            Bytes = bytes,
            LogMark = _log.Count,
        });
        _bytesInUse += bytes;
    }

    // The caller's snapshot: a bake that finishes after it must still end the wait.
    private void WaitForABake(Entry[] baking)
    {
        long since = Stopwatch.GetTimestamp();
        Task.WaitAny([.. baking.Select(entry => entry.Bake)]);
        Waited += Stopwatch.GetElapsedTime(since);
    }

    public void Drain()
    {
        while (_running.Count > 0) ApplyOldest();
    }

    public void ApplyReady()
    {
        while (_running.Count > 0 && _running[0].Bake.IsCompleted) ApplyOldest();
    }

    public void Join()
    {
        long since = Stopwatch.GetTimestamp();
        foreach (var entry in _running) Task.WaitAny(entry.Bake);
        Waited += Stopwatch.GetElapsedTime(since);
    }

    private void ApplyOldest()
    {
        var oldest = _running[0];
        _running.RemoveAt(0);
        _bytesInUse -= oldest.Bytes;
        long since = Stopwatch.GetTimestamp();
        Action apply;
        try
        {
            apply = oldest.Bake.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Abandon(ex);
            throw;
        }
        finally
        {
            Waited += Stopwatch.GetElapsedTime(since);
        }
        int before = _log.Count;
        try
        {
            apply();
        }
        catch (Exception ex)
        {
            Abandon(ex);
            throw;
        }
        MoveToMark(oldest.LogMark, before);
    }

    private void MoveToMark(int mark, int before)
    {
        int added = _log.Count - before;
        if (added <= 0) return;
        var lines = _log.GetRange(before, added);
        _log.RemoveRange(before, added);
        _log.InsertRange(mark, lines);
        foreach (var entry in _running) entry.LogMark += added;
    }

    public IReadOnlyList<Exception> Discard()
    {
        var faults = new List<Exception>();
        foreach (var entry in _running)
        {
            try { entry.Bake.GetAwaiter().GetResult(); }
            catch (Exception ex) { faults.Add(ex); }
        }
        _running.Clear();
        _bytesInUse = 0;
        return faults;
    }

    private void Abandon(Exception first)
    {
        var others = Discard();
        if (others.Count == 0) return;
        throw new AggregateException("Several batches failed.", [first, .. others]);
    }
}
