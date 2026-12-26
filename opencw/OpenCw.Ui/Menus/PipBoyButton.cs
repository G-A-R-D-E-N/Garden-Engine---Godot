namespace OpenCommonwealth.Services.Ui.Flow;

public enum PipBoyButtonResult
{
    None,
    Tap,
    Hold,
}

public sealed class PipBoyButton
{
    public const ulong HoldMilliseconds = 400;

    private ulong _downAt;
    private bool _holdable;
    private bool _held;

    public bool IsDown { get; private set; }

    public void Press(ulong now, bool holdable)
    {
        IsDown = true;
        _downAt = now;
        _holdable = holdable;
        _held = false;
    }

    public PipBoyButtonResult Poll(ulong now)
    {
        if (!IsDown || !_holdable || _held || now - _downAt < HoldMilliseconds)
            return PipBoyButtonResult.None;
        _held = true;
        return PipBoyButtonResult.Hold;
    }

    public PipBoyButtonResult Release(ulong now)
    {
        if (!IsDown)
            return PipBoyButtonResult.None;
        var result = Poll(now);
        if (!_held)
            result = PipBoyButtonResult.Tap;
        IsDown = false;
        return result;
    }

    public void Cancel() => IsDown = false;
}
