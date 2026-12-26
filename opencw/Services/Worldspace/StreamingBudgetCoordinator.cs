using System.Diagnostics;

namespace OpenCommonwealth.Services.Worldspace;

public sealed class StreamingBudgetCoordinator
{
    public const int EvictionBackpressureThreshold = 4;

    private readonly Stopwatch _integrationClock = new();
    private int _integrated;
    private int _evicted;
    private int _integrationLimit;
    private double _integrationMilliseconds;

    public double ElapsedIntegrationMilliseconds => _integrationClock.Elapsed.TotalMilliseconds;

    public void BeginFrame(bool loadingMode, int cellsPerFrame, double integrationMilliseconds)
    {
        _integrationLimit = loadingMode ? 16 : cellsPerFrame;
        _integrationMilliseconds = loadingMode ? 100.0 : integrationMilliseconds;
        _integrated = 0;
        _evicted = 0;
        _integrationClock.Restart();
    }

    public bool CanIntegrate => _integrated < _integrationLimit
        && _integrationClock.Elapsed.TotalMilliseconds < _integrationMilliseconds;

    public bool CanEvict(int limit) => _evicted < limit;

    public bool CanEvictWithinBudget(int limit, bool loadingMode, int queuedEvictions) =>
        ShouldEvictThisFrame(
            loadingMode,
            _evicted,
            limit,
            _integrationClock.Elapsed.TotalMilliseconds,
            _integrationMilliseconds,
            queuedEvictions);

    public static bool ShouldEvictThisFrame(
        bool loadingMode,
        int evictedThisFrame,
        int limit,
        double elapsedMs,
        double budgetMs,
        int queuedEvictions)
    {
        if (evictedThisFrame >= limit) return false;
        if (loadingMode) return true;
        if (elapsedMs < budgetMs) return true;
        return queuedEvictions > EvictionBackpressureThreshold && evictedThisFrame == 0;
    }

    public void Integrated() => _integrated++;

    public void Evicted() => _evicted++;
}
