using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal static class NpcWornEffects
{
    private const int NewActorsPerPoll = 4;

    private const ulong RetryMilliseconds = 5000;

    private sealed record Worn(string Equipped, IReadOnlyList<EquippedArmor> Pieces, bool Affects, ulong RetryAt);

    private static readonly Dictionary<string, Worn> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;

    public static void Sync()
    {
        if (OpenCommonwealth.Lighting.EnvironmentController.Active is not { } environment || PapyrusRuntime.Find(environment) is not { } runtime) return;
        if (_session != GameLoader.SessionId)
        {
            _session = GameLoader.SessionId;
            Cache.Clear();
        }
        var budget = NewActorsPerPoll;
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (ActorCombat.Of(actor.Node) is not { } combat) continue;
            if (combat.State.IsDead)
            {
                if (!Cache.Remove(actor.RefKey)) continue;
                combat.State.EnchantedResistance = null;
                runtime.ActiveMagicEffects.DispelAll(actor.RefKey, source => source.StartsWith(WornActiveEffects.SourcePrefix, StringComparison.Ordinal));
                continue;
            }
            var equipped = runtime.Equipment.WornBy(actor.RefKey);
            var signature = actor.NpcKey + "|" + string.Join('|', equipped) + "|-" + string.Join('|', runtime.Equipment.WithheldFrom(actor.RefKey));
            var current = Cache.TryGetValue(actor.RefKey, out var worn) && worn.Equipped == signature && ModsUnchanged(actor.RefKey, worn.Pieces);
            if (current && (Time.GetTicksMsec() < worn!.RetryAt || worn is { RetryAt: 0, Affects: false })) continue;
            var known = current && worn!.RetryAt == 0 ? worn : null;
            if (known is null && budget-- <= 0) continue;
            PlayRecordAccess.TryReadRecords(records => Apply(records, runtime, combat, actor, signature, equipped, known),
                ex => GD.PushWarning($"[Legendary] worn effects on {actor.RefKey} unread: {ex.Message}"));
        }
    }

    private static void Apply(RecordSource records, PapyrusRuntime runtime, ActorCombat combat, ActorIdentity actor, string signature,
        IReadOnlyList<string> equipped, Worn? known)
    {
        var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"[Legendary] worn effects on {actor.RefKey} read failed: {ex.Message}") };
        var pieces = known?.Pieces ?? Pieces(records, reader, runtime, combat, actor, equipped);
        if (pieces is null)
        {
            Cache[actor.RefKey] = new Worn(signature, [], false, Time.GetTicksMsec() + RetryMilliseconds);
            return;
        }
        var puppet = combat.GetParent() as Node3D;
        var self = actor.RefKey;
        var subject = PapyrusActorServiceWiring.Subject(self, runtime.ActiveMagicEffects, runtime.Session?.Services?.ActorState) with
        {
            HealthFraction = who => who == self && combat.State.Health is { } health && combat.State.MaxHealth is { } max && max > 0 ? health / max : null,
            HasKeyword = (who, keyword) => who == self && puppet is not null && FurnitureClipSource.ActorKeywords(puppet) is { } keywords ? keywords.Contains(keyword) : null,
        };
        var enchantments = new List<WornEnchantment>();
        var totals = WornEnchantments.Read(reader, new RecordMagicEffects(reader), pieces,
            WornActiveEffects.Collect(reader, id => RadicleEffectConditions.Read(records, id), subject, enchantments));
        if (reader.FailureCount > 0)
        {
            if (known is null) Cache[self] = new Worn(signature, [], false, Time.GetTicksMsec() + RetryMilliseconds);
            return;
        }
        combat.State.EnchantedResistance = new DamageResistanceProfile(Ballistic: totals.GetValueOrDefault(nameof(TrackedActorValue.DamageResist)),
            Energy: totals.GetValueOrDefault(nameof(TrackedActorValue.EnergyResist)),
            Radiation: totals.GetValueOrDefault(nameof(TrackedActorValue.RadResistExposure)));
        WornActiveEffects.Sync(reader, runtime.ActiveMagicEffects, self, enchantments);
        Cache[self] = new Worn(signature, pieces, totals.Count > 0 || enchantments.Count > 0, 0);
    }

    private static bool ModsUnchanged(string actor, IReadOnlyList<EquippedArmor> pieces) =>
        pieces.All(piece => new ItemState(WeaponHitEffectsHost.ModsOf(actor, piece.Id)).Mods.SequenceEqual(piece.State.Mods, StringComparer.OrdinalIgnoreCase));

    private static EquippedArmor[]? Pieces(RecordSource records, RadicleRecordReader reader, PapyrusRuntime runtime, ActorCombat combat,
        ActorIdentity actor, IReadOnlyList<string> equipped)
    {
        var level = combat.State.LootLevel(PlayerLevelSource.Current);
        var loadout = new RadicleNpcInventoryRecords(records, level, false, LeveledSpawnHost.Current, LeveledSpawnHost.Hours).Loadout(actor.RefKey, actor.NpcKey);
        return loadout?.Outfit.Select(stack => stack.Id).Where(id => !runtime.Equipment.IsOutfitWithheld(actor.RefKey, id)).Concat(equipped)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => reader.Signature(id) == "ARMO")
            .Select(id => new EquippedArmor(id, new ItemState(WeaponHitEffectsHost.ModsOf(actor.RefKey, id)), 0))
            .ToArray();
    }
}
