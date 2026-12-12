using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace OpenCommonwealth.Services.Worldspace;

public sealed record SoakBudget(
    double MinAverageFps = 60.0,
    double MaxP95FrameMs = 16.67,
    double MaxP99FrameMs = 25.0,
    double MaxSingleHitchMs = 50.0,
    int MaxHitchCount = 3,
    double MaxMemoryGrowthMb = 256.0,
    int MaxFailedCellLoads = 0,
    int MaxPlayerFalls = 0,
    int WarmupFrames = 60,
    int MinSamples = 120);

public sealed record SoakConfig(
    double DurationSeconds,
    string ReportPath,
    float RouteRadiusMeters,
    float WalkSpeedMetersPerSecond,
    SoakBudget Budget)
{
    public const float DefaultRadiusMeters = 80.0f;
    public const float DefaultSpeedMetersPerSecond = 6.0f;

    public bool Enabled => DurationSeconds > 0.0;

    public static SoakConfig Disabled { get; } = new(0.0, "", DefaultRadiusMeters, DefaultSpeedMetersPerSecond, new SoakBudget());

    public static SoakConfig ParseArgs(IReadOnlyList<string> args)
    {
        double duration = 0.0;
        string reportPath = "";
        float radius = DefaultRadiusMeters;
        float speed = DefaultSpeedMetersPerSecond;
        var budget = new SoakBudget();

        for (int i = 0; i + 1 < args.Count; i++)
        {
            var value = args[i + 1];
            switch (args[i])
            {
                case "--soak":
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) && double.IsFinite(sec) && sec > 0.0)
                        duration = sec;
                    break;
                case "--soak-report":
                    reportPath = value;
                    break;
                case "--soak-radius":
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && float.IsFinite(r) && r >= 8.0f)
                        radius = r;
                    break;
                case "--soak-speed":
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && float.IsFinite(s) && s >= 0.5f)
                        speed = s;
                    break;
                case "--soak-min-fps":
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps) && double.IsFinite(fps) && fps > 0.0)
                        budget = budget with { MinAverageFps = fps };
                    break;
                case "--soak-warmup":
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var warmup) && warmup >= 0)
                        budget = budget with { WarmupFrames = warmup };
                    break;
            }
        }

        return duration > 0.0
            ? new SoakConfig(duration, reportPath, radius, speed, budget)
            : Disabled;
    }
}

public readonly record struct SoakWaypoint(float X, float Z);

public readonly record struct SoakPose(float X, float Z, float YawRadians);

public sealed class SoakRoute
{
    private readonly SoakWaypoint[] _points;
    private readonly float[] _segmentLengths;
    private readonly float _perimeter;
    private float _distance;

    public IReadOnlyList<SoakWaypoint> Waypoints => _points;
    public float PerimeterMeters => _perimeter;

    public SoakRoute(float originX, float originZ, float radiusMeters)
    {
        float r = MathF.Max(8.0f, radiusMeters);
        float diag = r * 0.70710678f;
        _points =
        [
            new SoakWaypoint(originX, originZ),
            new SoakWaypoint(originX + r, originZ),
            new SoakWaypoint(originX + diag, originZ - diag),
            new SoakWaypoint(originX, originZ - r),
            new SoakWaypoint(originX - diag, originZ - diag),
            new SoakWaypoint(originX - r, originZ),
            new SoakWaypoint(originX - diag, originZ + diag),
            new SoakWaypoint(originX, originZ + r),
        ];
        _segmentLengths = new float[_points.Length];
        float total = 0f;
        for (int i = 0; i < _points.Length; i++)
        {
            var a = _points[i];
            var b = _points[(i + 1) % _points.Length];
            float dx = b.X - a.X;
            float dz = b.Z - a.Z;
            float len = MathF.Sqrt(dx * dx + dz * dz);
            _segmentLengths[i] = len;
            total += len;
        }
        _perimeter = MathF.Max(1f, total);
    }

    public SoakPose Advance(float deltaMeters)
    {
        if (deltaMeters > 0f && float.IsFinite(deltaMeters))
            _distance = (_distance + deltaMeters) % _perimeter;

        float remaining = _distance;
        for (int i = 0; i < _points.Length; i++)
        {
            float seg = _segmentLengths[i];
            if (remaining <= seg || i == _points.Length - 1)
            {
                var a = _points[i];
                var b = _points[(i + 1) % _points.Length];
                float t = seg > 1e-4f ? Math.Clamp(remaining / seg, 0f, 1f) : 0f;
                float x = a.X + (b.X - a.X) * t;
                float z = a.Z + (b.Z - a.Z) * t;
                float yaw = MathF.Atan2(-(b.X - a.X), -(b.Z - a.Z));
                return new SoakPose(x, z, yaw);
            }
            remaining -= seg;
        }
        return new SoakPose(_points[0].X, _points[0].Z, 0f);
    }
}

public readonly record struct SoakSample(
    double FrameMs,
    long ManagedMemoryBytes,
    int ResidentCells,
    int FailedCellLoads,
    int GridX,
    int GridY,
    bool PlayerFell = false);

public sealed record SoakReport(
    int WarmupFrames,
    int MeasuredFrames,
    double ElapsedSeconds,
    double AverageFps,
    double P50FrameMs,
    double P95FrameMs,
    double P99FrameMs,
    double MaxFrameMs,
    int HitchCount,
    int PeakResidentCells,
    int CellsVisited,
    int MaxFailedCellLoads,
    int PlayerFalls,
    double StartManagedMb,
    double PeakManagedMb,
    double EndManagedMb,
    double MemoryGrowthMb)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

public sealed record SoakVerdict(bool Passed, IReadOnlyList<string> FailureReasons, SoakReport Report)
{
    public string FormatSummaryLine()
    {
        var r = Report;
        var status = Passed ? "PASS" : "FAIL";
        var baseText = string.Create(
            CultureInfo.InvariantCulture,
            $"[WorldPlay] SOAK {status} frames={r.MeasuredFrames} elapsed={r.ElapsedSeconds:F1}s avg_fps={r.AverageFps:F1} p95_ms={r.P95FrameMs:F2} p99_ms={r.P99FrameMs:F2} max_ms={r.MaxFrameMs:F2} hitches={r.HitchCount} cells={r.CellsVisited} mem_growth_mb={r.MemoryGrowthMb:F1} failed_loads={r.MaxFailedCellLoads} falls={r.PlayerFalls}");
        return FailureReasons.Count == 0
            ? baseText
            : $"{baseText} reasons=[{string.Join("; ", FailureReasons)}]";
    }
}

public sealed class SoakCollector
{
    private const double BytesPerMb = 1024.0 * 1024.0;

    private readonly SoakBudget _budget;
    private readonly List<double> _frameMs = new(4096);
    private readonly HashSet<(int X, int Y)> _visitedCells = [];
    private int _warmupSeen;
    private double _elapsedMs;
    private int _hitches;
    private int _peakResident;
    private int _maxFailedLoads;
    private int _playerFalls;
    private long _startBytes = -1;
    private long _peakBytes;
    private long _endBytes;

    public int MeasuredCount => _frameMs.Count;
    public int WarmupSeen => _warmupSeen;
    public double MeasuredElapsedSeconds => _elapsedMs / 1000.0;

    public SoakCollector(SoakBudget? budget = null)
    {
        _budget = budget ?? new SoakBudget();
    }

    public void Record(SoakSample sample)
    {
        if (_warmupSeen < _budget.WarmupFrames)
        {
            _warmupSeen++;
            return;
        }

        if (sample.PlayerFell) _playerFalls++;
        if (sample.FailedCellLoads > _maxFailedLoads) _maxFailedLoads = sample.FailedCellLoads;
        if (sample.ResidentCells > _peakResident) _peakResident = sample.ResidentCells;
        _visitedCells.Add((sample.GridX, sample.GridY));

        double ms = double.IsFinite(sample.FrameMs) && sample.FrameMs > 0.0 ? sample.FrameMs : 0.01;
        _frameMs.Add(ms);
        _elapsedMs += ms;
        if (ms > _budget.MaxSingleHitchMs) _hitches++;

        long mem = Math.Max(0L, sample.ManagedMemoryBytes);
        if (_startBytes < 0) _startBytes = mem;
        if (mem > _peakBytes) _peakBytes = mem;
        _endBytes = mem;
    }

    public SoakVerdict Evaluate(string? abortReason = null)
    {
        var sorted = new double[_frameMs.Count];
        _frameMs.CopyTo(sorted);
        Array.Sort(sorted);

        double elapsedSec = _elapsedMs / 1000.0;
        double avgFps = elapsedSec > 0.0 ? _frameMs.Count / elapsedSec : 0.0;
        double p50 = Percentile(sorted, 0.50);
        double p95 = Percentile(sorted, 0.95);
        double p99 = Percentile(sorted, 0.99);
        double maxMs = sorted.Length > 0 ? sorted[^1] : 0.0;
        double startMb = _startBytes > 0 ? _startBytes / BytesPerMb : 0.0;
        double peakMb = _peakBytes / BytesPerMb;
        double endMb = _endBytes / BytesPerMb;
        double growthMb = Math.Max(0.0, endMb - startMb);

        var report = new SoakReport(
            _warmupSeen,
            _frameMs.Count,
            elapsedSec,
            avgFps,
            p50,
            p95,
            p99,
            maxMs,
            _hitches,
            _peakResident,
            _visitedCells.Count,
            _maxFailedLoads,
            _playerFalls,
            startMb,
            peakMb,
            endMb,
            growthMb);

        var reasons = new List<string>();
        if (!string.IsNullOrWhiteSpace(abortReason))
            reasons.Add(abortReason);
        if (report.MeasuredFrames < _budget.MinSamples)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"samples {report.MeasuredFrames} < {_budget.MinSamples}"));
        if (report.AverageFps < _budget.MinAverageFps)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"avg_fps {report.AverageFps:F1} < {_budget.MinAverageFps:F1}"));
        if (report.P95FrameMs > _budget.MaxP95FrameMs)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"p95_ms {report.P95FrameMs:F2} > {_budget.MaxP95FrameMs:F2}"));
        if (report.P99FrameMs > _budget.MaxP99FrameMs)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"p99_ms {report.P99FrameMs:F2} > {_budget.MaxP99FrameMs:F2}"));
        if (report.HitchCount > _budget.MaxHitchCount)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"hitches {report.HitchCount} > {_budget.MaxHitchCount}"));
        if (report.MemoryGrowthMb > _budget.MaxMemoryGrowthMb)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"mem_growth_mb {report.MemoryGrowthMb:F1} > {_budget.MaxMemoryGrowthMb:F1}"));
        if (report.MaxFailedCellLoads > _budget.MaxFailedCellLoads)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"failed_loads {report.MaxFailedCellLoads} > {_budget.MaxFailedCellLoads}"));
        if (report.PlayerFalls > _budget.MaxPlayerFalls)
            reasons.Add(string.Create(CultureInfo.InvariantCulture, $"falls {report.PlayerFalls} > {_budget.MaxPlayerFalls}"));

        return new SoakVerdict(reasons.Count == 0, reasons, report);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        int idx = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Length - 1)];
    }
}
