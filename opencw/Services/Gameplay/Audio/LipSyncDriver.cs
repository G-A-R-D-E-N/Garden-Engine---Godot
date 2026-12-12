using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Hkx;
using LipAnimation = Radicle.Interop.LipAnimation;
using TriMorphFile = Radicle.Interop.TriMorphFile;

namespace OpenCommonwealth.Services.Audio;

public partial class LipSyncDriver : Node
{
    public const string NodeName = "LipSyncDriver";
    public const string ShapeName = "JawOpen";
    private const float MaxLipDeltaMeters = 0.028f;
    private const float EnvelopeJawScale = 0.60f;
    private const double FollowRate = 30.0;
    private static readonly string[] FaceParts = ["Head", "Mouth", "Teeth", "Tongue", "Beard", "Mustache"];
    private static readonly string[] SkippedParts = ["Rear", "Hair", "Eyes", "Neck", "Shadow"];

    private readonly List<MeshInstance3D> _targets = new();
    private LipTrack? _track;
    private float[]? _envelope;
    private AudioStreamPlayer3D? _player;
    private AudioStreamPlayer? _player2D;
    private const double EnvelopeFps = 30.0;
    private bool _built;
    private ILipMorphTable? _builtTable;
    private Node3D? _builtNpc;
    private LipMorphMixer? _mixer;
    private float[] _current = new float[1];
    private float[] _target = new float[1];
    private float[] _applied = new float[1];

    public override void _Ready()
    {
        base._Ready();
        SetProcess(false);
    }

    public void Begin(LipAnimation? lip, AudioStreamPlayer3D player, Node3D npc) =>
        Begin(lip, player, null, npc);

    public void Begin(LipAnimation? lip, AudioStreamPlayer3D? player3D, AudioStreamPlayer? player2D, Node3D npc)
    {
        End();
        bool hasLip = lip is not null && lip.FrameCount > 0;
        var stream = player3D?.Stream ?? player2D?.Stream;
        var envelope = hasLip ? null : BuildAudioEnvelope(stream);
        if (!hasLip && envelope is null) return;
        ILipMorphTable? table = !hasLip ? null : lip!.FaceMorphCount > 0 ? (ILipMorphTable)LipFaceMorphTable.Instance : RadicleLipMorphTable.Instance;
        bool needsBuild = !_built
            || (hasLip && !ReferenceEquals(_builtTable, table))
            || !ReferenceEquals(_builtNpc, npc)
            || (_targets.Count > 0 && _targets.Any(t => !GodotObject.IsInstanceValid(t) || !npc.IsAncestorOf(t)));
        if (needsBuild)
        {
            _targets.Clear();
            _mixer = null;
            SetShapes(1);
            _built = true;
            _builtTable = table;
            _builtNpc = npc;
            Build(npc, table);
        }
        if (_targets.Count == 0) return;
        _track = hasLip ? new LipTrack(lip!) : null;
        _envelope = envelope;
        _player = player3D;
        _player2D = player2D;
        SetProcess(true);
    }

    public void End()
    {
        _track = null;
        _envelope = null;
        _player = null;
        _player2D = null;
        if (!GodotObject.IsInstanceValid(this)) return;
        SetProcess(false);
        Array.Clear(_current);
        Apply();
    }

    public override void _Process(double delta)
    {
        bool playing = (_player is not null && GodotObject.IsInstanceValid(_player) && _player.Playing)
            || (_player2D is not null && GodotObject.IsInstanceValid(_player2D) && _player2D.Playing);
        if ((_track is null && _envelope is null) || !playing)
        {
            End();
            return;
        }
        double pos = _player is not null && GodotObject.IsInstanceValid(_player) && _player.Playing
            ? _player.GetPlaybackPosition()
            : _player2D!.GetPlaybackPosition();
        double now = Math.Max(pos + AudioServer.GetTimeSinceLastMix() - AudioServer.GetOutputLatency(), 0);
        if (_track is not null)
            Target(_track, now);
        else if (_envelope is not null)
            TargetEnvelope(_envelope, now);
        float follow = 1f - (float)Math.Exp(-delta * FollowRate);
        for (int i = 0; i < _current.Length; i++) _current[i] += (_target[i] - _current[i]) * follow;
        Apply();
    }

    private void TargetEnvelope(float[] envelope, double now)
    {
        Array.Clear(_target);
        if (envelope.Length == 0) return;
        double f = now * EnvelopeFps;
        int idx = Math.Clamp((int)f, 0, envelope.Length - 1);
        int next = Math.Min(idx + 1, envelope.Length - 1);
        float frac = (float)(f - idx);
        float amp = envelope[idx] + (envelope[next] - envelope[idx]) * frac;
        int jaw = _mixer?.IndexOf(ShapeName) ?? 0;
        if (jaw >= 0 && jaw < _target.Length)
            _target[jaw] = Math.Clamp(amp * EnvelopeJawScale, 0f, 0.65f);
    }

    private static float[]? BuildAudioEnvelope(AudioStream? stream)
    {
        if (stream is not AudioStreamWav wav) return null;
        var data = wav.Data;
        if (data is null || data.Length < 4 || wav.MixRate <= 0) return null;
        int channels = wav.Stereo ? 2 : 1;
        int bytesPerSample = wav.Format switch
        {
            AudioStreamWav.FormatEnum.Format8Bits => 1,
            AudioStreamWav.FormatEnum.Format16Bits => 2,
            _ => 0,
        };
        if (bytesPerSample == 0) return null;
        int frameBytes = bytesPerSample * channels;
        int totalFrames = data.Length / frameBytes;
        if (totalFrames <= 0) return null;

        int framesPerBucket = Math.Max(1, (int)(wav.MixRate / EnvelopeFps));
        int bucketCount = Math.Max(1, (totalFrames + framesPerBucket - 1) / framesPerBucket);
        var env = new float[bucketCount];
        float peak = 0.001f;

        for (int b = 0; b < bucketCount; b++)
        {
            int start = b * framesPerBucket;
            int end = Math.Min(totalFrames, start + framesPerBucket);
            double sumSq = 0.0;
            int count = 0;
            for (int f = start; f < end; f += 2)
            {
                int off = f * frameBytes;
                float sample = bytesPerSample == 2
                    ? (short)(data[off] | (data[off + 1] << 8)) / 32768f
                    : ((sbyte)data[off]) / 128f;
                sumSq += sample * sample;
                count++;
            }
            float rms = count > 0 ? MathF.Sqrt((float)(sumSq / count)) : 0f;
            env[b] = rms;
            if (rms > peak) peak = rms;
        }

        float invPeak = 1f / MathF.Max(peak, 0.02f);
        for (int i = 0; i < env.Length; i++)
        {
            float n = Math.Clamp(env[i] * invPeak, 0f, 1f);
            env[i] = n < 0.08f ? 0f : Math.Clamp(MathF.Pow(n, 0.72f) * 0.92f, 0f, 0.95f);
        }
        return env;
    }

    private void Target(LipTrack track, double now)
    {
        if (_mixer is null || track.DrivingSlots != _mixer.SlotCount)
        {
            Array.Clear(_target);
            int jaw = _mixer?.IndexOf(ShapeName) ?? 0;
            if (jaw >= 0) _target[jaw] = track.JawOpen(now);
            return;
        }
        Span<float> slots = track.SlotCount <= 128 ? stackalloc float[track.SlotCount] : new float[track.SlotCount];
        track.Sample(now, slots);
        _mixer.Mix(slots, track.DrivingSlots, _target);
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

    private void Build(Node3D npc, ILipMorphTable? table)
    {
        try { BuildInner(npc, table); }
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

    private void BuildInner(Node3D npc, ILipMorphTable? table)
    {
        var meshes = new List<MeshInstance3D>();
        CollectFaceMeshes(npc, meshes);
        if (BuildMorphs(npc, meshes, table)) return;
        GD.Print($"[Lips] {npc.Name}: no tri morphs fitted among {meshes.Count} face part(s); mouth not driven.");
    }

    private sealed class FittedShapeTarget(FittedPart part, int[] triIndex) : IShapeTarget
    {
        public Vector3[] Build(int surface, int shape, Vector3[] vertices) =>
            FittedTarget(part, surface, triIndex[shape], vertices);
    }

    private sealed record TriSource(byte[] Bytes, float[] Positions);

    private sealed record FittedPart(MeshInstance3D Mesh, TriMorphFile Tri, NifFaceGenSupport.TriVertexMap[] Maps);

    internal const int TriCapacity = 64;
    private static readonly BoundedLru<string, TriSource> TriSources = new(TriCapacity, StringComparer.OrdinalIgnoreCase);

    private bool BuildMorphs(Node3D npc, List<MeshInstance3D> meshes, ILipMorphTable? table)
    {
        var fitted = new List<FittedPart>();
        var built = new List<(MeshInstance3D Mesh, ArrayMesh Result)>();
        try
        {
            foreach (var mesh in meshes)
            {
                if (ResolveTriPath(mesh.Name.ToString()) is not { } triPath) continue;
                if (FitPart(mesh, triPath) is not { } part)
                {
                    GD.Print($"[Lips] {mesh.Name} did not fit {triPath}; skipping part.");
                    continue;
                }
                fitted.Add(part);
            }
            if (!fitted.Any(f => IsNamed(f.Mesh, "Head"))) return false;
            var available = new HashSet<string>(fitted.SelectMany(f => f.Tri.MorphNames), StringComparer.Ordinal);
            LipMorphMixer? mixer = null;
            string[] morphs;
            if (table is not null)
            {
                mixer = new LipMorphMixer(available, table);
                int jaw = mixer.IndexOf(ShapeName);
                if (mixer.Morphs.Count == 0 || jaw < 0) return false;
                morphs = mixer.Morphs.ToArray();
            }
            else
            {
                if (!available.Contains(ShapeName)) return false;
                morphs = [ShapeName];
            }
            foreach (var part in fitted)
            {
                var triIndex = morphs.Select(part.Tri.IndexOf).ToArray();
                var result = JawShapeMesh.Build((ArrayMesh)part.Mesh.Mesh, morphs, new FittedShapeTarget(part, triIndex));
                if (result is null) return false;
                built.Add((part.Mesh, result));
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
            GD.Print(mixer is not null
                ? $"[Lips] {npc.Name}: {morphs.Length} head morphs on {string.Join(", ", fitted.Select(f => f.Mesh.Name))}; {mixer.SlotsDriving}/{mixer.SlotCount} lip slots drive them."
                : $"[Lips] {npc.Name}: {ShapeName} tri morph on {string.Join(", ", fitted.Select(f => f.Mesh.Name))}.");
            return true;
        }
        finally
        {
            foreach (var (_, result) in built) result.Dispose();
            foreach (var entry in fitted) entry.Tri.Dispose();
        }
    }

    private static string? ResolveTriPath(string partName)
    {
        if (HeadMorphSources.TriPathFor(partName) is { } direct) return direct;
        string trimmed = StripNumericSuffix(partName);
        if (!string.Equals(trimmed, partName, StringComparison.Ordinal)
            && HeadMorphSources.TriPathFor(trimmed) is { } trimmedMatch)
            return trimmedMatch;

        const string assets = "Meshes/Actors/Character/CharacterAssets/";
        bool isFemale = trimmed.Contains("Female", StringComparison.OrdinalIgnoreCase);
        if (trimmed.Contains("Head", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Contains("Rear", StringComparison.OrdinalIgnoreCase))
            return assets + (isFemale ? "BaseFemaleHead.tri" : "BaseMaleHead.tri");
        if (trimmed.Contains("Mouth", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Contains("Shadow", StringComparison.OrdinalIgnoreCase))
            return assets + (isFemale ? "FaceParts/FemaleMouth.tri" : "FaceParts/MouthHuman.tri");
        return null;
    }

    private static string StripNumericSuffix(string name)
    {
        int sep = name.LastIndexOf('_');
        if (sep <= 0 || sep >= name.Length - 1) return name;
        for (int i = sep + 1; i < name.Length; i++)
            if (!char.IsAsciiDigit(name[i])) return name;
        return name[..sep];
    }

    private static bool IsNamed(MeshInstance3D mesh, string part) => mesh.Name.ToString().Contains(part, StringComparison.OrdinalIgnoreCase);

    private static FittedPart? FitPart(MeshInstance3D mesh, string triPath)
    {
        if (LoadTri(triPath) is not { } source) return null;
        var array = (ArrayMesh)mesh.Mesh;
        var maps = new NifFaceGenSupport.TriVertexMap[array.GetSurfaceCount()];
        for (int s = 0; s < maps.Length; s++)
        {
            using var surfaceArrays = array.SurfaceGetArrays(s);
            Vector3[] verts;
            using (var vertVar = surfaceArrays[(int)Mesh.ArrayType.Vertex])
                verts = vertVar.AsVector3Array();
            var map = NifFaceGenSupport.TryBuildTriVertexMap(verts, source.Positions);
            if (map is null) return null;
            maps[s] = map;
        }
        return new FittedPart(mesh, TriMorphFile.Read(source.Bytes), maps);
    }

    private static Vector3[] FittedTarget(FittedPart part, int surface, int triIndex, Vector3[] vertices)
    {
        if (triIndex < 0) return vertices;
        var map = part.Maps[surface];
        if (map.SourceVertex.Length != vertices.Length) return vertices;
        var deltas = part.Tri.Deltas(triIndex, WorldScale.Fo4UnitsPerMeter);
        int ax = map.Axis[0], ay = map.Axis[1], az = map.Axis[2];
        int sx = map.Sign[0], sy = map.Sign[1], sz = map.Sign[2];
        float maxSq = MaxLipDeltaMeters * MaxLipDeltaMeters;
        var target = new Vector3[vertices.Length];
        for (int v = 0; v < target.Length; v++)
        {
            int src = map.SourceVertex[v] * 3;
            if (src + 2 >= deltas.Length) { target[v] = vertices[v]; continue; }
            float dx = sx * deltas[src + ax];
            float dy = sy * deltas[src + ay];
            float dz = sz * deltas[src + az];
            if (!float.IsFinite(dx) || !float.IsFinite(dy) || !float.IsFinite(dz)) { target[v] = vertices[v]; continue; }
            float lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq > maxSq)
            {
                float scale = MaxLipDeltaMeters / MathF.Sqrt(lenSq);
                dx *= scale;
                dy *= scale;
                dz *= scale;
            }
            target[v] = vertices[v] + new Vector3(dx, dy, dz);
        }
        return target;
    }

    private static TriSource? LoadTri(string path)
    {
        var session = GameLoader.SessionId;
        if (TriSources.TryGet(session, path, out var cached)) return cached;
        try
        {
            var bytes = TextureService.FindNifData(path)?.Read();
            if (bytes is null || bytes.Length == 0)
            {
                bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
                if (lockHere) GameLoader.EnvLifetime.EnterReadLock();
                try
                {
                    if (GameLoader.HasLoadOrder)
                        bytes = GameLoader.RadicleArchives.Read(path);
                }
                finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
            }
            if (bytes is null || bytes.Length == 0) return null;
            using var tri = TriMorphFile.Read(bytes);
            var source = new TriSource(bytes, tri.Positions(WorldScale.Fo4UnitsPerMeter));
            TriSources.Set(session, path, source);
            return source;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException)
        {
            GD.PushWarning($"[Lips] {path} is not a usable tri file ({e.Message}); mouth not driven.");
            return null;
        }
    }

    private static bool IsFacePart(StringName name)
    {
        string text = name.ToString();
        return FaceParts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase))
            && !SkippedParts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    private static void CollectFaceMeshes(Node node, List<MeshInstance3D> output)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is MeshInstance3D mesh && mesh.Mesh is ArrayMesh && IsFacePart(mesh.Name))
                output.Add(mesh);
            CollectFaceMeshes(child, output);
        }
    }
}
