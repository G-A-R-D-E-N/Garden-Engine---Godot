using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class NpcSnapshots
{
    public const string RaceFlagsPath = RaceView.FlagsPath;

    internal static Func<Node3D, bool> SleepProbe { get; set; } = _ => false;

    /* Requires: main thread; the race, ghost and loot reads reuse a held record read lock or take it. In combat = held aggro (ActorDetection only sets it for an enemy that sees the player); race flags are read for every living actor (the Talk gate), the ghost flag only while sneaking, items only for the dead, teammate from the SetPlayerTeammate native set or a companion roster member (not saved in the flag set); essential-down, knock, mount and rider from ActorCombat's ActorState (not saved, no puppet without one reads as neutral). */
    public static NpcSnapshot Read(Node3D reference, bool playerSneaking = false)
    {
        bool valid = GodotObject.IsInstanceValid(reference);
        bool alive = valid && NpcPuppetMeta.IsAlive(reference);
        bool enabled = valid && NpcPuppetMeta.IsEnabled(reference);
        string refKey = string.Empty;
        if (valid)
        {
            using var refKeyMeta = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
            refKey = refKeyMeta.AsString();
        }
        var state = valid ? ActorCombat.Of(reference)?.State : null;
        var detection = valid ? reference.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) : null;
        var inCombat = detection?.AggroTarget is not null;
        var angryWithPlayer = inCombat && string.Equals(detection?.AggroTarget, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);
        return new NpcSnapshot(
            alive,
            enabled,
            inCombat,
            valid && SleepProbe(reference),
            () => DeadHasItems(reference),
            alive ? RaceFlags(reference) : null,
            ContainerLedger.Current.IsCaught(refKey),
            alive && playerSneaking && Ghost(reference),
            ContainerLedger.Current.Companions.IsTeammate(refKey, valid && ScriptRuntimeAccess.Of(reference)?.Teammates.IsTeammate(refKey) == true),
            EssentialDown: state?.IsEssentialDown == true,
            CanSpeakToEssentialDown: state?.CanSpeakWhenDown == true || ContainerLedger.Current.Companions.IsCompanion(refKey),
            KnockState: (int)(state?.Knock ?? ActorKnock.Normal),
            IsMount: state?.IsMount == true,
            HasRider: state?.Rider is not null,
            AngryWithPlayer: angryWithPlayer,
            Invulnerable: state?.EffectiveProtection == ActorProtection.Invulnerable);
    }

    public static bool Asleep(ActivePackage? package, PackagePhase phase) => package?.Kind == PackageProcedureKind.Sleep && phase == PackagePhase.Holding;

    public static string BaseKeyOf(Node3D reference) => GodotObject.IsInstanceValid(reference) ? NpcPuppetMeta.BaseKeyOf(reference) : string.Empty;

    private static bool DeadHasItems(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference)) return false;
        using var refKeyMeta = reference.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
        string refKey = refKeyMeta.AsString();
        string baseKey = BaseKeyOf(reference);
        var level = ActorCombat.Of(reference)?.State.LootLevel(PlayerLevelSource.Current) ?? PlayerLevelSource.Current;
        var runtime = PapyrusRuntime.Find(reference);
        return PlayRecordAccess.TryReadRecords(
            records => ActorLoot.HasItems(
                new RadicleNpcInventoryRecords(records, level, true,
                    LeveledSpawnHost.Current, LeveledSpawnHost.Hours)
                {
                    SkipWornOnDeath = ContainerLedger.Current.HasOutfitSeeded,
                    IsOutfitWithheld = runtime is not null ? (r, id) => runtime.Equipment.IsOutfitWithheld(r, id) : null,
                },
                ContainerLedger.Current,
                refKey,
                baseKey),
            out var hasItems,
            ex => GD.PushWarning($"NpcSnapshots.DeadHasItems record read failed: {ex.Message}"))
            ? hasItems
            : true;
    }

    /* Constraint: bit 29 of the NPC_ own ACBS flags indicates ghost behavior (unverified against a real plugin); unreadable reads as not a ghost. Requires: main thread; the read reuses a held record read lock. */
    internal static bool Ghost(Node3D reference)
    {
        if (!GameLoader.TryParseKey(BaseKeyOf(reference), out RadicleKey npc)) return false;
        return PlayRecordAccess.TryReadRecords(
            records => records.Winner(npc) is { } record
                && NpcInteraction.IsGhost(records.Environment.NpcGameplay(record).ConfigurationFlags),
            out var ghost,
            ex => GD.PushWarning($"NpcSnapshots.Ghost record read failed: {ex.Message}"))
            && ghost;
    }

    /* Constraint: null (race unknown) reads as not pickpocketable and as talkable; the flags text is parsed as a plain integer like NPC_ TemplateFlags, UNVERIFIED against a real plugin. */
    private static uint? RaceFlags(Node3D reference)
    {
        if (!GameLoader.TryParseKey(BaseKeyOf(reference), out RadicleKey npc)) return null;
        return PlayRecordAccess.TryReadRecords(
            records => RadicleNpcRecords.For(records).FactsOf(npc).Race is { } race
                ? RaceView.Of(records, race)?.Flags
                : null,
            out var flags,
            ex => GD.PushWarning($"NpcSnapshots.RaceFlags record read failed: {ex.Message}"))
            ? flags
            : null;
    }
}
