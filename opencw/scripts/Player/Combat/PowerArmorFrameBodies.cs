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

    private readonly CharacterBody3D _player;
    private readonly List<PhysicsBody3D> _passThrough = [];
    private float _wait;

    public PowerArmorFrameBodies(CharacterBody3D player) => _player = player;

    public void Refresh() => _wait = 0f;

    public void Place(PowerArmorFrame frame)
    {
        Refresh();
        if (!_player.IsInsideTree() || _player.GetWorld3D()?.DirectSpaceState is not { } space) return;
        var at = _player.GlobalPosition;
        using var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * (float)DropPlacement.ProbeUpMeters, at + Vector3.Down * FloorProbeMeters);
        query.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0 || WorkshopScene.CellOf(hit["collider"].As<Node>()) is not { } cell) return;
        var local = cell.ToLocal(hit["position"].AsVector3());
        frame.Placement = new PowerArmorPlacement(CellKey(cell), local.X, local.Y, local.Z, _player.GlobalRotation.Y - cell.GlobalRotation.Y);
    }

    public void Tick(PowerArmorSession session, float dt)
    {
        if ((_wait -= dt) > 0f || !_player.IsInsideTree() || _player.GetTree() is not { } tree) return;
        _wait = SyncSeconds;
        ReleasePassThrough();
        var proxies = new List<(Node3D Node, string Key)>();
        var settled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SyncPlacedFrames(tree, session, proxies, settled);
        SyncProxies(session, proxies, settled);
        SpawnMissingFrames(tree, session, settled);
    }

    private void SyncPlacedFrames(SceneTree tree, PowerArmorSession session, List<(Node3D Node, string Key)> proxies, HashSet<string> settled)
    {
        foreach (var member in tree.GetNodesInGroup("furniture"))
        {
            if (member is not Node3D node || node.IsQueuedForDeletion() || !node.HasMeta("fo4_form_key")) continue;
            var key = node.GetMeta("fo4_form_key").AsString();
            if (node.HasMeta(ProxyMeta))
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
        using var scene = BuiltObjectSpawner.SceneOf(frame.BaseKey);
        if (scene is null || BuiltObjectSpawner.InstantiateBuilt(scene) is not { } node) return null;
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
