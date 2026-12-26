using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.UI.Lockpick;

namespace OpenCommonwealth;

internal sealed class FurnitureModelRigs
{
    private sealed record Held(Node3D Node, LockpickModelRig Rig, List<(VisualInstance3D Mesh, uint Layers)> Hidden);

    private readonly NifAnimationClipSource _source = new();
    private readonly Dictionary<string, Held> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ulong> _failed = [];
    private readonly List<string> _staleKeys = [];

    public bool Pose(string refKey, AnimationClip clip, double seconds)
    {
        if (Rig(refKey) is not { } rig) return false;
        rig.Pose(clip.Name, seconds, null, 0);
        return true;
    }

    public void Clear()
    {
        foreach (var held in _held.Values)
        {
            foreach (var (mesh, layers) in held.Hidden)
                if (GodotObject.IsInstanceValid(mesh)) mesh.Layers = layers;
            held.Rig.Discard();
        }
        _held.Clear();
        _failed.Clear();
    }

    private LockpickModelRig? Rig(string refKey)
    {
        PruneStale();
        if (NifAnimationClipSource.NodeOf(refKey) is not { } node || !GodotObject.IsInstanceValid(node) || !node.IsInGroup("furniture")) return null;
        if (_held.TryGetValue(refKey, out var held))
        {
            if (held.Node == node && GodotObject.IsInstanceValid(held.Rig.Root)) return held.Rig;
            _held.Remove(refKey);
            Release(held);
        }
        if (_failed.Contains(node.GetInstanceId()) || _source.GraphModelOf(refKey) is not { } model) return null;
        if (LockpickModelRig.LoadRig(model, "AnimatedModel") is not { } rig)
        {
            _failed.Add(node.GetInstanceId());
            GD.PushWarning($"[Animation] {refKey}: animated model {model} did not load");
            return null;
        }
        var hidden = new List<(VisualInstance3D Mesh, uint Layers)>();
        CollectMeshes(node, hidden);
        if (node is VisualInstance3D selfMesh) hidden.Add((selfMesh, selfMesh.Layers));
        foreach (var (mesh, _) in hidden) mesh.Layers = 0;
        node.AddChild(rig.Root);
        _held[refKey] = new Held(node, rig, hidden);
        return rig;
    }

    private static void CollectMeshes(Node root, List<(VisualInstance3D Mesh, uint Layers)> hidden)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is MeshInstance3D mesh) hidden.Add((mesh, mesh.Layers));
            CollectMeshes(child, hidden);
        }
    }

    private void PruneStale()
    {
        if (_held.Count == 0) return;
        _staleKeys.Clear();
        foreach (var (key, held) in _held)
            if (!GodotObject.IsInstanceValid(held.Node) || !GodotObject.IsInstanceValid(held.Rig.Root))
                _staleKeys.Add(key);
        for (int i = 0; i < _staleKeys.Count; i++)
            if (_held.Remove(_staleKeys[i], out var stale))
                Release(stale);
        _staleKeys.Clear();
    }

    private static void Release(Held held)
    {
        foreach (var (mesh, layers) in held.Hidden)
            if (GodotObject.IsInstanceValid(mesh)) mesh.Layers = layers;
        held.Rig.Discard();
    }
}
