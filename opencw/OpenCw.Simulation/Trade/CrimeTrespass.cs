namespace OpenCommonwealth.Services.Ui.Trade;

public enum TrespassStep { Wait, Warn, Alarm }

public static class TrespassRules
{
    public const float ApproachUnits = 500f;
    public const string PublicAreaFlag = "Public Area";
    public const string HandChangedFlag = "Hand Changed";

    public static bool Trespasses(bool publicArea, bool handChanged, bool allowed) => !publicArea && !handChanged && !allowed;
}

public sealed class TrespassWarnings
{
    private double _timer;

    public int Given { get; private set; }

    public TrespassStep Tick(double delta, int limit, double interval)
    {
        if (_timer > 0) _timer -= delta;
        if (limit == 0 || Given > limit && _timer <= 0) return TrespassStep.Alarm;
        if (_timer > 0) return TrespassStep.Wait;
        _timer += interval;
        Given++;
        return TrespassStep.Warn;
    }
}
