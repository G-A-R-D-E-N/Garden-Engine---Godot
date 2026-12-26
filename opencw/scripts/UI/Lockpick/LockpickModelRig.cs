using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mat = System.Numerics.Matrix4x4;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.UI.Lockpick;

public sealed class LockpickModelRig : IDisposable
{
    public const string CacheFolder = "lockpick";

    private static readonly Dictionary<string, Mat> EmptyPoses = new(StringComparer.OrdinalIgnoreCase);

    private readonly Radicle.Interop.NifAnimFile _anim;
    private readonly IReadOnlyList<LockpickRigNode> _nodes;
    private readonly Dictionary<string, Radicle.Interop.NifAnimSequenceInfo> _sequences;
    private readonly Dictionary<string, List<MeshInstance3D>> _byNode;
    private readonly Dictionary<string, Mat> _rest;
    private readonly Dictionary<string, Mat> _posed = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    private LockpickModelRig(Node3D root, Radicle.Interop.NifAnimFile anim, IReadOnlyList<LockpickRigNode> nodes, Dictionary<string, Radicle.Interop.NifAnimSequenceInfo> sequences, Dictionary<string, List<MeshInstance3D>> byNode)
    {
        Root = root;
        _anim = anim;
        _nodes = nodes;
        _rest = LockpickRig.RestWorlds(nodes);
        _sequences = sequences;
        _byNode = byNode;
    }

    public Node3D Root { get; }

    public static LockpickModelRig? LoadRig(string nif, string name, params string[] requiredNodes)
    {
        try
        {
            return TryLoadRigCore(nif, name, requiredNodes);
        }
        catch (Exception e) when (IsLoadFailure(e))
        {
            GD.PushWarning($"Lockpick model {nif} unavailable: {e.Message}");
            return null;
        }
    }

    private static LockpickModelRig? TryLoadRigCore(string nif, string name, string[] requiredNodes)
    {
        var loose = new List<MeshInstance3D>();
        Node3D? root = null;
        Radicle.Interop.NifAnimFile? anim = null;
        LockpickModelRig? rig = null;
        try
        {
            if (SwfMovieSource.DataDir() is not { } data) return null;
            GameLoader.EnsureAssetRoots(data);
            if (TextureService.FindNifData(nif)?.Read() is not { } bytes) return null;
            loose = ConvertMeshes(nif, data);
            if (loose.Count == 0) return null;
            var file = Radicle.Interop.NifFile.FromBytes(bytes);
            var (builtRoot, byNode) = GroupMeshesByNode(file, loose, name);
            root = builtRoot;
            loose.Clear();
            if (!HasRequiredNode(nif, byNode, requiredNodes)) return null;
            anim = Radicle.Interop.NifAnimFile.FromBytes(bytes);
            var sequences = ReadSequences(anim);
            var nodes = file.Nodes.Select(n => new LockpickRigNode(n.Name, n.Parent?.Name, n.LocalMatrix)).ToList();
            return rig = new LockpickModelRig(root, anim, nodes, sequences, byNode);
        }
        finally
        {
            CleanupPartial(loose, rig is null ? root : null, rig is null ? anim : null);
        }
    }

    private static List<MeshInstance3D> ConvertMeshes(string nif, string data)
    {
        var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
        var globalCache = ProjectSettings.GlobalizePath(cache);
        Directory.CreateDirectory(globalCache);
        return NifSkinConverter.ConvertNif(nif, cache, globalCache, false, data);
    }

    private static (Node3D Root, Dictionary<string, List<MeshInstance3D>> ByNode) GroupMeshesByNode(
        Radicle.Interop.NifFile file,
        List<MeshInstance3D> loose,
        string name)
    {
        var meshes = loose.ToList();
        var parents = LockpickRig.ShapeParents(
            file.Shapes.Select(shape => (Shape: shape.Name, Parent: shape.ParentNode?.Name)).ToList(),
            meshes.Select(mesh => mesh.Name.ToString()).ToList());
        var byNode = new Dictionary<string, List<MeshInstance3D>>(StringComparer.OrdinalIgnoreCase);
        var root = new Node3D { Name = name };
        for (var i = 0; i < meshes.Count; i++)
        {
            var node = parents[i] ?? "";
            if (!byNode.TryGetValue(node, out var list))
                byNode[node] = list = new List<MeshInstance3D>();
            list.Add(meshes[i]);
            root.AddChild(meshes[i]);
        }
        return (root, byNode);
    }

    private static bool HasRequiredNode(string nif, Dictionary<string, List<MeshInstance3D>> byNode, string[] requiredNodes)
    {
        if (requiredNodes.Length == 0 || requiredNodes.Any(byNode.ContainsKey)) return true;
        GD.PushWarning($"Lockpick model {nif} has no mesh under {string.Join("/", requiredNodes)}; nothing would animate");
        return false;
    }

    private static Dictionary<string, Radicle.Interop.NifAnimSequenceInfo> ReadSequences(Radicle.Interop.NifAnimFile anim)
    {
        var sequences = new Dictionary<string, Radicle.Interop.NifAnimSequenceInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var sequence in anim.Sequences)
            sequences.TryAdd(sequence.Name, sequence);
        return sequences;
    }

    private static void CleanupPartial(List<MeshInstance3D> loose, Node3D? root, Radicle.Interop.NifAnimFile? anim)
    {
        foreach (var mesh in loose)
            if (GodotObject.IsInstanceValid(mesh)) mesh.Free();
        if (root is not null && GodotObject.IsInstanceValid(root)) root.Free();
        anim?.Dispose();
    }

    private static bool IsLoadFailure(Exception e) =>
        e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException
            or DllNotFoundException or BadImageFormatException
            or OverflowException or NotSupportedException
            or IOException or UnauthorizedAccessException;

    public double Seconds(string sequence) =>
        _sequences.TryGetValue(sequence, out var info) ? Math.Max(0, info.StopTime - info.StartTime) : 0;

    public bool HasSequence(string sequence) => _sequences.ContainsKey(sequence);

    public bool HasNode(string nodeName) => _byNode.ContainsKey(nodeName);

    public bool SetNodeVisible(string nodeName, bool visible)
    {
        if (!_byNode.TryGetValue(nodeName, out var meshes))
            return false;
        foreach (var mesh in meshes)
            if (GodotObject.IsInstanceValid(mesh))
                mesh.Visible = visible;
        return true;
    }

    public void Pose(string sequence, double seconds, string? pickNode, double pickDegrees)
    {
        if (_disposed) return;
        _posed.Clear();
        if (_sequences.TryGetValue(sequence, out var info))
        {
            var time = info.StartTime + (float)Math.Clamp(seconds, 0, Seconds(sequence));
            foreach (var pose in _anim.Evaluate(info.Block, time))
                _posed[pose.NodeName] = LockpickRig.Local(pose.Translation, pose.Rotation, pose.Scale);
        }
        var deltas = LockpickRig.Deltas(_nodes, _posed, WorldScale.Fo4ToGodot, _rest);
        foreach (var (node, meshes) in _byNode)
        {
            var delta = deltas.GetValueOrDefault(node, Mat.Identity);
            if (pickNode is not null && string.Equals(node, pickNode, StringComparison.OrdinalIgnoreCase))
                delta *= LockpickRig.PickTurn(LockpickRig.Pivot(_nodes, _posed, pickNode, WorldScale.Fo4ToGodot), pickDegrees);
            var transform = ToTransform(delta);
            foreach (var mesh in meshes)
                if (GodotObject.IsInstanceValid(mesh)) mesh.Transform = transform;
        }
    }

    public void ApplyDialPoses(
        IReadOnlyDictionary<string, double> graphVariables,
        IReadOnlyList<PowerArmorDialBinding>? dialNodes = null)
    {
        if (_disposed) return;
        _posed.Clear();
        bool hasAnimated = false;
        foreach (var (varName, rawValue) in graphVariables)
        {
            if (!_sequences.TryGetValue(varName, out var info))
                continue;
            double clamped = double.IsFinite(rawValue) ? Math.Clamp(rawValue, 0.0, 1.0) : 0.0;
            float time = info.StartTime + (float)(clamped * Math.Max(0.0, info.StopTime - info.StartTime));
            foreach (var pose in _anim.Evaluate(info.Block, time))
            {
                _posed[pose.NodeName] = LockpickRig.Local(pose.Translation, pose.Rotation, pose.Scale);
                hasAnimated = true;
            }
        }
        var deltas = hasAnimated ? LockpickRig.Deltas(_nodes, _posed, WorldScale.Fo4ToGodot, _rest) : null;
        if (deltas is not null)
        {
            foreach (var (node, meshes) in _byNode)
            {
                var transform = ToTransform(deltas.GetValueOrDefault(node, Mat.Identity));
                foreach (var mesh in meshes)
                    if (GodotObject.IsInstanceValid(mesh)) mesh.Transform = transform;
            }
        }
        ApplyDirectDialNodes(graphVariables, dialNodes, deltas);
    }

    private void ApplyDirectDialNodes(
        IReadOnlyDictionary<string, double> graphVariables,
        IReadOnlyList<PowerArmorDialBinding>? dialNodes,
        Dictionary<string, Mat>? deltas)
    {
        if (dialNodes is null) return;
        for (int i = 0; i < dialNodes.Count; i++)
        {
            var binding = dialNodes[i];
            if (!_byNode.TryGetValue(binding.NodeName, out var meshes) || !graphVariables.TryGetValue(binding.Variable, out var raw))
                continue;
            double clamped = double.IsFinite(raw) ? Math.Clamp(raw, 0.0, 1.0) : 0.0;
            double degrees = binding.MinDegrees + clamped * (binding.MaxDegrees - binding.MinDegrees);
            var delta = deltas?.GetValueOrDefault(binding.NodeName, Mat.Identity) ?? Mat.Identity;
            delta *= LockpickRig.PickTurn(LockpickRig.Pivot(_nodes, _posed, binding.NodeName, WorldScale.Fo4ToGodot), degrees);
            var transform = ToTransform(delta);
            foreach (var mesh in meshes)
                if (GodotObject.IsInstanceValid(mesh)) mesh.Transform = transform;
        }
    }

    public Vector3? NodePosition(string name)
    {
        if (!_rest.ContainsKey(name))
            return null;
        var at = LockpickRig.Pivot(_nodes, EmptyPoses, name, WorldScale.Fo4ToGodot);
        return new Vector3(at.X, at.Y, at.Z);
    }

    public Aabb Bounds()
    {
        Aabb? total = null;
        foreach (var list in _byNode.Values)
        {
            foreach (var mesh in list)
            {
                if (!GodotObject.IsInstanceValid(mesh)) continue;
                var box = mesh.Transform * mesh.GetAabb();
                total = total is { } sum ? sum.Merge(box) : box;
            }
        }
        return total ?? default;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _anim.Dispose();
    }

    public void Discard()
    {
        if (GodotObject.IsInstanceValid(Root))
            Root.Free();
        Dispose();
    }

    public static Transform3D ToTransform(Mat m) =>
        new(new Basis(new Vector3(m.M11, m.M12, m.M13), new Vector3(m.M21, m.M22, m.M23), new Vector3(m.M31, m.M32, m.M33)), new Vector3(m.M41, m.M42, m.M43));
}
