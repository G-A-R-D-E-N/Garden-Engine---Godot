using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace OpenCommonwealth.Services.Compression;

public enum Gnmp2MaterialRoute : byte
{
    StexFallback = 0,
    NeuralNtc1 = 1,
    NeuralGnm2 = 2,
}

public readonly record struct Gnmp2DecodeJob(
    string MaterialKey,
    string ContainerPath,
    int TargetMipLevel,
    float CameraDistanceMeters);

public readonly record struct Gnmp2FrameDrainResult(
    int JobsDispatched,
    int JobsRemaining,
    double ElapsedMs,
    int JobsFailed = 0);

public sealed class Gnmp2MaterialBridge
{
    public const double DefaultFrameBudgetMs = 2.0;
    public const float Mip0DistanceMeters = 16.0f;
    public const float Mip1DistanceMeters = 48.0f;

    private static readonly string[] StexPinnedSubstrings =
    [
        "interface/",
        "menus/",
        "hud/",
        "fonts/",
        "swf/",
        "decals/",
        "effects/decals/",
        "pipboy/",
    ];

    private readonly List<Gnmp2DecodeJob> _pending = [];
    private readonly Dictionary<string, int> _residentMipByKey = new(StringComparer.OrdinalIgnoreCase);

    public int PendingCount => _pending.Count;

    public static bool RequiresStexFallback(string materialPath)
    {
        if (string.IsNullOrWhiteSpace(materialPath))
            return true;
        string norm = materialPath.Replace('\\', '/');
        for (int i = 0; i < StexPinnedSubstrings.Length; i++)
        {
            if (norm.Contains(StexPinnedSubstrings[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static int SelectTargetMipLevel(float cameraDistanceMeters)
    {
        if (!float.IsFinite(cameraDistanceMeters) || cameraDistanceMeters > Mip1DistanceMeters)
            return 2;
        if (cameraDistanceMeters <= Mip0DistanceMeters)
            return 0;
        return 1;
    }

    public static Gnmp2MaterialRoute ResolveRoute(string materialPath, bool hasNtc1File, bool hasGnm2File)
    {
        if (RequiresStexFallback(materialPath))
            return Gnmp2MaterialRoute.StexFallback;
        if (hasNtc1File)
            return Gnmp2MaterialRoute.NeuralNtc1;
        if (hasGnm2File)
            return Gnmp2MaterialRoute.NeuralGnm2;
        return Gnmp2MaterialRoute.StexFallback;
    }

    public bool RequestMaterial(string materialKey, string containerPath, float cameraDistanceMeters)
    {
        if (RequiresStexFallback(materialKey))
            return false;
        float distance = float.IsFinite(cameraDistanceMeters) && cameraDistanceMeters >= 0.0f
            ? cameraDistanceMeters
            : float.MaxValue;

        int targetMip = SelectTargetMipLevel(distance);
        if (_residentMipByKey.TryGetValue(materialKey, out int currentMip) && currentMip <= targetMip)
            return false;

        for (int i = 0; i < _pending.Count; i++)
        {
            if (string.Equals(_pending[i].MaterialKey, materialKey, StringComparison.OrdinalIgnoreCase))
            {
                if (targetMip < _pending[i].TargetMipLevel || distance < _pending[i].CameraDistanceMeters)
                    _pending[i] = new Gnmp2DecodeJob(materialKey, containerPath, Math.Min(targetMip, _pending[i].TargetMipLevel), Math.Min(distance, _pending[i].CameraDistanceMeters));
                return true;
            }
        }

        _pending.Add(new Gnmp2DecodeJob(materialKey, containerPath, targetMip, distance));
        return true;
    }

    public Gnmp2FrameDrainResult ProcessFrameQueue(
        Func<Gnmp2DecodeJob, bool> gpuDispatcher,
        double maxFrameBudgetMs = DefaultFrameBudgetMs)
    {
        ArgumentNullException.ThrowIfNull(gpuDispatcher);
        if (_pending.Count == 0)
            return new Gnmp2FrameDrainResult(0, 0, 0.0, 0);

        double budget = double.IsFinite(maxFrameBudgetMs) && maxFrameBudgetMs > 0.0
            ? maxFrameBudgetMs
            : DefaultFrameBudgetMs;
        _pending.Sort(static (a, b) => a.CameraDistanceMeters.CompareTo(b.CameraDistanceMeters));

        var sw = Stopwatch.StartNew();
        int attempted = 0;
        int dispatched = 0;
        int failed = 0;
        List<Gnmp2DecodeJob>? retryNextFrame = null;
        while (_pending.Count > 0)
        {
            if (attempted > 0 && sw.Elapsed.TotalMilliseconds >= budget)
                break;

            Gnmp2DecodeJob job = _pending[0];
            _pending.RemoveAt(0);
            attempted++;
            if (gpuDispatcher(job))
            {
                _residentMipByKey[job.MaterialKey] = job.TargetMipLevel;
                dispatched++;
            }
            else
            {
                failed++;
                retryNextFrame ??= [];
                retryNextFrame.Add(job);
            }
        }
        if (retryNextFrame is not null)
        {
            for (int i = 0; i < retryNextFrame.Count; i++)
                _pending.Add(retryNextFrame[i]);
        }
        sw.Stop();
        return new Gnmp2FrameDrainResult(dispatched, _pending.Count, sw.Elapsed.TotalMilliseconds, failed);
    }

    public int GetResidentMipLevel(string materialKey) =>
        _residentMipByKey.TryGetValue(materialKey, out int mip) ? mip : -1;
}
