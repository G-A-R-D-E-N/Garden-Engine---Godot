using System;

namespace OpenCommonwealth.Core;

public static class SeatClaim
{
    public static bool TryTake(Func<bool> reserveMarker, Action? onSnap, Func<bool> reserveSeat, Action releaseMarker)
    {
        if (!reserveMarker()) return false;
        onSnap?.Invoke();
        if (reserveSeat()) return true;
        releaseMarker();
        return false;
    }
}

public sealed class SeatHold<T> where T : class
{
    private T? _held;

    public Action<T>? Sat { get; set; }

    public Action<T>? Left { get; set; }

    public void Take(T seat)
    {
        if (_held != null && !ReferenceEquals(_held, seat)) Release(notify: true);
        _held = seat;
        Sat?.Invoke(seat);
    }

    public void Release(bool notify)
    {
        if (_held is not { } left) return;
        _held = null;
        if (notify) Left?.Invoke(left);
    }
}
