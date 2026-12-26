using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Studio;

public enum ValidationSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record PluginValidationFinding(
    ValidationSeverity Severity,
    string Code,
    string Message,
    string? PluginName = null,
    string? FormKey = null);

public sealed record PluginValidationSummary(
    string PluginName,
    IReadOnlyList<PluginValidationFinding> Findings)
{
    public int ErrorCount => Findings.Count(f => f.Severity == ValidationSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == ValidationSeverity.Warning);
    public bool IsValid => ErrorCount == 0;
}

/// <summary>
/// Validates plugin master presence, light-plugin (ESL) FormID bounds, and basic record sanity
/// via Radicle.Interop or in-memory plugin metadata fixtures.
/// </summary>
public sealed class PluginValidationService
{
    public const int MaxLightPluginRecordCount = 4096;
    public const uint MaxLightPluginLocalId = 4095;

    public PluginValidationSummary Validate(
        PluginFile plugin,
        string pluginName,
        IReadOnlyCollection<string>? availablePlugins = null)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);

        var isLight = pluginName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
        var findings = new List<PluginValidationFinding>();

        ValidateMasters(pluginName, plugin.Masters, unresolvedMasters: Array.Empty<string>(), availablePlugins, findings);
        ValidateFormKeys(pluginName, isLight, plugin.CollectFormKeys(), findings);

        if (ActivePluginSession.IsProtectedPlugin(pluginName))
        {
            findings.Add(new PluginValidationFinding(
                ValidationSeverity.Info,
                "PROTECTED_PLUGIN",
                $"'{pluginName}' is an official protected game file and is read-only.",
                pluginName));
        }

        return new PluginValidationSummary(pluginName, findings);
    }

    public PluginValidationSummary Validate(
        PluginInfo pluginInfo,
        IReadOnlyList<string>? ownedFormKeys = null,
        IReadOnlyCollection<string>? availablePlugins = null)
    {
        ArgumentNullException.ThrowIfNull(pluginInfo);

        var isLight = pluginInfo.Kind == Radicle.Interop.Native.PluginKind.Light ||
                      pluginInfo.Filename.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
        var findings = new List<PluginValidationFinding>();

        ValidateMasters(pluginInfo.Filename, pluginInfo.Masters, pluginInfo.UnresolvedMasters, availablePlugins, findings);

        if (ownedFormKeys is not null)
            ValidateFormKeys(pluginInfo.Filename, isLight, ownedFormKeys, findings);

        return new PluginValidationSummary(pluginInfo.Filename, findings);
    }

    public PluginValidationSummary ValidateEnvironmentPlugin(RadicleEnvironment environment, string pluginName)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);

        var index = environment.FindPlugin(pluginName);
        if (index is null)
        {
            return new PluginValidationSummary(
                pluginName,
                [new PluginValidationFinding(ValidationSeverity.Error, "PLUGIN_NOT_LOADED", $"Plugin '{pluginName}' is not loaded in the environment.", pluginName)]);
        }

        var info = environment.Plugins[index.Value];
        var available = new HashSet<string>(environment.Plugins.Select(p => p.Filename), StringComparer.OrdinalIgnoreCase);
        var records = environment.PluginRecords(index.Value);
        var formKeys = new List<string>(records.Count);
        var findings = new List<PluginValidationFinding>();
        var isLight = info.Kind == Radicle.Interop.Native.PluginKind.Light ||
                      info.Filename.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);

        ValidateMasters(info.Filename, info.Masters, info.UnresolvedMasters, available, findings);

        var deletedCount = 0;
        foreach (var record in records)
        {
            var recordInfo = environment.Info(record);
            formKeys.Add(recordInfo.FormKey.ToString());
            if (recordInfo.Deleted) deletedCount++;
        }

        ValidateFormKeys(info.Filename, isLight, formKeys, findings);

        if (deletedCount > 0)
        {
            findings.Add(new PluginValidationFinding(
                ValidationSeverity.Info,
                "DELETED_RECORDS",
                $"Plugin '{info.Filename}' contains {deletedCount} deleted record(s).",
                info.Filename));
        }

        return new PluginValidationSummary(info.Filename, findings);
    }

    public PluginValidationSummary ValidateLoadOrder(IReadOnlyList<PluginInfo> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        var available = new HashSet<string>(plugins.Select(p => p.Filename), StringComparer.OrdinalIgnoreCase);
        var findings = new List<PluginValidationFinding>();

        foreach (var plugin in plugins)
            ValidateMasters(plugin.Filename, plugin.Masters, plugin.UnresolvedMasters, available, findings);

        return new PluginValidationSummary("<load-order>", findings);
    }

    private static void ValidateMasters(
        string pluginName,
        IReadOnlyList<string> masters,
        IReadOnlyList<string> unresolvedMasters,
        IReadOnlyCollection<string>? availablePlugins,
        List<PluginValidationFinding> findings)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var availableSet = availablePlugins is null
            ? null
            : new HashSet<string>(availablePlugins, StringComparer.OrdinalIgnoreCase);

        foreach (var master in masters)
        {
            if (string.Equals(master, pluginName, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(new PluginValidationFinding(
                    ValidationSeverity.Error,
                    "SELF_MASTER",
                    $"Plugin '{pluginName}' lists itself as a master.",
                    pluginName));
            }

            if (!seen.Add(master))
            {
                findings.Add(new PluginValidationFinding(
                    ValidationSeverity.Warning,
                    "DUPLICATE_MASTER",
                    $"Plugin '{pluginName}' lists master '{master}' more than once.",
                    pluginName));
            }

            if (availableSet is not null && !availableSet.Contains(master))
            {
                findings.Add(new PluginValidationFinding(
                    ValidationSeverity.Error,
                    "MISSING_MASTER",
                    $"Plugin '{pluginName}' requires master '{master}', which is not present in the load order.",
                    pluginName));
            }
        }

        foreach (var unresolved in unresolvedMasters)
        {
            if (availableSet is not null && !availableSet.Contains(unresolved)) continue;
            findings.Add(new PluginValidationFinding(
                ValidationSeverity.Error,
                "UNRESOLVED_MASTER",
                $"Plugin '{pluginName}' has unresolved master '{unresolved}'.",
                pluginName));
        }
    }

    private static void ValidateFormKeys(
        string pluginName,
        bool isLight,
        IReadOnlyList<string> formKeys,
        List<PluginValidationFinding> findings)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownedCount = 0;

        foreach (var rawKey in formKeys)
        {
            if (!TryParseFormKey(rawKey, out var localId, out var owner))
            {
                findings.Add(new PluginValidationFinding(
                    ValidationSeverity.Error,
                    "INVALID_FORMKEY",
                    $"Malformed FormKey '{rawKey}' in '{pluginName}'.",
                    pluginName,
                    rawKey));
                continue;
            }

            if (!seen.Add(rawKey))
            {
                findings.Add(new PluginValidationFinding(
                    ValidationSeverity.Warning,
                    "DUPLICATE_FORMKEY",
                    $"Duplicate FormKey '{rawKey}' in '{pluginName}'.",
                    pluginName,
                    rawKey));
            }

            if (string.Equals(owner, pluginName, StringComparison.OrdinalIgnoreCase))
            {
                ownedCount++;
                if (isLight && localId > MaxLightPluginLocalId)
                {
                    findings.Add(new PluginValidationFinding(
                        ValidationSeverity.Error,
                        "ESL_FORMID_OUT_OF_RANGE",
                        $"Light plugin '{pluginName}' owns FormKey '{rawKey}' whose local ID {localId} exceeds the light-plugin maximum ({MaxLightPluginLocalId}).",
                        pluginName,
                        rawKey));
                }
            }
        }

        if (isLight && ownedCount > MaxLightPluginRecordCount)
        {
            findings.Add(new PluginValidationFinding(
                ValidationSeverity.Error,
                "ESL_RECORD_LIMIT",
                $"Light plugin '{pluginName}' owns {ownedCount} records, exceeding the {MaxLightPluginRecordCount}-record light-plugin limit.",
                pluginName));
        }
    }

    private static bool TryParseFormKey(string rawKey, out uint localId, out string owner)
    {
        localId = 0;
        owner = string.Empty;
        if (string.IsNullOrWhiteSpace(rawKey)) return false;

        var separator = rawKey.IndexOf(':');
        if (separator <= 0 || separator >= rawKey.Length - 1) return false;

        var idPart = rawKey[..separator];
        owner = rawKey[(separator + 1)..];
        return uint.TryParse(idPart, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out localId);
    }
}
