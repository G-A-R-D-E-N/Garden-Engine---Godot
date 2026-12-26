using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static class SightSensor
{
    private const string PerceptionValue = "Perception";
    private const string AgilityValue = "Agility";
    private const string SneakValueName = "Sneak";
    private const string InvisibilityValue = "Invisibility";
    private const string DetectWhileSleepingObject = "DetectWhileSleepingKeyword_DO";

    private static readonly Dictionary<(int Session, RadicleKey Npc, string Value), float?> StoredBases = new();

    internal static bool InView(SightRules rules, Node3D observer, Node3D target)
        => SightFormula.InCone(rules, Angle(observer, target));

    internal static float? Strength(ActorIdentity observer, ActorIdentity target, ActorDetection? detection,
        ActorPerception? perception, Godot.Collections.Array<Rid> own)
    {
        if (SleepsBlind(observer.Node)) return 0f;
        if (PerceptionSettings.Sight is not { } rules) return null;
        var self = observer.Node;
        var eye = self.GlobalPosition + Vector3.Up * PerceptionMath.EyeHeight;
        var held = detection?.AggroTarget;
        bool combatTarget = string.Equals(held, target.RefKey, StringComparison.OrdinalIgnoreCase);
        var situation = new SightQuery
        {
            Distance = (float)self.GlobalPosition.DistanceTo(target.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter,
            Angle = Angle(self, target.Node),
            Exterior = ActorPerception.IsExteriorLocation(self),
            TargetIsPlayer = target.Kind == ActorKind.Player,
            CombatTarget = combatTarget,
            Observed = combatTarget && perception?.IsSeeing(target.RefKey) == true,
            InCombat = held is not null,
            Alert = held is not null || perception?.IsAlert == true,
        };
        if (!SightFormula.InRange(rules, situation) || !SightFormula.InCone(rules, situation.Angle)) return 0f;

        bool sneaking = ActorPerception.IsTargetSneaking(target);
        if (SkillValue(observer, PerceptionValue) is not { } perceiving) return null;
        float? hiding = sneaking ? SkillValue(target, AgilityValue) : 0f;
        if (hiding is not { } agility) return null;

        float headHeight = HeadHeight(target.Node);
        var query = WithTarget(situation with { Sneaking = sneaking, Perception = perceiving, Agility = agility },
            observer, target, eye, headHeight);
        if (sneaking && target.Kind == ActorKind.Player && WeaponHitEffectsHost.Perks is { } perks)
            query = SneakPerks.Apply(perks, query, observer.RefKey);
        var reading = SightFormula.Evaluate(rules, query,
            () => HasLine(self, eye, target.Node, headHeight, target.Kind == ActorKind.Player || combatTarget, own));
        return SightFormula.Strength(rules, reading);
    }

    private static SightQuery WithTarget(SightQuery situation, ActorIdentity observer, ActorIdentity target, Vector3 eye, float headHeight)
    {
        var at = target.Node.GlobalPosition;
        var flat = new Vector3(at.X - eye.X, 0, at.Z - eye.Z);
        float speed = target.Node is CharacterBody3D body ? (float)body.Velocity.Length() : 0f;
        float lightDistance = (float)eye.DistanceTo(at + Vector3.Up * PerceptionMath.TargetHeight);
        float invis = LiveValue(target, InvisibilityValue) ?? 0f;
        bool running = speed > FootstepRules.SneakSpeed;
        if (target.Kind == ActorKind.Player)
        {
            invis = Math.Max(invis, (float)WeaponHitEffectsHost.ChameleonStrength);
            if (WeaponHitEffectsHost.Perks is { } perks)
            {
                if (target.Node is PlayerController { IsSwimming: true } && perks.SubmergedInvisible("Player"))
                    invis = 100f;
                if (running && perks.ApplyOr(OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.IgnoreRunningDuringStealth, "Player", 0.0) > 0.0)
                    running = false;
            }
        }
        return situation with
        {
            Elevation = SightFormula.ElevationDegrees((float)(at.Y - eye.Y), headHeight, (float)flat.Length()),
            Light = ActorPerception.LightOn(target, lightDistance),
            Moving = speed > PerceptionMath.MovingSpeed,
            Running = running,
            SneakValue = LiveValue(target, SneakValueName) ?? 0f,
            Invisibility = invis,
        };
    }

    private static float Angle(Node3D observer, Node3D target)
    {
        var forward = -observer.GlobalBasis.Z;
        var toward = target.GlobalPosition - observer.GlobalPosition;
        return SightFormula.YawDegrees((float)forward.X, (float)forward.Z, (float)toward.X, (float)toward.Z);
    }

    private static float HeadHeight(Node3D target)
        => target is IUiPlayer { HudEyeHeight: { } eye } ? eye : PerceptionMath.EyeHeight;

    private static bool HasLine(Node3D self, Vector3 eye, Node3D target, float headHeight, bool everyPoint, Godot.Collections.Array<Rid> own)
    {
        float torsoHeight = PerceptionMath.TargetHeight * headHeight / PerceptionMath.EyeHeight;
        if (Sample(torsoHeight)) return true;
        return everyPoint && (Sample(headHeight) || Sample(PerceptionMath.FeetHeight));

        bool Sample(float height) => ActorDetection.CanSee(self, eye, target.GlobalPosition + Vector3.Up * height, target, own);
    }

    private static bool IsAsleep(Node3D self)
        => self.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { IsAsleep: true };

    private static bool SleepsBlind(Node3D self)
    {
        if (!IsAsleep(self)) return false;
        if (FurnitureOccupancy.Shared.FurnitureOf(self.GetInstanceId()) is not { } id
            || GodotObject.InstanceFromId(id) is not Node3D furniture
            || !GameLoader.TryParseKey(NpcPuppetMeta.BaseKeyOf(furniture), out var key)) return true;
        return !(PlayRecordAccess.TryReadActiveRecords(records => NpcPowerArmor.DefaultObject(records, DetectWhileSleepingObject) is { } keyword
                && RadicleFurnitureRecords.For(records).FurnitureKeywords(key)?.Contains(keyword) == true, out var detects, Warn)
            && detects);
    }

    private static float? SkillValue(ActorIdentity actor, string editorId)
    {
        if (!GameLoader.TryParseKey(actor.NpcKey, out var npc)) return null;
        if (actor.Kind == ActorKind.Player)
            return PlayRecordAccess.TryReadActiveRecords(records => ActorValues.PlayerBase(records, npc, editorId), out var own, Warn)
                ? own
                : null;
        float? held = null;
        float bonus = 0f;
        if (StateKey(actor, editorId) is { } state)
        {
            var (actors, key) = state;
            if (actors.TryGetLiveActorValue(actor.RefKey, key, out var live) && double.IsFinite(live.CurrentValue))
                held = (float)live.CurrentValue;
            else if (actors.TryGetActorValue(actor.RefKey, key, out var entry) && double.IsFinite(entry.CurrentValue - entry.BaseValue))
                bonus = (float)(entry.CurrentValue - entry.BaseValue);
        }
        return SightValues.Resolve(held, bonus, () => StoredValue(npc, editorId), () => SpawnedValue(actor, npc, editorId));
    }

    private static float? LiveValue(ActorIdentity actor, string editorId)
    {
        if (StateKey(actor, editorId) is not { } state) return null;
        var (actors, key) = state;
        var reference = actor.Kind == ActorKind.Player ? PlayerIdentity.PlayerRefKey : actor.RefKey;
        return actors.TryGetActorValue(reference, key, out var entry) && double.IsFinite(entry.CurrentValue)
            ? (float)entry.CurrentValue
            : null;
    }

    private static (IActorStateService Actors, string Key)? StateKey(ActorIdentity actor, string editorId)
        => ScriptRuntimeAccess.Of(actor.Node)?.Session?.Services?.ActorState is { } actors
            && PlayRecordAccess.TryReadActiveRecords(records => ActorValues.KeyFor(records, editorId), out var key, Warn)
                ? (actors, key)
                : null;

    private static float? StoredValue(RadicleKey npc, string editorId)
    {
        var cacheKey = (GameLoader.SessionId, npc, editorId);
        if (StoredBases.TryGetValue(cacheKey, out var cached)) return cached;
        if (!PlayRecordAccess.TryReadActiveRecords(records => ActorValues.RecordStored(records, npc, editorId), out var value, Warn))
            return null;
        StoredBases[cacheKey] = value;
        return value;
    }

    private static float? SpawnedValue(ActorIdentity actor, RadicleKey npc, string editorId)
    {
        var source = NpcSpawnStats.StatsSourceOf(npc, NpcPuppetMeta.SeedFor(actor.RefKey), actor.RefKey);
        return source.Equals(npc) ? null : StoredValue(source, editorId);
    }

    private static void Warn(Exception ex) => GD.PushWarning($"SightSensor actor value read failed: {ex.Message}");
}
