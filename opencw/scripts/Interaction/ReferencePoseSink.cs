using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Events;

namespace OpenCommonwealth;

public sealed class ReferencePoseSink(NifAnimationClipSource clips) : IAnimationSink
{
    private const string DoorSwingChild = "DoorSwingPlayer";

    private readonly Dictionary<string, Transform3D> _rest = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Transform3D> _applied = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ulong> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _told = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node3D> _activeNodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (AnimationPlayer Player, string Name, AnimationMixer.AnimationFinishedEventHandler Handler)> _players = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _finished = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _backwards = new(StringComparer.OrdinalIgnoreCase);
    private readonly FurnitureModelRigs _rigs = new();
    private readonly ObjectClipRigs _objectRigs = new(clips);

    internal NifAnimationClipSource Clips { get; } = clips;

    public void Started(string refKey, AnimationClip clip) => Started(refKey, clip, backwards: false);

    public void Started(string refKey, AnimationClip clip, bool backwards)
    {
        DetachPlayer(refKey, stopCurrent: false);
        if (backwards) _backwards.Add(refKey);
        else _backwards.Remove(refKey);
        if (NifAnimationClipSource.NodeOf(refKey) is { } active && GodotObject.IsInstanceValid(active)) _activeNodes[refKey] = active;
        var hkx = ObjectClipRigs.Is(clip);
        if (hkx) _objectRigs.Prepare(refKey, clip);
        if (NifAnimationClipSource.PlayerOf(refKey, clip.Name) is { } match && GodotObject.IsInstanceValid(match.Player))
        {
            void Finished(StringName name)
            {
                if (string.Equals(name.ToString(), match.Name, StringComparison.Ordinal)) _finished.Add(refKey);
            }
            match.Player.AnimationFinished += Finished;
            _players[refKey] = (match.Player, match.Name, Finished);
            if (backwards) match.Player.PlayBackwards(match.Name);
            else match.Player.Play(match.Name);
            return;
        }
        var startSeconds = backwards ? clip.Seconds : 0;
        if (hkx || _rigs.Pose(refKey, clip, startSeconds)) return;
        if (DrivenNode(refKey) is { } driven && MovingPartRig.For(driven, clip.PoseBlocked is not null) is { } rig)
        {
            rig.Seek(clip.Name, startSeconds);
            return;
        }
        if (clip.PoseBlocked is { } reason && _told.Add(refKey + "|" + clip.Name)) GD.Print($"[Animation] {refKey} {clip.Name}: not driven, {reason}; the node stays in its closed pose.");
        if (clip.Root is not null && DrivenNode(refKey) is { } node) Capture(refKey, node);
    }

    public void Stepped(string refKey, AnimationClip clip, double seconds)
    {
        if (_players.ContainsKey(refKey) || ObjectClipRigs.Is(clip) || _rigs.Pose(refKey, clip, seconds) || DrivenNode(refKey) is not { } node) return;
        if (MovingPartRig.For(node, false) is { } rig)
        {
            rig.Seek(clip.Name, seconds);
            return;
        }
        if (clip.Root is not { } root || !_nodes.TryGetValue(refKey, out var id)
            || id != node.GetInstanceId() || !_rest.TryGetValue(refKey, out var rest)) return;
        var beforeGlobal = node.GlobalTransform;
        var beforeBounds = NavObstacleBinder.MeasureLocalBounds(node);
        var delta = root.At(seconds).ToGodot(WorldScale.Fo4ToGodot);
        var move = new Transform3D(new Basis(new Quaternion(delta.Rotation.X, delta.Rotation.Y, delta.Rotation.Z, delta.Rotation.W)),
            new Vector3(delta.Translation.X, delta.Translation.Y, delta.Translation.Z));
        node.Transform = _applied[refKey] = rest * move;
        CarryRootFallbackRiders(node, beforeGlobal, node.GlobalTransform, beforeBounds);
    }

    public bool Available(string refKey) => _activeNodes.TryGetValue(refKey, out var node)
        && GodotObject.IsInstanceValid(node) && node.IsInsideTree()
        && ReferenceEquals(node, NifAnimationClipSource.NodeOf(refKey))
        && (!_players.TryGetValue(refKey, out var match) || GodotObject.IsInstanceValid(match.Player) && match.Player.IsInsideTree());

    public bool Completed(string refKey, AnimationClip clip) => _finished.Remove(refKey);

    public void Ended(string refKey, AnimationClip clip, bool completed)
    {
        _activeNodes.Remove(refKey, out var node);
        _finished.Remove(refKey);
        var backwards = _backwards.Remove(refKey);
        if (completed && !_players.ContainsKey(refKey) && !ObjectClipRigs.Is(clip))
        {
            var endSeconds = backwards ? 0 : clip.Seconds;
            _rigs.Pose(refKey, clip, endSeconds);
            var endNode = node is not null && GodotObject.IsInstanceValid(node) ? node : DrivenNode(refKey);
            if (endNode is not null && MovingPartRig.For(endNode, false) is { } rig)
                rig.Seek(clip.Name, endSeconds);
        }
        DetachPlayer(refKey, stopCurrent: true);
        if (!completed && (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()))
        {
            _rest.Remove(refKey);
            _applied.Remove(refKey);
            _nodes.Remove(refKey);
        }
    }

    private void DetachPlayer(string refKey, bool stopCurrent)
    {
        if (!_players.Remove(refKey, out var match) || !GodotObject.IsInstanceValid(match.Player)) return;
        match.Player.AnimationFinished -= match.Handler;
        if (stopCurrent && match.Player.IsInsideTree() && match.Player.CurrentAnimation.ToString() == match.Name)
            match.Player.Stop();
    }

    public void Clear()
    {
        foreach (var match in _players.Values)
            if (GodotObject.IsInstanceValid(match.Player)) match.Player.AnimationFinished -= match.Handler;
        _activeNodes.Clear();
        _players.Clear();
        _finished.Clear();
        _backwards.Clear();
        _rest.Clear();
        _applied.Clear();
        _nodes.Clear();
        _told.Clear();
        _rigs.Clear();
        _objectRigs.Clear();
    }

    private void Capture(string refKey, Node3D node)
    {
        var id = node.GetInstanceId();
        if (_nodes.TryGetValue(refKey, out var previous) && previous == id && _rest.ContainsKey(refKey)
            && _applied.TryGetValue(refKey, out var last) && node.Transform.IsEqualApprox(last)) return;
        _nodes[refKey] = id;
        _rest[refKey] = node.Transform;
        _applied[refKey] = node.Transform;
    }

    private static Node3D? DrivenNode(string refKey) =>
        NifAnimationClipSource.NodeOf(refKey) is { } node && GodotObject.IsInstanceValid(node) && node.GetNodeOrNull(DoorSwingChild) is null ? node : null;

    private static void CarryRootFallbackRiders(Node3D node, Transform3D beforeGlobal, Transform3D afterGlobal, NavAabb? localBounds)
    {
        if (!node.IsInsideTree() || beforeGlobal.IsEqualApprox(afterGlobal)) return;
        if (localBounds is not { } b) return;
        var minLocal = new System.Numerics.Vector3(b.MinX, b.MinY, b.MinZ);
        var maxLocal = new System.Numerics.Vector3(b.MaxX, b.MaxY, b.MaxZ);
        var part = new PlatformPart(minLocal, maxLocal, ToNumericsMatrix(beforeGlobal), ToNumericsMatrix(afterGlobal));
        var parts = new[] { part };
        var player = node.GetTree()?.GetFirstNodeInGroup("player") as Node3D;
        if (player is not null && GodotObject.IsInstanceValid(player) && player.IsInsideTree())
            ApplyPlatformCarry(player, parts, settle: false);
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (GodotObject.IsInstanceValid(npc.Node) && npc.Node.IsInsideTree() && npc.Node != node && !node.IsAncestorOf(npc.Node))
                ApplyPlatformCarry(npc.Node, parts, settle: true);
        }
    }

    private static void ApplyPlatformCarry(Node3D rider, PlatformPart[] parts, bool settle)
    {
        var feet = new System.Numerics.Vector3((float)rider.GlobalPosition.X, (float)rider.GlobalPosition.Y, (float)rider.GlobalPosition.Z);
        var moved = PlatformRide.Carry(feet, parts, settle);
        if (moved == feet)
            moved = PlatformRide.LiftIfInside(feet, parts);
        if (moved != feet)
        {
            rider.GlobalPosition = new Vector3(moved.X, moved.Y, moved.Z);
            if (rider is PlayerController pc)
                pc._fall.ResetOnPlatform(pc, clearDownwardVelocity: moved.Y < feet.Y);
        }
    }

    private static System.Numerics.Matrix4x4 ToNumericsMatrix(Transform3D t) =>
        new(
            (float)t.Basis.X.X, (float)t.Basis.X.Y, (float)t.Basis.X.Z, 0f,
            (float)t.Basis.Y.X, (float)t.Basis.Y.Y, (float)t.Basis.Y.Z, 0f,
            (float)t.Basis.Z.X, (float)t.Basis.Z.Y, (float)t.Basis.Z.Z, 0f,
            (float)t.Origin.X, (float)t.Origin.Y, (float)t.Origin.Z, 1f);
}
