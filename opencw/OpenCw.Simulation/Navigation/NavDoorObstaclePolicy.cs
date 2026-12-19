using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Navigation;

internal readonly record struct NavDoorState(bool RegionEnabled, bool CutObstacle);

public static class NavDoorObstaclePolicy
{
    public const string TokenPrefix = "door:";

    public static string DoorObstacleToken(string doorFormKey) =>
        string.IsNullOrWhiteSpace(doorFormKey) ? string.Empty : TokenPrefix + doorFormKey.Trim();

    public static bool ShouldCutDoor(bool isOpen, DoorVerdict verdict) => verdict == DoorVerdict.Blocked;

    internal static NavDoorState Resolve(string key, ContainerLedger ledger, IDoorVerdictSource verdicts,
        bool? isOpen = null, bool teleport = false)
    {
        bool locked = !ledger.IsUnlocked(key)
            && (ledger.IsLocked(key) || ledger.LockedByDefault?.Invoke(key) == true);
        var verdict = locked ? DoorVerdict.Blocked : verdicts.DoorVerdictFor(key, null);
        if (teleport) return new(verdict != DoorVerdict.Blocked, false);
        bool open = isOpen ?? ledger.IsOpened(key);
        bool cut = ShouldCutDoor(open, verdict);
        return new(!cut, cut);
    }
}
