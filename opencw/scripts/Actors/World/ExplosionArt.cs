using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.UI.Lockpick;
using OpenCommonwealth.UI.Swf;
using NifAnimFile = Radicle.Interop.NifAnimFile;
using NifAnimSequenceInfo = Radicle.Interop.NifAnimSequenceInfo;
using NifFile = Radicle.Interop.NifFile;
using Mat = System.Numerics.Matrix4x4;

namespace OpenCommonwealth;

public partial class ExplosionArt : Node3D
{
    private const string CacheFolder = ExplosionArtRules.CacheFolder;
    private const int TemplateCacheCapacity = 64;
    private static readonly HashSet<string> Unplayable = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, CachedExplosionTemplate> Templates = new(StringComparer.OrdinalIgnoreCase);
    private static int _templateSession = -1;

    private sealed record CachedMeshPart(
        string Name,
        Mesh? Mesh,
        Material? MaterialOverride,
        Material?[] SurfaceOverrides,
        Transform3D Transform,
        string? ParentNode);

    private sealed record CachedExplosionTemplate(
        string SourcePath,
        byte[] Bytes,
        List<LockpickRigNode> Nodes,
        Dictionary<string, Mat> RestWorlds,
        CachedMeshPart[] Parts);

    private readonly Dictionary<string, Mat> _locals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mat> _posed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(MeshInstance3D Mesh, string Node)> _parts = [];
    private List<LockpickRigNode> _nodes = [];
    private Dictionary<string, Mat> _restWorlds = [];
    private NifAnimFile? _anim;
    private NifAnimSequenceInfo _sequence = null!;
    private string[] _entries = [];
    private readonly ExplosionArtPlayback _playback = new();

    public static ExplosionArt? Build(string model)
    {
        SyncTemplateSession();
        if (Unplayable.Contains(model) || SwfMovieSource.DataDir() is not { } data) return null;
        if (Templates.TryGetValue(model, out var cached))
            return InstantiateFromTemplate(model, cached);
        var loose = new List<MeshInstance3D>();
        NifAnimFile? anim = null;
        ExplosionArt? art = null;
        try
        {
            art = BuildCore(model, data, ref anim, ref loose);
            return art;
        }
        catch (Exception e) when (IsRecoverableBuildError(e))
        {
            if (art is not null && GodotObject.IsInstanceValid(art)) art.Free();
            art = null;
            return Skip(model, e.Message);
        }
        finally
        {
            foreach (var mesh in loose)
                if (GodotObject.IsInstanceValid(mesh)) mesh.Free();
            if (art is null) anim?.Dispose();
        }
    }

    private static void SyncTemplateSession()
    {
        int session = GameLoader.SessionId;
        if (_templateSession == session) return;
        _templateSession = session;
        Templates.Clear();
        Unplayable.Clear();
    }

    private static ExplosionArt? InstantiateFromTemplate(string model, CachedExplosionTemplate template)
    {
        NifAnimFile? anim = null;
        ExplosionArt? art = null;
        try
        {
            anim = NifAnimFile.FromBytes(template.Bytes);
            var (sequence, entries) = FindTimedSequence(anim);
            if (sequence is null) return Skip(model, "the model has no timed movement");
            art = new ExplosionArt
            {
                Name = "ExplosionArt",
                _nodes = template.Nodes,
                _restWorlds = template.RestWorlds,
                _anim = anim,
                _sequence = sequence,
                _entries = entries,
            };
            art._playback.Configure(sequence.StartTime, sequence.StopTime);
            for (int i = 0; i < template.Nodes.Count; i++)
                art._locals.TryAdd(template.Nodes[i].Name, template.Nodes[i].Rest);
            for (int i = 0; i < template.Parts.Length; i++)
            {
                var part = template.Parts[i];
                var mi = new MeshInstance3D
                {
                    Name = part.Name,
                    Mesh = part.Mesh,
                    MaterialOverride = part.MaterialOverride,
                    Transform = part.Transform,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                };
                for (int s = 0; s < part.SurfaceOverrides.Length; s++)
                    if (part.SurfaceOverrides[s] is { } surfMat) mi.SetSurfaceOverrideMaterial(s, surfMat);
                art.AddChild(mi);
                if (part.ParentNode is { } parent) art._parts.Add((mi, parent));
            }
            art.Pose(0);
            return art;
        }
        catch (Exception e) when (IsRecoverableBuildError(e))
        {
            if (art is not null && GodotObject.IsInstanceValid(art)) art.Free();
            else anim?.Dispose();
            return Skip(model, e.Message);
        }
    }

    private static ExplosionArt? BuildCore(string model, string data, ref NifAnimFile? anim, ref List<MeshInstance3D> loose)
    {
        if (ReadModel(model) is not { } source) return Skip(model, "the model is not in the game data");
        anim = NifAnimFile.FromBytes(source.Bytes);
        var (sequence, entries) = FindTimedSequence(anim);
        if (sequence is null)
        {
            Unplayable.Add(model);
            return Skip(model, "the model has no timed movement");
        }
        loose = ConvertMeshes(source.Path, data);
        if (loose.Count == 0) return Skip(model, "the model has no drawable shapes");
        return Assemble(model, source.Path, source.Bytes, anim, sequence, entries, loose);
    }

    private static (NifAnimSequenceInfo? Sequence, string[] Entries) FindTimedSequence(NifAnimFile anim)
    {
        NifAnimSequenceInfo? fallback = null;
        foreach (var info in anim.Sequences)
        {
            if (info.StopTime <= info.StartTime) continue;
            var entries = info.Controlled
                .Where(c => c.ControllerType == "NiTransformController")
                .Select(c => c.NodeName)
                .ToArray();
            if (entries.Length > 0) return (info, entries);
            fallback ??= info;
        }
        return fallback is not null ? (fallback, []) : (null, []);
    }

    private static List<MeshInstance3D> ConvertMeshes(string sourcePath, string data)
    {
        GameLoader.EnsureAssetRoots(data);
        var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
        var globalCache = ProjectSettings.GlobalizePath(cache);
        Directory.CreateDirectory(globalCache);
        return NifSkinConverter.ConvertNif(sourcePath, cache, globalCache, false, data);
    }

    private static ExplosionArt Assemble(
        string model,
        string sourcePath,
        byte[] bytes,
        NifAnimFile anim,
        NifAnimSequenceInfo sequence,
        string[] entries,
        List<MeshInstance3D> loose)
    {
        var file = NifFile.FromBytes(bytes);
        var nodes = file.Nodes.Select(node => new LockpickRigNode(node.Name, node.Parent?.Name, node.LocalMatrix)).ToList();
        var restWorlds = LockpickRig.RestWorlds(nodes);
        var art = new ExplosionArt();
        try
        {
            art.Name = "ExplosionArt";
            art._nodes = nodes;
            art._restWorlds = restWorlds;
            art._anim = anim;
            art._sequence = sequence;
            art._entries = entries;
            art._playback.Configure(sequence.StartTime, sequence.StopTime);
            foreach (var node in nodes)
                art._locals.TryAdd(node.Name, node.Rest);
            var parents = LockpickRig.ShapeParents(
                file.Shapes.Select(shape => (Shape: shape.Name, Parent: shape.ParentNode?.Name)).ToList(),
                loose.Select(mesh => mesh.Name.ToString()).ToList());
            var cachedParts = new CachedMeshPart[loose.Count];
            for (var i = 0; i < loose.Count; i++)
            {
                var meshNode = loose[i];
                meshNode.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                cachedParts[i] = SnapshotPart(meshNode, parents[i]);
                art.AddChild(meshNode);
                if (parents[i] is { } parent) art._parts.Add((meshNode, parent));
            }
            if (Templates.Count < TemplateCacheCapacity)
                Templates[model] = new CachedExplosionTemplate(sourcePath, bytes, nodes, restWorlds, cachedParts);
            loose.Clear();
            art.Pose(0);
            GD.Print($"[Hazard] {sourcePath}: explosion art built, {art.GetChildCount()} shape(s), {art._playback.DurationSeconds:0.#} s");
            return art;
        }
        catch
        {
            foreach (var mesh in loose)
                if (GodotObject.IsInstanceValid(mesh) && mesh.GetParent() is null) mesh.Free();
            loose.Clear();
            art._anim = null;
            if (GodotObject.IsInstanceValid(art)) art.Free();
            throw;
        }
    }

    private static CachedMeshPart SnapshotPart(MeshInstance3D mi, string? parentNode)
    {
        int surfaces = mi.Mesh?.GetSurfaceCount() ?? 0;
        var overrides = surfaces > 0 ? new Material?[surfaces] : Array.Empty<Material?>();
        for (int s = 0; s < surfaces; s++)
            overrides[s] = mi.GetSurfaceOverrideMaterial(s);
        return new CachedMeshPart(mi.Name.ToString(), mi.Mesh, mi.MaterialOverride, overrides, mi.Transform, parentNode);
    }

    private static bool IsRecoverableBuildError(Exception e)
    {
        return e is Radicle.Interop.RadicleException
            or Radicle.Interop.RadicleAbiMismatchException
            or DllNotFoundException
            or BadImageFormatException
            or OverflowException
            or NotSupportedException
            or IOException
            or UnauthorizedAccessException;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(_anim is not null && _sequence is not null);
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Ready()
    {
        base._Ready();
        _playback.StartCell = PlayTravelHost.CurrentInteriorCell;
    }

    public override void _Process(double delta)
    {
        if (_sequence is null)
        {
            SetProcess(false);
            return;
        }
        var action = _playback.Step(delta, PlayTravelHost.CurrentInteriorCell);
        if (action == ExplosionArtTickAction.Expire)
        {
            SetProcess(false);
            QueueFree();
            return;
        }
        if (action == ExplosionArtTickAction.UpdatePose) Pose(_playback.AgeSeconds);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _anim?.Dispose();
            _anim = null;
            _posed.Clear();
            _parts.Clear();
            _locals.Clear();
            _nodes = [];
            _restWorlds = [];
        }
        base._Notification(what);
    }

    private static ExplosionArt? Skip(string model, string reason)
    {
        GD.Print($"[Hazard] {model}: no explosion art, {reason}");
        return null;
    }

    private static (string Path, byte[] Bytes)? ReadModel(string model)
    {
        using (LoadSession.Hold())
        {
            var records = LoadSession.Records;
            return ExplosionArtRules.TryResolveArchive(
                model,
                path => records.Locate(path) is not null,
                path => records.ReadArchive(path),
                out string resolvedPath,
                out byte[] bytes)
                ? (resolvedPath, bytes)
                : null;
        }
    }

    private void Pose(double age)
    {
        if (_anim is null || _sequence is null || _entries.Length == 0) return;
        _posed.Clear();
        foreach (var pose in PlatformRide.OwnPoses(_entries, _anim.Evaluate(_sequence.Block, _sequence.StartTime + (float)age), p => p.NodeName))
            if (_locals.TryGetValue(pose.NodeName, out var rest))
                _posed[pose.NodeName] = PlatformRide.Local(rest, pose.Translation, pose.Rotation, pose.Scale);
        var deltas = LockpickRig.Deltas(_nodes, _posed, WorldScale.Fo4ToGodot, _restWorlds);
        foreach (var (mesh, node) in _parts)
            if (IsInstanceValid(mesh))
                mesh.Transform = LockpickModelRig.ToTransform(deltas.GetValueOrDefault(node, Mat.Identity));
    }
}
