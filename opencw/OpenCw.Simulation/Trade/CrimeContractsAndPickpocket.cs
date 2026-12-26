using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class CrimeFactionOverrides
{
    private readonly Dictionary<string, string?> _rows = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _rows.Count == 0;

    public IReadOnlyDictionary<string, string?> Rows => _rows;

    public void Set(string actor, string? faction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        _rows[actor] = string.IsNullOrWhiteSpace(faction) ? null : faction;
    }

    public bool TryGet(string actor, out string? faction)
    {
        faction = null;
        return !string.IsNullOrWhiteSpace(actor) && _rows.TryGetValue(actor, out faction);
    }

    public void Clear() => _rows.Clear();

    public void ReplaceWith(CrimeFactionOverrides other)
    {
        var rows = other._rows.ToArray();
        _rows.Clear();
        foreach (var (actor, faction) in rows) _rows[actor] = faction;
    }

    public JsonArray ToJson() => new(_rows.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
    {
        var row = new JsonObject { ["actor"] = pair.Key };
        if (pair.Value is { } faction) row["faction"] = faction;
        return (JsonNode)row;
    }).ToArray());

    public void LoadJson(JsonNode node)
    {
        if (node is not JsonArray array) throw new FormatException("crime faction overrides are not an array");
        var loaded = new CrimeFactionOverrides();
        foreach (var row in array)
        {
            var actor = row?["actor"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(actor)) throw new FormatException("crime faction override row is malformed");
            loaded.Set(actor, row!["faction"]?.GetValue<string>());
        }
        ReplaceWith(loaded);
    }
}

public enum CrimeKind { Theft, Pickpocket, Trespass, Attack, Murder }

public sealed record CrimeEvent(CrimeKind Kind, string Owner, string? Faction, string Item, int Count, int Value, bool Witnessed, string Ref)
{
    public int Gold { get; init; }

    public int? Day { get; init; }
}

public sealed record FactionCrime(int Nonviolent, int Violent, int WitnessedValue, int UnwitnessedValue)
{
    public int Bounty => (int)Math.Min((long)Nonviolent + Violent, int.MaxValue);
}

public interface ICrimeFacts
{
    string? FactionOf(string owner);

    int ValueOf(string item);

    double? StealMultiplier { get; }

    double? StealMultiplierFor(string faction) => StealMultiplier;

    CrimeSettings? Settings => null;

    int? PickpocketCrimeGold(string faction) => null;

    bool FactionDismisses(string faction, CrimeKind kind, string victim) => false;

    bool SidesWith(string witnessFaction, string victim) => true;

    bool Forgives(string judge, CrimeKind kind, string victim, int amount, string target) => false;

    bool Allied(string witnessFaction, string faction) => false;

    int? CommentLimit => null;

    int? AngryDays => null;

    bool? TracksCrime(string faction) => null;

    CrimeFactionValues? FactionValues(string faction) => null;

    int? EscapeCrimeGold(string faction) => null;

    bool AttackOnSight(string faction) => false;

    int? EnemyCoolDownHours => null;

    double? KillWitnessSeconds => null;

    double? YieldSeconds => null;

    double? YieldRetrySeconds => null;

    int? MinValueGold => Settings?.MinValue;

    int? MaxGuardPursuit => null;

    int? CrimeGoldPerJailDay => null;

    bool IsGuard(string actorRef) => true;
}

public sealed record CrimeSettings(int? Attack, int? Murder, int? Pickpocket, int? Trespass, int? StealHorse, int? MinValue, int? Escape);

public sealed record CrimeFactionValues(int? Attack, int? Murder, int? Pickpocket, int? Trespass);

public enum GuardAlarm { None, Confront, AttackOnSight }

public sealed record GuardAlarmPlan(
    string Faction,
    IReadOnlyList<string> AlarmedRefs,
    IReadOnlyList<string> WitnessRefs,
    bool AttackOnSight,
    int CrimeGold)
{
    public IReadOnlyList<string> PursuingGuards { get; init; } = [];

    public IReadOnlyList<string> FleeingCivilians { get; init; } = [];

    public string? ConfrontingGuard { get; init; }

    public bool TransferredToFaction { get; init; }
}

public sealed record CrimeJailSentence(string Faction, int BountyCleared, int DaysServed, int StolenValueConfiscated, bool RealJail);

public enum BountyOutcome { NoBounty, Paid, Insufficient, Escaped }

public sealed record BountySettlement(BountyOutcome Outcome, int Paid, int Remaining);

public sealed record WitnessCandidate(
    string Ref, bool Alive, bool Asleep, double Distance, double SightRange, bool LineOfSight, string? CrimeFaction)
{
    public IReadOnlyList<string> Factions { get; init; } = [];

    public bool PlayerUnnoticed { get; init; }

    public bool IsGuard { get; init; } = true;
}

public interface IWitnessSource
{
    IReadOnlyList<WitnessCandidate> Candidates();

    IReadOnlyList<WitnessCandidate> Helpers(string raiser) => [];
}

public static class WitnessRules
{
    public static bool Sees(WitnessCandidate candidate, CrimeKind kind) =>
        candidate.Alive && !candidate.Asleep && candidate.LineOfSight && candidate.Distance <= candidate.SightRange
        && !string.IsNullOrWhiteSpace(candidate.CrimeFaction) && !(kind is CrimeKind.Theft or CrimeKind.Murder && candidate.PlayerUnnoticed);
}

public sealed record PickpocketSettings(
    float ActorSkillBase = 50,
    float ActorSkillMult = 5,
    float TargetSkillBase = 0,
    float TargetSkillMult = -5,
    float AmountBase = 0,
    float AmountMult = -0.25f,
    float WeightBase = 0,
    float WeightMult = -0.5f,
    float MinChance = 5,
    float MaxChance = 95,
    float PlantChanceMult = 1)
{
    public const string FloatPath = "GMST\\FloatValue";

    public static PickpocketSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = new PickpocketSettings();
        return new PickpocketSettings(
            Value(reader, "fPickPocketActorSkillBase", d.ActorSkillBase),
            Value(reader, "fPickPocketActorSkillMult", d.ActorSkillMult),
            Value(reader, "fPickPocketTargetSkillBase", d.TargetSkillBase),
            Value(reader, "fPickPocketTargetSkillMult", d.TargetSkillMult),
            Value(reader, "fPickPocketAmountBase", d.AmountBase),
            Value(reader, "fPickPocketAmountMult", d.AmountMult),
            Value(reader, "fPickPocketWeightBase", d.WeightBase),
            Value(reader, "fPickPocketWeightMult", d.WeightMult),
            Value(reader, "fPickPocketMinChance", d.MinChance),
            Value(reader, "fPickPocketMaxChance", d.MaxChance),
            Value(reader, "fPickPocketPlantChanceMult", d.PlantChanceMult));
    }

    public static float Value(IRecordReader reader, string editorId, float fallback) => GmstSettings.Float(reader, editorId, fallback);
}

public static class PickpocketFormula
{
    public const int RollCount = 100;

    public static int Chance(
        PickpocketSettings s, float thiefAgility, float targetPerception, int value, float weight, bool placing, Func<float, float>? perk = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        var chance = s.TargetSkillMult * targetPerception + s.TargetSkillBase + s.ActorSkillMult * thiefAgility + s.ActorSkillBase
            + (float)value * s.AmountMult + s.AmountBase + s.WeightMult * weight + s.WeightBase;
        if (perk is not null) chance = perk(chance);
        if (placing) chance *= s.PlantChanceMult;
        if (!(chance <= s.MaxChance)) chance = s.MaxChance;
        else if (chance < s.MinChance) chance = s.MinChance;
        var whole = (int)chance;
        return whole + (chance - whole >= 0.5f ? 1 : 0);
    }

    public static int StolenValue(int unitValue, int count) => (int)Math.Clamp((long)unitValue * Math.Max(count, 0), 1L, int.MaxValue);

    public static float StolenWeight(double unitWeight, int count) => (float)(unitWeight * Math.Max(count, 0));

    public static bool Succeeds(int chance, int roll) => roll < chance;
}

public enum PickpocketOffer
{
    NotOffered,
    AlreadyCaught,
    Open,
}

public sealed record PickpocketTarget(
    int LifeState,
    int KnockState,
    bool RaceAllows,
    bool AliasForbids,
    bool AngryWithPlayer,
    bool AlreadyCaught,
    bool IsMount,
    bool IsGhost = false,
    bool IsPlayerTeammate = false,
    bool IsInvulnerable = false);

public static class PickpocketRules
{
    public const int DeadLifeState = 2;

    public static bool AllowsPickpocket(PickpocketTarget t) =>
        t.LifeState != DeadLifeState && t.RaceAllows && !t.AliasForbids;

    public static bool KnockedOut(PickpocketTarget t) =>
        NpcStates.KnockedOut(t.KnockState);

    public static PickpocketOffer Offer(PickpocketTarget t, bool playerSneaking)
    {
        if (!playerSneaking || t.IsMount || t.IsGhost || t.IsPlayerTeammate || !AllowsPickpocket(t)) return PickpocketOffer.NotOffered;
        return t.AngryWithPlayer || (t.AlreadyCaught && !KnockedOut(t)) ? PickpocketOffer.AlreadyCaught : PickpocketOffer.Open;
    }
}

public static class PickpocketSkills
{
    public const int MaxTemplateHops = 8;

    public static float? Resolve(Func<FormKey, float?> stored, Func<FormKey, FormKey?> statsOwner, FormKey npc)
    {
        var current = npc;
        for (var hop = 0; ; hop++)
        {
            var own = stored(current);
            if (own > 0) return own;
            if (statsOwner(current) is not { } next) return null;
            if (next.Equals(current)) return own;
            if (hop == MaxTemplateHops) return null;
            current = next;
        }
    }
}
