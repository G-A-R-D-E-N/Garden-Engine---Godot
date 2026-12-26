using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Flora;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth;

public partial class GrassTableStageMain : Node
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
            GD.PrintErr($"[grass] {ex.Message}");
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
            GD.PrintErr($"[grass] {error}");
            return 1;
        }
        ChildGuard.Start(raw);
        var outDir = ProjectSettings.GlobalizePath(string.IsNullOrWhiteSpace(options.Out) ? AssetCachePaths.Root : options.Out);
        ProjectSettings.SetSetting("garden/assets/cache_root", outDir);
        var source = GameDataSource.Require(options.Mo2, options.Profile, options.Data, ToolPaths.Fallout4Root);
        var fingerprint = ConvertFingerprint.Records(source) ?? "";
        var progress = new DirectProgress<(string message, double? percent)>(p => GD.Print($"[grass] {p.message}"));
        if (source.IsMo2) Mo2ProfileLoader.Load(source.Mo2Path!, source.Profile!, source.DataFolder, progress);
        else GameLoader.BuildEnvironment(progress, source.DataFolder);
        return GrassStageWriter.Write(
            Path.Combine(outDir, GrassStageWriter.FloraFolder),
            outDir,
            fingerprint,
            WorldspaceService.ListWorldspaces(),
            GrassTableBuilder.BuildLoadedTable,
            GrassTableBuilder.BuildLoadedWorld,
            msg => GD.Print(msg),
            msg => GD.PrintErr(msg),
            msg => GD.PushWarning(msg));
    }
}
