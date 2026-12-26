using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Eye;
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

    private readonly List<(MeshInstance3D Mesh, ulong Built)> _targets = new();
    private LipTrack? _track;
    private float[]? _envelope;
    private AudioStreamPlayer3D? _player;
    private AudioStreamPlayer? _player2D;
    private const double EnvelopeFps = 30.0;
    private bool _built;
    private ILipMorphTable? _builtTable;
    private Node3D? _builtNpc;
    private LipMorphMixer? _mixer;
    private FaceEmotionBlend _emotion = FaceEmotionBlend.None;
    private readonly FaceAnimState _faceAnim = new();
    private float[] _emotionScratch = new float[FaceAnimState.ChannelCount];
    private float[] _extraEmotionStart = [];
    private float[] _extraEmotionTarget = [];
    private float[] _extraEmotionCurrent = [];
    private float[] _current = new float[1];
    private float[] _target = new float[1];
    private float[] _applied = new float[1];
    private float[] _rest = [];
    private bool[] _lipOwned = [];
    private string[] _shapeNames = [];
    private ulong[] _builtFaces = [];
    private readonly List<(string MorphName, float Weight)> _wrinkleScratch = new();
    private float _appliedWrinkle = -1f;

    public override void _Ready()
    {
        base._Ready();
        SetProcess(false);
    }

    // Invariant: built with the lip table, so a later line keeps the same shape order and the values already set.
    public void BuildFace(Node3D npc)
    {
        if (_track is null && _envelope is null && NeedsBuild(null, false, npc)) Rebuild(npc, RadicleLipMorphTable.Instance);
    }

    public void Begin(LipAnimation? lip, AudioStreamPlayer3D player, Node3D npc) =>
        Begin(lip, player, null, npc);

    public void Begin(LipAnimation? lip, AudioStreamPlayer3D? player3D, AudioStreamPlayer? player2D, Node3D npc) =>
        Begin(lip, player3D, player2D, npc, FaceEmotionBlend.None);

    public void Begin(LipAnimation? lip, AudioStreamPlayer3D? player3D, AudioStreamPlayer? player2D, Node3D npc, FaceEmotionBlend emotion)
    {
        End();
        _emotion = emotion ?? FaceEmotionBlend.None;
        bool hasLip = HasLip(lip);
        var envelope = hasLip ? null : BuildAudioEnvelope(StreamOf(player3D, player2D));
        if (!hasLip && envelope is null) return;
        ILipMorphTable? table = TableFor(lip, hasLip);
        if (NeedsBuild(table, hasLip, npc)) Rebuild(npc, table);
        SyncFaceAnimEmotion(0f);
        if (_targets.Count == 0) return;
        Activate(lip, hasLip, envelope, player3D, player2D);
    }

    private static bool HasLip(LipAnimation? lip) => lip is not null && lip.FrameCount > 0;

    private static AudioStream? StreamOf(AudioStreamPlayer3D? player3D, AudioStreamPlayer? player2D) =>
        player3D?.Stream ?? player2D?.Stream;

    private static ILipMorphTable? TableFor(LipAnimation? lip, bool hasLip) =>
        !hasLip ? null : lip!.FaceMorphCount > 0 ? (ILipMorphTable)LipFaceMorphTable.Instance : RadicleLipMorphTable.Instance;

    private bool NeedsBuild(ILipMorphTable? table, bool hasLip, Node3D npc) =>
        !_built
        || (hasLip && !ReferenceEquals(_builtTable, table))
        || !ReferenceEquals(_builtNpc, npc)
        || (_targets.Count == 0 ? !_builtFaces.SequenceEqual(FaceIds(npc)) : TargetsStale(npc));

    private bool TargetsStale(Node3D npc) =>
        _targets.Any(t => !HoldsBuiltMesh(t) || !npc.IsAncestorOf(t.Mesh));

    private static ulong[] FaceIds(Node3D npc)
    {
        var meshes = new List<MeshInstance3D>();
        CollectFaceMeshes(npc, meshes);
        return meshes.Select(m => m.Mesh.GetInstanceId()).ToArray();
    }

    private static bool HoldsBuiltMesh((MeshInstance3D Mesh, ulong Built) target) =>
        GodotObject.IsInstanceValid(target.Mesh) && target.Mesh.Mesh?.GetInstanceId() == target.Built;

    private void Rebuild(Node3D npc, ILipMorphTable? table)
    {
        _targets.Clear();
        _mixer = null;
        SetShapes(1);
        _built = true;
        _builtTable = table;
        _builtNpc = npc;
        _shapeNames = [];
        Build(npc, table);
        _builtFaces = FaceIds(npc);
    }

    private void Activate(LipAnimation? lip, bool hasLip, float[]? envelope, AudioStreamPlayer3D? player3D, AudioStreamPlayer? player2D)
    {
        CaptureRest();
        _track = hasLip ? new LipTrack(lip!) : null;
        _envelope = envelope;
        _player = player3D;
        _player2D = player2D;
        SetProcess(true);
    }

    public void End()
    {
        bool running = _track is not null || _envelope is not null;
        _track = null;
        _envelope = null;
        _player = null;
        _player2D = null;
        if (!GodotObject.IsInstanceValid(this)) return;
        SetProcess(false);
        if (running) RestoreRest();
    }

    private void CaptureRest()
    {
        if (_rest.Length != _current.Length) _rest = new float[_current.Length];
        if (_lipOwned.Length != _current.Length) _lipOwned = new bool[_current.Length];
        if (_applied.Length != _current.Length) _applied = new float[_current.Length];
        for (int i = 0; i < _current.Length; i++) _lipOwned[i] = IsLipOwned(i);
        for (int i = 0; i < _current.Length; i++)
        {
            float rest = ReadRest(i);
            _rest[i] = rest;
            _applied[i] = rest;
            _current[i] = rest;
        }
        _appliedWrinkle = -1f;
    }

    private bool IsLipOwned(int index)
    {
        if (_mixer is null) return index == 0;
        for (int slot = 0; slot < _mixer.SlotCount; slot++)
        {
            if (_mixer.Drives(slot, index)) return true;
        }
        return false;
    }

    private float ReadRest(int index)
    {
        foreach (var target in _targets)
        {
            if (HoldsBuiltMesh(target)) return target.Mesh.GetBlendShapeValue(index);
        }
        return 0f;
    }

    private void RestoreRest()
    {
        for (int i = 0; i < _current.Length; i++)
            _current[i] = i < _rest.Length ? _rest[i] : 0f;
        RestoreSwapped();
        Apply();
    }

    private void RestoreSwapped()
    {
        foreach (var target in _targets)
        {
            if (HoldsBuiltMesh(target) || !GodotObject.IsInstanceValid(target.Mesh)) continue;
            for (int i = 0; i < _shapeNames.Length && i < _rest.Length; i++)
            {
                if (_applied[i] == _rest[i]) continue;
                int index = target.Mesh.FindBlendShapeByName(_shapeNames[i]);
                if (index >= 0) target.Mesh.SetBlendShapeValue(index, _rest[i]);
            }
        }
    }

    public override void _Process(double delta)
    {
        if (!_targets.All(HoldsBuiltMesh))
        {
            _built = false;
            End();
            return;
        }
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
        _faceAnim.Step((float)delta, isSpeaking: true);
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
        if (_mixer is not null)
        {
            if (_faceAnim.IsEmotionTransitioning)
                ApplyFaceAnimEmotionToTarget(_target);
            else
                _emotion.ApplyTo(_mixer.Morphs, _target);
        }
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
            ApplyEmotionToTarget(jaw >= 0);
            return;
        }
        Span<float> slots = track.SlotCount <= 128 ? stackalloc float[track.SlotCount] : new float[track.SlotCount];
        track.Sample(now, slots);
        if (_faceAnim.IsEmotionTransitioning)
        {
            _mixer.MixWith(slots, track.DrivingSlots, _target, FaceEmotionBlend.None);
            ApplyFaceAnimEmotionToTarget(_target);
        }
        else
        {
            _mixer.MixWith(slots, track.DrivingSlots, _target, _emotion);
        }
    }

    private void ApplyEmotionToTarget(bool hasJaw)
    {
        if (_mixer is not null)
        {
            if (_faceAnim.IsEmotionTransitioning)
                ApplyFaceAnimEmotionToTarget(_target);
            else
                _emotion.ApplyTo(_mixer.Morphs, _target);
            return;
        }
        if (!hasJaw) return;
        int jaw = 0;
        _emotion.ApplyTo([ShapeName], new Span<float>(_target, jaw, 1));
    }

    private void ApplyFaceAnimEmotionToTarget(float[] target)
    {
        var emotionLayer = _faceAnim.EmotionLayer;
        int emotionCount = Math.Min(target.Length, emotionLayer.Length);
        for (int i = 0; i < emotionCount; i++)
        {
            float weight = emotionLayer[i];
            if (weight > 0f) target[i] = Math.Clamp(target[i] + weight, 0f, 1f);
        }
        if (target.Length <= emotionLayer.Length || _extraEmotionStart.Length == 0) return;
        int extraCount = Math.Min(target.Length - emotionLayer.Length, _extraEmotionStart.Length);
        if (_extraEmotionCurrent.Length < extraCount) _extraEmotionCurrent = new float[extraCount];
        FaceAnimState.LerpExtraChannels(
            _extraEmotionStart.AsSpan(0, extraCount),
            _extraEmotionTarget.AsSpan(0, extraCount),
            _faceAnim.EmotionTransitionProgress,
            _extraEmotionCurrent.AsSpan(0, extraCount));
        for (int j = 0; j < extraCount; j++)
        {
            float weight = _extraEmotionCurrent[j];
            if (weight > 0f)
            {
                int idx = emotionLayer.Length + j;
                target[idx] = Math.Clamp(target[idx] + weight, 0f, 1f);
            }
        }
    }

    private void Apply()
    {
        bool anyChanged = false;
        for (int i = 0; i < _current.Length; i++)
        {
            if (_current[i] == _applied[i]) continue;
            _applied[i] = _current[i];
            anyChanged = true;
            foreach (var target in _targets)
                if (HoldsBuiltMesh(target)) target.Mesh.SetBlendShapeValue(i, _current[i]);
        }
        if (anyChanged) UpdateWrinkleWeights();
    }

    private void UpdateWrinkleWeights()
    {
        if (_shapeNames.Length == 0 || _targets.Count == 0) return;
        _wrinkleScratch.Clear();
        int count = Math.Min(_shapeNames.Length, _current.Length);
        for (int i = 0; i < count; i++)
        {
            if (_current[i] != 0f)
                _wrinkleScratch.Add((_shapeNames[i], _current[i]));
        }
        float wrinkle = FaceGenWrinkleWeights.ApplyMorphs(_wrinkleScratch, null, Span<float>.Empty);
        if (MathF.Abs(wrinkle - _appliedWrinkle) < 0.001f) return;
        _appliedWrinkle = wrinkle;
        foreach (var target in _targets)
        {
            if (HoldsBuiltMesh(target) && IsNamed(target.Mesh, "Head"))
                ActorFaceExpression.ApplyWrinkleWeight(target.Mesh, wrinkle);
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

    public bool IsActive => _track is not null || _envelope is not null;

    public FaceAnimState FaceAnim => _faceAnim;

    public int EmotionMorphCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _shapeNames.Length; i++)
                if (FaceEmotionBlend.MatchesAnyEmotion(_shapeNames[i])) count++;
            return count;
        }
    }

    public void SetEmotion(FaceEmotionBlend emotion, bool persistOnEnd = false, float transitionSeconds = 0f)
    {
        _emotion = emotion ?? FaceEmotionBlend.None;
        SyncFaceAnimEmotion(transitionSeconds);
        if (!persistOnEnd) return;
        for (int i = 0; i < _rest.Length && i < _shapeNames.Length; i++)
        {
            if (FaceEmotionBlend.MatchesAnyEmotion(_shapeNames[i]))
                _rest[i] = _emotion.WeightFor(_shapeNames[i]);
        }
    }

    private void SyncFaceAnimEmotion(float transitionSeconds)
    {
        Array.Clear(_emotionScratch, 0, _emotionScratch.Length);
        int baseCount = Math.Min(_shapeNames.Length, _emotionScratch.Length);
        for (int i = 0; i < baseCount; i++)
            _emotionScratch[i] = _emotion.WeightFor(_shapeNames[i]);

        int extraCount = Math.Max(0, _shapeNames.Length - _emotionScratch.Length);
        if (extraCount == 0)
        {
            _extraEmotionStart = [];
            _extraEmotionTarget = [];
            _extraEmotionCurrent = [];
        }
        else
        {
            var nextStart = new float[extraCount];
            var nextTarget = new float[extraCount];
            float prevProgress = _faceAnim.EmotionTransitionProgress;
            int prevCopy = Math.Min(extraCount, Math.Min(_extraEmotionStart.Length, _extraEmotionTarget.Length));
            if (prevCopy > 0)
                FaceAnimState.LerpExtraChannels(
                    _extraEmotionStart.AsSpan(0, prevCopy),
                    _extraEmotionTarget.AsSpan(0, prevCopy),
                    prevProgress,
                    nextStart.AsSpan(0, prevCopy));
            for (int j = 0; j < extraCount; j++)
                nextTarget[j] = _emotion.WeightFor(_shapeNames[_emotionScratch.Length + j]);
            _extraEmotionStart = nextStart;
            _extraEmotionTarget = nextTarget;
            if (_extraEmotionCurrent.Length < extraCount) _extraEmotionCurrent = new float[extraCount];
        }

        _faceAnim.SetEmotionTarget(_emotionScratch, transitionSeconds);
    }

    public void InvalidateAppliedState()
    {
        Array.Fill(_applied, float.NaN);
        _appliedWrinkle = -1f;
    }

    private void SetShapes(int count)
    {
        _current = new float[count];
        _target = new float[count];
        _applied = new float[count];
        _rest = new float[count];
        _lipOwned = new bool[count];
        _appliedWrinkle = -1f;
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

    private sealed class TriSource(string[] morphNames, Dictionary<string, int> morphIndices, float[] positions, float[][] deltas)
    {
        public string[] MorphNames { get; } = morphNames;
        public float[] Positions { get; } = positions;
        public float[][] Deltas { get; } = deltas;

        public int IndexOf(string name) => morphIndices.TryGetValue(name, out int idx) ? idx : -1;
    }

    private sealed record FittedPart(MeshInstance3D Mesh, string TriPath, TriSource Tri, NifFaceGenSupport.TriVertexMap[] Maps);

    internal const int TriCapacity = 64;
    private const int VertexMapCacheCapacity = 256;
    private const int BuiltMorphMeshCapacity = 64;
    private static readonly BoundedLru<string, TriSource> TriSources = new(TriCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLru<string, NifFaceGenSupport.TriVertexMap[]?> VertexMapCache = new(VertexMapCacheCapacity, StringComparer.Ordinal);
    private static readonly BoundedLru<string, ArrayMesh> BuiltMorphMeshes = new(BuiltMorphMeshCapacity, StringComparer.Ordinal);

    private string[] UnionMorphs(IReadOnlyList<string> lipMorphs, HashSet<string> available)
    {
        var ordered = new List<string>(lipMorphs);
        foreach (string morph in available.OrderBy(m => m, StringComparer.Ordinal))
        {
            if (FaceEmotionBlend.MatchesAnyEmotion(morph) && !ordered.Contains(morph))
                ordered.Add(morph);
        }
        return ordered.ToArray();
    }

    private string[] IncludeEmotionMorphs(string[] baseMorphs, HashSet<string> available) =>
        UnionMorphs(baseMorphs, available);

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
                morphs = UnionMorphs(mixer.Morphs, available);
            }
            else
            {
                if (!available.Contains(ShapeName)) return false;
                morphs = IncludeEmotionMorphs([ShapeName], available);
            }
            string morphSig = string.Join('|', morphs);
            int session = GameLoader.SessionId;
            foreach (var part in fitted)
            {
                var sourceMesh = (ArrayMesh)part.Mesh.Mesh;
                string meshCacheKey = $"{sourceMesh.GetRid().Id}:{part.TriPath}:{morphSig}";
                if (BuiltMorphMeshes.TryGet(session, meshCacheKey, out var cachedMesh)
                    && cachedMesh is not null && GodotObject.IsInstanceValid(cachedMesh))
                {
                    built.Add((part.Mesh, cachedMesh));
                    continue;
                }
                var triIndex = morphs.Select(part.Tri.IndexOf).ToArray();
                var result = JawShapeMesh.Build(sourceMesh, morphs, new FittedShapeTarget(part, triIndex));
                if (result is null) return false;
                BuiltMorphMeshes.Set(session, meshCacheKey, result);
                built.Add((part.Mesh, result));
            }
            for (int i = 0; i < built.Count; i++)
            {
                var (mesh, result) = built[i];
                mesh.Mesh = result;
                _targets.Add((mesh, result.GetInstanceId()));
            }
            built.Clear();
            if (mixer is not null) mixer.EnsureMorphs(morphs);
            _mixer = mixer ?? new LipMorphMixer(morphs);
            SetShapes(morphs.Length);
            _shapeNames = morphs;
            GD.Print(mixer is not null
                ? $"[Lips] {npc.Name}: {morphs.Length} head morphs on {string.Join(", ", fitted.Select(f => f.Mesh.Name))}; {mixer.SlotsDriving}/{mixer.SlotCount} lip slots drive them."
                : $"[Lips] {npc.Name}: {ShapeName} tri morph on {string.Join(", ", fitted.Select(f => f.Mesh.Name))}.");
            return true;
        }
        finally
        {
            built.Clear();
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
        var array = JawShapeMesh.Unsculpted((ArrayMesh)mesh.Mesh);
        int session = GameLoader.SessionId;
        string mapKey = $"{array.GetRid().Id}:{triPath}";
        if (VertexMapCache.TryGet(session, mapKey, out var cachedMaps))
            return cachedMaps is null ? null : new FittedPart(mesh, triPath, source, cachedMaps);
        var maps = new NifFaceGenSupport.TriVertexMap[array.GetSurfaceCount()];
        for (int s = 0; s < maps.Length; s++)
        {
            using var surfaceArrays = array.SurfaceGetArrays(s);
            Vector3[] verts;
            using (var vertVar = surfaceArrays[(int)Mesh.ArrayType.Vertex])
                verts = vertVar.AsVector3Array();
            var map = NifFaceGenSupport.TryBuildTriVertexMap(verts, source.Positions);
            if (map is null)
            {
                VertexMapCache.Set(session, mapKey, null);
                return null;
            }
            maps[s] = map;
        }
        VertexMapCache.Set(session, mapKey, maps);
        return new FittedPart(mesh, triPath, source, maps);
    }

    private static Vector3[] FittedTarget(FittedPart part, int surface, int triIndex, Vector3[] vertices)
    {
        if (triIndex < 0) return vertices;
        var map = part.Maps[surface];
        if (map.SourceVertex.Length != vertices.Length) return vertices;
        var deltas = part.Tri.Deltas[triIndex];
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
            var morphNames = tri.MorphNames.ToArray();
            var morphIndices = new Dictionary<string, int>(morphNames.Length, StringComparer.Ordinal);
            var deltas = new float[morphNames.Length][];
            for (int i = 0; i < morphNames.Length; i++)
            {
                morphIndices[morphNames[i]] = i;
                deltas[i] = tri.Deltas(i, WorldScale.Fo4UnitsPerMeter);
            }
            var source = new TriSource(morphNames, morphIndices, tri.Positions(WorldScale.Fo4UnitsPerMeter), deltas);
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
