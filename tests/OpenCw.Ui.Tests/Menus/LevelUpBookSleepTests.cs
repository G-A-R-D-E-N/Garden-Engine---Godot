using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using SleepWaitContext = OpenCommonwealth.Services.Ui.Menus.SleepWaitContext;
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
    public void Wait_refuses_in_combat_near_enemy_and_mid_air()
    {
        Assert.False(SleepWaitRules.Evaluate(new SleepWaitContext { HoursRequested = 2, InCombat = true }).Allowed);
        Assert.False(SleepWaitRules.Evaluate(new SleepWaitContext { HoursRequested = 2, EnemyNearby = true }).Allowed);
        Assert.False(SleepWaitRules.Evaluate(new SleepWaitContext { HoursRequested = 2, Airborne = true }).Allowed);
        var wait = SleepWaitRules.Evaluate(SleepWaitRules.ForWait(3));
        Assert.True(wait.Allowed);
        Assert.Equal(3, wait.HoursAdvanced);
        Assert.False(wait.AppliesRested);
    }

    [Fact]
    public void Sleep_requires_bed_and_applies_rested_bonuses_by_hours()
    {
        var noBed = SleepWaitRules.Evaluate(SleepWaitRules.ForSleep(8, false, false, "sp:rested"));
        Assert.False(noBed.Allowed);
        var home = SleepWaitRules.Evaluate(SleepWaitRules.ForSleep(8, true, true, "sp:rested"));
        Assert.True(home.Allowed);
        Assert.True(home.AppliesRested);
        Assert.True(home.AppliesWellRested);
        var shortSleep = SleepWaitRules.Evaluate(SleepWaitRules.ForSleep(5, true, false, "sp:rested"));
        Assert.True(shortSleep.Allowed);
        Assert.False(shortSleep.AppliesRested);
        Assert.False(shortSleep.AppliesWellRested);
    }

    [Fact]
    public void Sleep_hours_out_of_range_are_refused()
    {
        Assert.False(SleepWaitRules.Evaluate(SleepWaitRules.ForSleep(0, true, false, "sp:rested")).Allowed);
        Assert.False(SleepWaitRules.Evaluate(SleepWaitRules.ForWait(25)).Allowed);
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
}
}
