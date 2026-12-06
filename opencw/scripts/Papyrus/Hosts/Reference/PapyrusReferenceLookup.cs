using System;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusReferenceLookup
{
    internal static Node3D? FindPlayer(Node node)
    {
        if (node is PlayerController player) return player;
        foreach (var child in node.GetChildren())
            if (FindPlayer(child) is { } found) return found;
        return null;
    }

    internal static MapMarkerState? ReadMapMarker(string key)
    {
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var value = new RadicleRecordReader(records).Scalar(key, "REFR\\MapFlags");
            return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)
                ? new MapMarkerState((flags & 1) != 0, (flags & 2) != 0) : (MapMarkerState?)null;
        }, out MapMarkerState? marker, ex => GD.PushWarning($"PapyrusReferenceLookup.ReadMapMarker record read failed: {ex.Message}")) ? marker : null;
    }

    internal static Node3D? LiveTravelTarget(SceneTree tree, Func<string, bool> isPlayerReference, string key)
    {
        if (isPlayerReference(key)) return FindPlayer(tree.Root);
        if (ActorRegistry.Find(key) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree()) return actor.Node;
        return ReferenceEnable.Find(key) is { } reference && GodotObject.IsInstanceValid(reference) && reference.IsInsideTree() ? reference : null;
    }

    internal static (double X, double Y, double Z)? ReferencePosition(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string refKey)
    {
        Node3D? node = LiveTravelTarget(tree, isPlayerReference, refKey);
        node ??= tree.GetNodesInGroup(NpcPuppetSpawner.MarkerGroup).OfType<Node3D>()
            .FirstOrDefault(marker => marker.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString() == refKey);
        if (node is null)
            return session?.PersistentPositionOf(refKey);
        var at = node.GlobalPosition;
        return (at.X * WorldScale.UnitsPerMeter, -at.Z * WorldScale.UnitsPerMeter, at.Y * WorldScale.UnitsPerMeter);
    }

    internal static bool IsReference3DLoaded(SceneTree tree, Func<string, bool> isPlayerReference, string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        if (isPlayerReference(refKey)) return FindPlayer(tree.Root) is not null;
        if (ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree()) return true;
        return ReferenceEnable.IsLoaded(refKey);
    }

    internal static bool TryResolveMoveTarget(SceneTree tree, Func<string, bool> isPlayerReference, string target, out Vector3 targetPos, out float targetYaw)
    {
        if (isPlayerReference(target) && FindPlayer(tree.Root) is PlayerController targetPlayer)
        {
            targetPos = targetPlayer.GlobalPosition;
            targetYaw = (float)targetPlayer.GlobalRotation.Y;
            return true;
        }
        if (ActorRegistry.Find(target) is { } targetActor && GodotObject.IsInstanceValid(targetActor.Node) && targetActor.Node.IsInsideTree())
        {
            targetPos = targetActor.Node.GlobalPosition;
            targetYaw = (float)targetActor.Node.GlobalRotation.Y;
            return true;
        }
        if (RadicleFormLookup.Placement(target) is { } targetPlacement)
        {
            targetPos = new Vector3(targetPlacement.Position.X, targetPlacement.Position.Z, -targetPlacement.Position.Y) * WorldScale.Fo4ToGodot;
            targetYaw = -targetPlacement.Heading;
            return true;
        }
        targetPos = Vector3.Zero;
        targetYaw = 0f;
        return false;
    }

    internal static EngineObjectReference MemberHandle(string refKey)
    {
        var registered = ActorRegistry.Find(refKey);
        var type = registered is not null ? "Actor" : RadicleFormLookup.Resolve(refKey)?.Signature is { } signature ? FormScriptTypes.For(signature) : null;
        return registered?.Owner is { } owner ? new EngineObjectReference(owner) { ScriptType = type } : new EngineObjectReference(refKey) { ScriptType = type };
    }

    internal static bool TryOwner(Node node, out PapyrusOwnerId owner)
    {
        owner = default;
        if (!node.HasMeta("fo4_form_key") || !node.HasMeta("fo4_base_form_key")) return false;
        if (node.GetMeta("fo4_form_key").VariantType is not (Variant.Type.String or Variant.Type.StringName)
            || node.GetMeta("fo4_base_form_key").VariantType is not (Variant.Type.String or Variant.Type.StringName)) return false;
        var reference = node.GetMeta("fo4_form_key").AsString();
        var basis = node.GetMeta("fo4_base_form_key").AsString();
        if (string.IsNullOrWhiteSpace(reference) || string.IsNullOrWhiteSpace(basis)) return false;
        owner = node.GetMeta("fo4_dynamic_ref", false).AsBool()
            ? PapyrusOwnerId.ForDynamicReference(basis, reference)
            : PapyrusOwnerId.ForPlacedReference(basis, reference);
        return true;
    }
}
