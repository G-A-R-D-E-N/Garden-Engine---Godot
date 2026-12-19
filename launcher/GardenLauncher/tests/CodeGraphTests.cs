using System.Diagnostics;
using System.Text.Json;
using LibGit2Sharp;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

// Shares the launched-process list with KillLaunchedGodotProcesses tests; do not run in parallel.
[Collection("TrackedGodotProcesses")]
public class CodeGraphTests
{
    [Fact]
    public void ChangedFilesExcludeMainOnlyChangesOnDivergedBranch()
    {
        string root = Path.Combine(Path.GetTempPath(), "garden-graph-git-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            Repository.Init(root);
            using var repo = new Repository(root);
            var signature = new Signature("Test", "test@example.invalid", DateTimeOffset.UtcNow);
            File.WriteAllText(Path.Combine(root, "base.txt"), "base");
            Commands.Stage(repo, "base.txt");
            var initial = repo.Commit("base", signature, signature);
            var main = repo.Branches["main"] ?? repo.CreateBranch("main", initial);
            var feature = repo.CreateBranch("feature", initial);
            Commands.Checkout(repo, main);
            File.WriteAllText(Path.Combine(root, "main.txt"), "main");
            Commands.Stage(repo, "main.txt");
            repo.Commit("main", signature, signature);
            Commands.Checkout(repo, feature);
            File.WriteAllText(Path.Combine(root, "feature.txt"), "feature");
            Commands.Stage(repo, "feature.txt");
            repo.Commit("feature", signature, signature);
            File.WriteAllText(Path.Combine(root, "untracked.txt"), "untracked");

            var changed = GraphAnalysis.GetGitChangedFiles(root);
            Assert.Contains("f:feature.txt", changed);
            Assert.Contains("f:untracked.txt", changed);
            Assert.DoesNotContain("f:main.txt", changed);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FindCyclesHandlesLongChainWithoutStackOverflow()
    {
        const int n = 200_000;
        var nodes = Enumerable.Range(0, n).Select(i => new GraphNode("f:" + i, "n" + i, "file", "n" + i, 0)).ToList();
        var edges = Enumerable.Range(0, n).Select(i => new GraphEdge("f:" + i, "f:" + (i + 1) % n, "calls")).ToList();
        var cycles = GraphAnalysis.FindCycles(new GraphSnapshot("x", nodes, edges, new List<string>()), "file");
        Assert.Single(cycles);
        Assert.Equal(n, cycles[0].Count);
    }

    [Fact]
    public void NodePathRecoveryPreservesStringsCommentsAndLocations()
    {
        string source = "var one = $Player/Arm\nvar two = $\"Path/Name\"\nvar str = \"$keep\" # $comment\nvar multiline = \"\"\"$keep\n$also_keep\"\"\"\n";
        string masked = CodeGraph.MaskGdNodePaths(source);
        Assert.Equal(source.Length, masked.Length);
        Assert.Equal(source.Count(c => c == '\n'), masked.Count(c => c == '\n'));
        Assert.Contains("var one = ___________", masked);
        Assert.Contains("var two = ____________", masked);
        Assert.Contains("\"$keep\" # $comment", masked);
        Assert.Contains("\"\"\"$keep\n$also_keep\"\"\"", masked);
        Assert.Equal("var broken = $\"unfinished\n", CodeGraph.MaskGdNodePaths("var broken = $\"unfinished\n"));
    }

    [Fact]
    public void ProjectOverviewAndMcpExposeCrossFileConnections()
    {
        string root = Temp();
        Directory.CreateDirectory(Path.Combine(root, "first"));
        Directory.CreateDirectory(Path.Combine(root, "second"));
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), "[application]\n");
            File.WriteAllText(Path.Combine(root, "first", "caller.cs"), "class Caller { void Run() { Other.Target(); } }");
            File.WriteAllText(Path.Combine(root, "second", "target.cs"), "class Other { public static void Target() {} }");
            File.WriteAllText(Path.Combine(root, "first", "caller.gd"), "extends Node\nconst Other = preload(\"res://second/target.gd\")\nfunc run():\n    other.gd_target()\n    load(\"res://second/scene.tscn\", CACHE_MODE_IGNORE)\n");
            File.WriteAllText(Path.Combine(root, "second", "target.gd"), "extends Node\nfunc gd_target():\n    pass\n");
            File.WriteAllText(Path.Combine(root, "second", "scene.tscn"), "[gd_scene]\n");
            var graph = CodeGraph.Build(root);
            Assert.Contains(graph.Nodes, n => n.Path == "second/scene.tscn");
            Assert.Contains(graph.Edges, e => e.Source == "f:first/caller.cs" && e.Target == "f:second/target.cs" && e.Kind == "calls between files");
            Assert.Contains(graph.Edges, e => e.Source == "f:first/caller.gd" && e.Target == "f:second/target.gd" && e.Kind == "loads resource");
            Assert.Contains(graph.Edges, e => e.Source == "f:first/caller.gd" && e.Target == "f:second/scene.tscn" && e.Kind == "loads resource");
            Assert.Contains(graph.Edges, e => e.Source == "f:first/caller.gd" && e.Target == "f:second/target.gd" && e.Kind == "possible call between files");
            var overview = GraphOverview.Create(graph, "/");
            Assert.Contains(overview.Links, l => l.Source == "d:first" && l.Target == "d:second" && l.Count == 4);
            using var mcp = JsonDocument.Parse(GraphQueries.Overview(graph));
            Assert.Contains(mcp.RootElement.GetProperty("links").EnumerateArray(), l => l.GetProperty("Source").GetString() == "d:first" && l.GetProperty("Target").GetString() == "d:second");
            int firstPage = Array.FindIndex(overview.Nodes, n => n.Id == "d:first");
            using var paged = JsonDocument.Parse(GraphQueries.Overview(graph, "/", firstPage, 1));
            Assert.Contains(paged.RootElement.GetProperty("links").EnumerateArray(), l => l.GetProperty("Target").GetString() == "d:second");
            Assert.Contains(paged.RootElement.GetProperty("externalNodes").EnumerateArray(), n => n.GetProperty("Id").GetString() == "d:second");
            using var neighbors = JsonDocument.Parse(GraphQueries.Neighbors(graph, "f:first/caller.gd"));
            Assert.Contains(neighbors.RootElement.GetProperty("edges").EnumerateArray(), e => e.GetProperty("Kind").GetString() == "loads resource");
            Assert.Empty(graph.Errors);
        }
        finally { Delete(root); }
    }

    [Fact]
    public void IndexesCSharpAndGdScriptAndExcludesNestedWorktrees()
    {
        string root = Path.Combine(Path.GetTempPath(), "garden-graph-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "sample.cs"), "class Example { void First() { Second(); } void Second() {} }");
            File.WriteAllText(Path.Combine(root, "sample.gd"), "extends Node\nfunc first():\n    second()\nfunc second():\n    pass\n");
            Directory.CreateDirectory(Path.Combine(root, ".probe"));
            File.WriteAllText(Path.Combine(root, ".probe", "hidden.cs"), "class Hidden {}");
            Directory.CreateDirectory(Path.Combine(root, "nested"));
            File.WriteAllText(Path.Combine(root, "nested", ".git"), "gitdir: elsewhere");
            File.WriteAllText(Path.Combine(root, "nested", "hidden.gd"), "func hidden():\n    pass\n");
            var graph = CodeGraph.Build(root);
            Assert.Contains(graph.Nodes, n => n.Name == "First" && n.Path == "sample.cs");
            Assert.Contains(graph.Nodes, n => n.Name == "first" && n.Path == "sample.gd");
            Assert.DoesNotContain(graph.Nodes, n => n.Path.Contains("hidden"));
            Assert.Single(graph.Edges.Where(e => e.Kind == "calls"));
            Assert.Single(graph.Edges.Where(e => e.Kind == "possible call"));
            Assert.Empty(graph.Errors);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FilesOverTwoMegabytesStayFileNodesAndReportAnError()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "big.cs"), "class Big { void Hidden() {} }\n//" + new string('x', 2_100_000));
            File.WriteAllText(Path.Combine(root, "small.cs"), "class Small { void Kept() {} }");
            var graph = CodeGraph.Build(root);
            Assert.Contains(graph.Nodes, n => n.Kind == "file" && n.Path == "big.cs");
            Assert.DoesNotContain(graph.Nodes, n => n.Name == "Hidden");
            Assert.Contains(graph.Nodes, n => n.Name == "Kept");
            Assert.Contains(graph.Errors, e => e.StartsWith("big.cs: file exceeds 2 MB", StringComparison.Ordinal));
        }
        finally { Delete(root); }
    }

    [Fact]
    public void MissingOrFileRootIsRefusedInsteadOfIndexedEmpty()
    {
        string missing = Temp();
        string file = Temp() + ".cs";
        File.WriteAllText(file, "class Standalone {}");
        try
        {
            Assert.Throws<DirectoryNotFoundException>(() => CodeGraph.Build(missing));
            Assert.Throws<DirectoryNotFoundException>(() => CodeGraph.Build(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void OverloadedNamesDoNotProduceAmbiguousCallEdges()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "calls.cs"), "class Calls { void Run() { Run(1); Other(); } void Run(int value) {} void Other() {} }");
            var graph = CodeGraph.Build(root);
            Assert.Equal(3, graph.Nodes.Count(n => n.Kind == "method"));
            var calls = graph.Edges.Where(e => e.Kind == "calls").ToArray();
            Assert.Equal(2, calls.Length);
            Assert.Contains(calls, edge => graph.Nodes.Single(n => n.Id == edge.Target).Name == "Other");
            Assert.Contains(calls, edge => graph.Nodes.Single(n => n.Id == edge.Target).Name == "Run");
        }
        finally { Delete(root); }
    }

    [Fact]
    public void LocalFunctionCallsAreNotAttributedToOuterMethods()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "caller.cs"), "class Caller { void Outer() { void Local() { Target.Run(); } } }");
            File.WriteAllText(Path.Combine(root, "target.cs"), "class Target { public static void Run() {} }");
            var graph = CodeGraph.Build(root);
            string outer = graph.Nodes.Single(n => n.Name == "Outer").Id;
            Assert.DoesNotContain(graph.Edges, e => e.Source == outer && (e.Kind is "calls" or "possible call"));
        }
        finally { Delete(root); }
    }

    [Fact]
    public void BoundExternalCallsDoNotFallBackToAnUnrelatedLocalMethod()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "caller.cs"), "class Caller { void Run() { string s = \"\"; s.ToString(); } void ToString(int value) {} }");
            var graph = CodeGraph.Build(root);
            string run = graph.Nodes.Single(n => n.Name == "Run").Id;
            Assert.DoesNotContain(graph.Edges, e => e.Source == run && (e.Kind is "calls" or "possible call"));
        }
        finally { Delete(root); }
    }

    [Fact]
    public void GdPreloadAliasesAreNotResolvedWhenShadowed()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), "[application]\n");
            File.WriteAllText(Path.Combine(root, "caller.gd"), "extends Node\nconst Target = preload(\"res://target.gd\")\nfunc run(values):\n    for Target in values:\n        Target.go()\n    var f = func(Target): Target.go()\n");
            File.WriteAllText(Path.Combine(root, "target.gd"), "extends Node\nstatic func go():\n    pass\n");
            var graph = CodeGraph.Build(root);
            Assert.DoesNotContain(graph.Edges, e => e.Source == "f:caller.gd" && e.Target == "f:target.gd" && e.Kind == "calls between files");
        }
        finally { Delete(root); }
    }

    [Fact]
    public void ResolvesUidReferencesWithinTheirGodotProject()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), "[application]\n");
            File.WriteAllText(Path.Combine(root, "caller.gd"), "extends Node\nconst Target = preload(\"uid://target1\")\nconst Scene = preload(\"uid://scene1\")\nconst Image = preload(\"uid://image1\")\nconst Ambiguous = preload(\"uid://duplicate\")\nfunc run():\n    Target.go()\n");
            File.WriteAllText(Path.Combine(root, "target.gd"), "extends Node\nstatic func go():\n    pass\n");
            File.WriteAllText(Path.Combine(root, "target.gd.uid"), "uid://target1\n");
            File.WriteAllText(Path.Combine(root, "scene.tscn"), "[gd_scene format=3 uid=\"uid://scene1\"]\n");
            File.WriteAllText(Path.Combine(root, "image.png"), "fixture");
            File.WriteAllText(Path.Combine(root, "image.png.import"), "[remap]\nuid=\"uid://image1\"\n");
            File.WriteAllText(Path.Combine(root, "one.gd"), "extends Node\n");
            File.WriteAllText(Path.Combine(root, "one.gd.uid"), "uid://duplicate\n");
            File.WriteAllText(Path.Combine(root, "two.gd"), "extends Node\n");
            File.WriteAllText(Path.Combine(root, "two.gd.uid"), "uid://duplicate\n");
            var graph = CodeGraph.Build(root);
            Assert.Contains(graph.Edges, e => e.Source == "f:caller.gd" && e.Target == "f:target.gd" && e.Kind == "loads resource");
            Assert.Contains(graph.Edges, e => e.Source == "f:caller.gd" && e.Target == "f:scene.tscn" && e.Kind == "loads resource");
            Assert.Contains(graph.Edges, e => e.Source == "f:caller.gd" && e.Target == "f:image.png" && e.Kind == "loads resource");
            Assert.Contains(graph.Edges, e => e.Source == "f:caller.gd" && e.Target == "f:target.gd" && e.Kind == "calls between files");
            Assert.DoesNotContain(graph.Edges, e => e.Source == "f:caller.gd" && (e.Target == "f:one.gd" || e.Target == "f:two.gd"));
        }
        finally { Delete(root); }
    }

    [Fact]
    public void LinkedFoldersAreNotIndexedAndSurviveCleanup()
    {
        string root = Temp(), outside = Temp();
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "linked.cs"), "class Linked { void Reached() {} }");
        File.WriteAllText(Path.Combine(root, "own.cs"), "class Own { void Reached() {} }");
        string link = Path.Combine(root, "linked");
        try
        {
            Link(link, outside);
            var graph = CodeGraph.Build(root);
            Assert.Contains(graph.Nodes, n => n.Name == "Reached" && n.Path == "own.cs");
            Assert.DoesNotContain(graph.Nodes, n => n.Path.StartsWith("linked", StringComparison.Ordinal));
            Assert.DoesNotContain(graph.Nodes, n => n.Name == "Linked");
            Assert.True(File.Exists(Path.Combine(outside, "linked.cs")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link, false);
            Delete(root);
            Delete(outside);
        }
    }

    [Fact]
    public void McpQueriesPageSearchAndResolveEveryNodeKind()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "sample.cs"), "class Example { void First() { Second(); } void Second() {} }");
            var graph = CodeGraph.Build(root);
            using var status = JsonDocument.Parse(GraphQueries.Status(graph));
            Assert.Equal(graph.Root, status.RootElement.GetProperty("Root").GetString());
            Assert.Equal(graph.Nodes.Count, status.RootElement.GetProperty("nodes").GetInt32());
            Assert.Equal(graph.Edges.Count, status.RootElement.GetProperty("edges").GetInt32());
            Assert.Equal(0, status.RootElement.GetProperty("Errors").GetArrayLength());

            using var page = JsonDocument.Parse(GraphQueries.Search(graph, "", 0, 1));
            Assert.Equal(graph.Nodes.Count, page.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(1, page.RootElement.GetProperty("nodes").GetArrayLength());
            using var clamped = JsonDocument.Parse(GraphQueries.Search(graph, "", 0, 0));
            Assert.Equal(1, clamped.RootElement.GetProperty("nodes").GetArrayLength());
            using var beyond = JsonDocument.Parse(GraphQueries.Search(graph, "", 10_000, 5));
            Assert.Equal(0, beyond.RootElement.GetProperty("nodes").GetArrayLength());
            Assert.Equal(10_000, beyond.RootElement.GetProperty("offset").GetInt32());

            string file = graph.Nodes.Single(n => n.Kind == "file" && n.Path == "sample.cs").Id;
            using var neighbors = JsonDocument.Parse(GraphQueries.Neighbors(graph, file, 0, 5));
            Assert.True(neighbors.RootElement.GetProperty("total").GetInt32() >= 2);
            Assert.Contains(neighbors.RootElement.GetProperty("edges").EnumerateArray(), e => e.GetProperty("Kind").GetString() == "contains");
            using var unknown = JsonDocument.Parse(GraphQueries.Neighbors(graph, "missing", 0, 5));
            Assert.Equal(0, unknown.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(0, unknown.RootElement.GetProperty("nodes").GetArrayLength());
        }
        finally { Delete(root); }
    }

    [Fact]
    public void RemoteCacheKeysChangeWhenIndexerVersionChanges()
    {
        string key = GraphSource.RemoteCacheKey("engine", "deadbeef");
        Assert.Equal($"engine_v{CodeGraph.IndexerVersion}_deadbeef", key);
        Assert.NotEqual(GraphSource.RemoteCacheKey("engine", "deadbeef", 1), GraphSource.RemoteCacheKey("engine", "deadbeef", 2));
        Assert.NotEqual(key, GraphSource.RemoteCacheKey("engine", "cafebabe"));
        Assert.NotEqual(key, GraphSource.RemoteCacheKey("tools", "deadbeef"));
    }

    [Fact]
    public void GodotPidReuseIsRejectedByStartTime()
    {
        var started = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(LauncherDiagnostics.IsSameProcess(started, started.AddSeconds(1)));
        Assert.False(LauncherDiagnostics.IsSameProcess(started, started.AddMinutes(5)));
        Assert.False(LauncherDiagnostics.IsSameProcess(started, started.AddMinutes(-5)));
    }

    [Fact]
    public void GodotLogTailReportsReadFailure()
    {
        string missing = Temp();
        Assert.False(LauncherDiagnostics.TryTailFile(missing, 10, out string text));
        Assert.Contains("Could not read log:", text);
    }

    [Fact]
    public void KillLaunchedGodotProcessesSkipsReusedPidWithMismatchedStartTime()
    {
        using var current = Process.GetCurrentProcess();
        DateTime staleStart = current.StartTime.AddHours(-1);
        Assert.False(LauncherDiagnostics.SameProcess(current, staleStart));
        Assert.True(LauncherDiagnostics.SameProcess(current, current.StartTime));

        LauncherDiagnostics.TrackProcess(current.Id, staleStart);
        var (killed, failed) = LauncherDiagnostics.KillLaunchedGodotProcesses();
        Assert.Equal(0, killed);
        Assert.Equal(0, failed);
        Assert.False(current.HasExited);
    }

    [Fact]
    public void KillLaunchedGodotProcessesIgnoresTrackedProcessThatAlreadyExited()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c \"set /p x=\"")
            : new ProcessStartInfo("/bin/sh", "-c \"read x\"");
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        using var child = Process.Start(info) ?? throw new InvalidOperationException("Child process could not start");
        LauncherDiagnostics.TrackGodotProcess(child);
        child.StandardInput.Close();
        child.WaitForExit();

        var (killed, failed) = LauncherDiagnostics.KillLaunchedGodotProcesses();
        Assert.Equal(0, killed);
        Assert.Equal(0, failed);
    }

    [Fact]
    public void KillLaunchedGodotProcessesTerminatesTrackedProcessTree()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"$c = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c ping -n 60 127.0.0.1 >nul' -PassThru -WindowStyle Hidden; [Console]::Out.WriteLine($c.Id); [Console]::Out.Flush(); Start-Sleep -Seconds 60\"")
            : new ProcessStartInfo("/bin/sh", "-c \"sleep 60 & echo $!; wait\"");
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        using var parent = Process.Start(info) ?? throw new InvalidOperationException("Parent test process could not start");
        Process? grandchild = null;
        try
        {
            string? pidLine = parent.StandardOutput.ReadLine();
            Assert.True(int.TryParse(pidLine?.Trim(), out int childPid), $"Expected grandchild PID on stdout, got: '{pidLine}'");
            grandchild = Process.GetProcessById(childPid);
            Assert.False(parent.HasExited);
            Assert.False(grandchild.HasExited);

            LauncherDiagnostics.TrackGodotProcess(parent);
            var (killed, failed) = LauncherDiagnostics.KillLaunchedGodotProcesses();

            Assert.True(killed >= 1, $"Expected at least 1 killed process, got {killed}");
            Assert.Equal(0, failed);
            Assert.True(parent.WaitForExit(5000), "Tracked parent process did not exit after kill");
            Assert.True(grandchild.WaitForExit(5000), "Grandchild process was orphaned after process-tree kill");
        }
        finally
        {
            try { if (grandchild is not null && !grandchild.HasExited) grandchild.Kill(entireProcessTree: true); } catch { }
            grandchild?.Dispose();
            try { if (!parent.HasExited) parent.Kill(entireProcessTree: true); } catch { }
        }
    }

    [Fact]
    public void ShutdownLaunchedGodotProcessesIsIdempotentAcrossRepeatedCalls()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c \"ping -n 60 127.0.0.1 >nul\"")
            : new ProcessStartInfo("/bin/sh", "-c \"sleep 60\"");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        using var child = Process.Start(info) ?? throw new InvalidOperationException("Child process could not start");
        try
        {
            LauncherDiagnostics.TrackGodotProcess(child);

            // Simulate MainWindow.Closing followed by AppDomain.ProcessExit and concurrent shutdown calls.
            LauncherDiagnostics.ShutdownLaunchedGodotProcesses();
            Assert.True(child.WaitForExit(5000), "Tracked process did not exit on first shutdown call");

            LauncherDiagnostics.ShutdownLaunchedGodotProcesses();
            GameCacheLaunchFlow.CancelActiveConversion();
            var (killed, failed) = LauncherDiagnostics.KillLaunchedGodotProcesses();
            Assert.Equal(0, killed);
            Assert.Equal(0, failed);
        }
        finally
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
        }
    }

    [Fact]
    public void StartEditorTracksLaunchedProcessForShutdown()
    {
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c \"ping -n 60 127.0.0.1 >nul\"")
            : new ProcessStartInfo("/bin/sh", "-c \"sleep 60\"");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;

        LauncherChecks.StartEditor(info);
        var (killed, failed) = LauncherDiagnostics.KillLaunchedGodotProcesses();
        Assert.True(killed >= 1, $"Expected StartEditor process to be tracked and killed, got killed={killed}");
        Assert.Equal(0, failed);
    }

    [Fact]
    public void GraphMcpRefusesAMissingOrInvalidFolderWithUsage()
    {
        var error = new StringWriter();
        Assert.Null(GraphCommand.ResolveRoot(new[] { "--graph-mcp" }, error));
        Assert.Contains("--graph-mcp", error.ToString());

        error = new StringWriter();
        Assert.Null(GraphCommand.ResolveRoot(new[] { "--graph-mcp", "   " }, error));
        Assert.Contains("--graph-mcp", error.ToString());

        error = new StringWriter();
        Assert.Null(GraphCommand.ResolveRoot(new[] { "--graph-mcp", Temp() }, error));
        Assert.Contains("not an existing folder", error.ToString());

        string file = Temp() + ".cs";
        File.WriteAllText(file, "class Standalone {}");
        try
        {
            error = new StringWriter();
            Assert.Null(GraphCommand.ResolveRoot(new[] { "--graph-mcp", file }, error));
            Assert.Contains("not an existing folder", error.ToString());
        }
        finally { File.Delete(file); }

        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            error = new StringWriter();
            Assert.Null(GraphCommand.ResolveRoot(new[] { "--graph-mcp", root, "--extra" }, error));
            Assert.Contains("no other arguments", error.ToString());
            Assert.Equal(Path.GetFullPath(root), GraphCommand.ResolveRoot(new[] { "--graph-mcp", root }, new StringWriter()));
        }
        finally { Delete(root); }
    }

    [Fact]
    public void IndexesSceneSignalsCSharpInheritanceAndAnalysisQueries()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "project.godot"), "[application]\n");
            File.WriteAllText(Path.Combine(root, "IBase.cs"), "interface IBase { void Ping(); }\nclass Base { }\n");
            File.WriteAllText(Path.Combine(root, "Derived.cs"), "class Derived : Base, IBase { public void Ping() {} public void Unused() {} }\n");
            File.WriteAllText(Path.Combine(root, "handler.gd"), "extends Node\nfunc _ready():\n    pass\nfunc on_pressed():\n    pass\nfunc orphan_fn():\n    pass\n");
            File.WriteAllText(Path.Combine(root, "ui.tscn"), "[gd_scene format=3]\n[ext_resource type=\"Script\" path=\"res://handler.gd\" id=\"1\"]\n[connection signal=\"pressed\" from=\"Btn\" to=\".\" method=\"on_pressed\"]\n");
            File.WriteAllText(Path.Combine(root, "a.gd"), "extends Node\nconst B = preload(\"res://b.gd\")\nfunc fa():\n    B.fb()\n");
            File.WriteAllText(Path.Combine(root, "b.gd"), "extends Node\nconst A = preload(\"res://a.gd\")\nstatic func fb():\n    pass\n");

            var graph = CodeGraph.Build(root);
            Assert.Contains(graph.Edges, e => e.Source == "f:Derived.cs" && e.Target == "f:IBase.cs" && e.Kind == "inherits");
            Assert.Contains(graph.Edges, e => e.Source == "f:Derived.cs" && e.Target == "f:IBase.cs" && e.Kind == "implements");
            Assert.Contains(graph.Edges, e => e.Source == "f:ui.tscn" && e.Target == "f:handler.gd" && e.Kind == "connects signal");

            var cycles = GraphAnalysis.FindCycles(graph, "file");
            Assert.Contains(cycles, c => c.Any(n => n.Path == "a.gd") && c.Any(n => n.Path == "b.gd"));

            var orphans = GraphAnalysis.FindOrphans(graph, "method");
            Assert.Contains(orphans, n => n.Name == "orphan_fn");
            Assert.DoesNotContain(orphans, n => n.Name == "_ready");

            var path = GraphAnalysis.FindShortestPath(graph, "f:ui.tscn", "f:handler.gd");
            Assert.NotNull(path);
            Assert.True(path!.Edges.Count >= 1);
        }
        finally { Delete(root); }
    }

    [Fact]
    public void CSharpTypesAndCallsMatchByNamespaceQualifiedSymbolInsteadOfBareName()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "alpha.cs"), "namespace Alpha { public class Helper { public static void Render(MissingType item) {} } public class BaseItem {} }");
            File.WriteAllText(Path.Combine(root, "beta.cs"), "namespace Beta { public class Helper { public static void Render(MissingType item) {} } public class BaseItem {} }");
            File.WriteAllText(Path.Combine(root, "gamma.cs"), "namespace Gamma { public class Unique { public static void OnlyHere() {} } }");
            File.WriteAllText(Path.Combine(root, "caller.cs"), "namespace App { public class Derived : Alpha.BaseItem { void Draw() { Alpha.Helper.Render(unknown); ExternalType.OnlyHere(); UnboundCall(); } } }");

            var graph = CodeGraph.Build(root);
            string draw = graph.Nodes.Single(n => n.Name == "Draw" && n.Path == "caller.cs").Id;
            string alphaRender = graph.Nodes.Single(n => n.Name == "Render" && n.Path == "alpha.cs").Id;

            Assert.Contains(graph.Edges, e => e.Source == "f:caller.cs" && e.Target == "f:alpha.cs" && e.Kind == "inherits");
            Assert.DoesNotContain(graph.Edges, e => e.Source == "f:caller.cs" && e.Target == "f:beta.cs");
            Assert.Contains(graph.Edges, e => e.Source == draw && e.Target == alphaRender);
            Assert.DoesNotContain(graph.Edges, e => e.Source == "f:caller.cs" && e.Target == "f:gamma.cs");
        }
        finally { Delete(root); }
    }

    [Fact]
    public void AmbiguousDerivedOverloadsDoNotFallBackToBaseMethod()
    {
        string root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "base.cs"), "public class Base { public void Process(int value) {} public void Inherited(int value) {} }");
            File.WriteAllText(Path.Combine(root, "derived.cs"), "public class Derived : Base { public void Process(string text) {} public void Process(int a, int b) {} }");
            File.WriteAllText(Path.Combine(root, "caller.cs"), "public class Caller { void Run(Derived derived) { derived.Process(unknown); derived.Inherited(unknown); } }");

            var graph = CodeGraph.Build(root);
            string run = graph.Nodes.Single(n => n.Name == "Run" && n.Path == "caller.cs").Id;
            string baseProcess = graph.Nodes.Single(n => n.Name == "Process" && n.Path == "base.cs").Id;
            string baseInherited = graph.Nodes.Single(n => n.Name == "Inherited" && n.Path == "base.cs").Id;

            Assert.DoesNotContain(graph.Edges, e => e.Source == run && e.Target == baseProcess);
            Assert.Contains(graph.Edges, e => e.Source == run && e.Target == baseInherited && e.Kind == "possible call");
        }
        finally { Delete(root); }
    }

    static string Temp() => Path.Combine(Path.GetTempPath(), "garden-graph-" + Guid.NewGuid().ToString("N"));

    static void Delete(string root) { if (Directory.Exists(root)) Directory.Delete(root, true); }

    static void Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        var info = new ProcessStartInfo("cmd.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "/c", "mklink", "/J", link, target }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("The junction fixture could not start");
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "The junction fixture could not be created: " + output);
    }
}
