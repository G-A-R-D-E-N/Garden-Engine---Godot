using System.Diagnostics;

namespace OpenCommonwealth.Services.Offscreen;

public sealed class OffscreenActor
{
    public const uint PersistentRecordFlag = 0x400;

    public required string RefKey { get; init; }
    public required string BaseKey { get; init; }
    public required string NpcKey { get; set; }
    public required string Cell { get; set; }
    public string? Worldspace { get; set; }
    // FO4 units, Z up; cell-local in an interior, worldspace position outside.
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Yaw { get; set; }
    public double? Level { get; set; }
    public string Package { get; set; } = "";
    public int Step { get; set; }
    public double PackageStartHours { get; set; }
    public double UpdatedHours { get; set; }
    public List<OffscreenStop> Route { get; init; } = new();
    public string RoutedPackage { get; set; } = "";
    public float GoalRadius { get; set; }
    public bool Run { get; set; }
    public PackageKeeping? Keeping { get; set; }
    public bool Forced { get; set; }
    public bool NoRoute { get; set; }
}

public interface IOffscreenUpdate
{
    void Update(OffscreenActor actor, double nowHours);
}

public sealed class OffscreenActors
{
    private readonly Dictionary<string, OffscreenActor> _byRef = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _turns = new();
    private readonly PackageRefreshFrameBudget _budget = new();
    private int _next;

    public DailyMarks Marks { get; } = new();

    public int Count => _byRef.Count;

    public IReadOnlyCollection<OffscreenActor> All => _byRef.Values;

    public OffscreenActor? Find(string refKey) => _byRef.GetValueOrDefault(refKey);

    public void Put(OffscreenActor actor)
    {
        if (!_byRef.ContainsKey(actor.RefKey)) _turns.Add(actor.RefKey);
        _byRef[actor.RefKey] = actor;
    }

    public bool Remove(string refKey)
    {
        if (!_byRef.Remove(refKey)) return false;
        var at = _turns.FindIndex(key => string.Equals(key, refKey, StringComparison.OrdinalIgnoreCase));
        _turns.RemoveAt(at);
        if (at < _next) _next--;
        return true;
    }

    public void Clear()
    {
        _byRef.Clear();
        _turns.Clear();
        Marks.Clear();
        _next = 0;
    }

    public static void ResetForEvaluate(OffscreenActor actor, bool resetAi)
    {
        if (resetAi)
        {
            actor.Keeping = null;
            actor.Package = "";
            actor.NoRoute = false;
            OffscreenTravel.SetRoute(actor, [], "", 0f);
        }
        actor.Forced = true;
    }

    public int Update(ulong frame, double nowHours, IOffscreenUpdate update)
    {
        var updated = 0;
        for (var seen = 0; seen < _turns.Count; seen++)
        {
            if (_next >= _turns.Count) _next = 0;
            var actor = _byRef[_turns[_next]];
            if (actor.UpdatedHours >= nowHours)
            {
                _next++;
                continue;
            }
            if (!_budget.TryClaim(frame, bypass: false)) break;
            _next++;
            var started = Stopwatch.GetTimestamp();
            update.Update(actor, nowHours);
            actor.UpdatedHours = nowHours;
            _budget.RecordElapsed(frame, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            updated++;
        }
        return updated;
    }
}
