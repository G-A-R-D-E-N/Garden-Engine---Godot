using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;

namespace OpenCommonwealth;

public sealed class ActorAnimObjectAttachment : IDisposable
{
    public const string AttachmentName = "StimpakAnimObjectAttachment";
    private const string CacheSubdir = "meshes/animobjects/stimpak";

    private readonly AnimObjectVisibilityState _state = new();
    private readonly List<Node3D> _nodes = new();
    private Skeleton3D? _skeleton;
    private bool _loadFailed;

    public bool ShowStimpak(Skeleton3D? skeleton) =>
        Show(skeleton, AnimObjectBoneResolver.StimpakSkinnedModel, AnimObjectBoneResolver.StimpakRigidModel);

    public bool Show(Skeleton3D? skeleton, string primaryModel, string? fallbackModel = null)
    {
        if (!ReferenceEquals(skeleton, _skeleton) || (skeleton is not null && !GodotObject.IsInstanceValid(skeleton)))
        {
            Clear();
            if (skeleton is null || !GodotObject.IsInstanceValid(skeleton)) return false;
            _skeleton = skeleton;
        }
        if (_skeleton is null || string.IsNullOrWhiteSpace(primaryModel)) return false;
        var (load, _) = _state.Show(primaryModel);
        if (load || (_nodes.Count == 0 && !_loadFailed))
        {
            FreeNodes();
            _loadFailed = !TryLoad(primaryModel) && (string.IsNullOrWhiteSpace(fallbackModel) || !TryLoad(fallbackModel));
            if (_loadFailed)
            {
                _state.Reset();
                return false;
            }
        }
        SetVisible(true);
        return _nodes.Count > 0;
    }

    public void Hide()
    {
        if (_state.Hide())
            SetVisible(false);
    }

    public void Dispose() => Clear();

    private void Clear()
    {
        FreeNodes();
        _skeleton = null;
        _loadFailed = false;
        _state.Reset();
    }

    private void FreeNodes()
    {
        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            if (!GodotObject.IsInstanceValid(node)) continue;
            node.GetParent()?.RemoveChild(node);
            node.QueueFree();
        }
        _nodes.Clear();
    }

    private void SetVisible(bool visible)
    {
        for (int i = 0; i < _nodes.Count; i++)
            if (GodotObject.IsInstanceValid(_nodes[i]))
                _nodes[i].Visible = visible;
    }

    private bool TryLoad(string modelPath)
    {
        var skeleton = _skeleton;
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton)) return false;
        string dataRoot = ToolPaths.Fallout4Root() is { } fo4 ? Path.Combine(fo4, "Data") : string.Empty;
        if (!string.IsNullOrEmpty(dataRoot))
            GameLoader.EnsureAssetRoots(dataRoot);
        if (TextureService.FindNifData(modelPath) is null && TextureService.ResolveNif(modelPath) is null)
            return false;

        string outRes = AssetCachePaths.Resolve(CacheSubdir);
        string outAbs = ProjectSettings.GlobalizePath(outRes);
        var meshes = NifSkinConverter.ConvertNif(modelPath, outRes, outAbs, withSkin: true, dataRoot: dataRoot, meshEntry: modelPath);
        if (meshes.Count == 0)
            return false;

        var unskinned = new List<MeshInstance3D>();
        int skinnedCount = 0;
        for (int i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
            if (mesh.Skin is not null)
            {
                skeleton.AddChild(mesh);
                mesh.Skeleton = new NodePath("..");
                _nodes.Add(mesh);
                skinnedCount++;
            }
            else
            {
                unskinned.Add(mesh);
            }
        }
        if (skinnedCount > 0)
            ActorRigAssembly.AddMissingSkinBones(skeleton);

        if (unskinned.Count > 0)
        {
            string? bone = AnimObjectBoneResolver.Resolve(skeleton.FindBone, skeleton.GetBoneCount(), skeleton.GetBoneName);
            if (bone is null)
            {
                GD.PushWarning($"[ActorAnimObjectAttachment] No AnimObject bone on skeleton {skeleton.GetPath()} for {modelPath}.");
                for (int i = 0; i < unskinned.Count; i++)
                    unskinned[i].QueueFree();
            }
            else
            {
                var host = new BoneAttachment3D { Name = AttachmentName, BoneName = bone, Visible = false };
                for (int i = 0; i < unskinned.Count; i++)
                    host.AddChild(unskinned[i]);
                skeleton.AddChild(host);
                _nodes.Add(host);
            }
        }
        if (_nodes.Count == 0)
            return false;
        GD.Print($"[ActorAnimObjectAttachment] attached={modelPath} skinned={skinnedCount} rigid={unskinned.Count}");
        return true;
    }
}
