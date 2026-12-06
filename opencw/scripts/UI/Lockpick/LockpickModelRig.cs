using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.UI.Swf;
using Radicle.Interop;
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

    private readonly NifAnimFile _anim;
    private readonly IReadOnlyList<LockpickRigNode> _nodes;
    private readonly Dictionary<string, NifAnimSequenceInfo> _sequences;
    private readonly Dictionary<string, List<MeshInstance3D>> _byNode;
    private readonly Dictionary<string, Mat> _rest;

    private LockpickModelRig(Node3D root, NifAnimFile anim, IReadOnlyList<LockpickRigNode> nodes, Dictionary<string, NifAnimSequenceInfo> sequences, Dictionary<string, List<MeshInstance3D>> byNode)
    {
        Root = root;
        _anim = anim;
        _nodes = nodes;
        _rest = LockpickRig.RestWorlds(nodes);
        _sequences = sequences;
        _byNode = byNode;
    }

    public Node3D Root { get; }

    public static LockpickModelRig? Load(string nif, string name, params string[] requiredNodes)
    {
        var loose = new List<MeshInstance3D>();
        Node3D? root = null;
        NifAnimFile? anim = null;
        LockpickModelRig? rig = null;
        try
        {
            if (SwfMovieSource.DataDir() is not { } data)
                return null;
            GameLoader.EnsureAssetRoots(data);
            if (TextureService.FindNifData(nif)?.Read() is not { } bytes)
                return null;
            var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(cache));
            loose = NifSkinConverter.ConvertNif(nif, cache, ProjectSettings.GlobalizePath(cache), false, data);
            if (loose.Count == 0)
                return null;
            var file = NifFile.FromBytes(bytes);
            var meshes = loose.ToList();
            var parents = LockpickRig.ShapeParents(
                file.Shapes.Select(shape => (Shape: shape.Name, Parent: shape.ParentNode?.Name)).ToList(), meshes.Select(mesh => mesh.Name.ToString()).ToList());
            var byNode = new Dictionary<string, List<MeshInstance3D>>(StringComparer.OrdinalIgnoreCase);
            root = new Node3D { Name = name };
            for (var i = 0; i < meshes.Count; i++)
            {
                var node = parents[i] ?? "";
                if (!byNode.TryGetValue(node, out var list))
                    byNode[node] = list = new List<MeshInstance3D>();
                list.Add(meshes[i]);
                root.AddChild(meshes[i]);
            }
            loose.Clear();
            if (requiredNodes.Length > 0 && !requiredNodes.Any(byNode.ContainsKey))
            {
                GD.PushWarning($"Lockpick model {nif} has no mesh under {string.Join("/", requiredNodes)}; nothing would animate");
                return null;
            }
            anim = NifAnimFile.FromBytes(bytes);
            var sequences = new Dictionary<string, NifAnimSequenceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var sequence in anim.Sequences)
                sequences.TryAdd(sequence.Name, sequence);
            var nodes = file.Nodes.Select(n => new LockpickRigNode(n.Name, n.Parent?.Name, n.LocalMatrix)).ToList();
            return rig = new LockpickModelRig(root, anim, nodes, sequences, byNode);
        }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException
            or OverflowException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Lockpick model {nif} unavailable: {e.Message}");
            return null;
        }
        finally
        {
            foreach (var mesh in loose)
                mesh.Free();
            if (rig is null)
            {
                root?.Free();
                anim?.Dispose();
            }
        }
    }

    public double Seconds(string sequence) =>
        _sequences.TryGetValue(sequence, out var info) ? Math.Max(0, info.StopTime - info.StartTime) : 0;

    public void Pose(string sequence, double seconds, string? pickNode, double pickDegrees)
    {
        var posed = new Dictionary<string, Mat>(StringComparer.OrdinalIgnoreCase);
        if (_sequences.TryGetValue(sequence, out var info))
        {
            var time = info.StartTime + (float)Math.Clamp(seconds, 0, Seconds(sequence));
            foreach (var pose in _anim.Evaluate(info.Block, time))
                posed[pose.NodeName] = LockpickRig.Local(pose.Translation, pose.Rotation, pose.Scale);
        }
        var deltas = LockpickRig.Deltas(_nodes, posed, WorldScale.Fo4ToGodot, _rest);
        foreach (var (node, meshes) in _byNode)
        {
            var delta = deltas.GetValueOrDefault(node, Mat.Identity);
            if (pickNode is not null && string.Equals(node, pickNode, StringComparison.OrdinalIgnoreCase))
                delta *= LockpickRig.PickTurn(LockpickRig.Pivot(_nodes, posed, pickNode, WorldScale.Fo4ToGodot), pickDegrees);
            var transform = ToTransform(delta);
            foreach (var mesh in meshes)
                mesh.Transform = transform;
        }
    }

    public Aabb Bounds()
    {
        Aabb? total = null;
        foreach (var mesh in _byNode.Values.SelectMany(list => list))
        {
            var box = mesh.Transform * mesh.GetAabb();
            total = total is { } sum ? sum.Merge(box) : box;
        }
        return total ?? default;
    }

    public void Dispose() => _anim.Dispose();

    public void Discard()
    {
        if (GodotObject.IsInstanceValid(Root))
            Root.Free();
        Dispose();
    }

    public static Transform3D ToTransform(Mat m) =>
        new(new Basis(new Vector3(m.M11, m.M12, m.M13), new Vector3(m.M21, m.M22, m.M23), new Vector3(m.M31, m.M32, m.M33)), new Vector3(m.M41, m.M42, m.M43));
}
