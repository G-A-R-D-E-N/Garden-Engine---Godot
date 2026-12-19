using GardenDevLauncher;
using Xunit;
using System.Diagnostics;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DevSync.Tests;

public class CheckTests : RepoFixture
{
    private static string Subject(string line) => line[(line.IndexOf(' ') + 1)..];

    [Fact]
    public void RefusedExceptionCarriesItsMessage()
    {
        var error = new RefusedException("stop");
        Assert.Equal("stop", error.Message);
        Assert.IsAssignableFrom<Exception>(error);
    }

    [Fact]
    public void DirtyFileComparesByStatusAndPath()
    {
        Assert.Equal(new DirtyFile("M", "a.txt"), new DirtyFile("M", "a.txt"));
        Assert.NotEqual(new DirtyFile("M", "a.txt"), new DirtyFile("A", "a.txt"));
    }

    [Fact]
    public void BaseRefDefaultsToOriginMain() => Assert.Equal("origin/main", Engine().BaseRef);

    [Fact]
    public void BaseRefUsesTheGivenRemoteAndBranch() =>
        Assert.Equal("upstream/trunk", Engine(remote: "upstream", baseBranch: "trunk").BaseRef);

    [Fact]
    public void IsRepositoryAcceptsTheWorkingTreeAndASubdirectory()
    {
        Directory.CreateDirectory(LocalFile("folder"));
        Assert.True(SyncEngine.IsRepository(Local));
        Assert.True(SyncEngine.IsRepository(LocalFile("folder")));
    }

    [Fact]
    public void IsRepositoryRejectsAPlainDirectoryAndAMissingOne()
    {
        var plain = Path.Combine(Root, "plain");
        Directory.CreateDirectory(plain);
        Assert.False(SyncEngine.IsRepository(plain));
        Assert.False(SyncEngine.IsRepository(Path.Combine(Root, "missing")));
    }

    [Fact]
    public void CheckOnACleanCheckoutReportsUpToDate()
    {
        var outcome = Engine().Check();

        Assert.Equal("up to date with main", outcome.Summary);
        Assert.True(outcome.Snapshot.UpToDate);
        Assert.Equal("work", outcome.Snapshot.Branch);
        Assert.Equal(0, outcome.Snapshot.Behind);
        Assert.Equal(0, outcome.Snapshot.Ahead);
        Assert.Empty(outcome.Snapshot.Dirty);
        Assert.Equal(
            new[] { "fetching origin main…", "branch work (0 behind main, 0 ahead)", "uncommitted work: none" },
            Log);
    }

    [Fact]
    public void CheckSeesMainWhenTheCloneRefspecIsNarrow()
    {
        Git(Local, "config", "remote.origin.fetch", "+refs/heads/other:refs/remotes/origin/other");
        PushToMain("Fix the water level");

        var outcome = Engine().Check();

        Assert.Equal("1 behind main, 0 uncommitted file(s)", outcome.Summary);
        Assert.False(outcome.Snapshot.UpToDate);
    }

    [Fact]
    public void CheckReportsCommitsThatLandedOnMainAndBranchOnlyCommits()
    {
        PushToMain("Fix the water level");
        Write("mine.txt", "mine\n");
        CommitLocal("My own work");

        var snapshot = Engine().Check().Snapshot;

        Assert.Equal(1, snapshot.Behind);
        Assert.Equal(1, snapshot.Ahead);
        Assert.Equal(new[] { "Fix the water level" }, snapshot.BehindSubjects.Select(Subject));
        Assert.Equal(new[] { "My own work" }, snapshot.AheadSubjects.Select(Subject));
        Assert.Contains("new on main:", Log);
        Assert.Contains("only on this branch:", Log);
        Assert.Contains("branch work (1 behind main, 1 ahead)", Log);
        Assert.Matches(@"^  [0-9a-f]+ Fix the water level$", Assert.Single(Log, l => l.EndsWith("Fix the water level")));
    }

    [Fact]
    public void CheckClassifiesEachKindOfUncommittedFile()
    {
        Write("c.txt", "c\n");
        CommitLocal("Add c");
        Write("a.txt", "one\nedit\n");
        File.Delete(LocalFile("c.txt"));
        Write("mm.txt", "staged\n");
        Git(Local, "add", "mm.txt");
        Write("mm.txt", "staged\nunstaged\n");
        Write("staged.txt", "s\n");
        Git(Local, "add", "staged.txt");
        Write("u.txt", "u\n");

        var outcome = Engine().Check();

        Assert.Equal(
            new[]
            {
                new DirtyFile("M", "a.txt"),
                new DirtyFile("D", "c.txt"),
                new DirtyFile("AM", "mm.txt"),
                new DirtyFile("A", "staged.txt"),
                new DirtyFile("??", "u.txt"),
            },
            outcome.Snapshot.Dirty);
        Assert.Equal("0 behind main, 5 uncommitted file(s)", outcome.Summary);
        Assert.Contains("uncommitted work: 5 file(s)", Log);
        Assert.Contains("  M  a.txt", Log);
        Assert.Contains("  AM mm.txt", Log);
        Assert.Contains("  ?? u.txt", Log);
    }

    [Fact]
    public void CheckListsFilesInUntrackedDirectoriesIndividually()
    {
        Write("dir/one.txt", "1\n");
        Write("dir/two.txt", "2\n");

        Assert.Equal(
            new[] { new DirtyFile("??", "dir/one.txt"), new DirtyFile("??", "dir/two.txt") },
            Engine().Check().Snapshot.Dirty);
    }

    [Fact]
    public void CheckIgnoresIgnoredFiles()
    {
        IgnoreLocally("private.cfg");
        Write("private.cfg", "secret\n");

        var outcome = Engine().Check();

        Assert.Empty(outcome.Snapshot.Dirty);
        Assert.Equal("up to date with main", outcome.Summary);
    }

    [Fact]
    public void CheckListsOnlyTwentyDirtyFilesAndCountsTheRest()
    {
        for (var i = 0; i < 25; i++) Write($"f{i:D2}.txt", "x\n");

        var outcome = Engine().Check();

        Assert.Equal(25, outcome.Snapshot.Dirty.Count);
        Assert.Contains("uncommitted work: 25 file(s)", Log);
        Assert.Equal(20, Log.Count(l => l.StartsWith("  ?? f")));
        Assert.Contains("  ?? f19.txt", Log);
        Assert.DoesNotContain("  ?? f20.txt", Log);
        Assert.Contains("  … 5 more", Log);
    }

    [Fact]
    public void CheckListsOnlyTwentyIncomingCommitsNewestFirst()
    {
        for (var i = 0; i < 22; i++) PushToMain($"Commit {i}", $"m{i}.txt");

        var snapshot = Engine().Check().Snapshot;

        Assert.Equal(22, snapshot.Behind);
        Assert.Equal(20, snapshot.BehindSubjects.Count);
        Assert.Equal("Commit 21", Subject(snapshot.BehindSubjects[0]));
        Assert.Equal("Commit 2", Subject(snapshot.BehindSubjects[19]));
    }

    [Fact]
    public void CheckOnADetachedHeadReportsNoBranch()
    {
        Git(Local, "switch", "--detach");

        var snapshot = Engine().Check().Snapshot;

        Assert.Null(snapshot.Branch);
        Assert.Contains("detached HEAD (0 behind main, 0 ahead)", Log);
    }

    [Fact]
    public void CheckResolvesTheWorkingTreeRootFromASubdirectory()
    {
        Directory.CreateDirectory(LocalFile("folder"));
        Write("top.txt", "t\n");

        var snapshot = Engine(LocalFile("folder")).Check().Snapshot;

        Assert.Equal(new[] { new DirtyFile("??", "top.txt") }, snapshot.Dirty);
    }

    [Fact]
    public void CheckTracksAnotherBaseBranch()
    {
        Git(Seed, "switch", "-c", "rel");
        Write("rel.txt", "r\n", Seed);
        Git(Seed, "add", "--all");
        Git(Seed, "commit", "--no-gpg-sign", "-m", "Release work");
        Git(Seed, "push", "origin", "rel:release");

        var outcome = Engine(baseBranch: "release").Check();

        Assert.Equal("1 behind release, 0 uncommitted file(s)", outcome.Summary);
        Assert.Contains("new on release:", Log);
        Assert.Contains("fetching origin release…", Log);
    }

    [Fact]
    public void CheckRefusesAMissingDirectory()
    {
        var missing = Path.Combine(Root, "missing");
        var error = Assert.Throws<RefusedException>(() => Engine(missing).Check());
        Assert.Equal($"{Path.GetFullPath(missing)} does not exist", error.Message);
    }

    [Fact]
    public void CheckRefusesADirectoryThatIsNotAWorkingTree()
    {
        var plain = Path.Combine(Root, "plain");
        Directory.CreateDirectory(plain);
        var error = Assert.Throws<RefusedException>(() => Engine(plain).Check());
        Assert.Equal($"{Path.GetFullPath(plain)} is not a git working tree", error.Message);
    }

    [Fact]
    public void CheckRefusesWhenTheBaseBranchDoesNotExistOnTheRemote()
    {
        var error = Assert.Throws<RefusedException>(() => Engine(baseBranch: "nope").Check());
        Assert.StartsWith("git fetch --prune origin +refs/heads/nope:refs/remotes/origin/nope failed:", error.Message);
    }
}

public abstract class RepoFixture : IDisposable
{
    private const string GitConfig = "[user]\n\tname = Test\n\temail = test@example.com\n" +
        "[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n[init]\n\tdefaultBranch = main\n" +
        "[advice]\n\tdetachedHead = false\n[merge]\n\tconflictStyle = merge\n";

    private readonly string? _previousGlobal = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
    private readonly string? _previousNoSystem = Environment.GetEnvironmentVariable("GIT_CONFIG_NOSYSTEM");

    protected string Root { get; }
    protected string Origin { get; }
    protected string Seed { get; }
    protected string Local { get; }
    protected List<string> Log { get; } = new();

    protected RepoFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "devsync-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        var config = Path.Combine(Root, "gitconfig");
        File.WriteAllText(config, GitConfig);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");

        Origin = Path.Combine(Root, "origin.git");
        Seed = Path.Combine(Root, "seed");
        Local = Path.Combine(Root, "local");
        Git(Root, "init", "--bare", "--initial-branch=main", Origin);
        Git(Root, "clone", Origin, Seed);
        File.WriteAllText(Path.Combine(Seed, "a.txt"), "one\n");
        Git(Seed, "add", "--all");
        Git(Seed, "commit", "--no-gpg-sign", "-m", "Initial commit");
        Git(Seed, "push", "origin", "main");
        Git(Root, "clone", Origin, Local);
        Git(Local, "switch", "--create", "work");
    }

    protected SyncEngine Engine(string? repo = null, string remote = "origin", string baseBranch = "main", int? gitTimeoutMs = null) =>
        new(repo ?? Local, Log.Add, remote, baseBranch, gitTimeoutMs);

    protected static string Git(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(cwd);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)}: {error.Result}");
        return output.Result;
    }

    protected string LocalFile(string name) => Path.Combine(Local, name);

    protected void Write(string name, string content, string? repo = null)
    {
        var path = Path.Combine(repo ?? Local, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    protected void CommitLocal(string message)
    {
        Git(Local, "add", "--all");
        Git(Local, "commit", "--no-gpg-sign", "-m", message);
    }

    protected void PushToMain(string message, string name = "b.txt", string content = "remote\n")
    {
        Git(Seed, "pull", "--rebase", "origin", "main");
        Write(name, content, Seed);
        Git(Seed, "add", "--all");
        Git(Seed, "commit", "--no-gpg-sign", "-m", message);
        Git(Seed, "push", "origin", "main");
    }

    protected string Head() => Git(Local, "rev-parse", "HEAD").Trim();

    protected string GitDir() => Path.GetFullPath(Git(Local, "rev-parse", "--absolute-git-dir").Trim());

    protected void IgnoreLocally(string pattern) =>
        File.AppendAllText(Path.Combine(GitDir(), "info", "exclude"), "\n" + pattern + "\n");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", _previousGlobal);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", _previousNoSystem);
        if (!Directory.Exists(Root)) return;
        foreach (var path in Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(Root, recursive: true);
    }
}

public class SyncTests : RepoFixture
{
    private const string WorkCommit = "Save local work before syncing with main";
    private const string MainWork =
        "local main has 1 commit(s) not on origin/main; they are saved, " +
        "move them onto a branch and sync that branch: git switch -c my-work";

    [Fact]
    public void SyncSavesUncommittedWorkAndMergesMain()
    {
        PushToMain("Fix the water level");
        Write("work.txt", "local work\n");
        Write("a.txt", "one\nlocal edit\n");

        var outcome = Engine().Sync();

        Assert.Equal("merged origin/main into work", outcome.Summary);
        Assert.Equal("work", outcome.Snapshot.Branch);
        Assert.Equal(0, outcome.Snapshot.Behind);
        Assert.Equal(2, outcome.Snapshot.Ahead);
        Assert.Empty(outcome.Snapshot.Dirty);
        Assert.Equal("", Git(Local, "status", "--porcelain"));
        Assert.Equal("local work\n", File.ReadAllText(LocalFile("work.txt")));
        Assert.Equal("one\nlocal edit\n", File.ReadAllText(LocalFile("a.txt")));
        Assert.Equal("remote\n", File.ReadAllText(LocalFile("b.txt")));
        Assert.Equal(WorkCommit, Git(Local, "log", "-1", "--format=%s", "HEAD^1").Trim());
        Assert.Equal("2", Git(Local, "rev-list", "--count", "origin/main..HEAD").Trim());
        Assert.Contains("merged origin/main into work; 2 ahead, 0 behind", Log);
        Assert.Matches(
            @"^saved 2 file\(s\) as [0-9a-f]+ ""Save local work before syncing with main""$",
            Assert.Single(Log, l => l.StartsWith("saved 2")));
    }

    [Fact]
    public void SyncMergesMainWithAMergeCommitWhenTheTreeIsClean()
    {
        PushToMain("Fix the water level");

        var outcome = Engine().Sync();

        Assert.Equal("merged origin/main into work", outcome.Summary);
        Assert.Equal(1, outcome.Snapshot.Ahead);
        Assert.Equal(0, outcome.Snapshot.Behind);
        Assert.Contains("saved: nothing to save", Log);
        Assert.Contains("merged origin/main into work; 1 ahead, 0 behind", Log);
        Assert.Equal(2, Git(Local, "rev-list", "--parents", "-n", "1", "HEAD").Trim().Split(' ').Length - 1);
    }

    [Fact]
    public void SyncOnACleanUpToDateBranchChangesNothing()
    {
        var before = Head();

        var outcome = Engine().Sync();

        Assert.Equal("already on top of main", outcome.Summary);
        Assert.Equal(before, Head());
        Assert.Contains("saved: nothing to save", Log);
        Assert.Contains("already on top of main", Log);
    }

    [Fact]
    public void SyncOnlySavesWhenTheBranchIsAlreadyOnTopOfMain()
    {
        Write("work.txt", "local work\n");

        var outcome = Engine().Sync();

        Assert.Equal("saved 1 file(s)", outcome.Summary);
        Assert.Equal(1, outcome.Snapshot.Ahead);
        Assert.Equal(WorkCommit, Git(Local, "log", "-1", "--format=%s").Trim());
    }

    [Fact]
    public void SyncPreservesBothStagedAndUnstagedVersions()
    {
        PushToMain("Advance main");
        Write("a.txt", "staged version\n");
        Git(Local, "add", "a.txt");
        Write("a.txt", "unstaged version\n");

        Engine().Sync();

        Assert.Equal("unstaged version\n", File.ReadAllText(LocalFile("a.txt")));
        Assert.Equal("staged version\n", Git(Local, "show", "HEAD~2:a.txt"));
        Assert.Equal("unstaged version\n", Git(Local, "show", "HEAD:a.txt"));
        Assert.Equal("Save staged work before syncing with main", Git(Local, "log", "-1", "--format=%s", "HEAD~2").Trim());
        Assert.Equal(WorkCommit, Git(Local, "log", "-1", "--format=%s", "HEAD~1").Trim());
    }

    [Fact]
    public void SyncRespectsARejectingCommitHookWithoutLosingWork()
    {
        var hooks = Path.Combine(GitDir(), "hooks");
        Directory.CreateDirectory(hooks);
        var hook = Path.Combine(hooks, "pre-commit");
        File.WriteAllText(hook, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        PushToMain("Advance main");
        Write("a.txt", "staged version\n");
        Git(Local, "add", "a.txt");
        Write("a.txt", "unstaged version\n");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.StartsWith("git commit -m Save staged work before syncing with main failed:", error.Message);
        Assert.Equal(before, Head());
        Assert.Equal("staged version\n", Git(Local, "show", ":a.txt"));
        Assert.Equal("unstaged version\n", File.ReadAllText(LocalFile("a.txt")));
    }

    [Fact]
    public void SyncConflictIsRefusedBeforeMergingAndKeepsTheSavedCommit()
    {
        PushToMain("Rewrite the first file", "a.txt", "one\nremote edit\n");
        Write("a.txt", "one\nlocal edit\n");

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Matches(@"^merge was not started; saved work remains at refs/devsync/backups/[0-9a-f]{32}\. ", error.Message);
        Assert.Contains("a.txt", error.Message);
        Assert.False(File.Exists(Path.Combine(GitDir(), "MERGE_HEAD")));
        Assert.Equal("", Git(Local, "status", "--porcelain"));
        Assert.Equal(WorkCommit, Git(Local, "log", "-1", "--format=%s").Trim());
        Assert.Equal(Head(), Git(Local, "for-each-ref", "--format=%(objectname)", "refs/devsync/backups/").Trim());
        Assert.Equal("one\nlocal edit\n", File.ReadAllText(LocalFile("a.txt")));
    }

    [Fact]
    public void SyncRefusesToOverwriteAnIgnoredLocalFile()
    {
        IgnoreLocally("private.cfg");
        Write("private.cfg", "private local data\n");
        PushToMain("Add configuration", "private.cfg", "default\n");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("ignored local path may be overwritten: private.cfg; move it before syncing", error.Message);
        Assert.Equal("private local data\n", File.ReadAllText(LocalFile("private.cfg")));
        Assert.Equal(before, Head());
    }

    [Fact]
    public void SyncFromASubdirectoryStillProtectsIgnoredFilesAtTheRoot()
    {
        IgnoreLocally("private.cfg");
        Write("private.cfg", "private local data\n");
        Directory.CreateDirectory(LocalFile("folder"));
        PushToMain("Add configuration", "private.cfg", "default\n");

        var error = Assert.Throws<RefusedException>(() => Engine(LocalFile("folder")).Sync());

        Assert.Equal("ignored local path may be overwritten: private.cfg; move it before syncing", error.Message);
        Assert.Equal("private local data\n", File.ReadAllText(LocalFile("private.cfg")));
    }

    [Fact]
    public void SyncRefusesToReplaceAnIgnoredDirectoryWithAFile()
    {
        IgnoreLocally("private-dir/");
        Write("private-dir/local.txt", "private local data\n");
        PushToMain("Add file", "private-dir", "default\n");

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("ignored local path may be overwritten: private-dir/; move it before syncing", error.Message);
        Assert.Equal("private local data\n", File.ReadAllText(LocalFile("private-dir/local.txt")));
    }

    [Fact]
    public void SyncRefusesToReplaceAnIgnoredFileWithADirectory()
    {
        IgnoreLocally("private-node");
        Write("private-node", "private local data\n");
        PushToMain("Add directory", "private-node/child.txt", "default\n");

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("ignored local path may be overwritten: private-node; move it before syncing", error.Message);
        Assert.Equal("private local data\n", File.ReadAllText(LocalFile("private-node")));
    }

    [Fact]
    public void SyncComparesIgnoredPathsIgnoringCase()
    {
        IgnoreLocally("Private.cfg");
        Write("Private.cfg", "private local data\n");
        PushToMain("Add configuration", "private.cfg", "default\n");

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("ignored local path may be overwritten: Private.cfg; move it before syncing", error.Message);
    }

    [Fact]
    public void SyncLeavesUnrelatedIgnoredFilesAlone()
    {
        IgnoreLocally("local-cache/");
        Write("local-cache/local.txt", "private local data\n");
        PushToMain("Advance main");

        var outcome = Engine().Sync();

        Assert.Equal("merged origin/main into work", outcome.Summary);
        Assert.Equal("private local data\n", File.ReadAllText(LocalFile("local-cache/local.txt")));
    }

    [Fact]
    public void SyncRefusesBranchMergeOptionsThatChangeTheMerge()
    {
        Git(Local, "config", "--", "branch.work.mergeOptions", "--not-a-real-merge-option");
        PushToMain("Advance main");
        Write("work.txt", "local work\n");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("branch merge options are configured; sync manually to preserve them", error.Message);
        Assert.Equal(before, Head());
        Assert.Equal("local work\n", File.ReadAllText(LocalFile("work.txt")));
    }

    [Fact]
    public void SyncIgnoresABlankBranchMergeOptionsValue()
    {
        Git(Local, "config", "branch.work.mergeOptions", "");
        PushToMain("Advance main");

        Assert.Equal("merged origin/main into work", Engine().Sync().Summary);
    }

    [Fact]
    public void SyncPreservesExistingMergeHistory()
    {
        Git(Local, "switch", "--create", "side");
        Write("side.txt", "side\n");
        CommitLocal("Side work");
        Git(Local, "switch", "work");
        Git(Local, "merge", "--no-ff", "--no-edit", "side");
        var originalMerge = Head();
        PushToMain("Advance main");
        Write("work.txt", "uncommitted\n");

        Engine().Sync();

        Git(Local, "merge-base", "--is-ancestor", originalMerge, "HEAD");
        Assert.Equal("uncommitted\n", File.ReadAllText(LocalFile("work.txt")));
    }

    [Fact]
    public void SyncRefusesADirtySubmodule()
    {
        var sub = Path.Combine(Root, "sub");
        Git(Root, "init", "--initial-branch=main", sub);
        Write("sub.txt", "original\n", sub);
        Git(sub, "add", "sub.txt");
        Git(sub, "commit", "--no-gpg-sign", "-m", "Initial submodule");
        Git(Local, "-c", "protocol.file.allow=always", "submodule", "add", sub, "nested");
        Git(Local, "commit", "--no-gpg-sign", "-m", "Add submodule");
        Write("nested/sub.txt", "uncommitted submodule work\n");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("a submodule contains uncommitted work; save it before syncing", error.Message);
        Assert.Equal(before, Head());
        Assert.Equal("uncommitted submodule work\n", File.ReadAllText(LocalFile("nested/sub.txt")));
    }

    [Theory]
    [InlineData("rebase-merge", "a rebase is in progress")]
    [InlineData("rebase-apply", "a rebase or am is in progress")]
    [InlineData("MERGE_HEAD", "a merge is in progress")]
    [InlineData("CHERRY_PICK_HEAD", "a cherry-pick is in progress")]
    [InlineData("REVERT_HEAD", "a revert is in progress")]
    [InlineData("sequencer", "a multi-commit operation is in progress")]
    public void SyncRefusesWhileAnOperationIsInProgress(string marker, string message)
    {
        if (marker.EndsWith("_HEAD")) File.WriteAllText(Path.Combine(GitDir(), marker), Head() + "\n");
        else Directory.CreateDirectory(Path.Combine(GitDir(), marker));
        Write("work.txt", "local work\n");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal($"{message}; finish or abort it first", error.Message);
        Assert.Equal(before, Head());
        Assert.Equal("?? work.txt", Git(Local, "status", "--porcelain").Trim());
    }

    [Fact]
    public void SyncReportsTheFirstInProgressMarkerWhenSeveralExist()
    {
        Directory.CreateDirectory(Path.Combine(GitDir(), "sequencer"));
        Directory.CreateDirectory(Path.Combine(GitDir(), "rebase-merge"));

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("a rebase is in progress; finish or abort it first", error.Message);
    }

    [Fact]
    public void SyncRefusesADetachedHead()
    {
        Git(Local, "switch", "--detach");

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("HEAD is detached; check out a branch before syncing", error.Message);
    }

    [Fact]
    public void SyncFastForwardsMain()
    {
        Git(Local, "switch", "main");
        PushToMain("Fix the water level");

        var outcome = Engine().Sync();

        Assert.Equal("fast-forwarded main", outcome.Summary);
        Assert.Equal(Git(Local, "rev-parse", "origin/main").Trim(), Head());
        Assert.Equal(0, outcome.Snapshot.Behind);
        Assert.Contains("fast-forwarded main to origin/main", Log);
        Assert.Equal("remote\n", File.ReadAllText(LocalFile("b.txt")));
    }

    [Fact]
    public void SyncOnMainRefusesToFastForwardOverWorkItJustSaved()
    {
        Git(Local, "switch", "main");
        PushToMain("Fix the water level");
        Write("work.txt", "local work\n");

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal(MainWork, error.Message);
        Assert.Equal(WorkCommit, Git(Local, "log", "-1", "--format=%s").Trim());
        Assert.Equal("", Git(Local, "status", "--porcelain"));
    }

    [Fact]
    public void SyncRefusesLocalCommitsOnMainInsteadOfRewritingThem()
    {
        Git(Local, "switch", "main");
        Write("main-work.txt", "on main\n");
        CommitLocal("Work done straight on main");
        PushToMain("Fix the water level");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal(MainWork, error.Message);
        Assert.Equal(before, Head());
    }

    [Fact]
    public void SyncOnMainRefusesSquashConfiguration()
    {
        Git(Local, "switch", "main");
        Git(Local, "config", "--", "branch.main.mergeOptions", "--squash");
        PushToMain("Advance main");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("branch merge options are configured; sync manually to preserve them", error.Message);
        Assert.Equal(before, Head());
        Assert.Equal("", Git(Local, "status", "--porcelain"));
    }

    [Fact]
    public void SyncOnMainRefusesAnIgnoredFileCollision()
    {
        Git(Local, "switch", "main");
        IgnoreLocally("private.cfg");
        Write("private.cfg", "private local data\n");
        PushToMain("Add configuration", "private.cfg", "default\n");
        var before = Head();

        var error = Assert.Throws<RefusedException>(() => Engine().Sync());

        Assert.Equal("ignored local path may be overwritten: private.cfg; move it before syncing", error.Message);
        Assert.Equal("private local data\n", File.ReadAllText(LocalFile("private.cfg")));
        Assert.Equal(before, Head());
    }

    [Fact]
    public void SyncRefusesAMissingDirectoryAndANonRepository()
    {
        var missing = Path.Combine(Root, "missing");
        var plain = Path.Combine(Root, "plain");
        Directory.CreateDirectory(plain);

        Assert.Equal($"{Path.GetFullPath(missing)} does not exist", Assert.Throws<RefusedException>(() => Engine(missing).Sync()).Message);
        Assert.Equal($"{Path.GetFullPath(plain)} is not a git working tree", Assert.Throws<RefusedException>(() => Engine(plain).Sync()).Message);
    }

    [Fact]
    public void ATimedOutMergeIsRecoveredAndReportsTheBackupRef()
    {
        PushToMain("Fix the water level");
        Write("work.txt", "local work\n");
        CommitLocal("Local work");
        var hook = Path.Combine(Local, ".git", "hooks", "pre-merge-commit");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\nsleep 30\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var refused = Assert.Throws<RefusedException>(() => Engine(gitTimeoutMs: 5000).Sync());
        Assert.Contains("saved work remains at refs/devsync/backups/", refused.Message);
        Assert.Contains("did not finish", refused.Message);
        Assert.False(File.Exists(Path.Combine(Local, ".git", "MERGE_HEAD")));
        Assert.False(File.Exists(Path.Combine(GitDir(), "index.lock")));
        Assert.Equal("local work\n", File.ReadAllText(LocalFile("work.txt")));
        Assert.Equal("", Git(Local, "status", "--porcelain"));
        var backup = Git(Local, "for-each-ref", "--format=%(refname)", "refs/devsync/backups/").Trim();
        Assert.StartsWith("refs/devsync/backups/", backup);
        Assert.Equal(Head(), Git(Local, "rev-parse", backup).Trim());
    }
}
