namespace OpenCommonwealth.Services;

public static class ConvertStageBatchExit
{
    public static int ExitCode(long failed, long usable) => failed > 0 && usable == 0 ? 1 : 0;

    public static (long Failed, string FirstError) AccountForNativeBatch(bool ok, long sent, long done, long failed, string firstError, string source)
    {
        long uncounted = Math.Max(0, sent - done - failed);
        bool silentFailure = uncounted == 0 && !ok && failed == 0;
        if (silentFailure)
            uncounted = 1;
        if (uncounted == 0)
            return (failed, firstError);
        string detail = silentFailure
            ? $"{source}: native pack reported failure without counting a failed item"
            : $"{source}: native pack counted {done + failed} of {sent} item(s)";
        return (failed + uncounted, firstError.Length == 0 ? detail : firstError);
    }
}
