using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Character;

public readonly record struct IdiotSavantProc(int Rank, double Multiplier, double XpAmount, bool ActivatedKillBuff);

public sealed class IdiotSavantState
{
    public const string SectionName = "player.xp_buffs.json";
    private const string Rank3RemainingKey = "rank3Remaining";
    private const string LoversRemainingKey = "loversRemaining";
    private const string LoversRemainingHoursKey = "loversRemainingHours";

    public const double Rank1Multiplier = 3.0;
    public const double Rank2Multiplier = 5.0;
    public const double Rank3Multiplier = 5.0;
    public const double Rank3KillBuffMultiplier = 3.0;
    public const double Rank3KillBuffSeconds = 60.0;
    public const double LoversEmbraceBonusMultiplier = 1.15;
    public const double LoversEmbraceDurationSeconds = 8.0 * 3600.0;
    public const double LoversEmbraceDurationGameHours = 8.0;

    private double _rank3BuffEndsAt = double.NegativeInfinity;
    private double _loversEmbraceEndsAt = double.NegativeInfinity;
    private double _loversEmbraceEndsAtGameHours = double.NegativeInfinity;

    public static IdiotSavantState Current { get; } = new();

    public bool IsKillBuffActive(double nowSeconds) =>
        double.IsFinite(nowSeconds) && nowSeconds < _rank3BuffEndsAt;

    public bool IsLoversEmbraceActive(double nowSeconds) =>
        double.IsFinite(nowSeconds) && nowSeconds < _loversEmbraceEndsAt;

    public bool IsLoversEmbraceActiveAtGameHours(double nowGameHours) =>
        double.IsFinite(nowGameHours) && nowGameHours < _loversEmbraceEndsAtGameHours;

    public double KillBuffRemainingSeconds(double nowSeconds) =>
        IsKillBuffActive(nowSeconds) ? _rank3BuffEndsAt - nowSeconds : 0.0;

    public double LoversEmbraceRemainingSeconds(double nowSeconds) =>
        IsLoversEmbraceActive(nowSeconds) ? _loversEmbraceEndsAt - nowSeconds : 0.0;

    public double LoversEmbraceRemainingGameHours(double nowGameHours) =>
        IsLoversEmbraceActiveAtGameHours(nowGameHours) ? _loversEmbraceEndsAtGameHours - nowGameHours : 0.0;

    public bool HasActiveBuff(double nowSeconds, double nowGameHours = double.NaN) =>
        IsKillBuffActive(nowSeconds) || IsLoversEmbraceActive(nowSeconds) || IsLoversEmbraceActiveAtGameHours(nowGameHours);

    public IReadOnlyDictionary<string, byte[]> Sections(double nowSeconds, double nowGameHours = double.NaN)
    {
        var rank3 = KillBuffRemainingSeconds(nowSeconds);
        var lovers = LoversEmbraceRemainingSeconds(nowSeconds);
        var loversHours = LoversEmbraceRemainingGameHours(nowGameHours);
        if (rank3 <= 0.0 && lovers <= 0.0 && loversHours <= 0.0) return new Dictionary<string, byte[]>();
        var row = new JsonObject();
        if (rank3 > 0.0) row[Rank3RemainingKey] = rank3;
        if (lovers > 0.0) row[LoversRemainingKey] = lovers;
        if (loversHours > 0.0) row[LoversRemainingHoursKey] = loversHours;
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(row.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections, double nowSeconds, double nowGameHours = double.NaN)
    {
        var nextRank3 = double.NegativeInfinity;
        var nextLovers = double.NegativeInfinity;
        var nextLoversHours = double.NegativeInfinity;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var row = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("xp buffs are not an object");
                var rank3 = ReadRemaining(row, Rank3RemainingKey);
                var lovers = ReadRemaining(row, LoversRemainingKey);
                var loversHours = ReadRemaining(row, LoversRemainingHoursKey);
                if (double.IsFinite(nowSeconds))
                {
                    if (rank3 > 0.0) nextRank3 = nowSeconds + rank3;
                    if (lovers > 0.0) nextLovers = nowSeconds + lovers;
                }
                if (double.IsFinite(nowGameHours) && loversHours > 0.0)
                    nextLoversHours = nowGameHours + loversHours;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("xp buffs are malformed", ex);
            }
        }
        _rank3BuffEndsAt = nextRank3;
        _loversEmbraceEndsAt = nextLovers;
        _loversEmbraceEndsAtGameHours = nextLoversHours;
    }

    private static double ReadRemaining(JsonObject row, string key)
    {
        if (!row.TryGetPropertyValue(key, out var node) || node is null) return 0.0;
        var value = node.GetValue<double>();
        if (!double.IsFinite(value) || value < 0.0) throw new FormatException($"xp buff '{key}' is invalid");
        return value;
    }

    public void ActivateRank3KillBuff(double nowSeconds, double durationSeconds = Rank3KillBuffSeconds)
    {
        if (!double.IsFinite(nowSeconds) || !double.IsFinite(durationSeconds) || durationSeconds <= 0.0) return;
        _rank3BuffEndsAt = nowSeconds + durationSeconds;
    }

    public void ActivateLoversEmbrace(double nowSeconds, double durationSeconds = LoversEmbraceDurationSeconds)
    {
        if (!double.IsFinite(nowSeconds) || !double.IsFinite(durationSeconds) || durationSeconds <= 0.0) return;
        _loversEmbraceEndsAt = nowSeconds + durationSeconds;
    }

    public void ActivateLoversEmbraceGameHours(double nowGameHours, double durationGameHours = LoversEmbraceDurationGameHours)
    {
        if (!double.IsFinite(nowGameHours) || !double.IsFinite(durationGameHours) || durationGameHours <= 0.0) return;
        _loversEmbraceEndsAt = double.NegativeInfinity;
        _loversEmbraceEndsAtGameHours = nowGameHours + durationGameHours;
    }

    public void Clear()
    {
        _rank3BuffEndsAt = double.NegativeInfinity;
        _loversEmbraceEndsAt = double.NegativeInfinity;
        _loversEmbraceEndsAtGameHours = double.NegativeInfinity;
    }

    // Matches Fallout 4's inverse Intelligence curve: 11% at INT 1 down to 1% at INT 11+.
    public static double ProcChanceForIntelligence(double intelligence)
    {
        if (!double.IsFinite(intelligence)) return 0.01;
        var clamped = Math.Clamp(Math.Floor(intelligence), 1.0, 11.0);
        return Math.Clamp((12.0 - clamped) / 100.0, 0.01, 0.11);
    }

    public static double MultiplierForRank(int rank)
    {
        if (rank >= 3) return Rank3Multiplier;
        if (rank == 2) return Rank2Multiplier;
        if (rank == 1) return Rank1Multiplier;
        return 1.0;
    }

    public double ApplyLoversEmbrace(double amount, double nowSeconds) =>
        amount > 0.0 && IsLoversEmbraceActive(nowSeconds) ? amount * LoversEmbraceBonusMultiplier : amount;

    public double ApplyLoversEmbrace(double amount, double nowSeconds, double nowGameHours) =>
        amount > 0.0 && (IsLoversEmbraceActiveAtGameHours(nowGameHours) || IsLoversEmbraceActive(nowSeconds))
            ? amount * LoversEmbraceBonusMultiplier
            : amount;

    public double ApplyKillBuff(double amount, double nowSeconds) =>
        amount > 0.0 && IsKillBuffActive(nowSeconds) ? amount * Rank3KillBuffMultiplier : amount;

    public double ResolveExperience(
        double baseAmount,
        int idiotSavantRank,
        double intelligence,
        double roll01,
        double nowSeconds,
        bool isKill,
        out IdiotSavantProc? proc) =>
        ResolveExperience(baseAmount, idiotSavantRank, intelligence, roll01, nowSeconds, isKill, out proc, nowGameHours: double.NaN);

    public double ResolveExperience(
        double baseAmount,
        int idiotSavantRank,
        double intelligence,
        double roll01,
        double nowSeconds,
        bool isKill,
        out IdiotSavantProc? proc,
        double nowGameHours)
    {
        proc = null;
        if (!double.IsFinite(baseAmount) || baseAmount <= 0.0) return 0.0;
        var amount = ApplyLoversEmbrace(baseAmount, nowSeconds, nowGameHours);
        if (isKill)
            amount = ApplyKillBuff(amount, nowSeconds);

        if (idiotSavantRank <= 0 || !double.IsFinite(roll01))
            return amount;

        var chance = ProcChanceForIntelligence(intelligence);
        if (roll01 < chance)
        {
            var mult = MultiplierForRank(idiotSavantRank);
            var scaled = amount * mult;
            var activatedBuff = idiotSavantRank >= 3 && !isKill;
            if (activatedBuff)
                ActivateRank3KillBuff(nowSeconds);
            proc = new IdiotSavantProc(idiotSavantRank, mult, scaled, activatedBuff);
            return scaled;
        }
        return amount;
    }
}
