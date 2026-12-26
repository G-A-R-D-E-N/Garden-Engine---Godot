using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System;

namespace OpenCommonwealth.Services.Ui.Hud;

public readonly record struct HudColor(double R, double G, double B)
{
    public const double Min = 0.005;
    public const double Max = 1;

    public static readonly HudColor Default = new(18 / 255.0, 1.0, 21 / 255.0);

    public static readonly HudColor PowerArmorAmber = FromBytes(255, 204, 51);

    public static HudColor FromBytes(int r, int g, int b) => new(Channel(r), Channel(g), Channel(b));

    private static double Channel(int value) => Math.Clamp(value / 255.0, Min, Max);
}

public static class HudPrefs
{

    public static HudColor Parse(string? iniText) => FromDocument(Fo4IniDocument.Parse(iniText));

    public static HudColor FromDocument(Fo4IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Fo4IniPrefsMapping.TryGetHudColorBytes(document, out var r, out var g, out var b);
        var d = HudColor.Default;
        var parsed = HudColor.FromBytes(r ?? 0, g ?? 0, b ?? 0);
        return new HudColor(r is null ? d.R : parsed.R, g is null ? d.G : parsed.G, b is null ? d.B : parsed.B);
    }

    public static Fo4IniDocument ToDocument(HudColor color, Fo4IniDocument? baseline = null)
    {
        var document = baseline?.Clone() ?? Fo4IniDocument.Empty;
        Fo4IniPrefsMapping.SetHudColorBytes(document, ToByte(color.R), ToByte(color.G), ToByte(color.B));
        return document;
    }

    public static string? IniDirectory()
    {
        var explicitDir = Environment.GetEnvironmentVariable("GE_FO4_INI_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir)) return explicitDir;
        return PrefsPath() is { } prefs ? Path.GetDirectoryName(prefs) : null;
    }

    public static string? PrefsPath() => Fo4IniPaths.DefaultPrefsPath();

    public static HudColor Load(string? path = null)
    {
        if (path is not null) return FromDocument(Fo4IniService.Instance.Load(path));
        return LoadLayered();
    }

    public static HudColor LoadLayered(string? directory = null) =>
        LoadLayered(directory, Fo4IniPaths.ResolveWritePrefsPath(null));

    public static HudColor LoadLayered(string? directory, string? gardenPrefsPath)
    {
        directory ??= IniDirectory();
        return directory is null ? HudColor.Default : FromDocument(Fo4IniService.Instance.LoadLayered(directory, gardenPrefsPath));
    }

    public static bool Save(HudColor color, string? path = null)
    {
        var writePath = path ?? Fo4IniPaths.ResolveWritePrefsPath(null);
        if (writePath is null) return false;
        var explicitPath = path is not null;
        if (!explicitPath && !Fo4IniPaths.IsExplicitPrefsPath(null) && string.Equals(writePath, PrefsPath(), StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            if (!Fo4IniService.Instance.TryLoad(writePath, out var existing)) return false;
            Fo4IniService.Instance.Save(writePath, ToDocument(color, existing));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int ToByte(double value) =>
        (int)Math.Round(Math.Clamp(double.IsNaN(value) ? HudColor.Min : value, HudColor.Min, HudColor.Max) * 255);
}

public enum SubtitlePriority
{
    Low = 0,
    Ambient = 1,
    SpokenToPlayer = 2,
    Force = 3,
}

public sealed record SubtitleRequest
{
    public required string Text { get; init; }

    public string? Speaker { get; init; }

    public double? Seconds { get; init; }

    public bool Conversation { get; init; }

    public SubtitlePriority? Priority { get; init; }

    public int? TopicInfoPriority { get; init; }

    public double? Distance { get; init; }

    public bool IsPlayerSpeaker { get; init; }
}

public static class SubtitleSpeakerResolver
{
    public const string InfoSpeakerSubrecord = "ANAM";
    public const string InfoSpeakerPath = "INFO\\Speaker";
    public const string NpcShortNamePath = "NPC_\\ShortName";

    public static string Resolve(IRecordReader? reader, string? infoKey, string? fallbackSpeakerKey = null, string? fallbackName = null)
    {
        if (reader is null) return fallbackName?.Trim() ?? "";
        var npcKey = ResolveInfoSpeaker(reader, infoKey) ?? fallbackSpeakerKey;
        if (!string.IsNullOrWhiteSpace(npcKey))
        {
            var shortName = reader.Text(npcKey, NpcShortNamePath) ?? reader.Scalar(npcKey, NpcShortNamePath);
            if (!string.IsNullOrWhiteSpace(shortName)) return shortName.Trim();
            var fullName = reader.Name(npcKey);
            if (!string.IsNullOrWhiteSpace(fullName)) return fullName.Trim();
        }
        return fallbackName?.Trim() ?? "";
    }

    private static string? ResolveInfoSpeaker(IRecordReader reader, string? infoKey)
    {
        if (string.IsNullOrWhiteSpace(infoKey)) return null;
        var links = reader.FormLinks(infoKey, InfoSpeakerSubrecord);
        if (links.Count > 0 && !string.IsNullOrWhiteSpace(links[0])) return links[0];
        var scalar = reader.Scalar(infoKey, InfoSpeakerPath);
        return string.IsNullOrWhiteSpace(scalar) ? null : scalar;
    }
}

public readonly record struct SubtitleView(string Speaker, IReadOnlyList<string> Lines, double Alpha);

public sealed class SubtitleQueue
{
    public const int MaxPending = 32;
    public const double DefaultMaxDistance = 1500.0;
    public const double DistanceTieEpsilon = 1.0;
    public const string MaxDistanceSetting = "fMaxSubtitleDistance";
    public const string DialogueSubtitlesSetting = "bDialogueSubtitles";
    public const string GeneralSubtitlesSetting = "bGeneralSubtitles";

    private sealed class Entry
    {
        public string Speaker = "";
        public IReadOnlyList<string> Lines = Array.Empty<string>();
        public double Duration;
        public double Elapsed;
        public bool Conversation;
        public bool Long;
        public bool Wide;
        public SubtitlePriority Priority = SubtitlePriority.Ambient;
        public double Distance = double.PositiveInfinity;
        public long Sequence;
    }

    private readonly Func<string, double> _measure;
    // Constraint: the game widens the box only when text overflows it at its smallest font.
    private const int BoxLines = 6;
    private readonly int _maxLines;
    private readonly int _maxActive;
    private readonly List<Entry> _active = new();
    private readonly List<Entry> _pending = new();
    private readonly List<SubtitleView> _view = new();
    private readonly HashSet<string> _sceneActors = new(StringComparer.OrdinalIgnoreCase);
    private bool _enabled = true;
    private bool _dialogueEnabled = true;
    private bool _generalEnabled = true;
    private double _maxWidth;
    private double? _maxSubtitleDistance;
    private long _nextSequence;
    private int _openDialogues;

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

    public double MaxSubtitleDistance
    {
        get => _maxSubtitleDistance ?? (EngineSettingDefaults.Number(MaxDistanceSetting + ":Interface") is { } game and >= 0 ? game : DefaultMaxDistance);
        set
        {
            if (double.IsFinite(value) && value >= 0) _maxSubtitleDistance = value;
        }
    }

    public double CharsPerSecond { get; set; } = 15;

    public double MinSeconds { get; set; } = 1.2;

    public double FadeSeconds { get; set; } = 0.15;

    public bool InDialogue { get; private set; }

    public string CurrentDialogueSpeaker { get; private set; } = "";

    public string PlayerSpeaker { get; private set; } = "";

    public string CurrentSpeaker { get; private set; } = "";

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) Clear();
        }
    }

    public bool DialogueEnabled
    {
        get => _dialogueEnabled;
        set
        {
            if (_dialogueEnabled == value) return;
            _dialogueEnabled = value;
            if (!value)
            {
                _active.RemoveAll(e => e.Conversation);
                _pending.RemoveAll(e => e.Conversation);
                Promote();
                Rebuild();
            }
        }
    }

    public bool GeneralEnabled
    {
        get => _generalEnabled;
        set
        {
            if (_generalEnabled == value) return;
            _generalEnabled = value;
            if (!value)
            {
                _active.RemoveAll(e => !e.Conversation);
                _pending.RemoveAll(e => !e.Conversation);
                Promote();
                Rebuild();
            }
        }
    }

    public bool HasConversationVisible => _active.Exists(e => e.Conversation);

    public bool HasLongVisible => _active.Exists(e => e.Long);
    public bool HasWideVisible => _active.Exists(e => e.Wide);

    public IReadOnlyList<SubtitleView> Visible => _view;

    public int PendingCount => _pending.Count;

    public static SubtitlePriority ResolvePriority(bool spokenToPlayer, int? topicInfoPriority = null)
    {
        var priority = spokenToPlayer ? SubtitlePriority.SpokenToPlayer : SubtitlePriority.Ambient;
        if (topicInfoPriority is (int)SubtitlePriority.Low or (int)SubtitlePriority.Force)
            priority = (SubtitlePriority)topicInfoPriority.Value;
        return priority;
    }

    public void SetDialogueContext(bool inDialogue, string? currentSpeaker = null, IEnumerable<string>? sceneActors = null, string? playerSpeaker = null)
    {
        InDialogue = inDialogue;
        CurrentDialogueSpeaker = currentSpeaker?.Trim() ?? "";
        PlayerSpeaker = playerSpeaker?.Trim() ?? "";
        _sceneActors.Clear();
        if (sceneActors is not null)
        {
            foreach (var actor in sceneActors)
                if (!string.IsNullOrWhiteSpace(actor)) _sceneActors.Add(actor.Trim());
        }
    }

    public void OpenDialogue()
    {
        _openDialogues++;
        SetDialogueContext(true);
        _pending.RemoveAll(entry => !entry.Conversation);
    }

    public void CloseDialogue()
    {
        if (_openDialogues > 0) _openDialogues--;
        if (_openDialogues == 0) SetDialogueContext(false);
    }

    public void Add(string text, string? speaker = null, double? seconds = null, bool conversation = false, double? distance = null, bool isPlayerSpeaker = false) =>
        ShowSubtitle(new SubtitleRequest { Text = text, Speaker = speaker, Seconds = seconds, Conversation = conversation, Distance = distance, IsPlayerSpeaker = isPlayerSpeaker });

    public void ShowSubtitle(SubtitleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var speaker = request.Speaker?.Trim() ?? "";
        if (!ShouldAccept(request, speaker)) return;
        var priority = request.Priority ?? ResolvePriority(request.Conversation, request.TopicInfoPriority);
        var distance = request.Distance is { } d && double.IsFinite(d) && d >= 0 ? d : double.PositiveInfinity;
        if (priority != SubtitlePriority.Force && double.IsFinite(distance) && distance > MaxSubtitleDistance) return;

        var lines = TextWrap.Wrap(request.Text, MaxWidth, _measure);
        if (lines.Count == 0) return;

        if (priority > SubtitlePriority.Low)
        {
            _active.RemoveAll(e => e.Priority <= SubtitlePriority.Low);
            _pending.RemoveAll(e => e.Priority <= SubtitlePriority.Low);
        }

        EnqueuePages(lines, request, speaker, priority, distance);
        Promote();
        if (_pending.Count > MaxPending)
        {
            var excess = _pending.OrderBy(e => e.Priority).ThenBy(e => e.Sequence).Take(_pending.Count - MaxPending).ToHashSet();
            _pending.RemoveAll(excess.Contains);
        }
        Rebuild();
    }

    public void HideSubtitle(string? speaker)
    {
        var target = speaker?.Trim() ?? "";
        _active.RemoveAll(e => string.Equals(e.Speaker, target, StringComparison.OrdinalIgnoreCase));
        _pending.RemoveAll(e => string.Equals(e.Speaker, target, StringComparison.OrdinalIgnoreCase));
        if (string.Equals(CurrentSpeaker, target, StringComparison.OrdinalIgnoreCase))
            CurrentSpeaker = "";
        Promote();
        Rebuild();
    }

    public void Clear()
    {
        _active.Clear();
        _pending.Clear();
        CurrentSpeaker = "";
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

    private bool ShouldAccept(SubtitleRequest request, string speaker)
    {
        if (!_enabled) return false;
        if (InDialogue)
        {
            if (!_dialogueEnabled) return false;
            if (request.IsPlayerSpeaker) return true;
            if (PlayerSpeaker.Length > 0 && string.Equals(speaker, PlayerSpeaker, StringComparison.OrdinalIgnoreCase)) return true;
            if (_sceneActors.Count > 0) return _sceneActors.Contains(speaker);
            return CurrentDialogueSpeaker.Length == 0 ? request.Conversation : string.Equals(speaker, CurrentDialogueSpeaker, StringComparison.OrdinalIgnoreCase);
        }
        return request.Conversation ? _dialogueEnabled : _generalEnabled;
    }

    private void EnqueuePages(IReadOnlyList<string> lines, SubtitleRequest request, string speaker, SubtitlePriority priority, double distance)
    {
        int totalChars = 0;
        foreach (var line in lines) totalChars += line.Length;
        double cps = double.IsFinite(CharsPerSecond) && CharsPerSecond > 0 ? Math.Max(1e-6, CharsPerSecond) : 15;
        double minSeconds = double.IsFinite(MinSeconds) && MinSeconds > 0 ? MinSeconds : 0;
        double total = request.Seconds is { } given && double.IsFinite(given) && given > 0
            ? given
            : Math.Max(minSeconds, totalChars / cps);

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
            _pending.Add(new Entry
            {
                Speaker = speaker,
                Lines = page,
                Long = lines.Count > 2,
                Wide = lines.Count > BoxLines,
                Duration = Math.Max(0.5, total * share),
                Conversation = request.Conversation || InDialogue,
                Priority = priority,
                Distance = distance,
                Sequence = ++_nextSequence,
            });
        }
    }

    private int CompareEntries(Entry a, Entry b)
    {
        int prio = b.Priority.CompareTo(a.Priority);
        if (prio != 0) return prio;
        int near = Math.Floor(a.Distance / DistanceTieEpsilon).CompareTo(Math.Floor(b.Distance / DistanceTieEpsilon));
        if (near != 0) return near;
        bool aCurrent = CurrentSpeaker.Length > 0 && string.Equals(a.Speaker, CurrentSpeaker, StringComparison.OrdinalIgnoreCase);
        bool bCurrent = CurrentSpeaker.Length > 0 && string.Equals(b.Speaker, CurrentSpeaker, StringComparison.OrdinalIgnoreCase);
        if (aCurrent != bCurrent) return aCurrent ? -1 : 1;
        return a.Sequence.CompareTo(b.Sequence);
    }

    private void Promote()
    {
        if (_pending.Count > 1)
            _pending.Sort(CompareEntries);
        for (int i = 0; i < _pending.Count;)
        {
            var entry = _pending[i];
            if (_active.Exists(a => string.Equals(a.Speaker, entry.Speaker, StringComparison.OrdinalIgnoreCase)))
            {
                i++;
                continue;
            }
            if (_active.Count < _maxActive)
            {
                _active.Add(entry);
                _pending.RemoveAt(i);
                continue;
            }
            int lowestIndex = FindLowestActiveIndex();
            if (lowestIndex >= 0 && entry.Priority > _active[lowestIndex].Priority)
            {
                var evicted = _active[lowestIndex];
                _active[lowestIndex] = entry;
                _pending.RemoveAt(i);
                _pending.Add(evicted);
                _pending.Sort(CompareEntries);
                continue;
            }
            i++;
        }
        CurrentSpeaker = _active.Count > 0 ? _active[0].Speaker : "";
    }

    private int FindLowestActiveIndex()
    {
        int lowest = -1;
        for (int i = 0; i < _active.Count; i++)
            if (lowest < 0 || CompareEntries(_active[i], _active[lowest]) > 0)
                lowest = i;
        return lowest;
    }

    private double AlphaOf(Entry entry)
    {
        if (!double.IsFinite(FadeSeconds) || !(FadeSeconds > 0)) return 1;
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

    public static double RequiredHeight(double minHeight, double contentTop, int lineCount, double lineHeight, double bottomPad, int maxLines = 4)
    {
        int visibleLines = Math.Clamp(lineCount, 0, Math.Max(0, maxLines));
        double needed = contentTop + visibleLines * Math.Max(0, lineHeight) + Math.Max(0, bottomPad);
        return Math.Max(minHeight, needed);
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
