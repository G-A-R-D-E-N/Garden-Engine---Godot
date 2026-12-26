using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;

namespace OpenCommonwealth;

public static class HlodNearRingRetention
{
    public const double DefaultMaxErrorMetres = 0.005;
    private static readonly StringName FormKeyMeta = CellTscnWriter.FormKeyMeta;
    private static readonly HashSet<string> RetainedScratch = new(StringComparer.OrdinalIgnoreCase);
    private static bool? _enabledOverride;

    public static bool Enabled
    {
        get => _enabledOverride ?? string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_HLOD_NEAR_RETENTION"), "1", StringComparison.Ordinal);
        set => _enabledOverride = value;
    }

    public static bool CanRetainObject(HlodObjectTable objects, int obj, double fo4ToGodot, double maxErrorMetres = DefaultMaxErrorMetres)
    {
        if (obj < 0 || obj >= objects.Count) return false;
        if (obj >= objects.SlotCounts.Length || objects.SlotCounts[obj] == 0) return false;
        if (obj >= objects.SimplifiedSlots.Length || objects.SimplifiedSlots[obj] == 0) return false;
        if (obj < objects.NearLimits.Length && objects.NearLimits[obj] > 0f) return false;
        if (obj < objects.Flags.Length && (objects.Flags[obj] & HlodObjectFlags.InitiallyDisabled) != 0) return false;
        int errIdx = obj * HlodConstants.MaxSlots + 1;
        if (errIdx >= objects.Errors.Length) return false;
        double errMetres = objects.Errors[errIdx] * fo4ToGodot;
        return double.IsFinite(errMetres) && errMetres >= 0.0 && errMetres <= maxErrorMetres;
    }

    public static int HideRetainedVisuals(Node3D cellRoot, HlodRenderer hlod, HlodOwner owner, double fo4ToGodot, double maxErrorMetres = DefaultMaxErrorMetres)
    {
        if (!Enabled || !GodotObject.IsInstanceValid(cellRoot)) return 0;
        var objects = hlod.Objects;
        var owned = hlod.ObjectsOf(owner);
        if (owned.Count == 0) return 0;

        var retainedFormKeys = RetainedScratch;
        retainedFormKeys.Clear();
        for (int i = 0; i < owned.Count; i++)
        {
            int obj = owned[i];
            if (!CanRetainObject(objects, obj, fo4ToGodot, maxErrorMetres)) continue;
            string fk = objects.FormKeys[obj];
            if (!string.IsNullOrEmpty(fk)) retainedFormKeys.Add(fk);
        }
        if (retainedFormKeys.Count == 0) return 0;

        int hidden = 0;
        try
        {
            WalkEligibleStaticMeshes(cellRoot, retainedFormKeys, (_, mi) =>
            {
                mi.Visible = false;
                hidden++;
            });
        }
        finally { retainedFormKeys.Clear(); }
        return hidden;
    }

    internal static void WalkEligibleStaticMeshes(Node root, HashSet<string> targetFormKeys, Action<string, MeshInstance3D> onMesh) =>
        WalkEligibleStaticMeshesCore(root, targetFormKeys, inheritedFormKey: null, onMesh);

    private static void WalkEligibleStaticMeshesCore(Node node, HashSet<string> targetFormKeys, string? inheritedFormKey, Action<string, MeshInstance3D> onMesh)
    {
        if (ShouldSkipNode(node)) return;
        string? activeFk = inheritedFormKey;
        if (activeFk == null)
        {
            string? fk = ReadFormKey(node);
            if (!string.IsNullOrEmpty(fk))
            {
                if (!targetFormKeys.Contains(fk)) return;
                activeFk = fk;
            }
        }
        if (activeFk != null && node is MeshInstance3D mi && mi.Visible && mi.Skeleton.IsEmpty && mi.GetBlendShapeCount() == 0)
            onMesh(activeFk, mi);

        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            WalkEligibleStaticMeshesCore(node.GetChild(i), targetFormKeys, activeFk, onMesh);
    }

    private static bool ShouldSkipNode(Node node)
    {
        if (!GodotObject.IsInstanceValid(node)) return true;
        if (node is PhysicsBody3D or CollisionShape3D or OccluderInstance3D or NavigationRegion3D or Light3D or ReflectionProbe or MultiMeshInstance3D) return true;
        using var script = node.GetScript();
        return script.VariantType != Variant.Type.Nil;
    }

    private static string? ReadFormKey(Node node)
    {
        if (node.HasMeta(FormKeyMeta))
        {
            using var meta = node.GetMeta(FormKeyMeta);
            return meta.AsString();
        }
        return RefNodeName.FormKey(node.Name);
    }
}
