using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OpenCommonwealth.Launcher;

internal static class LauncherProcess
{
    private static readonly ConcurrentDictionary<int, Process> ActiveChildren = new();
    private static readonly object JobLock = new();
    private static nint _windowsJobHandle;
    private static bool _windowsJobInitialized;

    internal static void TrackChildProcess(Process process)
    {
        if (process is null) return;
        try
        {
            if (OperatingSystem.IsWindows())
                AssignToWindowsJob(process);
            ActiveChildren[process.Id] = process;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.WriteLine("GardenLauncher: couldn't track child process: " + ex.Message);
        }
    }

    internal static void UntrackChildProcess(Process process)
    {
        if (process is null) return;
        try
        {
            ActiveChildren.TryRemove(process.Id, out _);
        }
        catch (InvalidOperationException ex)
        {
            Trace.WriteLine("GardenLauncher: couldn't untrack child process: " + ex.Message);
        }
    }

    internal static int KillAllChildProcesses()
    {
        int killed = 0;
        foreach (KeyValuePair<int, Process> entry in ActiveChildren.ToArray())
        {
            ActiveChildren.TryRemove(entry.Key, out _);
            Process p = entry.Value;
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    killed++;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
            {
                Trace.WriteLine("GardenLauncher: couldn't kill child process: " + ex.Message);
            }
        }
        return killed;
    }

    private static void AssignToWindowsJob(Process process)
    {
        nint job = EnsureWindowsJob();
        if (job == 0) return;
        try
        {
            _ = AssignProcessToJobObject(job, process.Handle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Trace.WriteLine("GardenLauncher: couldn't assign process to Windows job: " + ex.Message);
        }
    }

    private static nint EnsureWindowsJob()
    {
        if (_windowsJobInitialized) return _windowsJobHandle;
        lock (JobLock)
        {
            if (_windowsJobInitialized) return _windowsJobHandle;
            _windowsJobInitialized = true;
            nint job = CreateJobObjectW(0, null);
            if (job == 0) return 0;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
                },
            };
            int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            nint ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
                {
                    CloseHandle(job);
                    return 0;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }

            _windowsJobHandle = job;
            return job;
        }
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(nint hJob, int infoClass, nint lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint hJob, nint hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);
    [UnsupportedOSPlatform("windows")]
    public static void MakeExecutable(string path)
    {
        try
        {
            File.SetUnixFileMode(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("GardenLauncher: couldn't set executable permissions on " + path + ": " + ex.Message);
        }
    }

    public static string? VsCmake()
    {
        string? vswhere = FirstExisting(Environment.GetEnvironmentVariable("ProgramFiles(x86)") + @"\Microsoft Visual Studio\Installer\vswhere.exe");
        if (vswhere is null) return null;
        string? found = Capture(vswhere, "-latest -find Common7\\IDE\\CommonExtensions\\Microsoft\\CMake\\CMake\\bin\\cmake.exe")?.Split('\n').FirstOrDefault()?.Trim();
        return !string.IsNullOrEmpty(found) && File.Exists(found) ? found : null;
    }

    public static void OpenUrl(string url) => TryOpenUrl(url, out _);

    public static bool TryOpenUrl(string url, out string? error)
    {
        error = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "Invalid URL.";
            return false;
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static string? FindOnPath(string exe)
    {
        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar)) return null;
        string name = OperatingSystem.IsWindows() && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe + ".exe" : exe;
        foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Trace.WriteLine("GardenLauncher: couldn't probe PATH entry " + dir + ": " + ex.Message);
            }
        }
        return null;
    }

    public static string? FirstExisting(params string?[] paths)
    {
        foreach (string? p in paths) if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        return null;
    }

    public static bool Extract(string zip, string dest)
    {
        try { ZipFile.ExtractToDirectory(zip, dest, overwriteFiles: true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    public static void Save(string file, string content)
    {
        try { File.WriteAllText(file, content + Environment.NewLine); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't save " + file + ": " + ex.Message); }
    }

    public static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("GardenLauncher: couldn't delete " + file + ": " + ex.Message);
        }
    }

    public static string? ReadFirstLine(string file)
    {
        try { return File.Exists(file) ? File.ReadAllLines(file).FirstOrDefault()?.Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static int Run(string file, string args, string workingDirectory, Action<string> log)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.EnvironmentVariables["MSBUILDDISABLENODEREUSE"] = "1";
            using var p = Process.Start(psi);
            if (p is null) return -1;
            TrackChildProcess(p);
            try
            {
                p.OutputDataReceived += (_, e) => { if (e.Data is not null) log("    " + e.Data); };
                p.ErrorDataReceived += (_, e) => { if (e.Data is not null) log("    " + e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode;
            }
            finally
            {
                UntrackChildProcess(p);
            }
        }
        catch (Exception ex) { log("[X] Couldn't run " + file + ": " + ex.Message); return -1; }
    }

    public static string? Capture(string file, string args, string? cwd = null, int timeoutSeconds = 30)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                WorkingDirectory = cwd ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            TrackChildProcess(p);
            try
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(TimeSpan.FromSeconds(timeoutSeconds)))
                {
                    try { p.Kill(entireProcessTree: true); }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                        Trace.WriteLine("GardenLauncher: couldn't kill timed-out process " + file + ": " + ex.Message);
                    }
                    return null;
                }
                Task.WaitAll(new Task[] { stdout, stderr }, TimeSpan.FromSeconds(5));
                return p.ExitCode == 0 ? stdout.Result : null;
            }
            finally
            {
                UntrackChildProcess(p);
            }
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or AggregateException)
        {
            return null;
        }
    }

    internal static bool HasNet10Runtime(string rootDir)
    {
        if (string.IsNullOrWhiteSpace(rootDir)) return false;
        string shared = Path.Combine(rootDir, "shared", "Microsoft.NETCore.App");
        if (!Directory.Exists(shared)) return false;
        try
        {
            return Directory.EnumerateDirectories(shared, "10.*").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("GardenLauncher: couldn't inspect .NET runtimes under " + shared + ": " + ex.Message);
            return false;
        }
    }

    internal static void GiveGodotDotnet(ProcessStartInfo psi, Action<string>? log = null)
    {
        Action<string> emit = log ?? (msg => Trace.WriteLine("GardenLauncher: " + msg));
        string exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        string? inherited = psi.Environment.TryGetValue("DOTNET_ROOT", out string? envRoot) ? envRoot?.Trim() : null;
        if (!string.IsNullOrWhiteSpace(inherited) && File.Exists(Path.Combine(inherited, exeName)))
        {
            EnsureDirOnPath(psi, inherited);
            emit($"Using inherited .NET from {inherited}");
            return;
        }

        string? dir = PickDotnetRootDir(exeName);
        if (dir is null) { emit("[!] dotnet not found - the editor will report \"Unable to load .NET runtime\"."); return; }

        psi.Environment["DOTNET_ROOT"] = dir;
        EnsureDirOnPath(psi, dir);
        emit($"Using .NET from {dir}");
    }

    static string? PickDotnetRootDir(string exeName)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string?[] candidates =
        [
            FindOnPath("dotnet"),
            Path.Combine(home, ".dotnet", exeName),
            Path.Combine(home, ".local", "bin", "dotnet"),
            "/usr/local/bin/dotnet",
            "/usr/bin/dotnet",
            OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe") : null,
        ];
        string? fallback = null;
        foreach (string? exe in candidates)
        {
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) continue;
            string dir = ResolveDotnetDir(exe);
            if (HasNet10Runtime(dir)) return dir;
            fallback ??= dir;
        }
        return fallback;
    }

    static string ResolveDotnetDir(string exe)
    {
        string dir = Path.GetDirectoryName(exe)!;
        try
        {
            var target = new FileInfo(exe).ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null) dir = Path.GetDirectoryName(target.FullName) ?? dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("GardenLauncher: couldn't resolve dotnet symlink " + exe + ": " + ex.Message);
        }
        return dir;
    }

    static void EnsureDirOnPath(ProcessStartInfo psi, string dir)
    {
        string path = psi.Environment.TryGetValue("PATH", out string? existing) && existing is not null
            ? existing
            : Environment.GetEnvironmentVariable("PATH") ?? "";
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!path.Split(Path.PathSeparator).Contains(dir, comparer))
            psi.Environment["PATH"] = dir + Path.PathSeparator + path;
    }

    internal static void WriteVsCodeSettings(string root, string godot)
    {
        try
        {
            string settings = Path.Combine(root, ".vscode", "settings.json");
            if (File.Exists(settings)) return;
            Directory.CreateDirectory(Path.Combine(root, ".vscode"));
            File.WriteAllText(settings,
                "{\n    \"godotTools.editorPath.godot4\": \"" + godot.Replace("\\", "/") + "\"\n}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine("GardenLauncher: couldn't write the editor settings: " + ex.Message); }
    }
}
