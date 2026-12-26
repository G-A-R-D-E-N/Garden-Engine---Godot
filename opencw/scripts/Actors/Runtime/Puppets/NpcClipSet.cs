using System;
using System.Collections.Generic;
using System.Linq;
using NpcVisual = Radicle.Interop.NpcVisual;

namespace OpenCommonwealth;

public sealed record NpcClipSet(string? Idle, string? Walk = null, string? Run = null, string? TurnLeft = null, string? TurnRight = null)
{
    public const string WalkRole = "walk";
    public const string RunRole = "run";
    public const string TurnLeftRole = "turn_left";
    public const string TurnRightRole = "turn_right";

    /* Constraint: Radicle's clip role table never emits furniture roles; furniture clips come per arrival from FurnitureClipSource, so these stay null. */
    public const string SitRole = "sit";
    public const string SleepRole = "sleep";
    public const string UseRole = "use";

    public const string SourceKey = "source";

    public string? Sit { get; init; }
    public string? Sleep { get; init; }
    public string? Use { get; init; }
    public string? Source { get; init; }
    public string? Attack { get; init; }
    public string? Stagger { get; init; }

    public const string PlainIdleRole = "idle";
    public const string PlainTurnLeftRole = "turn_left_90";
    public const string PlainTurnRightRole = "turn_right_90";

    public static NpcClipSet FromVisual(NpcVisual visual) => new(visual.IdleClipEntry);

    /* Constraint: the idle Radicle's NPC visual names wins; the 180 degree turn roles are not used yet. */
    public static NpcClipSet FromRoles(string? idle, IEnumerable<PlainClipRole> roles)
    {
        var set = new NpcClipSet(string.IsNullOrEmpty(idle) ? null : idle);
        foreach (var role in roles)
        {
            if (string.IsNullOrEmpty(role.Entry)) continue;
            set = role.Role switch
            {
                PlainIdleRole when set.Idle == null => set with { Idle = role.Entry },
                WalkRole => set with { Walk = role.Entry },
                RunRole => set with { Run = role.Entry },
                PlainTurnLeftRole => set with { TurnLeft = role.Entry },
                PlainTurnRightRole => set with { TurnRight = role.Entry },
                SitRole => set with { Sit = role.Entry },
                SleepRole => set with { Sleep = role.Entry },
                UseRole => set with { Use = role.Entry },
                NpcClipRoles.AttackRole => set with { Attack = role.Entry },
                NpcClipRoles.StaggerRole => set with { Stagger = role.Entry },
                _ => set,
            };
        }
        return set;
    }

    public bool Loops(string entry) =>
        new[] { Idle, Walk, Run, Sit, Sleep, Use }.Any(e => string.Equals(e, entry, StringComparison.OrdinalIgnoreCase));

    /* Constraint: a rig with a run clip and no walk clip (the robot) has one forward gait, so it fills the walk slot that NpcLocomotion and NavWalker speed read. */
    public NpcClipSet PromoteRunToWalk() => string.IsNullOrEmpty(Walk) && !string.IsNullOrEmpty(Run) ? this with { Walk = Run, Run = null } : this;

    public static readonly string[] RoleNames = [WalkRole, RunRole, TurnLeftRole, TurnRightRole, SitRole, SleepRole, UseRole];

    public bool HasLocomotion => !string.IsNullOrEmpty(Walk) || !string.IsNullOrEmpty(Run);

    public IEnumerable<string> Entries =>
        new[] { Idle, Walk, Run, TurnLeft, TurnRight, Sit, Sleep, Use, Attack, Stagger }.OfType<string>().Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    public string Serialize() =>
        string.Join('\n', new[] { (WalkRole, Walk), (RunRole, Run), (TurnLeftRole, TurnLeft), (TurnRightRole, TurnRight), (SitRole, Sit), (SleepRole, Sleep), (UseRole, Use), (NpcClipRoles.AttackRole, Attack), (NpcClipRoles.StaggerRole, Stagger) }
            .Where(r => !string.IsNullOrEmpty(r.Item2)).Select(r => $"{r.Item1}={r.Item2}")
            .Concat(string.IsNullOrEmpty(Source) ? [] : [$"{SourceKey}={Source}"]));

    public static NpcClipSet Parse(string? idle, string? serialized)
    {
        var set = new NpcClipSet(string.IsNullOrEmpty(idle) ? null : idle);
        foreach (var line in (serialized ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || eq == line.Length - 1) continue;
            string entry = line[(eq + 1)..].Trim();
            set = line[..eq].Trim() switch
            {
                WalkRole => set with { Walk = entry },
                RunRole => set with { Run = entry },
                TurnLeftRole => set with { TurnLeft = entry },
                TurnRightRole => set with { TurnRight = entry },
                SitRole => set with { Sit = entry },
                SleepRole => set with { Sleep = entry },
                UseRole => set with { Use = entry },
                NpcClipRoles.AttackRole => set with { Attack = entry },
                NpcClipRoles.StaggerRole => set with { Stagger = entry },
                SourceKey => set with { Source = entry },
                _ => set,
            };
        }
        return set;
    }
}
