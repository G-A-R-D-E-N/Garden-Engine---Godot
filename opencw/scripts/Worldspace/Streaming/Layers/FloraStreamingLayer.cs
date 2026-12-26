using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Godot;
using OpenCommonwealth.Flora;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Flora;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.UI.Bootstrap;
using Aabb = Godot.Aabb;
using Slot = OpenCommonwealth.Services.Worldspace.CellResidency.Slot;
using SlotState = OpenCommonwealth.Services.Worldspace.CellResidency.SlotState;

namespace OpenCommonwealth;

internal sealed class FloraStreamingLayer
{
    private const double GrassMinBudgetMs = 0.5;
    private const double GrassLoadingBudgetMs = 50;
    private const double GrassWalkSliceMs = 1.0;
    private const double GrassLoadingWalkSliceMs = 20;
    private const double GrassBoxMarginMetres = 0.25;
    private const int GrassWalkClockEvery = 16;
    private const int GrassPlacedKeepRings = 4;

    private sealed class PlacedWalk
    {
        public required Node PlacedRoot;
        public readonly Stack<Node> PendingNodes = new();
        public readonly List<GrassFootprint> Footprints = new();
        public readonly List<GrassBlocker> Blockers = new();
    }

    private readonly Dictionary<Vector2I, GrassPlacedObjects> _grassPlaced = new();
    private readonly Dictionary<Vector2I, PlacedWalk> _grassWalks = new();
    private readonly Dictionary<string, Aabb?> _grassBoxes = new();
    private GrassRing? _grass;
    private FloraWind? _plantWind;
    private PlantWindMaterials? _plantWindMaterials;
    private bool _grassTried;
    private double _grassTriedScale;
    private bool _grassTriedWind;
    private ulong _grassWalkFrame;
    private double _grassWalkSpentMs;
    private GrassFadeRange? _userFadeRange;
    private bool _userFadeRangeRead;

    private WorldspaceManifest? _manifest;
    private Dictionary<Vector2I, Slot>? _cellSlots;
    private bool _hasLastCell;
    private Vector2I _lastCell;
    private int _radius;
    private bool _loadingMode;

    public GrassRing? Grass => _grass;
    public PlantWindMaterials? WindMaterials => _plantWindMaterials;
    public int GrassQueued => _grass?.QueuedPatches ?? 0;
    public int Instances => _grass?.Instances ?? 0;
    public int GrassDrawn => _grass?.DrawnPatches ?? 0;
    public int CellsPlaced => _grass?.CellsPlaced ?? 0;
    public double MaxPlaceMs => _grass?.MaxPlaceMs ?? 0;
    public double MaxWalkMs => _grass?.MaxWalkMs ?? 0;
    public double MaxLoadingWalkMs => _grass?.MaxLoadingWalkMs ?? 0;

    public void SetFloraVisible(bool visible) => _grass?.SetGrassVisible(visible);

    public void UpdatePlantWind(
        double delta,
        Vector3 viewPosition,
        bool paused,
        IEnumerable<Slot> cellSlots,
        IEnumerable<Slot> persistentSlots,
        bool loadingMode,
        Vector3? windMean)
    {
        var settings = LightingQuality.Settings;
        if (!settings.PlantWind || Engine.IsEditorHint() || windMean is not { } wind)
        {
            DisposePlantWind();
            return;
        }
        if (_plantWind == null)
        {
            _plantWind = new FloraWind();
            _plantWindMaterials = new PlantWindMaterials();
            foreach (var slot in cellSlots.Concat(persistentSlots))
                if (slot.Root != null) _plantWindMaterials.EnqueueRoot(slot.Root);
        }
        _plantWind.UpdateWind(delta, viewPosition, wind, paused, settings.PlantWindEndMeters);
        _plantWindMaterials!.StepVisits(loadingMode ? GrassLoadingWalkSliceMs : GrassWalkSliceMs);
    }

    public void DisposePlantWind()
    {
        _plantWind?.Dispose();
        _plantWind = null;
        _plantWindMaterials?.RestoreOriginals();
        _plantWindMaterials = null;
    }

    public void UpdateGrass(
        Rid scenario,
        bool visibleInTree,
        Vector3 viewPosition,
        bool haveView,
        WorldspaceManifest? manifest,
        TerrainLodRenderer? terrainLod,
        bool loadingMode,
        double integrateBudgetMs,
        double lastIntegrateMs,
        bool hasLastCell,
        Vector2I lastCell,
        int radius,
        Dictionary<Vector2I, Slot> cellSlots)
    {
        _manifest = manifest;
        _cellSlots = cellSlots;
        _hasLastCell = hasLastCell;
        _lastCell = lastCell;
        _radius = radius;
        _loadingMode = loadingMode;

        var settings = LightingQuality.Settings;
        if (!Engine.IsEditorHint()) LeafArm.ApplyLeafQuality(settings);
        if (!settings.Grass || Engine.IsEditorHint() || manifest == null || terrainLod is not { DetailRadius: > 0 } lod)
        {
            DisposeGrass();
            return;
        }
        var fade = UserGrassFade(lod.DetailRadius * WorldGrid.CellSizeGodot)
            ?? (Start: settings.GrassFadeStartMeters, End: settings.GrassFadeEndMeters);
        if (fade.End <= 0)
        {
            DisposeGrass();
            return;
        }
        if (!_grassTried || _grassTriedScale != settings.GrassDensityScale || _grassTriedWind != settings.PlantWind)
        {
            DisposeGrass();
            _manifest = manifest;
            _cellSlots = cellSlots;
            _hasLastCell = hasLastCell;
            _lastCell = lastCell;
            _radius = radius;
            _loadingMode = loadingMode;
            _grassTried = true;
            _grassTriedScale = settings.GrassDensityScale;
            _grassTriedWind = settings.PlantWind;
            _grass = GrassRing.TryCreate(manifest.EditorId ?? "", lod, scenario, PlacedGrass, settings, out var note);
            GD.Print($"WorldspaceStreamer: {note}");
            _grass?.SetGrassVisible(visibleInTree);
        }
        if (_grass == null || !haveView) return;
        _grass.SetFade(fade.Start, fade.End);
        _grass.Loading = loadingMode;
        double budget = loadingMode ? GrassLoadingBudgetMs : Math.Max(GrassMinBudgetMs, integrateBudgetMs - lastIntegrateMs);
        _grass.UpdateRing(viewPosition, budget);
        TrimGrassPlaced();
    }

    private (double Start, double End)? UserGrassFade(double reachMetres)
    {
        if (UiBootstrap.Instance?.PlayerSettings is not { } player
            || GrassFadeRange.UserPosition(player.AppliedValue(GrassFadeRange.SettingId)) is not { } position) return null;
        if (!(position > 0)) return (0, 0);
        if (!_userFadeRangeRead)
        {
            _userFadeRangeRead = true;
            _userFadeRange = GrassFadeRange.Read(EngineSettingDefaults.Number);
            if (_userFadeRange == null) GD.PushWarning("WorldspaceStreamer: grass fade settings unread; the quality tier sets the distance");
        }
        return _userFadeRange?.Metres(position, WorldScale.Fo4UnitsPerMeter, reachMetres);
    }

    public void DisposeGrass()
    {
        _grass?.Dispose();
        _grass = null;
        _grassTried = false;
        _grassPlaced.Clear();
        _grassWalks.Clear();
        _grassBoxes.Clear();
    }

    private void TrimGrassPlaced()
    {
        int side = 2 * _radius + 1;
        if (!_hasLastCell || _grassPlaced.Count <= GrassPlacedKeepRings * side * side) return;
        foreach (var key in _grassPlaced.Keys.Where(cell => WorldGrid.Chebyshev(cell, _lastCell) > _radius).ToList())
            _grassPlaced.Remove(key);
    }

    private GrassPlacedObjects? PlacedGrass(int gridX, int gridY)
    {
        var key = new Vector2I(gridX, gridY);
        if (_grassPlaced.TryGetValue(key, out var known)) return known;
        if (_cellSlots == null || !_cellSlots.TryGetValue(key, out var slot))
        {
            _grassWalks.Remove(key);
            if (!_hasLastCell) return null;
            bool coming = WorldGrid.Chebyshev(key, _lastCell) <= _radius && _manifest != null
                && _manifest.CellsByGrid.TryGetValue(key, out var entry) && !string.IsNullOrEmpty(entry.SceneResPath);
            return coming ? null : GrassPlacedObjects.Empty;
        }
        if (slot.State != SlotState.Resident || slot.Root == null)
        {
            _grassWalks.Remove(key);
            return null;
        }
        if (!_grassWalks.TryGetValue(key, out var walk) || walk.PlacedRoot != slot.Root)
        {
            walk = _grassWalks[key] = new PlacedWalk { PlacedRoot = slot.Root };
            walk.PendingNodes.Push(slot.Root);
        }
        if (!StepPlacedWalk(walk)) return null;
        _grassWalks.Remove(key);
        return _grassPlaced[key] = new GrassPlacedObjects(walk.Footprints, walk.Blockers);
    }

    private bool StepPlacedWalk(PlacedWalk walk)
    {
        ulong frame = Engine.GetProcessFrames();
        if (frame != _grassWalkFrame)
        {
            _grassWalkFrame = frame;
            _grassWalkSpentMs = 0;
        }
        double slice = (_loadingMode ? GrassLoadingWalkSliceMs : GrassWalkSliceMs) - _grassWalkSpentMs;
        if (slice <= 0) return false;
        long start = Stopwatch.GetTimestamp();
        int visited = 0;
        while (walk.PendingNodes.TryPop(out var node))
        {
            string scene = node.SceneFilePath;
            VisitPlaced(node, scene, walk);
            if (++visited % GrassWalkClockEvery == 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= slice) break;
        }
        _grassWalkSpentMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return walk.PendingNodes.Count == 0;
    }

    private void VisitPlaced(Node node, string scene, PlacedWalk walk)
    {
        if (GrassObjectRule.IsPlacedGrass(scene))
        {
            AddFootprint(node, walk.Footprints);
            return;
        }
        if (scene.Length > 0 && node is Node3D placed) AddBlocker(placed, scene, walk.Blockers);
        for (int i = 0, n = node.GetChildCount(); i < n; i++) walk.PendingNodes.Push(node.GetChild(i));
    }

    private static void AddFootprint(Node node, List<GrassFootprint> into)
    {
        if (node is VisualInstance3D visual)
        {
            var box = visual.GetAabb();
            var world = visual.GlobalTransform;
            double s = 1.0 / WorldScale.Fo4ToGodot;
            Span<(double X, double Y)> ground = stackalloc (double X, double Y)[8];
            for (int c = 0; c < 8; c++)
            {
                var corner = world * box.GetEndpoint(c);
                ground[c] = (corner.X * s, -corner.Z * s);
            }
            into.Add(GrassFootprint.FromCorners(ground));
        }
        for (int i = 0, n = node.GetChildCount(); i < n; i++) AddFootprint(node.GetChild(i), into);
    }

    private void AddBlocker(Node3D placed, string scene, List<GrassBlocker> into)
    {
        if (!_grassBoxes.TryGetValue(scene, out var local)) _grassBoxes[scene] = local = LocalBox(placed);
        if (local is not { } box) return;
        var world = placed.GlobalTransform;
        var bounds = world * box;
        Vector3 edgeX = world.Basis.X * box.Size.X, edgeY = world.Basis.Y * box.Size.Y, edgeZ = world.Basis.Z * box.Size.Z;
        double footprint = GrassObjectRule.Footprint(edgeX.X, edgeX.Z, edgeY.X, edgeY.Z, edgeZ.X, edgeZ.Z);
        double scale = GrassObjectRule.BoxScale(scene, bounds.Size.Y, footprint);
        if (scale <= 0) return;
        var inverse = world.AffineInverse();
        double margin = GrassBoxMarginMetres * inverse.Basis.Scale.X;
        var centre = box.GetCenter();
        var half = box.Size * 0.5 * (float)scale;
        var b = inverse.Basis;
        into.Add(new GrassBlocker(
            b.X.X, b.Y.X, b.Z.X, inverse.Origin.X,
            b.X.Y, b.Y.Y, b.Z.Y, inverse.Origin.Y,
            b.X.Z, b.Y.Z, b.Z.Z, inverse.Origin.Z,
            new GrassBlockerBox(centre.X - half.X - margin, centre.Y - half.Y - margin, centre.Z - half.Z - margin,
                centre.X + half.X + margin, centre.Y + half.Y + margin, centre.Z + half.Z + margin),
            bounds.Position.X - GrassBoxMarginMetres, bounds.Position.Z - GrassBoxMarginMetres,
            bounds.End.X + GrassBoxMarginMetres, bounds.End.Z + GrassBoxMarginMetres));
    }

    private static Aabb? LocalBox(Node3D root)
    {
        var toRoot = root.GlobalTransform.AffineInverse();
        Aabb? merged = null;
        MergeBox(root, toRoot, ref merged);
        return merged;
    }

    private static void MergeBox(Node node, Transform3D toRoot, ref Aabb? merged)
    {
        if (node is VisualInstance3D visual)
        {
            var box = toRoot * visual.GlobalTransform * visual.GetAabb();
            merged = merged is { } m ? m.Merge(box) : box;
        }
        for (int i = 0, n = node.GetChildCount(); i < n; i++)
        {
            var child = node.GetChild(i);
            if (child.SceneFilePath.Length == 0) MergeBox(child, toRoot, ref merged);
        }
    }
}
