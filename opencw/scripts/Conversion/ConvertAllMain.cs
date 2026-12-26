using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Godot;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Papyrus.Quest;

namespace OpenCommonwealth;

public partial class ConvertAllMain : Node
{
    public override void _Ready()
    {
        base._Ready();
        int exitCode;
        try { exitCode = Run(OS.GetCmdlineUserArgs()); }
        catch (Exception ex) { GD.PrintErr($"[convert_all] unhandled: {ex}"); exitCode = 1; }
        GetTree()?.Quit(exitCode);
    }

    private sealed class ParsedArgs
    {
        public string StagesArg = "all";
        public string OutDir = AssetCachePaths.Root;
        public string? Mo2, Profile, Data, Cells, World, Ba2, Filter;
        public int Ceiling = AssetConverterMain.AutoMemoryCeilingMb();
        public int? ExplicitThreads, Cx, Cy;
        public int RequestedCeiling;
        public int Limit = -1, Radius = -1;
        public bool Force, SkipComplete = true, Deps = true;
    }

    private static int Run(string[] raw)
    {
        if (!TryParseArgs(raw, out var args)) return 1;

        var commitBudget = VirtualCommitBudget.Resolve(
            args.Ceiling,
            ConvertRunner.DefaultMaxParallelStages,
            VirtualCommitBudget.QueryAvailableCommitMb());
        int ceiling = commitBudget.EffectiveCeilingMb;
        if (VirtualCommitBudget.FormatLowCommitNote(commitBudget) is { } lowCommitNote)
            GD.Print(lowCommitNote);

        if (!ConvertPlanner.TryParseStages(args.StagesArg, out var stages, out var error))
        {
            GD.PrintErr($"[convert_all] {error}");
            return 1;
        }

        var ctx = ConvertHost.Context(args.OutDir);
        OpenCommonwealth.Services.GpakCacheMounts.MountAll(ctx.OutputDirAbs, args.OutDir);
        var settings = BuildSettings(args, ctx, ceiling, commitBudget);
        var plan = ConvertPlanner.Plan(settings, stages,
            ConvertHost.Probe(ctx, settings, stages.Contains(ConvertStage.Cells) && args.SkipComplete && !settings.Force),
            args.SkipComplete, args.Deps);
        foreach (var s in plan.Stages) GD.Print($"[convert_all] {s.Spec.Key}: {s.Action} ({s.Reason})");

        if (plan.Stages.Any(s => s.Action == PlanAction.Blocked))
        {
            GD.PrintErr("[convert_all] a selected stage is blocked; nothing was run.");
            return 1;
        }

        Directory.CreateDirectory(ctx.OutputDirAbs);
        ConvertHost.ClearStaleProgress(ctx, plan.ToRun.Select(s => s.Spec.Stage));
        var result = ExecutePlan(ctx, plan, commitBudget, args.RequestedCeiling);
        GD.Print($"[convert_all] {result.Outcome}: {result.Message}");
        if (result.Outcome != ConvertOutcome.Completed) return 1;
        if (StageProgress.FailureSummary(ctx.OutputDirAbs, plan.ToRun.Select(s => s.Spec.Key)) is not { } failures) return 0;
        GD.PrintErr($"[convert_all] some outputs failed and will be retried on the next run; {failures}");
        return 1;
    }

    private static bool TryParseArgs(string[] raw, out ParsedArgs args)
    {
        args = new ParsedArgs();
        for (var i = 0; i < raw.Length; i++)
        {
            if (!TryApplyArg(raw, ref i, args))
                return false;
        }
        return true;
    }

    private static string Next(string[] raw, ref int i) => i + 1 < raw.Length ? raw[++i] : "";

    private static bool TryApplyArg(string[] raw, ref int i, ParsedArgs args)
    {
        switch (raw[i])
        {
            case "--stages": args.StagesArg = Next(raw, ref i); return true;
            case "--mo2": args.Mo2 = Next(raw, ref i); return true;
            case "--profile": args.Profile = Next(raw, ref i); return true;
            case "--data-folder": args.Data = Next(raw, ref i); return true;
            case "--out": args.OutDir = Next(raw, ref i); return true;
            case "--cell": args.Cells = Next(raw, ref i); return true;
            case "--worldspace": args.World = Next(raw, ref i); return true;
            case "--ba2": args.Ba2 = Next(raw, ref i); return true;
            case "--filter": args.Filter = Next(raw, ref i); return true;
            case "--force": args.Force = true; return true;
            case "--no-skip": args.SkipComplete = false; return true;
            case "--no-deps": args.Deps = false; return true;
            case "--threads":
                if (!TryParseInt("--threads", Next(raw, ref i), out var t)) return false;
                args.ExplicitThreads = t;
                return true;
            case "--max-memory-mb":
                if (!TryParseInt("--max-memory-mb", Next(raw, ref i), out args.Ceiling)) return false;
                args.RequestedCeiling = args.Ceiling;
                return true;
            case "--limit": return TryParseInt("--limit", Next(raw, ref i), out args.Limit);
            case "--radius": return TryParseInt("--radius", Next(raw, ref i), out args.Radius);
            case "--center": return TryParseCenter(Next(raw, ref i), out args.Cx, out args.Cy);
            default: return true;
        }
    }

    private static bool TryParseInt(string flag, string text, out int target)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out target))
            return true;
        GD.PrintErr($"[convert_all] {flag} needs a whole number, got '{text}'");
        return false;
    }

    private static bool TryParseCenter(string text, out int? cx, out int? cy)
    {
        cx = null; cy = null;
        var parts = text.Split(',');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
        {
            GD.PrintErr("[convert_all] --center needs 'x,y' cell coordinates");
            return false;
        }
        cx = x; cy = y;
        return true;
    }

    private static ConvertSettings BuildSettings(ParsedArgs args, ConvertHostContext ctx, int ceiling, CommitBudgetDecision commitBudget)
    {
        int threads = args.ExplicitThreads ?? AssetConverterMain.ComputeDefaultWorkers(System.Environment.ProcessorCount, ceiling);
        return new ConvertSettings(args.Mo2, args.Profile, args.Data, args.OutDir, threads, ceiling)
        {
            Limit = args.Limit,
            ParentPid = OS.GetProcessId(),
            CellIds = args.Cells,
            Worldspace = args.World,
            CenterX = args.Cx,
            CenterY = args.Cy,
            Radius = args.Radius,
            Force = args.Force,
            Ba2Path = args.Ba2,
            Ba2Filter = args.Filter,
            NifLists = ConvertCacheProbe.FindMissingNifLists(ctx.OutputDirAbs),
            StartWorldspace = NewGameConfig.Current.Worldspace,
            MaxCommitCeilingMb = commitBudget.CommitCapMb,
        };
    }

    private static ConvertResult ExecutePlan(ConvertHostContext ctx, ConvertPlan plan, CommitBudgetDecision commitBudget, long requestedMb)
    {
        var last = -1;
        string? lastCommand = null;
        var emitClock = System.Diagnostics.Stopwatch.StartNew();
        long lastEmitMs = -1000;
        long totalMemoryBudgetMb = ConvertRunner.TotalMemoryBudgetMb(commitBudget.CommitCapMb, requestedMb);
        var runner = ConvertHost.Runner(ctx, new ConvertRunnerOptions
        {
            MaxParallelStages = commitBudget.EffectiveMaxParallelStages,
            TotalMemoryBudgetMb = totalMemoryBudgetMb,
            OnStageCompleted = stage => GD.Print($"[convert_all] {stage.Spec.Key}: Done"),
        });
        return runner.Run(plan, p =>
        {
            var pct = (int)(p.Overall * 100);
            long nowMs = emitClock.ElapsedMilliseconds;
            if (!ConvertRunner.IsNotice(p.Line)
                && pct == last && string.Equals(p.Command, lastCommand, StringComparison.Ordinal) && nowMs - lastEmitMs < 1000)
                return;
            last = pct;
            lastCommand = p.Command;
            lastEmitMs = nowMs;
            string stagePct = p.StageFraction is { } sf
                ? string.Create(CultureInfo.InvariantCulture, $" [{Math.Clamp(sf * 100.0, 0.0, 100.0):0.0}%]")
                : "";
            GD.Print($"[convert_all] {pct}% {p.Command}{stagePct} ({p.MemoryMb:N0} MB) {p.Line}");
        }, CancellationToken.None);
    }
}
