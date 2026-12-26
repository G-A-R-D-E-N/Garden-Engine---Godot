using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class HlodFullLodLoader
{
    private const string FullLodNodeName = "FullLod";
    private const string ParentFullLodNodeName = "ParentFullLod";

    private sealed record FullLodRequest(string Path, string NodeName, bool DropHidden, ulong Start, bool Requested = true);

    private readonly List<FullLodRequest> _requests = new();

    public bool NeedsReload { get; set; }
    public Action<Node>? HideEditorMarkers { get; init; }
    public bool ParentFullLod { get; set; } = true;
    public bool ParentFullLodKeepsHidden { get; set; }
    public bool PendingFullLods => FullLodPaths.Pending(_requests.Count);
    public long ParentLoadMs { get; private set; }

    public bool ParentLoaded(Node3D host) => host.GetNodeOrNull(ParentFullLodNodeName) != null;

    public void BeginFullLod(
        Node3D host,
        WorldspaceManifest? manifest,
        WorldspaceManifest? parentManifest,
        List<string> orphanLoads,
        List<string> abandoned,
        Action<Node3D> processCellTree,
        Action handOffAbandoned)
    {
        Dispose(host, abandoned);
        NeedsReload = false;
        if (manifest?.FullLodResPath is { } path)
            RequestFullLod(host, path, FullLodNodeName, false, orphanLoads, abandoned, processCellTree);
        if (ParentFullLod && manifest is { UsesParentLod: true, UsesParentLand: true } && parentManifest?.FullLodResPath is { } parent)
            RequestFullLod(host, parent, ParentFullLodNodeName, !ParentFullLodKeepsHidden, orphanLoads, abandoned, processCellTree);
        handOffAbandoned();
    }

    private void RequestFullLod(
        Node3D host,
        string path,
        string nodeName,
        bool dropHidden,
        List<string> orphanLoads,
        List<string> abandoned,
        Action<Node3D> processCellTree)
    {
        var request = new FullLodRequest(path, nodeName, dropHidden, Time.GetTicksMsec());
        var step = FullLodPaths.Admit(FullLodPaths.ReclaimInflight(path, orphanLoads, abandoned), IsUnrequested(path));
        if (step == FullLodStep.Request && !StartFullLod(host, request, processCellTree)) return;
        _requests.Add(request with { Requested = step != FullLodStep.Wait });
    }

    private static bool IsUnrequested(string path) =>
        ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.InvalidResource;

    private bool StartFullLod(Node3D host, FullLodRequest request, Action<Node3D> processCellTree)
    {
        if (ResourceLoader.LoadThreadedRequest(request.Path, "PackedScene") == Error.Ok) return true;
        using var sync = ResourceLoader.Load<PackedScene>(request.Path);
        AttachFullLod(host, sync, request, processCellTree);
        return false;
    }

    public void PumpFullLods(Node3D host, Action<Node3D> processCellTree)
    {
        for (int i = _requests.Count - 1; i >= 0; i--)
        {
            var request = _requests[i];
            if (!request.Requested)
            {
                if (FullLodPaths.Admit(false, IsUnrequested(request.Path)) == FullLodStep.Wait) continue;
                if (StartFullLod(host, request, processCellTree)) _requests[i] = request with { Requested = true };
                else _requests.RemoveAt(i);
                continue;
            }
            var status = ResourceLoader.LoadThreadedGetStatus(request.Path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
            _requests.RemoveAt(i);
            using var scene = status == ResourceLoader.ThreadLoadStatus.Loaded
                ? ResourceLoader.LoadThreadedGet(request.Path) as PackedScene
                : null;
            AttachFullLod(host, scene, request, processCellTree);
            break;
        }
    }

    public void AbandonFullLods(List<string> abandoned)
    {
        if (_requests.Count == 0) return;
        var paths = _requests.FindAll(r => r.Requested).ConvertAll(r => r.Path);
        FullLodPaths.Abandon(paths, abandoned, paths);
        _requests.Clear();
        NeedsReload = true;
    }

    private void AttachFullLod(Node3D host, PackedScene? scene, FullLodRequest request, Action<Node3D> processCellTree)
    {
        if (scene?.Instantiate() is not Node3D root)
        {
            GD.PrintErr($"WorldspaceStreamer: the full LOD layer {request.Path} could not be loaded.");
            return;
        }
        root.Name = request.NodeName;
        if (request.DropHidden) DropHiddenChildren(root);
        processCellTree(root);
        host.AddChild(root);
        if (EditorMarkerHiding.RunInGame(Engine.IsEditorHint()))
            HideEditorMarkers?.Invoke(root);
        if (request.NodeName == ParentFullLodNodeName)
            ParentLoadMs = (long)(Time.GetTicksMsec() - request.Start);
    }

    private static void DropHiddenChildren(Node3D root)
    {
        for (int i = root.GetChildCount() - 1; i >= 0; i--)
        {
            if (root.GetChild(i) is not Node3D { Visible: false } child) continue;
            root.RemoveChild(child);
            child.Free();
        }
    }

    public void Dispose(Node3D host, List<string> abandoned)
    {
        AbandonFullLods(abandoned);
        foreach (string name in new[] { FullLodNodeName, ParentFullLodNodeName })
        {
            if (host.GetNodeOrNull(name) is not { } old) continue;
            host.RemoveChild(old);
            old.QueueFree();
        }
    }
}
