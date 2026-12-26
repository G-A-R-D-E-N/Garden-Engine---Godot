using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record ChildGuardOptions(int ParentPid, long MaxMemoryMb, int Threads = 0);

public static class ChildExit
{
    public const int ParentGone = 2;
    public const int CeilingHit = 3;
    public const int ChunkDone = 4;
    public const int PartialFailure = 5;
}

public static class ChildGuard
{
    public static ChildGuardOptions Parse(string[] args)
    {
        int parent = -1;
        long max = 0;
        int threads = 0;
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--parent-pid" && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)) parent = p;
            else if (args[i] == "--max-memory-mb" && long.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m > 0) max = m;
            else if (args[i] == "--threads" && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t > 0) threads = t;
        }
        return new ChildGuardOptions(parent, max, threads);
    }

    public static void Start(string[] args, string? ceilingEnv = null)
    {
        var o = Parse(args);
        long max = o.MaxMemoryMb;
        if (max <= 0 && ceilingEnv != null && long.TryParse(Environment.GetEnvironmentVariable(ceilingEnv), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fromEnv))
            max = fromEnv;
        if (o.ParentPid > 0) WatchParent(o.ParentPid);
        if (max > 0) WatchMemory(max);
    }

    public static bool NearCeiling(long workingSetMb, long ceilingMb, double fraction = 0.8) => ceilingMb > 0 && workingSetMb >= ceilingMb * fraction;

    public static long WorkingSetMb()
    {
        long bytes = Environment.WorkingSet;
        if (TryReadWindowsPrivateMemoryBytes(out long privateBytes)) bytes = Math.Max(bytes, privateBytes);
        return bytes / (1024 * 1024);
    }

    public static bool TryReadWindowsPrivateMemoryBytes(out long bytes)
    {
        if (OperatingSystem.IsWindows())
        {
            uint size = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>();
            if (K32GetProcessMemoryInfo(GetCurrentProcess(), out var counters, size))
            {
                bytes = (long)counters.PrivateUsage;
                return true;
            }
        }
        bytes = 0;
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx
    {
        public uint Cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(nint process, out ProcessMemoryCountersEx counters, uint size);

    private static void WatchParent(int pid)
    {
        Process parent;
        try { parent = Process.GetProcessById(pid); }
        catch (Exception ex)
        {
            Trace.TraceInformation($"Parent process {pid} lookup ended: {ex.Message}");
            Environment.Exit(ChildExit.ParentGone);
            return;
        }
        new Thread(() =>
        {
            try { parent.WaitForExit(); }
            catch (Exception ex)
            {
                Trace.TraceInformation($"Parent process {pid} wait ended: {ex.Message}");
            }
            Console.Error.WriteLine("Parent exited; stopping.");
            Environment.Exit(ChildExit.ParentGone);
        }) { IsBackground = true, Name = "parent-watchdog" }.Start();
    }

    public static void ReleaseMemory() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    private static void WatchMemory(long ceilingMb)
    {
        new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(500);
                if (WorkingSetMb() <= ceilingMb) continue;
                ReleaseMemory();
                var mb = WorkingSetMb();
                if (mb > ceilingMb)
                {
                    Console.Error.WriteLine($"Memory ceiling hit: {mb:N0} MB over {ceilingMb:N0} MB; stopping (progress is kept).");
                    Environment.Exit(ChildExit.CeilingHit);
                }
            }
        }) { IsBackground = true, Name = "memory-watchdog" }.Start();
    }
}

public static class ProcessTree
{
    public static long WorkingSetMb(Process root)
    {
        long total = 0;
        var ids = Descendants(root.Id, ParentMap());
        ids.Add(root.Id);
        foreach (var id in ids)
        {
            try { using var p = Process.GetProcessById(id); total += OperatingSystem.IsWindows() ? Math.Max(p.WorkingSet64, p.PrivateMemorySize64) : p.WorkingSet64; }
            catch (Exception ex)
            {
                Trace.TraceInformation($"Process {id} exited before memory sample: {ex.Message}");
            }
        }
        return total / (1024 * 1024);
    }

    public static HashSet<int> Descendants(int rootPid, IReadOnlyDictionary<int, int> parentOf)
    {
        var found = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var (pid, parent) in parentOf)
                if (parent == cur && pid != rootPid && found.Add(pid)) queue.Enqueue(pid);
        }
        return found;
    }

    private static Dictionary<int, int> ParentMap()
    {
        var map = new Dictionary<int, int>();
        if (OperatingSystem.IsLinux()) return LinuxParentMap(map);
        if (!OperatingSystem.IsWindows()) return map;
        var snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) map[(int)e.ProcessId] = (int)e.ParentProcessId;
        }
        finally { CloseHandle(snap); }
        return map;
    }

    private static Dictionary<int, int> LinuxParentMap(Dictionary<int, int> map)
    {
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) continue;
            try
            {
                var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                if (fields.Length > 1 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out int ppid)) map[pid] = ppid;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceInformation($"Process {pid} exited before its parent was read: {ex.Message}"); }
        }
        return map;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snap, ref ProcessEntry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snap, ref ProcessEntry e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
