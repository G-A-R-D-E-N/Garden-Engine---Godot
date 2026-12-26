using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Editor.Assets;

public sealed record OrphanScriptInstance(
    ulong InstanceId,
    string ScriptName,
    string OwnerFormKey,
    string Reason);

public sealed record SaveCleanPlan(
    string SaveName,
    IReadOnlyList<ulong> InstancesToRemove,
    ulong EstimatedBytesSaved,
    bool RequiresBackup,
    string Summary);

public sealed class SaveInspectReport
{
    public string SaveName { get; init; } = string.Empty;
    public string PlayerName { get; init; } = string.Empty;
    public int Level { get; init; }
    public int ScriptInstanceCount { get; init; }
    public int OrphanedScriptCount { get; init; }
    public IReadOnlyList<OrphanScriptInstance> UnattachedInstances { get; init; } = [];
    public ulong TotalSizeBytes { get; init; }

    public SaveCleanPlan CleanPlan(bool createBackup = true)
    {
        var ids = UnattachedInstances
            .Select(u => u.InstanceId)
            .Distinct()
            .ToList();

        // Conservative estimate per removed unattached script record.
        ulong estimatedBytes = (ulong)ids.Count * 128UL;
        string summary = ids.Count == 0
            ? $"'{SaveName}' is clean; no unattached script instances queued for removal."
            : $"Remove {ids.Count} unattached script instance(s) from '{SaveName}' (~{estimatedBytes} bytes).";

        return new SaveCleanPlan(SaveName, ids, estimatedBytes, createBackup, summary);
    }
}

public enum ReleaseFindingSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record ReleasePreflightFinding(
    ReleaseFindingSeverity Severity,
    string Code,
    string Message);

public sealed class ModReleasePlan
{
    public string ModName { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public string ActivePluginPath { get; set; } = string.Empty;
    public List<string> IncludedBa2Paths { get; } = [];
    public int LooseFileCount { get; set; }
    public bool ReadmeIncluded { get; set; }
    public string OutputDirectory { get; set; } = string.Empty;
    public bool PreflightPassed { get; private set; }
    public List<ReleasePreflightFinding> Findings { get; } = [];

    public bool ValidateReady()
    {
        Findings.Clear();

        if (string.IsNullOrWhiteSpace(ModName))
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Error, "REL_NO_NAME", "Mod name is required."));

        if (string.IsNullOrWhiteSpace(Version))
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Error, "REL_NO_VERSION", "Version string is required."));

        if (string.IsNullOrWhiteSpace(ActivePluginPath))
        {
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Error, "REL_NO_PLUGIN", "An active plugin (.esp/.esm/.esl) must be selected."));
        }
        else if (!HasValidPluginExtension(ActivePluginPath))
        {
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Error, "REL_BAD_PLUGIN_EXT", $"Plugin '{ActivePluginPath}' must end with .esp, .esm, or .esl."));
        }

        if (IncludedBa2Paths.Count == 0 && LooseFileCount == 0)
        {
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Warning, "REL_PLUGIN_ONLY", "No BA2 archives or loose assets are included; package will contain only the plugin."));
        }

        foreach (string ba2 in IncludedBa2Paths)
        {
            if (!ba2.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase))
            {
                Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Error, "REL_BAD_BA2_EXT", $"Archive '{ba2}' does not have a .ba2 extension."));
            }
        }

        if (LooseFileCount > 0 && IncludedBa2Paths.Count > 0)
        {
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Warning, "REL_MIXED_ASSETS", $"Package mixes {LooseFileCount} loose file(s) with {IncludedBa2Paths.Count} BA2 archive(s)."));
        }

        if (!ReadmeIncluded)
        {
            Findings.Add(new ReleasePreflightFinding(ReleaseFindingSeverity.Info, "REL_NO_README", "Consider including a README or changelog in the release package."));
        }

        PreflightPassed = Findings.All(f => f.Severity != ReleaseFindingSeverity.Error);
        return PreflightPassed;
    }

    private static bool HasValidPluginExtension(string path) =>
        path.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
}
