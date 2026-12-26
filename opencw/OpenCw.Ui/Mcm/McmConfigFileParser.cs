using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth.Services.Ui.Mcm;

public enum McmConfigFileFormat
{
    Ini = 0,
    Toml,
    Json,
}

public enum McmConfigValueKind
{
    String = 0,
    Bool,
    Int,
    Float,
}

public sealed record McmConfigEntry(
    string Section,
    string Key,
    string RawValue,
    McmConfigValueKind Kind,
    object TypedValue);

/// <summary>
/// Parses and serializes modern mod configuration files (.ini, .toml, .json)
/// into typed MCM controls without any engine dependency.
/// </summary>
public static class McmConfigFileParser
{
    public const long MaxJsonFileBytes = 256 * 1024;
    public const int MaxJsonSettings = 200;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> SkippedIniFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "meta.ini",
        "mcm.ini",
        "ModConfigurationMenu.ini",
    };

    public static bool IsSkippedIniFile(string fileNameOrPath)
    {
        var name = Path.GetFileName(fileNameOrPath.Replace('\\', '/'));
        return !string.IsNullOrEmpty(name) && SkippedIniFileNames.Contains(name);
    }

    public static bool TryDetectFormat(string filePath, out McmConfigFileFormat format)
    {
        var ext = Path.GetExtension(filePath);
        if (string.Equals(ext, ".ini", StringComparison.OrdinalIgnoreCase))
        {
            format = McmConfigFileFormat.Ini;
            return true;
        }
        if (string.Equals(ext, ".toml", StringComparison.OrdinalIgnoreCase))
        {
            format = McmConfigFileFormat.Toml;
            return true;
        }
        if (string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
        {
            format = McmConfigFileFormat.Json;
            return true;
        }

        format = default;
        return false;
    }

    public static string FormatSettingId(string section, string key) => $"{key}:{section}";

    public static (string Section, string Key) ParseSettingId(string settingId)
    {
        if (string.IsNullOrWhiteSpace(settingId))
            return ("General", string.Empty);

        var idx = settingId.LastIndexOf(':');
        if (idx > 0 && idx < settingId.Length - 1)
            return (settingId[(idx + 1)..], settingId[..idx]);

        return ("General", settingId);
    }

    public static McmValueSourceKind ToSourceKind(McmConfigFileFormat format) => format switch
    {
        McmConfigFileFormat.Toml => McmValueSourceKind.ModToml,
        McmConfigFileFormat.Json => McmValueSourceKind.ModJson,
        _ => McmValueSourceKind.ModIni,
    };

    public static IReadOnlyList<McmConfigEntry> ParseFile(string path, McmConfigFileFormat? formatOverride = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Array.Empty<McmConfigEntry>();

        var format = formatOverride ?? (TryDetectFormat(path, out var detected) ? detected : McmConfigFileFormat.Ini);
        if (format == McmConfigFileFormat.Json)
        {
            var info = new FileInfo(path);
            if (info.Length == 0 || info.Length > MaxJsonFileBytes)
                return Array.Empty<McmConfigEntry>();
        }

        string text;
        try
        {
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch
        {
            return Array.Empty<McmConfigEntry>();
        }

        return Parse(text, format);
    }

    public static IReadOnlyList<McmConfigEntry> Parse(string text, McmConfigFileFormat format)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<McmConfigEntry>();

        return format switch
        {
            McmConfigFileFormat.Ini => ParseIni(text),
            McmConfigFileFormat.Toml => ParseToml(text),
            McmConfigFileFormat.Json => ParseJson(text),
            _ => Array.Empty<McmConfigEntry>(),
        };
    }

    public static IReadOnlyList<McmConfigEntry> ParseIni(string text)
    {
        var entries = new List<McmConfigEntry>();
        var section = "General";
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#')
                continue;

            if (trimmed[0] == '[' && trimmed[^1] == ']')
            {
                var name = trimmed[1..^1].Trim();
                if (name.Length > 0)
                    section = name;
                continue;
            }

            var eq = trimmed.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = trimmed[..eq].Trim();
            var rawValue = trimmed[(eq + 1)..].Trim();
            if (key.Length == 0)
                continue;

            var (kind, typed) = ClassifyIniValue(key, rawValue);
            entries.Add(new McmConfigEntry(section, key, rawValue, kind, typed));
        }

        return entries;
    }

    public static IReadOnlyList<McmConfigEntry> ParseToml(string text)
    {
        var entries = new List<McmConfigEntry>();
        var section = "General";
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var stripped = StripTomlComment(line).Trim();
            if (stripped.Length == 0)
                continue;

            if (stripped.StartsWith("[[", StringComparison.Ordinal) && stripped.EndsWith("]]", StringComparison.Ordinal))
            {
                var arrName = stripped[2..^2].Trim();
                if (arrName.Length > 0)
                    section = arrName;
                continue;
            }

            if (stripped[0] == '[' && stripped[^1] == ']')
            {
                var tblName = stripped[1..^1].Trim();
                if (tblName.Length > 0)
                    section = tblName;
                continue;
            }

            var eq = FindEqualsOutsideQuotes(stripped);
            if (eq <= 0)
                continue;

            var key = stripped[..eq].Trim().Trim('"', '\'');
            var rawValue = stripped[(eq + 1)..].Trim();
            if (key.Length == 0)
                continue;

            // Flatten simple inline tables like `foo = { a = 1, b = true }`.
            if (rawValue.Length >= 2 && rawValue[0] == '{' && rawValue[^1] == '}')
            {
                var inner = rawValue[1..^1];
                foreach (var pair in SplitOutsideQuotesAndBrackets(inner, ','))
                {
                    var p = pair.Trim();
                    var peq = FindEqualsOutsideQuotes(p);
                    if (peq <= 0) continue;
                    var subKey = p[..peq].Trim().Trim('"', '\'');
                    var subVal = p[(peq + 1)..].Trim();
                    if (subKey.Length == 0) continue;
                    var (sk, st) = ClassifyTomlValue(subVal);
                    entries.Add(new McmConfigEntry(section, $"{key}.{subKey}", NormalizeTomlRawValue(subVal, sk), sk, st));
                }
                continue;
            }

            var (kind, typed) = ClassifyTomlValue(rawValue);
            entries.Add(new McmConfigEntry(section, key, NormalizeTomlRawValue(rawValue, kind), kind, typed));
        }

        return entries;
    }

    public static IReadOnlyList<McmConfigEntry> ParseJson(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxJsonFileBytes)
            return Array.Empty<McmConfigEntry>();

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch
        {
            return Array.Empty<McmConfigEntry>();
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return Array.Empty<McmConfigEntry>();

            var entries = new List<McmConfigEntry>();
            FlattenJsonObject(doc.RootElement, section: "General", entries, out var exceeded);
            if (exceeded || entries.Count == 0)
                return Array.Empty<McmConfigEntry>();

            return entries;
        }
    }

    public static McmPage? BuildPage(
        string pageId,
        string pageTitle,
        string fileName,
        McmConfigFileFormat format,
        IReadOnlyList<McmConfigEntry> entries,
        Dictionary<string, string>? defaultsOut = null)
    {
        if (entries.Count == 0)
            return null;

        var sourceKind = ToSourceKind(format);
        var formatLabel = format switch
        {
            McmConfigFileFormat.Toml => "TOML",
            McmConfigFileFormat.Json => "JSON",
            _ => "INI",
        };

        var controls = new List<McmControl>(entries.Count + 4);
        string? currentSection = null;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var settingId = FormatSettingId(entry.Section, entry.Key);
            if (!seenIds.Add(settingId))
                continue;

            if (!string.Equals(currentSection, entry.Section, StringComparison.OrdinalIgnoreCase))
            {
                currentSection = entry.Section;
                controls.Add(new McmControl
                {
                    Id = $"cfg_hdr_{fileName}_{entry.Section}",
                    Text = $"[{entry.Section}]",
                    Kind = McmControlKind.Header,
                    SourceKind = McmValueSourceKind.None,
                });
            }

            if (defaultsOut is not null)
                defaultsOut[settingId] = entry.RawValue;

            if (entry.Kind is McmConfigValueKind.Bool)
            {
                var boolVal = entry.TypedValue is bool b && b;
                controls.Add(new McmControl
                {
                    Id = settingId,
                    Text = entry.Key,
                    HelpText = $"{formatLabel} [{entry.Section}] {entry.Key} ({fileName}, default: {entry.RawValue})",
                    Kind = McmControlKind.Switcher,
                    SourceKind = sourceKind,
                    SourceForm = fileName,
                    DefaultValue = boolVal,
                    CurrentValue = boolVal,
                });
            }
            else if (entry.Kind is McmConfigValueKind.Int || entry.Kind is McmConfigValueKind.Float)
            {
                var isFloat = entry.Kind == McmConfigValueKind.Float;
                var numVal = Convert.ToDouble(entry.TypedValue, CultureInfo.InvariantCulture);
                if (!double.IsFinite(numVal))
                    numVal = 0.0;
                var (min, max, step) = InferNumericRange(numVal, isFloat);
                controls.Add(new McmControl
                {
                    Id = settingId,
                    Text = entry.Key,
                    HelpText = $"{formatLabel} [{entry.Section}] {entry.Key} ({fileName}, default: {entry.RawValue})",
                    Kind = McmControlKind.Slider,
                    SourceKind = sourceKind,
                    SourceForm = fileName,
                    Min = min,
                    Max = max,
                    Step = step,
                    ValueFormat = isFloat ? "{0:0.##}" : "{0:0}",
                    DefaultValue = numVal,
                    CurrentValue = numVal,
                });
            }
            else
            {
                controls.Add(new McmControl
                {
                    Id = settingId,
                    Text = $"{entry.Key} = {entry.RawValue}",
                    HelpText = $"{formatLabel} [{entry.Section}] {entry.Key} ({fileName})",
                    Kind = McmControlKind.Text,
                    SourceKind = McmValueSourceKind.None,
                    SourceForm = fileName,
                    DefaultValue = entry.RawValue,
                    CurrentValue = entry.RawValue,
                });
            }
        }

        return controls.Count == 0
            ? null
            : new McmPage
            {
                Id = pageId,
                Title = pageTitle,
                Controls = controls,
            };
    }

    public static string SerializeOverrides(IReadOnlyDictionary<string, string> overrides, McmConfigFileFormat format)
    {
        var grouped = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (settingId, val) in overrides)
        {
            var (section, key) = ParseSettingId(settingId);
            if (string.IsNullOrEmpty(key)) continue;
            if (!grouped.TryGetValue(section, out var entries))
                grouped[section] = entries = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            entries[key] = val ?? string.Empty;
        }

        return format switch
        {
            McmConfigFileFormat.Toml => SerializeTomlOverrides(grouped),
            McmConfigFileFormat.Json => SerializeJsonOverrides(grouped),
            _ => SerializeIniOverrides(grouped),
        };
    }

    public static void SaveOverridesAtomic(string path, IReadOnlyDictionary<string, string> overrides, McmConfigFileFormat format)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var content = SerializeOverrides(overrides, format);
        var tmp = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, content, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    public static Dictionary<string, string> LoadOverrides(string path, McmConfigFileFormat format)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return map;

        foreach (var entry in ParseFile(path, format))
            map[FormatSettingId(entry.Section, entry.Key)] = entry.RawValue;

        return map;
    }

    public static (double Min, double Max, double Step) InferNumericRange(double defaultValue, bool isFloat)
    {
        if (isFloat)
        {
            var abs = Math.Abs(defaultValue);
            var span = abs switch
            {
                <= 0.0 => 10.0,
                <= 1.0 => 2.0,
                <= 10.0 => Math.Max(10.0, abs * 3.0),
                <= 100.0 => Math.Max(100.0, abs * 2.5),
                _ => abs * 2.0,
            };
            var min = defaultValue < 0 ? Math.Floor(defaultValue * 2.0) : 0.0;
            var max = Math.Ceiling(Math.Max(defaultValue + span, span));
            var step = abs <= 1.0 ? 0.05 : abs <= 10.0 ? 0.1 : abs <= 100.0 ? 0.5 : 1.0;
            return (min, max, step);
        }
        else
        {
            var abs = Math.Abs(defaultValue);
            var span = abs switch
            {
                <= 0.0 => 100.0,
                <= 10.0 => 50.0,
                <= 100.0 => Math.Max(200.0, abs * 3.0),
                _ => abs * 2.0,
            };
            var min = defaultValue < 0 ? Math.Floor(defaultValue * 2.0) : 0.0;
            var max = Math.Ceiling(Math.Max(defaultValue + span, span));
            return (min, max, 1.0);
        }
    }

    private static string SerializeIniOverrides(SortedDictionary<string, SortedDictionary<string, string>> grouped)
    {
        var sb = new StringBuilder();
        foreach (var (section, entries) in grouped)
        {
            sb.Append('[').Append(section).AppendLine("]");
            foreach (var (key, val) in entries)
                sb.Append(key).Append('=').AppendLine(val);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string SerializeTomlOverrides(SortedDictionary<string, SortedDictionary<string, string>> grouped)
    {
        var sb = new StringBuilder();
        foreach (var (section, entries) in grouped)
        {
            sb.Append('[').Append(section).AppendLine("]");
            foreach (var (key, val) in entries)
            {
                var safeKey = IsBareTomlKey(key) ? key : $"\"{EscapeQuotedString(key)}\"";
                sb.Append(safeKey).Append(" = ").AppendLine(FormatTomlLiteral(val));
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string SerializeJsonOverrides(SortedDictionary<string, SortedDictionary<string, string>> grouped)
    {
        var root = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (section, entries) in grouped)
        {
            var secObj = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, val) in entries)
                secObj[key] = ParseOverrideScalar(val);
            root[section] = secObj;
        }
        return JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true });
    }

    private static object ParseOverrideScalar(string raw)
    {
        if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)) return false;
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)) return d;
        return raw;
    }

    private static string FormatTomlLiteral(string raw)
    {
        if (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)) return "true";
        if (string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)) return "false";
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            return l.ToString(CultureInfo.InvariantCulture);
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            return d.ToString("G", CultureInfo.InvariantCulture);
        return $"\"{EscapeQuotedString(raw)}\"";
    }

    private static bool IsBareTomlKey(string key) =>
        key.Length > 0 && key.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-');

    private static string EscapeQuotedString(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal)
         .Replace("\"", "\\\"", StringComparison.Ordinal)
         .Replace("\r", "\\r", StringComparison.Ordinal)
         .Replace("\n", "\\n", StringComparison.Ordinal);

    private static void FlattenJsonObject(
        JsonElement obj,
        string section,
        List<McmConfigEntry> entries,
        out bool exceeded)
    {
        exceeded = false;
        foreach (var prop in obj.EnumerateObject())
        {
            if (entries.Count >= MaxJsonSettings)
            {
                exceeded = true;
                return;
            }

            if (prop.Value.ValueKind is JsonValueKind.Object)
            {
                var childSection = string.Equals(section, "General", StringComparison.Ordinal)
                    ? prop.Name
                    : $"{section}.{prop.Name}";
                FlattenJsonObject(prop.Value, childSection, entries, out exceeded);
                if (exceeded) return;
            }
            else if (prop.Value.ValueKind is JsonValueKind.True)
            {
                entries.Add(new McmConfigEntry(section, prop.Name, "true", McmConfigValueKind.Bool, true));
            }
            else if (prop.Value.ValueKind is JsonValueKind.False)
            {
                entries.Add(new McmConfigEntry(section, prop.Name, "false", McmConfigValueKind.Bool, false));
            }
            else if (prop.Value.ValueKind is JsonValueKind.Number)
            {
                var raw = prop.Value.GetRawText();
                if (!raw.Contains('.') && !raw.Contains('e') && !raw.Contains('E')
                    && prop.Value.TryGetInt64(out var intVal))
                {
                    entries.Add(new McmConfigEntry(section, prop.Name, raw, McmConfigValueKind.Int, intVal));
                }
                else if (prop.Value.TryGetDouble(out var dblVal) && double.IsFinite(dblVal))
                {
                    entries.Add(new McmConfigEntry(section, prop.Name, raw, McmConfigValueKind.Float, dblVal));
                }
            }
            else if (prop.Value.ValueKind is JsonValueKind.String)
            {
                var str = prop.Value.GetString() ?? string.Empty;
                entries.Add(new McmConfigEntry(section, prop.Name, str, McmConfigValueKind.String, str));
            }
            else if (prop.Value.ValueKind is JsonValueKind.Array)
            {
                // Keep short scalar arrays readable as text; skip object arrays.
                if (prop.Value.GetArrayLength() <= 8 &&
                    prop.Value.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                {
                    var summary = string.Join(", ", prop.Value.EnumerateArray().Select(e => e.ToString()));
                    entries.Add(new McmConfigEntry(section, prop.Name, summary, McmConfigValueKind.String, summary));
                }
            }
        }
    }

    private static (McmConfigValueKind Kind, object Typed) ClassifyIniValue(string key, string rawValue)
    {
        if (string.Equals(rawValue, "true", StringComparison.OrdinalIgnoreCase))
            return (McmConfigValueKind.Bool, true);
        if (string.Equals(rawValue, "false", StringComparison.OrdinalIgnoreCase))
            return (McmConfigValueKind.Bool, false);
        if (key.StartsWith('b') && (rawValue == "0" || rawValue == "1"))
            return (McmConfigValueKind.Bool, rawValue == "1");

        if (!rawValue.Contains('.') && !rawValue.Contains('e') && !rawValue.Contains('E') && !key.StartsWith('f')
            && long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
            return (McmConfigValueKind.Int, intVal);

        if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var dblVal) && double.IsFinite(dblVal))
            return (McmConfigValueKind.Float, dblVal);

        return (McmConfigValueKind.String, rawValue);
    }

    private static (McmConfigValueKind Kind, object Typed) ClassifyTomlValue(string rawValue)
    {
        if (string.Equals(rawValue, "true", StringComparison.OrdinalIgnoreCase))
            return (McmConfigValueKind.Bool, true);
        if (string.Equals(rawValue, "false", StringComparison.OrdinalIgnoreCase))
            return (McmConfigValueKind.Bool, false);

        if (rawValue.Length >= 2 && rawValue[0] == '"' && rawValue[^1] == '"')
        {
            var unescaped = UnescapeTomlBasicString(rawValue[1..^1]);
            return (McmConfigValueKind.String, unescaped);
        }
        if (rawValue.Length >= 2 && rawValue[0] == '\'' && rawValue[^1] == '\'')
        {
            return (McmConfigValueKind.String, rawValue[1..^1]);
        }

        var cleaned = rawValue.Replace("_", string.Empty, StringComparison.Ordinal);
        if (!cleaned.Contains('.') && !cleaned.Contains('e') && !cleaned.Contains('E')
            && long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
        {
            return (McmConfigValueKind.Int, intVal);
        }

        if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var dblVal) && double.IsFinite(dblVal))
        {
            return (McmConfigValueKind.Float, dblVal);
        }

        return (McmConfigValueKind.String, rawValue);
    }

    private static string NormalizeTomlRawValue(string rawValue, McmConfigValueKind kind) => kind switch
    {
        McmConfigValueKind.String when rawValue.Length >= 2 && rawValue[0] == '"' && rawValue[^1] == '"'
            => UnescapeTomlBasicString(rawValue[1..^1]),
        McmConfigValueKind.String when rawValue.Length >= 2 && rawValue[0] == '\'' && rawValue[^1] == '\''
            => rawValue[1..^1],
        McmConfigValueKind.Int or McmConfigValueKind.Float
            => rawValue.Replace("_", string.Empty, StringComparison.Ordinal),
        _ => rawValue,
    };

    private static string UnescapeTomlBasicString(string s) =>
        s.Replace("\\\"", "\"", StringComparison.Ordinal)
         .Replace("\\n", "\n", StringComparison.Ordinal)
         .Replace("\\r", "\r", StringComparison.Ordinal)
         .Replace("\\t", "\t", StringComparison.Ordinal)
         .Replace("\\\\", "\\", StringComparison.Ordinal);

    private static string StripTomlComment(string line)
    {
        var inDouble = false;
        var inSingle = false;
        var escaped = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (inDouble && c == '\\')
            {
                escaped = true;
                continue;
            }
            if (!inSingle && c == '"')
            {
                inDouble = !inDouble;
                continue;
            }
            if (!inDouble && c == '\'')
            {
                inSingle = !inSingle;
                continue;
            }
            if (!inDouble && !inSingle && c == '#')
                return line[..i];
        }
        return line;
    }

    private static int FindEqualsOutsideQuotes(string text)
    {
        var inDouble = false;
        var inSingle = false;
        var escaped = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (inDouble && c == '\\')
            {
                escaped = true;
                continue;
            }
            if (!inSingle && c == '"')
            {
                inDouble = !inDouble;
                continue;
            }
            if (!inDouble && c == '\'')
            {
                inSingle = !inSingle;
                continue;
            }
            if (!inDouble && !inSingle && c == '=')
                return i;
        }
        return -1;
    }

    private static List<string> SplitOutsideQuotesAndBrackets(string text, char separator)
    {
        var parts = new List<string>();
        var inDouble = false;
        var inSingle = false;
        var escaped = false;
        var depth = 0;
        var start = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (inDouble && c == '\\')
            {
                escaped = true;
                continue;
            }
            if (!inSingle && c == '"') inDouble = !inDouble;
            else if (!inDouble && c == '\'') inSingle = !inSingle;
            else if (!inDouble && !inSingle)
            {
                if (c is '[' or '{') depth++;
                else if (c is ']' or '}' && depth > 0) depth--;
                else if (c == separator && depth == 0)
                {
                    parts.Add(text[start..i]);
                    start = i + 1;
                }
            }
        }

        if (start < text.Length)
            parts.Add(text[start..]);
        return parts;
    }
}
