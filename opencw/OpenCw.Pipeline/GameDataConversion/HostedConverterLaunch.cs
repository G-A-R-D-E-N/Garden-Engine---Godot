using System.Diagnostics;
using System.IO;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class HostedConverterLaunch
{
    public const string PackageDirName = "converter";

    public static IEnumerable<string> SearchDirs(string? hostExe, string? projectPath)
    {
        var exeDir = Path.GetDirectoryName(hostExe);
        if (!string.IsNullOrWhiteSpace(exeDir)) yield return exeDir;
        var hasProject = !string.IsNullOrWhiteSpace(projectPath);
        var projectParent = hasProject ? Path.GetDirectoryName(projectPath) : null;
        var hasParent = !string.IsNullOrWhiteSpace(projectParent);
        if (hasProject) yield return projectPath!;
        if (hasParent) yield return Path.Combine(projectParent!, PackageDirName);
        foreach (var dir in StandaloneConverter.DefaultSearchDirs()) yield return dir;
        if (hasParent)
            foreach (var dir in StandaloneConverter.CheckoutBuildDirs(projectParent!)) yield return dir;
        if (hasProject)
            foreach (var dir in StandaloneConverter.CheckoutBuildDirs(projectPath!)) yield return dir;
    }

    public static ProcessStartInfo Require(
        ConvertCommand cmd,
        string outputDirAbs,
        string? projectPath,
        IReadOnlyList<string> searchDirs,
        string expectedVersionStamp,
        CancellationToken cancel = default)
    {
        (string Exe, string Reason)? rejected = null;
        return StandaloneConverter.TryStartInfo(
                cmd,
                outputDirAbs,
                searchDirs: searchDirs,
                options: new ConverterLaunchOptions(expectedVersionStamp, projectPath,
                    (exe, reason) => rejected ??= (exe, reason), Cancel: cancel))
            ?? throw new InvalidOperationException(Unavailable(cmd, rejected));
    }

    private static string Unavailable(ConvertCommand cmd, (string Exe, string Reason)? rejected)
    {
        const string NoFallback = "Godot is not used as a fallback.";
        if (!StandaloneConverter.TryGetStageKey(cmd, out var stageKey))
            return $"GardenConvert has no stage for '{cmd.Label}'. {NoFallback}";
        if (StandaloneConverter.RequiresNativeCellsBaker(stageKey) && !StandaloneConverter.CanRunCellsNatively(cmd.Args))
            return $"The GardenConvert cells stage does not take --worldspace, --center-x, --center-y or --radius. {NoFallback}";
        return rejected is { } first
            ? $"GardenConvert at {first.Exe} cannot run the '{stageKey}' stage: {first.Reason}. "
                + $"Rebuild GardenConvert or reinstall the package. {NoFallback}"
            : $"GardenConvert was not found in {StandaloneConverter.ExeEnvVar}, the {PackageDirName} folder, PATH or the repo build folders. "
                + $"Build the GardenConvert project or reinstall the package. {NoFallback}";
    }
}
