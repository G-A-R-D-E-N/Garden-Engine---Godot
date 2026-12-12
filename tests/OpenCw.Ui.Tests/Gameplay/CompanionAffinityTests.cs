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
        var first = book.ApplyDelta(Ann, 110f, Thresholds(), Perk);
        var second = book.ApplyDelta(Ann, 10f, Thresholds(), Perk);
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
        var disdain = book.ApplyDelta(Ann, -30f, Thresholds(), null);
        var hatred = book.ApplyDelta(Ann, -100f, Thresholds(), null);
        Assert.Equal("Alex dislikes that.", CompanionAffinityText.Notice(disdain!, "Alex"));
        Assert.Equal("Alex hates that.", CompanionAffinityText.Notice(hatred!, "Alex"));
    }

    [Fact]
    public void RisingCrossingsReportLikeThenLoveAndSilentWithinTier()
    {
        var book = new CompanionAffinityBook();
        var like = book.ApplyDelta(Ann, 30f, Thresholds(), null);
        var still = book.ApplyDelta(Ann, 10f, Thresholds(), null);
        var love = book.ApplyDelta(Ann, 100f, Thresholds(), null);
        Assert.Equal("Alex likes that.", CompanionAffinityText.Notice(like!, "Alex"));
        Assert.Null(CompanionAffinityText.Notice(still!, "Alex"));
        Assert.Equal("Alex loves that.", CompanionAffinityText.Notice(love!, "Alex"));
    }

    [Fact]
    public void InvalidDeltaOrThresholdsChangeNothing()
    {
        var book = new CompanionAffinityBook();
        Assert.Null(book.ApplyDelta(Ann, float.NaN, Thresholds(), Perk));
        Assert.Null(book.ApplyDelta(Ann, 5f, new CompanionAffinityThresholds(0f, 0f, 1f, 2f), Perk));
        Assert.True(book.IsEmpty);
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
    public void RecordsReadThresholdsByEditorIdAndCompanionPerkByBaseLink()
    {
        var reader = ReaderWithRecords();
        var facts = CompanionAffinityRecords.Read(reader);
        Assert.NotNull(facts);
        Assert.Equal("0001:A.esm", facts!.AffinityAvif);
        Assert.Equal(Thresholds(), facts.Thresholds);
        Assert.Equal(Perk, CompanionAffinityRecords.CompanionPerkOf(reader, Base));
    }

    [Fact]
    public void RecordsRefuseWhenAffinityRecordOrThresholdMissing()
    {
        var reader = new FakeRecordReader();
        reader.Add("0002:A.esm", "GLOB", "CA_Affinity_Hatred").Scalars["GLOB\\FloatValue"] = "-100";
        Assert.Null(CompanionAffinityRecords.Read(reader));
    }

    [Fact]
    public void StepIsDerivedFromRecordSpan() =>
        Assert.Equal(10f, CompanionAffinityStep.Of(Thresholds()));

    [Fact]
    public void CommandFollowMovesAffinityPositive()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.Follow, roster, Ann, Base, true));
        Assert.Equal(CompanionState.Follow, roster.Current!.State);
    }

    static FakeRecordReader ReaderWithRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("0001:A.esm", "AVIF", "CA_affinity");
        AddGlob(reader, "0002:A.esm", "CA_AffinityHatred", -100f);
        AddGlob(reader, "0003:A.esm", "CA_AffinityDisdain", -25f);
        AddGlob(reader, "0004:A.esm", "CA_AffinityAdmiration", 25f);
        AddGlob(reader, "0005:A.esm", "CA_AffinityInfatuation", 100f);
        var baseRecord = reader.Add(Base, "NPC_", "TestCompanion");
        baseRecord.Links["PNAM"] = [Perk, "000C:A.esm"];
        reader.Add(Perk, "PERK", "PerkCompanionBond");
        reader.Add("000C:A.esm", "PERK", "PerkUnrelated");
        return reader;
    }

    static void AddGlob(FakeRecordReader reader, string id, string editorId, float value) =>
        reader.Add(id, "GLOB", editorId).Scalars["GLOB\\FloatValue"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
}
