using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public enum ConvertStage { Meshes, Hkx, Ba2, Audio, Rigs, Scripts, Quests, Cells, Worldspace, LodNifs, Hair, StartWorld, Grass, Seamless }

public static class HairBakeLayout
{
    public const string BakesDir = "hair_bakes";

    public static readonly Regex PartSuffix = new("_(hairline|hairpart)\\d*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ManifestPath(string bakesRoot) => Path.Combine(bakesRoot, "styles", "manifest.tsv");

    public static string CoveragePath(string bakesRoot) => Path.Combine(bakesRoot, "reports", "coverage-latest.tsv");

    public static string StyleKey(string fileName) => PartSuffix.Replace(Path.GetFileNameWithoutExtension(fileName), "").ToLowerInvariant();

    public static bool IsHairline(string file) => Path.GetFileName(file).Contains("hairline", StringComparison.OrdinalIgnoreCase);
}

public enum PlanAction { Run, Skip, Blocked, Unavailable }

public sealed record StageSpec(ConvertStage Stage, string Key, string Title, string? Scene, bool Resumable, bool ChildMemoryGuard, bool KnowsParentPid,
    ConvertStage[] DependsOn, string? UnavailableReason, int MinCeilingMb = 0, bool Optional = false, Func<ConvertSettings, List<string>>? Args = null,
    double ProgressWeight = 1.0, int EstimatedMemoryMb = 0, bool AllowTeardownCrash = false);

public sealed record StageState(long Done, long? Total, bool Complete, string Label, bool Usable = false);

public sealed record ConvertSettings(string? Mo2Path, string? Profile, string? DataFolder, string OutputDir, int Threads, int MemoryCeilingMb)
{
    public int Limit { get; init; } = -1;
    public int ParentPid { get; init; } = -1;
    public string? CellIds { get; init; }
    public string? Worldspace { get; init; }
    public int? CenterX { get; init; }
    public int? CenterY { get; init; }
    public int Radius { get; init; } = -1;
    public bool Force { get; init; }
    public string? Ba2Path { get; init; }
    public string? Ba2Filter { get; init; }
    public IReadOnlyList<string>? NifLists { get; init; }
    public bool Unwrap { get; init; }
    public bool MeshLods { get; init; }
    public bool ClusterTrees { get; init; }
    public string? StartWorldspace { get; init; }
    public int? MaxCommitCeilingMb { get; init; }
    public bool TerrainLodReplacePartial { get; init; }
    public bool ObjectHlod { get; init; } = true;

    public const int DefaultThreads = 12;
    public const int DefaultMemoryCeilingMb = 6144;
    public const int HardKillGraceMb = 1024;

    public static int HardKillFor(int ceilingMb) => ceilingMb + Math.Max(HardKillGraceMb, ceilingMb / 4);
}

public sealed record ConvertCommand(string Label, string Scene, IReadOnlyList<string> Args, int SoftCeilingMb, int HardKillMb,
    IReadOnlyDictionary<string, string>? Env = null, bool BestEffort = false, int ReservationMb = 0);

public sealed record PlannedStage(StageSpec Spec, PlanAction Action, string Reason, IReadOnlyList<ConvertCommand> Commands);

public sealed record ConvertPlan(IReadOnlyList<PlannedStage> Stages)
{
    public IEnumerable<PlannedStage> ToRun
    {
        get
        {
            for (int i = 0; i < Stages.Count; i++)
            {
                if (Stages[i].Action == PlanAction.Run) yield return Stages[i];
            }
        }
    }
}

public sealed record StageProgressData(long Done, long Total, long Failed, bool Running)
{
    public string Scope { get; init; } = "all";
    public string Note { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public long Cursor { get; init; }
    public long SourceGaps { get; init; }
    public string RunToken { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public long Gaps => Math.Clamp(SourceGaps, 0, Math.Max(0, Failed));

    [System.Text.Json.Serialization.JsonIgnore]
    public long RealFailed => Failed - Gaps;
}

public static class StageProgress
{
    public const string RunTokenEnvVar = "GARDEN_CONVERT_RUN_TOKEN";
    public const string TerrainLodScopeSuffix = "+terrain-lod";
    public const string HlodScopeSuffix = "+hlod";
    public const string AllWorldspacesTerrainLodScope = "all" + TerrainLodScopeSuffix;
    public const string AllWorldspacesHlodScope = AllWorldspacesTerrainLodScope + HlodScopeSuffix;

    public static bool IsAllScope(string? scope)
    {
        if (string.IsNullOrEmpty(scope)) return false;
        int plus = scope.IndexOf('+');
        string head = plus < 0 ? scope : scope[..plus];
        return string.Equals(head, "all", StringComparison.Ordinal);
    }

    public static string WithTerrainLodScope(string scope, bool terrainLod) =>
        !terrainLod || HasTerrainLod(scope) ? scope : scope + TerrainLodScopeSuffix;

    public static string WithHlodScope(string scope, bool hlod, string? worldspace = null)
    {
        if (!hlod) return scope;
        if (string.IsNullOrWhiteSpace(worldspace))
            return HasHlod(scope) ? scope : scope + HlodScopeSuffix;
        string trimmed = worldspace.Trim();
        return HasHlodFor(scope, trimmed) ? scope : $"{scope}+{HlodToken(trimmed)}";
    }

    private static string HlodToken(string worldspace)
    {
        string name = worldspace.Trim();
        return name.Contains('%') || name.Contains('+')
            ? "hlod2:" + name.Replace("%", "%25").Replace("+", "%2B")
            : "hlod:" + name;
    }

    private static string? HlodTokenWorld(string token) =>
        token.StartsWith("hlod2:", StringComparison.OrdinalIgnoreCase) ? token[6..].Replace("%2B", "+").Replace("%25", "%")
        : token.StartsWith("hlod:", StringComparison.OrdinalIgnoreCase) ? token[5..]
        : null;

    public static string PreserveHlodTokens(StageProgressData? previous, string? expectedFingerprint, string newScope)
    {
        if (previous == null || string.IsNullOrEmpty(previous.Scope) || string.IsNullOrEmpty(expectedFingerprint))
            return newScope;
        if (!string.Equals(previous.Fingerprint, expectedFingerprint, StringComparison.Ordinal))
            return newScope;
        string result = newScope;
        foreach (string token in previous.Scope.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (HlodTokenWorld(token) is { } ws && !string.IsNullOrWhiteSpace(ws))
                result = WithHlodScope(result, true, ws);
        }
        return result;
    }

    public static void DropHlodTokens(string root, string key, string fingerprint, IEnumerable<string?> worldspaces)
    {
        if (Read(root, key) is not { Scope.Length: > 0 } data || data.Fingerprint != fingerprint) return;
        var dropped = worldspaces.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string kept = string.Join('+', data.Scope.Split('+').Where(token => HlodTokenWorld(token) is not { } world || !dropped.Contains(world)));
        if (kept != data.Scope) Write(root, key, data with { Scope = kept });
    }

    public static bool HasTerrainLod(string? scope) =>
        !string.IsNullOrEmpty(scope) && scope.Split('+').Contains(TerrainLodScopeSuffix[1..], StringComparer.OrdinalIgnoreCase);

    public static bool HasTerrainLod(StageProgressData? data) => data != null && HasTerrainLod(data.Scope);

    public static bool HasHlod(string? scope) =>
        !string.IsNullOrEmpty(scope) && scope.Contains("hlod", StringComparison.OrdinalIgnoreCase);

    public static bool HasHlod(StageProgressData? data) => data != null && HasHlod(data.Scope);

    public static bool HasHlodFor(string? scope, string? worldspace)
    {
        if (string.IsNullOrEmpty(scope)) return false;
        if (string.IsNullOrWhiteSpace(worldspace)) return HasHlod(scope);
        string target = worldspace.Trim();
        foreach (string token in scope.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(HlodTokenWorld(token), target, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool HasHlodFor(StageProgressData? data, string? worldspace) =>
        data != null && HasHlodFor(data.Scope, worldspace);

    public static string PathFor(string root, string key) => Path.Combine(root, $".convert_stage_{key}.json");

    public static void Write(string root, string key, StageProgressData data)
    {
        if (string.IsNullOrWhiteSpace(data.RunToken)
            && Environment.GetEnvironmentVariable(RunTokenEnvVar) is { } token
            && !string.IsNullOrWhiteSpace(token))
        {
            data = data with { RunToken = token };
        }
        Directory.CreateDirectory(root);
        var path = PathFor(root, key);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data));
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (Exception ex) when (attempt < 50 && ex is IOException or UnauthorizedAccessException) { System.Threading.Thread.Sleep(10); }
        }
    }

    public static void Reset(string root, string key)
    {
        var previous = Read(root, key);
        string hlod = PreserveHlodTokens(previous, previous?.Fingerprint, "");
        if (hlod.Length == 0) File.Delete(PathFor(root, key));
        else Write(root, key, new StageProgressData(0, 0, 0, false) { Scope = hlod, Fingerprint = previous!.Fingerprint });
    }

    public static StageProgressData? Read(string root, string key)
    {
        var path = PathFor(root, key);
        if (!File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<StageProgressData>(fs);
        }
        catch { return null; }
    }

    public static string? FailureSummary(string root, IEnumerable<string> keys)
    {
        StringBuilder? sb = null;
        foreach (string key in keys)
        {
            var p = Read(root, key);
            if (p is not { RealFailed: > 0 }) continue;
            if (sb == null) sb = new StringBuilder();
            else sb.Append("; ");
            if (key == "worldspace" && p.Cursor > 0) sb.Append(key).Append(": ").Append(p.RealFailed).Append(" of ").Append(p.Cursor).Append(" worldspaces failed");
            else sb.Append(key).Append(": ").Append(p.RealFailed).Append(" of ").Append(p.Total).Append(" failed");
            if (p.Note.Length > 0) sb.Append(key == "worldspace" ? " (" : " (first: ").Append(p.Note).Append(')');
        }
        return sb?.ToString();
    }

    public static bool IsComplete(StageProgressData? p) => p is { Running: false } && IsAllScope(p.Scope) && p.RealFailed == 0 && p.Total > 0 && p.Done + p.Gaps >= p.Total;

    public static bool IsComplete(StageProgressData? p, string? expected) =>
        IsComplete(p) && !string.IsNullOrEmpty(expected) && string.Equals(p!.Fingerprint, expected, StringComparison.Ordinal);

    public static bool IsNativeCrash(int exitCode, bool isWindows) =>
        isWindows ? exitCode < 0 : exitCode is > 128 and < 160;

    public static bool AcceptTeardownCrash(string? outputDir, StageSpec? spec, int exitCode,
        DateTime commandStartUtc, string? runToken, out StageProgressData? progress, bool? isWindows = null)
    {
        progress = null;
        if (spec is not { AllowTeardownCrash: true } || string.IsNullOrWhiteSpace(outputDir) || string.IsNullOrWhiteSpace(spec.Key) || string.IsNullOrWhiteSpace(runToken))
            return false;
        if (!IsNativeCrash(exitCode, isWindows ?? OperatingSystem.IsWindows()))
            return false;
        var path = PathFor(outputDir, spec.Key);
        DateTime lastWriteUtc;
        try
        {
            if (!File.Exists(path)) return false;
            lastWriteUtc = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.TraceWarning($"Ignoring teardown crash progress check for '{path}': {ex.Message}");
            return false;
        }
        if (lastWriteUtc < commandStartUtc)
            return false;
        var data = Read(outputDir, spec.Key);
        if (data is not { Running: false, Failed: 0, Total: > 0 } || data.Done < data.Total || !string.Equals(data.RunToken, runToken, StringComparison.Ordinal))
            return false;
        progress = data;
        return true;
    }
}
