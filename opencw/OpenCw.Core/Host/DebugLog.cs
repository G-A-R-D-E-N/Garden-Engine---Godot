using System.IO;

namespace OpenCommonwealth.Services;

public static class DebugLog
{
    private static readonly object _lock = new();
    private static string? _path;
    private static bool _tried;
    private const long MaxBytes = 8 * 1024 * 1024;

    private static void Init()
    {
        lock (_lock)
        {
            if (_tried) return;
            _tried = true;

            var candidates = new[]
            {
                System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "OpenCommonwealth", "debug.log"),
                System.IO.Path.Combine(AppContext.BaseDirectory, "OpenCommonwealth.debug.log"),
            };

            foreach (var p in candidates)
            {
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
                    if (File.Exists(p) && new FileInfo(p).Length > MaxBytes)
                    {
                        var bak = p + ".old";
                        File.Delete(bak);
                        File.Move(p, bak);
                    }
                    File.AppendAllText(p,
                        $"{Environment.NewLine}=== session {DateTime.Now:yyyy-MM-dd HH:mm:ss} " +
                        $"pid {Environment.ProcessId} ==={Environment.NewLine}");
                    _path = p;
                    return;
                }
                catch { }
            }
        }
    }

    private static void Write(string level, string category, string message, string? detail = null)
    {
        if (!_tried) Init();
        if (_path == null) return;

        var line = $"[{DateTime.Now:HH:mm:ss.fff}] [t{Environment.CurrentManagedThreadId,-3}] " +
                   $"[{level,-7}] [{category,-8}] {message}" +
                   (string.IsNullOrEmpty(detail) ? "" : $"  | {detail}");

        lock (_lock)
        {
            try { File.AppendAllText(_path, line + Environment.NewLine); } catch { }
        }
    }

    public static void Info(string category, string message, string? detail = null) => Write("INFO", category, message, detail);
    public static void Warn(string category, string message, string? detail = null) => Write("WARN", category, message, detail);
    public static void Exception(string context, Exception ex) => Write("ERROR", "Error", $"{context} threw {ex.GetType().Name}: {ex.Message}", ex.ToString());
}
