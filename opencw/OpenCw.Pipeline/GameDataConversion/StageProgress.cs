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
    double ProgressWeight = 1.0);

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
    public string? StartWorldspace { get; init; }
    public int? MaxCommitCeilingMb { get; init; }

    public const int DefaultThreads = 12;
    public const int DefaultMemoryCeilingMb = 6144;
    public const int HardKillGraceMb = 1024;

    public static int HardKillFor(int ceilingMb) => ceilingMb + Math.Max(HardKillGraceMb, ceilingMb / 4);
}

public sealed record ConvertCommand(string Label, string Scene, IReadOnlyList<string> Args, int SoftCeilingMb, int HardKillMb,
    IReadOnlyDictionary<string, string>? Env = null, bool BestEffort = false);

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

    [System.Text.Json.Serialization.JsonIgnore]
    public long Gaps => Math.Clamp(SourceGaps, 0, Math.Max(0, Failed));

    [System.Text.Json.Serialization.JsonIgnore]
    public long RealFailed => Failed - Gaps;
}

public static class StageProgress
{
    public const string TerrainLodScopeSuffix = "+terrain-lod";
    public const string AllWorldspacesTerrainLodScope = "all" + TerrainLodScopeSuffix;

    public static bool IsAllScope(string? scope) =>
        string.Equals(scope, "all", StringComparison.Ordinal)
        || string.Equals(scope, AllWorldspacesTerrainLodScope, StringComparison.Ordinal);

    public static string WithTerrainLodScope(string scope, bool terrainLod) =>
        !terrainLod || HasTerrainLod(scope) ? scope : scope + TerrainLodScopeSuffix;

    public static bool HasTerrainLod(string? scope) =>
        !string.IsNullOrEmpty(scope) && scope.Contains("terrain-lod", StringComparison.OrdinalIgnoreCase);

    public static bool HasTerrainLod(StageProgressData? data) => data != null && HasTerrainLod(data.Scope);

    public static string PathFor(string root, string key) => Path.Combine(root, $".convert_stage_{key}.json");

    public static void Write(string root, string key, StageProgressData data)
    {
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
            if (p.Note.Length > 0) sb.Append(" (first: ").Append(p.Note).Append(')');
        }
        return sb?.ToString();
    }

    public static bool IsComplete(StageProgressData? p) => p is { Running: false } && IsAllScope(p.Scope) && p.RealFailed == 0 && p.Total > 0 && p.Done + p.Gaps >= p.Total;

    public static bool IsComplete(StageProgressData? p, string? expected) =>
        IsComplete(p) && !string.IsNullOrEmpty(expected) && string.Equals(p!.Fingerprint, expected, StringComparison.Ordinal);
}
