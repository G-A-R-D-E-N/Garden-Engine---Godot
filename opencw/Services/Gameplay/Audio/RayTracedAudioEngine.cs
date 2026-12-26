using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth.Services.Audio;

public readonly struct TracedEmitterDebugRow
{
    public string Name { get; init; }
    public AudioRayPriority Priority { get; init; }
    public float DistanceMeters { get; init; }
    public float VolumeOffsetDb { get; init; }
    public float CutoffHz { get; init; }
    public float Occlusion01 { get; init; }
    public float Diffraction01 { get; init; }
    public int WallHits { get; init; }
    public AcousticMaterialKind Material { get; init; }
}

public sealed class RayTracedAudioEngine
{
    public static RayTracedAudioEngine Shared { get; } = new();

    private const float MaxEnvironmentRayMeters = 45f;
    private const float TeleportSnapDistanceSq = 64f;
    private const float MaxDiffractionOffsetMeters = 1.25f;
    private const float EmitterSmoothTauSeconds = 0.085f;
    private const float PositionSmoothTauSeconds = 0.11f;
    private const int MaxDebugRows = 12;
    private const double FrameBudgetGuardMs = 0.26;
    private const double EnvBudgetGuardMs = 0.16;
    private static readonly DynamicRoomEstimate DefaultOpenRoomEstimate =
        new(1f, 30f, 0f, 0.9f, 0.9f, 0.5f, 0.1f, 0f, new ReverbMix(0.05f, 0.85f, 0.5f, 0f, 1f, 10f));

    private sealed class EmitterEntry
    {
        public ulong InstanceId;
        public string CachedName = string.Empty;
        public AudioStreamPlayer3D Voice = null!;
        public float Lift;
        public OcclusionProfile Profile;
        public AudioRayPriority Priority;
        public float BaseVolumeDb, LastAppliedVolumeDb, OpenCutoffHz, OpenFilterDb;
        public Vector3 RestLocalPosition, CurrentLocalOffset, TargetLocalOffset;
        public float CurrentVolumeOffsetDb, TargetVolumeOffsetDb;
        public float CurrentCutoffHz, TargetCutoffHz, CurrentFilterDb, TargetFilterDb;
        public float CurrentOcclusion01, TargetOcclusion01, CurrentDiffraction01, TargetDiffraction01;
        public int WallHits;
        public AcousticMaterialKind DominantMaterial;
        public float ElapsedSinceTrace, LastDistanceMeters;
        public NumVec3 LastListenerPos, LastSourcePos;
        public bool HasTrace, Overridden;
    }

    private readonly List<EmitterEntry> _emitters = new(64);
    private readonly Dictionary<ulong, int> _indexById = new(64);
    private readonly AcousticRayCaster _rayCaster = new();
    private readonly AcousticRayHit[] _envFirstHits = new AcousticRayHit[32];
    private readonly AcousticRayHit[] _envValidScratch = new AcousticRayHit[32];
    private readonly TracedEmitterDebugRow[] _debugRows = new TracedEmitterDebugRow[MaxDebugRows];
    private readonly int[] _candidateIndices = new int[128];
    private readonly float[] _candidateScores = new float[128];

    private int _envRayCursor, _debugRowCount, _lastRaysCast;
    private uint _envValidMask;
    private int _sessionId = -1;
    private bool _hasListener, _envForceSnap = true;
    private Vector3 _lastListenerPos;
    private SpatialAudioMode _appliedMode = SpatialAudioMode.RayTraced;
    private DynamicRoomEstimate _roomEstimate = DefaultOpenRoomEstimate;
    private float _emaCostMs, _peakCostMs, _lastFrameCostMs, _busSyncClock;

    public bool IsEnvironmentTracingActive => _appliedMode == SpatialAudioMode.RayTraced && _envValidMask != 0;
    public float ListenerOpenSkyRatio => _roomEstimate.OpenSkyRatio;
    public float ListenerShelterFactor => _roomEstimate.ShelterFactor;
    public float EstimatedRt60Seconds => _roomEstimate.Rt60Seconds;
    public ReadOnlySpan<TracedEmitterDebugRow> DebugRows => _debugRows.AsSpan(0, _debugRowCount);

    private bool _hasUntracedEmitter;
    private bool _tracingUnavailable;
    private bool _hasAnyUntracedRegistered;
    public bool HasUntracedEmitter => _hasUntracedEmitter;

    public bool HasPendingTrace(bool hasListener) =>
        hasListener && OcclusionSettingsLive.Mode != SpatialAudioMode.Off
        && (_hasUntracedEmitter || ((_tracingUnavailable || _hasAnyUntracedRegistered) && HasAnyUntracedPlayingEmitter()));

    public bool Register(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile, AudioRayPriority priority = AudioRayPriority.Tier2Standard)
    {
        if (!GodotObject.IsInstanceValid(voice)) return false;
        string bus = voice.Bus.ToString();
        if (!AudioSpatialPolicy.TryValidateEmitter(AudioSpatialClass.DiegeticWorld, bus, true, out var reason))
        {
            GD.PushWarning($"[Audio] rejected ray-trace registration for {voice.Name}: {reason}");
            return false;
        }
        ulong id = voice.GetInstanceId();
        if (_indexById.TryGetValue(id, out int existingIdx))
        {
            var existing = _emitters[existingIdx];
            existing.Lift = lift;
            existing.Profile = profile;
            if (priority < existing.Priority) existing.Priority = priority;
            existing.HasTrace = false;
            _hasUntracedEmitter = true;
            _hasAnyUntracedRegistered = true;
            return true;
        }
        float openHz = voice.AttenuationFilterCutoffHz > 0f ? voice.AttenuationFilterCutoffHz : 5000f;
        var entry = new EmitterEntry
        {
            InstanceId = id,
            CachedName = voice.Name.ToString(),
            Voice = voice,
            Lift = lift,
            Profile = profile,
            Priority = priority,
            BaseVolumeDb = voice.VolumeDb,
            LastAppliedVolumeDb = voice.VolumeDb,
            OpenCutoffHz = openHz,
            OpenFilterDb = voice.AttenuationFilterDb,
            RestLocalPosition = voice.Position,
            CurrentCutoffHz = openHz,
            TargetCutoffHz = openHz,
            CurrentFilterDb = voice.AttenuationFilterDb,
            TargetFilterDb = voice.AttenuationFilterDb,
            ElapsedSinceTrace = 10f,
        };
        _indexById[id] = _emitters.Count;
        _emitters.Add(entry);
        _hasUntracedEmitter = true;
        _hasAnyUntracedRegistered = true;
        voice.TreeExited += () => Unregister(id);
        return true;
    }

    public void Unregister(ulong instanceId)
    {
        if (!_indexById.Remove(instanceId, out int idx)) return;
        int last = _emitters.Count - 1;
        if (idx < last)
        {
            var moved = _emitters[last];
            _emitters[idx] = moved;
            _indexById[moved.InstanceId] = idx;
        }
        _emitters.RemoveAt(last);
    }

    public void SetBaseVolumeDb(AudioStreamPlayer3D? voice, float baseVolumeDb)
    {
        if (voice is null || !GodotObject.IsInstanceValid(voice)) return;
        if (!_indexById.TryGetValue(voice.GetInstanceId(), out int idx)) return;
        var e = _emitters[idx];
        e.BaseVolumeDb = baseVolumeDb;
        if (!e.Overridden) return;
        e.LastAppliedVolumeDb = voice.VolumeDb = AttenuatedDb(e, (float)AcousticSpaceState.Shared.ExteriorWeatherAttenuationDb);
    }

    public bool ShiftBaseVolumeDb(AudioStreamPlayer3D voice, float change)
    {
        if (!_indexById.TryGetValue(voice.GetInstanceId(), out int idx) || !_emitters[idx].Overridden) return false;
        SetBaseVolumeDb(voice, _emitters[idx].BaseVolumeDb + change);
        return true;
    }

    public void OnSceneOrTeleportReset()
    {
        _rayCaster.ClearMaterialCache();
        _hasListener = false;
        _envRayCursor = 0;
        _envValidMask = 0;
        _envForceSnap = true;
        _roomEstimate = DefaultOpenRoomEstimate;
        for (int i = 0; i < _emitters.Count; i++) _emitters[i].HasTrace = false;
        _hasAnyUntracedRegistered = _emitters.Count > 0;
        _hasUntracedEmitter = HasAnyUntracedPlayingEmitter();
    }

    public void Tick(PhysicsDirectSpaceState3D? space, Vector3 listenerPos, float deltaSeconds, float precipExposure01 = 1f, bool hasListener = true)
    {
        long startTick = Stopwatch.GetTimestamp();
        int raysCast = 0;
        SyncSessionAndBuses(deltaSeconds);

        var mode = OcclusionSettingsLive.Mode;
        var quality = OcclusionSettingsLive.Quality;
        if (mode != _appliedMode)
        {
            HandleModeTransition(mode);
            _appliedMode = mode;
        }

        PruneInvalidEmitters();
        if (mode == SpatialAudioMode.Off)
        {
            _tracingUnavailable = true;
            _hasUntracedEmitter = false;
            FinishFrameTelemetry(startTick, 0, mode, quality);
            return;
        }

        var budget = AudioSpatialPolicy.BudgetFor(quality);
        bool teleported = hasListener && DetectTeleport(listenerPos);
        if (hasListener && space is not null)
        {
            _tracingUnavailable = false;
            if (mode == SpatialAudioMode.RayTraced)
            {
                bool snapEnv = teleported || _envForceSnap;
                _envForceSnap = false;
                var envCtx = new EnvironmentStepContext(listenerPos, snapEnv, precipExposure01, startTick);
                raysCast += StepEnvironmentRays(space, in envCtx, in budget);
            }
            raysCast += StepEmitterRays(space, listenerPos, deltaSeconds, mode, in budget, startTick);
            _hasUntracedEmitter = HasAnyUntracedPlayingEmitter();
        }
        else
        {
            _tracingUnavailable = true;
            _hasUntracedEmitter = false;
        }

        SmoothAndApplyEmitters(deltaSeconds, mode);
        RefreshDebugRows();
        FinishFrameTelemetry(startTick, raysCast, mode, quality);
    }

    private bool HasAnyUntracedPlayingEmitter()
    {
        bool anyUntraced = false;
        bool anyPlaying = false;
        for (int i = 0; i < _emitters.Count; i++)
        {
            var e = _emitters[i];
            if (e.HasTrace || !GodotObject.IsInstanceValid(e.Voice)) continue;
            anyUntraced = true;
            if (!e.Voice.IsInsideTree() || !e.Voice.Playing) continue;
            if (e.Voice.MaxDistance > 0f && e.LastDistanceMeters > e.Voice.MaxDistance + 2f) continue;
            anyPlaying = true;
            break;
        }
        if (!anyPlaying) _hasAnyUntracedRegistered = anyUntraced;
        return anyPlaying;
    }

    private void SyncSessionAndBuses(float deltaSeconds)
    {
        if (_sessionId != GameLoader.SessionId)
        {
            _sessionId = GameLoader.SessionId;
            OnSceneOrTeleportReset();
            MixBuses.EnsureAllBuses();
        }
        _busSyncClock += deltaSeconds;
        if (_busSyncClock >= 0.25f)
        {
            _busSyncClock = 0f;
            MixBuses.SyncBypassBusVolumes();
        }
    }

    private void HandleModeTransition(SpatialAudioMode newMode)
    {
        if (newMode != SpatialAudioMode.RayTraced)
        {
            _roomEstimate = DefaultOpenRoomEstimate;
            _envValidMask = 0;
            _envForceSnap = true;
            for (int i = 0; i < _emitters.Count; i++)
            {
                var e = _emitters[i];
                e.CurrentLocalOffset = Vector3.Zero;
                e.TargetLocalOffset = Vector3.Zero;
                e.CurrentDiffraction01 = 0f;
                e.TargetDiffraction01 = 0f;
                e.HasTrace = false;
                if (GodotObject.IsInstanceValid(e.Voice) && !e.Voice.TopLevel)
                    e.Voice.Position = e.RestLocalPosition;
            }
        }
        else
        {
            _envValidMask = 0;
            _envForceSnap = true;
            for (int i = 0; i < _emitters.Count; i++) _emitters[i].HasTrace = false;
        }
        if (newMode == SpatialAudioMode.Off)
        {
            for (int i = 0; i < _emitters.Count; i++) RestoreEmitter(_emitters[i]);
        }
        _hasAnyUntracedRegistered = _emitters.Count > 0;
    }

    private bool DetectTeleport(Vector3 listenerPos)
    {
        bool jumped = _hasListener && listenerPos.DistanceSquaredTo(_lastListenerPos) > TeleportSnapDistanceSq;
        _lastListenerPos = listenerPos;
        _hasListener = true;
        if (!jumped) return false;
        _rayCaster.ClearMaterialCache();
        _envValidMask = 0;
        _envRayCursor = 0;
        for (int i = 0; i < _emitters.Count; i++) _emitters[i].HasTrace = false;
        _hasAnyUntracedRegistered = _emitters.Count > 0;
        return true;
    }

    private readonly record struct EnvironmentStepContext(
        Vector3 ListenerPos,
        bool Snap,
        float PrecipExposure01,
        long FrameStartTick);

    private int StepEnvironmentRays(
        PhysicsDirectSpaceState3D space, in EnvironmentStepContext ctx, in AudioRayBudget budget)
    {
        var dirs = RayTracedAcousticsSolver.EnvironmentRayDirections;
        int raysThisFrame = ctx.Snap ? 16 : budget.EnvironmentRaysPerFrame;
        int totalCast = 0;
        long envGuardTicks = (long)(EnvBudgetGuardMs * Stopwatch.Frequency / 1000.0);

        for (int i = 0; i < raysThisFrame; i++)
        {
            if (!ctx.Snap && i > 0 && (Stopwatch.GetTimestamp() - ctx.FrameStartTick) >= envGuardTicks) break;
            int slot = _envRayCursor % dirs.Length;
            _envRayCursor = (slot + 1) % dirs.Length;
            var dirNum = dirs[slot];
            var dir = new Vector3(dirNum.X, dirNum.Y, dirNum.Z);
            totalCast++;
            bool isUpward = dirNum.Y > 0.12f;
            if (_rayCaster.TraceSingle(space, ctx.ListenerPos, ctx.ListenerPos + dir * MaxEnvironmentRayMeters, out var hitPoint, out var hitNormal, out var mat))
            {
                float dist = (float)ctx.ListenerPos.DistanceTo(hitPoint);
                _envFirstHits[slot] = new AcousticRayHit(ToNum(hitPoint), ToNum(hitNormal), dist, mat, false, isUpward);
            }
            else
            {
                _envFirstHits[slot] = new AcousticRayHit(dirNum, -dirNum, MaxEnvironmentRayMeters, AcousticMaterialTable.Get(AcousticMaterialKind.Default), true, isUpward);
            }
            _envValidMask |= 1u << slot;
        }

        int validCount = GatherValidEnvironmentHits();
        var validSpan = _envValidScratch.AsSpan(0, validCount);
        _roomEstimate = RayTracedAcousticsSolver.EvaluateDynamicReverb(validSpan, MaxEnvironmentRayMeters);
        float shelter = Math.Clamp(MathF.Max(_roomEstimate.ShelterFactor, 1f - Math.Clamp(ctx.PrecipExposure01, 0f, 1f)), 0f, 1f);
        _roomEstimate = _roomEstimate with { ShelterFactor = shelter };
        return totalCast;
    }

    private int GatherValidEnvironmentHits()
    {
        int count = 0;
        uint mask = _envValidMask;
        for (int i = 0; i < _envFirstHits.Length; i++)
        {
            if ((mask & (1u << i)) != 0)
                _envValidScratch[count++] = _envFirstHits[i];
        }
        return count;
    }

    private int StepEmitterRays(
        PhysicsDirectSpaceState3D space, Vector3 listenerPos, float deltaSeconds,
        SpatialAudioMode mode, in AudioRayBudget budget, long frameStartTick)
    {
        NumVec3 listenerNum = ToNum(listenerPos);
        int candidateCount = 0;
        for (int i = 0; i < _emitters.Count; i++)
        {
            var e = _emitters[i];
            e.ElapsedSinceTrace += deltaSeconds;
            if (!e.Voice.IsInsideTree() || !e.Voice.Playing) continue;
            Vector3 srcPos = SourceWorldPosition(e);
            float dist = (float)listenerPos.DistanceTo(srcPos);
            e.LastDistanceMeters = dist;
            if (e.Voice.MaxDistance > 0f && dist > e.Voice.MaxDistance + 2f) continue;
            NumVec3 srcNum = ToNum(srcPos);
            var snapshot = new AudioRayTraceSnapshot(listenerNum, e.LastListenerPos, srcNum, e.LastSourcePos, e.HasTrace);
            if (!AudioRayScheduler.NeedsTrace(e.Priority, e.ElapsedSinceTrace, in snapshot, in budget))
                continue;
            float score = AudioRayScheduler.PriorityScore(e.Priority, e.ElapsedSinceTrace, dist, in budget);
            InsertCandidate(i, score, ref candidateCount);
        }

        int raysBudget = budget.MaxEmitterRaysPerFrame;
        int raysUsed = 0;
        var settings = OcclusionSettingsLive.Current;
        long maxGuardTicks = (long)(FrameBudgetGuardMs * Stopwatch.Frequency / 1000.0);

        for (int pick = 0; pick < candidateCount && raysUsed < raysBudget; pick++)
        {
            if (pick > 0 && (Stopwatch.GetTimestamp() - frameStartTick) >= maxGuardTicks) break;
            int bestSlot = PickHighestScore(pick, candidateCount);
            var e = _emitters[_candidateIndices[bestSlot]];
            Vector3 srcPos = SourceWorldPosition(e);
            raysUsed += mode == SpatialAudioMode.BasicOcclusion
                ? TraceEmitterBasic(space, listenerPos, srcPos, e, settings)
                : TraceEmitterRayTraced(space, listenerPos, srcPos, e, settings, in budget);
            e.ElapsedSinceTrace = 0f;
            e.LastListenerPos = listenerNum;
            e.LastSourcePos = ToNum(srcPos);
            e.HasTrace = true;
        }
        return raysUsed;
    }

    private void InsertCandidate(int emitterIndex, float score, ref int count)
    {
        if (count < _candidateIndices.Length)
        {
            _candidateIndices[count] = emitterIndex;
            _candidateScores[count] = score;
            count++;
            return;
        }
        int worst = 0;
        float worstScore = _candidateScores[0];
        for (int i = 1; i < count; i++)
        {
            if (_candidateScores[i] < worstScore)
            {
                worstScore = _candidateScores[i];
                worst = i;
            }
        }
        if (score <= worstScore) return;
        _candidateIndices[worst] = emitterIndex;
        _candidateScores[worst] = score;
    }

    private int PickHighestScore(int start, int count)
    {
        int best = start;
        float bestScore = _candidateScores[start];
        for (int i = start + 1; i < count; i++)
        {
            if (_candidateScores[i] <= bestScore) continue;
            bestScore = _candidateScores[i];
            best = i;
        }
        if (best != start)
        {
            (_candidateIndices[start], _candidateIndices[best]) = (_candidateIndices[best], _candidateIndices[start]);
            (_candidateScores[start], _candidateScores[best]) = (_candidateScores[best], _candidateScores[start]);
        }
        return start;
    }

    private int TraceEmitterBasic(PhysicsDirectSpaceState3D space, Vector3 listenerPos, Vector3 srcPos, EmitterEntry e, OcclusionSettings settings)
    {
        float dist = (float)listenerPos.DistanceTo(srcPos);
        float length = SoundOcclusionRules.ProbeLength(dist, e.Voice.MaxDistance);
        if (length <= 0f)
        {
            var openMix = SoundOcclusionRules.Mix(0f, e.OpenCutoffHz, e.OpenFilterDb, e.Profile, settings);
            ApplyDirectTarget(e, new EmitterAcousticSolution(
                openMix.VolumeOffsetDb, openMix.CutoffHz, openMix.FilterDb, 0f, 0f, ToNum(srcPos), 0, AcousticMaterialKind.Default), Vector3.Zero);
            return 0;
        }
        var segment = new AcousticRaySegment(listenerPos, srcPos, dist, length);
        int blockers = _rayCaster.TraceWallHits(space, in segment, SoundOcclusionRules.MaxCasts, Span<AcousticRayHit>.Empty, out int cast);
        float amount = SoundOcclusionRules.AmountFor(blockers, settings);
        var mix = SoundOcclusionRules.Mix(amount, e.OpenCutoffHz, e.OpenFilterDb, e.Profile, settings);
        ApplyDirectTarget(e, new EmitterAcousticSolution(
            mix.VolumeOffsetDb, mix.CutoffHz, mix.FilterDb, amount, 0f, ToNum(srcPos), blockers, AcousticMaterialKind.Default), Vector3.Zero);
        return cast;
    }

    private int TraceEmitterRayTraced(
        PhysicsDirectSpaceState3D space, Vector3 listenerPos, Vector3 srcPos,
        EmitterEntry e, OcclusionSettings settings, in AudioRayBudget budget)
    {
        float dist = (float)listenerPos.DistanceTo(srcPos);
        float length = SoundOcclusionRules.ProbeLength(dist, e.Voice.MaxDistance);
        if (length <= 0f)
        {
            float staticDb = SoundOcclusionRules.ClampAttenuation(e.Profile.StaticAttenuationDb);
            ApplyDirectTarget(e, new EmitterAcousticSolution(
                staticDb, e.OpenCutoffHz, e.OpenFilterDb, 0f, 0f, ToNum(srcPos), 0, AcousticMaterialKind.Default), Vector3.Zero);
            return 0;
        }

        Span<AcousticRayHit> hits = stackalloc AcousticRayHit[6];
        int maxWalls = Math.Min(hits.Length, budget.MaxWallPenetrations);
        var segment = new AcousticRaySegment(listenerPos, srcPos, dist, length);
        int hitCount = _rayCaster.TraceWallHits(space, in segment, maxWalls, hits, out int cast);

        Span<DiffractionPath> diffPaths = stackalloc DiffractionPath[4];
        int diffCount = 0;
        if (hitCount > 0 && budget.DiffractionProbes > 0 && e.Priority != AudioRayPriority.Tier3Ambient)
        {
            diffCount = _rayCaster.ProbeDiffraction(space, listenerPos, srcPos, ToGodot(hits[0].Point), Math.Min(4, budget.DiffractionProbes), diffPaths, out int diffCast);
            cast += diffCast;
        }

        var input = new EmitterTraceInput(ToNum(listenerPos), ToNum(srcPos), e.OpenCutoffHz, e.OpenFilterDb, e.Profile, settings);
        var sol = RayTracedAcousticsSolver.EvaluateEmitter(in input, hits[..hitCount], diffPaths[..diffCount]);

        Vector3 localOffset = ComputeClampedLocalOffset(e, srcPos, ToGodot(sol.ApparentSourcePosition));
        ApplyDirectTarget(e, in sol, localOffset);
        return cast;
    }

    private static void ApplyDirectTarget(EmitterEntry e, in EmitterAcousticSolution sol, Vector3 localOffset)
    {
        e.TargetVolumeOffsetDb = sol.EffectiveVolumeOffsetDb;
        e.TargetCutoffHz = sol.EffectiveCutoffHz;
        e.TargetFilterDb = sol.EffectiveFilterDb;
        e.TargetOcclusion01 = sol.OcclusionAmount01;
        e.TargetDiffraction01 = sol.DiffractionWeight01;
        e.TargetLocalOffset = localOffset;
        e.WallHits = sol.WallHits;
        e.DominantMaterial = sol.DominantMaterial;
        if (e.HasTrace) return;
        e.CurrentVolumeOffsetDb = sol.EffectiveVolumeOffsetDb;
        e.CurrentCutoffHz = sol.EffectiveCutoffHz;
        e.CurrentFilterDb = sol.EffectiveFilterDb;
        e.CurrentOcclusion01 = sol.OcclusionAmount01;
        e.CurrentDiffraction01 = sol.DiffractionWeight01;
        e.CurrentLocalOffset = localOffset;
    }

    private static float AttenuatedDb(EmitterEntry e, float exteriorWeatherDb) =>
        e.BaseVolumeDb + e.CurrentVolumeOffsetDb + exteriorWeatherDb * e.CurrentOcclusion01;
    private void SmoothAndApplyEmitters(float deltaSeconds, SpatialAudioMode mode)
    {
        float exteriorWeatherDb = (float)AcousticSpaceState.Shared.ExteriorWeatherAttenuationDb;
        for (int i = 0; i < _emitters.Count; i++)
        {
            var e = _emitters[i];
            if (!e.HasTrace || !e.Voice.IsInsideTree()) continue;
            e.CurrentVolumeOffsetDb = RayTracedAcousticsSolver.SmoothExp(e.CurrentVolumeOffsetDb, e.TargetVolumeOffsetDb, deltaSeconds, EmitterSmoothTauSeconds);
            e.CurrentCutoffHz = RayTracedAcousticsSolver.SmoothExpLogHz(e.CurrentCutoffHz, e.TargetCutoffHz, deltaSeconds, EmitterSmoothTauSeconds);
            e.CurrentFilterDb = RayTracedAcousticsSolver.SmoothExp(e.CurrentFilterDb, e.TargetFilterDb, deltaSeconds, EmitterSmoothTauSeconds);
            e.CurrentOcclusion01 = RayTracedAcousticsSolver.SmoothExp(e.CurrentOcclusion01, e.TargetOcclusion01, deltaSeconds, EmitterSmoothTauSeconds);
            e.CurrentDiffraction01 = RayTracedAcousticsSolver.SmoothExp(e.CurrentDiffraction01, e.TargetDiffraction01, deltaSeconds, EmitterSmoothTauSeconds);
            e.CurrentLocalOffset = SmoothVec3(e.CurrentLocalOffset, e.TargetLocalOffset, deltaSeconds, PositionSmoothTauSeconds);

            bool hasStatic = SoundOcclusionRules.ClampAttenuation(e.Profile.StaticAttenuationDb) != 0f;
            if ((e.Overridden && MathF.Abs(e.Voice.VolumeDb - e.LastAppliedVolumeDb) > 0.1f) || !e.Overridden)
                e.BaseVolumeDb = e.Voice.VolumeDb;

            if (e.CurrentOcclusion01 < 0.005f && !hasStatic && e.Overridden)
            {
                RestoreEmitter(e);
                continue;
            }
            float appliedDb = AttenuatedDb(e, exteriorWeatherDb);
            e.Voice.AttenuationFilterCutoffHz = e.CurrentCutoffHz;
            e.Voice.AttenuationFilterDb = e.CurrentFilterDb;
            e.Voice.VolumeDb = appliedDb;
            e.LastAppliedVolumeDb = appliedDb;
            if (mode == SpatialAudioMode.RayTraced && !e.Voice.TopLevel)
                e.Voice.Position = e.RestLocalPosition + e.CurrentLocalOffset;
            e.Overridden = true;
        }
    }

    private static void RestoreEmitter(EmitterEntry e)
    {
        if (!GodotObject.IsInstanceValid(e.Voice)) return;
        e.Overridden = false;
        e.Voice.AttenuationFilterCutoffHz = e.OpenCutoffHz;
        e.Voice.AttenuationFilterDb = e.OpenFilterDb;
        e.Voice.VolumeDb = e.BaseVolumeDb;
        e.LastAppliedVolumeDb = e.BaseVolumeDb;
        if (!e.Voice.TopLevel) e.Voice.Position = e.RestLocalPosition;
    }

    private static Vector3 SourceWorldPosition(EmitterEntry e)
    {
        Vector3 world = e.Voice.TopLevel
            ? e.Voice.GlobalPosition
            : e.Voice.GetParent() is Node3D p ? p.ToGlobal(e.RestLocalPosition) : e.Voice.GlobalPosition;
        return world + Vector3.Up * e.Lift;
    }

    private static Vector3 ComputeClampedLocalOffset(EmitterEntry e, Vector3 restWorld, Vector3 apparentWorld)
    {
        if (e.Voice.TopLevel) return Vector3.Zero;
        Vector3 worldDelta = apparentWorld - restWorld;
        float len = (float)worldDelta.Length();
        if (len < 0.02f) return Vector3.Zero;
        if (len > MaxDiffractionOffsetMeters) worldDelta = worldDelta / len * MaxDiffractionOffsetMeters;
        return e.Voice.GetParent() is Node3D parent ? parent.GlobalBasis.Inverse() * worldDelta : worldDelta;
    }

    private void PruneInvalidEmitters()
    {
        for (int i = _emitters.Count - 1; i >= 0; i--)
        {
            if (!GodotObject.IsInstanceValid(_emitters[i].Voice))
                Unregister(_emitters[i].InstanceId);
        }
    }

    private void RefreshDebugRows()
    {
        int n = Math.Min(_emitters.Count, MaxDebugRows);
        for (int i = 0; i < n; i++)
        {
            var e = _emitters[i];
            _debugRows[i] = new TracedEmitterDebugRow
            {
                Name = e.CachedName,
                Priority = e.Priority,
                DistanceMeters = e.LastDistanceMeters,
                VolumeOffsetDb = e.CurrentVolumeOffsetDb,
                CutoffHz = e.CurrentCutoffHz,
                Occlusion01 = e.CurrentOcclusion01,
                Diffraction01 = e.CurrentDiffraction01,
                WallHits = e.WallHits,
                Material = e.DominantMaterial,
            };
        }
        _debugRowCount = n;
    }

    private void FinishFrameTelemetry(long startTick, int raysCast, SpatialAudioMode mode, SpatialAudioQuality quality)
    {
        float costMs = (float)((Stopwatch.GetTimestamp() - startTick) * 1000.0 / Stopwatch.Frequency);
        _lastRaysCast = raysCast;
        _lastFrameCostMs = costMs;
        _emaCostMs = _emaCostMs == 0f ? costMs : _emaCostMs * 0.92f + costMs * 0.08f;
        if (costMs > _peakCostMs) _peakCostMs = costMs;

        int t1 = 0, t2 = 0, t3 = 0;
        for (int i = 0; i < _emitters.Count; i++)
        {
            switch (_emitters[i].Priority)
            {
                case AudioRayPriority.Tier1Critical: t1++; break;
                case AudioRayPriority.Tier2Standard: t2++; break;
                default: t3++; break;
            }
        }
        AudioRayTelemetry.Shared.Publish(new AudioRayTelemetrySnapshot(
            mode, quality, _emitters.Count, t1, t2, t3,
            AudioRayTelemetry.Shared.NonDiegeticBypassCount, _lastRaysCast, _lastFrameCostMs, _emaCostMs, _peakCostMs,
            _roomEstimate.OpenSkyRatio, _roomEstimate.MeanFreePathMeters, _roomEstimate.EstimatedVolumeM3,
            _roomEstimate.Rt60Seconds, 0, _roomEstimate.ShelterFactor));
    }

    private static Vector3 SmoothVec3(Vector3 cur, Vector3 tgt, float dt, float tau) =>
        new(
            RayTracedAcousticsSolver.SmoothExp((float)cur.X, (float)tgt.X, dt, tau),
            RayTracedAcousticsSolver.SmoothExp((float)cur.Y, (float)tgt.Y, dt, tau),
            RayTracedAcousticsSolver.SmoothExp((float)cur.Z, (float)tgt.Z, dt, tau));

    private static NumVec3 ToNum(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static Vector3 ToGodot(NumVec3 v) => new(v.X, v.Y, v.Z);
}
