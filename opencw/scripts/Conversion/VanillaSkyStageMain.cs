using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Lighting.Weather;

namespace OpenCommonwealth;

public partial class VanillaSkyStageMain : Node
{
    private sealed class Options
    {
        public string Out = "";
        public string? Mo2;
        public string? Profile;
        public string? Data;
    }

    private static readonly CliOptionSet<Options> OptionSet = new CliOptionSet<Options>()
        .String("--out", (o, v) => o.Out = v)
        .String("--mo2", (o, v) => o.Mo2 = v)
        .String("--profile", (o, v) => o.Profile = v)
        .String("--data-folder", (o, v) => o.Data = v);

    public override void _Ready() => CallDeferred(MethodName.Run);

    private void Run()
    {
        int code;
        try { code = Execute(OS.GetCmdlineUserArgs()); }
        catch (Exception ex)
        {
            GD.PrintErr($"[vanilla_sky] {ex.Message}");
            GD.PrintErr(ex.StackTrace ?? "");
            code = 1;
        }
        finally
        {
            TextureService.Shutdown();
        }
        GetTree().Quit(code);
    }

    private static int Execute(string[] raw)
    {
        var options = new Options();
        if (OptionSet.Parse(raw, options) is { } error)
        {
            GD.PrintErr($"[vanilla_sky] {error}");
            return 1;
        }
        ChildGuard.Start(raw);
        var outDir = ProjectSettings.GlobalizePath(string.IsNullOrWhiteSpace(options.Out) ? AssetCachePaths.Root : options.Out);
        var source = GameDataSource.Require(options.Mo2, options.Profile, options.Data, ToolPaths.Fallout4Root);
        var progress = new DirectProgress<(string message, double? percent)>(p => GD.Print($"[vanilla_sky] {p.message}"));
        static void Say(string line) => GD.Print($"[vanilla_sky] {line.Trim()}");
        var weathers = ClimateCompiler.EveryWeather(source.Load(progress).records.Environment, Say);
        VanillaSkyBake.BakeAll(weathers, outDir, Say);
        bool complete = File.Exists(Path.Combine(outDir, VanillaSky.PackFolder, VanillaSky.GradientName + ".res"));
        GD.Print($"[vanilla_sky] {weathers.Count} weathers, {(complete ? "pack is ready" : "the sky colours are missing")} in {outDir}");
        return complete ? 0 : 1;
    }
}
