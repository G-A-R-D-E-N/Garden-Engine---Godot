using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCw.Ui.Tests;
using Xunit;

namespace OpenCw.Ui.Tests.Menus
{
public sealed class LevelUpBookSleepTests
{
    private static FakeRecordReader ReaderWithBook(int flags, bool withTeach)
    {
        var reader = new FakeRecordReader();
        var book = reader.Add("000001:a.esm", "BOOK", "BookPerk", "Perk book");
        book.Scalars["BOOK\\Flags"] = flags.ToString();
        book.Scalars["DESC"] = "Learn something.";
        if (withTeach)
            book.Scalars["BOOK\\Teaches"] = "000002:a.esm";
        reader.Add("000002:a.esm", "PERK", "PerkOne", "Perk One");
        return reader;
    }

    private static FakeRecordReader ReaderWithGmst(string? baseValue, string? bump, string? exponent)
    {
        var reader = new FakeRecordReader();
        var id = 0;
        void Add(string? value, string editorId, string path)
        {
            if (value is null)
                return;
            var key = $"00000{++id}:a.esm";
            reader.Add(key, "GMST", editorId).Scalars[path] = value;
        }
        Add(baseValue, XpCurve.BaseSetting, GmstSettingsPath("Integer"));
        Add(bump, XpCurve.BumpSetting, GmstSettingsPath("Integer"));
        Add(exponent, XpCurve.ExponentSetting, GmstSettingsPath("Float"));
        return reader;
    }

    private static string GmstSettingsPath(string kind) => $"GMST\\{kind}Value";

    [Fact]
    public void Book_reads_desc_flags_and_teaches_perk_link()
    {
        var reader = ReaderWithBook(BookRecordReader.PerkMask ?? 0, true);
        var book = BookRecordReader.Read(reader, "000001:a.esm");
        Assert.NotNull(book);
        Assert.Equal("Learn something.", book.Text);
        Assert.Equal(BookTeachKind.Perk, book.Teaches);
        Assert.Equal("000002:a.esm", book.TeachKey);
        Assert.False(book.CannotBeTaken);
    }

    [Fact]
    public void Book_flags_without_link_grant_nothing()
    {
        var reader = ReaderWithBook(BookRecordReader.PerkMask ?? 0, false);
        var book = BookRecordReader.Read(reader, "000001:a.esm");
        Assert.NotNull(book);
        Assert.False(book.TeachesAnything);
    }

    [Fact]
    public void An_unresolved_book_flag_is_reported_on_every_read_not_only_the_first()
    {
        BookRecordReader.TakeUnresolvedFlags();
        var reader = ReaderWithBook(BookRecordReader.PerkMask ?? 0, true);
        _ = BookRecordReader.Read(reader, "000001:a.esm");
        var first = BookRecordReader.TakeUnresolvedFlags();
        if (first.Count == 0)
            return;
        _ = BookRecordReader.Read(reader, "000001:a.esm");
        var second = BookRecordReader.TakeUnresolvedFlags();
        Assert.NotEmpty(second);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Ledger_grants_a_teach_exactly_once()
    {
        var book = BookRecordReader.Read(ReaderWithBook(BookRecordReader.PerkMask ?? 0, true), "000001:a.esm")!;
        var ledger = new BookReadLedger();
        Assert.True(ledger.TryGrant(book, out var first));
        Assert.Equal("000002:a.esm", first);
        Assert.False(ledger.TryGrant(book, out _));
        Assert.True(ledger.WasRead(book.Key));
        Assert.Equal(1, ledger.Count);
    }

    [Fact]
    public void Non_book_records_and_missing_books_are_rejected()
    {
        var reader = new FakeRecordReader();
        reader.Add("000003:a.esm", "WEAP", "Wep", "Weapon");
        Assert.Null(BookRecordReader.Read(reader, "000003:a.esm"));
        Assert.Null(BookRecordReader.Read(reader, "000099:a.esm"));
    }

    [Fact]
    public void Xp_curve_reads_gmst_and_falls_back_when_absent()
    {
        var reader = ReaderWithGmst("120", "25", "1.5");
        var curve = XpCurve.Read(reader);
        Assert.Equal(120, curve.Base);
        Assert.Equal(25, curve.Bump);
        Assert.Equal(1.5, curve.Exponent, 3);
        var missing = XpCurve.Read(new FakeRecordReader());
        Assert.Equal(XpCurve.Default, missing);
    }

    [Fact]
    public void Xp_curve_rejects_invalid_declared_values()
    {
        Assert.Equal(XpCurve.Default, XpCurve.Read(ReaderWithGmst("0", "10", null)));
        Assert.Equal(XpCurve.Default, XpCurve.Read(ReaderWithGmst("100", "-1", null)));
        Assert.Equal(XpCurve.Default, XpCurve.Read(ReaderWithGmst("x", "10", null)));
    }

    [Fact]
    public void Book_notifications_cover_spell_perk_and_skill_books()
    {
        var reader = new FakeRecordReader();
        reader.Add("000101:a.esm", "GMST", "sSpellAdded").Scalars["GMST\\StringValue"] = "Spell Learned";
        reader.Add("000102:a.esm", "GMST", "sAlreadyKnown").Scalars["GMST\\StringValue"] = "Already know";
        reader.Add("000201:a.esm", "SPEL", "Fireball", "Fireball");
        var spellBook = reader.Add("000301:a.esm", "BOOK", "Tome1", "Tome 1");
        spellBook.Scalars["BOOK\\Teaches"] = "000201:a.esm";
        var spellBook2 = reader.Add("000302:a.esm", "BOOK", "Tome2", "Tome 2");
        spellBook2.Scalars["BOOK\\Teaches"] = "000201:a.esm";
        var perk = reader.Add("000202:a.esm", "PERK", "MagPerk", "Astoundingly Awesome");
        perk.Scalars["DESC"] = "+5% damage";
        var magBook = reader.Add("000303:a.esm", "BOOK", "Mag1", "Mag 1");
        magBook.Scalars["BOOK\\Teaches"] = "000202:a.esm";
        reader.Add("000203:a.esm", "AVIF", "Strength", "Strength");
        var skillBook = reader.Add("000304:a.esm", "BOOK", "Skill1", "Skill 1");
        skillBook.Scalars["BOOK\\Teaches"] = "000203:a.esm";

        var ledger = new BookReadLedger();
        var knownSpells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var avTotal = 0.0;
        var callbacks = new BookReadCallbacks(
            GrantPerk: _ => true,
            GrantSpell: s => knownSpells.Add(s) ? SpellGrantResult.Added : SpellGrantResult.AlreadyKnown,
            ModActorValue: (_, delta) => { avTotal += delta; return true; });

        var unavailable = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000301:a.esm")!, ledger, new BookReadCallbacks());
        Assert.False(unavailable.Granted);
        Assert.False(unavailable.AlreadyKnown);
        Assert.Null(unavailable.NotificationText);
        Assert.False(ledger.WasRead("000301:a.esm"));

        var learned = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000301:a.esm")!, ledger, callbacks);
        Assert.True(learned.Granted);
        Assert.Equal("Spell Learned: Fireball", learned.NotificationText);
        Assert.Equal(BookReadNotifications.SpellLearnedSound, learned.SoundEditorId);

        var known = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000302:a.esm")!, ledger, callbacks);
        Assert.False(known.Granted);
        Assert.True(known.AlreadyKnown);
        Assert.Equal("Already know Fireball", known.NotificationText);
        Assert.Null(known.SoundEditorId);

        var mag = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000303:a.esm")!, ledger, callbacks);
        Assert.True(mag.Granted);
        Assert.Equal("Astoundingly Awesome: +5% damage", mag.NotificationText);

        var skillRec = BookRecordReader.Read(reader, "000304:a.esm")!;
        Assert.Equal(BookTeachKind.Skill, skillRec.Teaches);
        Assert.False(BookReadNotifications.Evaluate(reader, skillRec, ledger, new BookReadCallbacks()).Granted);
        Assert.False(ledger.DoesNotTeach("000304:a.esm"));
        var skill = BookReadNotifications.Evaluate(reader, skillRec, ledger, callbacks);
        Assert.True(skill.Granted);
        Assert.Null(skill.NotificationText);
        Assert.Null(skill.SoundEditorId);
        Assert.Equal(1.0, avTotal);
        Assert.True(ledger.DoesNotTeach("000304:a.esm"));
        Assert.False(BookReadNotifications.Evaluate(reader, skillRec, ledger, callbacks).Granted);
        Assert.Equal(1.0, avTotal);
    }

    [Fact]
    public void Skill_book_shows_no_message()
    {
        var reader = new FakeRecordReader();
        reader.Add("000203:a.esm", "AVIF", "Strength", "Strength");
        reader.Add("000304:a.esm", "BOOK", "Skill1", "Skill 1").Scalars["BOOK\\Teaches"] = "000203:a.esm";

        var outcome = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000304:a.esm")!, new BookReadLedger(),
            new BookReadCallbacks(ModActorValue: (_, _) => true));

        Assert.True(outcome.Granted);
        Assert.Null(outcome.NotificationText);
        Assert.Equal("000203:a.esm", outcome.TaughtKey);
    }

    [Fact]
    public void Skill_book_amount_goes_through_the_perk_bonus()
    {
        var reader = new FakeRecordReader();
        reader.Add("000203:a.esm", "AVIF", "Strength", "Strength");
        reader.Add("000304:a.esm", "BOOK", "Skill1", "Skill 1").Scalars["BOOK\\Teaches"] = "000203:a.esm";
        var applied = 0.0;

        var outcome = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000304:a.esm")!, new BookReadLedger(),
            new BookReadCallbacks(
                ModActorValue: (_, delta) => { applied = delta; return true; },
                BookActorValueBonus: amount => amount + 1.0));

        Assert.Equal(2.0, applied);
        Assert.Equal(2.0, outcome.ActorValueBonus);
    }

    [Fact]
    public void Spell_book_messages_use_engine_defaults_without_game_settings()
    {
        var reader = new FakeRecordReader();
        reader.Add("000201:a.esm", "SPEL", "Fireball", "Fireball");
        reader.Add("000301:a.esm", "BOOK", "Tome1", "Tome 1").Scalars["BOOK\\Teaches"] = "000201:a.esm";
        reader.Add("000302:a.esm", "BOOK", "Tome2", "Tome 2").Scalars["BOOK\\Teaches"] = "000201:a.esm";

        var learned = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000301:a.esm")!, new BookReadLedger(),
            new BookReadCallbacks(GrantSpell: _ => SpellGrantResult.Added));
        var known = BookReadNotifications.Evaluate(reader, BookRecordReader.Read(reader, "000302:a.esm")!, new BookReadLedger(),
            new BookReadCallbacks(GrantSpell: _ => SpellGrantResult.AlreadyKnown));

        Assert.Equal("New Spell Learned: Fireball", learned.NotificationText);
        Assert.Equal("You already know Fireball", known.NotificationText);
    }

    [Fact]
    public void Perk_magazine_uses_featured_item_message_and_records_magazine_stat()
    {
        var reader = new FakeRecordReader();
        reader.Add("000202:a.esm", "PERK", "MagPerk", "Awesome Perk").Scalars["DESC"] = "Old desc";
        reader.Add("000401:a.esm", "MESG", "MagBanner", "Astoundingly Awesome #1").Scalars["DESC"] = "Deal +5% damage at night.";
        reader.Add("000303:a.esm", "BOOK", "Mag1", "Mag 1").Scalars["BOOK\\Teaches"] = "000202:a.esm";
        var book = BookRecordReader.Read(reader, "000303:a.esm")! with { FeaturedItemMessage = "000401:a.esm" };
        int magazinesRecorded = 0;

        var outcome = BookReadNotifications.Evaluate(
            reader,
            book,
            new BookReadLedger(),
            new BookReadCallbacks(
                GrantPerk: _ => true,
                RecordMagazine: () => { magazinesRecorded++; return true; }));

        Assert.True(outcome.Granted);
        Assert.Equal(1, magazinesRecorded);
        Assert.Equal("000401:a.esm", outcome.FeaturedItemMessage);
        Assert.Equal("Astoundingly Awesome #1: Deal +5% damage at night.", outcome.NotificationText);
    }
}
}
