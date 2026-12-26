using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class InteriorCellPipeline
{
    public static void SpawnCellActors(Node3D cell, bool restore)
    {
        NpcPuppetSpawner.SpawnAll(cell);
        if (restore)
        {
            GameSaveService.RestoreCell(cell);
        }
    }

    public static void PrepareInterior(
        Node host,
        Node3D cell,
        string scenePath,
        PlayerController? player,
        IPlayInteriorHost adapter,
        Action<Node, Node> cellLoaded)
    {
        CellSlotLifecycle.MuteUnwiredTriggerAreas(cell);
        host.AddChild(cell);
        BindCellCollisionAndNavigation(cell, scenePath);
        BindCellVisuals(cell);
        AttachCellRuntime(host, cell, scenePath, player, adapter, cellLoaded);
    }

    internal static void BindCellCollisionAndNavigation(Node3D cell, string scenePath)
    {
        PlayerSolids.Apply(cell);
        PromoteClutter(cell);
        OpenCommonwealth.Services.Gameplay.PropConstraints.Attach(cell);
        ReferenceEnable.Register(cell);
        NavService.AttachCell(cell, scenePath);
    }

    private static void PromoteClutter(Node3D cell)
    {
        if (!PlayRecordAccess.HasRecords)
        {
            ClutterBodies.Promote(cell);
            return;
        }
        PlayRecordAccess.TryReadRecords(
            records => ClutterBodies.Promote(cell, new RadicleRecordReader(records)),
            ex => GD.PushWarning($"[Interior] clutter promotion failed: {ex.Message}"));
    }

    internal static void BindCellVisuals(Node3D cell, IReadOnlySet<string>? excludedFormKeys = null)
    {
        DecalMaterialHydrator.Hydrate(cell);
        GlassMaterialHydrator.Hydrate(cell);
        EffectMaterialHydrator.Hydrate(cell);
        NifVisibilityRestStateApplier.Apply(cell);
        ShadowSides.WithGlassTwins(cell);
        FxBinder.BindCell(cell);
        var culler = Visibility.RoomPortalCuller.AttachToCell(cell);
        if (culler is not { HasLeakCache: true })
            CellArchitecturalOccluderBuilder.BuildForCell(cell);
        var q = Lighting.LightingQuality.Settings;
        CellStaticMultiMeshBatcher.OptimizeCell(
            cell,
            new CellOptOptions
            {
                MaxClutterEnd = q.ClutterMaxEndMetres > 0f
                    ? q.ClutterMaxEndMetres
                    : CellStaticMultiMeshBatcher.DefaultClutterMaxEndMetres,
                SmallShadowCullExtentMetres = q.SmallShadowCullExtentMetres,
                DisableReflectionProbes = false,
                LocalLightFadeBeginMetres = q.LocalLightFadeBeginMetres,
                DisableMediaVolumes = false,
                SmallPropCullExtentMetres = q.SmallPropCullExtentMetres,
                SmallPropCullRangeMetres = q.SmallPropCullRangeMetres,
                FastTransmissionGlass = q.FastTransmissionGlass,
                FastBaselinePbr = q.FastBaselinePbr,
                DisableBatching = culler is { HasLeakCache: true } || culler is { Cullable: > 0 },
                ExcludedFormKeys = excludedFormKeys,
            });
        Lighting.DryInteriorShaderCache.ApplyToCell(cell);
        NonskinSubsurfaceBinder.Bind(cell);
        Lighting.RayEmissionAtlas.PublishCell(cell);
    }

    private static void AttachCellRuntime(
        Node host,
        Node3D cell,
        string scenePath,
        PlayerController? player,
        IPlayInteriorHost adapter,
        Action<Node, Node> cellLoaded)
    {
        SpawnCellActors(cell, true);
        adapter.AttachInteriorCell(scenePath, cell);
        cellLoaded(host, cell);
        SoundMarkerEmitter.Bind(cell);
        CellAudio.Attach(cell, cell, player);
    }
}
