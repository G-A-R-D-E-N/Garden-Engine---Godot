using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.UI.Lockpick;
using OpenCommonwealth.UI.Swf;
using Mat = System.Numerics.Matrix4x4;
using Num = System.Numerics.Vector3;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class MovingPartRig : Node3D
{
    private const string ChildName = "MovingParts";
    private const string CacheFolder = "moving-parts";
    private const string NoRigMeta = "oc_no_moving_parts";

    private sealed record Collider(StaticBody3D Body, string Node, List<(Num Min, Num Max, Mat At)> Boxes)
    {
        public Mat Delta { get; set; } = Mat.Identity;
    }

    private readonly Dictionary<string, (Radicle.Interop.NifAnimSequenceInfo Info, string[] Entries)> _sequences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mat> _locals = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(MeshInstance3D Mesh, string Node)> _rigid = [];
    private readonly List<(int Bone, string Node, Transform3D AtRest)> _bones = [];
    private readonly List<Collider> _colliders = [];
    private readonly List<PlatformPart> _parts = [];
    private readonly HashSet<Node3D> _riders = [];
    private List<LockpickRigNode> _nodes = [];
    private Dictionary<string, Mat> _restWorlds = [];
    private Skeleton3D? _skeleton;
    private Radicle.Interop.NifAnimFile? _anim;
    private (string Sequence, double Seconds)? _pending;
    private bool _doorNodesMatch;

    internal static Func<IEnumerable<Node3D>>? NpcNodes { get; set; }

    public static MovingPartRig? For(Node3D reference, bool build)
    {
        if (!GodotObject.IsInstanceValid(reference)) return null;
        if (reference.GetNodeOrNull<MovingPartRig>(ChildName) is { } rig) return rig;
        if (!build || reference.HasMeta(NoRigMeta) || reference is not MeshInstance3D { Mesh: not null } model || !model.HasNode("Collision")) return null;
        var built = Build(model, door: false, out _);
        if (built is null) model.SetMeta(NoRigMeta, true);
        return built;
    }

    public static MovingPartRig? ForDoor(Node3D reference, out bool retry)
    {
        retry = false;
        if (!GodotObject.IsInstanceValid(reference)) return null;
        if (reference.GetNodeOrNull<MovingPartRig>(ChildName) is { } rig) return rig.OpensDoorway() ? rig : null;
        return reference is MeshInstance3D { Mesh: not null } model && model.HasNode("Collision") ? Build(model, door: true, out retry) : null;
    }

    public bool SeekFraction(string sequence, float fraction)
    {
        if (!_sequences.TryGetValue(sequence, out var found)) return false;
        Seek(sequence, fraction * (found.Info.StopTime - found.Info.StartTime));
        return true;
    }

    public void Seek(string sequence, double seconds)
    {
        _pending = (sequence, seconds);
        if (IsInsideTree()) SetPhysicsProcess(true);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        SetPhysicsProcess(_pending.HasValue);
    }

    public override void _ExitTree()
    {
        SetPhysicsProcess(false);
        base._ExitTree();
    }

    // Invariant: runs before the player's MoveAndSlide so the floor and its riders move in the same physics tick.
    public override void _Ready()
    {
        ProcessPhysicsPriority = -20;
        SetPhysicsProcess(_pending.HasValue);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_pending is not { } pending)
        {
            SetPhysicsProcess(false);
            return;
        }
        _pending = null;
        SetPhysicsProcess(false);
        var deltas = Deltas(pending.Sequence, pending.Seconds);
        _parts.Clear();
        foreach (var collider in _colliders)
        {
            if (!IsInstanceValid(collider.Body)) continue;
            var now = deltas.GetValueOrDefault(collider.Node, Mat.Identity);
            foreach (var (min, max, at) in collider.Boxes)
                _parts.Add(new PlatformPart(min, max, at * collider.Delta, at * now));
            if (collider.Delta == now) continue;
            collider.Delta = now;
            collider.Body.Transform = LockpickModelRig.ToTransform(now);
            collider.Body.ForceUpdateTransform();
        }
        Apply(deltas);
        CarryRiders(_parts);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _anim?.Dispose();
            _anim = null;
            _riders.Clear();
            _parts.Clear();
        }
        base._Notification(what);
    }

    private bool OpensDoorway()
    {
        if (!_doorNodesMatch || !_sequences.TryGetValue("Open", out var open)) return false;
        var end = Deltas("Open", open.Info.StopTime - open.Info.StartTime);
        return _colliders.All(collider => _locals.ContainsKey(collider.Node))
            && _colliders.Any(collider => !LockpickModelRig.ToTransform(end.GetValueOrDefault(collider.Node, Mat.Identity)).IsEqualApprox(Transform3D.Identity));
    }

    private static MovingPartRig? Build(MeshInstance3D model, bool door, out bool retry)
    {
        retry = false;
        if (!model.HasMeta("fo4_base_form_key") || model.GetNodeOrNull<StaticBody3D>("Collision") is not { } solid
            || SwfMovieSource.DataDir() is not { } data) return null;
        var loose = new List<MeshInstance3D>();
        Radicle.Interop.NifAnimFile? anim = null;
        MovingPartRig? rig = null;
        try
        {
            if (TryLoadMovingSource(model, out anim) is not { } loaded) return null;
            var doorNodesMatch = DoorSwingNodes.Match(
                loaded.Sequences.Select(sequence => (sequence.Info.Name, (IReadOnlyList<string>)sequence.Entries)),
                loaded.Nodes.Select(node => node.Name));
            if (door && !doorNodesMatch) return null;
            GameLoader.EnsureAssetRoots(data);
            var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(cache));
            loose = NifSkinConverter.ConvertNif(loaded.Path, cache, ProjectSettings.GlobalizePath(cache), true, data);
            if (loose.Count == 0) return null;

            rig = CreateRig(loaded.File, loaded.Nodes, loaded.Bodies, anim!, loaded.Sequences, loose, solid);
            rig._doorNodesMatch = doorNodesMatch;
            if (door && !rig.OpensDoorway())
            {
                rig.Free();
                rig = null;
                return null;
            }
            SwapModelWithRig(model, solid, rig);
            GD.Print($"[Animation] {loaded.Path}: moving parts built, {rig._colliders.Count} collision bodies.");
            return rig;
        }
        catch (Exception e) when (IsExpectedBuildFailure(e))
        {
            retry = true;
            GD.PushWarning($"Moving parts unavailable for {(GodotObject.IsInstanceValid(model) ? model.Name.ToString() : "<freed>")}: {e.Message}");
            if (rig is not null && GodotObject.IsInstanceValid(rig)) rig.Free();
            rig = null;
            return null;
        }
        finally
        {
            foreach (var mesh in loose)
                if (GodotObject.IsInstanceValid(mesh)) mesh.Free();
            if (rig is null) anim?.Dispose();
        }
    }

    private sealed record MovingSourceData(
        string Path,
        Radicle.Interop.NifFile File,
        List<LockpickRigNode> Nodes,
        ILookup<string, CollisionService.PlainBodyInput> Bodies,
        List<(Radicle.Interop.NifAnimSequenceInfo Info, string[] Entries)> Sequences);

    private static MovingSourceData? TryLoadMovingSource(MeshInstance3D model, out Radicle.Interop.NifAnimFile? anim)
    {
        anim = null;
        string baseKey;
        using (var keyMeta = model.GetMeta("fo4_base_form_key"))
            baseKey = keyMeta.AsString();
        if (ReadModel(baseKey) is not { } source) return null;
        var file = Radicle.Interop.NifFile.FromBytes(source.Bytes);
        var nodes = file.Nodes.Select(node => new LockpickRigNode(node.Name, node.Parent?.Name, node.LocalMatrix)).ToList();
        var bodies = RadicleCollision.ReadBodies(source.Bytes, out _, out _)
            .ToLookup(body => body.NodeIndex >= 0 && body.NodeIndex < nodes.Count ? nodes[body.NodeIndex].Name : "", StringComparer.OrdinalIgnoreCase);
        anim = Radicle.Interop.NifAnimFile.FromBytes(source.Bytes);
        var sequences = anim.Sequences.Select(info => (Info: info, Entries: info.Controlled
            .Where(entry => entry.ControllerType == "NiTransformController").Select(entry => entry.NodeName).ToArray())).ToList();
        var animated = sequences.SelectMany(sequence => sequence.Entries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parentOf = nodes.GroupBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Parent, StringComparer.OrdinalIgnoreCase);
        if (!bodies.Any(group => Moves(group.Key, parentOf, animated))) return null;
        return new MovingSourceData(source.Path, file, nodes, bodies, sequences);
    }

    private static bool IsExpectedBuildFailure(Exception e) =>
        e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException
            or OverflowException or NotSupportedException or IOException or UnauthorizedAccessException;

    private static MovingPartRig CreateRig(
        Radicle.Interop.NifFile file,
        List<LockpickRigNode> nodes,
        ILookup<string, CollisionService.PlainBodyInput> bodies,
        Radicle.Interop.NifAnimFile anim,
        List<(Radicle.Interop.NifAnimSequenceInfo Info, string[] Entries)> sequences,
        List<MeshInstance3D> loose,
        StaticBody3D solid)
    {
        var rig = new MovingPartRig { Name = ChildName, _nodes = nodes, _restWorlds = LockpickRig.RestWorlds(nodes), _anim = anim };
        try
        {
            foreach (var sequence in sequences)
                rig._sequences.TryAdd(sequence.Info.Name, sequence);
            foreach (var node in nodes)
                rig._locals.TryAdd(node.Name, node.Rest);
            rig.AddMeshes(loose, file);
            loose.Clear();
            foreach (var group in bodies)
                rig.AddCollider(group.Key, group.ToList(), solid);
            rig.Apply(rig.Deltas("", 0));
            return rig;
        }
        catch
        {
            if (GodotObject.IsInstanceValid(rig)) rig.Free();
            throw;
        }
    }

    private static void SwapModelWithRig(MeshInstance3D model, StaticBody3D solid, MovingPartRig rig)
    {
        model.Mesh = null;
        int overflowCount = model.GetChildCount();
        for (int c = 0; c < overflowCount; c++)
            if (model.GetChild(c) is MeshInstance3D overflow)
                overflow.Visible = false;
        model.RemoveChild(solid);
        solid.QueueFree();
        model.AddChild(rig);
    }

    private static (string Path, byte[] Bytes)? ReadModel(string baseKey)
    {
        using (LoadSession.Hold())
        {
            var records = LoadSession.Records;
            if (!GameLoader.TryParseKey(baseKey, out var key) || records.Winner(key) is not { } record
                || ModelPathResolver.PrimaryModelPath(records.Environment, record) is not { Length: > 0 } model) return null;
            var clean = model.Replace('/', '\\').TrimStart('\\');
            foreach (var candidate in new[] { "meshes\\" + clean, clean })
                if (records.Locate(candidate) is not null && records.ReadArchive(candidate) is { } bytes) return (candidate, bytes);
            return null;
        }
    }

    private static bool Moves(string node, Dictionary<string, string?> parentOf, HashSet<string> animated)
    {
        var at = node;
        for (var depth = 0; at is not null && depth <= parentOf.Count; depth++, at = parentOf.GetValueOrDefault(at))
            if (animated.Contains(at)) return true;
        return false;
    }

    private void AddMeshes(List<MeshInstance3D> meshes, Radicle.Interop.NifFile file)
    {
        var parents = LockpickRig.ShapeParents(file.Shapes.Select(shape => (Shape: shape.Name, Parent: shape.ParentNode?.Name)).ToList(),
            meshes.Select(mesh => mesh.Name.ToString()).ToList());
        _skeleton = new Skeleton3D { Name = "Skeleton3D" };
        AddChild(_skeleton);
        for (var i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            if (mesh.Skin is { } skin)
            {
                for (var bind = 0; bind < skin.GetBindCount(); bind++)
                    AddBone(skin.GetBindName(bind).ToString(), skin.GetBindPose(bind));
                mesh.Skeleton = new NodePath("../Skeleton3D");
            }
            else if (parents[i] is { } parent)
                _rigid.Add((mesh, parent));
            AddChild(mesh);
        }
    }

    private void AddBone(string name, Transform3D bindPose)
    {
        if (_skeleton!.FindBone(name) >= 0) return;
        _skeleton.AddBone(name);
        var node = _nodes.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(NifSkinConverter.CleanBoneName(n.Name, true), name, StringComparison.OrdinalIgnoreCase));
        var axis = LockpickRig.AxisChange(WorldScale.Fo4ToGodot);
        var rest = node is not null && Mat.Invert(axis, out var back)
            ? LockpickModelRig.ToTransform(back * _restWorlds[node.Name] * axis)
            : bindPose.AffineInverse();
        _bones.Add((_skeleton.FindBone(name), node?.Name ?? "", rest));
    }

    private void AddCollider(string node, IReadOnlyList<CollisionService.PlainBodyInput> bodies, StaticBody3D solid)
    {
        if (CollisionService.FromPlain(bodies) is not { Shapes.Count: > 0 } havok) return;
        var body = new StaticBody3D { CollisionLayer = solid.CollisionLayer, CollisionMask = solid.CollisionMask };
        AssetConverterSupport.AttachHavokShapes(body, null, havok);
        var boxes = new List<(Num Min, Num Max, Mat At)>(havok.Shapes.Count);
        foreach (var entry in havok.Shapes)
        {
            using var debugMesh = entry.Item1.GetDebugMesh();
            if (debugMesh is null) continue;
            var box = debugMesh.GetAabb();
            boxes.Add((ToNumerics(box.Position), ToNumerics(box.End), ToNumerics(entry.Item2)));
        }
        AddChild(body);
        _colliders.Add(new Collider(body, node, boxes));
    }

    private Dictionary<string, Mat> Deltas(string sequence, double seconds)
    {
        var posed = new Dictionary<string, Mat>(StringComparer.OrdinalIgnoreCase);
        if (_anim is not null && _sequences.TryGetValue(sequence, out var found))
        {
            var time = found.Info.StartTime + (float)Math.Clamp(seconds, 0, Math.Max(0, found.Info.StopTime - found.Info.StartTime));
            var own = PlatformRide.OwnPoses(found.Entries, _anim.Evaluate(found.Info.Block, time), p => p.NodeName);
            if (own.Count == 0 && found.Entries.Length > 0)
            {
                GD.PushWarning($"Moving parts: the poses of {sequence} do not match its controlled nodes.");
                _sequences.Remove(sequence);
            }
            foreach (var pose in own)
                if (_locals.TryGetValue(pose.NodeName, out var rest))
                    posed[pose.NodeName] = PlatformRide.Local(rest, pose.Translation, pose.Rotation, pose.Scale);
        }
        return LockpickRig.Deltas(_nodes, posed, WorldScale.Fo4ToGodot, _restWorlds);
    }

    private void Apply(Dictionary<string, Mat> deltas)
    {
        foreach (var (mesh, node) in _rigid)
            if (IsInstanceValid(mesh))
                mesh.Transform = LockpickModelRig.ToTransform(deltas.GetValueOrDefault(node, Mat.Identity));
        if (IsInstanceValid(_skeleton))
            foreach (var (bone, node, atRest) in _bones)
                _skeleton!.SetBonePose(bone, LockpickModelRig.ToTransform(deltas.GetValueOrDefault(node, Mat.Identity)) * atRest);
    }

    private void CarryRiders(List<PlatformPart> parts)
    {
        if (parts.Count == 0 || !IsInsideTree()) return;
        var tree = GetTree();
        var player = tree?.GetFirstNodeInGroup("player") as Node3D;
        _riders.Clear();
        try
        {
            if (NpcNodes?.Invoke() is { } npcs)
                foreach (var npc in npcs)
                    if (npc is not null) _riders.Add(npc);
            if (player is not null) _riders.Add(player);
            foreach (var rider in _riders)
            {
                if (!IsInstanceValid(rider) || !rider.IsInsideTree()) continue;
                var feet = ToNumerics(ToLocal(rider.GlobalPosition));
                var moved = PlatformRide.Carry(feet, parts, settle: rider != player) - feet;
                if (moved != Num.Zero) rider.GlobalPosition += GlobalTransform.Basis * new Vector3(moved.X, moved.Y, moved.Z);
            }
        }
        finally
        {
            _riders.Clear();
        }
    }

    private static Num ToNumerics(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static Mat ToNumerics(Transform3D t)
    {
        var (x, y, z, o) = (ToNumerics(t.Basis.X), ToNumerics(t.Basis.Y), ToNumerics(t.Basis.Z), ToNumerics(t.Origin));
        return new Mat(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1);
    }
}
