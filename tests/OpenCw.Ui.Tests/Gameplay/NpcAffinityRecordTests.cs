using System;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Tests;
using Xunit;

namespace OpenCw.Ui.Tests
{
public class NpcAffinityRecordTests
{
    private const string AvifKey = "000A3A:Fallout4.esm";
    private const string Ann = "00AA:A.esm";
    private const string Base = "0A01:A.esm";
    private const string StimpakKey = "000F:C.esm";

    private static FakeRecordReader ReaderWithAffinity(string? defaultValue = null, string? flags = null)
    {
        var reader = new FakeRecordReader();
        var avif = reader.Add(AvifKey, "AVIF", "CA_Affinity");
        if (defaultValue is not null) avif.Scalars[NpcAffinity.DefaultValuePath] = defaultValue;
        if (flags is not null) avif.Scalars[NpcAffinity.FlagsPath] = flags;
        return reader;
    }

    private static IReadOnlyDictionary<string, byte[]> Payload(string json) =>
        new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(json) };

    private static string CompanionPayload(string? affinityJson)
    {
        var affinity = affinityJson is null ? "" : ",\"affinity\":" + affinityJson;
        return "{\"version\":1,\"player\":[],\"containers\":[],\"companions\":[{\"ref\":\"" + Ann + "\",\"base\":\"" + Base + "\",\"state\":\"Follow\",\"distance\":\"Medium\",\"stance\":\"Defensive\"" + affinity + "}]}";
    }

    private static ContainerLedger RecruitedLedger()
    {
        var ledger = new ContainerLedger();
        ledger.Companions.Recruit(Ann, Base);
        return ledger;
    }

    [Fact]
    public void Affinity_resolves_only_when_the_AVIF_record_exists()
    {
        Assert.Null(NpcAffinity.Resolve(new FakeRecordReader()));
        Assert.Equal(AvifKey, NpcAffinity.Resolve(ReaderWithAffinity()));
    }

    [Fact]
    public void Affinity_default_comes_from_the_record_not_from_code()
    {
        Assert.Equal(35.0, NpcAffinity.DefaultOf(ReaderWithAffinity(defaultValue: "35")));
        Assert.Equal(100.0, NpcAffinity.DefaultOf(ReaderWithAffinity(flags: (1u << 12).ToString())));
        Assert.Equal(1.0, NpcAffinity.DefaultOf(ReaderWithAffinity(flags: (1u << 11).ToString())));
        Assert.Equal(0.0, NpcAffinity.DefaultOf(ReaderWithAffinity(flags: (1u << 10).ToString())));
        Assert.Null(NpcAffinity.DefaultOf(ReaderWithAffinity()));
        Assert.Null(NpcAffinity.DefaultOf(new FakeRecordReader()));
    }

    [Fact]
    public void Affinity_editor_id_is_the_resolved_records_editor_id()
    {
        Assert.Equal("CA_Affinity", NpcAffinity.EditorIdOf(ReaderWithAffinity()));
        Assert.Null(NpcAffinity.EditorIdOf(new FakeRecordReader()));
    }

    [Fact]
    public void Roster_affinity_defaults_to_null_and_updates_only_for_the_companion()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        Assert.Null(roster.Current!.Affinity);

        Assert.True(roster.SetAffinity(Ann, 42.5));
        Assert.Equal(42.5, roster.Current.Affinity);
        Assert.False(roster.SetAffinity(Ann, double.PositiveInfinity));
        Assert.False(roster.SetAffinity("00BB:A.esm", 1.0));
    }

    [Fact]
    public void Companion_save_round_trips_affinity_and_accepts_legacy_rows()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        ledger.Companions.Recruit(Ann, Base);
        ledger.Companions.SetAffinity(Ann, 63.25);

        var sections = ContainerStateSave.Sections(ledger, player);
        var restored = new ContainerLedger();
        ContainerStateSave.Apply(sections, restored, new PlayerItems());
        Assert.Equal(63.25, restored.Companions.Current!.Affinity);

        var legacyLedger = new ContainerLedger();
        legacyLedger.Companions.Recruit(Ann, Base);
        legacyLedger.Companions.SetAffinity(Ann, 12.5);
        ContainerStateSave.Apply(Payload(CompanionPayload(null)), legacyLedger, new PlayerItems());
        Assert.NotNull(legacyLedger.Companions.Current);
        Assert.Equal(Ann, legacyLedger.Companions.Current!.RefKey);
        Assert.Equal(Base, legacyLedger.Companions.Current.BaseKey);
        Assert.Equal(CompanionState.Follow, legacyLedger.Companions.Current.State);
        Assert.Null(legacyLedger.Companions.Current.Affinity);
    }

    [Theory]
    [InlineData("\"high\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("[1]")]
    [InlineData("{\"value\":1}")]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    public void Companion_save_refuses_malformed_affinity_and_leaves_state_untouched(string affinityJson)
    {
        var target = RecruitedLedger();
        target.Companions.SetAffinity(Ann, 12.5);
        var player = new PlayerItems();

        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(Payload(CompanionPayload(affinityJson)), target, player));

        Assert.Equal(12.5, target.Companions.Current!.Affinity);
        Assert.Equal(0, player.Entries.Count);
    }

    [Fact]
    public void Companion_save_refuses_non_finite_affinity()
    {
        var target = RecruitedLedger();
        target.Companions.SetAffinity(Ann, 12.5);

        Assert.Throws<FormatException>(() => ContainerStateSave.Apply(Payload(CompanionPayload("1e999")), target, new PlayerItems()));

        Assert.Equal(12.5, target.Companions.Current!.Affinity);
    }

    [Fact]
    public void Stimpak_plan_heals_to_the_GMST_fraction()
    {
        var settings = new EssentialDownSettings(20f, 0.5f);

        var plan = ReviveAid.Plan(1f, 100f, settings);
        Assert.True(plan.Revived);
        Assert.Equal(50f, plan.Health);
        Assert.Null(plan.Reason);
    }

    [Fact]
    public void Stimpak_commit_consumes_one_only_after_a_proven_restore()
    {
        var items = new PlayerItems();
        items.Add(StimpakKey, 2);
        var settings = new EssentialDownSettings(20f, 0.5f);
        var plan = ReviveAid.Plan(1f, 100f, settings);

        Assert.True(ReviveAid.CommitRevive(plan, restored: true, items, StimpakKey));
        Assert.Equal(1, items.CountOf(StimpakKey));
        Assert.False(ReviveAid.CommitRevive(plan, restored: false, items, StimpakKey));
        Assert.Equal(1, items.CountOf(StimpakKey));
    }

    [Fact]
    public void Stimpak_revive_refuses_without_a_resolved_record_or_a_carried_item()
    {
        var items = new PlayerItems();
        var settings = new EssentialDownSettings(20f, 0.5f);
        var plan = ReviveAid.Plan(1f, 100f, settings);

        Assert.False(ReviveAid.CommitRevive(plan, restored: true, items, null));
        Assert.False(ReviveAid.CommitRevive(plan, restored: true, items, StimpakKey));
        Assert.False(ReviveAid.Plan(null, null, settings).Revived);
        Assert.Equal(0, items.CountOf(StimpakKey));
    }

    [Fact]
    public void Stimpak_resolution_is_record_driven()
    {
        var reader = new FakeRecordReader();
        Assert.Null(ReviveAid.ResolveStimpak(reader));
        reader.Add(StimpakKey, "ALCH", "Stimpak");
        Assert.Equal(StimpakKey, ReviveAid.ResolveStimpak(reader));
    }

    [Fact]
    public void An_actor_with_the_repair_keyword_takes_the_repair_kit_and_others_a_stimpak()
    {
        var reader = new FakeRecordReader();
        reader.Add(StimpakKey, "ALCH", "Stimpak");
        Assert.False(ReviveAid.NeedsRepairKit(reader, _ => true));

        reader.Add("0003:D.esm", "DFOB", ReviveAid.RepairKitKeywordObject).Scalars["DFOB\\Object"] = "000002:D.esm";
        reader.Add("0004:D.esm", "DFOB", ReviveAid.RepairKitObject).Scalars["DFOB\\Object"] = "000001:D.esm";
        Assert.Equal(StimpakKey, ReviveAid.ResolveReviveItem(reader, _ => false));
        Assert.Equal("000001:D.esm", ReviveAid.ResolveReviveItem(reader, held => held == "000002:D.esm"));
    }

    [Theory]
    [InlineData("0003:D.esm")]
    [InlineData("0004:D.esm")]
    public void An_unreadable_repair_mapping_refuses_the_revive_item_and_never_falls_back(string unreadable)
    {
        var reader = new FakeRecordReader();
        reader.Add(StimpakKey, "ALCH", "Stimpak");
        reader.Add("0003:D.esm", "DFOB", ReviveAid.RepairKitKeywordObject).Scalars["DFOB\\Object"] = "000002:D.esm";
        reader.Add("0004:D.esm", "DFOB", ReviveAid.RepairKitObject).Scalars["DFOB\\Object"] = "000001:D.esm";
        reader.Failing.Add(unreadable + "|DFOB\\Object");

        Assert.Null(ReviveAid.ResolveReviveItem(reader, _ => true));
    }
}
}
