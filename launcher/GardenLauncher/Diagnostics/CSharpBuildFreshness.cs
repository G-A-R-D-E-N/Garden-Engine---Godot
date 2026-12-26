namespace OpenCommonwealth.Launcher;

internal static class CSharpBuildFreshness
{
    private static readonly HashSet<string> BuildOutputDirs = new(StringComparer.OrdinalIgnoreCase) { "obj", "bin", ".godot" };
    private static readonly HashSet<string> UncompiledTopLevelDirs = new(StringComparer.OrdinalIgnoreCase) { "native", "probes", "tools", "tests" };

    internal static bool HasRadicleProps(string root)
    {
        string bin = Path.Combine(ProjectDir(root), "native", "radicle", "bin");
        return File.Exists(Path.Combine(bin, "Radicle.props"))
            && File.Exists(Path.Combine(bin, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so"));
    }

    private static string ProjectDir(string root) =>
        File.Exists(Path.Combine(root, "project.godot")) ? root : Path.Combine(root, "opencw");

    private static string DebugDir(string projectDir) => Path.Combine(projectDir, ".godot", "mono", "temp", "bin", "Debug");

    private static string ManifestPath(string projectDir) => Path.Combine(DebugDir(projectDir), "OpenCommonwealth.sources.txt");

    internal static bool IsStale(string root)
    {
        string projectDir = ProjectDir(root);
        string dll = Path.Combine(DebugDir(projectDir), "OpenCommonwealth.dll");
        string manifest = ManifestPath(projectDir);
        if (!File.Exists(dll) || !File.Exists(manifest)) return true;
        DateTime built = File.GetLastWriteTimeUtc(dll);
        var sources = new List<string>();
        if (CollectSources(projectDir, projectDir, built, sources)) return true;
        return !new HashSet<string>(File.ReadAllLines(manifest), StringComparer.Ordinal).SetEquals(sources);
    }

    internal static void RecordBuilt(string root)
    {
        string projectDir = ProjectDir(root);
        string debugDir = DebugDir(projectDir);
        if (!Directory.Exists(debugDir)) return;
        var sources = new List<string>();
        CollectSources(projectDir, projectDir, DateTime.MaxValue, sources);
        try { File.WriteAllLines(ManifestPath(projectDir), sources); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool CollectSources(string projectDir, string dir, DateTime builtUtc, List<string> sources)
    {
        foreach (string file in Directory.EnumerateFiles(dir))
        {
            string ext = Path.GetExtension(file);
            if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.GetLastWriteTimeUtc(file) > builtUtc) return true;
            sources.Add(Path.GetRelativePath(projectDir, file));
        }
        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            string name = Path.GetFileName(sub);
            if (BuildOutputDirs.Contains(name)) continue;
            if (dir == projectDir && UncompiledTopLevelDirs.Contains(name)) continue;
            if (CollectSources(projectDir, sub, builtUtc, sources)) return true;
        }
        return false;
    }
}
