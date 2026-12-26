using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public class DevLogTests
{
    [Theory]
    [InlineData("ERROR: boom", "Error")]
    [InlineData("SCRIPT ERROR: Parse Error", "Error")]
    [InlineData("ERROR: warning C4456 treated as error", "Error")]
    [InlineData("WARNING: harbour colour has no clock", "Warning")]
    [InlineData("WARNING: 0 items found in cache", "Warning")]
    [InlineData("WARN: cache fallback triggered", "Warning")]
    [InlineData("[WARN] stale shader cache", "Warning")]
    [InlineData(@"E:\GardenEngine\opencw\native\radicle\src\engine.cpp(42,10): warning C4456: declaration of 'x' hides previous local declaration", "Warning")]
    [InlineData("[Papyrus] Actor.SetOutfit is not bound: nope", "Warning")]
    [InlineData("[WARN] 0 warnings cached, rebuilding", "Warning")]
    [InlineData("    0 Warning(s)", "Info")]
    [InlineData("Build succeeded. 0 warnings, 0 errors.", "Info")]
    [InlineData("Warnings: 0", "Info")]
    [InlineData("Warnings 0", "Info")]
    [InlineData("[Papyrus] quest started", "Info")]
    [InlineData("OpVectorExtractDynamic is not supported yet.", "Debug")]
    [InlineData("RAYSCENE_TLAS rebuilds 2 hw_builds 2", "Debug")]
    [InlineData("[Scene] loaded cell", "Info")]
    public void Classifies_severity(string line, string expected) =>
        Assert.Equal(Enum.Parse<LogSeverity>(expected), LogClassifier.ClassifySeverity(line));

    [Fact]
    public void Classifies_categories()
    {
        Assert.Equal(LogCategory.Papyrus, LogClassifier.ClassifyCategories("[Papyrus] hello"));
        Assert.Equal(LogCategory.Scene, LogClassifier.ClassifyCategories("[Scene] hello"));
        Assert.True(LogClassifier.ClassifyCategories("RAYSCENE_TLAS rebuilds 1").HasFlag(LogCategory.Renderer));
        Assert.True(LogClassifier.ClassifyCategories("[Audio] play").HasFlag(LogCategory.Audio));
        Assert.True(LogClassifier.ClassifyCategories("[NpcSpawn] 0A7D38").HasFlag(LogCategory.Npc));
        Assert.True(LogClassifier.ClassifyCategories("WARNING: WorldspaceStreamer: FullRadius 0").HasFlag(LogCategory.Streaming));
        Assert.Equal(LogCategory.None, LogClassifier.ClassifyCategories("plain line"));
    }

    [Fact]
    public void Stack_lines_inherit_the_line_above()
    {
        var b = new LogBuffer(10);
        b.Add("WARNING: [Papyrus] something odd");
        b.Add("     at: void Foo.Bar() (res://x.cs:1)");
        b.Add("         [0] void Foo.Bar()");
        var all = b.Query(LogFilter.Warnings, null);
        Assert.Equal(3, all.Count);
        Assert.All(all, e => Assert.True(e.Categories.HasFlag(LogCategory.Papyrus)));
        Assert.Equal(3, b.Query(LogFilter.Papyrus, null).Count);
    }

    [Fact]
    public void Ring_buffer_drops_oldest_but_counts_keep_going()
    {
        var b = new LogBuffer(5);
        for (int i = 0; i < 12; i++) b.Add($"line {i}");
        var rows = b.Query(LogFilter.All, null);
        Assert.Equal(5, b.Count);
        Assert.Equal(["line 7", "line 8", "line 9", "line 10", "line 11"], rows.Select(r => r.Text));
        Assert.Equal(12, b.SeverityCount(LogSeverity.Info));
    }

    [Fact]
    public void Query_filters_search_and_limits_to_newest()
    {
        var b = new LogBuffer(100);
        b.Add("ERROR: first");
        b.Add("[Papyrus] alpha");
        b.Add("[Papyrus] beta");
        b.Add("[Papyrus] ALPHA two");
        Assert.Single(b.Query(LogFilter.Errors, null));
        Assert.Equal(2, b.Query(LogFilter.Papyrus, "alpha").Count);
        Assert.Equal(["[Papyrus] beta", "[Papyrus] ALPHA two"], b.Query(LogFilter.Papyrus, null, 2).Select(e => e.Text));
    }

    [Fact]
    public void Clear_resets_everything_and_bumps_version()
    {
        var b = new LogBuffer(10);
        b.Add("ERROR: x");
        b.Add("WARNING: y");
        b.Add("info z");
        b.Add("OpVectorExtractDynamic is not supported yet.");
        long v = b.Version;
        b.Clear();
        Assert.Equal(0, b.Count);
        Assert.Empty(b.Query(LogFilter.All, null));
        Assert.Equal(0, b.SeverityCount(LogSeverity.Error));
        Assert.Equal(0, b.SeverityCount(LogSeverity.Warning));
        Assert.Equal(0, b.SeverityCount(LogSeverity.Info));
        Assert.Equal(0, b.SeverityCount(LogSeverity.Debug));
        Assert.True(b.Version > v);

        b.Add("     at: void PostClear.Line()");
        var after = b.Query(LogFilter.All, null);
        Assert.Single(after);
        Assert.Equal(LogSeverity.Info, after[0].Severity);
        Assert.Equal(1, b.SeverityCount(LogSeverity.Info));
        Assert.Equal(0, b.SeverityCount(LogSeverity.Error));
    }

    [Fact]
    public void Very_long_lines_are_truncated()
    {
        var b = new LogBuffer(2);
        b.Add(new string('x', LogBuffer.MaxLineLength * 3));
        Assert.True(b.Query(LogFilter.All, null)[0].Text.Length < LogBuffer.MaxLineLength + 40);
    }

    [Fact]
    public void Many_threads_adding_do_not_lose_counts()
    {
        var b = new LogBuffer(1000);
        Parallel.For(0, 8, _ => { for (int i = 0; i < 5000; i++) b.Add("OpVectorExtractDynamic is not supported yet."); });
        Assert.Equal(40000, b.SeverityCount(LogSeverity.Debug));
        Assert.Equal(1000, b.Count);
    }

    [Fact]
    public void Tailer_emits_only_new_complete_lines()
    {
        string path = Path.Combine(Path.GetTempPath(), "devlog-" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllText(path, "old line\n");
        var got = new List<string>();
        try
        {
            using var tail = new LogFileTailer(path, got.Add, pollMs: 60_000);
            tail.Poll();
            Assert.Empty(got);
            File.AppendAllText(path, "one\r\ntwo\npart");
            tail.Poll();
            Assert.Equal(["one", "two"], got);
            File.AppendAllText(path, "ial\n");
            tail.Poll();
            Assert.Equal(["one", "two", "partial"], got);
            File.WriteAllText(path, "fresh\n");
            tail.Poll();
            Assert.Equal("fresh", got[^1]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(@"E:\GardenEngine\GardenEngine\opencw\", @"E:\GardenEngine\GardenEngine\opencw")]
    [InlineData(@"E:\GardenEngine\GardenEngine\opencw/", @"E:\GardenEngine\GardenEngine\opencw")]
    [InlineData(@"E:\GardenEngine\GardenEngine\opencw", @"E:\GardenEngine\GardenEngine\opencw")]
    public void Normalize_project_path_and_build_game_start_info_trims_trailing_slashes(string raw, string expected)
    {
        Assert.Equal(expected, LauncherChecks.NormalizeProjectPath(raw));

        var psi = LauncherChecks.BuildGameStartInfo("godot.exe", raw, captureOutput: true);
        Assert.Equal(string.Empty, psi.Arguments);
        Assert.Equal(["--path", expected], psi.ArgumentList);
        Assert.True(psi.RedirectStandardOutput);
        Assert.True(psi.RedirectStandardError);
    }

    [Theory]
    [InlineData(true, "1")]
    [InlineData(false, "0")]
    public void BuildGameStartInfo_sets_master_debug_environment(bool enabled, string expected)
    {
        var psi = LauncherChecks.BuildGameStartInfo("godot.exe", @"C:\proj\", captureOutput: true, masterDebug: enabled);
        Assert.Equal(expected, psi.Environment["GARDEN_DEBUG"]);
        Assert.Equal(expected, psi.Environment["GARDEN_DIAGNOSTICS"]);
        Assert.Equal(expected, psi.Environment["GARDEN_DIAG"]);
    }
}
