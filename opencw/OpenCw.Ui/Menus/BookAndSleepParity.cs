using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Menus
{

public enum BookTeachKind
{
    None,
    Spell,
    Perk,
    Skill,
}

public sealed record BookRecord(string Key, string Name, string Text, int Flags, BookTeachKind Teaches, string? TeachKey, string? FeaturedItemMessage = null)
{
    public const string Signature = "BOOK";
    public const string DescriptionPath = "BOOK\\Description";
    public const string FlagsPath = "BOOK\\Flags";
    public const string TeachPath = "BOOK\\Teaches";

    public bool CannotBeTaken => BookRecordReader.CannotBeTakenMask is { } mask && (Flags & mask) != 0;

    public bool TeachesAnything => Teaches != BookTeachKind.None && !string.IsNullOrWhiteSpace(TeachKey);
}

public static class BookRecordReader
{
    public const string SkillFlagName = "Advance Actor Value";
    public const string SpellFlagName = "Add Spell";
    public const string PerkFlagName = "Add Perk";
    public const string CannotBeTakenFlagName = "Can't be Taken";

    public static int? SkillMask => Mask(BookRecord.FlagsPath, SkillFlagName);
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
        var text = reader.Description(bookKey) ?? reader.Text(bookKey, BookRecord.DescriptionPath) ?? string.Empty;
        return new BookRecord(bookKey, name, text.TrimEnd('\0'), flags, kind, teachKey);
    }

    private static int ReadFlags(IRecordReader reader, string bookKey) =>
        int.TryParse(reader.Scalar(bookKey, BookRecord.FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags) ? flags : 0;

    private static string? ReadTeachKey(IRecordReader reader, string bookKey) =>
        RecordRows.Link(reader, bookKey, BookRecord.TeachPath);

    private static BookTeachKind KindOf(IRecordReader reader, int flags, string? teachKey)
    {
        if (SkillMask is { } skillMask && (flags & skillMask) != 0)
            return BookTeachKind.Skill;
        if (SpellMask is { } spellMask && (flags & spellMask) != 0)
            return BookTeachKind.Spell;
        if (PerkMask is { } perkMask && (flags & perkMask) != 0)
            return BookTeachKind.Perk;
        if (string.IsNullOrWhiteSpace(teachKey))
            return BookTeachKind.None;
        var signature = reader.Signature(teachKey);
        if (string.Equals(signature, "AVIF", StringComparison.Ordinal))
            return BookTeachKind.Skill;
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
    private readonly HashSet<string> _doesNotTeach = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _read.Count;

    public bool IsEmpty => _read.Count == 0;

    public IReadOnlyList<string> ReadBooks => _read.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    public bool WasRead(string bookKey) => !string.IsNullOrWhiteSpace(bookKey) && _read.Contains(bookKey.Trim());

    public bool DoesNotTeach(string bookKey) => !string.IsNullOrWhiteSpace(bookKey) && _doesNotTeach.Contains(bookKey.Trim());

    public bool SetDoesNotTeach(string bookKey)
    {
        if (string.IsNullOrWhiteSpace(bookKey))
            return false;
        var trimmed = bookKey.Trim();
        _read.Add(trimmed);
        return _doesNotTeach.Add(trimmed);
    }

    public bool TryGrant(BookRecord book, out string grantedKey)
    {
        ArgumentNullException.ThrowIfNull(book);
        grantedKey = string.Empty;
        if (!book.TeachesAnything || string.IsNullOrWhiteSpace(book.Key) || string.IsNullOrWhiteSpace(book.TeachKey))
            return false;
        if (DoesNotTeach(book.Key) || !_read.Add(book.Key.Trim()))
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

    public void Clear()
    {
        _read.Clear();
        _doesNotTeach.Clear();
    }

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
        _doesNotTeach.Clear();
        foreach (var book in held) _read.Add(book);
    }
}

public enum SpellGrantResult
{
    Unavailable,
    Added,
    AlreadyKnown,
}

public sealed record BookReadCallbacks(
    Func<string, bool>? GrantPerk = null,
    Func<string, SpellGrantResult>? GrantSpell = null,
    Func<string, double, bool>? ModActorValue = null,
    Func<double, double>? BookActorValueBonus = null,
    Func<bool>? RecordMagazine = null);

public sealed record BookReadOutcome(
    BookRecord Book,
    bool Granted,
    bool AlreadyKnown,
    string? NotificationText,
    string? SoundEditorId,
    string? TaughtKey,
    double ActorValueBonus,
    string? FeaturedItemMessage = null);

public static class BookReadNotifications
{
    public const string SpellAddedSetting = "sSpellAdded";
    public const string AlreadyKnownSetting = "sAlreadyKnown";
    public const string SpellLearnedSound = "UISpellLearned";
    public const string DefaultSpellAddedText = "New Spell Learned";
    public const string DefaultAlreadyKnownText = "You already know";
    public const double DefaultSkillBookBonus = 1.0;

    public static BookReadOutcome Evaluate(IRecordReader reader, BookRecord book, BookReadLedger ledger, BookReadCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(callbacks);

        if (!book.TeachesAnything || string.IsNullOrWhiteSpace(book.TeachKey))
            return None(book);
        if (ledger.WasRead(book.Key) || ledger.DoesNotTeach(book.Key))
            return None(book);

        return book.Teaches switch
        {
            BookTeachKind.Skill => ApplySkill(book, ledger, callbacks),
            BookTeachKind.Spell => ApplySpell(reader, book, ledger, callbacks),
            BookTeachKind.Perk => ApplyPerk(reader, book, ledger, callbacks),
            _ => None(book),
        };
    }

    private static BookReadOutcome ApplySkill(BookRecord book, BookReadLedger ledger, BookReadCallbacks callbacks)
    {
        var teachKey = book.TeachKey!;
        if (callbacks.ModActorValue is not { } modify)
            return None(book);
        var bonus = callbacks.BookActorValueBonus?.Invoke(DefaultSkillBookBonus) ?? DefaultSkillBookBonus;
        if (!modify(teachKey, bonus))
            return None(book);
        ledger.SetDoesNotTeach(book.Key);
        return new BookReadOutcome(book, true, false, null, null, teachKey, bonus);
    }

    private static BookReadOutcome ApplySpell(IRecordReader reader, BookRecord book, BookReadLedger ledger, BookReadCallbacks callbacks)
    {
        var teachKey = book.TeachKey!;
        var status = callbacks.GrantSpell?.Invoke(teachKey) ?? SpellGrantResult.Unavailable;
        if (status == SpellGrantResult.Unavailable)
            return None(book);
        ledger.NoteRead(book.Key);
        var spellName = LabelOf(reader, teachKey);
        if (status == SpellGrantResult.Added)
        {
            var prefix = GmstString(reader, SpellAddedSetting, DefaultSpellAddedText);
            return new BookReadOutcome(book, true, false, $"{prefix}: {spellName}", SpellLearnedSound, teachKey, 0);
        }
        var known = GmstString(reader, AlreadyKnownSetting, DefaultAlreadyKnownText);
        return new BookReadOutcome(book, false, true, $"{known} {spellName}", null, teachKey, 0);
    }

    private static BookReadOutcome ApplyPerk(IRecordReader reader, BookRecord book, BookReadLedger ledger, BookReadCallbacks callbacks)
    {
        var teachKey = book.TeachKey!;
        var added = callbacks.GrantPerk?.Invoke(teachKey) == true;
        ledger.NoteRead(book.Key);
        if (!added)
            return new BookReadOutcome(book, false, true, null, null, teachKey, 0);
        callbacks.RecordMagazine?.Invoke();
        var featuredText = FeaturedMessageText(reader, book.FeaturedItemMessage);
        if (featuredText is not null)
            return new BookReadOutcome(book, true, false, featuredText, null, teachKey, 0, book.FeaturedItemMessage);
        var perkName = LabelOf(reader, teachKey);
        var desc = reader.Description(teachKey)?.Trim();
        var text = !string.IsNullOrWhiteSpace(desc) ? $"{perkName}: {desc}" : perkName;
        return new BookReadOutcome(book, true, false, text, null, teachKey, 0, book.FeaturedItemMessage);
    }

    private static string? FeaturedMessageText(IRecordReader reader, string? messageKey)
    {
        if (string.IsNullOrWhiteSpace(messageKey))
            return null;
        var title = SceneRecordReads.MessageTitle(reader, messageKey);
        var body = reader.Description(messageKey)?.TrimEnd('\0').Trim();
        if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(body))
            return $"{title}: {body}";
        if (!string.IsNullOrWhiteSpace(body))
            return body;
        return title;
    }

    private static BookReadOutcome None(BookRecord book) => new(book, false, false, null, null, null, 0);

    private static string LabelOf(IRecordReader reader, string key) =>
        reader.Name(key) is { Length: > 0 } name ? name : reader.EditorId(key) ?? key;

    private static string GmstString(IRecordReader reader, string editorId, string fallback)
    {
        var id = reader.FindEditorId(editorId, GmstSettings.Signature);
        var value = id is null ? null : reader.Scalar(id, GmstSettings.StringPath) ?? reader.Text(id, GmstSettings.StringPath);
        return !string.IsNullOrWhiteSpace(value) ? value.TrimEnd('\0') : fallback;
    }
}
}
