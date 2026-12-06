using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth;

public enum NpcAnimationState
{
    Locomotion,
    IdleOnly,
    BindPose,
}

public sealed record NpcAnimationReport(NpcAnimationState State, IReadOnlyList<string> Reasons)
{
    public override string ToString() => Reasons.Count == 0 ? State.ToString() : $"{State}: {string.Join("; ", Reasons)}";
}

// Requires: no Godot or Radicle types, so the unit tests can link this file.
public static class NpcAnimationFallback
{
    public const string AnimationStateMeta = "fo4_animation_state";

    public static NpcAnimationReport Classify(string? idle, bool idleConverted, bool hasWalkOrRun, bool walkOrRunConverted, bool locomotionAttached, bool idlePlayerAttached)
    {
        if (locomotionAttached) return new NpcAnimationReport(NpcAnimationState.Locomotion, []);
        var reasons = new List<string>();
        if (string.IsNullOrEmpty(idle)) reasons.Add("no idle clip is named for this actor");
        else if (!idleConverted) reasons.Add($"idle clip {idle} is not converted");
        if (!hasWalkOrRun) reasons.Add("the clip set has no walk or run clip");
        else if (!walkOrRunConverted) reasons.Add("no walk or run clip is converted");
        return new NpcAnimationReport(idlePlayerAttached ? NpcAnimationState.IdleOnly : NpcAnimationState.BindPose, reasons);
    }
}

// Requires: main thread; cleared by NpcPuppetSpawner.ResetBakeState.
public static class NpcAnimationLedger
{
    private static readonly Dictionary<NpcAnimationState, int> Counts = new();
    private static readonly Dictionary<string, int> Reasons = new();

    public static void Record(NpcAnimationReport report)
    {
        Counts[report.State] = Count(report.State) + 1;
        foreach (var reason in report.Reasons) Reasons[reason] = Reasons.GetValueOrDefault(reason) + 1;
    }

    public static int Count(NpcAnimationState state) => Counts.GetValueOrDefault(state);

    public static int Fallbacks => Count(NpcAnimationState.IdleOnly) + Count(NpcAnimationState.BindPose);

    public static string Summary() =>
        $"locomotion={Count(NpcAnimationState.Locomotion)} idleOnly={Count(NpcAnimationState.IdleOnly)} bindPose={Count(NpcAnimationState.BindPose)}"
        + (Reasons.Count == 0 ? "" : " reasons=[" + string.Join("; ", Reasons.OrderByDescending(r => r.Value).ThenBy(r => r.Key, System.StringComparer.Ordinal).Select(r => $"{r.Value}x {r.Key}")) + "]");

    public static void Reset()
    {
        Counts.Clear();
        Reasons.Clear();
    }
}
