using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public static class SpeechSubtypes
{
    public const string Attack = "ATCK";
    public const string Flee = "FLEE";
    public const string Bleedout = "BLED";
    public const string Taunt = "TAUT";
    public const string Grenade = "THGR";
    public const string AllyKilled = "ALKL";
    public const string Pickpocket = "PICC";
    public const string Theft = "STEA";
    public const string Trespass = "TRES";
    public const string Hit = "HIT_";
    public const string Death = "DETH";
    public const string NormalToCombat = "NOTC";
    public const string NormalToAlert = "NOTA";
    public const string NormalToLost = "NOTL";
    public const string AlertToNormal = "ALTN";
    public const string AlertToCombat = "ALTC";
    public const string AlertIdle = "ALIL";
    public const string CombatToNormal = "COTN";
    public const string CombatToLost = "COLO";
    public const string LostToNormal = "LOTN";
    public const string LostToCombat = "LOTC";
    public const string LostIdle = "LOIL";

    private static readonly HashSet<string> Situational = new(StringComparer.Ordinal)
    {
        "ATCK", "POAT", "BASH", "HIT_", "FLEE", "BLED", "AVTH", "DETH", "BLOC", "TAUT", "THGR", "ALKL",
        "ORFB", "ORAV", "ORFL", "ORTC", "FLBK", "RQST", "BGST", "ACYI", "PICC", "ASSA", "MURD", "MUNC", "STFN", "STEA", "TRES",
        "ALIL", "LOIL", "NOTA", "NOTC", "NOTL", "ALTN", "ALTC", "COTN", "COLO", "LOTN", "LOTC", "DFDA",
    };

    public static bool IsSituational(string? code) => code is not null && Situational.Contains(code);
}

// Requires: At wraps one synchronous line selection on the thread that runs it.
public static class SpeechAim
{
    [ThreadStatic] private static string? _code;

    public static string? Code => _code;

    /* Without an aim, a situational topic is offered only when it is a legacy shout or the caller names it. */
    public static bool Wants(FormKey topic, string? subtype, PackageTopic? named) =>
        Code is { } aimed
            ? subtype == aimed
            : !SpeechSubtypes.IsSituational(subtype) || BarkKindRules.IsShoutCode(subtype)
                || named is not null && (named.Form == topic || named.Subtype == subtype);

    public static IDisposable At(string code)
    {
        var outer = _code;
        _code = code;
        return new Restore(outer);
    }

    private sealed class Restore(string? outer) : IDisposable
    {
        public void Dispose() => _code = outer;
    }
}

/* States are the game's combat states: 0 not in combat, 1 fighting, 2 searching. */
public static class DetectionLines
{
    public static int GroupState(IEnumerable<int> members)
    {
        var state = 0;
        foreach (var member in members)
        {
            if (member == 1) return 1;
            if (member == 2) state = 2;
        }
        return state;
    }

    /* A member that just joined is left out of the earlier state of a group that was there before it. */
    public static int Before(IReadOnlyCollection<int> others, int own, bool joined) =>
        GroupState(joined && others.Count > 0 ? others : others.Append(own));

    public static string? For(int before, int after, bool lost, bool noticed, bool detected, bool attacked) => (before, after) switch
    {
        (0, 1) => lost ? SpeechSubtypes.NormalToLost : noticed ? SpeechSubtypes.NormalToCombat : SpeechSubtypes.NormalToAlert,
        (1, 2) => detected ? SpeechSubtypes.CombatToLost : null,
        (2, 1) => detected ? SpeechSubtypes.LostToCombat : SpeechSubtypes.AlertToCombat,
        (2, 0) => detected || attacked ? SpeechSubtypes.LostToNormal : SpeechSubtypes.AlertToNormal,
        _ => null,
    };

    public static string Searching(bool detected, bool attacked) => detected || attacked ? SpeechSubtypes.LostIdle : SpeechSubtypes.AlertIdle;
}

public static class SpeechGroups
{
    /* others fight the member's target. It takes the first of their keys that none of its enemies holds. */
    public static string KeyFor<T>(T member, IReadOnlyList<T> others, Func<T, string> keyOf, Func<T, T, bool> enemies, string own)
    {
        var taken = others.Where(other => enemies(member, other)).Select(keyOf).ToHashSet(StringComparer.Ordinal);
        if (others.Select(keyOf).FirstOrDefault(key => !taken.Contains(key)) is { } open) return open;
        while (taken.Contains(own)) own += "+";
        return own;
    }
}

public sealed record CombatSpeechRule(string? Elapsed, string DistanceMult, bool Interrupts);

// Invariant: a request supersedes its speaker's earlier ones only once it has a line to play.
public sealed class SpeechTurns
{
    private sealed class Turn
    {
        public HashSet<int> Asked { get; } = new();
        public double Until { get; set; }
    }

    private readonly Dictionary<string, Turn> _turns = new(StringComparer.OrdinalIgnoreCase);

    public void Ask(string speaker, int serial)
    {
        if (!_turns.TryGetValue(speaker, out var turn)) _turns[speaker] = turn = new Turn();
        turn.Asked.Add(serial);
    }

    public bool Talking(string speaker, double now) =>
        _turns.TryGetValue(speaker, out var turn) && (turn.Asked.Count > 0 || now < turn.Until);

    public bool Current(string speaker, int serial) =>
        _turns.TryGetValue(speaker, out var turn) && turn.Asked.Contains(serial);

    public void Play(string speaker, int serial, double until)
    {
        if (!_turns.TryGetValue(speaker, out var turn)) return;
        turn.Asked.RemoveWhere(asked => asked <= serial);
        turn.Until = until;
    }

    public void Drop(string speaker, int serial)
    {
        if (_turns.TryGetValue(speaker, out var turn)) turn.Asked.Remove(serial);
    }

    public void Clear() => _turns.Clear();
}

public sealed class CombatSpeechGate(Func<string, double?> setting)
{
    public const string DetectionElapsed = "fCombatDetectionDialogue";
    public const string DetectionIdleElapsed = "fCombatDetectionDialogueIdle";
    public const string TauntElapsed = "fCombatDialogueTaunt";
    public const string TauntRetryMin = "fCombatDialogueTauntMinRetryTime";
    public const string TauntRetryMax = "fCombatDialogueTauntMaxRetryTime";

    private readonly Dictionary<string, double?> _settings = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Owner, string Code), (long Id, double Until)> _held = new();
    private static long _reservations;

    public static CombatSpeechRule? RuleOf(string code) => code switch
    {
        SpeechSubtypes.Attack => Rule("Attack", "Attack"),
        SpeechSubtypes.Hit => Rule("Standard", "Hit", interrupts: true),
        SpeechSubtypes.Flee => Rule("Flee", "Flee"),
        SpeechSubtypes.Bleedout => Rule("BleedOut", "Bleedout", interrupts: true),
        SpeechSubtypes.Taunt => Rule("Taunt", "Taunt"),
        SpeechSubtypes.Grenade => Rule("Standard", "Standard"),
        SpeechSubtypes.AllyKilled => Rule("AllyKilled", "AllyKilled"),
        SpeechSubtypes.Death => new(null, "fCombatDialogueDeathDistanceMult", true),
        SpeechSubtypes.Pickpocket or SpeechSubtypes.Theft or SpeechSubtypes.Trespass => Rule("Standard", "Standard", interrupts: true),
        SpeechSubtypes.NormalToCombat or SpeechSubtypes.NormalToAlert or SpeechSubtypes.NormalToLost
            or SpeechSubtypes.AlertToNormal or SpeechSubtypes.AlertToCombat or SpeechSubtypes.CombatToNormal
            or SpeechSubtypes.CombatToLost or SpeechSubtypes.LostToNormal or SpeechSubtypes.LostToCombat => Detection(DetectionElapsed),
        SpeechSubtypes.AlertIdle or SpeechSubtypes.LostIdle => Detection(DetectionIdleElapsed),
        _ => null,
    };

    private static CombatSpeechRule Detection(string elapsed) => new(elapsed, "fCombatDialogueStandardDistanceMult", false);

    private static CombatSpeechRule Rule(string elapsed, string distance, bool interrupts = false) =>
        new("fCombatDialogue" + elapsed, "fCombatDialogue" + distance + "DistanceMult", interrupts);

    public static bool MayStart(string code, bool talking) => !talking || RuleOf(code)?.Interrupts == true;

    public bool Ready(string owner, string code, double now) =>
        !_held.TryGetValue((owner, code), out var held) || now >= held.Until;

    // Invariant: a cooldown that cannot be read refuses the line, so a line is never repeated without limit.
    public bool TryTake(string owner, string code, double now, double roll) => TryTake(owner, code, now, roll, out _);

    public bool TryTake(string owner, string code, double now, double roll, out long reservation)
    {
        reservation = 0;
        if (RuleOf(code) is not { } rule || !Ready(owner, code, now)) return false;
        if (rule.Elapsed is null) return true;
        if (Seconds(rule.Elapsed, roll) is not { } seconds) return false;
        reservation = ++_reservations;
        _held[(owner, code)] = (reservation, now + seconds);
        return true;
    }

    public void Cancel(string owner, string code, long reservation)
    {
        if (_held.TryGetValue((owner, code), out var held) && held.Id == reservation) _held.Remove((owner, code));
    }

    public double? Seconds(string elapsed, double roll) => Seconds(elapsed + "MinElapsedTime", elapsed + "MaxElapsedTime", roll);

    public double? Seconds(string minName, string maxName, double roll)
    {
        if (Value(minName) is not { } min || Value(maxName) is not { } max)
            return null;
        return min + Math.Max(0, max - min) * Math.Clamp(roll, 0, 1);
    }

    public bool Audible(string code, double distance, double? maxAttenuation)
    {
        if (RuleOf(code) is not { } rule) return false;
        return maxAttenuation is not { } max || Value(rule.DistanceMult) is not { } mult || distance <= max * mult;
    }

    public double? Value(string name)
    {
        if (!_settings.TryGetValue(name, out var value))
            _settings[name] = value = setting(name);
        return value;
    }
}
