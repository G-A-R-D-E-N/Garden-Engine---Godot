using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct AcousticRayHit(
    Vector3 Point,
    Vector3 Normal,
    float Distance,
    AcousticMaterialProps Material,
    bool IsSkyMiss = false,
    bool IsUpwardRay = false);

public readonly record struct DiffractionPath(
    Vector3 PortalPoint,
    float ListenerToPortalMeters,
    float PortalToSourceMeters,
    bool Clear);

public readonly record struct DirectTransmissionResult(
    int HitCount,
    float OcclusionAmount01,
    float TransmissionLossDb,
    float CutoffHz,
    float FilterExtraDb);

public readonly record struct EmitterAcousticSolution(
    float EffectiveVolumeOffsetDb,
    float EffectiveCutoffHz,
    float EffectiveFilterDb,
    float OcclusionAmount01,
    float DiffractionWeight01,
    Vector3 ApparentSourcePosition,
    int WallHits,
    AcousticMaterialKind DominantMaterial);

public readonly record struct EmitterTraceInput(
    Vector3 ListenerPos,
    Vector3 SourcePos,
    float OpenCutoffHz,
    float OpenFilterDb,
    OcclusionProfile Profile,
    OcclusionSettings? Settings = null);

public readonly record struct EarlyReflectionTap(
    float DelayMs,
    float LevelDb,
    float Pan);

public readonly record struct EarlyReflectionBank(
    EarlyReflectionTap TapA,
    EarlyReflectionTap TapB,
    float FeedbackDb,
    float FeedbackLowPassHz);

public readonly record struct EarlyReflectionFrame(
    EarlyReflectionBank Bank0,
    EarlyReflectionBank Bank1,
    EarlyReflectionBank Bank2,
    int ActiveTapCount)
{
    public EarlyReflectionTap Tap0 => Bank0.TapA;
    public EarlyReflectionTap Tap1 => Bank0.TapB;
    public EarlyReflectionTap Tap2 => Bank1.TapA;
    public EarlyReflectionTap Tap3 => Bank1.TapB;
    public EarlyReflectionTap Tap4 => Bank2.TapA;
    public EarlyReflectionTap Tap5 => Bank2.TapB;
    public float Feedback0Db => Bank0.FeedbackDb;
    public float Feedback0LowPassHz => Bank0.FeedbackLowPassHz;
    public float Feedback1Db => Bank1.FeedbackDb;
    public float Feedback1LowPassHz => Bank1.FeedbackLowPassHz;
    public float Feedback2Db => Bank2.FeedbackDb;
    public float Feedback2LowPassHz => Bank2.FeedbackLowPassHz;

    public static EarlyReflectionFrame Silent => new(
        new(
            new(RayTracedAcousticsSolver.TapDelaysMs[0], RayTracedAcousticsSolver.SilentTapDb, 0f),
            new(RayTracedAcousticsSolver.TapDelaysMs[1], RayTracedAcousticsSolver.SilentTapDb, 0f),
            RayTracedAcousticsSolver.SilentTapDb,
            3500f),
        new(
            new(RayTracedAcousticsSolver.TapDelaysMs[2], RayTracedAcousticsSolver.SilentTapDb, 0f),
            new(RayTracedAcousticsSolver.TapDelaysMs[3], RayTracedAcousticsSolver.SilentTapDb, 0f),
            RayTracedAcousticsSolver.SilentTapDb,
            2800f),
        new(
            new(RayTracedAcousticsSolver.TapDelaysMs[4], RayTracedAcousticsSolver.SilentTapDb, 0f),
            new(RayTracedAcousticsSolver.TapDelaysMs[5], RayTracedAcousticsSolver.SilentTapDb, 0f),
            RayTracedAcousticsSolver.SilentTapDb,
            2200f),
        0);
}

public readonly record struct DynamicRoomEstimate(
    float OpenSkyRatio,
    float MeanFreePathMeters,
    float EstimatedVolumeM3,
    float AverageAbsorption,
    float HighFreqAbsorption,
    float AverageScattering,
    float Rt60Seconds,
    float ShelterFactor,
    ReverbMix Reverb);

public static class RayTracedAcousticsSolver
{
    public const float SpeedOfSoundMps = 343.0f;
    public const float MinCutoffHz = 220f;
    public const float MaxTransmissionLossDb = -36f;
    public const float SilentTapDb = -60f;
    public const int ReflectionTapCount = 6;

    public static readonly float[] TapDelaysMs = [6f, 14f, 26f, 42f, 64f, 92f];
    public static readonly float[] FeedbackDelaysMs = [19f, 37f, 73f];

    private static readonly Vector3[] FibonacciSphere32 = BuildFibonacciSphere(32);

    public static ReadOnlySpan<Vector3> EnvironmentRayDirections => FibonacciSphere32;

    public static DirectTransmissionResult EvaluateDirectTransmission(
        ReadOnlySpan<AcousticRayHit> hits,
        float openCutoffHz,
        float openFilterDb,
        OcclusionProfile profile,
        OcclusionSettings? settings = null)
    {
        float safeOpenHz = openCutoffHz > MinCutoffHz && float.IsFinite(openCutoffHz) ? openCutoffHz : 5000f;
        float staticDb = SoundOcclusionRules.ClampAttenuation(profile.StaticAttenuationDb);
        if (hits.IsEmpty)
            return new DirectTransmissionResult(0, 0f, staticDb, safeOpenHz, openFilterDb);

        var cfg = settings ?? OcclusionSettings.Default;
        float perScale = cfg.PerBlocker > 0f && float.IsFinite(cfg.PerBlocker) ? cfg.PerBlocker : 1f;
        float totalLossDb = 0f;
        float invCutoffSum = 0f;
        for (int i = 0; i < hits.Length; i++)
        {
            var mat = hits[i].Material;
            totalLossDb += mat.TransmissionLossDb * perScale;
            float wallHz = Math.Clamp(mat.TransmissionCutoffHz, MinCutoffHz, safeOpenHz);
            invCutoffSum += 1f / wallHz;
        }
        float clampedLoss = Math.Clamp(totalLossDb, MaxTransmissionLossDb, 0f);
        float cascadedHz = invCutoffSum > 0f ? Math.Clamp(1f / invCutoffSum, MinCutoffHz, safeOpenHz) : safeOpenHz;
        float occlusion01 = Math.Clamp(-clampedLoss / 22f, 0f, 1f);
        float extraFilterDb = openFilterDb + (cfg.FilterExtraDb * occlusion01);
        return new DirectTransmissionResult(
            hits.Length,
            occlusion01,
            staticDb + clampedLoss,
            Math.Min(safeOpenHz, cascadedHz),
            extraFilterDb);
    }

    public static EmitterAcousticSolution EvaluateEmitter(
        in EmitterTraceInput input,
        ReadOnlySpan<AcousticRayHit> directHits,
        ReadOnlySpan<DiffractionPath> diffractionPaths)
    {
        var listenerPos = input.ListenerPos;
        var sourcePos = input.SourcePos;
        float openCutoffHz = input.OpenCutoffHz;
        float openFilterDb = input.OpenFilterDb;
        var profile = input.Profile;
        var settings = input.Settings;
        var direct = EvaluateDirectTransmission(directHits, openCutoffHz, openFilterDb, profile, settings);
        AcousticMaterialKind dominant = directHits.IsEmpty ? AcousticMaterialKind.Default : directHits[0].Material.Kind;
        if (directHits.IsEmpty || diffractionPaths.IsEmpty)
        {
            return new EmitterAcousticSolution(
                direct.TransmissionLossDb,
                direct.CutoffHz,
                direct.FilterExtraDb,
                direct.OcclusionAmount01,
                0f,
                sourcePos,
                direct.HitCount,
                dominant);
        }

        float directDist = MathF.Max(0.25f, Vector3.Distance(listenerPos, sourcePos));
        float bestDiffDb = -96f;
        float bestDiffCutoff = direct.CutoffHz;
        Vector3 bestPortal = sourcePos;
        bool hasClearPath = false;

        for (int i = 0; i < diffractionPaths.Length; i++)
        {
            ref readonly var path = ref diffractionPaths[i];
            if (!path.Clear) continue;
            float totalDist = path.ListenerToPortalMeters + path.PortalToSourceMeters;
            float extraMeters = MathF.Max(0f, totalDist - directDist);
            float angleRad = ComputeDiffractionAngle(listenerPos, path.PortalPoint, sourcePos);
            float diffDb = -3.0f - 10.0f * MathF.Log10(1f + 3.5f * extraMeters) - 6.0f * (angleRad / MathF.PI);
            if (!hasClearPath || diffDb > bestDiffDb)
            {
                hasClearPath = true;
                bestDiffDb = diffDb;
                float angleFactor = Math.Clamp(angleRad / (0.85f * MathF.PI), 0f, 1f);
                bestDiffCutoff = LogLerp(openCutoffHz, 900f, angleFactor);
                bestPortal = path.PortalPoint;
            }
        }

        if (!hasClearPath)
        {
            return new EmitterAcousticSolution(
                direct.TransmissionLossDb,
                direct.CutoffHz,
                direct.FilterExtraDb,
                direct.OcclusionAmount01,
                0f,
                sourcePos,
                direct.HitCount,
                dominant);
        }

        float staticDb = SoundOcclusionRules.ClampAttenuation(profile.StaticAttenuationDb);
        float directPower = DbToPower(direct.TransmissionLossDb - staticDb);
        float diffPower = DbToPower(bestDiffDb);
        float combinedPower = directPower + diffPower;
        float combinedDb = staticDb + Math.Clamp(PowerToDb(combinedPower), MaxTransmissionLossDb, 0f);
        float diffWeight = combinedPower > 1e-9f ? Math.Clamp(diffPower / combinedPower, 0f, 1f) : 0f;
        float effectiveCutoff = LogLerp(direct.CutoffHz, Math.Min(openCutoffHz, bestDiffCutoff), diffWeight);
        float effectiveOcclusion = Math.Clamp(direct.OcclusionAmount01 * (1f - 0.55f * diffWeight), 0f, 1f);
        float effectiveFilterDb = openFilterDb + (settings ?? OcclusionSettings.Default).FilterExtraDb * effectiveOcclusion;
        Vector3 apparentPos = Vector3.Lerp(sourcePos, bestPortal, diffWeight * 0.75f);

        return new EmitterAcousticSolution(
            combinedDb,
            effectiveCutoff,
            effectiveFilterDb,
            effectiveOcclusion,
            diffWeight,
            apparentPos,
            direct.HitCount,
            dominant);
    }

    public static EarlyReflectionFrame EvaluateEarlyReflections(
        Vector3 listenerRight,
        ReadOnlySpan<AcousticRayHit> firstOrderHits,
        ReadOnlySpan<AcousticRayHit> secondOrderHits,
        Vector3 listenerOrigin)
    {
        Span<float> binEnergy = stackalloc float[ReflectionTapCount];
        Span<float> binPanWeighted = stackalloc float[ReflectionTapCount];
        Span<float> clusterHf = stackalloc float[3];
        Span<float> clusterWeight = stackalloc float[3];
        Span<float> clusterSecondEnergy = stackalloc float[3];
        var acc = new ReflectionAccumulator(binEnergy, binPanWeighted, clusterHf, clusterWeight, clusterSecondEnergy);

        AccumulateBounceHits(firstOrderHits, listenerOrigin, listenerRight, 1.0f, false, ref acc);
        AccumulateBounceHits(secondOrderHits, listenerOrigin, listenerRight, 0.45f, true, ref acc);

        float norm = firstOrderHits.Length > 0 ? 1f / MathF.Max(4f, firstOrderHits.Length * 0.35f) : 1f;
        Span<EarlyReflectionTap> taps = stackalloc EarlyReflectionTap[ReflectionTapCount];
        int active = 0;
        for (int i = 0; i < ReflectionTapCount; i++)
        {
            float scaled = binEnergy[i] * norm;
            float db = scaled > 1e-5f ? Math.Clamp(10f * MathF.Log10(scaled) - 16f, SilentTapDb, -15f) : SilentTapDb;
            float pan = binEnergy[i] > 1e-6f ? Math.Clamp(binPanWeighted[i] / binEnergy[i], -1f, 1f) : 0f;
            taps[i] = new EarlyReflectionTap(TapDelaysMs[i], db, pan);
            if (db > SilentTapDb + 1.5f) active++;
        }

        Span<EarlyReflectionBank> banks = stackalloc EarlyReflectionBank[3];
        for (int c = 0; c < 3; c++)
        {
            float baseEnergy = (binEnergy[c * 2] + binEnergy[c * 2 + 1]) * norm + clusterSecondEnergy[c] * norm;
            float fbDb = baseEnergy > 1e-4f ? Math.Clamp(10f * MathF.Log10(baseEnergy) - 22f, SilentTapDb, -20f) : SilentTapDb;
            float fbLpf = clusterWeight[c] > 1e-5f ? Math.Clamp(clusterHf[c] / clusterWeight[c], 1200f, 10000f) : 3200f;
            banks[c] = new EarlyReflectionBank(taps[c * 2], taps[c * 2 + 1], fbDb, fbLpf);
        }

        return new EarlyReflectionFrame(banks[0], banks[1], banks[2], active);
    }

    public static DynamicRoomEstimate EvaluateDynamicReverb(
        ReadOnlySpan<AcousticRayHit> sphereHits,
        float maxRayDistanceMeters = 45f)
    {
        if (sphereHits.IsEmpty)
        {
            return new DynamicRoomEstimate(1f, maxRayDistanceMeters, 0f, 0.9f, 0.9f, 0.5f, 0.08f, 0f,
                new ReverbMix(0.05f, 0.85f, 0.5f, 0f, 1f, 10f));
        }

        int upTotal = 0;
        int upEscaped = 0;
        int hitCount = 0;
        float distSum = 0f;
        float absSum = 0f;
        float hfAbsSum = 0f;
        float scatterSum = 0f;
        float firstHitDist = maxRayDistanceMeters;

        for (int i = 0; i < sphereHits.Length; i++)
        {
            ref readonly var hit = ref sphereHits[i];
            bool upward = hit.IsUpwardRay;
            if (hit.IsSkyMiss)
            {
                if (upward)
                {
                    upTotal++;
                    upEscaped++;
                }
                distSum += maxRayDistanceMeters;
                absSum += 1f;
                hfAbsSum += 1f;
                continue;
            }
            if (upward) upTotal++;
            hitCount++;
            float d = Math.Clamp(hit.Distance, 0.5f, maxRayDistanceMeters);
            distSum += d;
            if (d < firstHitDist) firstHitDist = d;
            absSum += hit.Material.AverageAbsorption;
            hfAbsSum += hit.Material.HighAbsorption;
            scatterSum += hit.Material.Scattering;
        }

        float n = sphereHits.Length;
        float openSky = upTotal > 0 ? Math.Clamp(upEscaped / (float)upTotal, 0f, 1f) : (hitCount == 0 ? 1f : 0f);
        float hitFraction = hitCount / n;
        float meanFreePath = distSum / n;
        float avgAbs = Math.Clamp(absSum / n, 0.02f, 0.98f);
        float avgHfAbs = Math.Clamp(hfAbsSum / n, 0.02f, 0.98f);
        float avgScatter = hitCount > 0 ? Math.Clamp(scatterSum / hitCount, 0.05f, 1f) : 0.5f;

        float enclosure = Math.Clamp(hitFraction * (1f - openSky * 0.85f), 0f, 1f);
        float radius = Math.Clamp(meanFreePath, 1.2f, maxRayDistanceMeters);
        float volumeM3 = enclosure > 0.05f ? Math.Clamp((4f / 3f) * MathF.PI * radius * radius * radius * enclosure, 12f, 250000f) : 0f;
        float surfaceArea = volumeM3 > 0f ? 4f * volumeM3 / MathF.Max(meanFreePath, 0.8f) : 1f;
        float eyringDenom = MathF.Max(0.05f, -surfaceArea * MathF.Log(1f - avgAbs));
        float rt60 = volumeM3 > 0f ? Math.Clamp(0.161f * volumeM3 / eyringDenom, 0.08f, 3.2f) : 0.08f;
        rt60 = Math.Clamp(rt60 * (0.2f + 0.8f * enclosure), 0.08f, 3.2f);

        float roomSize = Math.Clamp((MathF.Log(rt60 / 0.1f) / MathF.Log(3.2f / 0.1f)), 0.05f, 0.88f);
        float damping = Math.Clamp(0.28f + avgHfAbs * 0.67f, 0.28f, 0.95f);
        float spread = Math.Clamp(0.35f + avgScatter * 0.65f, 0.2f, 1.0f);
        float wet = Math.Clamp(enclosure * (1f - avgAbs * 0.65f) * 0.36f, 0f, 0.36f);
        float predelayMs = Math.Clamp((2f * firstHitDist / SpeedOfSoundMps) * 1000f, 4f, 120f);
        float shelter = Math.Clamp(1f - openSky, 0f, 1f);

        return new DynamicRoomEstimate(
            openSky,
            meanFreePath,
            volumeM3,
            avgAbs,
            avgHfAbs,
            avgScatter,
            rt60,
            shelter,
            new ReverbMix(roomSize, damping, spread, wet, 1f, predelayMs));
    }

    public static ReverbMix BlendWithAcousticSpace(in DynamicRoomEstimate dynamicRoom, ReverbMix? aspcOverride, bool aspcIsInterior)
    {
        var geom = dynamicRoom.Reverb;
        if (aspcOverride is not { } artist)
            return geom;

        float geomWeight = aspcIsInterior ? 0.55f : 0.65f;
        float artistWeight = 1f - geomWeight;
        return new ReverbMix(
            geom.RoomSize * geomWeight + artist.RoomSize * artistWeight,
            geom.Damping * geomWeight + artist.Damping * artistWeight,
            geom.Spread * geomWeight + artist.Spread * artistWeight,
            Math.Clamp(geom.Wet * geomWeight + artist.Wet * artistWeight, 0f, 0.5f),
            1f,
            geom.PredelayMs * geomWeight + artist.PredelayMs * artistWeight);
    }

    public static float EvaluateWeatherShelterAttenuationDb(float openSkyRatio, float precipExposure01, bool isInterior)
    {
        float sky = Math.Clamp(openSkyRatio, 0f, 1f);
        float precip = Math.Clamp(precipExposure01, 0f, 1f);
        float combinedExposure = isInterior ? MathF.Min(sky * 0.25f, precip * 0.25f) : (sky * 0.45f + precip * 0.55f);
        float shelter = Math.Clamp(1f - combinedExposure, 0f, 1f);
        return -16f * shelter * shelter;
    }

    public static float SmoothExp(float current, float target, float deltaSeconds, float tauSeconds)
    {
        if (!float.IsFinite(target)) return current;
        if (!float.IsFinite(current) || tauSeconds <= 1e-5f || deltaSeconds <= 0f) return target;
        float alpha = 1f - MathF.Exp(-deltaSeconds / tauSeconds);
        return current + (target - current) * alpha;
    }

    public static float SmoothExpLogHz(float currentHz, float targetHz, float deltaSeconds, float tauSeconds)
    {
        if (!(currentHz > 0f) || !(targetHz > 0f)) return targetHz;
        float alpha = tauSeconds > 1e-5f && deltaSeconds > 0f ? 1f - MathF.Exp(-deltaSeconds / tauSeconds) : 1f;
        return LogLerp(currentHz, targetHz, alpha);
    }

    public static EarlyReflectionFrame SmoothEarlyReflections(
        in EarlyReflectionFrame current,
        in EarlyReflectionFrame target,
        float deltaSeconds,
        float tauSeconds)
    {
        return new EarlyReflectionFrame(
            SmoothBank(current.Bank0, target.Bank0, deltaSeconds, tauSeconds),
            SmoothBank(current.Bank1, target.Bank1, deltaSeconds, tauSeconds),
            SmoothBank(current.Bank2, target.Bank2, deltaSeconds, tauSeconds),
            target.ActiveTapCount);
    }

    private static EarlyReflectionBank SmoothBank(in EarlyReflectionBank cur, in EarlyReflectionBank tgt, float dt, float tau) =>
        new(
            SmoothTap(cur.TapA, tgt.TapA, dt, tau),
            SmoothTap(cur.TapB, tgt.TapB, dt, tau),
            SmoothExp(cur.FeedbackDb, tgt.FeedbackDb, dt, tau),
            SmoothExpLogHz(cur.FeedbackLowPassHz, tgt.FeedbackLowPassHz, dt, tau));

    public static ReverbMix SmoothReverb(in ReverbMix current, in ReverbMix target, float deltaSeconds, float tauSeconds)
    {
        float predelay = MathF.Abs(target.PredelayMs - current.PredelayMs) > 2.5f
            ? SmoothExp(current.PredelayMs, target.PredelayMs, deltaSeconds, MathF.Max(tauSeconds, 0.35f))
            : current.PredelayMs;
        return new ReverbMix(
            SmoothExp(current.RoomSize, target.RoomSize, deltaSeconds, tauSeconds),
            SmoothExp(current.Damping, target.Damping, deltaSeconds, tauSeconds),
            SmoothExp(current.Spread, target.Spread, deltaSeconds, tauSeconds),
            SmoothExp(current.Wet, target.Wet, deltaSeconds, tauSeconds),
            1f,
            predelay);
    }

    private static EarlyReflectionTap SmoothTap(in EarlyReflectionTap cur, in EarlyReflectionTap tgt, float dt, float tau) =>
        new(cur.DelayMs, SmoothExp(cur.LevelDb, tgt.LevelDb, dt, tau), SmoothExp(cur.Pan, tgt.Pan, dt, tau));

    private ref struct ReflectionAccumulator(
        Span<float> binEnergy,
        Span<float> binPanWeighted,
        Span<float> clusterHf,
        Span<float> clusterWeight,
        Span<float> clusterSecondEnergy)
    {
        public Span<float> BinEnergy = binEnergy;
        public Span<float> BinPanWeighted = binPanWeighted;
        public Span<float> ClusterHf = clusterHf;
        public Span<float> ClusterWeight = clusterWeight;
        public Span<float> ClusterSecondEnergy = clusterSecondEnergy;
    }

    private static void AccumulateBounceHits(
        ReadOnlySpan<AcousticRayHit> hits,
        Vector3 listenerOrigin,
        Vector3 listenerRight,
        float orderScale,
        bool isSecondOrder,
        ref ReflectionAccumulator acc)
    {
        for (int i = 0; i < hits.Length; i++)
        {
            ref readonly var hit = ref hits[i];
            if (hit.IsSkyMiss || hit.Distance <= 0.25f) continue;
            float delayMs = (2f * hit.Distance / SpeedOfSoundMps) * 1000f;
            if (delayMs > 120f) continue;
            float refl = hit.Material.Reflectivity;
            float energy = orderScale * refl * refl / (1f + 0.12f * hit.Distance * hit.Distance);
            Vector3 toHit = hit.Point - listenerOrigin;
            float len = toHit.Length();
            float pan = len > 1e-4f ? Math.Clamp(Vector3.Dot(toHit / len, listenerRight), -1f, 1f) : 0f;

            SplatToBins(delayMs, energy, pan, acc.BinEnergy, acc.BinPanWeighted, out int primaryBin);
            int cluster = Math.Clamp(primaryBin / 2, 0, 2);
            acc.ClusterHf[cluster] += hit.Material.ReflectionLowPassHz * energy;
            acc.ClusterWeight[cluster] += energy;
            if (isSecondOrder) acc.ClusterSecondEnergy[cluster] += energy;
        }
    }

    private static void SplatToBins(
        float delayMs,
        float energy,
        float pan,
        Span<float> binEnergy,
        Span<float> binPanWeighted,
        out int primaryBin)
    {
        if (delayMs <= TapDelaysMs[0])
        {
            primaryBin = 0;
            binEnergy[0] += energy;
            binPanWeighted[0] += pan * energy;
            return;
        }
        int last = ReflectionTapCount - 1;
        if (delayMs >= TapDelaysMs[last])
        {
            primaryBin = last;
            binEnergy[last] += energy;
            binPanWeighted[last] += pan * energy;
            return;
        }
        for (int b = 0; b < last; b++)
        {
            float lo = TapDelaysMs[b];
            float hi = TapDelaysMs[b + 1];
            if (delayMs < lo || delayMs > hi) continue;
            float t = (delayMs - lo) / (hi - lo);
            float e0 = energy * (1f - t);
            float e1 = energy * t;
            binEnergy[b] += e0;
            binPanWeighted[b] += pan * e0;
            binEnergy[b + 1] += e1;
            binPanWeighted[b + 1] += pan * e1;
            primaryBin = t < 0.5f ? b : b + 1;
            return;
        }
        primaryBin = last;
    }

    private static float ComputeDiffractionAngle(Vector3 listener, Vector3 portal, Vector3 source)
    {
        Vector3 v1 = portal - listener;
        Vector3 v2 = source - portal;
        float l1 = v1.Length();
        float l2 = v2.Length();
        if (l1 < 1e-4f || l2 < 1e-4f) return 0f;
        float cos = Math.Clamp(Vector3.Dot(v1 / l1, v2 / l2), -1f, 1f);
        return MathF.Acos(cos);
    }

    private static float DbToPower(float db) => MathF.Pow(10f, db / 10f);

    private static float PowerToDb(float power) => power > 1e-9f ? 10f * MathF.Log10(power) : -90f;

    private static float LogLerp(float from, float to, float blend) =>
        from > 0f && to > 0f
            ? MathF.Exp(MathF.Log(from) + (MathF.Log(to) - MathF.Log(from)) * Math.Clamp(blend, 0f, 1f))
            : from;

    private static Vector3[] BuildFibonacciSphere(int count)
    {
        var dirs = new Vector3[count];
        float goldenAngle = MathF.PI * (3f - MathF.Sqrt(5f));
        for (int i = 0; i < count; i++)
        {
            float y = 1f - (2f * i + 1f) / count;
            float radius = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
            float theta = goldenAngle * i;
            dirs[i] = Vector3.Normalize(new Vector3(MathF.Cos(theta) * radius, y, MathF.Sin(theta) * radius));
        }
        return dirs;
    }
}
