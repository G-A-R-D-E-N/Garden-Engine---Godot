using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Hud;

public sealed class HudCrosshairSpread
{
    public const double DefaultRadius = 19;
    public const double MinRadius = 12;
    public const double MaxRadius = 64;
    public const double EaseRate = 10;
    public const double ReferenceFovDegrees = 70;
    public const double StageHeight = 720;

    private double _current = DefaultRadius;
    private double _target = DefaultRadius;
    private double _bloom;

    public double CurrentRadius => _current;

    public double TargetRadius => _target;

    public void SetTarget(double radius)
    {
        if (!double.IsFinite(radius))
            return;
        _target = Math.Clamp(radius, MinRadius, MaxRadius);
    }

    public void AddBloom(double deltaPixels)
    {
        if (!double.IsFinite(deltaPixels) || deltaPixels <= 0)
            return;
        _bloom = Math.Min(MaxRadius - MinRadius, _bloom + deltaPixels);
        _current = Math.Clamp(Math.Max(_current, _target) + deltaPixels, MinRadius, MaxRadius);
    }

    public void Reset()
    {
        _current = DefaultRadius;
        _target = DefaultRadius;
        _bloom = 0;
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0)
            return;
        double decay = Math.Clamp(dt * EaseRate, 0, 1);
        _bloom = Math.Max(0, _bloom * (1 - decay));
        double desired = Math.Clamp(_target + _bloom, MinRadius, MaxRadius);
        _current += (desired - _current) * decay;
        if (Math.Abs(_current - desired) < 0.05)
            _current = desired;
    }

    public static double DegreesToStagePixels(double degrees, double fovDegrees = ReferenceFovDegrees)
    {
        if (!double.IsFinite(degrees) || degrees <= 0 || !double.IsFinite(fovDegrees) || fovDegrees <= 1)
            return 0;
        double halfFov = Math.Tan(fovDegrees * Math.PI / 360.0);
        if (halfFov <= 1e-6)
            return 0;
        return StageHeight * 0.5 * Math.Tan(Math.Min(degrees, 45) * Math.PI / 180.0) / halfFov;
    }

    public static double ComputeTargetRadius(bool aiming, bool moving, double? aimConeMinDegrees, double? aimConeMaxDegrees, double? aimConeIronSightsMultiplier = null)
    {
        double minDeg = aimConeMinDegrees is { } lo && double.IsFinite(lo) && lo > 0 ? lo : 0;
        double maxDeg = aimConeMaxDegrees is { } hi && double.IsFinite(hi) && hi > minDeg ? hi : minDeg;
        if (minDeg <= 0 && maxDeg <= 0)
            return DefaultRadius;
        double ironMult = aimConeIronSightsMultiplier is { } mult && double.IsFinite(mult) && mult >= 0 ? mult : 1;
        double spreadDeg = aiming ? minDeg * ironMult : (moving ? maxDeg : minDeg);
        return Math.Clamp(DefaultRadius + DegreesToStagePixels(spreadDeg), MinRadius, MaxRadius);
    }
}

public readonly record struct DirectionalHitArc(double RelativeBearingRadians, double RemainingSeconds, double DurationSeconds);

public sealed class HudDirectionalHitIndicator
{
    public const double DefaultDurationSeconds = 1.1;
    public const int MaxArcs = 4;

    private readonly List<DirectionalHitArc> _arcs = new(MaxArcs);

    public IReadOnlyList<DirectionalHitArc> Arcs => _arcs;

    public void Record(double relativeBearingRadians, double durationSeconds = DefaultDurationSeconds)
    {
        if (!double.IsFinite(relativeBearingRadians) || !double.IsFinite(durationSeconds) || durationSeconds <= 0)
            return;
        double angle = NormalizeSignedRadians(relativeBearingRadians);
        if (_arcs.Count >= MaxArcs)
            _arcs.RemoveAt(0);
        _arcs.Add(new DirectionalHitArc(angle, durationSeconds, durationSeconds));
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0 || _arcs.Count == 0)
            return;
        for (int i = _arcs.Count - 1; i >= 0; i--)
        {
            var arc = _arcs[i];
            double next = arc.RemainingSeconds - dt;
            if (next <= 0)
                _arcs.RemoveAt(i);
            else
                _arcs[i] = arc with { RemainingSeconds = next };
        }
    }

    public void Clear() => _arcs.Clear();

    public static double RelativeBearingRadians(double forwardX, double forwardZ, double deltaX, double deltaZ)
    {
        if (!double.IsFinite(forwardX) || !double.IsFinite(forwardZ) || !double.IsFinite(deltaX) || !double.IsFinite(deltaZ))
            return 0;
        double fLen = Math.Sqrt(forwardX * forwardX + forwardZ * forwardZ);
        double dLen = Math.Sqrt(deltaX * deltaX + deltaZ * deltaZ);
        if (fLen <= 1e-6 || dLen <= 1e-6)
            return 0;
        double fx = forwardX / fLen;
        double fz = forwardZ / fLen;
        double forwardDot = deltaX * fx + deltaZ * fz;
        double rightDot = deltaX * (-fz) + deltaZ * fx;
        return Math.Atan2(rightDot, forwardDot);
    }

    private static double NormalizeSignedRadians(double radians)
    {
        double wrapped = (radians + Math.PI) % (2 * Math.PI);
        if (wrapped < 0) wrapped += 2 * Math.PI;
        return wrapped - Math.PI;
    }
}

public enum ExplosiveIndicatorKind
{
    Grenade,
    Mine,
    Car,
}

public readonly record struct ExplosiveIndicatorEntry(double RelativeBearingRadians, ExplosiveIndicatorKind Kind, double Alpha = 1);

public sealed class HudExplosiveIndicatorModel
{
    public const int MaxIndicators = 4;

    private readonly List<ExplosiveIndicatorEntry> _entries = new(MaxIndicators);

    public IReadOnlyList<ExplosiveIndicatorEntry> Entries => _entries;

    public void Set(IReadOnlyList<ExplosiveIndicatorEntry> entries)
    {
        _entries.Clear();
        int limit = Math.Min(entries.Count, MaxIndicators);
        for (int i = 0; i < limit; i++)
        {
            var entry = entries[i];
            if (double.IsFinite(entry.RelativeBearingRadians) && double.IsFinite(entry.Alpha) && entry.Alpha > 0)
                _entries.Add(entry with { Alpha = Math.Clamp(entry.Alpha, 0, 1) });
        }
    }

    public void Clear() => _entries.Clear();

    public static double WarningRadiusMeters(double triggerRadius, bool triggerInMeters, double explosionOuterRadiusUnits, double unitsToMeters)
    {
        double scale = double.IsFinite(unitsToMeters) && unitsToMeters > 0 ? unitsToMeters : 0;
        double triggerMeters = double.IsFinite(triggerRadius) && triggerRadius > 0
            ? (triggerInMeters ? triggerRadius : triggerRadius * scale)
            : 0;
        double outerMeters = double.IsFinite(explosionOuterRadiusUnits) && explosionOuterRadiusUnits > 0
            ? explosionOuterRadiusUnits * scale
            : 0;
        return Math.Max(triggerMeters, outerMeters);
    }
}
