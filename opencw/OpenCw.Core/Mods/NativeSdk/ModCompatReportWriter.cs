using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Core.Mods.NativeSdk;

public static class ModCompatReportWriter
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "mod_compat_report.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Serialize(
        ModCompatibilityReport report,
        int? nativeModCount = null,
        IReadOnlyList<string>? emulatedPluginNames = null,
        IReadOnlyList<GardenModManifest>? nativeMods = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var emulatedList = emulatedPluginNames ?? Array.Empty<string>();
        var nativeModList = nativeMods ?? Array.Empty<GardenModManifest>();
        var resolvedNativeCount = nativeModCount ?? nativeModList.Count;

        var payload = new ReportPayload
        {
            SchemaVersion = CurrentSchemaVersion,
            SuppressedEngineFixes = report.SuppressedMods.Count,
            EmulatedPlugins = emulatedList.Count,
            UnsupportedDllWarnings = report.UnsupportedDlls.Count,
            NativeModCount = resolvedNativeCount,
            SuppressedMods = report.SuppressedMods.Select(m => new SuppressedModDto
            {
                ModName = m.ModName,
                RootPath = m.RootPath,
                RuleId = m.RuleId,
                DisplayName = m.DisplayName,
                Reason = m.Reason,
                Overridden = m.Overridden,
                MatchedSignals = m.MatchedSignals,
            }).ToArray(),
            SuppressedPlugins = report.SuppressedPlugins.Select(p => new SuppressedPluginDto
            {
                PluginName = p.PluginName,
                PluginPath = p.PluginPath,
                RuleId = p.RuleId,
                DisplayName = p.DisplayName,
                Reason = p.Reason,
                Overridden = p.Overridden,
            }).ToArray(),
            SuppressedDataRoots = report.SuppressedDataRoots,
            SuppressedScriptPrefixes = report.SuppressedScriptPrefixes,
            EmulatedPluginNames = emulatedList,
            UnsupportedDlls = report.UnsupportedDlls.Select(d => new UnsupportedDllDto
            {
                ModName = d.ModName,
                RootPath = d.RootPath,
                DllName = d.DllName,
                RelativePath = d.RelativePath,
                Warning = d.Warning,
            }).ToArray(),
            Warnings = report.Warnings,
            NativeMods = nativeModList.Select(m => new NativeModSummaryDto
            {
                Id = m.Id,
                Name = m.Name,
                Version = m.Version,
                ReplacesF4sePlugins = m.ReplacesF4sePlugins,
            }).ToArray(),
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static void WriteToFile(
        string path,
        ModCompatibilityReport report,
        int? nativeModCount = null,
        IReadOnlyList<string>? emulatedPluginNames = null,
        IReadOnlyList<GardenModManifest>? nativeMods = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var json = Serialize(report, nativeModCount, emulatedPluginNames, nativeMods);

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(path, json);
    }

    private sealed class ReportPayload
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("suppressedEngineFixes")]
        public int SuppressedEngineFixes { get; set; }

        [JsonPropertyName("emulatedPlugins")]
        public int EmulatedPlugins { get; set; }

        [JsonPropertyName("unsupportedDllWarnings")]
        public int UnsupportedDllWarnings { get; set; }

        [JsonPropertyName("nativeModCount")]
        public int NativeModCount { get; set; }

        [JsonPropertyName("suppressedMods")]
        public IReadOnlyList<SuppressedModDto> SuppressedMods { get; set; } = Array.Empty<SuppressedModDto>();

        [JsonPropertyName("suppressedPlugins")]
        public IReadOnlyList<SuppressedPluginDto> SuppressedPlugins { get; set; } = Array.Empty<SuppressedPluginDto>();

        [JsonPropertyName("suppressedDataRoots")]
        public IReadOnlyList<string> SuppressedDataRoots { get; set; } = Array.Empty<string>();

        [JsonPropertyName("suppressedScriptPrefixes")]
        public IReadOnlyList<string> SuppressedScriptPrefixes { get; set; } = Array.Empty<string>();

        [JsonPropertyName("emulatedPluginNames")]
        public IReadOnlyList<string> EmulatedPluginNames { get; set; } = Array.Empty<string>();

        [JsonPropertyName("unsupportedDlls")]
        public IReadOnlyList<UnsupportedDllDto> UnsupportedDlls { get; set; } = Array.Empty<UnsupportedDllDto>();

        [JsonPropertyName("warnings")]
        public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();

        [JsonPropertyName("nativeMods")]
        public IReadOnlyList<NativeModSummaryDto> NativeMods { get; set; } = Array.Empty<NativeModSummaryDto>();
    }

    private sealed class SuppressedModDto
    {
        [JsonPropertyName("modName")]
        public string ModName { get; set; } = string.Empty;

        [JsonPropertyName("rootPath")]
        public string RootPath { get; set; } = string.Empty;

        [JsonPropertyName("ruleId")]
        public string RuleId { get; set; } = string.Empty;

        [JsonPropertyName("displayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonPropertyName("reason")]
        public string Reason { get; set; } = string.Empty;

        [JsonPropertyName("overridden")]
        public bool Overridden { get; set; }

        [JsonPropertyName("matchedSignals")]
        public IReadOnlyList<string> MatchedSignals { get; set; } = Array.Empty<string>();
    }

    private sealed class SuppressedPluginDto
    {
        [JsonPropertyName("pluginName")]
        public string PluginName { get; set; } = string.Empty;

        [JsonPropertyName("pluginPath")]
        public string? PluginPath { get; set; }

        [JsonPropertyName("ruleId")]
        public string RuleId { get; set; } = string.Empty;

        [JsonPropertyName("displayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonPropertyName("reason")]
        public string Reason { get; set; } = string.Empty;

        [JsonPropertyName("overridden")]
        public bool Overridden { get; set; }
    }

    private sealed class UnsupportedDllDto
    {
        [JsonPropertyName("modName")]
        public string ModName { get; set; } = string.Empty;

        [JsonPropertyName("rootPath")]
        public string RootPath { get; set; } = string.Empty;

        [JsonPropertyName("dllName")]
        public string DllName { get; set; } = string.Empty;

        [JsonPropertyName("relativePath")]
        public string RelativePath { get; set; } = string.Empty;

        [JsonPropertyName("warning")]
        public string Warning { get; set; } = string.Empty;
    }

    private sealed class NativeModSummaryDto
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("replacesF4sePlugins")]
        public IReadOnlyList<string> ReplacesF4sePlugins { get; set; } = Array.Empty<string>();
    }
}
