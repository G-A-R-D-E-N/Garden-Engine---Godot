using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.UI.Swf;

namespace OpenCommonwealth;

internal sealed class ObjectClipRigs
{
    private const string CacheFolder = "object-clips";
    private const string RootName = "ObjectClipRig";
    private const string PlayerName = "ObjectClipPlayer";

    private sealed record Held(Node3D Node, Node3D Root, AnimationLibrary Library, byte[] Skeleton, string[] Bones, List<(VisualInstance3D Mesh, uint Layers)> Hidden);

    private readonly NifAnimationClipSource _source;
    private readonly Dictionary<string, Held> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ulong> _failed = [];

    public ObjectClipRigs(NifAnimationClipSource source) => _source = source;

    public static bool Is(AnimationClip clip) => ReferenceBehaviourGraph.IsClipFile(clip.Name);

    public bool Prepare(string refKey, AnimationClip clip)
    {
        if (Rig(refKey) is not { } held || !GodotObject.IsInstanceValid(held.Library)) return false;
        if (held.Library.HasAnimation(clip.Name)) return true;
        try
        {
            if (NifAnimationClipSource.ReadMesh(clip.Name) is not { } bytes)
            {
                GD.PushWarning($"[Animation] {refKey}: clip {clip.Name} is not in the archives; the object stays still.");
                return false;
            }
            var animation = PlainRigBuilder.Clip(RadicleHkxPlain.Clip(held.Skeleton, bytes, clip.Loops), held.Bones);
            animation.LoopMode = clip.Loops ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            var added = held.Library.AddAnimation(clip.Name, animation);
            if (added != Error.Ok)
                GD.PushWarning($"[Animation] {refKey}: clip {clip.Name} not added to the rig: {added}; the object stays still.");
            return added == Error.Ok;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or IOException)
        {
            GD.PushWarning($"[Animation] {refKey}: clip {clip.Name} not converted: {ex.Message}");
            return false;
        }
    }

    public void Clear()
    {
        foreach (var held in _held.Values) Release(held);
        _held.Clear();
        _failed.Clear();
    }

    private static void Release(Held held)
    {
        foreach (var (mesh, layers) in held.Hidden)
            if (GodotObject.IsInstanceValid(mesh)) mesh.Layers = layers;
        if (GodotObject.IsInstanceValid(held.Root))
        {
            if (held.Root.GetParent() is { } parent && GodotObject.IsInstanceValid(parent))
                parent.RemoveChild(held.Root);
            held.Root.Free();
        }
    }

    private Held? Rig(string refKey)
    {
        if (NifAnimationClipSource.NodeOf(refKey) is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        if (_held.TryGetValue(refKey, out var held))
        {
            if (held.Node == node && GodotObject.IsInstanceValid(held.Root)) return held;
            _held.Remove(refKey);
            Release(held);
        }
        if (_failed.Contains(node.GetInstanceId())) return null;
        var built = Build(refKey, node);
        if (built is null)
        {
            _failed.Add(node.GetInstanceId());
            return null;
        }
        return _held[refKey] = built;
    }

    private Held? Build(string refKey, Node3D node)
    {
        Held? Fail(string reason)
        {
            GD.PushWarning($"[Animation] {refKey}: no clip rig, {reason}; the object stays still.");
            return null;
        }

        if (_source.Graph(refKey) is not { Skeleton: { } rigPath }) return Fail("the graph names no skeleton");
        if (_source.GraphModelOf(refKey) is not { } model) return Fail("the model is unknown");
        if (NifAnimationClipSource.ReadMesh(rigPath) is not { } skeletonBytes) return Fail($"{rigPath} is not in the archives");
        if (SwfMovieSource.DataDir() is not { } data) return Fail("the game data folder is unknown");
        var root = new Node3D { Name = RootName };
        try
        {
            var plain = RadicleHkxPlain.Skeleton(skeletonBytes);
            var skeleton = PlainRigBuilder.Skeleton(plain);
            root.AddChild(skeleton);
            GameLoader.EnsureAssetRoots(data);
            var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(cache));
            var skinned = 0;
            foreach (var mesh in NifSkinConverter.ConvertNif(model, cache, ProjectSettings.GlobalizePath(cache), true, data))
            {
                if (mesh.Skin is null)
                {
                    mesh.Free();
                    continue;
                }
                skeleton.AddChild(mesh);
                mesh.Skeleton = new NodePath("..");
                skinned++;
            }
            if (skinned == 0)
            {
                root.Free();
                return Fail($"{model} has no skinned mesh");
            }
            ActorRigAssembly.AddMissingSkinBones(skeleton);
            var library = new AnimationLibrary();
            var player = new AnimationPlayer { Name = PlayerName };
            player.AddAnimationLibrary("", library);
            root.AddChild(player);
            var hidden = new List<(VisualInstance3D Mesh, uint Layers)>();
            CollectMeshes(node, hidden);
            if (node is VisualInstance3D selfVisual) hidden.Add((selfVisual, selfVisual.Layers));
            foreach (var (mesh, _) in hidden) mesh.Layers = 0;
            node.AddChild(root);
            return new Held(node, root, library, skeletonBytes, plain.BoneNames, hidden);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or IOException)
        {
            if (GodotObject.IsInstanceValid(root)) root.Free();
            return Fail($"{model} failed: {ex.Message}");
        }
    }

    private static void CollectMeshes(Node root, List<(VisualInstance3D Mesh, uint Layers)> hidden)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is MeshInstance3D mesh && GodotObject.IsInstanceValid(mesh))
                hidden.Add((mesh, mesh.Layers));
            CollectMeshes(child, hidden);
        }
    }
}
