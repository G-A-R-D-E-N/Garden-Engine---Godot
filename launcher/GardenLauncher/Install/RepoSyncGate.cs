using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Launcher;

internal enum SyncGateOutcome
{
    AllowSynced,
    AllowOffline,
    AllowNotARepo,
    BlockMainFastForward,
    BlockMainPreserveLocal,
    BlockFeatureMerge,
}

internal sealed record RepoSyncSnapshot
{
    public string Branch { get; init; } = "";
    public string HeadSha { get; init; } = "";
    public string RemoteMainSha { get; init; } = "";
    public int BehindMain { get; init; }
    public int AheadMain { get; init; }
    public bool Dirty { get; init; }
    public bool Offline { get; init; }
    public bool IsMainBranch { get; init; }
    public bool IsRepo { get; init; } = true;
    public string? Error { get; init; }

    internal string ShortHead => Shorten(HeadSha);
    internal string ShortRemoteMain => Shorten(RemoteMainSha);

    private static string Shorten(string? sha) =>
        string.IsNullOrWhiteSpace(sha) ? "unknown" : sha[..Math.Min(7, sha.Length)];
}

internal sealed record SyncGateDecision(
    SyncGateOutcome Outcome,
    string Headline,
    string Detail,
    string? PrimaryActionLabel,
    bool CanPlay);

internal sealed record RepoSyncActionResult(
    bool Success,
    string Message,
    string? BackupRef,
    string? WipBranch,
    RepoSyncSnapshot After,
    bool CSharpChanged);

internal static class RepoSyncGate
{
    internal const int DefaultMaxFeatureBehind = 5;
    private const string BackupRefPrefix = "refs/garden-launcher/backups/";
    private static readonly string[] ProtectedPaths = ["GameCache", "LauncherData"];

    internal static string? FindRepoRoot(string startPath)
    {
        if (string.IsNullOrWhiteSpace(startPath) || !Directory.Exists(startPath))
            return null;
        var res = RunGit(startPath, ["rev-parse", "--show-toplevel"], timeoutMs: 5000);
        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
            return null;
        return res.StdOut.Trim();
    }

    internal static RepoSyncSnapshot Inspect(string path, bool fetchRemote = true, string remoteName = "origin")
    {
        string? repoRoot = FindRepoRoot(path);
        if (repoRoot is null)
            return new RepoSyncSnapshot { IsRepo = false, Error = "Not a git repository." };

        string branch = ReadBranchName(repoRoot);
        bool isMain = string.Equals(branch, GitService.MainBranch, StringComparison.Ordinal);
        string headSha = ReadRev(repoRoot, "HEAD");
        bool dirty = IsWorkingTreeDirty(repoRoot);

        bool offline = false;
        string? fetchError = null;
        if (fetchRemote)
        {
            var fetch = RunGit(repoRoot, ["fetch", remoteName, GitService.MainBranch], timeoutMs: 20000);
            if (fetch.ExitCode != 0)
            {
                offline = true;
                fetchError = FirstLine(fetch.StdErr, "Unable to reach remote.");
            }
        }

        string remoteRef = $"{remoteName}/{GitService.MainBranch}";
        string remoteSha = ReadRev(repoRoot, remoteRef);
        if (string.IsNullOrEmpty(remoteSha))
        {
            return new RepoSyncSnapshot
            {
                Branch = branch,
                HeadSha = headSha,
                Dirty = dirty,
                Offline = true,
                IsMainBranch = isMain,
                IsRepo = true,
                Error = fetchError ?? $"Remote ref '{remoteRef}' not found.",
            };
        }

        var (ahead, behind) = ReadDivergence(repoRoot, remoteRef);
        return new RepoSyncSnapshot
        {
            Branch = branch,
            HeadSha = headSha,
            RemoteMainSha = remoteSha,
            BehindMain = behind,
            AheadMain = ahead,
            Dirty = dirty,
            Offline = offline,
            IsMainBranch = isMain,
            IsRepo = true,
            Error = fetchError,
        };
    }

    internal static SyncGateDecision Evaluate(RepoSyncSnapshot snapshot, int maxFeatureBehind = DefaultMaxFeatureBehind)
    {
        if (!snapshot.IsRepo)
            return new SyncGateDecision(SyncGateOutcome.AllowNotARepo, "Not a git checkout", "Sync gate skipped (not a git repo).", null, true);

        if (snapshot.Offline)
            return new SyncGateDecision(
                SyncGateOutcome.AllowOffline,
                "[OFFLINE — SYNC UNVERIFIED]",
                $"Could not reach origin/main ({snapshot.Error ?? "offline"}). Play is allowed with offline tag.",
                null,
                true);

        if (snapshot.IsMainBranch)
            return EvaluateMainBranch(snapshot);

        if (snapshot.BehindMain <= maxFeatureBehind)
            return new SyncGateDecision(
                SyncGateOutcome.AllowSynced,
                $"{snapshot.Branch} @ {snapshot.ShortHead} · Synced",
                snapshot.BehindMain == 0
                    ? "Up to date with origin/main."
                    : $"{snapshot.BehindMain} commit(s) behind origin/main (within {maxFeatureBehind}-commit feature allowance).",
                null,
                true);

        return new SyncGateDecision(
            SyncGateOutcome.BlockFeatureMerge,
            $"{snapshot.Branch} is {snapshot.BehindMain} commits behind origin/main",
            $"Feature branches more than {maxFeatureBehind} commits behind origin/main must merge before play. A backup ref is created first and 0 bytes are lost on conflict.",
            "Save Work & Merge main",
            false);
    }

    private static SyncGateDecision EvaluateMainBranch(RepoSyncSnapshot snapshot)
    {
        if (snapshot.BehindMain == 0)
            return new SyncGateDecision(
                SyncGateOutcome.AllowSynced,
                $"main @ {snapshot.ShortHead} · Synced",
                snapshot.AheadMain > 0
                    ? $"Up to date with origin/main ({snapshot.AheadMain} local commit(s) ahead)."
                    : "Up to date with origin/main.",
                null,
                true);

        if (snapshot.AheadMain == 0 && !snapshot.Dirty)
            return new SyncGateDecision(
                SyncGateOutcome.BlockMainFastForward,
                $"main is {snapshot.BehindMain} commit(s) behind origin/main",
                "Your working tree is clean. Fast-forward main to origin/main before playing.",
                "Sync to main & Play",
                false);

        string localState = snapshot.AheadMain > 0 && snapshot.Dirty
            ? $"{snapshot.AheadMain} local commit(s) and uncommitted changes"
            : snapshot.AheadMain > 0
                ? $"{snapshot.AheadMain} local commit(s)"
                : "uncommitted changes";

        return new SyncGateDecision(
            SyncGateOutcome.BlockMainPreserveLocal,
            $"main is {snapshot.BehindMain} commit(s) behind with {localState}",
            "To guarantee zero data loss, your local work will be saved to a new wip/* branch before main fast-forwards to origin/main.",
            "Save to WIP Branch & Sync main",
            false);
    }

    internal static RepoSyncActionResult SyncSafe(
        string path,
        int maxFeatureBehind = DefaultMaxFeatureBehind,
        string? userSlug = null,
        string remoteName = "origin")
    {
        string? repoRoot = FindRepoRoot(path);
        if (repoRoot is null)
        {
            var notRepo = new RepoSyncSnapshot { IsRepo = false, Error = "Not a git repository." };
            return new RepoSyncActionResult(false, "Not a git repository.", null, null, notRepo, false);
        }

        var before = Inspect(repoRoot, fetchRemote: true, remoteName: remoteName);
        if (before.Offline)
            return new RepoSyncActionResult(true, "Offline — skipping sync.", null, null, before, false);

        var stagedProtected = FindStagedProtectedPaths(repoRoot);
        if (stagedProtected.Count > 0)
        {
            return new RepoSyncActionResult(
                false,
                $"Protected paths are staged in the git index ({string.Join(", ", stagedProtected)}). Unstage them with `git restore --staged GameCache LauncherData` before syncing.",
                null,
                null,
                before,
                false);
        }

        string remoteRef = $"{remoteName}/{GitService.MainBranch}";
        var ignoredCollisions = FindIgnoredIncomingCollisions(repoRoot, remoteRef);
        if (ignoredCollisions.Count > 0)
        {
            return new RepoSyncActionResult(
                false,
                $"Sync refused to avoid overwriting ignored local file(s) that are now tracked on {remoteRef}: {string.Join(", ", ignoredCollisions)}. Move or back them up first.",
                null,
                null,
                before,
                false);
        }

        bool hadDirtyCSharp = HasDirtyCSharpChanges(repoRoot);
        string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssZ");
        if (!TryCreateBackupRef(repoRoot, before.Branch, stamp, out string backupRef, out string backupError))
        {
            return new RepoSyncActionResult(
                false,
                $"Could not create backup ref '{backupRef}' ({backupError}). Sync aborted with 0 changes.",
                null,
                null,
                before,
                false);
        }

        if (before.IsMainBranch)
            return SyncMainSafe(repoRoot, before, backupRef, stamp, userSlug, remoteName, hadDirtyCSharp);

        return SyncFeatureSafe(repoRoot, before, backupRef, maxFeatureBehind, remoteName, hadDirtyCSharp);
    }

    private static RepoSyncActionResult SyncMainSafe(
        string repoRoot,
        RepoSyncSnapshot before,
        string backupRef,
        string stamp,
        string? userSlug,
        string remoteName,
        bool hadDirtyCSharp)
    {
        if (before.BehindMain == 0)
            return new RepoSyncActionResult(true, "Already synced with origin/main.", backupRef, null, before, false);

        string remoteRef = $"{remoteName}/{GitService.MainBranch}";
        if (before.AheadMain == 0 && !before.Dirty)
        {
            var ff = RunGit(repoRoot, ["merge", "--ff-only", remoteRef], timeoutMs: 20000);
            var afterFf = Inspect(repoRoot, fetchRemote: false, remoteName: remoteName);
            if (ff.ExitCode != 0)
                return new RepoSyncActionResult(false, $"Fast-forward failed: {FirstLine(ff.StdErr, "git merge --ff-only failed")}. Backup ref: {backupRef}", backupRef, null, afterFf, false);

            bool csChanged = hadDirtyCSharp || HasCSharpChanges(repoRoot, before.HeadSha, afterFf.HeadSha);
            return new RepoSyncActionResult(true, $"Fast-forwarded main to {afterFf.ShortHead}.", backupRef, null, afterFf, csChanged);
        }

        return PreserveMainWorkAndSync(new PreserveMainSyncRequest
        {
            RepoRoot = repoRoot,
            Before = before,
            BackupRef = backupRef,
            Stamp = stamp,
            UserSlug = userSlug,
            RemoteName = remoteName,
            RemoteRef = remoteRef,
            HadDirtyCSharp = hadDirtyCSharp,
        });
    }

    private sealed record PreserveMainSyncRequest
    {
        public required string RepoRoot { get; init; }
        public required RepoSyncSnapshot Before { get; init; }
        public required string BackupRef { get; init; }
        public required string Stamp { get; init; }
        public string? UserSlug { get; init; }
        public required string RemoteName { get; init; }
        public required string RemoteRef { get; init; }
        public bool HadDirtyCSharp { get; init; }
    }

    private static RepoSyncActionResult PreserveMainWorkAndSync(PreserveMainSyncRequest req)
    {
        string slug = SanitizeRefPart(string.IsNullOrWhiteSpace(req.UserSlug) ? ResolveUserSlug(req.RepoRoot) : req.UserSlug);
        string wipBranch = $"wip/{slug}-{req.Stamp}";

        var checkoutWip = RunGit(req.RepoRoot, ["checkout", "-b", wipBranch], timeoutMs: 15000);
        if (checkoutWip.ExitCode != 0)
        {
            var afterFail = Inspect(req.RepoRoot, fetchRemote: false, remoteName: req.RemoteName);
            return new RepoSyncActionResult(false, $"Could not create WIP branch '{wipBranch}': {FirstLine(checkoutWip.StdErr, "checkout failed")}. Backup ref: {req.BackupRef}", req.BackupRef, null, afterFail, false);
        }

        if (req.Before.Dirty)
        {
            string? commitErr = CommitWipChanges(req.RepoRoot, "wip: preserve local main changes before syncing to origin/main");
            if (commitErr is not null)
            {
                var afterFail = Inspect(req.RepoRoot, fetchRemote: false, remoteName: req.RemoteName);
                return new RepoSyncActionResult(false, $"Could not commit WIP changes on '{wipBranch}': {commitErr}. Your work is untouched on '{wipBranch}' (backup ref: {req.BackupRef}).", req.BackupRef, wipBranch, afterFail, false);
            }
        }

        // Safely move local main pointer to origin/main while on the clean WIP branch (no reset --hard).
        var moveMain = RunGit(req.RepoRoot, ["branch", "-f", GitService.MainBranch, req.RemoteRef], timeoutMs: 10000);
        if (moveMain.ExitCode != 0)
        {
            var afterFail = Inspect(req.RepoRoot, fetchRemote: false, remoteName: req.RemoteName);
            return new RepoSyncActionResult(false, $"Saved work to '{wipBranch}', but could not advance main: {FirstLine(moveMain.StdErr, "branch update failed")}.", req.BackupRef, wipBranch, afterFail, false);
        }

        var checkoutMain = RunGit(req.RepoRoot, ["checkout", GitService.MainBranch], timeoutMs: 15000);
        var after = Inspect(req.RepoRoot, fetchRemote: false, remoteName: req.RemoteName);
        if (checkoutMain.ExitCode != 0)
            return new RepoSyncActionResult(false, $"Saved work to '{wipBranch}', but could not switch back to main: {FirstLine(checkoutMain.StdErr, "checkout main failed")}.", req.BackupRef, wipBranch, after, false);

        bool csChanged = req.HadDirtyCSharp
            || HasCSharpChanges(req.RepoRoot, wipBranch, after.HeadSha)
            || HasCSharpChanges(req.RepoRoot, req.Before.HeadSha, after.HeadSha);
        return new RepoSyncActionResult(
            true,
            $"Saved local work to '{wipBranch}' and synced main to {after.ShortHead} (backup: {req.BackupRef}).",
            req.BackupRef,
            wipBranch,
            after,
            csChanged);
    }

    private static RepoSyncActionResult SyncFeatureSafe(
        string repoRoot,
        RepoSyncSnapshot before,
        string backupRef,
        int maxFeatureBehind,
        string remoteName,
        bool hadDirtyCSharp)
    {
        if (before.BehindMain <= maxFeatureBehind)
            return new RepoSyncActionResult(true, "Feature branch is within sync threshold.", backupRef, null, before, false);

        if (before.Dirty)
        {
            string? commitErr = CommitWipChanges(repoRoot, "wip: auto-save before merging origin/main");
            if (commitErr is not null)
            {
                var afterFail = Inspect(repoRoot, fetchRemote: false, remoteName: remoteName);
                return new RepoSyncActionResult(false, $"Could not auto-save WIP changes before merge: {commitErr}. Backup ref: {backupRef}", backupRef, null, afterFail, false);
            }
        }

        string remoteRef = $"{remoteName}/{GitService.MainBranch}";
        var merge = RunGit(repoRoot, ["merge", "--no-edit", remoteRef], timeoutMs: 25000);
        if (merge.ExitCode != 0)
        {
            _ = RunGit(repoRoot, ["merge", "--abort"], timeoutMs: 10000);
            var afterAbort = Inspect(repoRoot, fetchRemote: false, remoteName: remoteName);
            return new RepoSyncActionResult(
                false,
                $"Merge conflicts with {remoteRef} — merge aborted cleanly so 0 bytes were lost. Resolve manually when ready (backup ref: {backupRef}).",
                backupRef,
                null,
                afterAbort,
                false);
        }

        var after = Inspect(repoRoot, fetchRemote: false, remoteName: remoteName);
        bool csChanged = hadDirtyCSharp || HasCSharpChanges(repoRoot, before.HeadSha, after.HeadSha);
        return new RepoSyncActionResult(
            true,
            $"Merged {remoteRef} into {after.Branch} cleanly (backup: {backupRef}).",
            backupRef,
            null,
            after,
            csChanged);
    }

    private static bool TryCreateBackupRef(string repoRoot, string branch, string stamp, out string backupRef, out string error)
    {
        string safeBranch = SanitizeRefPart(branch);
        backupRef = $"{BackupRefPrefix}{safeBranch}-{stamp}";
        var res = RunGit(repoRoot, ["update-ref", backupRef, "HEAD"], timeoutMs: 5000);
        if (res.ExitCode != 0)
        {
            error = FirstLine(res.StdErr, "git update-ref failed");
            return false;
        }
        error = "";
        return true;
    }

    private static string? CommitWipChanges(string repoRoot, string message)
    {
        var stagedProtected = FindStagedProtectedPaths(repoRoot);
        if (stagedProtected.Count > 0)
            return $"Protected paths are staged in the git index ({string.Join(", ", stagedProtected)}). Unstage them before committing WIP.";

        var addArgs = new List<string> { "add", "-A", "--", "." };
        foreach (string protectedPath in ProtectedPaths)
            addArgs.Add($":(exclude){protectedPath}");

        var add = RunGit(repoRoot, addArgs, timeoutMs: 15000);
        if (add.ExitCode != 0)
            return FirstLine(add.StdErr, "git add failed");

        stagedProtected = FindStagedProtectedPaths(repoRoot);
        if (stagedProtected.Count > 0)
            return $"Protected paths cannot be included in a WIP commit ({string.Join(", ", stagedProtected)}).";

        var commit = RunGit(repoRoot, ["commit", "-m", message], timeoutMs: 15000);
        if (commit.ExitCode != 0)
        {
            string err = FirstLine(commit.StdErr, FirstLine(commit.StdOut, "git commit failed"));
            if (err.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
                return null;
            return err;
        }
        return null;
    }

    private static bool HasCSharpChanges(string repoRoot, string beforeSha, string afterSha)
    {
        if (string.IsNullOrEmpty(beforeSha) || string.IsNullOrEmpty(afterSha) || beforeSha == afterSha)
            return false;
        var diff = RunGit(repoRoot, ["diff", "--name-only", beforeSha, afterSha], timeoutMs: 10000);
        if (diff.ExitCode != 0) return false;
        foreach (string line in diff.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || line.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string ReadBranchName(string repoRoot)
    {
        var res = RunGit(repoRoot, ["symbolic-ref", "--short", "HEAD"], timeoutMs: 5000);
        if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            return res.StdOut.Trim();
        return "(detached HEAD)";
    }

    private static string ReadRev(string repoRoot, string rev)
    {
        var res = RunGit(repoRoot, ["rev-parse", "--verify", rev], timeoutMs: 5000);
        return res.ExitCode == 0 ? res.StdOut.Trim() : "";
    }

    private static bool IsWorkingTreeDirty(string repoRoot)
    {
        var res = RunGit(repoRoot, ["status", "--porcelain", "--untracked-files=normal"], timeoutMs: 5000);
        if (res.ExitCode != 0) return false;
        foreach (string line in res.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (IsProtectedStatusLine(trimmed)) continue;
            return true;
        }
        return false;
    }

    private static List<string> FindStagedProtectedPaths(string repoRoot)
    {
        var staged = RunGit(repoRoot, ["diff", "--cached", "--name-only"], timeoutMs: 5000);
        var hits = new List<string>();
        if (staged.ExitCode != 0) return hits;
        foreach (string line in staged.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IsProtectedPath(line)) hits.Add(line);
        }
        return hits;
    }

    private static List<string> FindIgnoredIncomingCollisions(string repoRoot, string targetRef)
    {
        var ignored = RunGit(repoRoot, ["ls-files", "--others", "--ignored", "--exclude-standard"], timeoutMs: 10000);
        var hits = new List<string>();
        if (ignored.ExitCode != 0 || string.IsNullOrWhiteSpace(ignored.StdOut)) return hits;

        var ignoredSet = new HashSet<string>(
            ignored.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => p.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase);

        var incoming = RunGit(repoRoot, ["diff", "--name-only", "HEAD", targetRef], timeoutMs: 10000);
        if (incoming.ExitCode != 0) return hits;

        foreach (string line in incoming.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string norm = line.Replace('\\', '/');
            if (ignoredSet.Contains(norm)) hits.Add(norm);
        }
        return hits;
    }

    private static bool HasDirtyCSharpChanges(string repoRoot)
    {
        var res = RunGit(repoRoot, ["status", "--porcelain", "--untracked-files=normal"], timeoutMs: 5000);
        if (res.ExitCode != 0) return false;
        foreach (string line in res.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || IsProtectedStatusLine(trimmed)) continue;
            int space = trimmed.IndexOf(' ');
            string path = space >= 0 ? trimmed[(space + 1)..].Trim().Trim('"') : trimmed;
            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsProtectedStatusLine(string line)
    {
        int space = line.IndexOf(' ');
        string path = space >= 0 ? line[(space + 1)..].Trim().Trim('"') : line;
        return IsProtectedPath(path);
    }

    private static bool IsProtectedPath(string path)
    {
        foreach (string protectedPath in ProtectedPaths)
        {
            if (path.Equals(protectedPath, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(protectedPath + "/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(protectedPath + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static (int Ahead, int Behind) ReadDivergence(string repoRoot, string remoteRef)
    {
        var res = RunGit(repoRoot, ["rev-list", "--left-right", "--count", $"HEAD...{remoteRef}"], timeoutMs: 5000);
        if (res.ExitCode != 0) return (0, 0);
        string[] parts = res.StdOut.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && int.TryParse(parts[0], out int ahead) && int.TryParse(parts[1], out int behind))
            return (ahead, behind);
        return (0, 0);
    }

    internal static string ResolveUserSlug(string repoRoot)
    {
        string? envUser = Environment.GetEnvironmentVariable("GARDEN_GITHUB_USER");
        if (!string.IsNullOrWhiteSpace(envUser)) return envUser.Trim();
        var cfg = RunGit(repoRoot, ["config", "user.name"], timeoutMs: 3000);
        if (cfg.ExitCode == 0 && !string.IsNullOrWhiteSpace(cfg.StdOut))
            return cfg.StdOut.Trim();
        return Environment.UserName;
    }

    private static string SanitizeRefPart(string value)
    {
        string clean = Regex.Replace(value.ToLowerInvariant(), @"[^a-z0-9._-]+", "-").Trim('-', '.');
        return string.IsNullOrEmpty(clean) ? "dev" : clean;
    }

    private static string FirstLine(string? text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            return line;
        return fallback;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunGit(string workingDir, IReadOnlyList<string> args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (string arg in args) psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null) return (-1, "", "Failed to start git.");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); }
                catch (Exception killEx) when (killEx is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Trace.WriteLine($"GardenLauncher: git timeout kill skipped: {killEx.Message}");
                }
                return (-1, "", "git command timed out.");
            }
            Task.WaitAll([stdoutTask, stderrTask], TimeSpan.FromSeconds(3));
            return (proc.ExitCode, stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "", stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "");
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
