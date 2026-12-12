using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Menus
{

public enum BookTeachKind
{
    None,
    Spell,
    Perk,
}

public sealed record BookRecord(string Key, string Name, string Text, int Flags, BookTeachKind Teaches, string? TeachKey)
{
    public const string Signature = "BOOK";
    public const string DescriptionPath = "BOOK\\Description";
    public const string TextPath = "BOOK\\Text";
    public const string FlagsPath = "BOOK\\Flags";
    public const string DataPath = "BOOK\\DNAM";
    public const string TeachPath = "BOOK\\Teaches";
    public const string SpelPath = "SPEL\\MagicEffects";
    public const string EffectPath = "SPEL\\Effect";

    public bool CannotBeTaken => BookRecordReader.CannotBeTakenMask is { } mask && (Flags & mask) != 0;

    public bool TeachesAnything => Teaches != BookTeachKind.None && !string.IsNullOrWhiteSpace(TeachKey);
}

public static class BookRecordReader
{
    public const string SpellFlagName = "Add Spell";
    public const string PerkFlagName = "Add Perk";
    public const string CannotBeTakenFlagName = "Can't be Taken";

    public static int? SpellMask => Mask(BookRecord.FlagsPath, SpellFlagName);
    public static int? PerkMask => Mask(BookRecord.FlagsPath, PerkFlagName);
    public static int? CannotBeTakenMask => Mask(BookRecord.FlagsPath, CannotBeTakenFlagName);

    public static BookRecord? Read(IRecordReader reader, string bookKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(bookKey) || !string.Equals(reader.Signature(bookKey), BookRecord.Signature, StringComparison.Ordinal))
            return null;
        var flags = ReadFlags(reader, bookKey);
        var teachKey = ReadTeachKey(reader, bookKey);
        var kind = KindOf(reader, flags, teachKey);
        var name = reader.Name(bookKey) is { Length: > 0 } found ? found : reader.EditorId(bookKey) ?? bookKey;
        var text = reader.Description(bookKey) ?? reader.Text(bookKey, BookRecord.DescriptionPath) ?? reader.Scalar(bookKey, BookRecord.TextPath) ?? string.Empty;
        return new BookRecord(bookKey, name, text.TrimEnd('\0'), flags, kind, teachKey);
    }

    private static int ReadFlags(IRecordReader reader, string bookKey) =>
        int.TryParse(reader.Scalar(bookKey, BookRecord.FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags) ? flags : 0;

    private static string? ReadTeachKey(IRecordReader reader, string bookKey) =>
        RecordRows.Link(reader, bookKey, BookRecord.TeachPath);

    private static BookTeachKind KindOf(IRecordReader reader, int flags, string? teachKey)
    {
        if (SpellMask is { } spellMask && (flags & spellMask) != 0)
            return BookTeachKind.Spell;
        if (PerkMask is { } perkMask && (flags & perkMask) != 0)
            return BookTeachKind.Perk;
        if (string.IsNullOrWhiteSpace(teachKey))
            return BookTeachKind.None;
        var signature = reader.Signature(teachKey);
        if (string.Equals(signature, "SPEL", StringComparison.Ordinal))
            return BookTeachKind.Spell;
        if (string.Equals(signature, "PERK", StringComparison.Ordinal))
            return BookTeachKind.Perk;
        return BookTeachKind.None;
    }

    private sealed record MaskEntry(int? Mask, string? Miss);

    private static readonly Dictionary<string, MaskEntry> MaskCache = new(StringComparer.Ordinal);
    private static readonly List<string> Unresolved = new();

    public static IReadOnlyList<string> TakeUnresolvedFlags()
    {
        lock (MaskCache)
        {
            var names = Unresolved.ToArray();
            Unresolved.Clear();
            return names;
        }
    }

    private static int? Mask(string path, string flagName)
    {
        var cacheKey = $"{BookRecord.Signature}\\{path}\\{flagName}";
        lock (MaskCache)
        {
            if (MaskCache.TryGetValue(cacheKey, out var cached))
            {
                ReportMiss(cached.Miss);
                return cached.Mask;
            }
            int? mask = null;
            string? miss = null;
            try
            {
                mask = Radicle.Interop.RecordFieldSchemaEx.ValueOf(BookRecord.Signature, path, flagName) is { } value ? checked((int)value) : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                miss = $"{path} \"{flagName}\" ({ex.Message})";
            }
            if (mask is null && miss is null)
                miss = $"{path} \"{flagName}\" (Radicle defines no such bit for {BookRecord.Signature})";
            MaskCache[cacheKey] = new MaskEntry(mask, miss);
            ReportMiss(miss);
            return mask;
        }
    }

    private static void ReportMiss(string? miss)
    {
        if (miss is null || Unresolved.Contains(miss))
            return;
        Unresolved.Add(miss);
    }
}

public sealed class BookReadLedger
{
    public const string SectionName = "player.books.json";

    private readonly HashSet<string> _read = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _read.Count;

    public bool IsEmpty => _read.Count == 0;

    public IReadOnlyList<string> ReadBooks => _read.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    public bool WasRead(string bookKey) => !string.IsNullOrWhiteSpace(bookKey) && _read.Contains(bookKey.Trim());

    public bool TryGrant(BookRecord book, out string grantedKey)
    {
        ArgumentNullException.ThrowIfNull(book);
        grantedKey = string.Empty;
        if (!book.TeachesAnything || string.IsNullOrWhiteSpace(book.TeachKey))
            return false;
        if (!_read.Add(book.Key.Trim()))
            return false;
        grantedKey = book.TeachKey;
        return true;
    }

    public bool NoteRead(string bookKey)
    {
        if (string.IsNullOrWhiteSpace(bookKey))
            return false;
        return _read.Add(bookKey.Trim());
    }

    public void Clear() => _read.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_read.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(ReadBooks.Select(key => (JsonNode)new JsonObject { ["book"] = key }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("read books are not a list"))
                {
                    var book = node?["book"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(book)) throw new FormatException("read book row is malformed");
                    held.Add(book.Trim());
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("read books are malformed", ex); }
        }
        _read.Clear();
        foreach (var book in held) _read.Add(book);
    }
}

public sealed record SleepWaitContext
{
    public WaitMode Mode { get; init; } = WaitMode.Wait;

    public int HoursRequested { get; init; } = 1;

    public bool InCombat { get; init; }

    public bool EnemyNearby { get; init; }

    public bool Airborne { get; init; }

    public bool AtBed { get; init; }

    public bool IsHomeBed { get; init; }

    public string? RestedSpellKey { get; init; }
}

public sealed record SleepWaitResult(bool Allowed, string Reason, int HoursAdvanced, bool AppliesRested, bool AppliesWellRested, WaitMode Mode);

public static class SleepWaitRules
{
    public const int MinHours = 1;
    public const int MaxHours = 24;
    public const int RestedMinHours = 6;
    public const int WellRestedMinHours = 8;

    public const string CombatReason = "Cannot sleep or wait during combat";
    public const string EnemyNearbyReason = "An enemy is nearby";
    public const string AirborneReason = "Cannot sleep or wait while airborne";
    public const string BedReason = "Sleeping requires a bed";
    public const string HoursReason = "Hours must be between 1 and 24";

    public static SleepWaitResult Evaluate(SleepWaitContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var refused = RefusalReason(context);
        if (refused is not null)
            return new SleepWaitResult(false, refused, 0, false, false, context.Mode);
        var hours = Math.Clamp(context.HoursRequested, MinHours, MaxHours);
        var rested = context.Mode == WaitMode.Sleep && context.AtBed && hours >= RestedMinHours && !string.IsNullOrWhiteSpace(context.RestedSpellKey);
        var wellRested = rested && context.IsHomeBed && hours >= WellRestedMinHours;
        return new SleepWaitResult(true, string.Empty, hours, rested, wellRested, context.Mode);
    }

    private static string? RefusalReason(SleepWaitContext context)
    {
        if (context.HoursRequested < MinHours || context.HoursRequested > MaxHours)
            return HoursReason;
        if (context.InCombat)
            return CombatReason;
        if (context.EnemyNearby)
            return EnemyNearbyReason;
        if (context.Airborne)
            return AirborneReason;
        if (context.Mode == WaitMode.Sleep && !context.AtBed)
            return BedReason;
        return null;
    }

    public static SleepWaitContext ForWait(int hours) => new() { Mode = WaitMode.Wait, HoursRequested = hours };

    public static SleepWaitContext ForSleep(int hours, bool atBed, bool isHomeBed, string? restedSpellKey) => new()
    {
        Mode = WaitMode.Sleep,
        HoursRequested = hours,
        AtBed = atBed,
        IsHomeBed = isHomeBed,
        RestedSpellKey = restedSpellKey,
    };
}

public sealed record RestedSpell(string SpellKey, IReadOnlyList<string> EffectKeys, IReadOnlyList<string> EffectEditorIds);

public static class RestedSpellResolver
{
    public static RestedSpell? Resolve(IRecordReader reader, string? spellKey = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(spellKey) || reader.Signature(spellKey) is not "SPEL") return null;
        var effects = EffectKeys(reader, spellKey);
        if (effects.Count == 0) return null;
        var editorIds = effects.Select(effect => reader.EditorId(effect)).OfType<string>().Where(id => id.Length > 0).ToArray();
        return new RestedSpell(spellKey, effects, editorIds);
    }

    public static IReadOnlyList<string> EffectKeys(IRecordReader reader, string spellKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var linked = reader.FormLinks(spellKey, "EFID").Where(link => !string.IsNullOrWhiteSpace(link)).ToArray();
        if (linked.Length > 0) return linked;
        var listed = reader.List(spellKey, BookRecord.SpelPath) ?? reader.List(spellKey, BookRecord.EffectPath) ?? [];
        return listed.Select(RecordRows.Format).OfType<string>().ToArray();
    }
}
}
