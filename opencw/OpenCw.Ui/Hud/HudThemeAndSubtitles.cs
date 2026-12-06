using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System;

namespace OpenCommonwealth.Services.Ui.Hud;

public readonly record struct HudColor(double R, double G, double B)
{
    public const double Min = 0.005;
    public const double Max = 1;

    public static readonly HudColor Default = new(18 / 255.0, 1.0, 21 / 255.0);

    public static HudColor FromBytes(int r, int g, int b) => new(Channel(r), Channel(g), Channel(b));

    private static double Channel(int value) => Math.Clamp(value / 255.0, Min, Max);
}

public static class HudPrefs
{
    public const string Section = "Interface";
    public const string KeyR = "iHUDColorR";
    public const string KeyG = "iHUDColorG";
    public const string KeyB = "iHUDColorB";
    public const string PathVariable = "GE_FO4_PREFS";

    public static HudColor Parse(string? iniText)
    {
        var d = HudColor.Default;
        if (string.IsNullOrEmpty(iniText)) return d;
        int? r = null, g = null, b = null;
        bool inside = false;
        foreach (var raw in iniText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
            if (line[0] == '[')
            {
                inside = line.TrimEnd().Equals("[" + Section + "]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inside) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            if (!int.TryParse(line[(eq + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) continue;
            if (key.Equals(KeyR, StringComparison.OrdinalIgnoreCase)) r = value;
            else if (key.Equals(KeyG, StringComparison.OrdinalIgnoreCase)) g = value;
            else if (key.Equals(KeyB, StringComparison.OrdinalIgnoreCase)) b = value;
        }
        var parsed = HudColor.FromBytes(r ?? 0, g ?? 0, b ?? 0);
        return new HudColor(r is null ? d.R : parsed.R, g is null ? d.G : parsed.G, b is null ? d.B : parsed.B);
    }

    public static string? PrefsPath()
    {
        var overridden = Environment.GetEnvironmentVariable(PathVariable);
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrEmpty(documents) ? null : Path.Combine(documents, "My Games", "Fallout4", "Fallout4Prefs.ini");
    }

    public static HudColor Load(string? path = null)
    {
        path ??= PrefsPath();
        try
        {
            return path is not null && File.Exists(path) ? Parse(File.ReadAllText(path)) : HudColor.Default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return HudColor.Default;
        }
    }
}

public readonly record struct SubtitleView(string Speaker, IReadOnlyList<string> Lines, double Alpha);

public sealed class SubtitleQueue
{
    public const int MaxPending = 32;

    private sealed class Entry
    {
        public string Speaker = "";
        public IReadOnlyList<string> Lines = Array.Empty<string>();
        public double Duration;
        public double Elapsed;
    }

    private readonly Func<string, double> _measure;
    private readonly int _maxLines;
    private readonly int _maxActive;
    private readonly List<Entry> _active = new();
    private readonly List<Entry> _pending = new();
    private readonly List<SubtitleView> _view = new();
    private bool _enabled = true;
    private double _maxWidth;

    public SubtitleQueue(Func<string, double> measureWidth, double maxWidth, int maxLines = 2, int maxActive = 2)
    {
        ArgumentNullException.ThrowIfNull(measureWidth);
        if (maxLines < 1) throw new ArgumentOutOfRangeException(nameof(maxLines));
        if (maxActive < 1) throw new ArgumentOutOfRangeException(nameof(maxActive));
        _measure = measureWidth;
        _maxLines = maxLines;
        _maxActive = maxActive;
        MaxWidth = maxWidth;
    }

    public double MaxWidth
    {
        get => _maxWidth;
        set
        {
            if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            _maxWidth = value;
        }
    }

    public double CharsPerSecond { get; set; } = 15;

    public double MinSeconds { get; set; } = 1.2;

    public double FadeSeconds { get; set; } = 0.15;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) Clear();
        }
    }

    public IReadOnlyList<SubtitleView> Visible => _view;

    public int PendingCount => _pending.Count;

    public void Add(string text, string? speaker = null, double? seconds = null)
    {
        if (!_enabled) return;
        var lines = TextWrap.Wrap(text, MaxWidth, _measure);
        if (lines.Count == 0) return;

        int totalChars = 0;
        foreach (var line in lines) totalChars += line.Length;
        double total = seconds is { } given && double.IsFinite(given) && given > 0
            ? given
            : Math.Max(MinSeconds, totalChars / Math.Max(1e-6, CharsPerSecond));

        for (int start = 0; start < lines.Count; start += _maxLines)
        {
            int count = Math.Min(_maxLines, lines.Count - start);
            var page = new string[count];
            int pageChars = 0;
            for (int i = 0; i < count; i++)
            {
                page[i] = lines[start + i];
                pageChars += page[i].Length;
            }
            double share = totalChars > 0 ? (double)pageChars / totalChars : 1;
            _pending.Add(new Entry { Speaker = speaker?.Trim() ?? "", Lines = page, Duration = Math.Max(0.5, total * share) });
        }
        Promote();
        if (_pending.Count > MaxPending) _pending.RemoveRange(0, _pending.Count - MaxPending);
        Rebuild();
    }

    public void Clear()
    {
        _active.Clear();
        _pending.Clear();
        Rebuild();
    }

    public void Tick(double dt)
    {
        if (double.IsFinite(dt) && dt > 0)
        {
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                _active[i].Elapsed += dt;
                if (_active[i].Elapsed >= _active[i].Duration) _active.RemoveAt(i);
            }
        }
        Promote();
        Rebuild();
    }

    private void Promote()
    {
        for (int i = 0; i < _pending.Count && _active.Count < _maxActive;)
        {
            var entry = _pending[i];
            if (_active.Exists(a => a.Speaker == entry.Speaker))
            {
                i++;
                continue;
            }
            _active.Add(entry);
            _pending.RemoveAt(i);
        }
    }

    private double AlphaOf(Entry entry)
    {
        if (!(FadeSeconds > 0)) return 1;
        return Math.Clamp(Math.Min(entry.Elapsed, entry.Duration - entry.Elapsed) / FadeSeconds, 0, 1);
    }

    private void Rebuild()
    {
        _view.Clear();
        foreach (var entry in _active) _view.Add(new SubtitleView(entry.Speaker, entry.Lines, AlphaOf(entry)));
    }
}

public static class TextWrap
{
    public static IReadOnlyList<string> Wrap(string text, double maxWidth, Func<string, double> measure)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return lines;
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = paragraph.Trim();
            if (trimmed.Length == 0) continue;
            if (!(maxWidth > 0))
            {
                lines.Add(trimmed);
                continue;
            }
            WrapParagraph(trimmed, maxWidth, measure, lines);
        }
        return lines;
    }

    private static void WrapParagraph(string paragraph, double maxWidth, Func<string, double> measure, List<string> lines)
    {
        string current = "";
        foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = current.Length == 0 ? word : current + " " + word;
            if (measure(candidate) <= maxWidth)
            {
                current = candidate;
                continue;
            }
            if (current.Length > 0)
            {
                lines.Add(current);
                current = "";
            }
            if (measure(word) <= maxWidth)
            {
                current = word;
                continue;
            }
            var piece = new StringBuilder();
            foreach (char c in word)
            {
                if (piece.Length > 0 && !(char.IsLowSurrogate(c) && char.IsHighSurrogate(piece[^1])) && measure(piece.ToString() + c) > maxWidth)
                {
                    lines.Add(piece.ToString());
                    piece.Clear();
                }
                piece.Append(c);
            }
            current = piece.ToString();
        }
        if (current.Length > 0) lines.Add(current);
    }
}
