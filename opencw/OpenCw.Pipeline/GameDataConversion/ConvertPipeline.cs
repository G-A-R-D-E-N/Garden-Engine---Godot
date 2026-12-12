using System.Globalization;

namespace OpenCommonwealth.Services.GameDataConversion;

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
        new(ConvertStage.Hair, "hair", "Head hair strand bakes", "res://scenes/pipeline/hair_bake_stage.tscn", true, true, true, [ConvertStage.Meshes], null, 6144, Args: HairArgs),
    };

    private static readonly string KnownStageKeys = BuildKnownStageKeys();

    private static string BuildKnownStageKeys()
    {
        var keys = new string[Specs.Count];
        for (int i = 0; i < Specs.Count; i++) keys[i] = Specs[i].Key;
        return string.Join(", ", keys);
    }

    public static StageSpec Spec(ConvertStage stage)
    {
        for (int i = 0; i < Specs.Count; i++)
        {
            if (Specs[i].Stage == stage) return Specs[i];
        }
        throw new InvalidOperationException($"Unknown stage {stage}");
    }

    public static bool TryParseStages(string list, out HashSet<ConvertStage> stages, out string? error)
    {
        stages = new HashSet<ConvertStage>();
        error = null;
        ReadOnlySpan<char> span = list.AsSpan();
        while (!span.IsEmpty)
        {
            int comma = span.IndexOf(',');
            ReadOnlySpan<char> part = comma < 0 ? span : span[..comma];
            span = comma < 0 ? ReadOnlySpan<char>.Empty : span[(comma + 1)..];
            ReadOnlySpan<char> raw = part.Trim();
            if (raw.IsEmpty) continue;
            if (raw.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < Specs.Count; i++) stages.Add(Specs[i].Stage);
                continue;
            }
            StageSpec? spec = FindSpecByKey(raw);
            if (spec == null)
            {
                error = $"unknown stage '{raw.ToString()}'; known: {KnownStageKeys}, all";
                return false;
            }
            stages.Add(spec.Stage);
        }
        if (stages.Count == 0) error = "--stages needs at least one stage";
        return error == null;
    }

    private static StageSpec? FindSpecByKey(ReadOnlySpan<char> key)
    {
        for (int i = 0; i < Specs.Count; i++)
        {
            if (Specs[i].Key.AsSpan().Equals(key, StringComparison.OrdinalIgnoreCase)) return Specs[i];
        }
        return null;
    }

    public static ConvertPlan Plan(ConvertSettings settings, IReadOnlySet<ConvertStage> selected,
        IReadOnlyDictionary<ConvertStage, StageState> states, bool skipComplete = true, bool enforceDependencies = true)
    {
        var planned = new Dictionary<ConvertStage, PlannedStage>(selected.Count);
        var ordered = new List<PlannedStage>(selected.Count);
        for (int i = 0; i < Specs.Count; i++)
        {
            var spec = Specs[i];
            if (!selected.Contains(spec.Stage)) continue;
            var item = Decide(spec, settings, planned, states, skipComplete, enforceDependencies);
            planned[spec.Stage] = item;
            ordered.Add(item);
        }
        return new ConvertPlan(ordered);
    }

    private static PlannedStage Decide(StageSpec spec, ConvertSettings s, Dictionary<ConvertStage, PlannedStage> planned,
        IReadOnlyDictionary<ConvertStage, StageState> states, bool skipComplete, bool enforceDependencies)
    {
        if (spec.UnavailableReason != null) return new PlannedStage(spec, PlanAction.Unavailable, spec.UnavailableReason, []);
        if (TrySkipPrecheck(spec, s, planned) is { } preSkip) return preSkip;
        if (enforceDependencies && FindMissingDependency(spec, planned, states) is { } missing)
            return new PlannedStage(spec, PlanAction.Blocked, $"needs '{Spec(missing).Title}' first (not in the cache and not in this run)", []);
        var rerun = spec.Stage == ConvertStage.Hair && Runs(planned, ConvertStage.Meshes);
        if (skipComplete && !s.Force && !rerun && states.TryGetValue(spec.Stage, out var state) && state.Complete)
            return new PlannedStage(spec, PlanAction.Skip, $"up to date ({state.Label})", []);
        return new PlannedStage(spec, PlanAction.Run, (spec.Resumable ? "resumes where it left off" : "full run") + $", memory ceiling {CeilingFor(spec, s):N0} MB", Commands(spec, s));
    }

    private static PlannedStage? TrySkipPrecheck(StageSpec spec, ConvertSettings s, Dictionary<ConvertStage, PlannedStage> planned)
    {
        if (spec.Stage == ConvertStage.Quests && (Runs(planned, ConvertStage.Scripts) || Runs(planned, ConvertStage.Meshes)))
            return new PlannedStage(spec, PlanAction.Skip, "written by the Script cache build in this run", []);
        if (spec.Stage == ConvertStage.Scripts && Runs(planned, ConvertStage.Meshes))
            return new PlannedStage(spec, PlanAction.Skip, "built by the Meshes + textures stage", []);
        if (spec.Stage == ConvertStage.LodNifs && (s.NifLists == null || s.NifLists.Count == 0))
            return new PlannedStage(spec, PlanAction.Skip, "no missing LOD NIF list in the cache (a worldspace HLOD build writes one)", []);
        return null;
    }

    private static ConvertStage? FindMissingDependency(StageSpec spec, Dictionary<ConvertStage, PlannedStage> planned,
        IReadOnlyDictionary<ConvertStage, StageState> states)
    {
        foreach (var dep in spec.DependsOn)
        {
            var willRun = Runs(planned, dep);
            var done = states.TryGetValue(dep, out var st) && (st.Complete || st.Usable);
            if (!willRun && !done) return dep;
        }
        return null;
    }

    private static bool Runs(Dictionary<ConvertStage, PlannedStage> planned, ConvertStage stage) =>
        planned.TryGetValue(stage, out var p) && p.Action == PlanAction.Run;

    public static int CeilingFor(StageSpec spec, ConvertSettings s) => Math.Max(s.MemoryCeilingMb, spec.MinCeilingMb);

    public static IReadOnlyList<ConvertCommand> Commands(StageSpec spec, ConvertSettings s)
    {
        var soft = CeilingFor(spec, s);
        var hard = spec.ChildMemoryGuard ? ConvertSettings.HardKillFor(soft) : soft;
        var root = s.OutputDir.TrimEnd('/', (char)92);
        IReadOnlyDictionary<string, string>? compileEnv = spec.Stage is ConvertStage.Cells or ConvertStage.Worldspace
            ? new Dictionary<string, string> { [CellCompileMonitor.CeilingEnv] = soft.ToString(CultureInfo.InvariantCulture) }
            : null;
        var ctx = new CommandContext
        {
            Spec = spec,
            Settings = s,
            Soft = soft,
            Hard = hard,
            CompileEnv = compileEnv
        };
        ConvertCommand One(string label, string scene, List<string> a, bool guard = true) =>
            BuildCommand(ctx, label, scene, a, guard);
        if (spec.Args != null) return [One(spec.Title, spec.Scene!, spec.Args(s))];
        return spec.Stage switch
        {
            ConvertStage.Meshes => [One(spec.Title, spec.Scene!, MeshesArgs(s))],
            ConvertStage.LodNifs => LodNifsCommands(spec, s, One),
            ConvertStage.Scripts => [One(spec.Title, spec.Scene!, SimpleOutArgs(s, "--scripts-only"), guard: false)],
            ConvertStage.Quests => [One(spec.Title, spec.Scene!, SimpleOutArgs(s, "--quests-only"), guard: false)],
            ConvertStage.Hkx => [One(spec.Title, spec.Scene!, StageArgs(s, "hkx"))],
            ConvertStage.Ba2 => [One(spec.Title, spec.Scene!, Ba2Args(s))],
            ConvertStage.Rigs => RigsCommands(spec, s, root, One),
            ConvertStage.Cells => CellsCommands(spec, s, root, One),
            ConvertStage.Worldspace => [One("Worldspace", spec.Scene!, WorldspaceArgs(s, root))],
            _ => [],
        };
    }

    private sealed class CommandContext
    {
        public required StageSpec Spec { get; init; }
        public required ConvertSettings Settings { get; init; }
        public required int Soft { get; init; }
        public required int Hard { get; init; }
        public IReadOnlyDictionary<string, string>? CompileEnv { get; init; }
    }

    private static ConvertCommand BuildCommand(CommandContext ctx, string label, string scene, List<string> a, bool guard)
    {
        var inv = CultureInfo.InvariantCulture;
        if (ctx.Settings.ParentPid > 0) { a.Add("--parent-pid"); a.Add(ctx.Settings.ParentPid.ToString(inv)); }
        if (guard && ctx.Spec.ChildMemoryGuard && ctx.CompileEnv == null) { a.Add("--max-memory-mb"); a.Add(ctx.Soft.ToString(inv)); }
        return new ConvertCommand(label, scene, a, ctx.Soft, ctx.Hard, ctx.CompileEnv);
    }

    private static List<string> StageArgs(ConvertSettings s, string key)
    {
        var a = Env(s);
        a.AddRange(["--stage", key]);
        Add(a, "--out", s.OutputDir);
        if (s.Limit > 0) a.AddRange(["--limit", s.Limit.ToString(CultureInfo.InvariantCulture)]);
        if (s.Force) a.Add("--force");
        return a;
    }

    private static List<string> SimpleOutArgs(ConvertSettings s, string flag)
    {
        var a = Env(s);
        Add(a, "--out", s.OutputDir);
        a.Add(flag);
        return a;
    }

    private static List<string> MeshesArgs(ConvertSettings s)
    {
        var inv = CultureInfo.InvariantCulture;
        var a = Env(s);
        Add(a, "--out", s.OutputDir);
        a.AddRange(["--threads", Math.Max(1, s.Threads).ToString(inv)]);
        if (s.Limit > 0) a.AddRange(["--limit", s.Limit.ToString(inv)]);
        if (s.Force) a.Add("--force");
        return a;
    }

    private static List<string> Ba2Args(ConvertSettings s)
    {
        var a = StageArgs(s, "ba2");
        Add(a, "--ba2", s.Ba2Path);
        Add(a, "--filter", s.Ba2Filter);
        return a;
    }

    private static List<ConvertCommand> LodNifsCommands(StageSpec spec, ConvertSettings s, Func<string, string, List<string>, bool, ConvertCommand> one) =>
        (s.NifLists ?? []).Select(list =>
        {
            var a = Env(s);
            Add(a, "--out", s.OutputDir);
            a.AddRange(["--threads", Math.Max(1, s.Threads).ToString(CultureInfo.InvariantCulture), "--nif-list", list]);
            return one($"Missing LOD NIFs ({Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(list)) ?? "")})", spec.Scene!, a, true);
        }).ToList();

    private static List<ConvertCommand> RigsCommands(StageSpec spec, ConvertSettings s, string root, Func<string, string, List<string>, bool, ConvertCommand> one)
    {
        List<string> Rig(params string[] extra)
        {
            var a = Env(s);
            Add(a, "--cache-root", s.OutputDir);
            a.AddRange(extra);
            if (!s.Force) a.Add("--skip-existing");
            return a;
        }
        var allNpcArgs = new List<string> { "--all-npcs" };
        if (s.Limit > 0) allNpcArgs.AddRange(["--limit", s.Limit.ToString(CultureInfo.InvariantCulture)]);
        return
        [
            one("Player rig (male)", spec.Scene!, Rig("--out", $"{root}/player/player_male.tscn"), true),
            one("Player rig (female)", spec.Scene!, Rig("--gender", "female", "--out", $"{root}/player/player_female.tscn"), true),
            one("Player rig (first person)", spec.Scene!, Rig("--first-person", "--out", $"{root}/player/player_male_1st.tscn"), true),
            one("Player rig (pre-war male)", spec.Scene!, Rig("--prewar", "--out", $"{root}/player/player_male_prewar.tscn"), true),
            one("Player rig (pre-war female)", spec.Scene!, Rig("--prewar", "--gender", "female", "--out", $"{root}/player/player_female_prewar.tscn"), true),
            one("All NPC rigs", "res://scenes/pipeline/npc_rig_bake.tscn", Rig(allNpcArgs.ToArray()), true),
        ];
    }

    private static List<ConvertCommand> CellsCommands(StageSpec spec, ConvertSettings s, string root, Func<string, string, List<string>, bool, ConvertCommand> one)
    {
        var inv = CultureInfo.InvariantCulture;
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
            one("Cells (models still to convert)", spec.Scene!, dump, true),
            new ConvertCommand("Cells (convert missing models)", ConvertScene, convert, meshSoft, ConvertSettings.HardKillFor(meshSoft), BestEffort: true),
            one(string.IsNullOrWhiteSpace(s.CellIds) ? "Cells (all interiors)" : "Cells (listed)", spec.Scene!, a, true),
        ];
    }

    private static List<string> WorldspaceArgs(ConvertSettings s, string root)
    {
        var inv = CultureInfo.InvariantCulture;
        var a = Env(s);
        a.AddRange(["--worldspace", string.IsNullOrWhiteSpace(s.Worldspace) ? "Commonwealth" : s.Worldspace.Trim(), "--meshes", s.OutputDir, "--out", $"{root}/worldspaces"]);
        if (s.CenterX is { } cx && s.CenterY is { } cy && s.Radius >= 0)
            a.AddRange(["--center", string.Create(inv, $"{cx},{cy}"), "--radius", s.Radius.ToString(inv)]);
        var workers = Math.Clamp(s.Threads / 2, 1, 4);
        if (workers > 1 && (s.Radius < 0 || s.Radius >= 2)) a.AddRange(["--workers", workers.ToString(inv)]);
        if (s.Force) a.Add("--force");
        return a;
    }

    private static List<string> HairArgs(ConvertSettings s)
    {
        var a = Env(s);
        Add(a, "--out", s.OutputDir);
        if (s.Force) a.Add("--force");
        return a;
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
