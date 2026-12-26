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

    public static bool TryReadHazard(string baseFormKey, out (HazardInfo? Info, HazardDetails? Details, IReadOnlyList<ConsumableEffect>? Effects, string? Failure) read) =>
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

    public static bool TryReadLight(string lightKey, out LightRow? light) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            if (reader.Signature(lightKey) != "LIGH") return null;
            return LightRows.HasData(path => reader.Scalar(lightKey, path))
                ? LightRows.Read(path => reader.Scalar(lightKey, path), _ => false)
                : null;
        }, out light, ex => GD.PushWarning($"HazardHost.TryReadLight record read failed: {ex.Message}")) && light is not null;

    private static (HazardInfo? Info, HazardDetails? Details, IReadOnlyList<ConsumableEffect>? Effects, string? Failure) ReadHazard(RecordSource records, string baseFormKey)
    {
        var reader = new RadicleRecordReader(records);
        if (HazardRecords.Read(reader, baseFormKey) is not { } info) return (null, null, null, "the hazard record is unreadable");
        var details = HazardRecords.ReadDetails(reader, baseFormKey);
        var effects = info.SpellKey is { } spell ? new RecordAlchEffects(reader).ReadSpell(spell) : null;
        if (effects is null) return (null, details, null, "the hazard spell is missing or unreadable");
        return (info, details, effects, null);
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

    public static IReadOnlyList<HazardVictim> Victims()
    {
        var victims = new List<HazardVictim>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && PlayerHealth.Target is { } target)
            victims.Add(new HazardVictim(ToNumerics(player.Node), true, target) { RefKey = player.RefKey });
        foreach (var actor in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node) is { } combat)
                victims.Add(new HazardVictim(ToNumerics(actor.Node), false, ActorCombatTarget.Of(combat))
                {
                    RefKey = actor.RefKey,
                    TargetForOwner = ownerKey => ActorCombatTarget.Of(combat, ownerKey),
                });
        return victims;
    }

    private static System.Numerics.Vector3 ToNumerics(Node3D node) =>
        new((float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z);
}
