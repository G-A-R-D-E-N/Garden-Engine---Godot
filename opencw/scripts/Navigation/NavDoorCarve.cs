using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal static class NavDoorCarve
{
    internal static string TokenOf(Node3D? door) => "Door:" + (door is not null && GodotObject.IsInstanceValid(door) ? door.GetMeta(DoorToggle.FormKeyMeta, "").AsString() : string.Empty);

    internal static string? DoorKeyOf(Node3D? node) =>
        node is not null && GodotObject.IsInstanceValid(node) && node.HasMeta(DoorToggle.FormKeyMeta) ? node.GetMeta(DoorToggle.FormKeyMeta).AsString() : null;

    internal static bool IsTeleport(Node3D? door) => door is not null && GodotObject.IsInstanceValid(door) && door.IsInGroup("teleport_doors");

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
        bool hasOpenMeta = door.HasMeta(DoorToggle.OpenMeta);
        if (hasOpenMeta)
        {
            using var meta = door.GetMeta(DoorToggle.OpenMeta);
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
            var world = NavObstacleBinder.MeasureWorldBounds(door);
            if (world is not { } box || box.FootprintArea < 1e-4f) return false;
            NavObstacleBinder.Attach(door, token, CellKeyFor(door), null, true);
            return true;
        }
        return NavObstacleBinder.Detach(door, token);
    }

    internal static string CellKeyFor(Node3D node)
    {
        for (Node? cur = node; cur is not null && GodotObject.IsInstanceValid(cur); cur = cur.GetParent())
        {
            if (cur is Node3D n3d && n3d.HasMeta(Services.CellCompiler.CellFormKeyMetadata))
                return n3d.GetMeta(Services.CellCompiler.CellFormKeyMetadata).AsString();
        }
        return string.Empty;
    }

    internal static int ApplyDoorCarve(Node root, string doorFormKey, bool open, out bool changed)
    {
        var (count, regionChanged) = UpdateDoorOpen(root, doorFormKey, open);
        changed = regionChanged;
        if (count == 0 || !regionChanged) return count;
        bool shouldCarve = ShouldCarveFor(open, NavService.DoorVerdicts.DoorVerdictFor(doorFormKey, null));
        foreach (var child in root.FindChildren("*", "Node3D", true, false))
        {
            if (child is not Node3D node || !string.Equals(DoorKeyOf(node), doorFormKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsTeleport(node)) CarveDoor(node, shouldCarve);
        }
        if (root is Node3D doorRoot && string.Equals(DoorKeyOf(doorRoot), doorFormKey, StringComparison.OrdinalIgnoreCase) && !IsTeleport(doorRoot))
            CarveDoor(doorRoot, shouldCarve);
        return count;
    }

    internal static void RefreshDoorCarves(Node root, string? doorFormKey)
    {
        var candidates = new List<Node3D>();
        if (root is Node3D self && GodotObject.IsInstanceValid(self)) candidates.Add(self);
        foreach (var child in root.FindChildren("*", "Node3D", true, false))
            if (child is Node3D node && GodotObject.IsInstanceValid(node)) candidates.Add(node);
        foreach (var node in candidates)
        {
            var key = DoorKeyOf(node);
            if (string.IsNullOrEmpty(key)) continue;
            if (doorFormKey is not null && !string.Equals(key, doorFormKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (!GodotObject.IsInstanceValid(node) || IsTeleport(node)) continue;
            var verdict = NavService.DoorVerdicts.DoorVerdictFor(key, null);
            CarveDoor(node, ShouldCarveCurrentState(node, verdict));
        }
    }

    internal static (int Count, bool Changed) UpdateDoorOpen(Node root, string doorFormKey, bool open)
    {
        if (!GodotObject.IsInstanceValid(root)) return (0, false);
        var count = 0;
        var changed = false;
        var regions = root.FindChildren("*", "NavigationRegion3D", true, false);
        for (int i = 0; i < regions.Count; i++)
        {
            if (regions[i] is not NavigationRegion3D region || !region.HasMeta(NavmeshBuilder.DoorMeta)) continue;
            using var meta = region.GetMeta(NavmeshBuilder.DoorMeta);
            if (!string.Equals(meta.AsString(), doorFormKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (region.Enabled != open) { region.Enabled = open; changed = true; }
            count++;
        }
        return (count, changed);
    }

    internal static bool ApplyDoorVerdicts(Node nav)
    {
        if (!GodotObject.IsInstanceValid(nav)) return false;
        var regions = nav.FindChildren("*", "NavigationRegion3D", true, false);
        if (regions.Count == 0) return false;
        Dictionary<string, bool>? verdicts = null;
        var changed = false;
        for (int i = 0; i < regions.Count; i++)
        {
            if (regions[i] is not NavigationRegion3D region || !region.HasMeta(NavmeshBuilder.DoorMeta)) continue;
            using var meta = region.GetMeta(NavmeshBuilder.DoorMeta);
            var key = meta.AsString();
            verdicts ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (!verdicts.TryGetValue(key, out var open))
            {
                open = NavService.DoorVerdicts.DoorVerdictFor(key, null) != DoorVerdict.Blocked;
                verdicts[key] = open;
            }
            if (region.Enabled != open) { region.Enabled = open; changed = true; }
        }
        return changed;
    }
}
