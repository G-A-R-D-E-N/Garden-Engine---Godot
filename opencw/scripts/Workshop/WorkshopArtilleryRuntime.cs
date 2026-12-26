using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class WorkshopArtilleryRuntime
{
    private const double SyncIntervalSeconds = 2.0;
    private static double _syncTimer;
    private static double _simSeconds;
    private static long _builtRevision = -1;
    private static long _assignRevision = -1;
    private static readonly Dictionary<string, bool> PieceCache = new(StringComparer.OrdinalIgnoreCase);

    internal static void Clear()
    {
        ArtilleryBatteryRegistry.Current.Clear();
        ArtilleryBarrageScheduler.Current.Clear();
        PieceCache.Clear();
        _builtRevision = -1;
        _assignRevision = -1;
        _syncTimer = 0;
        _simSeconds = 0;
    }

    internal static void Tick(SceneTree tree, IRecordReader records, double deltaSeconds)
    {
        if (deltaSeconds > 0 && double.IsFinite(deltaSeconds))
            _simSeconds += deltaSeconds;
        _syncTimer += deltaSeconds;
        var builtRev = BuiltObjectLedger.Current.Revision;
        var assignRev = SettlerAssignments.Current.Revision;
        if (_syncTimer >= SyncIntervalSeconds || builtRev != _builtRevision || assignRev != _assignRevision)
        {
            _syncTimer = 0;
            _builtRevision = builtRev;
            _assignRevision = assignRev;
            SyncPieces(tree, records);
        }
        var due = ArtilleryBarrageScheduler.Current.CollectDueImpacts(_simSeconds);
        for (var i = 0; i < due.Count; i++)
            DetonateShell(tree, due[i]);
    }

    internal static bool TryTriggerFromSmoke(Node3D? context, string ownerKey, string? weaponKey, Vector3 smokePosition)
    {
        if (string.IsNullOrWhiteSpace(weaponKey) || UiRecordSources.Current()?.Records is not { } records)
            return false;
        var weaponEditorId = records.EditorId(weaponKey);
        var projectileKey = records.Scalar(weaponKey, "WEAP\\OverrideProjectile");
        var projectileEditorId = string.IsNullOrWhiteSpace(projectileKey) ? null : records.EditorId(projectileKey);
        var keywords = records.KeywordsOf(weaponKey).Select(records.EditorId).OfType<string>();
        if (!ArtilleryClassifier.IsArtillerySmokeGrenade(weaponEditorId, projectileEditorId, keywords))
            return false;
        var owned = OpenCommonwealth.Services.Ui.Character.PlayerSettlements.Current.All.Select(s => s.Id).Where(id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pieces = ArtilleryBatteryRegistry.Current.All.ToArray();
        var plan = ArtilleryPlanner.TryPlanBarrage(
            smokePosition.X,
            smokePosition.Y,
            smokePosition.Z,
            _simSeconds,
            pieces,
            owned.Count > 0 ? owned : null);
        if (plan is null)
        {
            GameUI.Current?.Hud?.Toasts.Post(ArtilleryConstants.OutOfRangeToast, Services.Ui.Hud.ToastKind.Warning);
            return false;
        }
        ArtilleryBarrageScheduler.Current.Schedule(plan);
        GameUI.Current?.Hud?.Toasts.Post(ArtilleryConstants.ConfirmationToast, Services.Ui.Hud.ToastKind.Info);
        GD.Print($"[Artillery] smoke at ({smokePosition.X:0.0},{smokePosition.Y:0.0},{smokePosition.Z:0.0}) -> {plan.Shells.Count} shells from {plan.PieceId} ({plan.SettlementId})");
        return true;
    }

    private static void SyncPieces(SceneTree tree, IRecordReader records)
    {
        ArtilleryBatteryRegistry.Current.Clear();
        foreach (var built in BuiltObjectLedger.Current.All)
        {
            if (!IsArtilleryBase(records, built.Base)) continue;
            var settlementId = built.Workshop;
            var assigned = SettlerAssignments.Current.OwnerOf(built.Token) is not null;
            var damaged = IsDamaged(built.Token);
            if (!TryResolveBuiltPosition(tree, built, out var pos)) continue;
            ArtilleryBatteryRegistry.Current.Register(new ArtilleryPieceState(
                built.Token,
                settlementId,
                pos.X,
                pos.Y,
                pos.Z,
                assigned,
                damaged));
        }
    }

    private static bool IsArtilleryBase(IRecordReader records, string baseKey)
    {
        if (string.IsNullOrEmpty(baseKey)) return false;
        if (PieceCache.TryGetValue(baseKey, out var cached)) return cached;
        var editorId = records.EditorId(baseKey);
        var name = records.Name(baseKey);
        var keywords = records.KeywordsOf(baseKey).Select(records.EditorId).OfType<string>();
        var result = ArtilleryClassifier.IsArtilleryPiece(editorId, name, keywords);
        PieceCache[baseKey] = result;
        return result;
    }

    internal static bool IsDamaged(string token) =>
        NativeWorldState.Current.DamageOf(token) > 0
        || NativeWorldState.Current.Destruction.Of(token) is not null
        || DestroyedReferences.Current.Contains(token);

    internal static bool TryResolveBuiltPosition(SceneTree tree, BuiltObject built, out Vector3 position)
    {
        if (WorkshopNodeMotion.NodeOf(built.Token) is { } node && GodotObject.IsInstanceValid(node) && node.IsInsideTree())
        {
            position = node.GlobalPosition;
            return true;
        }
        if (!string.IsNullOrWhiteSpace(built.Cell) && tree.Root is { } root && FindCellNode(root, built.Cell) is { } cellNode)
        {
            position = cellNode.ToGlobal(new Vector3((float)built.X, (float)built.Y, (float)built.Z));
            return true;
        }
        position = Vector3.Zero;
        return false;
    }

    private static Node3D? FindCellNode(Node root, string cellKey)
    {
        if (root is Node3D n3d && n3d.IsInsideTree() && n3d.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            using var meta = n3d.GetMeta(CellCompiler.CellFormKeyMetadata);
            if (string.Equals(meta.AsString(), cellKey, StringComparison.OrdinalIgnoreCase))
                return n3d;
        }
        var count = root.GetChildCount();
        for (var i = 0; i < count; i++)
        {
            if (FindCellNode(root.GetChild(i), cellKey) is { } found)
                return found;
        }
        return null;
    }

    private static void DetonateShell(SceneTree tree, ArtilleryBarrageShell shell)
    {
        var at = new Vector3((float)shell.TargetX, (float)shell.TargetY, (float)shell.TargetZ);
        var radius = (float)shell.BlastRadiusMeters;
        var damage = (float)shell.Damage;
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && player.Node is PlayerController controller)
        {
            var dist = controller.GlobalPosition.DistanceTo(at);
            if (dist <= radius)
            {
                var falloff = (float)Math.Clamp(1f - dist / radius, 0.1f, 1f);
                PlayerHit.Land(player, new PlayerStrike(damage * falloff, DamageSource.Explosion, null, at, controller.GlobalPosition));
                controller.ApplyExplosionKnockdown(2, ActorCombatPuppet.Knockback());
            }
        }
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(npc.Node) || !npc.Node.IsInsideTree() || ActorCombat.Of(npc.Node) is not { } combat || combat.State.IsDead)
                continue;
            var dist = npc.Node.GlobalPosition.DistanceTo(at);
            if (dist > radius) continue;
            var falloff = (float)Math.Clamp(1f - dist / radius, 0.1f, 1f);
            var dir = (npc.Node.GlobalPosition - at).Normalized();
            combat.Damage(damage * falloff, null, null, new ActorDamageSpec
            {
                StaggerMagnitude = 3,
                HitDirection = dir,
                Exploded = true,
                ExplosionForce = 25f,
                BlastOrigin = at,
                Proxy = true,
            });
        }
        GD.Print($"[Artillery] mortar impact at ({at.X:0.0},{at.Y:0.0},{at.Z:0.0}) from {shell.PieceId}");
    }
}
