namespace OpenCommonwealth.Services;

public static class ConvertStageBatchExit
{
    public static int ExitCode(long failed, long usable) => failed > 0 && usable == 0 ? 1 : 0;
}
