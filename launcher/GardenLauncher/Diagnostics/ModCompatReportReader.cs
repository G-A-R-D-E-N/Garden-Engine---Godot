using System.Text.Json;

namespace OpenCommonwealth.Launcher;

internal sealed record ModCompatReportSummary(
    bool Found,
    int SuppressedEngineFixes,
    int EmulatedPlugins,
    int UnsupportedDllWarnings,
    string SummaryLine,
    string? SourcePath = null,
    string? Error = null)
{
    public bool HasIssues => UnsupportedDllWarnings > 0 || !string.IsNullOrEmpty(Error);
}

/// <summary>
/// Decoupled pure-JSON reader for mod_compat_report.json.
/// Intentionally has no reference to Radicle or OpenCw.Core.
/// </summary>
internal static class ModCompatReportReader
{
    internal const string DefaultFileName = "mod_compat_report.json";

    internal static ModCompatReportSummary ReadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new ModCompatReportSummary(
                Found: false,
                SuppressedEngineFixes: 0,
                EmulatedPlugins: 0,
                UnsupportedDllWarnings: 0,
                SummaryLine: "Mod compat: no report found.",
                SourcePath: path);
        }

        try
        {
            var json = File.ReadAllText(path);
            return ParseJson(json, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ModCompatReportSummary(
                Found: false,
                SuppressedEngineFixes: 0,
                EmulatedPlugins: 0,
                UnsupportedDllWarnings: 0,
                SummaryLine: $"Mod compat: unable to read report ({ex.Message}).",
                SourcePath: path,
                Error: ex.Message);
        }
    }

    internal static ModCompatReportSummary ParseJson(string json, string? sourcePath = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ModCompatReportSummary(
                Found: false,
                SuppressedEngineFixes: 0,
                EmulatedPlugins: 0,
                UnsupportedDllWarnings: 0,
                SummaryLine: "Mod compat: report file is empty.",
                SourcePath: sourcePath,
                Error: "Empty JSON");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ModCompatReportSummary(
                    Found: false,
                    SuppressedEngineFixes: 0,
                    EmulatedPlugins: 0,
                    UnsupportedDllWarnings: 0,
                    SummaryLine: "Mod compat: invalid report format.",
                    SourcePath: sourcePath,
                    Error: "Root JSON element is not an object");
            }

            var suppressed = ReadCount(root, "suppressedEngineFixes", "suppressed_engine_fixes", "suppressedMods", "suppressed_mods", "suppressedCount");
            var emulated = ReadCount(root, "emulatedPlugins", "emulated_plugins", "emulatedMods", "emulated_mods", "emulatedCount");
            var unsupported = ReadCount(root, "unsupportedDlls", "unsupported_dlls", "unsupportedDllWarnings", "unsupported_dll_warnings", "unsupportedCount");

            return new ModCompatReportSummary(
                Found: true,
                SuppressedEngineFixes: suppressed,
                EmulatedPlugins: emulated,
                UnsupportedDllWarnings: unsupported,
                SummaryLine: FormatOneLineSummary(suppressed, emulated, unsupported),
                SourcePath: sourcePath);
        }
        catch (JsonException ex)
        {
            return new ModCompatReportSummary(
                Found: false,
                SuppressedEngineFixes: 0,
                EmulatedPlugins: 0,
                UnsupportedDllWarnings: 0,
                SummaryLine: $"Mod compat: invalid JSON ({ex.Message}).",
                SourcePath: sourcePath,
                Error: ex.Message);
        }
    }

    internal static string FormatOneLineSummary(int suppressedEngineFixes, int emulatedPlugins, int unsupportedDllWarnings)
    {
        if (suppressedEngineFixes == 0 && emulatedPlugins == 0 && unsupportedDllWarnings == 0)
            return "Mod compat: clean (0 suppressed, 0 emulated, 0 unsupported DLL warnings).";

        var suppressedLabel = suppressedEngineFixes == 1 ? "engine fix suppressed" : "engine fixes suppressed";
        var emulatedLabel = emulatedPlugins == 1 ? "emulated plugin" : "emulated plugins";
        var warningLabel = unsupportedDllWarnings == 1 ? "unsupported DLL warning" : "unsupported DLL warnings";
        return $"Mod compat: {suppressedEngineFixes} {suppressedLabel}, {emulatedPlugins} {emulatedLabel}, {unsupportedDllWarnings} {warningLabel}.";
    }

    private static int ReadCount(JsonElement root, params string[] candidatePropertyNames)
    {
        foreach (var candidate in candidatePropertyNames)
        {
            if (!TryGetPropertyCaseInsensitive(root, candidate, out var prop))
                continue;

            if (prop.ValueKind == JsonValueKind.Array)
                return prop.GetArrayLength();

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var value) && value >= 0)
                return value;
        }

        return 0;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
