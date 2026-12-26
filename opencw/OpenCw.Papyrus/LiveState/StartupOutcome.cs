namespace OpenCommonwealth.Services.Papyrus.LiveState;

public enum StartupState
{
    Pending,
    Ready,
    Failed,
}

public sealed class StartupOutcome
{
    public StartupState State { get; private set; }
    public Exception? Error { get; private set; }

    public bool Complete()
    {
        if (State != StartupState.Pending) return false;
        State = StartupState.Ready;
        return true;
    }

    public bool Fail(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (State != StartupState.Pending) return false;
        Error = error;
        State = StartupState.Failed;
        return true;
    }
}

public enum StartGate
{
    Wait,
    Proceed,
    ProceedLimited,
    TimedOut,
}

public static class PapyrusStartGate
{
    public static StartGate Decide(StartupState state, bool timedOut) => state switch
    {
        StartupState.Ready => StartGate.Proceed,
        StartupState.Failed => StartGate.ProceedLimited,
        _ => timedOut ? StartGate.TimedOut : StartGate.Wait,
    };
}

public enum StartupStep
{
    Wait,
    Finish,
    FinishLimited,
    Fail,
}

public static class StartupSequence
{
    public static StartupStep Next(bool finished, bool failed, StartGate gate) =>
        finished || failed ? StartupStep.Wait
        : gate switch
        {
            StartGate.Proceed => StartupStep.Finish,
            StartGate.ProceedLimited => StartupStep.FinishLimited,
            StartGate.TimedOut => StartupStep.Fail,
            _ => StartupStep.Wait,
        };

    public static bool PlayerRuns(bool finished, bool hasSpawn) => finished && hasSpawn;
}
