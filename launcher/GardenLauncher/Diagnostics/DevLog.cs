using System.Text;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Launcher;

internal enum LogSeverity { Info, Debug, Warning, Error }

[Flags]
internal enum LogCategory
{
    None = 0,
    Papyrus = 1,
    Scene = 2,
    Renderer = 4,
    Audio = 8,
    Streaming = 16,
    Npc = 32,
}

internal enum LogFilter { All, Errors, Warnings, Papyrus, Scene, Renderer, Audio, Streaming, Npc }

internal sealed record LogEntry(long Id, DateTime Time, string Text, LogSeverity Severity, LogCategory Categories, bool FromStderr);

internal static class LogClassifier
{
    static readonly string[] ShaderTokens = ["OpVector", "OpType", "OpExt", "SPIR-V", "SPIRV", "glslang", "shader compil", "Shader compil"];
    static readonly string[] DebugPrefixes = ["RAYSCENE", "RAY_HW", "LIGHTING", "AA mode", "Ray scene", "live clouds", "HAZE", "DIRECT", "Vulkan", "Godot Engine"];
    static readonly string[] RendererTokens = ["TLAS", "BLAS", "RAYSCENE", "RAY_HW", "Ray scene", "Vulkan", "LIGHTING", "OpVector", "OpType", "SPIR", "glslang", "live clouds", "HAZE"];
    static readonly string[] StreamingTokens = ["WorldspaceStreamer", "[Stream", "Streaming", "HLOD", "[Cell", "cell load"];
    static readonly string[] AudioTokens = ["[Audio", "Sound.", "FMOD", "[Music"];
    static readonly string[] NpcTokens = ["[NpcSpawn", "[Package", "[NPC", "[Npc"];

    internal static bool IsContinuation(string line)
    {
        if (line.Length == 0 || !char.IsWhiteSpace(line[0])) return false;
        string t = line.TrimStart();
        if (t.StartsWith("at:", StringComparison.Ordinal)) return true;
        int close = t.IndexOf(']');
        return t.Length > 2 && t[0] == '[' && close > 1 && t.AsSpan(1, close - 1).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    public static (LogSeverity Severity, LogCategory Categories) Classify(string line, LogEntry? previous)
    {
        if (previous is not null && IsContinuation(line)) return (previous.Severity, previous.Categories);
        return (ClassifySeverity(line), ClassifyCategories(line));
    }

    static bool Has(string line, string[] tokens)
    {
        foreach (string t in tokens) if (line.Contains(t, StringComparison.Ordinal)) return true;
        return false;
    }

    static bool StartsWithAny(string line, string[] prefixes)
    {
        foreach (string p in prefixes) if (line.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    static readonly Regex WarningTokenPattern = new(
        @"\bwarning\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex WarningMarkerPattern = new(
        @"(?:\[warn(?:ing)?\]|\bwarn(?:ing)?\s*:)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex ZeroWarningSummaryPattern = new(
        @"(?:\b0\s+warnings?(?:\(s\))?(?:\b|$)|\bwarnings(?:\(s\))?\s*:?\s*0(?:\s*[,;.)]|\s*$)|\bwarning\(s\)\s*:?\s*0(?:\s*[,;.)]|\s*$))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static LogSeverity ClassifySeverity(string line)
    {
        string s = line.TrimStart();
        if (s.StartsWith("ERROR:", StringComparison.Ordinal) || s.StartsWith("SCRIPT ERROR:", StringComparison.Ordinal) ||
            s.StartsWith("USER ERROR:", StringComparison.Ordinal) || s.StartsWith("[X]", StringComparison.Ordinal) ||
            s.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase) || s.Contains("FATAL", StringComparison.Ordinal) ||
            s.Contains("Exception:", StringComparison.Ordinal))
            return LogSeverity.Error;
        if (IsWarningLine(s))
            return LogSeverity.Warning;
        if (Has(s, ShaderTokens) || StartsWithAny(s, DebugPrefixes)) return LogSeverity.Debug;
        return LogSeverity.Info;
    }

    static bool IsWarningLine(string s)
    {
        if (s.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("USER WARNING:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("SCRIPT WARNING:", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("[!]", StringComparison.Ordinal))
            return true;
        if (s.StartsWith("[Papyrus]", StringComparison.Ordinal) &&
            (s.Contains("is not bound", StringComparison.Ordinal) ||
             s.Contains("refused", StringComparison.Ordinal) ||
             s.Contains("not supported", StringComparison.Ordinal)))
            return true;
        return WarningMarkerPattern.IsMatch(s) || (!ZeroWarningSummaryPattern.IsMatch(s) && WarningTokenPattern.IsMatch(s));
    }

    internal static LogCategory ClassifyCategories(string line)
    {
        var c = LogCategory.None;
        if (line.Contains("Papyrus", StringComparison.Ordinal)) c |= LogCategory.Papyrus;
        if (line.Contains("[Scene", StringComparison.Ordinal)) c |= LogCategory.Scene;
        if (Has(line, RendererTokens)) c |= LogCategory.Renderer;
        if (Has(line, AudioTokens)) c |= LogCategory.Audio;
        if (Has(line, StreamingTokens)) c |= LogCategory.Streaming;
        if (Has(line, NpcTokens)) c |= LogCategory.Npc;
        return c;
    }
}

internal sealed class LogBuffer
{
    public const int MaxLineLength = 8000;

    readonly object _gate = new();
    readonly LogEntry?[] _ring;
    int _start;
    int _count;
    long _nextId;
    long _version;
    readonly long[] _severityTotals = new long[4];
    LogEntry? _last;

    public LogBuffer(int capacity = 100_000)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _ring = new LogEntry?[capacity];
    }

    public int Capacity => _ring.Length;
    public long Version => Interlocked.Read(ref _version);

    public int Count { get { lock (_gate) return _count; } }

    public void Add(string line, bool fromStderr = false)
    {
        line = line.TrimEnd('\r', '\n');
        if (line.Length > MaxLineLength) line = line[..MaxLineLength] + " …(truncated)";
        lock (_gate)
        {
            var (sev, cat) = LogClassifier.Classify(line, _last);
            var entry = new LogEntry(_nextId++, DateTime.Now, line, sev, cat, fromStderr);
            if (_count == _ring.Length)
            {
                _ring[_start] = entry;
                _start = (_start + 1) % _ring.Length;
            }
            else
            {
                _ring[(_start + _count) % _ring.Length] = entry;
                _count++;
            }
            _severityTotals[(int)sev]++;
            _last = entry;
            Interlocked.Increment(ref _version);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_ring);
            _start = 0;
            _count = 0;
            _last = null;
            Array.Clear(_severityTotals);
            Interlocked.Increment(ref _version);
        }
    }

    public long SeverityCount(LogSeverity severity)
    {
        lock (_gate) return _severityTotals[(int)severity];
    }

    public static bool Matches(LogEntry e, LogFilter filter, string? search)
    {
        bool chip = filter switch
        {
            LogFilter.All => true,
            LogFilter.Errors => e.Severity == LogSeverity.Error,
            LogFilter.Warnings => e.Severity == LogSeverity.Warning,
            LogFilter.Papyrus => (e.Categories & LogCategory.Papyrus) != 0,
            LogFilter.Scene => (e.Categories & LogCategory.Scene) != 0,
            LogFilter.Renderer => (e.Categories & LogCategory.Renderer) != 0,
            LogFilter.Audio => (e.Categories & LogCategory.Audio) != 0,
            LogFilter.Streaming => (e.Categories & LogCategory.Streaming) != 0,
            LogFilter.Npc => (e.Categories & LogCategory.Npc) != 0,
            _ => true,
        };
        return chip && (string.IsNullOrEmpty(search) || e.Text.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    public List<LogEntry> Query(LogFilter filter, string? search, int maxRows = int.MaxValue)
    {
        var found = new List<LogEntry>();
        lock (_gate)
        {
            for (int i = _count - 1; i >= 0 && found.Count < maxRows; i--)
            {
                var e = _ring[(_start + i) % _ring.Length]!;
                if (Matches(e, filter, search)) found.Add(e);
            }
        }
        found.Reverse();
        return found;
    }

    public static string Format(LogEntry e) => $"{e.Time:HH:mm:ss.fff} {e.Text}";

    public static string FormatAll(IEnumerable<LogEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries) sb.AppendLine(Format(e));
        return sb.ToString();
    }
}

internal sealed class LogFileTailer : IDisposable
{
    readonly string _path;
    readonly Action<string> _onLine;
    readonly Timer _timer;
    readonly StringBuilder _partial = new();
    readonly object _gate = new();
    readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    long _position;
    bool _disposed;
    string? _lastError;

    public LogFileTailer(string path, Action<string> onLine, bool fromStart = false, int pollMs = 300)
    {
        _path = path;
        _onLine = onLine;
        try { _position = fromStart || !File.Exists(path) ? 0 : new FileInfo(path).Length; }
        catch (IOException) { _position = 0; }
        _timer = new Timer(_ => Poll(), null, pollMs, pollMs);
    }

    public void Poll()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < _position) { _position = 0; _partial.Clear(); _decoder.Reset(); }
                _lastError = null;
                if (fs.Length == _position) return;
                fs.Seek(_position, SeekOrigin.Begin);
                var buf = new byte[64 * 1024];
                int n;
                var chunk = new StringBuilder();
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    var chars = new char[_decoder.GetCharCount(buf, 0, n)];
                    int got = _decoder.GetChars(buf, 0, n, chars, 0);
                    chunk.Append(chars, 0, got);
                    _position += n;
                }
                Emit(chunk.ToString());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                string msg = $"[!] godot.log tail: {ex.Message}";
                if (msg != _lastError)
                {
                    _lastError = msg;
                    _onLine(msg);
                }
            }
        }
    }

    void Emit(string text)
    {
        _partial.Append(text);
        string all = _partial.ToString();
        int lastBreak = all.LastIndexOf('\n');
        if (lastBreak < 0) return;
        _partial.Clear();
        _partial.Append(all, lastBreak + 1, all.Length - lastBreak - 1);
        foreach (string line in all[..lastBreak].Split('\n')) _onLine(line.TrimEnd('\r'));
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _timer.Dispose();
    }
}
