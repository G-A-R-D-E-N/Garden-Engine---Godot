using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Launcher;

internal sealed record GameCaptureOptions
{
    public required string Godot { get; init; }
    public required string ProjectDir { get; init; }
    public required Action<string, bool> OnLine { get; init; }
    public Action<int>? OnExit { get; init; }
    public Action<string>? Log { get; init; }
    public bool? MasterDebug { get; init; }
    public string? GameCacheDir { get; init; }
    public RepoSyncSnapshot? Sync { get; init; }
    public string? SessionDir { get; init; }
}

internal static class LauncherChecks
{
    internal static bool SdkMatches(string? have, string? want) =>
        !string.IsNullOrEmpty(have) && !string.IsNullOrEmpty(want) && have == want;

    internal static readonly string[] ConvertedDirectoryNames =
    [
        "Converted",
        "converted",
        Path.Combine("assets", "converted"),
        Path.Combine("assets", "Converted"),
        "cache",
        "user_screenshots",
    ];

    internal static int EnsureConvertedGdIgnore(string projectDir, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir)) return 0;
        string targetRoot = File.Exists(Path.Combine(projectDir, "project.godot"))
            ? projectDir
            : File.Exists(Path.Combine(projectDir, "opencw", "project.godot"))
                ? Path.Combine(projectDir, "opencw")
                : projectDir;
        int created = 0;
        foreach (string relative in ConvertedDirectoryNames)
        {
            string dir = Path.Combine(targetRoot, relative);
            if (!Directory.Exists(dir)) continue;
            string marker = Path.Combine(dir, ".gdignore");
            if (File.Exists(marker)) continue;
            try
            {
                using var _ = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                created++;
                log?.Invoke($"Created {marker} so Godot skips scanning converted assets.");
            }
            catch (IOException) when (File.Exists(marker)) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"[!] Could not create {marker}: {ex.Message}");
            }
        }
        return created;
    }

    internal static void StartEditor(ProcessStartInfo info, string? projectDir = null, Action<string>? log = null)
    {
        if (projectDir is not null) EnsureConvertedGdIgnore(projectDir, log);
        if (projectDir is not null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RADICLE_NATIVE_PATH"))
            && RadicleRuntimeCheck.Check(projectDir) is { Status: not RadicleAbiStatus.Ok } overrideCheck)
            throw new InvalidOperationException(overrideCheck.Message);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("The editor process did not start.");
        LauncherDiagnostics.TrackGodotProcess(process);
        using var timeout = new CancellationTokenSource(3000);
        try { process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (!process.HasExited) { return; }
        if (process.HasExited && process.ExitCode != 0)
            throw new InvalidOperationException($"The editor exited immediately with code {process.ExitCode}.");
    }

    internal static string NormalizeProjectPath(string projectDir) =>
        Path.TrimEndingDirectorySeparator(projectDir).TrimEnd('\\', '/');

    internal static void ApplyMasterDebugEnvironment(ProcessStartInfo psi, bool masterDebug)
    {
        string value = masterDebug ? "1" : "0";
        psi.Environment["GARDEN_DEBUG"] = value;
        psi.Environment["GARDEN_DIAGNOSTICS"] = value;
        psi.Environment["GARDEN_DIAG"] = value;
    }

    internal static ProcessStartInfo BuildGameStartInfo(
        string godot,
        string projectDir,
        bool captureOutput,
        bool? masterDebug = null,
        string? gameCacheDir = null,
        RepoSyncSnapshot? sync = null,
        string? sessionDir = null)
    {
        var psi = new ProcessStartInfo(godot) { WorkingDirectory = Path.GetDirectoryName(godot) ?? "", UseShellExecute = false };
        LauncherProcess.GiveGodotDotnet(psi);
        LauncherPaths.ApplyGodotUserEnvironment(psi);
        if (!string.IsNullOrWhiteSpace(gameCacheDir)) GameCacheIntegrity.ApplyGameCacheEnvironment(psi, gameCacheDir);
        LauncherSession.CreateAndApply(psi, sync, sessionDir);
        psi.ArgumentList.Add("--path");
        psi.ArgumentList.Add(NormalizeProjectPath(projectDir));
        if (masterDebug.HasValue) ApplyMasterDebugEnvironment(psi, masterDebug.Value);
        if (captureOutput)
        {
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = System.Text.Encoding.UTF8;
            psi.StandardErrorEncoding = System.Text.Encoding.UTF8;
        }
        return psi;
    }

    internal static Process StartGameCaptured(
        string godot,
        string projectDir,
        Action<string, bool> onLine,
        Action<int>? onExit = null,
        Action<string>? log = null,
        bool? masterDebug = null,
        string? gameCacheDir = null) =>
        StartGameCaptured(new GameCaptureOptions
        {
            Godot = godot,
            ProjectDir = projectDir,
            OnLine = onLine,
            OnExit = onExit,
            Log = log,
            MasterDebug = masterDebug,
            GameCacheDir = gameCacheDir,
        });

    internal static Process StartGameCaptured(GameCaptureOptions options)
    {
        string normalized = NormalizeProjectPath(options.ProjectDir);
        EnsureConvertedGdIgnore(normalized, options.Log);
        var psi = BuildGameStartInfo(
            options.Godot,
            normalized,
            captureOutput: true,
            masterDebug: options.MasterDebug,
            gameCacheDir: options.GameCacheDir,
            sync: options.Sync,
            sessionDir: options.SessionDir);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) options.OnLine(e.Data, false); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) options.OnLine(e.Data, true); };
        process.Exited += (_, _) =>
        {
            int code = -1;
            try { process.WaitForExit(); code = process.ExitCode; } catch (InvalidOperationException ex) { options.Log?.Invoke($"[!] Game exit status unavailable: {ex.Message}"); }
            options.OnExit?.Invoke(code);
        };
        if (!process.Start()) throw new InvalidOperationException("The game process did not start.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiVersion();

    internal static uint? PinnedAbi(string pin) =>
        Regex.Match(pin, @"AbiVersion\s*=\s*(\d+)") is { Success: true } m && uint.TryParse(m.Groups[1].Value, out uint v) ? v : null;

    internal static bool AbiMatches(uint? got, uint? expected) => got.HasValue && expected.HasValue && got == expected;

    internal static bool ValidRadicle(string root, string radicle, Action<string>? log = null)
    {
        bool Reject(string why) { log?.Invoke("[X] Prebuilt Radicle rejected: " + why); return false; }
        try
        {
            uint? expected = PinnedAbi(File.ReadAllText(Path.Combine(root, "OpenCw.Papyrus", "RadiclePin.cs")));
            string bin = Path.Combine(radicle, "bin");
            string library = Path.Combine(bin, OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so");
            if (expected is null) return Reject("RadiclePin.cs has no readable AbiVersion.");
            if (!File.Exists(Path.Combine(bin, "Radicle.props"))) return Reject("Radicle.props is missing.");
            if (!File.Exists(library)) return Reject(library + " is missing.");
            if (!NativeLibrary.TryLoad(library, out IntPtr handle)) return Reject(library + " cannot be loaded.");
            try
            {
                if (!NativeLibrary.TryGetExport(handle, "radicle_abi_version", out IntPtr export)) return Reject("the library has no radicle_abi_version export.");
                uint got = Marshal.GetDelegateForFunctionPointer<AbiVersion>(export)();
                return AbiMatches(got, expected) || Reject($"library ABI {got} does not match the pinned {expected}.");
            }
            finally { NativeLibrary.Free(handle); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or BadImageFormatException or DllNotFoundException or EntryPointNotFoundException) { return Reject(ex.Message); }
    }
}
