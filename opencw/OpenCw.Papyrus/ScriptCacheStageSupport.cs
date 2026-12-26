using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OpenCommonwealth.Services.Papyrus;

public readonly record struct ScriptCacheSkipCheck(
    string ExpectedRecordsFingerprint,
    IReadOnlyList<string> PluginPaths,
    IReadOnlyList<string> DataRoots,
    IReadOnlyList<string>? LoadedArchives,
    string? OpeningQuestSetting = null);

public sealed record ScriptSourceRecord(string? Mo2Path, string? Profile, string? DataFolder);

public static class ScriptCacheStageSupport
{
    public const string ScriptsRecordsFingerprintFile = ".scripts_records_fingerprint";
    public const string SourceFileName = "source.json";
    public const string ScriptsOpeningQuestFile = ".scripts_opening_quest";

    public static string FormatRecordsFingerprint(string recordsFingerprint) =>
        $"radicle {RadiclePin.Commit}\n" +
        $"abi {RadiclePin.AbiVersion}\n" +
        $"records {recordsFingerprint}\n";

    public static void WriteRecordsFingerprint(string cacheRoot, string recordsFingerprint, Action<string>? onError = null,
        string? openingQuestSetting = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        if (string.IsNullOrWhiteSpace(recordsFingerprint))
            return;
        try
        {
            Directory.CreateDirectory(cacheRoot);
            File.WriteAllText(Path.Combine(cacheRoot, ScriptsOpeningQuestFile), openingQuestSetting ?? "");
            File.WriteAllText(
                Path.Combine(cacheRoot, ScriptsRecordsFingerprintFile),
                FormatRecordsFingerprint(recordsFingerprint));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Cannot write scripts fingerprint {cacheRoot}: {ex.Message}");
        }
    }

    public static void DiscardOpeningQuestStamp(string cacheRoot)
    {
        var path = Path.Combine(cacheRoot, ScriptsOpeningQuestFile);
        if (File.Exists(path))
            File.Delete(path);
    }

    public static bool RecordsFingerprintMatches(string cacheRoot, string expectedRecordsFingerprint, Action<string>? onError = null)
    {
        if (string.IsNullOrWhiteSpace(cacheRoot) || string.IsNullOrWhiteSpace(expectedRecordsFingerprint))
            return false;
        try
        {
            var path = Path.Combine(cacheRoot, ScriptsRecordsFingerprintFile);
            if (!File.Exists(path))
                return false;
            var text = File.ReadAllText(path);
            return text.Contains($"radicle {RadiclePin.Commit}", StringComparison.Ordinal)
                   && text.Contains($"abi {RadiclePin.AbiVersion}", StringComparison.Ordinal)
                   && text.Contains($"records {expectedRecordsFingerprint}", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Cannot read scripts fingerprint {cacheRoot}: {ex.Message}");
            return false;
        }
    }

    public static bool TrySkip(
        string assetCacheRoot,
        bool force,
        ScriptCacheSkipCheck check,
        IScriptCacheStore store,
        out ScriptCacheBuildResult? result,
        Action<string>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        result = null;
        if (force || !RecordsFingerprintMatches(assetCacheRoot, check.ExpectedRecordsFingerprint, onError))
            return false;
        if (!OpeningQuestSettingMatches(assetCacheRoot, check.OpeningQuestSetting, onError))
            return false;
        var manifest = ScriptCacheBuilder.Load(store);
        if (manifest is null || manifest.DescribeMismatch() is not null)
            return false;
        if (!manifest.MatchesPluginOrder(check.PluginPaths) || !manifest.MatchesPluginStats(check.PluginPaths))
            return false;
        if (!manifest.MatchesLoadOrder(ScriptCacheBuilder.NormalizeRoots(check.DataRoots)))
            return false;
        if (!manifest.MatchesSourceStats(check.DataRoots, check.LoadedArchives))
            return false;
        result = new ScriptCacheBuildResult(manifest, 0, manifest.Unsupported, 0, manifest.ScriptCount);
        return true;
    }

    internal static void WriteOpeningQuestStamp(string cacheRoot, string setting)
    {
        try { File.WriteAllText(Path.Combine(cacheRoot, ScriptsOpeningQuestFile), setting); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Cannot write the opening quest setting of {cacheRoot}: {ex.Message}");
        }
    }

    internal static bool OpeningQuestSettingMatches(string cacheRoot, string? expected, Action<string>? onError)
    {
        try
        {
            var path = Path.Combine(cacheRoot, ScriptsOpeningQuestFile);
            return File.Exists(path) && string.Equals(File.ReadAllText(path), expected ?? "", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Cannot read the opening quest setting of {cacheRoot}: {ex.Message}");
            return false;
        }
    }

    public static ScriptSourceRecord? DeserializeSourceJson(string json) =>
        JsonSerializer.Deserialize<ScriptSourceRecord>(json, JsonSerializerOptions.Web);

    public static void WriteSourceJson(string cacheRootAbs, string? mo2Path, string? profile, string dataFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootAbs);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        Directory.CreateDirectory(cacheRootAbs);
        var path = Path.Combine(cacheRootAbs, SourceFileName);
        var temp = path + ".tmp";
        var payload = new ScriptSourceRecord(
            mo2Path is null ? null : Path.GetFullPath(mo2Path),
            profile,
            Path.GetFullPath(dataFolder));
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"Could not remove temp source file '{temp}': {cleanupEx.Message}");
            }
            throw;
        }
    }
}
