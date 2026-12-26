using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Core;

public sealed class Fo4IniDocument : ICloneable
{
    private sealed class Line
    {
        public string Raw = "";
        public string? Section;
        public string? Key;
        public string? Value;
        public bool IsSection;
    }

    private readonly List<Line> _lines = new();

    public static Fo4IniDocument Empty => new();

    public static Fo4IniDocument Parse(string? text) => ParseLines(text);

    public IReadOnlyList<string> Sections
    {
        get
        {
            var result = new List<string>();
            foreach (var line in _lines)
                if (line.IsSection && line.Section is { } name && !ContainsName(result, name))
                    result.Add(name);
            return result;
        }
    }

    public IReadOnlyList<string> Keys(string section)
    {
        var result = new List<string>();
        foreach (var line in _lines)
            if (IsKeyIn(line, section, out var key) && !ContainsName(result, key))
                result.Add(key);
        return result;
    }

    public IReadOnlyList<(string Section, string Key, string Value)> Entries()
    {
        var result = new List<(string, string, string)>();
        foreach (var line in _lines)
            if (line.Key is { } key && line.Section is { } section && line.Value is { } value)
                result.Add((section, key, value));
        return result;
    }

    public string Format()
    {
        var builder = new StringBuilder();
        foreach (var line in _lines)
            builder.Append(line.Raw).Append("\r\n");
        return builder.ToString();
    }

    public bool Contains(string section, string key) => FindLast(section, key) >= 0;

    public bool TryGetString(string section, string key, out string value)
    {
        value = "";
        var line = FindLastLine(section, key);
        if (line?.Value is null) return false;
        value = line.Value;
        return true;
    }

    public bool TryGetInt(string section, string key, out int value)
    {
        value = 0;
        return TryGetString(section, key, out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public bool TryGetFloat(string section, string key, out float value)
    {
        value = 0;
        if (!TryGetDouble(section, key, out var parsed) || !float.IsFinite((float)parsed)) return false;
        value = (float)parsed;
        return true;
    }

    public bool TryGetDouble(string section, string key, out double value)
    {
        value = 0;
        return TryGetString(section, key, out var raw)
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    public bool TryGetBool(string section, string key, out bool value)
    {
        value = false;
        if (!TryGetString(section, key, out var raw)) return false;
        return TryParseBool(raw, out value);
    }

    public int GetInt(string section, string key, int fallback) => TryGetInt(section, key, out var value) ? value : fallback;

    public double GetDouble(string section, string key, double fallback) => TryGetDouble(section, key, out var value) ? value : fallback;

    public float GetFloat(string section, string key, float fallback) => TryGetFloat(section, key, out var value) ? value : fallback;

    public bool GetBool(string section, string key, bool fallback) => TryGetBool(section, key, out var value) ? value : fallback;

    public string GetString(string section, string key, string fallback) => TryGetString(section, key, out var value) ? value : fallback;

    public void Set(string section, string key, string value)
    {
        SetRaw(ValidateSection(section), ValidateKey(key), ValidateValue(value));
    }

    public void Set(string section, string key, int value) => Set(section, key, value.ToString(CultureInfo.InvariantCulture));

    public void Set(string section, string key, double value) => Set(section, key, FormatDouble(value));

    public void Set(string section, string key, float value) => Set(section, key, FormatFloat(value));

    public void Set(string section, string key, bool value) => Set(section, key, value ? "1" : "0");

    public bool Remove(string section, string key)
    {
        var removed = false;
        for (var i = _lines.Count - 1; i >= 0; i--)
            if (Matches(_lines[i], section, key)) { _lines.RemoveAt(i); removed = true; }
        return removed;
    }

    public void ApplyOverlay(Fo4IniDocument source)
    {
        ArgumentNullException.ThrowIfNull(source);
        foreach (var (section, key, value) in source.Entries())
            SetRaw(section, key, value);
    }

    public Fo4IniDocument Overlay(params Fo4IniDocument[] overridesLowToHigh)
    {
        var result = Clone();
        foreach (var source in overridesLowToHigh)
            result.ApplyOverlay(source);
        return result;
    }

    public static Fo4IniDocument Merge(IReadOnlyList<Fo4IniDocument> lowToHigh)
    {
        ArgumentNullException.ThrowIfNull(lowToHigh);
        var result = new Fo4IniDocument();
        foreach (var source in lowToHigh)
            result.ApplyOverlay(source);
        return result;
    }

    object ICloneable.Clone() => Clone();

    public Fo4IniDocument Clone()
    {
        var result = new Fo4IniDocument();
        foreach (var line in _lines)
            result._lines.Add(new Line { Raw = line.Raw, Section = line.Section, Key = line.Key, Value = line.Value, IsSection = line.IsSection });
        return result;
    }

    private static Fo4IniDocument ParseLines(string? text)
    {
        var result = new Fo4IniDocument();
        if (string.IsNullOrEmpty(text)) return result;
        string? current = null;
        foreach (var rawLine in SplitLines(text))
            current = AppendParsed(result, rawLine, current);
        return result;
    }

    private static readonly SearchValues<char> InvalidSectionChars = SearchValues.Create("[]\r\n");
    private static readonly SearchValues<char> InvalidKeyChars = SearchValues.Create("=\r\n");
    private static readonly SearchValues<char> InvalidValueChars = SearchValues.Create("\r\n");

    private static string[] SplitLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.StartsWith('\uFEFF')) normalized = normalized[1..];
        var parts = normalized.Split('\n');
        return normalized.EndsWith('\n') ? parts[..^1] : parts;
    }

    private static string? AppendParsed(Fo4IniDocument result, string raw, string? current)
    {
        var trimmed = raw.Trim();
        if (IsBlankOrComment(trimmed)) return AddRaw(result, raw, current);
        if (TryParseSection(trimmed, out var section))
        {
            result._lines.Add(new Line { Raw = raw, Section = section, IsSection = true });
            return section;
        }
        if (trimmed.StartsWith('[')) return AddRaw(result, raw, null);
        return AppendKeyValue(result, raw, trimmed, current);
    }

    private static string? AddRaw(Fo4IniDocument result, string raw, string? current)
    {
        result._lines.Add(new Line { Raw = raw, Section = current });
        return current;
    }

    private static string? AppendKeyValue(Fo4IniDocument result, string raw, string trimmed, string? current)
    {
        if (current is null || !TryParseKeyValue(trimmed, out var key, out var value))
            return AddRaw(result, raw, current);
        result._lines.Add(new Line { Raw = raw, Section = current, Key = key, Value = value });
        return current;
    }

    private static bool IsBlankOrComment(string trimmed) =>
        trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#';

    private static bool TryParseSection(string trimmed, out string section)
    {
        section = "";
        if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']')) return false;
        section = trimmed[1..^1].Trim();
        return section.Length > 0;
    }

    private static bool TryParseKeyValue(string trimmed, out string key, out string value)
    {
        key = "";
        value = "";
        var eq = trimmed.IndexOf('=');
        if (eq <= 0) return false;
        key = trimmed[..eq].Trim();
        value = trimmed[(eq + 1)..].Trim();
        return key.Length > 0;
    }

    private Line? FindLastLine(string section, string key)
    {
        var index = FindLast(section, key);
        return index >= 0 ? _lines[index] : null;
    }

    private int FindLast(string section, string key)
    {
        for (var i = _lines.Count - 1; i >= 0; i--)
            if (Matches(_lines[i], section, key)) return i;
        return -1;
    }

    private static bool Matches(Line line, string section, string key) =>
        line.Key is not null && line.Value is not null
        && string.Equals(line.Section, section, StringComparison.OrdinalIgnoreCase)
        && string.Equals(line.Key, key, StringComparison.OrdinalIgnoreCase);

    private static bool IsKeyIn(Line line, string section, out string key)
    {
        key = "";
        if (line.Key is null || line.Value is null) return false;
        if (!string.Equals(line.Section, section, StringComparison.OrdinalIgnoreCase)) return false;
        key = line.Key;
        return true;
    }

    private static bool ContainsName(IReadOnlyList<string> names, string name)
    {
        foreach (var existing in names)
            if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void SetRaw(string section, string key, string value)
    {
        var last = FindLastLine(section, key);
        if (last is not null)
        {
            CollapseDuplicates(section, key, last);
            last.Value = value;
            last.Raw = last.Key + "=" + value;
            return;
        }
        InsertNewKey(section, key, value);
    }

    private void CollapseDuplicates(string section, string key, Line keep)
    {
        for (var i = _lines.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(_lines[i], keep) && Matches(_lines[i], section, key))
                _lines.RemoveAt(i);
    }

    private void InsertNewKey(string section, string key, string value)
    {
        var header = FindLastSection(section);
        if (header < 0)
        {
            _lines.Add(new Line { Raw = "[" + section + "]", Section = section, IsSection = true });
            _lines.Add(NewKeyLine(section, key, value));
            return;
        }
        _lines.Insert(SectionEnd(header), NewKeyLine(section, key, value));
    }

    private static Line NewKeyLine(string section, string key, string value) =>
        new() { Raw = key + "=" + value, Section = section, Key = key, Value = value };

    private int FindLastSection(string section)
    {
        for (var i = _lines.Count - 1; i >= 0; i--)
            if (_lines[i].IsSection && string.Equals(_lines[i].Section, section, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private int SectionEnd(int header)
    {
        var end = header + 1;
        while (end < _lines.Count && !_lines[end].IsSection) end++;
        return end;
    }

    private static string FormatDouble(double value) =>
        double.IsFinite(value) ? value.ToString(CultureInfo.InvariantCulture) : "0";

    private static string FormatFloat(float value) =>
        float.IsFinite(value) ? value.ToString(CultureInfo.InvariantCulture) : "0";

    private static bool TryParseBool(string raw, out bool value)
    {
        var text = raw.Trim();
        if (IsTrue(text)) { value = true; return true; }
        if (IsFalse(text)) { value = false; return true; }
        value = false;
        return false;
    }

    private static bool IsTrue(string text) =>
        text.Equals("1", StringComparison.OrdinalIgnoreCase)
        || text.Equals("true", StringComparison.OrdinalIgnoreCase)
        || text.Equals("yes", StringComparison.OrdinalIgnoreCase)
        || text.Equals("on", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(string text) =>
        text.Equals("0", StringComparison.OrdinalIgnoreCase)
        || text.Equals("false", StringComparison.OrdinalIgnoreCase)
        || text.Equals("no", StringComparison.OrdinalIgnoreCase)
        || text.Equals("off", StringComparison.OrdinalIgnoreCase);

    private static string ValidateSection(string section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var trimmed = section.Trim();
        if (trimmed.Length == 0 || trimmed.AsSpan().IndexOfAny(InvalidSectionChars) >= 0)
            throw new ArgumentException("INI section name is invalid.", nameof(section));
        return trimmed;
    }

    private static string ValidateKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var trimmed = key.Trim();
        if (trimmed.Length == 0 || trimmed.AsSpan().IndexOfAny(InvalidKeyChars) >= 0)
            throw new ArgumentException("INI key name is invalid.", nameof(key));
        return trimmed;
    }

    private static string ValidateValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var trimmed = value.Trim();
        if (trimmed.AsSpan().IndexOfAny(InvalidValueChars) >= 0)
            throw new ArgumentException("INI value cannot contain line breaks.", nameof(value));
        return trimmed;
    }
}
