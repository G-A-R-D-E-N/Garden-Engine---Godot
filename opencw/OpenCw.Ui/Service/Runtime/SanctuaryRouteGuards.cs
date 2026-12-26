namespace OpenCommonwealth.Services;

public static class SanctuaryRouteGuards
{
    public const string StrictWorldSetting = "play/refuse_stale_world";
    public const string StrictWorldFlag = "--strict-world";

    public static bool StrictWorldRequested(bool settingEnabled, string[] userArgs) =>
        settingEnabled || System.Array.IndexOf(userArgs, StrictWorldFlag) >= 0;

    public static string? StrictStaleWorldRefusal(bool refuseStale, bool staleWorldVerdict, string? message) =>
        refuseStale && staleWorldVerdict
            ? $"STALE WORLD, NOT STARTED: {message ?? "compiled scenes do not match the active plugin set"}"
            : null;
}
