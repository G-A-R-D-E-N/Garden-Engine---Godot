using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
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
    private readonly FurnitureModelRigs _rigs = new();
    private readonly ObjectClipRigs _objectRigs = new(clips);

    internal NifAnimationClipSource Clips { get; } = clips;

    public void Started(string refKey, AnimationClip clip)
    {
        DetachPlayer(refKey, stopCurrent: false);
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
            match.Player.Play(match.Name);
            return;
        }
        if (hkx || _rigs.Pose(refKey, clip, 0)) return;
        if (DrivenNode(refKey) is { } driven && MovingPartRig.For(driven, clip.PoseBlocked is not null) is { } rig)
        {
            rig.Seek(clip.Name, 0);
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
        var delta = root.At(seconds).ToGodot(WorldScale.Fo4ToGodot);
        var move = new Transform3D(new Basis(new Quaternion(delta.Rotation.X, delta.Rotation.Y, delta.Rotation.Z, delta.Rotation.W)),
            new Vector3(delta.Translation.X, delta.Translation.Y, delta.Translation.Z));
        node.Transform = _applied[refKey] = rest * move;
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
        if (completed && !_players.ContainsKey(refKey) && !ObjectClipRigs.Is(clip)) _rigs.Pose(refKey, clip, clip.Seconds);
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
}
