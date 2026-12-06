using System.Globalization;

namespace OpenCommonwealth.Services.GameDataConversion;

public enum ConvertStage { Meshes, Hkx, Ba2, Rigs, Scripts, Quests, Cells, Worldspace, LodNifs }

public enum PlanAction { Run, Skip, Blocked, Unavailable }

public sealed record StageSpec(ConvertStage Stage, string Key, string Title, string? Scene, bool Resumable, bool ChildMemoryGuard, bool KnowsParentPid,
    ConvertStage[] DependsOn, string? UnavailableReason, int MinCeilingMb = 0, bool Optional = false);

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
    public IEnumerable<PlannedStage> ToRun => Stages.Where(s => s.Action == PlanAction.Run);
}

public static class ConvertPlanner
{
    private const string ConvertScene = "res://scenes/pipeline/convert_main.tscn";
    private const string StageScene = "res://scenes/pipeline/convert_stage_main.tscn";

    public static readonly IReadOnlyList<StageSpec> Specs = new StageSpec[]
    {
        new(ConvertStage.Meshes, "meshes", "Meshes + textures", ConvertScene, true, true, true, [], null),
        new(ConvertStage.Hkx, "hkx", "HKX skeletons + animation", StageScene, true, true, true, [], null, 4096),
        new(ConvertStage.Ba2, "ba2", "BA2 animation import", StageScene, true, true, true, [ConvertStage.Hkx], null, 4096, Optional: true),
        new(ConvertStage.Rigs, "rigs", "Character rigs", "res://scenes/pipeline/bake_player_rig.tscn", true, true, true, [ConvertStage.Meshes, ConvertStage.Hkx], null, 6144),
        new(ConvertStage.Scripts, "scripts", "Script cache", ConvertScene, true, false, true, [], null),
        new(ConvertStage.Quests, "quests", "Quest start data", ConvertScene, false, false, true, [ConvertStage.Scripts], null),
        new(ConvertStage.Cells, "cells", "Cells (interiors)", "res://scenes/pipeline/cell_compiler_main.tscn", true, true, true, [ConvertStage.Meshes], null, 8192),
        new(ConvertStage.Worldspace, "worldspace", "Worldspace", "res://scenes/pipeline/worldspace_compiler_main.tscn", true, true, true, [ConvertStage.Meshes], null, 12288),
        new(ConvertStage.LodNifs, "lodnifs", "Missing LOD NIFs", ConvertScene, true, true, true, [], null),
    };

    public static StageSpec Spec(ConvertStage stage) => Specs.First(s => s.Stage == stage);

    public static bool TryParseStages(string list, out HashSet<ConvertStage> stages, out string? error)
    {
        stages = new HashSet<ConvertStage>();
        error = null;
        foreach (var raw in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("all", StringComparison.OrdinalIgnoreCase)) { foreach (var s in Specs) stages.Add(s.Stage); continue; }
            var spec = Specs.FirstOrDefault(s => s.Key.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (spec == null) { error = $"unknown stage '{raw}'; known: {string.Join(", ", Specs.Select(s => s.Key))}, all"; return false; }
            stages.Add(spec.Stage);
        }
        if (stages.Count == 0) error = "--stages needs at least one stage";
        return error == null;
    }

    public static ConvertPlan Plan(ConvertSettings settings, IReadOnlySet<ConvertStage> selected,
        IReadOnlyDictionary<ConvertStage, StageState> states, bool skipComplete = true, bool enforceDependencies = true)
    {
        var planned = new Dictionary<ConvertStage, PlannedStage>();
        foreach (var spec in Specs)
        {
            if (!selected.Contains(spec.Stage)) continue;
            planned[spec.Stage] = Decide(spec, settings, planned, states, skipComplete, enforceDependencies);
        }
        return new ConvertPlan(planned.Values.ToList());
    }

    private static PlannedStage Decide(StageSpec spec, ConvertSettings s, Dictionary<ConvertStage, PlannedStage> planned,
        IReadOnlyDictionary<ConvertStage, StageState> states, bool skipComplete, bool enforceDependencies)
    {
        if (spec.UnavailableReason != null) return new PlannedStage(spec, PlanAction.Unavailable, spec.UnavailableReason, []);
        if (spec.Stage == ConvertStage.Quests && (Runs(planned, ConvertStage.Scripts) || Runs(planned, ConvertStage.Meshes)))
            return new PlannedStage(spec, PlanAction.Skip, "written by the Script cache build in this run", []);
        if (enforceDependencies)
        {
            foreach (var dep in spec.DependsOn)
            {
                var willRun = planned.TryGetValue(dep, out var p) && p.Action == PlanAction.Run;
                var done = states.TryGetValue(dep, out var st) && (st.Complete || st.Usable);
                if (!willRun && !done) return new PlannedStage(spec, PlanAction.Blocked, $"needs '{Spec(dep).Title}' first (not in the cache and not in this run)", []);
            }
        }
        if (spec.Stage == ConvertStage.Scripts && planned.TryGetValue(ConvertStage.Meshes, out var meshes) && meshes.Action == PlanAction.Run)
            return new PlannedStage(spec, PlanAction.Skip, "built by the Meshes + textures stage", []);
        if (spec.Stage == ConvertStage.LodNifs && (s.NifLists == null || s.NifLists.Count == 0))
            return new PlannedStage(spec, PlanAction.Skip, "no missing LOD NIF list in the cache (a worldspace HLOD build writes one)", []);
        if (skipComplete && !s.Force && states.TryGetValue(spec.Stage, out var state) && state.Complete)
            return new PlannedStage(spec, PlanAction.Skip, $"up to date ({state.Label})", []);
        return new PlannedStage(spec, PlanAction.Run, (spec.Resumable ? "resumes where it left off" : "full run") + $", memory ceiling {CeilingFor(spec, s):N0} MB", Commands(spec, s));
    }

    private static bool Runs(Dictionary<ConvertStage, PlannedStage> planned, ConvertStage stage) =>
        planned.TryGetValue(stage, out var p) && p.Action == PlanAction.Run;

    public static int CeilingFor(StageSpec spec, ConvertSettings s) => Math.Max(s.MemoryCeilingMb, spec.MinCeilingMb);

    public static IReadOnlyList<ConvertCommand> Commands(StageSpec spec, ConvertSettings s)
    {
        var soft = CeilingFor(spec, s);
        var hard = spec.ChildMemoryGuard ? ConvertSettings.HardKillFor(soft) : soft;
        var root = s.OutputDir.TrimEnd('/', (char)92);
        var inv = CultureInfo.InvariantCulture;
        IReadOnlyDictionary<string, string>? compileEnv = spec.Stage is ConvertStage.Cells or ConvertStage.Worldspace
            ? new Dictionary<string, string> { [CellCompileMonitor.CeilingEnv] = soft.ToString(inv) }
            : null;
        ConvertCommand One(string label, string scene, List<string> a, bool guard = true)
        {
            if (s.ParentPid > 0) { a.Add("--parent-pid"); a.Add(s.ParentPid.ToString(inv)); }
            if (guard && spec.ChildMemoryGuard && compileEnv == null) { a.Add("--max-memory-mb"); a.Add(soft.ToString(inv)); }
            return new ConvertCommand(label, scene, a, soft, hard, compileEnv);
        }
        List<string> Stage(string key)
        {
            var a = Env(s);
            a.AddRange(["--stage", key]);
            Add(a, "--out", s.OutputDir);
            if (s.Limit > 0) a.AddRange(["--limit", s.Limit.ToString(inv)]);
            if (s.Force) a.Add("--force");
            return a;
        }
        switch (spec.Stage)
        {
            case ConvertStage.Meshes:
                {
                    var a = Env(s);
                    Add(a, "--out", s.OutputDir);
                    a.AddRange(["--threads", Math.Max(1, s.Threads).ToString(inv)]);
                    if (s.Limit > 0) a.AddRange(["--limit", s.Limit.ToString(inv)]);
                    if (s.Force) a.Add("--force");
                    return [One(spec.Title, spec.Scene!, a)];
                }
            case ConvertStage.LodNifs:
                return (s.NifLists ?? []).Select(list =>
                {
                    var a = Env(s);
                    Add(a, "--out", s.OutputDir);
                    a.AddRange(["--threads", Math.Max(1, s.Threads).ToString(inv), "--nif-list", list]);
                    return One($"Missing LOD NIFs ({Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(list)) ?? "")})", spec.Scene!, a);
                }).ToList();
            case ConvertStage.Scripts:
                { var a = Env(s); Add(a, "--out", s.OutputDir); a.Add("--scripts-only"); return [One(spec.Title, spec.Scene!, a, guard: false)]; }
            case ConvertStage.Quests:
                { var a = Env(s); Add(a, "--out", s.OutputDir); a.Add("--quests-only"); return [One(spec.Title, spec.Scene!, a, guard: false)]; }
            case ConvertStage.Hkx:
                return [One(spec.Title, spec.Scene!, Stage("hkx"))];
            case ConvertStage.Ba2:
                {
                    var a = Stage("ba2");
                    Add(a, "--ba2", s.Ba2Path);
                    Add(a, "--filter", s.Ba2Filter);
                    return [One(spec.Title, spec.Scene!, a)];
                }
            case ConvertStage.Rigs:
                {
                    List<string> Rig(params string[] extra)
                    {
                        var a = Env(s);
                        Add(a, "--cache-root", s.OutputDir);
                        a.AddRange(extra);
                        if (!s.Force) a.Add("--skip-existing");
                        return a;
                    }
                    return
                    [
                        One("Player rig (male)", spec.Scene!, Rig("--out", $"{root}/player/player_male.tscn")),
                        One("Player rig (female)", spec.Scene!, Rig("--gender", "female", "--out", $"{root}/player/player_female.tscn")),
                        One("Player rig (first person)", spec.Scene!, Rig("--first-person", "--out", $"{root}/player/player_male_1st.tscn")),
                        One("Player rig (pre-war male)", spec.Scene!, Rig("--prewar", "--out", $"{root}/player/player_male_prewar.tscn")),
                    ];
                }
            case ConvertStage.Cells:
                {
                    var a = Env(s);
                    a.AddRange(["--meshes", s.OutputDir, "--out", $"{root}/cells"]);
                    List<string> picked = [];
                    if (!string.IsNullOrWhiteSpace(s.CellIds)) picked.AddRange(["--cell", s.CellIds.Trim()]);
                    if (s.Limit > 0) picked.AddRange(["--limit", s.Limit.ToString(inv)]);
                    if (!s.Force) picked.Add("--resume");
                    var nifList = WorldBuild.NifListFor("interior_cells");
                    a.AddRange([.. picked, "--topped-up", nifList]);
                    var dump = WorldBuild.DumpNifs([.. Env(s), "--meshes", s.OutputDir, .. picked], nifList);
                    dump.Add("--dump-missing");
                    var convert = Env(s);
                    Add(convert, "--out", s.OutputDir);
                    convert.AddRange(WorldBuild.ConvertList(nifList, Math.Max(1, s.Threads)));
                    convert.AddRange(["--no-scripts", "--keep-progress"]);
                    if (s.ParentPid > 0) convert.AddRange(["--parent-pid", s.ParentPid.ToString(inv)]);
                    var meshSoft = CeilingFor(Spec(ConvertStage.Meshes), s);
                    convert.AddRange(["--max-memory-mb", meshSoft.ToString(inv)]);
                    return
                    [
                        One("Cells (models still to convert)", spec.Scene!, dump),
                        new ConvertCommand("Cells (convert missing models)", ConvertScene, convert, meshSoft, ConvertSettings.HardKillFor(meshSoft), BestEffort: true),
                        One(string.IsNullOrWhiteSpace(s.CellIds) ? "Cells (all interiors)" : "Cells (listed)", spec.Scene!, a),
                    ];
                }
            case ConvertStage.Worldspace:
                {
                    var a = Env(s);
                    a.AddRange(["--worldspace", string.IsNullOrWhiteSpace(s.Worldspace) ? "Commonwealth" : s.Worldspace.Trim(), "--meshes", s.OutputDir, "--out", $"{root}/worldspaces"]);
                    if (s.CenterX is { } cx && s.CenterY is { } cy && s.Radius >= 0)
                        a.AddRange(["--center", string.Create(inv, $"{cx},{cy}"), "--radius", s.Radius.ToString(inv)]);
                    if (s.Force) a.Add("--force");
                    return [One("Worldspace", spec.Scene!, a)];
                }
            default:
                return [];
        }
    }

    private static List<string> Env(ConvertSettings s)
    {
        var a = new List<string>();
        Add(a, "--mo2", s.Mo2Path);
        Add(a, "--profile", s.Profile);
        Add(a, "--data-folder", s.DataFolder);
        return a;
    }

    private static void Add(List<string> a, string flag, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) { a.Add(flag); a.Add(value); }
    }
}
