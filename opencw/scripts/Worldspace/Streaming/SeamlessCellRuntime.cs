using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Lighting.InteriorLight;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.Services.Worldspace.Seamless;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

internal sealed class SeamlessOpenings
{
    public readonly Dictionary<string, List<Node3D>> Plugs = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<ulong> Hidden = new();
    public readonly Dictionary<ulong, uint> Layers = new();
}

internal sealed class SeamlessCellRuntime
{
    private Node3D? _hostRoot;
    private Lighting.EnvironmentController? _exteriorEnv;
    private readonly HashSet<ulong> _attached = new();
    private string? _insideCellKey;
    private CellAudio? _ownedAudio;

    public string? InsideCellKey => _insideCellKey;

    public void Attach(Node3D hostRoot)
    {
        _hostRoot = hostRoot;
        _exteriorEnv = null;
    }

    public void Clear()
    {
        ReleaseOwnedAudio();
        _insideCellKey = null;
        _hostRoot = null;
        _exteriorEnv = null;
        _attached.Clear();
    }

    public Lighting.EnvironmentController? ExteriorEnvironment()
    {
        if (_exteriorEnv != null && GodotObject.IsInstanceValid(_exteriorEnv))
            return _exteriorEnv;
        var root = _hostRoot?.GetTree()?.Root;
        if (root == null) return null;
        _exteriorEnv = FindExteriorEnv(root);
        return _exteriorEnv;
    }

    public SeamlessOpenings? AttachMounted(Node3D cellRoot, string scenePath, SeamlessInteriorEntry entry, bool hideOutsideAir)
    {
        if (!_attached.Add(cellRoot.GetInstanceId())) return null;
        CellSlotLifecycle.MuteUnwiredTriggerAreas(cellRoot);
        InteriorCellPipeline.BindCellCollisionAndNavigation(cellRoot, scenePath);
        InteriorCellPipeline.BindCellVisuals(cellRoot, entry.AllPlugKeys());
        var openings = FindOpenings(cellRoot, entry, hideOutsideAir);
        InteriorCellPipeline.SpawnCellActors(cellRoot, restore: true);
        SoundMarkerEmitter.Bind(cellRoot);
        if (Papyrus() is { } papyrus)
        {
            if (!string.IsNullOrEmpty(scenePath)) papyrus.AttachCell(scenePath, cellRoot);
            papyrus.NotifyCell3DLoaded(cellRoot);
        }
        return openings;
    }

    public static void ApplyPlugs(SeamlessOpenings? openings, HashSet<string> openPlugs)
    {
        if (openings == null) return;
        foreach (var (key, nodes) in openings.Plugs)
            foreach (var node in nodes)
                SetPlugOpen(openings, node, openPlugs.Contains(key));
    }

    public void DetachMounted(Node3D? cellRoot, string cellFormKey)
    {
        if (string.Equals(_insideCellKey, cellFormKey, StringComparison.OrdinalIgnoreCase))
        {
            _insideCellKey = null;
            ReleaseOwnedAudio();
        }
        if (cellRoot == null || !GodotObject.IsInstanceValid(cellRoot) || !_attached.Remove(cellRoot.GetInstanceId())) return;
        GameSaveService.Remember(cellRoot);
        NpcPuppetSpawner.DespawnAll(cellRoot);
        ReferenceEnable.Forget(cellRoot);
        Papyrus()?.NotifyCell3DUnloaded(cellRoot);
    }

    public void EnterInterior(Node3D cellRoot, string cellFormKey, Services.Lighting.InteriorLighting? knownInterior, bool holdExposure = true)
    {
        _insideCellKey = cellFormKey;
        LeveledSpawnHost.PlayerInInterior(_hostRoot, cellFormKey);
        if (ExteriorEnvironment() is { } env)
        {
            if (holdExposure) env.HoldExposureThroughCrossing();
            env.AdoptCell(cellRoot, hideMarkers: true, knownInterior: knownInterior);
        }
        HandAudioTo(cellRoot);
    }

    public void ExitToExterior(bool holdExposure = true)
    {
        _insideCellKey = null;
        LeveledSpawnHost.PlayerOutdoors(_hostRoot, PlayTravelHost.CurrentWorld);
        if (ExteriorEnvironment() is { } env)
        {
            if (holdExposure) env.HoldExposureThroughCrossing();
            env.EnterExterior();
        }
        ReturnAudio();
    }

    public void SettleAfterPortalJump() => ExteriorEnvironment()?.SettleAfterSeamlessJump();

    public static void PlacePlayer(Node3D player, Vector3 position, RigidTransform3D map)
    {
        player.GlobalPosition = position;
        if (player is not PlayerController body)
        {
            player.Rotation = new Vector3(player.Rotation.X, DoorwayPortalTransform.MapYaw(map, player.Rotation.Y), player.Rotation.Z);
            return;
        }
        body._fall.Reset();
        body._yaw = DoorwayPortalTransform.MapYaw(map, body._yaw);
        body.Rotation = new Vector3(0, (float)body._yaw, 0);
        var v = map.TransformDirection(new NumVec3((float)body.Velocity.X, (float)body.Velocity.Y, (float)body.Velocity.Z));
        body.Velocity = new Vector3(v.X, v.Y, v.Z);
    }

    public static bool PrepareCell(Node3D instance, SeamlessInteriorEntry entry)
    {
        if (!VerifySceneIdentity(instance, entry)) return false;
        Services.Materials.OpenPbr.SpecularHazeRetroBinder.Bind(instance);
        return true;
    }

    public static string ReadDoorFormKey(Node3D door) =>
        door.HasMeta(DoorToggle.FormKeyMeta) ? door.GetMeta(DoorToggle.FormKeyMeta).AsString() : "";

    public static void SetSeamlessDoorOpen(Node3D door, bool open)
    {
        if (!GodotObject.IsInstanceValid(door)) return;
        if (DoorToggle.IsOpen(door) != open)
            DoorToggle.Toggle(door);
    }

    public static Node3D? FindNodeByFormKey(Node root, string formKey)
    {
        if (string.IsNullOrEmpty(formKey)) return null;
        foreach (var node in Walk(root))
        {
            if (node is Node3D n3d && string.Equals(ReadDoorFormKey(n3d), formKey, StringComparison.OrdinalIgnoreCase))
                return n3d;
        }
        return null;
    }

    public static Aabb? MeasureCellBounds(Node3D cellRoot)
    {
        Aabb? bounds = null;
        var stack = new Stack<Node>();
        stack.Push(cellRoot);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.IsInGroup(InteriorPortals.OutsideAirGroup)) continue;
            if (node is MeshInstance3D { Mesh: { } mesh } meshNode)
            {
                var box = meshNode.GlobalTransform * mesh.GetAabb();
                bounds = bounds is { } merged ? merged.Merge(box) : box;
            }
            for (int i = node.GetChildCount() - 1; i >= 0; i--)
                stack.Push(node.GetChild(i));
        }
        return bounds;
    }

    private static SeamlessOpenings FindOpenings(Node3D cellRoot, SeamlessInteriorEntry entry, bool hideOutsideAir)
    {
        var plugs = entry.AllPlugKeys();
        var missing = new HashSet<string>(plugs, StringComparer.OrdinalIgnoreCase);
        var openings = new SeamlessOpenings();
        foreach (var node in Walk(cellRoot))
        {
            if (node is not Node3D n3d) continue;
            string key = ReadDoorFormKey(n3d);
            if (key.Length > 0 && plugs.Contains(key))
            {
                missing.Remove(key);
                if (!openings.Plugs.TryGetValue(key, out var list)) openings.Plugs[key] = list = new List<Node3D>();
                list.Add(n3d);
            }
            else if (n3d.IsInGroup(InteriorPortals.OutsideAirGroup))
            {
                if (hideOutsideAir) n3d.Visible = false;
                foreach (var child in Walk(n3d))
                    if (child is CollisionObject3D col) col.CollisionLayer = 0;
            }
        }
        if (missing.Count > 0)
            GD.PushWarning($"[Seamless] {cellRoot.Name}: no node for plug refs {string.Join(", ", missing)}; they stay visible.");
        return openings;
    }

    private static void SetPlugOpen(SeamlessOpenings openings, Node3D node, bool open)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        ulong id = node.GetInstanceId();
        if (open && node.Visible && openings.Hidden.Add(id)) node.Visible = false;
        else if (!open && openings.Hidden.Remove(id)) node.Visible = true;
        foreach (var child in Walk(node))
        {
            if (child is not CollisionObject3D col) continue;
            ulong colId = col.GetInstanceId();
            if (open && openings.Layers.TryAdd(colId, col.CollisionLayer)) col.CollisionLayer = 0;
            else if (!open && openings.Layers.Remove(colId, out uint layer)) col.CollisionLayer = layer;
        }
    }

    private static IEnumerable<Node> Walk(Node root, bool descendIntoViewports = true)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            if (!descendIntoViewports && node is SubViewport) continue;
            for (int i = node.GetChildCount() - 1; i >= 0; i--)
                stack.Push(node.GetChild(i));
        }
    }

    private static bool VerifySceneIdentity(Node3D instance, SeamlessInteriorEntry entry)
    {
        if (!instance.HasMeta(CompiledCellFormat.CellFormKeyMetadata))
        {
            GD.PushWarning($"[Seamless] Missing {CompiledCellFormat.CellFormKeyMetadata} meta for {entry.EditorId}; falling back to load door.");
            return false;
        }
        string? cellKey = instance.GetMeta(CompiledCellFormat.CellFormKeyMetadata).AsString();
        int? fmt = IntMeta(instance, CompiledCellFormat.FormatMetadata);
        int? rule = IntMeta(instance, InteriorPortals.RuleMeta);
        if (entry.IdentityMatches(cellKey, fmt, rule, out string why)) return true;
        GD.PushWarning($"[Seamless] Identity mismatch for {entry.EditorId}: {why}; falling back to load door.");
        return false;
    }

    private static int? IntMeta(Node node, string name)
    {
        if (!node.HasMeta(name)) return null;
        var value = node.GetMeta(name);
        return value.VariantType == Variant.Type.Int ? value.AsInt32() : null;
    }

    private void HandAudioTo(Node3D cellRoot)
    {
        var player = ActorRegistry.Player?.Node as PlayerController;
        if (CellAudio.Current is { } current && GodotObject.IsInstanceValid(current))
        {
            current.TransitionTo(cellRoot, player);
            return;
        }
        if (_hostRoot?.GetParent() is not { } parent || !GodotObject.IsInstanceValid(parent)) return;
        _ownedAudio = CellAudio.Attach(parent, cellRoot, player);
    }

    private void ReturnAudio()
    {
        if (_ownedAudio != null)
        {
            ReleaseOwnedAudio();
            return;
        }
        if (CellAudio.Current is not { } current || !GodotObject.IsInstanceValid(current)) return;
        if (ExteriorCellRoot() is { } root)
            current.TransitionTo(root, ActorRegistry.Player?.Node as PlayerController);
    }

    private void ReleaseOwnedAudio()
    {
        var owned = _ownedAudio;
        _ownedAudio = null;
        if (owned == null || !GodotObject.IsInstanceValid(owned)) return;
        owned.GetParent()?.RemoveChild(owned);
        owned.QueueFree();
    }

    private Node3D? ExteriorCellRoot()
    {
        if (_hostRoot is not WorldspaceStreamer streamer || !GodotObject.IsInstanceValid(streamer)) return null;
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return null;
        return streamer.ResidentCellRoot(WorldGrid.ToGrid(player.GlobalPosition));
    }

    private PapyrusRuntime? Papyrus() =>
        _hostRoot != null && GodotObject.IsInstanceValid(_hostRoot) ? PapyrusRuntime.Find(_hostRoot) : null;

    private static Lighting.EnvironmentController? FindExteriorEnv(Node root)
    {
        foreach (var node in Walk(root, descendIntoViewports: false))
        {
            if (node is Lighting.EnvironmentController env) return env;
        }
        return null;
    }
}
