using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal static class NavDoorCarve
{
    private static readonly StringName DoorsGroup = new("doors");
    private static readonly StringName TeleportDoorsGroup = new("teleport_doors");
    private static readonly StringName FormKeyMetaName = new(DoorToggle.FormKeyMeta);
    private static readonly StringName OpenMetaName = new(DoorToggle.OpenMeta);
    private static readonly StringName DoorMetaName = new(NavmeshBuilder.DoorMeta);
    private static readonly StringName CellFormKeyMetaName = new(Services.CellCompiler.CellFormKeyMetadata);

    internal static string TokenOf(Node3D? door)
    {
        if (door is null || !GodotObject.IsInstanceValid(door) || !door.HasMeta(FormKeyMetaName)) return "Door:";
        using var meta = door.GetMeta(FormKeyMetaName);
        return "Door:" + meta.AsString();
    }

    internal static string? DoorKeyOf(Node3D? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.HasMeta(FormKeyMetaName)) return null;
        using var meta = node.GetMeta(FormKeyMetaName);
        return meta.AsString();
    }

    internal static bool IsTeleport(Node3D? door) => door is not null && GodotObject.IsInstanceValid(door) && door.IsInGroup(TeleportDoorsGroup);

    internal static bool IsDoorNode(Node3D? node) =>
        node is not null && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion()
        && node.IsInGroup(DoorsGroup) && !node.IsInGroup(TeleportDoorsGroup);

    internal static bool ShouldCarveFor(bool open, DoorVerdict verdict) => !open && verdict != DoorVerdict.Passable;

    internal static bool ShouldCarve(Node3D door, bool open)
    {
        if (!GodotObject.IsInstanceValid(door)) return false;
        if (IsTeleport(door)) return false;
        return ShouldCarveFor(open, NavService.DoorVerdicts.DoorVerdictFor(DoorKeyOf(door) ?? string.Empty, null));
    }

    private static bool ShouldCarveCurrentState(Node3D door, DoorVerdict verdict)
    {
        if (!GodotObject.IsInstanceValid(door) || IsTeleport(door)) return false;
        bool open = DoorToggle.IsOpen(door);
        if (door.HasMeta(OpenMetaName))
        {
            using var meta = door.GetMeta(OpenMetaName);
            open = meta.AsBool();
        }
        return ShouldCarveFor(open, verdict);
    }

    internal static bool CarveDoor(Node3D door, bool shouldCarve)
    {
        if (!GodotObject.IsInstanceValid(door)) return false;
        if (IsTeleport(door)) return false;
        var key = DoorKeyOf(door);
        if (string.IsNullOrWhiteSpace(key)) return false;
        var token = "Door:" + key;
        if (shouldCarve)
        {
            var local = NavObstacleBinder.MeasureLocalBounds(door);
            if (local is not { } box || !box.IsFinite || box.FootprintArea < 1e-4f) return false;
            NavObstacleBinder.Attach(door, token, CellKeyFor(door), box, true);
            return true;
        }
        return NavObstacleBinder.Detach(door, token);
    }

    internal static string CellKeyFor(Node3D node)
    {
        for (Node? cur = node; cur is not null && GodotObject.IsInstanceValid(cur); cur = cur.GetParent())
        {
            if (cur is Node3D n3d && n3d.HasMeta(CellFormKeyMetaName))
            {
                using var meta = n3d.GetMeta(CellFormKeyMetaName);
                return meta.AsString();
            }
        }
        return string.Empty;
    }

    internal static int ApplyDoorCarve(Node root, string doorFormKey, bool open, out bool changed)
    {
        var (count, regionChanged) = UpdateDoorOpen(root, doorFormKey, open);
        changed = regionChanged;
        if (count == 0 || !regionChanged) return count;
        bool shouldCarve = ShouldCarveFor(open, NavService.DoorVerdicts.DoorVerdictFor(doorFormKey, null));
        ApplyCarveMatchingDoor(root, doorFormKey, shouldCarve);
        return count;
    }

    internal static void RefreshDoorCarves(Node root, string? doorFormKey)
    {
        if (!GodotObject.IsInstanceValid(root)) return;
        if (doorFormKey is not null)
        {
            var found = ReferenceEnable.Find(doorFormKey) ?? DoorOpenAccess.Find(doorFormKey);
            if (found is not null && IsDoorNode(found) && (ReferenceEquals(found, root) || root.IsAncestorOf(found)))
            {
                var verdict = NavService.DoorVerdicts.DoorVerdictFor(doorFormKey, null);
                CarveDoor(found, ShouldCarveCurrentState(found, verdict));
                return;
            }
        }
        if (root.IsInsideTree() && root.GetTree() is { } tree)
        {
            var doors = tree.GetNodesInGroup(DoorsGroup);
            using var untyped = (Godot.Collections.Array)doors;
            for (int i = 0; i < doors.Count; i++)
            {
                if (doors[i] is not Node3D door || !IsDoorNode(door)) continue;
                if (!ReferenceEquals(door, root) && !root.IsAncestorOf(door)) continue;
                RefreshSingleDoor(door, doorFormKey);
            }
            return;
        }
        RefreshDoorsInSubtree(root, doorFormKey);
    }

    internal static void RefreshDoorList(IReadOnlyList<Node3D> doors, string? doorFormKey)
    {
        for (int i = 0; i < doors.Count; i++)
        {
            var door = doors[i];
            if (IsDoorNode(door)) RefreshSingleDoor(door, doorFormKey);
        }
    }

    private static void RefreshSingleDoor(Node3D door, string? doorFormKey)
    {
        var key = DoorKeyOf(door);
        if (string.IsNullOrEmpty(key)) return;
        if (doorFormKey is not null && !string.Equals(key, doorFormKey, StringComparison.OrdinalIgnoreCase)) return;
        var verdict = NavService.DoorVerdicts.DoorVerdictFor(key, null);
        CarveDoor(door, ShouldCarveCurrentState(door, verdict));
    }

    private static void RefreshDoorsInSubtree(Node node, string? doorFormKey)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is Node3D n3d && IsDoorNode(n3d)) RefreshSingleDoor(n3d, doorFormKey);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            RefreshDoorsInSubtree(node.GetChild(i), doorFormKey);
    }

    private static void ApplyCarveMatchingDoor(Node root, string doorFormKey, bool shouldCarve)
    {
        var direct = ReferenceEnable.Find(doorFormKey) ?? DoorOpenAccess.Find(doorFormKey);
        if (direct is not null && IsDoorNode(direct) && (ReferenceEquals(direct, root) || root.IsAncestorOf(direct)))
        {
            CarveDoor(direct, shouldCarve);
            return;
        }
        if (root.IsInsideTree() && root.GetTree() is { } tree)
        {
            var doors = tree.GetNodesInGroup(DoorsGroup);
            using var untyped = (Godot.Collections.Array)doors;
            for (int i = 0; i < doors.Count; i++)
            {
                if (doors[i] is not Node3D door || !IsDoorNode(door)) continue;
                if (!ReferenceEquals(door, root) && !root.IsAncestorOf(door)) continue;
                if (string.Equals(DoorKeyOf(door), doorFormKey, StringComparison.OrdinalIgnoreCase))
                    CarveDoor(door, shouldCarve);
            }
            return;
        }
        ApplyCarveInSubtree(root, doorFormKey, shouldCarve);
    }

    private static void ApplyCarveInSubtree(Node node, string doorFormKey, bool shouldCarve)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is Node3D n3d && !IsTeleport(n3d)
            && string.Equals(DoorKeyOf(n3d), doorFormKey, StringComparison.OrdinalIgnoreCase))
            CarveDoor(n3d, shouldCarve);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            ApplyCarveInSubtree(node.GetChild(i), doorFormKey, shouldCarve);
    }

    internal static (int Count, bool Changed) UpdateDoorOpen(Node root, string doorFormKey, bool open)
    {
        if (!GodotObject.IsInstanceValid(root)) return (0, false);
        int count = 0;
        bool changed = false;
        UpdateDoorOpenInSubtree(root, doorFormKey, open, ref count, ref changed);
        return (count, changed);
    }

    private static void UpdateDoorOpenInSubtree(Node node, string doorFormKey, bool open, ref int count, ref bool changed)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is NavigationRegion3D region && region.HasMeta(DoorMetaName))
        {
            using var meta = region.GetMeta(DoorMetaName);
            if (string.Equals(meta.AsString(), doorFormKey, StringComparison.OrdinalIgnoreCase))
            {
                if (region.Enabled != open) { region.Enabled = open; changed = true; }
                count++;
            }
        }
        for (int i = 0, n = node.GetChildCount(); i < n; i++)
            UpdateDoorOpenInSubtree(node.GetChild(i), doorFormKey, open, ref count, ref changed);
    }

    internal static bool ApplyDoorVerdicts(Node nav)
    {
        if (!GodotObject.IsInstanceValid(nav)) return false;
        Dictionary<string, bool>? verdicts = null;
        bool changed = false;
        ApplyDoorVerdictsInSubtree(nav, ref verdicts, ref changed);
        return changed;
    }

    private static void ApplyDoorVerdictsInSubtree(Node node, ref Dictionary<string, bool>? verdicts, ref bool changed)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is NavigationRegion3D region && region.HasMeta(DoorMetaName))
        {
            using var meta = region.GetMeta(DoorMetaName);
            var key = meta.AsString();
            verdicts ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (!verdicts.TryGetValue(key, out var open))
            {
                open = NavService.DoorVerdicts.DoorVerdictFor(key, null) != DoorVerdict.Blocked;
                verdicts[key] = open;
            }
            if (region.Enabled != open) { region.Enabled = open; changed = true; }
        }
        for (int i = 0, n = node.GetChildCount(); i < n; i++)
            ApplyDoorVerdictsInSubtree(node.GetChild(i), ref verdicts, ref changed);
    }
}
