namespace OpenCommonwealth.Core.Ba2;

public static class Ba2ScanApplyGate
{
    public static bool ShouldApply(int requestedGeneration, int currentGeneration) =>
        requestedGeneration == currentGeneration;
}