namespace OpenCommonwealth.Services.Navigation;

public enum NavOutcome
{
    Ready,
    Missing,
    KeepEarlierFailure,
}

public static class NavReadiness
{
    public static NavOutcome Decide(bool attached, bool alreadyFailed) =>
        alreadyFailed ? NavOutcome.KeepEarlierFailure : attached ? NavOutcome.Ready : NavOutcome.Missing;
}
