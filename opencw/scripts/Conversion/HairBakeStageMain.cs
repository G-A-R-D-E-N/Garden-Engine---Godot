using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hair.Strands.Bake;

namespace OpenCommonwealth;

public partial class HairBakeStageMain : Node3D
{
    private sealed class Options
    {
        public string Out = "";
        public string? Mo2;
        public string? Profile;
        public string? Data;
        public bool Force;
        public bool Resume;
    }

    private static readonly CliOptionSet<Options> OptionSet = new CliOptionSet<Options>()
        .String("--out", (o, v) => o.Out = v)
        .String("--mo2", (o, v) => o.Mo2 = v)
        .String("--profile", (o, v) => o.Profile = v)
        .String("--data-folder", (o, v) => o.Data = v)
        .Flag("--force", o => o.Force = true)
        .Flag("--resume-forced", o => o.Resume = true);

    public override void _Ready() => CallDeferred(MethodName.Run);

    private void Run()
    {
        int code;
        try { code = Execute(OS.GetCmdlineUserArgs()); }
        catch (Exception ex)
        {
            GD.PrintErr($"[hair_bake] {ex.Message}");
            GD.PrintErr(ex.StackTrace ?? "");
            code = 1;
        }
        GetTree().Quit(code);
    }

    private int Execute(string[] raw)
    {
        var options = new Options();
        if (OptionSet.Parse(raw, options) is { } error)
        {
            GD.PrintErr($"[hair_bake] {error}");
            return 1;
        }
        ChildGuard.Start(raw);
        var guard = ChildGuard.Parse(raw);
        var outDir = ProjectSettings.GlobalizePath(string.IsNullOrWhiteSpace(options.Out) ? AssetCachePaths.Root : options.Out);
        ProjectSettings.SetSetting("garden/assets/cache_root", outDir);
        if (HairBakeStage.ConvertedMismatch(outDir) is { } why)
        {
            GD.PrintErr("[hair_bake] " + why);
            return 1;
        }
        GpakCacheMounts.MountDefaultCache();
        var source = GameDataSource.Require(options.Mo2, options.Profile, options.Data, ToolPaths.Fallout4Root);
        var stamp = ConvertFingerprint.Expect(source, ConvertCacheProbe.ReadMeshFormat(outDir)).HairStamp;
        if (stamp == null)
        {
            GD.PrintErr("[hair_bake] the load order fingerprint or the mesh format marker could not be read, so the stage cannot be stamped");
            return 1;
        }
        GD.Print($"[hair_bake] head hair bakes under {outDir}");
        return HairBakeStage.Run(this, new HairBakeRun(outDir, stamp, options.Force, options.Resume, guard));
    }
}
