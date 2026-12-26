using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OpenCommonwealth.Services.Ui.Mcm;

/// <summary>
/// Immutable structured record describing a single MCM runtime change or verification check.
/// </summary>
public sealed record McmChangeLogEntry(
    DateTimeOffset TimestampUtc,
    string Origin,
    string ModId,
    string Target,
    string SourceKind,
    string? OldValue,
    string? RequestedValue,
    string? VerifiedReadBackValue,
    bool Verified,
    string Detail);

/// <summary>
/// Thread-safe runtime verification logger for MCM writes, actions, Papyrus events, and legacy suppression.
/// Buffers the most recent entries in a bounded ring buffer, forwards formatted single-line
/// <c>[MCM-VERIFY]</c> messages to optional info/warn sinks, and optionally appends them to
/// <c>&lt;userRoot&gt;/MCM/Logs/mcm-runtime.log</c> with automatic rotation above 2 MB.
/// </summary>
public sealed class McmChangeLogger
{
    public const int DefaultCapacity = 250;
    public const long MaxLogFileBytes = 2L * 1024 * 1024;
    private const double FloatTolerance = 1e-5;
    private const string EventSourceKind = "Event";
    private const string ActionSourceKind = "Action";
    private const string LegacySuppressionKind = "LegacySuppression";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static McmChangeLogger Current { get; } = new(DefaultCapacity);

    private readonly object _sync = new();
    private readonly int _capacity;
    private readonly Queue<McmChangeLogEntry> _entries;

    private string? _logFilePath;
    private Action<string>? _infoSink;
    private Action<string>? _warnSink;

    public McmChangeLogger(
        int capacity = DefaultCapacity,
        string? userRoot = null,
        Action<string>? infoSink = null,
        Action<string>? warnSink = null)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Ring buffer capacity must be positive.");
        }

        _capacity = capacity;
        _entries = new Queue<McmChangeLogEntry>(capacity);
        Configure(userRoot, infoSink, warnSink);
    }

    /// <summary>
    /// Full path to the persistent log file when configured with a <c>userRoot</c>; otherwise <c>null</c>.
    /// </summary>
    public string? LogFilePath
    {
        get { lock (_sync) return _logFilePath; }
    }

    /// <summary>
    /// Snapshot of the buffered entries in chronological order (oldest first, newest last).
    /// </summary>
    public IReadOnlyList<McmChangeLogEntry> RecentEntries
    {
        get
        {
            lock (_sync)
            {
                return _entries.ToArray();
            }
        }
    }

    /// <summary>
    /// Raised outside the internal lock whenever a new entry is recorded.
    /// </summary>
    public event Action<McmChangeLogEntry>? EntryLogged;

    /// <summary>
    /// Reconfigures persistent file output and info/warn sinks without clearing existing subscribers.
    /// Passing <c>null</c> or whitespace for <paramref name="userRoot"/> switches to in-memory only.
    /// </summary>
    public void Configure(
        string? userRoot,
        Action<string>? infoSink = null,
        Action<string>? warnSink = null)
    {
        lock (_sync)
        {
            _logFilePath = string.IsNullOrWhiteSpace(userRoot)
                ? null
                : Path.Combine(userRoot, "MCM", "Logs", "mcm-runtime.log");
            _infoSink = infoSink;
            _warnSink = warnSink;
        }
    }

    /// <summary>
    /// Clears the in-memory ring buffer.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    /// <summary>
    /// Logs a setting write and verifies whether <paramref name="readBackValue"/> matches
    /// <paramref name="requestedValue"/> (case-insensitive string equality or numeric tolerance for floats).
    /// </summary>
    public McmChangeLogEntry LogWriteVerification(
        string origin,
        string modId,
        string sourceKind,
        string target,
        string? oldValue,
        string? requestedValue,
        string? readBackValue,
        string detail = "")
    {
        var verified = ValuesMatch(requestedValue, readBackValue);
        var entry = new McmChangeLogEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            Origin: NormalizeField(origin, "UI"),
            ModId: modId ?? string.Empty,
            Target: target ?? string.Empty,
            SourceKind: NormalizeField(sourceKind, "Unknown"),
            OldValue: oldValue,
            RequestedValue: requestedValue,
            VerifiedReadBackValue: readBackValue,
            Verified: verified,
            Detail: detail ?? string.Empty);

        Record(entry);
        return entry;
    }

    /// <summary>
    /// Logs an MCM action invocation (button action, function call, reset, etc.).
    /// </summary>
    public McmChangeLogEntry LogAction(
        string origin,
        string modId,
        string target,
        bool succeeded,
        string detail = "")
    {
        var entry = new McmChangeLogEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            Origin: NormalizeField(origin, "Action"),
            ModId: modId ?? string.Empty,
            Target: target ?? string.Empty,
            SourceKind: ActionSourceKind,
            OldValue: null,
            RequestedValue: null,
            VerifiedReadBackValue: null,
            Verified: succeeded,
            Detail: detail ?? string.Empty);

        Record(entry);
        return entry;
    }

    /// <summary>
    /// Logs a custom MCM event dispatch attempt (for example <c>OnMCMSettingChange|MyMod</c>).
    /// </summary>
    public McmChangeLogEntry LogEvent(
        string modId,
        string eventName,
        bool dispatched,
        string detail = "")
    {
        var target = string.IsNullOrEmpty(eventName)
            ? "EVENT:"
            : eventName.StartsWith("EVENT:", StringComparison.OrdinalIgnoreCase)
                ? eventName
                : "EVENT:" + eventName;

        var entry = new McmChangeLogEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            Origin: "Papyrus",
            ModId: modId ?? string.Empty,
            Target: target,
            SourceKind: EventSourceKind,
            OldValue: null,
            RequestedValue: null,
            VerifiedReadBackValue: null,
            Verified: dispatched,
            Detail: detail ?? string.Empty);

        Record(entry);
        return entry;
    }

    /// <summary>
    /// Logs suppression of a legacy SWF/menu MCM path in favor of the native MCM runtime.
    /// </summary>
    public McmChangeLogEntry LogLegacySuppression(string detail)
    {
        var entry = new McmChangeLogEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            Origin: LegacySuppressionKind,
            ModId: string.Empty,
            Target: "LegacyMcmMenu",
            SourceKind: LegacySuppressionKind,
            OldValue: null,
            RequestedValue: null,
            VerifiedReadBackValue: null,
            Verified: true,
            Detail: detail ?? string.Empty);

        Record(entry);
        return entry;
    }

    /// <summary>
    /// Records a pre-formatted <c>[MCM-VERIFY]</c> diagnostic line (for example from
    /// <c>McmPapyrusNatives.DiagnosticSink</c>) into the ring buffer, persistent log file,
    /// and info/warn sinks (routing <c>MISMATCH</c>, <c>FAILED</c>, and <c>SKIPPED</c> to <c>warnSink</c>).
    /// </summary>
    public McmChangeLogEntry LogRawDiagnostic(string line)
    {
        var sanitized = Sanitize(line ?? string.Empty);
        var isWarning = sanitized.Contains("MISMATCH", StringComparison.OrdinalIgnoreCase)
            || sanitized.Contains("FAILED", StringComparison.OrdinalIgnoreCase)
            || sanitized.Contains("SKIPPED", StringComparison.OrdinalIgnoreCase);

        var entry = new McmChangeLogEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            Origin: ExtractToken(sanitized, "origin=") ?? "Papyrus",
            ModId: ExtractToken(sanitized, "mod=") ?? string.Empty,
            Target: ExtractToken(sanitized, "target=") ?? "PAPYRUS",
            SourceKind: ExtractToken(sanitized, "kind=") ?? "PapyrusDiagnostic",
            OldValue: ExtractToken(sanitized, "old="),
            RequestedValue: ExtractToken(sanitized, "requested="),
            VerifiedReadBackValue: ExtractToken(sanitized, "readback="),
            Verified: !isWarning,
            Detail: sanitized);

        Record(entry, formattedOverride: sanitized);
        return entry;
    }

    /// <summary>
    /// Compares a requested setting value with a read-back value using trimmed case-insensitive
    /// equality or numeric tolerance for floating-point values (e.g. <c>"1.5"</c> vs <c>"1.50"</c>).
    /// </summary>
    public static bool ValuesMatch(string? requested, string? readBack)
    {
        if (requested is null && readBack is null) return true;
        if (requested is null || readBack is null) return false;

        var reqTrimmed = requested.Trim();
        var rbTrimmed = readBack.Trim();

        if (string.Equals(reqTrimmed, rbTrimmed, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (double.TryParse(reqTrimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var reqNum) &&
            double.TryParse(rbTrimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var rbNum))
        {
            if (double.IsNaN(reqNum) && double.IsNaN(rbNum)) return true;
            if (double.IsInfinity(reqNum) || double.IsInfinity(rbNum)) return reqNum.Equals(rbNum);

            var diff = Math.Abs(reqNum - rbNum);
            var scale = Math.Max(1.0, Math.Max(Math.Abs(reqNum), Math.Abs(rbNum)));
            return diff <= FloatTolerance * scale;
        }

        return false;
    }

    /// <summary>
    /// Formats an <see cref="McmChangeLogEntry"/> as a single crisp <c>[MCM-VERIFY]</c> line.
    /// </summary>
    public static string FormatLine(McmChangeLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var sb = new StringBuilder(160);
        sb.Append(entry.TimestampUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        sb.Append(" [MCM-VERIFY] ");

        if (string.Equals(entry.SourceKind, LegacySuppressionKind, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Origin, LegacySuppressionKind, StringComparison.OrdinalIgnoreCase))
        {
            sb.Append("LEGACY-SUPPRESS");
            AppendField(sb, "origin", entry.Origin);
            AppendFieldIfPresent(sb, "mod", entry.ModId);
            AppendFieldIfPresent(sb, "target", entry.Target);
            AppendFieldIfPresent(sb, "detail", entry.Detail);
            return sb.ToString();
        }

        if (string.Equals(entry.SourceKind, ActionSourceKind, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Origin, ActionSourceKind, StringComparison.OrdinalIgnoreCase))
        {
            sb.Append(entry.Verified ? "ACTION OK" : "ACTION FAILED");
            AppendField(sb, "origin", entry.Origin);
            AppendFieldIfPresent(sb, "mod", entry.ModId);
            AppendFieldIfPresent(sb, "target", entry.Target);
            AppendFieldIfPresent(sb, "detail", entry.Detail);
            return sb.ToString();
        }

        if (string.Equals(entry.SourceKind, EventSourceKind, StringComparison.OrdinalIgnoreCase))
        {
            sb.Append(entry.Verified ? "EVENT OK" : "EVENT SKIPPED");
            AppendField(sb, "origin", entry.Origin);
            AppendFieldIfPresent(sb, "mod", entry.ModId);
            AppendFieldIfPresent(sb, "target", entry.Target);
            AppendField(sb, "dispatched", entry.Verified ? "true" : "false");
            AppendFieldIfPresent(sb, "detail", entry.Detail);
            return sb.ToString();
        }

        sb.Append(entry.Verified ? "OK" : "MISMATCH");
        AppendField(sb, "origin", entry.Origin);
        AppendFieldIfPresent(sb, "mod", entry.ModId);
        AppendFieldIfPresent(sb, "kind", entry.SourceKind);
        AppendFieldIfPresent(sb, "target", entry.Target);
        AppendField(sb, "old", entry.OldValue ?? "<null>");
        AppendField(sb, "requested", entry.RequestedValue ?? "<null>");
        AppendField(sb, "readback", entry.VerifiedReadBackValue ?? "<null>");
        AppendFieldIfPresent(sb, "detail", entry.Detail);
        return sb.ToString();
    }

    private void Record(McmChangeLogEntry entry, string? formattedOverride = null)
    {
        var line = formattedOverride ?? FormatLine(entry);
        Action<string>? sink;

        lock (_sync)
        {
            if (_entries.Count >= _capacity)
            {
                _entries.Dequeue();
            }
            _entries.Enqueue(entry);

            if (!string.IsNullOrEmpty(_logFilePath))
            {
                AppendLineSafe(_logFilePath, line);
            }

            sink = entry.Verified ? _infoSink : (_warnSink ?? _infoSink);
        }

        sink?.Invoke(line);
        EntryLogged?.Invoke(entry);
    }

    private static string? ExtractToken(string line, string prefix)
    {
        var idx = line.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var start = idx + prefix.Length;
        if (start >= line.Length) return string.Empty;
        var end = line.IndexOf(' ', start);
        return end < 0 ? line[start..] : line[start..end];
    }

    private static void AppendLineSafe(string path, string line)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                if (info.Length > MaxLogFileBytes)
                {
                    var rotated = path + ".1";
                    File.Move(path, rotated, overwrite: true);
                }
            }

            File.AppendAllText(path, line + Environment.NewLine, Utf8NoBom);
        }
        catch (IOException)
        {
            // Never let diagnostic file I/O interrupt runtime gameplay or tests.
        }
        catch (UnauthorizedAccessException)
        {
            // Never let diagnostic file I/O interrupt runtime gameplay or tests.
        }
    }

    private static string NormalizeField(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static void AppendField(StringBuilder sb, string key, string value)
    {
        sb.Append(' ');
        sb.Append(key);
        sb.Append('=');
        sb.Append(Sanitize(value));
    }

    private static void AppendFieldIfPresent(StringBuilder sb, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        AppendField(sb, key, value);
    }

    private static string Sanitize(string value)
    {
        if (value.IndexOfAny(['\r', '\n']) < 0) return value;
        return value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
    }
}
