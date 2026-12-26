using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public sealed class DiseaseLedger
{
    public const string SectionName = "player.diseases.json";

    public static DiseaseLedger Current { get; } = new();

    private readonly Dictionary<string, (string Effect, double RemainingSeconds)> _active = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _active.Count == 0;

    public IReadOnlyCollection<string> Sources => _active.Keys.ToArray();

    public void Record(string source, string effect, double remainingSeconds = double.PositiveInfinity)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        _active[source] = (string.IsNullOrWhiteSpace(effect) ? source : effect, remainingSeconds);
    }

    /// <summary>
    /// Records a hit-based disease (such as Vault 81 Mole Rat Disease) only when the victim
    /// player was directly struck, never when a companion or another co-op teammate was hit.
    /// </summary>
    public bool RecordDirectHitDisease(
        PlayerId victim,
        PlayerId? actualHitPlayer,
        bool hitWasCompanion,
        string source,
        string effect,
        double remainingSeconds = double.PositiveInfinity)
    {
        if (hitWasCompanion || !victim.IsValid || !actualHitPlayer.HasValue || actualHitPlayer.Value != victim)
        {
            return false;
        }
        if (NetSessionController.Active is { IsNetworked: true } net)
        {
            if (!net.Afflictions.RecordDirectHitAffliction(victim, actualHitPlayer, hitWasCompanion, source, effect, remainingSeconds))
            {
                return false;
            }
            if (victim != net.LocalPlayerIdOrPrimary)
            {
                return true;
            }
        }
        Record(source, effect, remainingSeconds);
        return true;
    }

    public bool Remove(string source) => _active.Remove(source);

    public void Clear() => _active.Clear();

    public void SyncFrom(PlayerVitals? vitals)
    {
        if (vitals is null) return;
        _active.Clear();
        var diseases = vitals.ActiveDiseases;
        for (int i = 0; i < diseases.Count; i++)
        {
            var row = diseases[i];
            if (!string.IsNullOrWhiteSpace(row.Source))
                _active[row.Source] = (row.Effect, row.RemainingSeconds);
        }
    }

    public void SyncTo(PlayerVitals? vitals)
    {
        if (vitals is null || _active.Count == 0) return;
        foreach (var (source, info) in _active)
        {
            if (vitals.ActiveDiseases.Any(d => string.Equals(d.Source, source, StringComparison.OrdinalIgnoreCase)))
                continue;
            vitals.AddDisease(source, info.Effect, info.RemainingSeconds);
        }
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (PlayerHealth.Current is { } vitals)
            SyncFrom(vitals);
        if (_active.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonArray();
        foreach (var (source, info) in _active.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var entry = new JsonObject
            {
                ["source"] = source,
                ["effect"] = info.Effect,
                ["infinite"] = double.IsPositiveInfinity(info.RemainingSeconds),
                ["remaining"] = double.IsFinite(info.RemainingSeconds) ? info.RemainingSeconds : 0.0,
            };
            root.Add(entry);
        }
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new Dictionary<string, (string Effect, double RemainingSeconds)>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray
                    ?? throw new FormatException("disease ledger is not a JSON array");
                foreach (var item in root)
                {
                    if (item is not JsonObject obj
                        || obj["source"] is not JsonValue sv || !sv.TryGetValue<string>(out var source) || string.IsNullOrWhiteSpace(source)
                        || obj["effect"] is not JsonValue ev || !ev.TryGetValue<string>(out var effect))
                        throw new FormatException("disease ledger entry is malformed");
                    bool infinite = obj["infinite"] is JsonValue infv && infv.TryGetValue<bool>(out var flag) && flag;
                    double remaining = infinite
                        ? double.PositiveInfinity
                        : obj["remaining"] is JsonValue rv && rv.TryGetValue<double>(out var rem) && double.IsFinite(rem) && rem > 0.0
                            ? rem
                            : double.PositiveInfinity;
                    loaded[source] = (string.IsNullOrWhiteSpace(effect) ? source : effect, remaining);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("disease ledger is malformed: " + ex.Message, ex);
            }
        }
        _active.Clear();
        foreach (var pair in loaded) _active[pair.Key] = pair.Value;
        SyncTo(PlayerHealth.Current);
    }
}

internal static class SurvivalDiseaseHost
{
    public const double SleepBaseChance = 0.04;
    public const double ConsumableBaseChance = 0.025;
    public const double HitBaseChance = 0.03;

    private static bool _installed;
    private static readonly EmptyMagicEffects FallbackEffects = new();

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge.HourPassed += OnHourPassed;
    }

    public static void Uninstall()
    {
        if (!_installed) return;
        _installed = false;
        OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge.HourPassed -= OnHourPassed;
    }

    public static void OnHourPassed(int hours, WaitMode mode)
    {
        if (hours <= 0 || PlayerHealth.Current is not { } vitals) return;
        vitals.Tick(hours * 3600.0);
        if (!GameDifficulty.IsSurvival) return;
        if (mode == WaitMode.Sleep)
        {
            for (int i = 0; i < hours; i++)
                TryRoll(vitals, "survival_sleep_exposure", SleepBaseChance, Random.Shared.NextDouble(), FallbackEffects);
        }
        DiseaseLedger.Current.SyncFrom(vitals);
    }

    public static bool TryContractFromConsumable(PlayerVitals vitals, string source, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records, double roll01)
    {
        if (!GameDifficulty.IsSurvival || vitals is null) return false;
        if (VitalsEffects.CuresDisease(effects, records))
        {
            VitalsEffects.CureDiseases(vitals);
            DiseaseLedger.Current.SyncFrom(vitals);
            return false;
        }
        return TryRoll(vitals, source, ConsumableBaseChance, roll01, records, effects);
    }

    public static bool TryContractFromHit(string attackerKey, double roll01)
    {
        if (!GameDifficulty.IsSurvival || PlayerHealth.Current is not { } vitals) return false;
        return TryRoll(vitals, $"disease_hit:{attackerKey}", HitBaseChance, roll01, FallbackEffects);
    }

    public static bool CureAll()
    {
        bool cured = PlayerHealth.Current is { } vitals && VitalsEffects.CureDiseases(vitals);
        DiseaseLedger.Current.Clear();
        return cured;
    }

    private static bool TryRoll(PlayerVitals vitals, string source, double baseChance, double roll01, IMagicEffectRecords records, IReadOnlyList<ConsumableEffect>? effects = null)
    {
        if (!double.IsFinite(roll01) || roll01 > baseChance) return false;
        double resist = PlayerWeaponRecords.PlayerStatValue("DiseaseResist") ?? 0.0;
        double normalizedRoll = baseChance > 0.0 ? Math.Clamp(roll01 / baseChance, 0.0, 1.0) : 1.0;
        bool contracted = DiseaseSystem.TryContract(vitals, source, effects ?? [], records, resist, normalizedRoll);
        if (contracted) DiseaseLedger.Current.SyncFrom(vitals);
        return contracted;
    }

    private sealed class EmptyMagicEffects : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => null;
    }
}
