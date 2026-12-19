using System;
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
        host.AddChild(cell);
        BindCellCollisionAndNavigation(cell, scenePath);
        BindCellVisuals(cell);
        AttachCellRuntime(host, cell, scenePath, player, adapter, cellLoaded);
    }

    internal static void BindCellCollisionAndNavigation(Node3D cell, string scenePath)
    {
        PlayerSolids.Apply(cell);
        PromoteClutter(cell);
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

    internal static void BindCellVisuals(Node3D cell)
    {
        ShadowSides.WithGlassTwins(cell);
        FxBinder.BindCell(cell);
        Visibility.RoomPortalCuller.AttachToCell(cell);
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
