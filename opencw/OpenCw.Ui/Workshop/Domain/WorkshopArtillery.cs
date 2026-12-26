using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed record ArtilleryPieceState(
    string Id,
    string SettlementId,
    double X,
    double Y,
    double Z,
    bool Assigned,
    bool Damaged = false);

public sealed record ArtilleryBarrageShell(
    string SettlementId,
    string PieceId,
    double OriginX,
    double OriginY,
    double OriginZ,
    double TargetX,
    double TargetY,
    double TargetZ,
    double LaunchAtSeconds,
    double ImpactAtSeconds,
    double Damage,
    double BlastRadiusMeters);

public sealed record ArtilleryBarragePlan(
    string SettlementId,
    string PieceId,
    IReadOnlyList<ArtilleryBarrageShell> Shells);

public static class ArtilleryConstants
{
    public const double DefaultMinRangeMeters = 45.0;
    public const double DefaultMaxRangeMeters = 450.0;
    public const int DefaultSalvoCount = 5;
    public const double DefaultInitialDelaySeconds = 8.0;
    public const double DefaultShellIntervalSeconds = 2.0;
    public const double DefaultFlightSeconds = 3.5;
    public const double DefaultSpreadRadiusMeters = 8.0;
    public const double DefaultDamage = 250.0;
    public const double DefaultBlastRadiusMeters = 12.0;
    public const string ArtilleryKeyword = "WorkshopArtillery";
    public const string SmokeGrenadeToken = "ArtillerySmoke";
    public const string ConfirmationToast = "Artillery smoke confirmed. Bombardment inbound.";
    public const string OutOfRangeToast = "No manned artillery within bombardment range.";
}

public static class ArtilleryClassifier
{
    private static readonly string[] SmokeMarkers =
    [
        "ArtillerySmoke",
        "ArtillerySignal",
        "SmokeGrenadeArtillery",
        "MinutemenArtillery",
    ];

    private static readonly string[] PieceMarkers =
    [
        "WorkshopArtillery",
        "ArtilleryPiece",
        "Howitzer",
        "Mortar",
    ];

    public static bool IsArtillerySmokeGrenade(string? weaponEditorId, string? projectileEditorId = null, IEnumerable<string>? keywords = null)
    {
        if (MatchesAny(weaponEditorId, SmokeMarkers) || MatchesAny(projectileEditorId, SmokeMarkers))
            return true;
        if (keywords is not null)
        {
            foreach (var kw in keywords)
                if (MatchesAny(kw, SmokeMarkers)) return true;
        }
        return false;
    }

    public static bool IsArtilleryPiece(string? editorId, string? name = null, IEnumerable<string>? keywords = null)
    {
        if (MatchesAny(editorId, PieceMarkers) || MatchesAny(name, PieceMarkers))
            return true;
        if (keywords is not null)
        {
            foreach (var kw in keywords)
                if (MatchesAny(kw, PieceMarkers)) return true;
        }
        return false;
    }

    private static bool MatchesAny(string? text, string[] markers)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var marker in markers)
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

public sealed class ArtilleryBatteryRegistry
{
    private readonly Dictionary<string, ArtilleryPieceState> _pieces = new(StringComparer.Ordinal);

    public static ArtilleryBatteryRegistry Current { get; } = new();

    public IReadOnlyCollection<ArtilleryPieceState> All => _pieces.Values;

    public void Register(ArtilleryPieceState piece)
    {
        ArgumentNullException.ThrowIfNull(piece);
        ArgumentException.ThrowIfNullOrEmpty(piece.Id);
        _pieces[piece.Id] = piece;
    }

    public bool Remove(string pieceId) => !string.IsNullOrEmpty(pieceId) && _pieces.Remove(pieceId);

    public void Clear() => _pieces.Clear();

    public ArtilleryPieceState? NearestInRange(
        double smokeX,
        double smokeY,
        double smokeZ,
        IReadOnlySet<string>? ownedSettlements = null,
        double minRangeMeters = ArtilleryConstants.DefaultMinRangeMeters,
        double maxRangeMeters = ArtilleryConstants.DefaultMaxRangeMeters)
    {
        ArtilleryPieceState? best = null;
        var bestDist = double.PositiveInfinity;
        foreach (var piece in _pieces.Values)
        {
            if (!piece.Assigned || piece.Damaged) continue;
            if (ownedSettlements is not null && !ownedSettlements.Contains(piece.SettlementId)) continue;
            var dx = smokeX - piece.X;
            var dy = smokeY - piece.Y;
            var dz = smokeZ - piece.Z;
            var dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!double.IsFinite(dist) || dist < minRangeMeters || dist > maxRangeMeters) continue;
            if (dist < bestDist)
            {
                best = piece;
                bestDist = dist;
            }
        }
        return best;
    }
}

public static class ArtilleryPlanner
{
    public static ArtilleryBarragePlan? TryPlanBarrage(
        double smokeX,
        double smokeY,
        double smokeZ,
        double nowSeconds,
        IReadOnlyList<ArtilleryPieceState> pieces,
        IReadOnlySet<string>? ownedSettlements = null,
        int salvoCount = ArtilleryConstants.DefaultSalvoCount,
        double initialDelaySeconds = ArtilleryConstants.DefaultInitialDelaySeconds,
        double intervalSeconds = ArtilleryConstants.DefaultShellIntervalSeconds,
        double spreadRadiusMeters = ArtilleryConstants.DefaultSpreadRadiusMeters,
        double minRangeMeters = ArtilleryConstants.DefaultMinRangeMeters,
        double maxRangeMeters = ArtilleryConstants.DefaultMaxRangeMeters,
        double flightSeconds = ArtilleryConstants.DefaultFlightSeconds,
        double damage = ArtilleryConstants.DefaultDamage,
        double blastRadiusMeters = ArtilleryConstants.DefaultBlastRadiusMeters,
        int seed = 0)
    {
        if (pieces is null || pieces.Count == 0 || salvoCount <= 0 || !double.IsFinite(nowSeconds))
            return null;
        ArtilleryPieceState? chosen = null;
        var bestDist = double.PositiveInfinity;
        foreach (var piece in pieces)
        {
            if (!piece.Assigned || piece.Damaged) continue;
            if (ownedSettlements is not null && !ownedSettlements.Contains(piece.SettlementId)) continue;
            var dx = smokeX - piece.X;
            var dy = smokeY - piece.Y;
            var dz = smokeZ - piece.Z;
            var dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!double.IsFinite(dist) || dist < minRangeMeters || dist > maxRangeMeters) continue;
            if (dist < bestDist)
            {
                chosen = piece;
                bestDist = dist;
            }
        }
        if (chosen is null) return null;
        var rng = new Random(seed == 0 ? HashCode.Combine(smokeX, smokeZ, nowSeconds) : seed);
        var shells = new List<ArtilleryBarrageShell>(salvoCount);
        var clampedInterval = Math.Max(0.25, intervalSeconds);
        var clampedDelay = Math.Max(0.0, initialDelaySeconds);
        var clampedFlight = Math.Max(0.5, flightSeconds);
        var clampedSpread = Math.Max(0.0, spreadRadiusMeters);
        for (var i = 0; i < salvoCount; i++)
        {
            var angle = rng.NextDouble() * Math.PI * 2.0;
            var radius = Math.Sqrt(rng.NextDouble()) * clampedSpread;
            var tx = smokeX + Math.Cos(angle) * radius;
            var tz = smokeZ + Math.Sin(angle) * radius;
            var launchAt = nowSeconds + clampedDelay + i * clampedInterval;
            shells.Add(new ArtilleryBarrageShell(
                chosen.SettlementId,
                chosen.Id,
                chosen.X,
                chosen.Y,
                chosen.Z,
                tx,
                smokeY,
                tz,
                launchAt,
                launchAt + clampedFlight,
                damage,
                blastRadiusMeters));
        }
        return new ArtilleryBarragePlan(chosen.SettlementId, chosen.Id, shells);
    }
}

public sealed class ArtilleryBarrageScheduler
{
    private readonly List<ArtilleryBarrageShell> _pending = [];

    public static ArtilleryBarrageScheduler Current { get; } = new();

    public int ActiveCount => _pending.Count;

    public void Schedule(ArtilleryBarragePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var shell in plan.Shells)
            _pending.Add(shell);
    }

    public IReadOnlyList<ArtilleryBarrageShell> CollectDueImpacts(double nowSeconds)
    {
        if (_pending.Count == 0 || !double.IsFinite(nowSeconds)) return [];
        var due = new List<ArtilleryBarrageShell>();
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].ImpactAtSeconds > nowSeconds) continue;
            due.Add(_pending[i]);
            _pending.RemoveAt(i);
        }
        due.Sort((a, b) => a.ImpactAtSeconds.CompareTo(b.ImpactAtSeconds));
        return due;
    }

    public void Clear() => _pending.Clear();
}
