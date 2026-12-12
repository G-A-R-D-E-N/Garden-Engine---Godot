using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Godot;
using OpenCommonwealth.Services.GameDataConversion;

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

    private static int Run(string[] raw)
    {
        string stagesArg = "all", outDir = AssetCachePaths.Root;
        string? mo2 = null, profile = null, data = null, cells = null, world = null, ba2 = null, filter = null;
        int threads = ConvertSettings.DefaultThreads, ceiling = ConvertSettings.DefaultMemoryCeilingMb, limit = -1, radius = -1;
        int? cx = null, cy = null;
        bool force = false, skipComplete = true, deps = true;
        for (var i = 0; i < raw.Length; i++)
        {
            string Next() => i + 1 < raw.Length ? raw[++i] : "";
            bool Int(string flag, ref int target)
            {
                var text = Next();
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) { target = v; return true; }
                GD.PrintErr($"[convert_all] {flag} needs a whole number, got '{text}'");
                return false;
            }
            switch (raw[i])
            {
                case "--stages": stagesArg = Next(); break;
                case "--mo2": mo2 = Next(); break;
                case "--profile": profile = Next(); break;
                case "--data-folder": data = Next(); break;
                case "--out": outDir = Next(); break;
                case "--threads": if (!Int("--threads", ref threads)) return 1; break;
                case "--max-memory-mb": if (!Int("--max-memory-mb", ref ceiling)) return 1; break;
                case "--limit": if (!Int("--limit", ref limit)) return 1; break;
                case "--radius": if (!Int("--radius", ref radius)) return 1; break;
                case "--cell": cells = Next(); break;
                case "--worldspace": world = Next(); break;
                case "--ba2": ba2 = Next(); break;
                case "--filter": filter = Next(); break;
                case "--center":
                    var parts = Next().Split(',');
                    if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                        || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
                    {
                        GD.PrintErr("[convert_all] --center needs 'x,y' cell coordinates");
                        return 1;
                    }
                    cx = x; cy = y;
                    break;
                case "--force": force = true; break;
                case "--no-skip": skipComplete = false; break;
                case "--no-deps": deps = false; break;
            }
        }

        if (!ConvertPlanner.TryParseStages(stagesArg, out var stages, out var error)) { GD.PrintErr($"[convert_all] {error}"); return 1; }
        var ctx = ConvertHost.Context(outDir);
        var settings = new ConvertSettings(mo2, profile, data, outDir, threads, ceiling, limit, OS.GetProcessId(), cells, world, cx, cy, radius, force, ba2, filter,
            ConvertCacheProbe.FindMissingNifLists(ctx.OutputDirAbs));
        var plan = ConvertPlanner.Plan(settings, stages, ConvertHost.Probe(ctx, settings), skipComplete, deps);
        foreach (var s in plan.Stages) GD.Print($"[convert_all] {s.Spec.Key}: {s.Action} ({s.Reason})");

        if (plan.Stages.Any(s => s.Action == PlanAction.Blocked)) { GD.PrintErr("[convert_all] a selected stage is blocked; nothing was run."); return 1; }
        AssetCachePaths.EnsureGdIgnore(ctx.OutputDirAbs);
        ConvertHost.ClearStaleProgress(ctx, plan.ToRun.Select(s => s.Spec.Stage));
        var last = -1;
        var result = ConvertHost.Runner(ctx).Run(plan, p =>
        {
            var pct = (int)(p.Overall * 100);
            if (pct != last) { last = pct; GD.Print($"[convert_all] {pct}% {p.Command} ({p.MemoryMb:N0} MB) {p.Line}"); }
        }, CancellationToken.None);
        GD.Print($"[convert_all] {result.Outcome}: {result.Message}");
        if (result.Outcome != ConvertOutcome.Completed) return 1;
        if (StageProgress.FailureSummary(ctx.OutputDirAbs, plan.ToRun.Select(s => s.Spec.Key)) is not { } failures) return 0;
        GD.PrintErr($"[convert_all] some outputs failed and will be retried on the next run; {failures}");
        return 1;
    }
}
