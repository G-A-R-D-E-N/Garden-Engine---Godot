using OpenCommonwealth.Services.Papyrus.LiveState;

namespace OpenCommonwealth.Services.Ui.Terminals;

public interface ITerminalLockouts
{
    bool Locked(string refKey);

    void LockOut(string refKey, double realSeconds);
}

public sealed class GameHourLockouts(NativeWorldState state, double nowHours, double timeScale) : ITerminalLockouts
{
    public bool Locked(string refKey)
    {
        if (state.TerminalLockoutEnd(refKey) is not { } end) return false;
        if (nowHours < end) return true;
        state.SetTerminalLockout(refKey, null);
        return false;
    }

    public void LockOut(string refKey, double realSeconds) =>
        state.SetTerminalLockout(refKey, nowHours + timeScale * realSeconds / 3600.0);
}
