using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PowerArmorFrameBodies
{
    private const float FloorProbeMeters = 500f;
    private const float SyncSeconds = 0.5f;
    private const string ProxyMeta = "fo4_power_armor_proxy";
    private const string HiddenMeta = "fo4_power_armor_hidden";
    private const string HomeMeta = "fo4_power_armor_home";
    private static StringName? _furnitureGroupSn;
    private static StringName? _formKeyMetaSn;
    private static StringName? _proxyMetaSn;
    private static StringName FurnitureGroupSn => _furnitureGroupSn ??= new("furniture");
    private static StringName FormKeyMetaSn => _formKeyMetaSn ??= new("fo4_form_key");
    private static StringName ProxyMetaSn => _proxyMetaSn ??= new(ProxyMeta);

    private readonly CharacterBody3D _player;
    private readonly List<PhysicsBody3D> _passThrough = [];
    private readonly List<(Node3D Node, string Key)> _proxies = [];
    private readonly HashSet<string> _settled = new(StringComparer.OrdinalIgnoreCase);
    private float _wait;
    private bool _hadFrames;
    private PowerArmorAudio? _audio;

    public PowerArmorFrameBodies(CharacterBody3D player) => _player = player;

    public void Refresh() => _wait = 0f;

    internal static bool CanPlaceAtPlayer(CharacterBody3D player)
    {
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree() || player.GetWorld3D()?.DirectSpaceState is not { } space) return true;
        return TryFindFloor(space, player, out _, out _);
    }

    private static bool TryFindFloor(PhysicsDirectSpaceState3D space, CharacterBody3D player, out Node3D cell, out Vector3 point)
    {
        cell = null!;
        point = default;
        var at = player.GlobalPosition;
        using var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * (float)DropPlacement.ProbeUpMeters, at + Vector3.Down * FloorProbeMeters);
        query.Exclude = new Godot.Collections.Array<Rid> { player.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0 || WorkshopScene.CellOf(hit["collider"].As<Node>()) is not { } hitCell) return false;
        cell = hitCell;
        point = hit["position"].AsVector3();
        return true;
    }

    public void Place(PowerArmorFrame frame)
    {
        Refresh();
        if (!_player.IsInsideTree() || _player.GetWorld3D()?.DirectSpaceState is not { } space) return;
        if (!TryFindFloor(space, _player, out var cell, out var point)) return;
        var local = cell.ToLocal(point);
        frame.Placement = new PowerArmorPlacement(CellKey(cell), local.X, local.Y, local.Z, _player.GlobalRotation.Y - cell.GlobalRotation.Y);
    }

    private static bool HasAnyFrames(PowerArmorSession session)
    {
        foreach (var _ in session.Frames) return true;
        return false;
    }

    public void Tick(PowerArmorSession session, float dt)
    {
        (_audio ??= new PowerArmorAudio(_player)).Tick(session);
        if ((_wait -= dt) > 0f) return;
        _wait = SyncSeconds;
        bool active = HasAnyFrames(session) || session.Occupied is not null || _passThrough.Count > 0;
        if (!active && !_hadFrames) return;
        _hadFrames = active;
        if (!_player.IsInsideTree() || _player.GetTree() is not { } tree) return;
        ReleasePassThrough();
        _proxies.Clear();
        _settled.Clear();
        SyncPlacedFrames(tree, session, _proxies, _settled);
        SyncProxies(session, _proxies, _settled);
        SpawnMissingFrames(tree, session, _settled);
    }

    private void SyncPlacedFrames(SceneTree tree, PowerArmorSession session, List<(Node3D Node, string Key)> proxies, HashSet<string> settled)
    {
        var members = tree.GetNodesInGroup(FurnitureGroupSn);
        using var untyped = (Godot.Collections.Array)members;
        var formKeyMeta = FormKeyMetaSn;
        var proxyMeta = ProxyMetaSn;
        for (int i = 0, count = members.Count; i < count; i++)
        {
            if (members[i] is not Node3D node || node.IsQueuedForDeletion() || !node.HasMeta(formKeyMeta)) continue;
            string key;
            using (var meta = node.GetMeta(formKeyMeta))
                key = meta.AsString();
            if (node.HasMeta(proxyMeta))
            {
                proxies.Add((node, key));
                continue;
            }
            SyncPlacedNode(node, key, session, settled);
        }
    }

    private void SyncPlacedNode(Node3D node, string key, PowerArmorSession session, HashSet<string> settled)
    {
        var frame = session.Find(key);
        if (frame is not null && WornByOther(frame)) return;
        if (frame is not null && ReferenceEquals(frame, session.Occupied))
        {
            SetHidden(node, true);
            return;
        }
        if (frame?.Placement is not { } at)
        {
            SendHome(node);
            return;
        }
        if (WorkshopScene.CellOf(node) is { } cell && CellKey(cell) == at.Cell)
        {
            Show(node, cell, at);
            settled.Add(key);
        }
        else SetHidden(node, true);
    }

    private void SyncProxies(PowerArmorSession session, List<(Node3D Node, string Key)> proxies, HashSet<string> settled)
    {
        foreach (var (node, key) in proxies)
        {
            if (session.Find(key) is { Placement: { } at } frame && !ReferenceEquals(frame, session.Occupied)
                && WorkshopScene.CellOf(node) is { } cell && CellKey(cell) == at.Cell && settled.Add(key))
                Show(node, cell, at);
            else node.QueueFree();
        }
    }

    private void SpawnMissingFrames(SceneTree tree, PowerArmorSession session, HashSet<string> settled)
    {
        foreach (var frame in session.Frames)
        {
            if (frame.Placement is not { } at || ReferenceEquals(frame, session.Occupied) || settled.Contains(frame.RefKey)) continue;
            if (CellNode(tree.Root, at.Cell) is not { } cell || Build(frame) is not { } node) continue;
            cell.AddChild(node);
            Show(node, cell, at);
        }
    }

    private static bool WornByOther(PowerArmorFrame frame)
    {
        if (!ContainerLedger.Current.Wearers.IsTakenFrom(frame.RefKey, LiveStateStore.PlayerKey)) return false;
        frame.Placement = null;
        return true;
    }

    private void Show(Node3D node, Node3D cell, PowerArmorPlacement at)
    {
        var target = cell.ToGlobal(new Vector3((float)at.X, (float)at.Y, (float)at.Z));
        if (!node.HasMeta(HiddenMeta) && node.GlobalPosition.IsEqualApprox(target)) return;
        if (!node.HasMeta(HomeMeta)) node.SetMeta(HomeMeta, node.Transform);
        SetHidden(node, false);
        node.GlobalPosition = target;
        node.GlobalRotation = new Vector3(0f, (float)at.Yaw + cell.GlobalRotation.Y, 0f);
        PassThrough(node);
    }

    private static void SendHome(Node3D node)
    {
        if (node.HasMeta(HomeMeta))
        {
            node.Transform = node.GetMeta(HomeMeta).AsTransform3D();
            node.RemoveMeta(HomeMeta);
        }
        SetHidden(node, false);
    }

    private static void SetHidden(Node3D node, bool hidden)
    {
        if (hidden)
        {
            if (!node.HasMeta(HiddenMeta)) node.SetMeta(HiddenMeta, (int)node.ProcessMode);
            node.Visible = false;
            node.ProcessMode = Node.ProcessModeEnum.Disabled;
        }
        else if (node.HasMeta(HiddenMeta))
        {
            node.Visible = true;
            node.ProcessMode = (Node.ProcessModeEnum)node.GetMeta(HiddenMeta).AsInt32();
            node.RemoveMeta(HiddenMeta);
        }
    }

    private void PassThrough(Node node)
    {
        if (node is PhysicsBody3D body && !_passThrough.Contains(body))
        {
            _player.AddCollisionExceptionWith(body);
            _passThrough.Add(body);
        }
        foreach (var child in node.GetChildren()) PassThrough(child);
    }

    private void ReleasePassThrough()
    {
        if (_passThrough.Count == 0) return;
        if (_player.GetNodeOrNull<CollisionShape3D>("Collision") is not { Shape: { } shape } own || _player.GetWorld3D()?.DirectSpaceState is not { } space) return;
        using var query = new PhysicsShapeQueryParameters3D
        {
            Shape = shape,
            Transform = own.GlobalTransform,
            Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() },
        };
        var touching = new HashSet<ulong>();
        foreach (var hit in space.IntersectShape(query)) touching.Add(hit["collider_id"].AsUInt64());
        for (var i = _passThrough.Count - 1; i >= 0; i--)
        {
            var body = _passThrough[i];
            if (GodotObject.IsInstanceValid(body))
            {
                if (touching.Contains(body.GetInstanceId())) continue;
                _player.RemoveCollisionExceptionWith(body);
            }
            _passThrough.RemoveAt(i);
        }
    }

    private static string CellKey(Node3D cell) => cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();

    private static Node3D? CellNode(Node node, string key)
    {
        if (node is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata)) return CellKey(cell) == key ? cell : null;
        foreach (var child in node.GetChildren())
            if (CellNode(child, key) is { } found) return found;
        return null;
    }

    private static Node3D? Build(PowerArmorFrame frame)
    {
        Node3D? node;
        using (var scene = BuiltObjectSpawner.SceneOf(frame.BaseKey))
            node = scene is null ? null : BuiltObjectSpawner.InstantiateBuilt(scene);
        if (node is null)
        {
            var fallback = new Node3D();
            if (!PowerArmorEntryChoreography.TryAttachStaticFrame(fallback)) { fallback.Free(); return null; }
            node = fallback;
        }
        node.SetMeta("fo4_form_key", frame.RefKey);
        node.SetMeta("fo4_base_form_key", frame.BaseKey);
        node.SetMeta("fo4_base_type", "Furniture");
        if (PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).Name(frame.BaseKey), out var name) && name is not null)
            node.SetMeta("fo4_base_name", name);
        node.SetMeta(ProxyMeta, true);
        node.AddToGroup("furniture");
        if (!BuiltObjectSpawner.HasCollision(node)) node.AddChild(BuiltObjectSpawner.Body(node));
        return node;
    }
}
