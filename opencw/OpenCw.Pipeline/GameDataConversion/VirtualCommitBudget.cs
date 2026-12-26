using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct CommitBudgetDecision(
    int EffectiveCeilingMb,
    int EffectiveMaxParallelStages,
    long? AvailableCommitMb,
    bool ClampedCeiling,
    bool ForcedSerial,
    int? CommitCapMb = null);

public static class VirtualCommitBudget
{
    public const int MinEffectiveCeilingMb = 2048;
    public const double CommitHeadroomFraction = 0.75;
    public const long SerialFallbackThresholdMb = 16L * 1024L;

    public static long? QueryAvailableCommitMb()
    {
        if (OperatingSystem.IsWindows())
            return QueryWindowsAvailableCommitMb();
        if (OperatingSystem.IsLinux())
            return QueryLinuxAvailableCommitMb();
        return null;
    }

    public static CommitBudgetDecision Resolve(
        int configuredCeilingMb,
        int configuredMaxParallelStages,
        long? availableCommitMb)
    {
        int baseParallel = Math.Max(1, configuredMaxParallelStages);
        if (availableCommitMb is not { } availMb || availMb < 0)
            return new CommitBudgetDecision(configuredCeilingMb, baseParallel, availableCommitMb, ClampedCeiling: false, ForcedSerial: false);

        long commitCapLong = (long)(availMb * CommitHeadroomFraction);
        int commitCapMb = (int)Math.Clamp(commitCapLong, MinEffectiveCeilingMb, int.MaxValue);
        int effectiveCeiling = Math.Min(configuredCeilingMb, commitCapMb);
        bool clampedCeiling = effectiveCeiling < configuredCeilingMb;

        int effectiveParallel = availMb < SerialFallbackThresholdMb ? 1 : baseParallel;
        bool forcedSerial = effectiveParallel < baseParallel;

        return new CommitBudgetDecision(effectiveCeiling, effectiveParallel, availMb, clampedCeiling, forcedSerial, commitCapMb);
    }

    public static string? FormatLowCommitNote(CommitBudgetDecision decision)
    {
        if ((!decision.ClampedCeiling && !decision.ForcedSerial) || decision.AvailableCommitMb is not { } availMb)
            return null;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"[convert_all] low virtual commit ({availMb / 1024.0:0.0} GB free): ceiling={decision.EffectiveCeilingMb:N0} MB, max_parallel_stages={decision.EffectiveMaxParallelStages}");
    }

    [SupportedOSPlatform("windows")]
    private static long? QueryWindowsAvailableCommitMb()
    {
        try
        {
            using var limitCounter = new PerformanceCounter("Memory", "Commit Limit", readOnly: true);
            using var committedCounter = new PerformanceCounter("Memory", "Committed Bytes", readOnly: true);
            long commitLimitBytes = limitCounter.RawValue;
            long committedBytes = committedCounter.RawValue;
            if (commitLimitBytes <= 0)
                return null;
            long availBytes = Math.Max(0L, commitLimitBytes - committedBytes);
            return availBytes / (1024L * 1024L);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or Win32Exception or PlatformNotSupportedException)
        {
            Trace.TraceInformation($"[VirtualCommitBudget] Could not query Windows commit counters: {ex.Message}");
            return null;
        }
    }

    private static long? QueryLinuxAvailableCommitMb()
    {
        try
        {
            if (!File.Exists("/proc/meminfo"))
                return null;
            int? overcommitMode = TryReadLinuxOvercommitMode();
            return ParseLinuxMemInfoAvailableCommitMb(File.ReadAllText("/proc/meminfo"), overcommitMode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceInformation($"[VirtualCommitBudget] Could not read /proc/meminfo: {ex.Message}");
            return null;
        }
    }

    private static int? TryReadLinuxOvercommitMode()
    {
        const string path = "/proc/sys/vm/overcommit_memory";
        try
        {
            if (!File.Exists(path))
                return null;
            string text = File.ReadAllText(path).Trim();
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mode) ? mode : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceInformation($"[VirtualCommitBudget] Could not read {path}: {ex.Message}");
            return null;
        }
    }

    public static long? ParseLinuxMemInfoAvailableCommitMb(string memInfoText, int? overcommitMemory = null)
    {
        long? memAvailableKb = null;
        long? swapFreeKb = null;
        long? commitLimitKb = null;
        long? committedAsKb = null;

        foreach (string rawLine in memInfoText.Split('\n'))
        {
            int colon = rawLine.IndexOf(':');
            if (colon <= 0) continue;
            string key = rawLine[..colon].Trim();
            string rest = rawLine[(colon + 1)..].Trim();
            int space = rest.IndexOfAny([' ', '\t']);
            string numStr = space > 0 ? rest[..space] : rest;
            if (!long.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long kb) || kb < 0)
                continue;

            switch (key)
            {
                case "MemAvailable": memAvailableKb = kb; break;
                case "SwapFree": swapFreeKb = kb; break;
                case "CommitLimit": commitLimitKb = kb; break;
                case "Committed_AS": committedAsKb = kb; break;
            }
        }

        if (overcommitMemory == 2)
        {
            long? commitHeadroomKb = commitLimitKb is { } limit && limit > 0 && committedAsKb is { } committed
                ? Math.Max(0L, limit - committed)
                : null;

            long? strictKb = (memAvailableKb, commitHeadroomKb) switch
            {
                ({ } ma, { } ch) => Math.Min(ma, ch),
                ({ } ma, null) => ma,
                (null, { } ch) => ch,
                _ => null,
            };
            return strictKb is { } strictVal ? strictVal / 1024L : null;
        }

        long? availPlusSwapKb = (memAvailableKb, swapFreeKb) switch
        {
            ({ } ma, { } sf) => ma + sf,
            ({ } ma, null) => ma,
            (null, { } sf) => sf,
            _ => null,
        };
        return availPlusSwapKb is { } kbVal ? kbVal / 1024L : null;
    }
}
