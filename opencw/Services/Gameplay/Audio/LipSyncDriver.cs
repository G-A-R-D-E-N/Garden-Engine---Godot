using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using LipAnimation = Radicle.Interop.LipAnimation;
using TriMorphFile = Radicle.Interop.TriMorphFile;

namespace OpenCommonwealth.Services.Audio;

public partial class LipSyncDriver : Node
{
    public const string NodeName = "LipSyncDriver";
    public const string ShapeName = "JawOpen";
    private const float JawDropMeters = 0.02f;
    private const double FollowRate = 30.0;
    private static readonly string[] FaceParts = ["Head", "Mouth", "Teeth", "Tongue", "Beard", "Mustache"];
    private static readonly string[] SkippedParts = ["Rear", "Hair", "Eyes", "Neck"];

    private readonly List<MeshInstance3D> _targets = new();
    private LipTrack? _track;
    private AudioStreamPlayer3D? _player;
    private static bool _warnedShape;
    private bool _built;
    private LipMorphMixer? _mixer;
    private float[] _current = new float[1];
    private float[] _target = new float[1];
    private float[] _applied = new float[1];

    public override void _Ready() => SetProcess(false);

    public void Begin(LipAnimation? lip, AudioStreamPlayer3D player, Node3D npc)
    {
        End();
        if (lip is null || lip.FrameCount == 0) return;
        if (!_built) { _built = true; Build(npc); }
        if (_targets.Count == 0) return;
        _track = new LipTrack(lip);
        _player = player;
        SetProcess(true);
    }

    public void End()
    {
        _track = null;
        _player = null;
        if (!GodotObject.IsInstanceValid(this)) return;
        SetProcess(false);
        Array.Clear(_current);
        Apply();
    }

    public override void _Process(double delta)
    {
        if (_track is null || _player is null || !GodotObject.IsInstanceValid(_player) || !_player.Playing)
        {
            End();
            return;
        }
        double now = Math.Max(_player.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix() - AudioServer.GetOutputLatency(), 0);
        Target(_track, now);
        float follow = 1f - (float)Math.Exp(-delta * FollowRate);
        for (int i = 0; i < _current.Length; i++) _current[i] += (_target[i] - _current[i]) * follow;
        Apply();
    }

    private void Target(LipTrack track, double now)
    {
        if (_mixer is null || track.Lip.PhonemeCount != LipMorphMixer.PhonemeSlots)
        {
            Array.Clear(_target);
            int jaw = _mixer?.IndexOf(ShapeName) ?? 0;
            if (jaw >= 0) _target[jaw] = track.JawOpen(now);
            return;
        }
        Span<float> slots = track.SlotCount <= 128 ? stackalloc float[track.SlotCount] : new float[track.SlotCount];
        track.Sample(now, slots);
        _mixer.Mix(slots, track.Lip.PhonemeCount, _target);
    }

    private void Apply()
    {
        for (int i = 0; i < _current.Length; i++)
        {
            if (_current[i] == _applied[i]) continue;
            _applied[i] = _current[i];
            foreach (var mesh in _targets)
                if (GodotObject.IsInstanceValid(mesh)) mesh.SetBlendShapeValue(i, _current[i]);
        }
    }

    private void Build(Node3D npc)
    {
        try { BuildInner(npc); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Lips] could not build the lip shapes: {e.Message}");
            _targets.Clear();
            _mixer = null;
            SetShapes(1);
        }
    }

    private void SetShapes(int count)
    {
        _current = new float[count];
        _target = new float[count];
        _applied = new float[count];
    }

    private void BuildInner(Node3D npc)
    {
        var meshes = Collect(npc).Where(m => m.Mesh is ArrayMesh && IsFacePart(m.Name)).ToList();
        if (BuildMorphs(npc, meshes)) return;
        var mouth = meshes.Where(m => m.Name.ToString().Contains("Mouth", StringComparison.OrdinalIgnoreCase)).SelectMany(Vertices).ToArray();
        if (JawMorph.Measure(mouth) is not { } bounds)
        {
            GD.Print($"[Lips] {npc.Name}: no mouth mesh among {meshes.Count} face part(s); mouth not driven.");
            return;
        }
        foreach (var mesh in meshes)
        {
            var shaped = JawShapeMesh.Build((ArrayMesh)mesh.Mesh, ShapeName, new JawTarget(bounds, 0));
            if (shaped is null)
            {
                if (!_warnedShape) GD.PushWarning($"[Lips] {npc.Name}: {mesh.Name} would not take the jaw shape; left unchanged.");
                _warnedShape = true;
                continue;
            }
            mesh.Mesh = shaped;
            _targets.Add(mesh);
        }
        if (_targets.Count > 0) GD.Print($"[Lips] {npc.Name}: jaw shape on {string.Join(", ", _targets.Select(m => m.Name))}.");
    }

    private sealed class JawTarget(MouthBounds bounds, int jaw) : IShapeTarget
    {
        public Vector3[] Build(int surface, int shape, Vector3[] vertices) =>
            shape == jaw ? Unflatten(JawMorph.Target(Flatten(vertices), bounds, JawDropMeters)) : vertices;
    }

    private sealed class FittedShapeTarget(FittedPart part, int[] triIndex) : IShapeTarget
    {
        public Vector3[] Build(int surface, int shape, Vector3[] vertices) =>
            FittedTarget(part, surface, triIndex[shape], vertices);
    }

    private sealed record TriSource(byte[] Bytes, float[] Positions);

    private sealed record FittedPart(MeshInstance3D Mesh, TriMorphFile Tri, HeadMorphFit[] Fits);

    internal const int TriCapacity = 64;
    private static readonly BoundedLru<string, TriSource> TriSources = new(TriCapacity, StringComparer.OrdinalIgnoreCase);

    private bool BuildMorphs(Node3D npc, List<MeshInstance3D> meshes)
    {
        var fitted = new List<FittedPart>();
        var loose = new List<MeshInstance3D>();
        var built = new List<(MeshInstance3D Mesh, ArrayMesh Result)>();
        try
        {
            foreach (var mesh in meshes)
            {
                if (HeadMorphSources.TriPathFor(mesh.Name.ToString()) is not { } triPath) { loose.Add(mesh); continue; }
                if (FitPart(mesh, triPath) is not { } part) { GD.Print($"[Lips] {mesh.Name} does not fit {triPath}; jaw shape only."); return false; }
                fitted.Add(part);
            }
            if (!fitted.Any(f => IsNamed(f.Mesh, "Head")) || !fitted.Any(f => IsNamed(f.Mesh, "Mouth"))) return false;
            var available = new HashSet<string>(fitted.SelectMany(f => f.Tri.MorphNames), StringComparer.Ordinal);
            var mixer = new LipMorphMixer(available, RadicleLipMorphTable.Instance);
            int jaw = mixer.IndexOf(ShapeName);
            if (mixer.Morphs.Count == 0 || jaw < 0) return false;
            var morphs = mixer.Morphs.ToArray();
            MouthBounds? bounds = loose.Count == 0 ? null : JawMorph.Measure(fitted.Where(f => IsNamed(f.Mesh, "Mouth")).Select(f => f.Mesh).SelectMany(Vertices).ToArray());
            if (loose.Count != 0 && bounds is null) return false;
            foreach (var part in fitted)
            {
                var triIndex = morphs.Select(part.Tri.IndexOf).ToArray();
                var result = JawShapeMesh.Build((ArrayMesh)part.Mesh.Mesh, morphs, new FittedShapeTarget(part, triIndex));
                if (result is null) return false;
                built.Add((part.Mesh, result));
            }
            foreach (var mesh in loose)
            {
                var result = JawShapeMesh.Build((ArrayMesh)mesh.Mesh, morphs, new JawTarget(bounds!.Value, jaw));
                if (result is null) return false;
                built.Add((mesh, result));
            }
            while (built.Count > 0)
            {
                var (mesh, result) = built[0];
                mesh.Mesh = result;
                built.RemoveAt(0);
                _targets.Add(mesh);
            }
            _mixer = mixer;
            SetShapes(morphs.Length);
            GD.Print($"[Lips] {npc.Name}: {morphs.Length} head morphs on {string.Join(", ", fitted.Select(f => f.Mesh.Name))}, jaw shape on {loose.Count} other part(s); {mixer.SlotsDriving}/{LipMorphMixer.PhonemeSlots} lip slots drive them.");
            return true;
        }
        finally
        {
            foreach (var (_, result) in built) result.Dispose();
            foreach (var entry in fitted) entry.Tri.Dispose();
        }
    }

    private static bool IsNamed(MeshInstance3D mesh, string part) => mesh.Name.ToString().Contains(part, StringComparison.OrdinalIgnoreCase);

    private static FittedPart? FitPart(MeshInstance3D mesh, string triPath)
    {
        if (LoadTri(triPath) is not { } source) return null;
        var array = (ArrayMesh)mesh.Mesh;
        var fits = new HeadMorphFit[array.GetSurfaceCount()];
        for (int s = 0; s < fits.Length; s++)
        {
            var fit = HeadMorphFitter.Fit(Flatten(array.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array()), source.Positions);
            if (fit is null) return null;
            fits[s] = fit;
        }
        return new FittedPart(mesh, TriMorphFile.Read(source.Bytes), fits);
    }

    private static Vector3[] FittedTarget(FittedPart part, int surface, int triIndex, Vector3[] vertices)
    {
        if (triIndex < 0) return vertices;
        var delta = part.Fits[surface].Expand(part.Tri.Deltas(triIndex));
        var target = new Vector3[vertices.Length];
        for (int v = 0; v < target.Length; v++)
            target[v] = vertices[v] + new Vector3(delta[v * 3], delta[v * 3 + 1], delta[v * 3 + 2]);
        return target;
    }

    private static TriSource? LoadTri(string path)
    {
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            var session = GameLoader.SessionId;
            if (TriSources.TryGet(session, path, out var cached)) return cached;
            if (!GameLoader.HasLoadOrder || GameLoader.RadicleArchives.Read(path) is not { } bytes) return null;
            using var tri = TriMorphFile.Read(bytes);
            var source = new TriSource(bytes, tri.Positions());
            TriSources.Set(session, path, source);
            return source;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException)
        {
            GD.PushWarning($"[Lips] {path} is not a usable tri file ({e.Message}); jaw shape only.");
            return null;
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    private static bool IsFacePart(StringName name)
    {
        string text = name.ToString();
        return FaceParts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase))
            && !SkippedParts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<float> Vertices(MeshInstance3D mesh)
    {
        var array = (ArrayMesh)mesh.Mesh;
        for (int s = 0; s < array.GetSurfaceCount(); s++)
            foreach (var v in array.SurfaceGetArrays(s)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
            {
                yield return (float)v.X;
                yield return (float)v.Y;
                yield return (float)v.Z;
            }
    }

    private static IEnumerable<MeshInstance3D> Collect(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is MeshInstance3D mesh) yield return mesh;
            foreach (var nested in Collect(child)) yield return nested;
        }
    }

    private static float[] Flatten(Vector3[] vertices)
    {
        var flat = new float[vertices.Length * 3];
        for (int i = 0; i < vertices.Length; i++)
        {
            flat[i * 3] = (float)vertices[i].X;
            flat[i * 3 + 1] = (float)vertices[i].Y;
            flat[i * 3 + 2] = (float)vertices[i].Z;
        }
        return flat;
    }

    private static Vector3[] Unflatten(float[] flat)
    {
        var vertices = new Vector3[flat.Length / 3];
        for (int i = 0; i < vertices.Length; i++) vertices[i] = new Vector3(flat[i * 3], flat[i * 3 + 1], flat[i * 3 + 2]);
        return vertices;
    }
}
