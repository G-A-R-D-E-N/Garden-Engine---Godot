using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class HazardLiveEffects : IMagicEffectRecords
{
    public MagicEffectInfo? Of(string effectKey) =>
        PlayRecordAccess.TryReadRecords(records => new RecordMagicEffects(new RadicleRecordReader(records)).Of(effectKey), out var info, ex => GD.PushWarning($"HazardHost.LiveEffects.Of record read failed: {ex.Message}")) ? info : null;
}

internal static class HazardRecordAccess
{
    public static bool HasLoadOrder => GameLoader.HasLoadOrder;

    public static bool IsSupported(string baseFormKey) =>
        PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).Signature(baseFormKey) is "HAZD" or "EXPL", out var hazard,
            ex => GD.PushWarning($"HazardHost.Supports record read failed: {ex.Message}")) && hazard;

    public static bool TryReadHazard(string baseFormKey, out (HazardInfo? Info, IReadOnlyList<ConsumableEffect>? Effects, string? Failure) read) =>
        PlayRecordAccess.TryReadRecords(records => ReadHazard(records, baseFormKey), out read, ex => GD.PushWarning($"HazardHost.PlaceAt record read failed: {ex.Message}"));

    public static string? PlacedHazardOf(string explosionBaseKey) =>
        PlayRecordAccess.TryReadRecords(records => ExplosionRecords.PlacedHazard(new RadicleRecordReader(records), PlacedObjectOf, explosionBaseKey), out var placed, ex => GD.PushWarning($"HazardHost.PlaceFromExplosion record read failed: {ex.Message}")) ? placed : null;

    public static ExplosionInfo? TryReadExplosion(string baseFormKey) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            return reader.Signature(baseFormKey) is "EXPL" ? ExplosionRecords.Read(reader, baseFormKey) : null;
        }, out var explosion, ex => GD.PushWarning($"HazardHost.ExplosionAt record read failed: {ex.Message}"))
            ? explosion
            : null;

    public static string? ModelOf(string explosionKey) =>
        PlayRecordAccess.TryReadRecords(records => ExplosionRecords.Model(new RadicleRecordReader(records), explosionKey), out var model, ex => GD.PushWarning($"HazardHost.ModelOf record read failed: {ex.Message}")) ? model : null;

    private static (HazardInfo? Info, IReadOnlyList<ConsumableEffect>? Effects, string? Failure) ReadHazard(RecordSource records, string baseFormKey)
    {
        var reader = new RadicleRecordReader(records);
        if (HazardRecords.Read(reader, baseFormKey) is not { } info) return (null, null, "the hazard record is unreadable");
        var effects = info.SpellKey is { } spell ? new RecordAlchEffects(reader).ReadSpell(spell) : null;
        if (effects is null) return (null, null, "the hazard spell is missing or unreadable");
        return (info, effects, null);
    }

    public static string? PlacedObjectOf(string explosionKey) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var env = records.Environment;
            if (!RecordKey.TryParse(explosionKey, out var plugin, out var local) || env.Winner(new Radicle.Interop.FormKey(plugin, local)) is not { } record) return null;
            return env.Info(record).Signature == "EXPL" && env.ExplosionPlacedObject(record) is { } placed ? RecordKey.Format(placed) : null;
        }, out var key, ex => GD.PushWarning($"HazardHost.PlacedObjectOf record read failed: {ex.Message}")) ? key : null;
}

internal static class HazardCombatBridge
{
    public static Vector3? ReceiverPosition(string receiverRefKey) =>
        NifAnimationClipSource.NodeOf(receiverRefKey)?.GlobalPosition ?? UnloadedPosition(receiverRefKey);

    private static Vector3? UnloadedPosition(string refKey)
    {
        if (RadicleFormLookup.PlacementWithCell(refKey) is not { } placed) return null;
        var interior = PlayTravelHost.CurrentInteriorCell;
        return PlayTravelRouter.SharesPlayerSpace(interior, interior is null ? StreamedWorldspace() : null, placed)
            ? new Vector3(placed.X, placed.Z, -placed.Y) * WorldScale.Fo4ToGodot
            : null;
    }

    private static string? StreamedWorldspace()
    {
        foreach (var streamer in WorldspaceStreamer.InTree)
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree())
                return WorldspaceManifest.Load(streamer.ManifestPath, out _)?.FormKey;
        return null;
    }

    public static (int InRadius, int Damaged, System.Numerics.Vector3 Origin) Detonate(string receiverRefKey, ExplosionInfo explosion, Vector3 at)
    {
        var placer = ActorRegistry.Find(receiverRefKey);
        var here = new System.Numerics.Vector3((float)at.X, (float)at.Y, (float)at.Z);
        var knockback = ActorCombatPuppet.Knockback();
        var rows = new List<ExplosionTarget>();
        var deliver = new Dictionary<string, Action<float, bool>>(StringComparer.OrdinalIgnoreCase);
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && PlayerHealth.Target is { } vitals)
        {
            rows.Add(new ExplosionTarget(player.RefKey, UnitsFrom(here, player.Node)));
            var node = player.Node as Node3D;
            deliver[player.RefKey] = (amount, knockdown) =>
            {
                if (amount > 0 && vitals is PlayerVitalsTarget playerVitals) playerVitals.Change(TrackedActorValue.Health, -amount, DamageSource.Explosion);
                else if (amount > 0) vitals.Change(TrackedActorValue.Health, -amount);
                BlastPlayer(node, here, explosion, knockback, knockdown);
            };
        }
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat) continue;
            rows.Add(new ExplosionTarget(actor.RefKey, UnitsFrom(here, actor.Node)));
            var actorNode = actor.Node;
            deliver[actor.RefKey] = (amount, knockdown) =>
            {
                if (!GodotObject.IsInstanceValid(combat)) return;
                if (amount > 0) combat.Damage((float)amount, placer, null, explosion.Blast.StaggerMagnitude, hitDirection: (actorNode.GlobalPosition - at).Normalized(), exploded: true, explosionForce: explosion.Blast.Force);
                BlastNpc(combat, actorNode, here, explosion, knockback, knockdown);
            };
        }
        WakeClutter(explosion, at);
        var hits = ExplosionDelivery.ResolveHits(explosion, rows);
        var hurt = 0;
        foreach (var hit in hits)
            if (deliver.TryGetValue(hit.TargetId, out var apply))
            {
                apply((float)hit.MitigatedDamage, hit.Knockdown);
                if (hit.MitigatedDamage > 0) hurt++;
            }
        CameraEffects(explosion, here, knockback);
        return (hits.Count, hurt, here);
    }

    private static (double dx, double dy, double dz, double distance) OffsetAndDistance(Node3D body, System.Numerics.Vector3 at)
    {
        var p = ToNumerics(body);
        var dx = p.X - at.X;
        var dy = p.Y - at.Y;
        var dz = p.Z - at.Z;
        var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz) * WorldScale.Fo4UnitsPerMeter;
        return (dx, dy, dz, distance);
    }

    private static void BlastNpc(ActorCombat combat, Node node, System.Numerics.Vector3 at, ExplosionInfo explosion, KnockbackSettings knockback, bool knockdown)
    {
        if (node is not Node3D body || !GodotObject.IsInstanceValid(body)) return;
        var (dx, dy, dz, distance) = OffsetAndDistance(body, at);
        var impulse = ExplosionDelivery.ImpulseAt(explosion, dx, dy, dz, distance, knockback);
        if (impulse is null) return;
        combat.Blast((float)impulse.Force, new Vector3((float)impulse.DirectionX, (float)impulse.DirectionY, (float)impulse.DirectionZ), knockdown);
    }

    private static void BlastPlayer(Node3D? node, System.Numerics.Vector3 at, ExplosionInfo explosion, KnockbackSettings knockback, bool knockdown)
    {
        if (node is null || !GodotObject.IsInstanceValid(node)) return;
        var (dx, dy, dz, distance) = OffsetAndDistance(node, at);
        var impulse = ExplosionDelivery.ImpulseAt(explosion, dx, dy, dz, distance, knockback);
        if (impulse is null) return;
        if (node is CharacterBody3D body)
            body.Velocity += new Vector3((float)impulse.DirectionX, (float)impulse.DirectionY, (float)impulse.DirectionZ) * (float)impulse.Force * WorldScale.Fo4ToGodot;
        if (knockdown && node is PlayerController player)
            player.ApplyExplosionKnockdown(explosion.Blast.StaggerMagnitude, knockback);
    }

    private static void CameraEffects(ExplosionInfo explosion, System.Numerics.Vector3 at, KnockbackSettings knockback)
    {
        if (ActorRegistry.Player?.Node is not Node3D body || !GodotObject.IsInstanceValid(body)) return;
        var distance = OffsetAndDistance(body, at).distance;
        var effects = ExplosionDelivery.CameraEffectsAt(explosion, distance, knockback);
        if (effects.ShakeStrength > 0) body.GetNodeOrNull<CameraRig>("CameraRig")?.Shake(effects.ShakeStrength, effects.ShakeSeconds);
        if (effects.ImageSpaceModifier is { } modifier && effects.ImageSpaceWeight > 0) PlayImageSpaceHost.Modifiers.Apply(modifier, effects.ImageSpaceWeight);
    }

    private static readonly StringName MovableGroupSn = new("movable");
    private static readonly StringName ClutterSpecMetaSn = new(ClutterBodies.SpecMeta);

    private static void WakeClutter(ExplosionInfo explosion, Vector3 at)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        float outer = (float)WorldScale.Fo4ToGodot * explosion.Radii.OuterRadius;
        if (!(outer > 0)) return;
        if (tree.GetNodeCountInGroup(MovableGroupSn) == 0) return;
        double outerSq = (double)outer * outer;
        foreach (var node in tree.GetNodesInGroup(MovableGroupSn))
        {
            if (node is not Node3D holder || !GodotObject.IsInstanceValid(holder)) continue;
            double distSq = holder.GlobalPosition.DistanceSquaredTo(at);
            if (distSq >= outerSq || !holder.HasMeta(ClutterSpecMetaSn)) continue;
            double dist = Math.Sqrt(distSq);
            double falloff = ExplosionDelivery.FalloffAt(explosion, dist / (double)WorldScale.Fo4ToGodot);
            var dir = (holder.GlobalPosition - at).Normalized();
            ClutterBodies.WakeForExplosion(holder, falloff, explosion.Blast.Force * WorldScale.Fo4ToGodot, dir);
        }
    }

    public static IReadOnlyList<HazardVictim> Victims()
    {
        var victims = new List<HazardVictim>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && PlayerHealth.Target is { } target)
            victims.Add(new HazardVictim(ToNumerics(player.Node), true, target));
        foreach (var actor in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node) is { } combat)
                victims.Add(new HazardVictim(ToNumerics(actor.Node), false, ActorCombatTarget.Of(combat)));
        return victims;
    }

    private static double UnitsFrom(System.Numerics.Vector3 origin, Node3D at) =>
        System.Numerics.Vector3.Distance(origin, ToNumerics(at)) * WorldScale.Fo4UnitsPerMeter;

    private static System.Numerics.Vector3 ToNumerics(Node3D node) =>
        new((float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z);
}
