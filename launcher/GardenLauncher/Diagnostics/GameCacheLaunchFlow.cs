using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace OpenCommonwealth.Launcher;

internal sealed record GameLaunchContext
{
    public required string Root { get; init; }
    public bool MasterDebug { get; init; }
    public required LogBuffer GameLog { get; init; }
    public required Func<DevLoggerWindow> OpenLogger { get; init; }
    public required GameCacheProgressPanel Progress { get; init; }
    public required Action<string> Log { get; init; }
    public required Action<string> Status { get; init; }
    public required Action<Action> Ui { get; init; }
    public Func<string, string, string, Task<bool>>? ConfirmSync { get; init; }
    public Action<RepoSyncSnapshot>? OnSyncUpdated { get; init; }
    public Func<string, int>? RebuildCSharp { get; init; }
}

internal sealed record RadicleLaunchPrepOptions
{
    public Func<string, RadicleAbiCheckResult>? CheckRadicle { get; init; }
    public Func<string, Action<string>, bool>? BuildRadicle { get; init; }
    public Func<string, Action<string>, int>? RebuildInterop { get; init; }
}

internal sealed record RadicleLaunchPrepResult(
    bool Ready,
    string Message,
    bool RebuiltRadicle,
    bool RebuiltInterop);

internal sealed record HeadlessConversionRequest
{
    public required GameLaunchContext Context { get; init; }
    public required DevLoggerWindow Logger { get; init; }
    public required string Godot { get; init; }
    public required string ProjectDir { get; init; }
    public required string Fallout4Dir { get; init; }
    public required string CacheDir { get; init; }
    public RepoSyncSnapshot? Sync { get; init; }
    public CancellationToken Cancel { get; init; }
}

internal static class GameCacheLaunchFlow
{
    private static int _converting;
    private static int _checkingSync;
    private static int _pendingCSharpRebuild;
    private static int _preparing;
    private static readonly object ConversionLock = new();
    private static CancellationTokenSource? _activeConversionCts;

    internal static void BindShutdown(Window window)
    {
        window.Closing += (_, _) => LauncherDiagnostics.ShutdownLaunchedGodotProcesses();
        LauncherDiagnostics.EnsureProcessExitHook();
    }

    internal static void CancelActiveConversion()
    {
        lock (ConversionLock)
        {
            if (_activeConversionCts is null) return;
            try { _activeConversionCts.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                Trace.WriteLine($"[GardenLauncher] Conversion cancellation raced disposal: {ex.Message}");
            }
        }
    }

    internal static StackPanel BuildToolRow(CheckBox debugToggle, (string Label, Action OnClick)[] actions)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (label, onClick) in actions) row.Children.Add(MakeToolButton(label, onClick));
        row.Children.Add(debugToggle);
        return row;
    }

    private static Button MakeToolButton(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Height = 28,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(6),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#141820")),
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#CBD5E1")),
            BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#222732")),
            BorderThickness = new Thickness(1),
            FontSize = 11.5,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    internal static async Task PickGameCacheAsync(Window owner, Action<string> log, Action<string> status)
    {
        try
        {
            var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select GameCache Folder", AllowMultiple = false });
            if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { Length: > 0 } chosen) return;
            string normalized = GameCacheIntegrity.NormalizeCacheDir(chosen);
            string? err = LauncherSettings.SetGameCachePath(normalized);
            if (err is not null) { log("[!] Could not save GameCache path: " + err); status("Could not save GameCache path."); return; }
            log($"GameCache folder set to: {normalized}");
            status($"GameCache: {normalized}");
        }
        catch (Exception ex) { log("[X] Could not pick GameCache folder: " + ex.Message); }
    }

    internal static void PlayGameDirectly(GameLaunchContext ctx)
    {
        if (Volatile.Read(ref _converting) != 0)
        {
            ctx.Status("GameCache conversion is already running…");
            return;
        }
        if (Volatile.Read(ref _preparing) != 0)
        {
            ctx.Status("Updating Radicle before launch…");
            return;
        }
        if (Interlocked.CompareExchange(ref _checkingSync, 1, 0) != 0)
        {
            ctx.Status("Checking repository sync status…");
            return;
        }
        _ = PlayWithSyncGateAsync(ctx);
    }

    private static async Task PlayWithSyncGateAsync(GameLaunchContext ctx)
    {
        try
        {
            var (allowed, snapshot) = await RunPreLaunchSyncGateAsync(ctx);
            if (!allowed) return;
            ProceedToGameCacheAndLaunch(ctx, snapshot);
        }
        catch (Exception ex)
        {
            ctx.Log("[X] Pre-launch check failed: " + ex.Message);
            ctx.Status("Pre-launch check failed.");
        }
        finally
        {
            Interlocked.Exchange(ref _checkingSync, 0);
        }
    }

    private static async Task<(bool Allowed, RepoSyncSnapshot? Snapshot)> RunPreLaunchSyncGateAsync(GameLaunchContext ctx)
    {
        ctx.Status("Checking git sync with origin/main…");
        string repoPath = string.IsNullOrWhiteSpace(ctx.Root) ? AppContext.BaseDirectory : ctx.Root;
        var snapshot = await Task.Run(() => RepoSyncGate.Inspect(repoPath, fetchRemote: true));
        ctx.OnSyncUpdated?.Invoke(snapshot);

        var decision = RepoSyncGate.Evaluate(snapshot);
        if (decision.Outcome == SyncGateOutcome.AllowOffline)
            ctx.Log($"[!] {decision.Headline}: {decision.Detail}");

        if (!decision.CanPlay)
        {
            string actionLabel = decision.PrimaryActionLabel ?? "Sync & Play";
            string prompt = $"{decision.Headline}\n\n{decision.Detail}";
            bool confirmed = ctx.ConfirmSync is not null && await ctx.ConfirmSync(prompt, "Sync Required Before Play", actionLabel);
            if (!confirmed)
            {
                ctx.Log($"[!] Launch blocked until synced: {decision.Headline}");
                ctx.Status("Sync with origin/main required before play.");
                return (false, snapshot);
            }

            ctx.Status("Syncing safely with origin/main…");
            var result = await Task.Run(() => RepoSyncGate.SyncSafe(repoPath));
            ctx.OnSyncUpdated?.Invoke(result.After);
            SyncHeartbeat.SendFireAndForget(repoPath, result.After, "sync");

            if (!result.Success)
            {
                ctx.Log("[X] " + result.Message);
                ctx.Status("Sync failed — local work preserved.");
                return (false, result.After);
            }

            ctx.Log("[OK] " + result.Message);
            snapshot = result.After;
            if (result.CSharpChanged)
                Interlocked.Exchange(ref _pendingCSharpRebuild, 1);

            var recheck = RepoSyncGate.Evaluate(snapshot);
            if (!recheck.CanPlay)
            {
                ctx.Log($"[X] Still out of sync after sync attempt: {recheck.Headline}");
                ctx.Status("Still out of sync.");
                return (false, snapshot);
            }
        }

        if (ctx.RebuildCSharp is not null
            && CSharpBuildFreshness.HasRadicleProps(ctx.Root)
            && (Volatile.Read(ref _pendingCSharpRebuild) != 0 || await Task.Run(() => CSharpBuildFreshness.IsStale(ctx.Root))))
        {
            ctx.Status("C# sources are newer than the built game — rebuilding…");
            int buildCode = await Task.Run(() => ctx.RebuildCSharp(ctx.Root));
            if (buildCode != 0)
            {
                ctx.Log($"[X] C# rebuild failed (exit {buildCode}). Fix build errors before playing.");
                ctx.Status("C# rebuild failed — retry after fixing.");
                return (false, snapshot);
            }
            MarkCSharpBuilt(ctx.Root);
        }

        SyncHeartbeat.SendFireAndForget(repoPath, snapshot, "play");
        return (true, snapshot);
    }

    private static void ProceedToGameCacheAndLaunch(GameLaunchContext ctx, RepoSyncSnapshot? sync)
    {
        string? godot = EngineLocator.FindEngine(ctx.Root, out _);
        if (godot is null) { ctx.Log("[!] Godot engine not found."); ctx.Status("Godot engine not found."); return; }
        string projectDir = LauncherChecks.NormalizeProjectPath(
            File.Exists(Path.Combine(ctx.Root, "project.godot")) ? ctx.Root : Path.Combine(ctx.Root, "opencw"));
        if (!File.Exists(Path.Combine(projectDir, "project.godot"))) { ctx.Log("[!] opencw/project.godot not found."); return; }

        RadicleAbiCheckResult abiCheck = RadicleRuntimeCheck.Check(projectDir);
        if (abiCheck.Status != RadicleAbiStatus.Ok)
        {
            _ = PrepareRadicleThenContinueAsync(ctx, godot, projectDir, abiCheck, sync);
            return;
        }

        ContinueAfterAbiGate(ctx, godot, projectDir, sync);
    }

    private static void ContinueAfterAbiGate(GameLaunchContext ctx, string godot, string projectDir, RepoSyncSnapshot? sync)
    {
        string cacheDir = GameCacheIntegrity.NormalizeCacheDir(LauncherSettings.GetGameCachePath());
        string? fo4 = Fallout4Locator.FindFallout4();
        var check = GameCacheIntegrity.Check(cacheDir, fo4);
        if (!check.Writable)
        {
            ctx.Log($"[X] GameCache folder is not writable ({cacheDir}): {string.Join("; ", check.Issues)}");
            ctx.Status("GameCache folder is not writable.");
            return;
        }
        if (check.IsReady && ConversionRunGuard.Unfinished(check.CacheDir) is { } unfinished)
            check = check with { IsReady = false, Issues = [unfinished] };
        if (check.IsReady) { LaunchGameProcess(ctx, godot, projectDir, cacheDir, sync); return; }
        _ = ConvertThenLaunchAsync(ctx, godot, projectDir, fo4, check, sync);
    }

    private static void ReportRadicleAbiBlock(GameLaunchContext ctx, string message, DevLoggerWindow? existingLogger = null)
    {
        var logger = existingLogger ?? ctx.OpenLogger();
        ctx.GameLog.Add("[X] " + message, true);
        logger.SetStatus("Launch blocked: Radicle build/ABI check failed.");
        ctx.Log("[X] " + message);
        ctx.Status("Launch blocked: Radicle build/ABI check failed — see output.");
    }

    internal static async Task<RadicleLaunchPrepResult> EnsureRadicleReadyAsync(
        string projectDir,
        RadicleAbiCheckResult? initialCheck,
        Action<string> log,
        Action<string> gameLog,
        Action<string> status,
        Action<string>? loggerStatus = null,
        RadicleLaunchPrepOptions? options = null)
    {
        Func<string, RadicleAbiCheckResult> checkRadicle = options?.CheckRadicle ?? RadicleRuntimeCheck.Check;
        Func<string, Action<string>, bool> buildRadicle = options?.BuildRadicle ?? ((dir, l) => RadicleBuilder.Build(dir, l));
        Func<string, Action<string>, int> rebuildInterop = options?.RebuildInterop ?? ((dir, l) =>
            LauncherProcess.Run("dotnet", "build OpenCommonwealth.csproj -c Debug --no-incremental", dir, l));

        void ForwardLine(string line)
        {
            gameLog(line);
            log(line);
        }

        RadicleAbiCheckResult current = initialCheck ?? checkRadicle(projectDir);
        bool rebuiltRadicle = false;
        bool rebuiltInterop = false;

        if (current.Status == RadicleAbiStatus.Ok)
            return new RadicleLaunchPrepResult(true, current.Message, false, false);

        if (current.Status == RadicleAbiStatus.NeedsRadicleRebuild)
        {
            if (current.IsEnvOverride)
                return new RadicleLaunchPrepResult(false, current.Message, false, false);

            string notice = $"Radicle needs build/update ({current.Message}) — building Radicle (native C++) before launch…";
            gameLog("=== " + notice + " ===");
            log("[!] " + notice);
            loggerStatus?.Invoke("Building Radicle (native C++) before launch…");
            status("Building Radicle (native C++) before launch…");

            bool built = await Task.Run(() => buildRadicle(projectDir, ForwardLine));
            rebuiltRadicle = true;
            if (!built)
            {
                return new RadicleLaunchPrepResult(
                    false,
                    $"Automatic Radicle build failed while resolving: {current.Message}",
                    rebuiltRadicle,
                    rebuiltInterop);
            }

            current = checkRadicle(projectDir);
            if (current.Status == RadicleAbiStatus.Ok)
                return new RadicleLaunchPrepResult(true, current.Message, rebuiltRadicle, rebuiltInterop);

            if (current.Status == RadicleAbiStatus.NeedsRadicleRebuild)
            {
                return new RadicleLaunchPrepResult(
                    false,
                    $"Radicle is still not ready after rebuilding native library: {current.Message}",
                    rebuiltRadicle,
                    rebuiltInterop);
            }
        }

        if (current.Status == RadicleAbiStatus.CanAutoRebuild)
        {
            string notice = $"Radicle bindings/staged library need refresh ({current.Message}) — rebuilding OpenCommonwealth.csproj cleanly against Radicle.props…";
            gameLog("=== " + notice + " ===");
            log("[!] " + notice);
            loggerStatus?.Invoke("Rebuilding OpenCommonwealth.csproj against Radicle.props…");
            status("Rebuilding C# interop against Radicle.props…");

            int exitCode = await Task.Run(() => rebuildInterop(projectDir, ForwardLine));
            rebuiltInterop = true;
            if (exitCode != 0)
            {
                return new RadicleLaunchPrepResult(
                    false,
                    $"Automatic rebuild of OpenCommonwealth.csproj failed (exit {exitCode}) while resolving: {current.Message}",
                    rebuiltRadicle,
                    rebuiltInterop);
            }

            RadicleAbiCheckResult recheck = checkRadicle(projectDir);
            if (recheck.Status != RadicleAbiStatus.Ok)
            {
                return new RadicleLaunchPrepResult(
                    false,
                    $"Radicle ABI is still incompatible after rebuilding OpenCommonwealth.csproj: {recheck.Message}",
                    rebuiltRadicle,
                    rebuiltInterop);
            }

            return new RadicleLaunchPrepResult(true, recheck.Message, rebuiltRadicle, rebuiltInterop);
        }

        return new RadicleLaunchPrepResult(false, current.Message, rebuiltRadicle, rebuiltInterop);
    }

    internal static async Task<int> RebuildCSharpAfterPrepAsync(bool rebuiltInterop, string root, Func<string, int>? rebuild)
    {
        if (rebuiltInterop)
        {
            MarkCSharpBuilt(root);
            return 0;
        }
        if (rebuild is null
            || (Volatile.Read(ref _pendingCSharpRebuild) == 0 && !await Task.Run(() => CSharpBuildFreshness.IsStale(root))))
            return 0;
        int code = await Task.Run(() => rebuild(root));
        if (code == 0) MarkCSharpBuilt(root);
        return code;
    }

    private static void MarkCSharpBuilt(string root)
    {
        Interlocked.Exchange(ref _pendingCSharpRebuild, 0);
        CSharpBuildFreshness.RecordBuilt(root);
    }

    private static async Task PrepareRadicleThenContinueAsync(
        GameLaunchContext ctx,
        string godot,
        string projectDir,
        RadicleAbiCheckResult initialCheck,
        RepoSyncSnapshot? sync)
    {
        if (Interlocked.Exchange(ref _preparing, 1) != 0) return;
        DevLoggerWindow? logger = null;
        try
        {
            logger = ctx.OpenLogger();
            RadicleLaunchPrepResult prep = await EnsureRadicleReadyAsync(
                projectDir,
                initialCheck,
                ctx.Log,
                line => ctx.GameLog.Add(line),
                ctx.Status,
                s => logger.SetStatus(s));

            if (!prep.Ready)
            {
                ReportRadicleAbiBlock(ctx, prep.Message, logger);
                return;
            }

            int buildCode = await RebuildCSharpAfterPrepAsync(prep.RebuiltInterop, ctx.Root, ctx.RebuildCSharp);
            if (buildCode != 0)
            {
                ReportRadicleAbiBlock(ctx, $"C# rebuild failed after Radicle preparation (exit {buildCode}).", logger);
                return;
            }

            ctx.GameLog.Add("=== " + prep.Message + " ===");
            ctx.Log("[OK] " + prep.Message);
            ContinueAfterAbiGate(ctx, godot, projectDir, sync);
        }
        catch (Exception ex)
        {
            ReportRadicleAbiBlock(ctx, $"Could not prepare Radicle before launch: {ex.Message}", logger);
        }
        finally
        {
            Interlocked.Exchange(ref _preparing, 0);
        }
    }

    private static async Task ConvertThenLaunchAsync(GameLaunchContext ctx, string godot, string projectDir, string? fo4, GameCacheCheckResult check, RepoSyncSnapshot? sync)
    {
        if (Interlocked.Exchange(ref _converting, 1) != 0) return;
        var cts = new CancellationTokenSource();
        lock (ConversionLock) _activeConversionCts = cts;
        try
        {
            var logger = ctx.OpenLogger();
            string summary = string.Join("; ", check.Issues);
            ctx.GameLog.Add($"=== GameCache check ({check.CacheDir}): {summary} ===");
            ctx.Log($"[!] GameCache needs conversion ({check.CacheDir}): {summary}");
            if (string.IsNullOrWhiteSpace(fo4))
            {
                const string msg = "Fallout 4 install path is not configured. Use Locate… before playing so conversion can build GameCache.";
                ctx.GameLog.Add("[X] " + msg, true);
                ctx.Log("[X] " + msg);
                ctx.Status("Fallout 4 path required for conversion.");
                return;
            }
            string? expectedRadicle = RadiclePrebuiltDownloader.ReadPinnedCommit(Path.Combine(projectDir, "native", "radicle"));
            bool dataFolderChanged = check.Issues.Any(i => i.Contains("DataFolder does not match", StringComparison.OrdinalIgnoreCase));
            if (!await SpaceAgreedAsync(ctx, () => ConversionRunGuard.CheckDiskSpace(check.CacheDir,
                replacingMeshAndTexturePacks: dataFolderChanged, expectedRadicleCommit: expectedRadicle)))
            {
                ctx.Status("Conversion not started: not enough free disk space.");
                return;
            }
            await Task.Run(() => ConversionRunGuard.SweepTempPacks(check.CacheDir));
            ctx.Ui(() => ctx.Progress.Begin(check.CacheDir, CancelActiveConversion));
            if (GameCacheIntegrity.ConverterIsOutOfDate(projectDir))
            {
                ReportConversionFailure(ctx, logger, "Your game folder is out of date and cannot build current meshes. Sync it to main, then press Play again");
                return;
            }
            logger.SetStatus("Building GameCache (headless conversion)…");
            ctx.Status("Building GameCache before launch…");
            int exitCode = await Task.Run(() => RunHeadlessConversion(new HeadlessConversionRequest
            {
                Context = ctx,
                Logger = logger,
                Godot = godot,
                ProjectDir = projectDir,
                Fallout4Dir = fo4,
                CacheDir = check.CacheDir,
                Sync = sync,
                Cancel = cts.Token,
            }));
            if (cts.IsCancellationRequested)
            {
                ReportConversionFailure(ctx, logger, "Conversion cancelled", reportable: false);
                return;
            }
            if (exitCode == ConverterBehindExit)
            {
                ReportConversionFailure(ctx, logger, "The game code is newer than the converter next to this launcher. Download the newest launcher release, extract it over this folder, then press Play again", reportable: false);
                return;
            }
            if (exitCode != 0)
            {
                ReportConversionFailure(ctx, logger, exitCode == -1
                    ? "Conversion was stopped from outside the launcher (exit -1); press Play to run it again"
                    : $"Conversion failed (exit {exitCode})");
                return;
            }
            var verified = GameCacheIntegrity.Check(check.CacheDir, fo4);
            if (!verified.IsReady)
            {
                ReportConversionFailure(ctx, logger, $"GameCache still incomplete after conversion: {string.Join("; ", verified.Issues)}");
                return;
            }
            if (RadicleRuntimeCheck.Check(projectDir) is { Status: not RadicleAbiStatus.Ok } radicleNow)
            {
                ReportConversionFailure(ctx, logger, $"Radicle changed while the GameCache was building; press Play again. {radicleNow.Message}", reportable: false);
                return;
            }
            ctx.Ui(() => ctx.Progress.Finish(true, "GameCache verified — launching game…"));
            ctx.GameLog.Add("=== Conversion complete and verified; launching game ===");
            LaunchGameProcess(ctx, godot, projectDir, check.CacheDir, sync);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ReportConversionFailure(ctx, ctx.OpenLogger(), "Conversion cancelled", reportable: false);
        }
        catch (Exception ex)
        {
            ctx.Ui(() => ctx.Progress.Finish(false, ex.Message + "\n" + ReportHelp()));
            ctx.GameLog.Add($"[X] Conversion error: {ex.Message}", true);
            ctx.GameLog.Add(ReportHelp(), true);
            ctx.Log("[X] Conversion error: " + ex.Message);
            ctx.Status("Conversion failed.");
        }
        finally
        {
            lock (ConversionLock)
            {
                if (ReferenceEquals(_activeConversionCts, cts))
                    _activeConversionCts = null;
            }
            cts.Dispose();
            Interlocked.Exchange(ref _converting, 0);
        }
    }

    private static async Task<bool> SpaceAgreedAsync(GameLaunchContext ctx, Func<string?> check)
    {
        if (await Task.Run(check) is not { } lowSpace) return true;
        ctx.GameLog.Add("[!] " + lowSpace, true);
        ctx.Log("[!] " + lowSpace);
        return ctx.ConfirmSync is null || await ctx.ConfirmSync(lowSpace + "\n\nFree some space, or convert anyway.", "Low Disk Space", "Convert anyway");
    }

    private static string ReportHelp() =>
        $"To report this, include the [Sync] line and the logs in {LauncherPaths.LogsDir} and {LauncherPaths.GodotLogsDir}";

    private static void ReportConversionFailure(GameLaunchContext ctx, DevLoggerWindow logger, string message, bool reportable = true)
    {
        ctx.Ui(() => ctx.Progress.Finish(false, reportable ? message + "\n" + ReportHelp() : message));
        ctx.GameLog.Add($"=== {message} ===", true);
        if (reportable) ctx.GameLog.Add(ReportHelp(), true);
        logger.SetStatus(message + ".");
        ctx.Log($"[X] {message} — see Dev Logger.");
        ctx.Status(message + ".");
    }

    private const int ConverterBehindExit = int.MinValue;

    private static int RunHeadlessConversion(HeadlessConversionRequest req)
    {
        var ctx = req.Context;
        LauncherChecks.EnsureConvertedGdIgnore(req.ProjectDir, ctx.Log);
        var psi = GameCacheIntegrity.BuildConvertStartInfo(req.Godot, req.ProjectDir, req.Fallout4Dir, req.CacheDir, req.Sync, cancel: req.Cancel);
        if (req.Cancel.IsCancellationRequested) return -1;
        if (GameCacheIntegrity.BundledConverterIsBehind(psi.FileName, req.ProjectDir)) return ConverterBehindExit;
        using var log = ConversionLog.Open();
        log.Write($"=== converter start ({psi.FileName}), GameCache {req.CacheDir} ===");
        bool ranAllStages = false;
        using var process = new Process { StartInfo = psi };
        void HandleLine(string? line, bool isErr)
        {
            if (line is null) return;
            ctx.GameLog.Add(line, isErr);
            log.Write(line);
            if (ConversionRunGuard.RanAllStages(line)) ranAllStages = true;
            if (GameCacheProgressParser.TryParsePlan(line) is { } plan)
                ctx.Ui(() => ctx.Progress.AddPlannedStage(plan));
            else if (GameCacheProgressParser.TryParseStageDone(line) is { } doneStage)
                ctx.Ui(() => ctx.Progress.MarkStageDone(doneStage));
            else if (GameCacheProgressParser.TryParseProgress(line) is { } update)
                ctx.Ui(() =>
                {
                    ctx.Progress.UpdateProgress(update);
                    string shortStatus = $"Building GameCache ({update.Percent}%): {update.Command}";
                    req.Logger.SetStatus(shortStatus);
                    ctx.Status(shortStatus);
                });
        }
        process.OutputDataReceived += (_, e) => HandleLine(e.Data, false);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data, true);
        ConversionRunGuard.MarkStarted(req.CacheDir);
        if (!process.Start()) return -1;
        LauncherDiagnostics.TrackGodotProcess(process);
        using var reg = req.Cancel.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
                ctx.GameLog.Add($"[!] Converter process termination incomplete during cancel: {ex.Message}", false);
            }
        });
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        log.Write($"=== converter exited {process.ExitCode} (cancel requested: {req.Cancel.IsCancellationRequested}) ===");
        if (process.ExitCode == 0 || ranAllStages)
            ConversionRunGuard.MarkFinished(req.CacheDir);
        return process.ExitCode;
    }

    private static void LaunchGameProcess(GameLaunchContext ctx, string godot, string projectDir, string cacheDir, RepoSyncSnapshot? sync)
    {
        try
        {
            var logger = ctx.OpenLogger();
            ctx.GameLog.Add($"=== Launching {godot} --path \"{projectDir}\" (GameCache: \"{cacheDir}\", Master Debug Mode: {(ctx.MasterDebug ? "ON" : "OFF")}) ===");
            var launched = LauncherChecks.StartGameCaptured(new GameCaptureOptions
            {
                Godot = godot,
                ProjectDir = projectDir,
                OnLine = (line, isErr) => ctx.GameLog.Add(line, isErr),
                OnExit = code =>
                {
                    ctx.GameLog.Add($"=== Game exited with code {code} ===");
                    if (code != 0) ctx.GameLog.Add(ReportHelp(), true);
                    ctx.Ui(() => logger.SetStatus($"Game exited (code {code})."));
                },
                Log = ctx.Log,
                MasterDebug = ctx.MasterDebug,
                GameCacheDir = cacheDir,
                Sync = sync,
            });
            LauncherDiagnostics.TrackGodotProcess(launched);
            logger.SetStatus($"Game running (pid {launched.Id}).");
            ctx.Log($"Launched game with {godot} (GameCache: {cacheDir}) - output is in the Dev Logger.");
            ctx.Status("Game launched.");
        }
        catch (Exception ex) { ctx.Log("[X] Could not launch game: " + ex.Message); }
    }
}
