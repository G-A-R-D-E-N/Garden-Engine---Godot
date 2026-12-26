using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Events;

namespace OpenCommonwealth;

internal sealed class TelevisionAnimationClipSource(IAnimationClips inner) : IAnimationClips
{
    public ReferenceBehaviourGraph? Graph(string refKey) => inner.Graph(refKey);

    public bool IsActor(string refKey) => inner.IsActor(refKey);

    public bool Has3D(string refKey) => inner.Has3D(refKey);

    public bool HasGraph(string refKey) => inner.HasGraph(refKey);

    public AnimationClip? Find(string refKey, string animation)
    {
        var clip = inner.Find(refKey, animation);
        if (!IsTelevisionReference(refKey))
            return clip;
        return TelevisionPlaybackPlan.ResolveClip(clip, clip?.Screen);
    }

    internal static bool IsTelevisionReference(string refKey)
    {
        if (NifAnimationClipSource.NodeOf(refKey) is not { } node && (node = ReferenceEnable.Find(refKey)) is null)
            return false;
        return HasScreenMesh(node);
    }

    internal static bool HasScreenMesh(Node3D root)
    {
        foreach (var child in root.FindChildren("*", nameof(MeshInstance3D), true, false))
        {
            if (child is not MeshInstance3D mesh) continue;
            var name = mesh.Name.ToString();
            foreach (var screenName in TelevisionPlaybackPlan.ScreenMeshNames)
                if (name.StartsWith(screenName, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        return false;
    }
}

internal sealed class TelevisionScreenSink(IAnimationSink inner) : IAnimationSink
{
    private static readonly StringName UvOffsetParam = new("uv_offset");
    private static readonly StringName TvUniqueMeta = new("fo4_tv_unique");

    private sealed class TvState(Node3D root, TelevisionScreenMode mode, Dictionary<string, List<MeshInstance3D>> screens)
    {
        public Node3D Root { get; } = root;
        public TelevisionScreenMode Mode { get; set; } = mode;
        public Dictionary<string, List<MeshInstance3D>> Screens { get; } = screens;
        public TelevisionFlipbookFrame? LastFrame { get; set; }
    }

    private readonly Dictionary<string, TvState> _active = new(StringComparer.OrdinalIgnoreCase);

    public void Started(string refKey, AnimationClip clip) => Started(refKey, clip, backwards: false);

    public void Started(string refKey, AnimationClip clip, bool backwards)
    {
        var mode = TelevisionPlaybackPlan.ModeForClip(clip);
        if (mode != TelevisionScreenMode.Off && ResolveTvNode(refKey) is { } root)
        {
            var screens = CollectScreens(root);
            if (screens.Count > 0)
            {
                var state = new TvState(root, mode, screens);
                _active[refKey] = state;
                ApplyFrame(state, TelevisionPlaybackPlan.SampleFlipbook(mode, backwards ? clip.Seconds : 0.0));
                GD.Print($"[TV] {refKey} clip={clip.Name} mode={mode} screens={screens.Count}");
                return;
            }
        }
        _active.Remove(refKey);
        inner.Started(refKey, clip, backwards);
    }

    public void Stepped(string refKey, AnimationClip clip, double seconds)
    {
        if (_active.TryGetValue(refKey, out var state))
        {
            if (GodotObject.IsInstanceValid(state.Root) && state.Root.IsInsideTree())
            {
                ApplyFrame(state, TelevisionPlaybackPlan.SampleFlipbook(state.Mode, seconds));
                return;
            }
            _active.Remove(refKey);
        }
        inner.Stepped(refKey, clip, seconds);
    }

    public bool Available(string refKey)
    {
        if (_active.TryGetValue(refKey, out var state))
            return GodotObject.IsInstanceValid(state.Root) && state.Root.IsInsideTree();
        return inner.Available(refKey);
    }

    public bool Completed(string refKey, AnimationClip clip)
    {
        if (_active.ContainsKey(refKey))
            return clip.Loops ? inner.Completed(refKey, clip) : false;
        return inner.Completed(refKey, clip);
    }

    public void Ended(string refKey, AnimationClip clip, bool completed)
    {
        var wasTv = _active.Remove(refKey);
        if (wasTv && completed)
            return;
        inner.Ended(refKey, clip, completed);
    }

    public void Clear()
    {
        _active.Clear();
        if (inner is ReferencePoseSink pose)
            pose.Clear();
    }

    private static Node3D? ResolveTvNode(string refKey) =>
        NifAnimationClipSource.NodeOf(refKey) ?? ReferenceEnable.Find(refKey);

    private static Dictionary<string, List<MeshInstance3D>> CollectScreens(Node3D root)
    {
        var map = new Dictionary<string, List<MeshInstance3D>>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in root.FindChildren("*", nameof(MeshInstance3D), true, false))
        {
            if (child is not MeshInstance3D mesh) continue;
            var name = mesh.Name.ToString();
            foreach (var screenName in TelevisionPlaybackPlan.ScreenMeshNames)
            {
                if (!name.StartsWith(screenName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!map.TryGetValue(screenName, out var list))
                    map[screenName] = list = [];
                list.Add(mesh);
                break;
            }
        }
        return map;
    }

    private static void ApplyFrame(TvState state, TelevisionFlipbookFrame frame)
    {
        if (state.LastFrame == frame)
            return;
        state.LastFrame = frame;
        foreach (var (screenName, meshes) in state.Screens)
        {
            bool visible = string.Equals(screenName, frame.MeshName, StringComparison.OrdinalIgnoreCase);
            foreach (var mesh in meshes)
            {
                if (!GodotObject.IsInstanceValid(mesh)) continue;
                mesh.Visible = visible;
                if (visible)
                    ApplyUvOffset(mesh, frame.OffsetU, frame.OffsetV);
            }
        }
    }

    private static void ApplyUvOffset(MeshInstance3D mesh, float u, float v)
    {
        var offset = new Vector2(u, v);
        if (mesh.MaterialOverride is ShaderMaterial overrideShader)
        {
            var unique = EnsureUniqueMaterial(mesh, -1, overrideShader);
            unique.SetShaderParameter(UvOffsetParam, offset);
            return;
        }
        if (mesh.Mesh is null) return;
        int surfaces = mesh.Mesh.GetSurfaceCount();
        for (int i = 0; i < surfaces; i++)
        {
            var mat = mesh.GetActiveMaterial(i);
            if (mat is ShaderMaterial shader)
            {
                var unique = EnsureUniqueMaterial(mesh, i, shader);
                unique.SetShaderParameter(UvOffsetParam, offset);
            }
            else if (mat is StandardMaterial3D std)
            {
                var unique = EnsureUniqueStandardMaterial(mesh, i, std);
                unique.Uv1Offset = new Vector3(u, v, 0f);
            }
        }
    }

    private static ShaderMaterial EnsureUniqueMaterial(MeshInstance3D mesh, int surface, ShaderMaterial current)
    {
        if (current.HasMeta(TvUniqueMeta))
            return current;
        var clone = (ShaderMaterial)current.Duplicate();
        clone.SetMeta(TvUniqueMeta, true);
        if (surface < 0) mesh.MaterialOverride = clone;
        else mesh.SetSurfaceOverrideMaterial(surface, clone);
        return clone;
    }

    private static StandardMaterial3D EnsureUniqueStandardMaterial(MeshInstance3D mesh, int surface, StandardMaterial3D current)
    {
        if (current.HasMeta(TvUniqueMeta))
            return current;
        var clone = (StandardMaterial3D)current.Duplicate();
        clone.SetMeta(TvUniqueMeta, true);
        mesh.SetSurfaceOverrideMaterial(surface, clone);
        return clone;
    }
}
