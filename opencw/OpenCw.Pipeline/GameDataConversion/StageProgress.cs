using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public enum ConvertStage { Meshes, Hkx, Ba2, Rigs, Scripts, Quests, Cells, Worldspace, LodNifs, Hair }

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
    ConvertStage[] DependsOn, string? UnavailableReason, int MinCeilingMb = 0, bool Optional = false, Func<ConvertSettings, List<string>>? Args = null);

public sealed record StageState(long Done, long? Total, bool Complete, string Label, bool Usable = false);

public sealed record ConvertSettings(string? Mo2Path, string? Profile, string? DataFolder, string OutputDir, int Threads, int MemoryCeilingMb,
    int Limit = -1, int ParentPid = -1, string? CellIds = null, string? Worldspace = null, int? CenterX = null, int? CenterY = null, int Radius = -1,
    bool Force = false, string? Ba2Path = null, string? Ba2Filter = null, IReadOnlyList<string>? NifLists = null)
{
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

public sealed record StageProgressData(long Done, long Total, long Failed, bool Running, string Scope = "all", string Note = "", string Fingerprint = "", long Cursor = 0);

public static class StageProgress
{
    public static string PathFor(string root, string key) => Path.Combine(root, $".convert_stage_{key}.json");

    public static void Write(string root, string key, StageProgressData data)
    {
        Directory.CreateDirectory(root);
        var path = PathFor(root, key);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(data));
        File.Move(tmp, path, true);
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
            if (p is not { Failed: > 0 }) continue;
            if (sb == null) sb = new StringBuilder();
            else sb.Append("; ");
            sb.Append(key).Append(": ").Append(p.Failed).Append(" of ").Append(p.Total).Append(" failed");
            if (p.Note.Length > 0) sb.Append(" (first: ").Append(p.Note).Append(')');
        }
        return sb?.ToString();
    }

    public static bool IsComplete(StageProgressData? p) => p is { Running: false, Failed: 0, Scope: "all" } && p.Total > 0 && p.Done >= p.Total;

    public static bool IsComplete(StageProgressData? p, string? expected) =>
        IsComplete(p) && !string.IsNullOrEmpty(expected) && string.Equals(p!.Fingerprint, expected, StringComparison.Ordinal);
}
