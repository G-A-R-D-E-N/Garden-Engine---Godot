using LibGit2Sharp;

namespace OpenCommonwealth.Launcher;

internal static class GraphSource
{
    public const string DefaultUrl = "https://github.com/G-A-R-D-E-N/Garden-Engine.git";
    public const string DefaultToolsUrl = "https://github.com/G-A-R-D-E-N/GardenTools.git";

    public static string SourceUrl =>
        LauncherSettings.GetOrDefault("GraphSourceUrl", DefaultUrl);

    public static string ToolsUrl =>
        LauncherSettings.GetOrDefault("GardenToolsUrl", DefaultToolsUrl);

    public static (GraphSnapshot Graph, string Revision, bool FromCache) LoadMain(
        Action<string> progress, CancellationToken cancellation, bool bypassCache = false)
        => LoadRepoMain(SourceUrl, "engine", "Garden Engine", progress, cancellation, bypassCache);

    public static (GraphSnapshot Graph, string Revision, bool FromCache) LoadToolsMain(
        Action<string> progress, CancellationToken cancellation, bool bypassCache = false)
        => LoadRepoMain(ToolsUrl, "tools", "GardenTools", progress, cancellation, bypassCache);

    public static (GraphSnapshot Graph, string Revision, bool FromCache) LoadEcosystem(
        string? localEngineRoot, Action<string> progress, CancellationToken cancellation, bool bypassCache = false)
    {
        var engine = localEngineRoot is not null
            ? (Graph: CodeGraph.Build(localEngineRoot, cancellation), Revision: "local", FromCache: false)
            : LoadMain(progress, cancellation, bypassCache);

        var tools = LoadToolsMain(progress, cancellation, bypassCache);
        var merged = MergeSnapshots(("Garden-Engine", engine.Graph), ("GardenTools", tools.Graph));
        string rev = $"{engine.Revision[..Math.Min(7, engine.Revision.Length)]}+{tools.Revision[..Math.Min(7, tools.Revision.Length)]}";
        return (merged, rev, engine.FromCache && tools.FromCache);
    }

    internal static string RemoteCacheKey(string prefix, string? revision, int indexerVersion = CodeGraph.IndexerVersion) => $"{prefix}_v{indexerVersion}_{revision}";

    internal static GraphSnapshot MergeSnapshots(params (string Prefix, GraphSnapshot Snapshot)[] parts)
    {
        var nodes = new List<GraphNode>();
        var edges = new List<GraphEdge>();
        var errors = new List<string>();

        nodes.Add(new("/", "Garden Ecosystem", "folder", "", 0));

        foreach (var (prefix, snap) in parts)
        {
            var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
            string repoFolderId = "d:" + prefix;
            nodes.Add(new(repoFolderId, prefix, "folder", prefix, 0));
            edges.Add(new("/", repoFolderId, "contains"));

            foreach (var n in snap.Nodes)
            {
                if (n.Id == "/")
                {
                    idMap["/"] = repoFolderId;
                    continue;
                }
                string newId = $"{prefix}::{n.Id}";
                string newPath = string.IsNullOrEmpty(n.Path) ? prefix : $"{prefix}/{n.Path}";
                idMap[n.Id] = newId;
                nodes.Add(n with { Id = newId, Path = newPath });
            }

            foreach (var e in snap.Edges)
            {
                if (idMap.TryGetValue(e.Source, out var s) && idMap.TryGetValue(e.Target, out var t))
                    edges.Add(e with { Source = s, Target = t });
            }

            foreach (var err in snap.Errors)
                errors.Add($"[{prefix}] {err}");
        }

        return new("Garden Ecosystem", nodes, edges, errors);
    }

    static (GraphSnapshot Graph, string Revision, bool FromCache) LoadRepoMain(
        string url, string cachePrefix, string displayName,
        Action<string> progress, CancellationToken cancellation, bool bypassCache)
    {
        var gitProbe = new GitService(AppContext.BaseDirectory, url);

        if (!bypassCache && GraphCache.IsEnabled)
        {
            progress($"Checking {displayName} main for updates…");
            string? remoteSha = gitProbe.GetRemoteMainSha();
            cancellation.ThrowIfCancellationRequested();
            string cacheKey = RemoteCacheKey(cachePrefix, remoteSha);
            if (!string.IsNullOrEmpty(remoteSha) && GraphCache.TryLoad(cacheKey, out var cached) && cached is not null)
            {
                string shortSha = remoteSha.Length > 7 ? remoteSha[..7] : remoteSha;
                progress($"Loaded cached {displayName} @ {shortSha}");
                return (cached, remoteSha, true);
            }
        }

        string parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "garden-code-graph-" + string.Concat(Environment.UserName.Select(c => char.IsLetterOrDigit(c) ? c : '_'))));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(parent);
        else
        {
            Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if ((File.GetUnixFileMode(parent) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                throw new IOException("The graph snapshot folder must be private to your account.");
        }
        if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) throw new IOException("The graph snapshot folder cannot be a link.");
        string snapshot = Path.GetFullPath(Path.Combine(parent, Guid.NewGuid().ToString("N")));
        if (!snapshot.StartsWith(parent + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || Directory.Exists(snapshot))
            throw new IOException("Could not create a private graph snapshot.");
        GraphSnapshot? graph = null;
        string revision = "";
        string? cleanupError = null;
        try
        {
            progress($"Fetching {displayName} main…");
            var git = new GitService(snapshot, url);
            string? error = git.Clone(snapshot, progress, shallow: true, cancellation: cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (error is not null) throw new IOException(error);
            using (var repo = new Repository(snapshot)) revision = repo.Head.Tip.Sha;
            progress($"Indexing {displayName}…");
            graph = CodeGraph.Build(snapshot, cancellation) with { Root = $"{url}#main@{revision}" };
            GraphCache.Save(RemoteCacheKey(cachePrefix, revision), graph);
        }
        finally
        {
            cleanupError = RemoveSnapshot(snapshot);
            if (cleanupError is not null) progress(cleanupError);
        }
        if (cleanupError is not null) graph = graph! with { Errors = [.. graph!.Errors, cleanupError] };
        return (graph!, revision, false);
    }

    static string? RemoveSnapshot(string snapshot)
    {
        try
        {
            if (Directory.Exists(snapshot) && (File.GetAttributes(snapshot) & FileAttributes.ReparsePoint) == 0)
            {
                foreach (var entry in Directory.EnumerateFiles(snapshot, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    var attrs = File.GetAttributes(entry);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(snapshot, recursive: true);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not remove temporary snapshot {snapshot}: {ex.Message}";
        }
    }
}
