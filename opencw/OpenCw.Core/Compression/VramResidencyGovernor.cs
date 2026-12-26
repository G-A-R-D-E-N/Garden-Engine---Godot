namespace OpenCommonwealth.Services.Compression;

public readonly record struct VramResidencySnapshot(
    long TextureStreamedBytes,
    long TerrainReservedBytes,
    long HlodResidentBytes,
    long HlodModelBytes,
    long TotalVideoMemBytes);

public readonly record struct VramResidencyDecision(
    uint TextureBudgetMbOverride,
    int MinLodOverride,
    int PressurePercent,
    bool Changed);

public sealed class VramResidencyGovernor
{
    public const double DefaultStepIntervalSeconds = 0.25;
    public const double DefaultMinFlushIntervalSeconds = 5.0;
    public const int HighWaterPercent = 92;
    public const int LowWaterPercent = 80;
    public const double EscalateHoldSeconds = 0.50;
    public const double RelaxCooldownSeconds = 3.00;
    public const int MaxPressureMinLod = 2;
    public const uint NoBudgetOverride = uint.MaxValue;

    private double _sinceStep;
    private double _highPressureSeconds;
    private double _lowPressureSeconds;
    private int _minLodOverride = -1;
    private uint _lastBudgetOverride = uint.MaxValue;
    private int _lastMinLodOverride = int.MinValue;
    private int _lastConfiguredBudgetMb = -1;
    private CompressionTier _lastTier = CompressionTier.High;
    private bool _hasApplied;
    private VramResidencyDecision _lastDecision = new(uint.MaxValue, -1, 0, false);

    public bool HasApplied => _hasApplied;

    public VramResidencyDecision LastDecision => _lastDecision;

    public bool IsStepDue(double deltaSeconds, int configuredTextureBudgetMb, CompressionTier tier)
    {
        bool configChanged = !_hasApplied
            || configuredTextureBudgetMb != _lastConfiguredBudgetMb
            || tier != _lastTier;
        if (configChanged) return true;
        double dt = double.IsFinite(deltaSeconds) && deltaSeconds > 0.0 ? deltaSeconds : 0.0;
        if (_sinceStep + dt < DefaultStepIntervalSeconds)
        {
            _sinceStep += dt;
            return false;
        }
        return true;
    }

    public static bool ShouldFlushAfterLoad(
        bool afterLoad,
        double nowSeconds,
        ref double lastFlushSeconds,
        double minIntervalSeconds = DefaultMinFlushIntervalSeconds)
    {
        if (!afterLoad || !double.IsFinite(nowSeconds)) return false;
        if (double.IsFinite(lastFlushSeconds) && nowSeconds - lastFlushSeconds < minIntervalSeconds)
            return false;
        lastFlushSeconds = nowSeconds;
        return true;
    }

    public VramResidencyDecision Step(
        double deltaSeconds,
        CompressionTierBudget tierBudget,
        int configuredTextureBudgetMb,
        VramResidencySnapshot snapshot)
    {
        double dt = double.IsFinite(deltaSeconds) && deltaSeconds > 0.0 ? deltaSeconds : 0.0;
        bool configChanged = !_hasApplied
            || configuredTextureBudgetMb != _lastConfiguredBudgetMb
            || tierBudget.Tier != _lastTier;
        _sinceStep += dt;
        if (!configChanged && _sinceStep < DefaultStepIntervalSeconds)
        {
            return _lastDecision with { Changed = false };
        }

        double elapsed = _hasApplied ? _sinceStep : dt;
        _sinceStep = 0.0;
        _lastConfiguredBudgetMb = configuredTextureBudgetMb;
        _lastTier = tierBudget.Tier;

        long baseBudgetMb = configuredTextureBudgetMb > 0 ? configuredTextureBudgetMb : tierBudget.TextureVramBudgetMb;
        long terrainMb = BytesToMiB(snapshot.TerrainReservedBytes);
        long hlodMb = BytesToMiB(Math.Max(0, snapshot.HlodResidentBytes) + Math.Max(0, snapshot.HlodModelBytes));
        long hlodExcessMb = Math.Max(0, hlodMb - tierBudget.GeometryVramBudgetMb);
        long targetTextureBudgetMb = Math.Max(0, baseBudgetMb - terrainMb - hlodExcessMb);
        uint budgetOverride = (uint)Math.Min(targetTextureBudgetMb, 65535L);

        long totalBudgetMb = Math.Max(1, baseBudgetMb + tierBudget.GeometryVramBudgetMb);
        long trackedMb = BytesToMiB(snapshot.TextureStreamedBytes) + terrainMb + hlodMb;
        long residentMb = Math.Max(trackedMb, BytesToMiB(snapshot.TotalVideoMemBytes));
        int pressurePercent = (int)Math.Clamp((residentMb * 100L) / totalBudgetMb, 0, 200);

        UpdateMinLodHysteresis(elapsed, pressurePercent);

        bool changed = !_hasApplied
            || budgetOverride != _lastBudgetOverride
            || _minLodOverride != _lastMinLodOverride;
        _lastBudgetOverride = budgetOverride;
        _lastMinLodOverride = _minLodOverride;
        _hasApplied = true;
        _lastDecision = new VramResidencyDecision(budgetOverride, _minLodOverride, pressurePercent, changed);
        return _lastDecision;
    }

    public void Reset()
    {
        _sinceStep = 0.0;
        _highPressureSeconds = 0.0;
        _lowPressureSeconds = 0.0;
        _minLodOverride = -1;
        _lastBudgetOverride = uint.MaxValue;
        _lastMinLodOverride = int.MinValue;
        _lastConfiguredBudgetMb = -1;
        _lastTier = CompressionTier.High;
        _hasApplied = false;
        _lastDecision = new VramResidencyDecision(uint.MaxValue, -1, 0, false);
    }

    public static CompressionTier TierForTextureBudgetMb(int budgetMb)
    {
        if (budgetMb <= 0) return CompressionTier.High;
        if (budgetMb <= 2560) return CompressionTier.Low;
        if (budgetMb <= 4608) return CompressionTier.Medium;
        if (budgetMb <= 6144) return CompressionTier.High;
        if (budgetMb <= 7936) return CompressionTier.Ultra;
        return CompressionTier.Reference;
    }

    public static long BytesToMiB(long bytes) =>
        bytes <= 0 ? 0 : (bytes + (1L << 20) - 1) >> 20;

    public static uint CaptureBaselineOverride(uint liveOverride, long terrainReservedBytes, int projectBudgetMb)
    {
        if (liveOverride == NoBudgetOverride || terrainReservedBytes <= 0)
        {
            return liveOverride;
        }

        long terrainMb = BytesToMiB(terrainReservedBytes);
        if (liveOverride == 0 && projectBudgetMb > 0 && terrainMb >= projectBudgetMb)
        {
            return NoBudgetOverride;
        }

        long restoredMb = liveOverride + terrainMb;
        if (projectBudgetMb > 0 && restoredMb == projectBudgetMb)
        {
            return NoBudgetOverride;
        }

        return (uint)Math.Min(restoredMb, 65535L);
    }

    public static uint? ComputeReleaseOverride(
        uint liveOverride,
        uint lastWrittenOverride,
        uint baselineOverride,
        long currentTerrainReservedBytes,
        int projectBudgetMb)
    {
        if (liveOverride != lastWrittenOverride)
        {
            return null;
        }

        if (currentTerrainReservedBytes <= 0)
        {
            return baselineOverride;
        }

        long effectiveBaseMb = baselineOverride != NoBudgetOverride
            ? baselineOverride
            : (projectBudgetMb > 0 ? projectBudgetMb : 512);
        long terrainMb = BytesToMiB(currentTerrainReservedBytes);
        long terrainOnlyMb = Math.Max(0, effectiveBaseMb - terrainMb);
        return (uint)Math.Min(terrainOnlyMb, 65535L);
    }

    private void UpdateMinLodHysteresis(double elapsed, int pressurePercent)
    {
        if (pressurePercent >= HighWaterPercent)
        {
            _lowPressureSeconds = 0.0;
            _highPressureSeconds += elapsed;
            if (_highPressureSeconds >= EscalateHoldSeconds)
            {
                _highPressureSeconds = 0.0;
                if (_minLodOverride < 0)
                {
                    _minLodOverride = 1;
                }
                else if (_minLodOverride < MaxPressureMinLod)
                {
                    _minLodOverride++;
                }
            }
            return;
        }

        _highPressureSeconds = 0.0;
        if (pressurePercent <= LowWaterPercent && _minLodOverride > 0)
        {
            _lowPressureSeconds += elapsed;
            if (_lowPressureSeconds >= RelaxCooldownSeconds)
            {
                _lowPressureSeconds = 0.0;
                _minLodOverride = _minLodOverride <= 1 ? -1 : _minLodOverride - 1;
            }
        }
        else
        {
            _lowPressureSeconds = 0.0;
        }
    }
}
