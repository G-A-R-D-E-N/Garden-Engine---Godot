using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{
public sealed class CompanionAffinityTests
{
    const string Ann = "00AA:A.esm";
    const string Base = "000A:A.esm";
    const string Perk = "000B:A.esm";

    static CompanionAffinityThresholds Thresholds(float hatred = -100f, float disdain = -25f, float admiration = 25f, float infatuation = 100f) =>
        new(hatred, disdain, admiration, infatuation);

    [Theory]
    [InlineData(-101f, CompanionAffinityTier.Hatred)]
    [InlineData(-100f, CompanionAffinityTier.Disdain)]
    [InlineData(-26f, CompanionAffinityTier.Disdain)]
    [InlineData(-25f, CompanionAffinityTier.Neutral)]
    [InlineData(0f, CompanionAffinityTier.Neutral)]
    [InlineData(24f, CompanionAffinityTier.Neutral)]
    [InlineData(25f, CompanionAffinityTier.Admiration)]
    [InlineData(99f, CompanionAffinityTier.Admiration)]
    [InlineData(100f, CompanionAffinityTier.Infatuation)]
    [InlineData(float.NaN, CompanionAffinityTier.Hatred)]
    public void TierOfUsesRecordThresholds(float value, CompanionAffinityTier expected) =>
        Assert.Equal(expected, Thresholds().TierOf(value));

    [Fact]
    public void NonAscendingThresholdsAreInvalid() =>
        Assert.False(new CompanionAffinityThresholds(0f, 0f, 10f, 20f).IsValid);

    [Fact]
    public void CrossingIntoInfatuationGrantsPerkOnceAndRaisesChanged()
    {
        var book = new CompanionAffinityBook();
        var seen = new List<CompanionAffinityChange>();
        book.Changed += change => seen.Add(change);
        var first = book.SetValue(Ann, 110f, Thresholds(), Perk);
        var second = book.SetValue(Ann, 120f, Thresholds(), Perk);
        Assert.Equal(Perk, first!.PerkKey);
        Assert.Equal(CompanionAffinityTier.Infatuation, first.NewTier);
        Assert.Null(second!.PerkKey);
        Assert.True(book.HasGrantedPerk(Ann));
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void FallingCrossingsReportDislikeThenHateNotices()
    {
        var book = new CompanionAffinityBook();
        book.RestoreRows([new CompanionAffinityRow(Ann, 0f, null)]);
        var disdain = book.SetValue(Ann, -30f, Thresholds(), null);
        var hatred = book.SetValue(Ann, -130f, Thresholds(), null);
        Assert.Equal("Alex dislikes that.", CompanionAffinityText.Notice(disdain!, "Alex"));
        Assert.Equal("Alex hates that.", CompanionAffinityText.Notice(hatred!, "Alex"));
    }

    [Fact]
    public void RisingCrossingsReportLikeThenLoveAndSilentWithinTier()
    {
        var book = new CompanionAffinityBook();
        var like = book.SetValue(Ann, 30f, Thresholds(), null);
        var still = book.SetValue(Ann, 40f, Thresholds(), null);
        var love = book.SetValue(Ann, 140f, Thresholds(), null);
        Assert.Equal("Alex likes that.", CompanionAffinityText.Notice(like!, "Alex"));
        Assert.Null(CompanionAffinityText.Notice(still!, "Alex"));
        Assert.Equal("Alex loves that.", CompanionAffinityText.Notice(love!, "Alex"));
    }

    [Fact]
    public void SeededLiveValueGivesNoNoticeInsideItsTier()
    {
        var book = new CompanionAffinityBook();
        var seen = new List<CompanionAffinityChange>();
        book.Changed += change => seen.Add(change);
        book.Seed(Ann, 600f);
        Assert.Empty(seen);
        var still = book.SetValue(Ann, 601f, Thresholds(-1000f, -500f, 500f, 1000f), null);
        Assert.Null(CompanionAffinityText.Notice(still!, "Alex"));
    }

    [Fact]
    public void SeededLiveValueNoticesOnlyAtARealCrossing()
    {
        var book = new CompanionAffinityBook();
        book.Seed(Ann, 499f);
        var crossed = book.SetValue(Ann, 501f, Thresholds(-1000f, -500f, 500f, 1000f), null);
        Assert.Equal("Alex likes that.", CompanionAffinityText.Notice(crossed!, "Alex"));
    }

    [Fact]
    public void SetValueStoresTheExactValueWithoutRoundingUpToATier()
    {
        var book = new CompanionAffinityBook();
        book.Seed(Ann, -1000f);
        const double justBelow = 999.0 + 0.99999f;
        var change = book.SetValue(Ann, justBelow, Thresholds(-1000f, -500f, 500f, 1000f), Perk);
        Assert.Equal(justBelow, book.ValueOf(Ann));
        Assert.Equal(CompanionAffinityTier.Admiration, change!.NewTier);
        Assert.Null(change.PerkKey);
    }

    [Fact]
    public void CompanionPerkResolvesFromTheBaseRecordScriptProperty()
    {
        var reader = new FakeRecordReader();
        reader.Add(Base, "NPC_", "TestCompanion").ScriptObjects["InfatuationPerk"] = Perk;
        reader.Add(Perk, "PERK", "PerkBond");
        Assert.Equal(Perk, CompanionAffinityRecords.CompanionPerkOf(reader, Base));
    }

    [Fact]
    public void InvalidValueOrThresholdsChangeNothing()
    {
        var book = new CompanionAffinityBook();
        Assert.Null(book.SetValue(Ann, float.NaN, Thresholds(), Perk));
        Assert.Null(book.SetValue(Ann, 5f, new CompanionAffinityThresholds(0f, 0f, 1f, 2f), Perk));
        Assert.True(book.IsEmpty);
    }

    [Theory]
    [InlineData(null, -1000f, 499.999969482421875f, 499.999969482421875f)]
    [InlineData(-1000f, -1000f, 499.999969482421875f, 499.999969482421875f)]
    [InlineData(600f, 0f, 601f, 601f)]
    public void ALiveWriteIsStoredExactlyAndComparedWithTheValueBeforeIt(float? previous, float held, float live, float stored)
    {
        var book = new CompanionAffinityBook();
        book.RestoreRows([new CompanionAffinityRow(Ann, held, null)]);
        var change = book.Record(Ann, previous, live, Thresholds(-1000f, -500f, 500f, 1000f));
        Assert.Equal(stored, book.ValueOf(Ann));
        Assert.Equal(previous ?? held, change!.OldValue);
    }

    [Theory]
    [InlineData(CompanionMenuEntry.Follow)]
    [InlineData(CompanionMenuEntry.Wait)]
    [InlineData(CompanionMenuEntry.Dismiss)]
    public void ACommandLeavesAffinityAlone(CompanionMenuEntry command)
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        roster.SetAffinity(Ann, 600);

        CompanionCommands.Apply(command, roster, Ann, Base, true);

        Assert.True(roster.Current is null || roster.Current.Affinity == 600);
    }

    [Fact]
    public void AffinityAndGrantedPerkSurviveSaveRoundTrip()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var restored = new ContainerLedger();
        var restoredPlayer = new PlayerItems();
        ledger.Affinities.RestoreRows([new CompanionAffinityRow(Ann, 130f, Perk)]);
        var sections = ContainerStateSave.Sections(ledger, player);
        ContainerStateSave.Apply(sections, restored, restoredPlayer);
        Assert.Equal(130f, restored.Affinities.ValueOf(Ann));
        Assert.Equal(Perk, restored.Affinities.GrantedPerkOf(Ann));
        Assert.Single(restored.Affinities.Rows());
    }

    [Fact]
    public void RecordsReadTheVanillaTierGlobals()
    {
        var reader = ReaderWithRecords();
        var facts = CompanionAffinityRecords.Read(reader);
        Assert.NotNull(facts);
        Assert.Equal("0001:A.esm", facts!.AffinityAvif);
        Assert.Equal(Thresholds(-1000f, -500f, 500f, 1000f), facts.Thresholds);
    }

    [Fact]
    public void RecordsRefuseWhenAffinityRecordOrThresholdMissing()
    {
        var reader = new FakeRecordReader();
        reader.Add("0001:A.esm", "AVIF", "CA_Affinity");
        AddGlob(reader, "0002:A.esm", "CA_T5_Hatred", -1000f);
        Assert.Null(CompanionAffinityRecords.Read(reader));
    }

    [Fact]
    public void CommandFollowSetsFollowState()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.Follow, roster, Ann, Base, true));
        Assert.Equal(CompanionState.Follow, roster.Current!.State);
    }

    static FakeRecordReader ReaderWithRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("0001:A.esm", "AVIF", "CA_Affinity");
        AddGlob(reader, "0002:A.esm", "CA_T5_Hatred", -1000f);
        AddGlob(reader, "0003:A.esm", "CA_T4_Disdain", -500f);
        AddGlob(reader, "0004:A.esm", "CA_T2_Admiration", 500f);
        AddGlob(reader, "0005:A.esm", "CA_T1_Infatuation", 1000f);
        return reader;
    }

    static void AddGlob(FakeRecordReader reader, string id, string editorId, float value) =>
        reader.Add(id, "GLOB", editorId).Scalars["GLOB\\Value"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
}
