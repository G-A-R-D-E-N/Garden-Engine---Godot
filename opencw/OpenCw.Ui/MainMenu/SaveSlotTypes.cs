using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public enum SaveKind
{
    Manual,
    Quick,
    Auto,
}

public sealed record SaveSlotInfo(string Id, string Name, string Character, int Level, TimeSpan Playtime,
                                  string Location, DateTimeOffset Timestamp, string ThumbnailPath,
                                  SaveKind Kind = SaveKind.Manual, string HostScene = "", bool PlaytimeKnown = true)
{
    public bool Survival { get; init; }

    public bool Modded { get; init; }
}

public enum SaveHealth
{
    Ok,
    Corrupt,
    Obsolete,
}

public interface ISaveSource
{
    IReadOnlyList<SaveSlotInfo> List();

    bool Delete(string id);

    SaveHealth Health(string id) => SaveHealth.Ok;

    // True when an unlisted id still holds files a new save would destroy.
    bool Reserved(string id) => false;
}

public interface ICanSaveQuery
{
    bool CanSave(out string reason);
}

public interface ISaveWriter
{
    ActionResult SaveNew();

    ActionResult Overwrite(string id);

    ActionResult Quicksave();
}

public sealed class SaveWriterGate : ICanSaveQuery
{
    public const string UnavailableText = "Saving isn't available right now.";

    private readonly Func<Func<string, bool>?> _current;

    public SaveWriterGate(Func<Func<string, bool>?> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        _current = current;
    }

    public bool CanSave(out string reason)
    {
        if (OpenCommonwealth.Core.SurvivalGate.SaveRefusal(bedSave: false) is { } refusal)
        {
            reason = refusal;
            return false;
        }
        var ready = _current() is not null;
        reason = ready ? string.Empty : UnavailableText;
        return ready;
    }
}

public static class SaveInfoFile
{
    public const string Suffix = ".info.json";
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };
    private static readonly SearchValues<char> InvalidIdChars = SearchValues.Create("./\\:");
    private static readonly SearchValues<char> InvalidThumbnailChars = SearchValues.Create("/\\:");
    private static readonly SearchValues<char> PathSeparators = SearchValues.Create("/\\");

    public static string FileNameFor(string id) => id + Suffix;

    public static bool IsValidId(string id) =>
        id.Length > 0 && id.AsSpan().IndexOfAny(InvalidIdChars) < 0 && !string.IsNullOrWhiteSpace(id);

    public static string Serialize(SaveSlotInfo info)
    {
        var thumbnail = LeafName(info.ThumbnailPath);
        if (!IsOwnThumbnail(info.Id, thumbnail)) thumbnail = "";
        var values = new Dictionary<string, object>
        {
            ["version"] = 1,
            ["name"] = info.Name,
            ["character"] = info.Character,
            ["level"] = info.Level,
            ["playtimeSeconds"] = info.PlaytimeKnown ? info.Playtime.TotalSeconds : (double?)null,
            ["location"] = info.Location,
            ["hostScene"] = info.HostScene,
            ["timestamp"] = info.Timestamp.ToString("o", CultureInfo.InvariantCulture),
            ["thumbnail"] = thumbnail,
            ["kind"] = info.Kind.ToString().ToLowerInvariant(),
        };
        // Older builds wrote 0 for an unknown time, so a known zero needs its own marker.
        if (info.PlaytimeKnown && info.Playtime == TimeSpan.Zero) values["playtimeKnown"] = true;
        if (info.Survival) values["survival"] = true;
        if (info.Modded) values["modded"] = true;
        return JsonSerializer.Serialize(values, IndentedJson);
    }

    public static SaveSlotInfo? TryParse(string id, string json, string directory)
    {
        if (!IsValidId(id)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var thumbnail = Text(root, "thumbnail", "");
            if (!IsOwnThumbnail(id, thumbnail)) thumbnail = "";
            var playtime = root.TryGetProperty("playtimeSeconds", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var s) && double.IsFinite(s)
                && (s > 0 || s == 0 && root.TryGetProperty("playtimeKnown", out var zero) && zero.ValueKind == JsonValueKind.True)
                ? TimeSpan.FromSeconds(Math.Clamp(s, 0, 1e9))
                : (TimeSpan?)null;
            var level = root.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? Math.Max(n, 0) : 0;
            var stamp = DateTimeOffset.TryParse(Text(root, "timestamp", ""), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t
                : DateTimeOffset.MinValue;
            var kind = Enum.TryParse<SaveKind>(Text(root, "kind", ""), true, out var k) && Enum.IsDefined(k) ? k : SaveKind.Manual;
            var survival = root.TryGetProperty("survival", out var surv) && surv.ValueKind == JsonValueKind.True;
            var modded = root.TryGetProperty("modded", out var mod) && mod.ValueKind == JsonValueKind.True;
            return new SaveSlotInfo(id, Text(root, "name", id), Text(root, "character", ""), level, playtime ?? TimeSpan.Zero,
                Text(root, "location", ""), stamp, thumbnail.Length == 0 ? "" : directory.TrimEnd('/', '\\') + "/" + thumbnail, kind, Text(root, "hostScene", ""), playtime is not null)
            {
                Survival = survival,
                Modded = modded,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool IsOwnThumbnail(string id, string name) =>
        name.Length >= id.Length + 4 && name.StartsWith(id + ".", StringComparison.Ordinal) &&
        name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && name.AsSpan().IndexOfAny(InvalidThumbnailChars) < 0 &&
        !name.Contains("..", StringComparison.Ordinal);

    public static string LeafName(string path)
    {
        var leaf = path[(path.AsSpan().LastIndexOfAny(PathSeparators) + 1)..];
        return leaf.Trim('.').Length == 0 ? "" : leaf;
    }

    private static string Text(JsonElement root, string name, string fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
}

public sealed class SavePreviewDebounce
{
    public const double DelaySeconds = 0.2;

    private string? _pending;
    private double _wait;

    public string? ShownId { get; private set; }

    public void Select(string? id)
    {
        if (id == ShownId && _pending is null)
            return;
        ShownId = null;
        _pending = id;
        _wait = 0;
    }

    public bool Tick(double dt)
    {
        if (_pending is null || !double.IsFinite(dt) || dt <= 0)
            return false;
        _wait += dt;
        return _wait >= DelaySeconds && Flush();
    }

    public bool Flush()
    {
        if (_pending is null)
            return false;
        ShownId = _pending;
        _pending = null;
        return true;
    }
}

public sealed class InMemorySaveStore : ISaveSource, ISaveWriter
{
    public const string QuicksaveId = "quicksave";

    private readonly List<SaveSlotInfo> _slots;
    private readonly Func<DateTimeOffset> _clock;

    public InMemorySaveStore(IEnumerable<SaveSlotInfo>? slots = null, Func<DateTimeOffset>? clock = null)
    {
        _slots = slots?.ToList() ?? new List<SaveSlotInfo>();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string? FailNext { get; set; }

    public int WriteCount { get; private set; }

    public IReadOnlyList<SaveSlotInfo> List() => _slots.ToList();

    public bool Delete(string id) => _slots.RemoveAll(slot => slot.Id == id) > 0;

    public ActionResult SaveNew()
    {
        if (Failure() is { } failed) return failed;
        var number = 1;
        while (_slots.Any(slot => slot.Id == "save_" + number)) number++;
        _slots.Add(Fresh("save_" + number, "Save " + number, SaveKind.Manual));
        return Wrote();
    }

    public ActionResult Overwrite(string id)
    {
        if (Failure() is { } failed) return failed;
        var index = _slots.FindIndex(slot => slot.Id == id);
        if (index < 0) return new ActionResult(false, "That save is gone.");
        _slots[index] = _slots[index] with { Timestamp = _clock() };
        return Wrote();
    }

    public ActionResult Quicksave()
    {
        if (Failure() is { } failed) return failed;
        _slots.RemoveAll(slot => slot.Id == QuicksaveId);
        _slots.Add(Fresh(QuicksaveId, "Quick save", SaveKind.Quick));
        return Wrote();
    }

    private ActionResult? Failure()
    {
        if (FailNext is null) return null;
        var reason = FailNext;
        FailNext = null;
        return new ActionResult(false, reason);
    }

    private ActionResult Wrote()
    {
        WriteCount++;
        return new ActionResult(true);
    }

    private SaveSlotInfo Fresh(string id, string name, SaveKind kind) =>
        new(id, name, "Character", 1, TimeSpan.Zero, string.Empty, _clock(), string.Empty, kind);
}

public sealed class SettableCanSave : ICanSaveQuery
{
    public bool Allowed { get; set; } = true;

    public string Reason { get; set; } = string.Empty;

    public bool CanSave(out string reason)
    {
        reason = Allowed ? string.Empty : Reason;
        return Allowed;
    }
}

public sealed class NamedSaveWriter : ISaveWriter
{
    public const string QuicksaveId = "quicksave";
    public const string GoneText = "That save is gone.";
    public const string FailedText = "That didn't work.";

    private readonly ISaveSource _saves;
    private readonly Func<string, bool> _write;

    public NamedSaveWriter(ISaveSource saves, Func<string, bool> write)
    {
        ArgumentNullException.ThrowIfNull(saves);
        ArgumentNullException.ThrowIfNull(write);
        _saves = saves;
        _write = write;
    }

    public ActionResult SaveNew()
    {
        var taken = _saves.List().Select(slot => slot.Id).ToHashSet(StringComparer.Ordinal);
        var number = 1;
        while (taken.Contains("save_" + number) || _saves.Reserved("save_" + number)) number++;
        return Write("save_" + number);
    }

    public ActionResult Overwrite(string id) =>
        _saves.List().Any(slot => slot.Id == id) ? Write(id) : new ActionResult(false, GoneText);

    public ActionResult Quicksave() => Write(QuicksaveId);

    private ActionResult Write(string id)
    {
        try
        {
            return _write(id) ? new ActionResult(true) : new ActionResult(false, FailedText);
        }
        catch (Exception e) when (e is InvalidOperationException or System.IO.IOException)
        {
            return new ActionResult(false, FailedText);
        }
    }
}

public sealed class SavePlayClock
{
    private TimeSpan _playBase;
    private long _playMark;
    private bool _playKnown = true;
    private string? _unknownDirectory;
    private string? _unknownSlot;

    public SavePlayClock(long nowMs = 0) => _playMark = nowMs;

    public bool IsKnown => _playKnown;

    public SavePlayClock Clone() => (SavePlayClock)MemberwiseClone();

    public void Reset(long nowMs) => Start(TimeSpan.Zero, nowMs);

    public TimeSpan? Elapsed(long nowMs) =>
        _playKnown ? _playBase + TimeSpan.FromMilliseconds(Math.Max(0L, nowMs - _playMark)) : null;

    public bool Restore(string directory, string slot, TimeSpan? loadedPlaytime, long nowMs)
    {
        if (loadedPlaytime is { } playtime)
        {
            Start(playtime, nowMs);
            return true;
        }
        _playKnown = false;
        _unknownDirectory = NormalizeDirectory(directory);
        _unknownSlot = slot;
        return false;
    }

    public TimeSpan? ResolveForWrite(string directory, string slot, long nowMs, Func<TimeSpan?> readExistingPlaytime)
    {
        if (Elapsed(nowMs) is { } elapsed)
            return elapsed;
        if (string.Equals(_unknownSlot, slot, StringComparison.Ordinal)
            && string.Equals(_unknownDirectory, NormalizeDirectory(directory), StringComparison.Ordinal))
            return readExistingPlaytime();
        return null;
    }

    private void Start(TimeSpan carried, long nowMs)
    {
        _playBase = carried;
        _playMark = nowMs;
        _playKnown = true;
        _unknownDirectory = null;
        _unknownSlot = null;
    }

    private static string NormalizeDirectory(string directory) => directory.TrimEnd('/', '\\');
}
