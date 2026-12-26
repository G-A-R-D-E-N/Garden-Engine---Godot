using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Ui.Tests.Gameplay;

[Collection("PlayerProgression")]
public class LevelUpPerkChartTests : IDisposable
{
    private static readonly string[] Specials = PlayerSpecialRows.Ids
        .Select((_, i) => "0002" + (0x2C + i).ToString("X2") + ":Fallout4.esm").ToArray();

    public LevelUpPerkChartTests()
    {
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Curve = XpCurve.Default;
        PlayerPerks.Current.Clear();
    }

    public void Dispose()
    {
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Curve = XpCurve.Default;
        PlayerPerks.Current.Clear();
    }

    private static FormKey Key(string id) => FakeRecordReader.Key(id);

    private static RecordCondition Row(string function, string? param1, float value, byte flags = 3 << 5)
    {
        var fn = RadicleConditionFunctions.Id(function)!.Value;
        return new RecordCondition(
            new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), fn, 0, 0, 0, 0, 0, 0, null, null),
            null, param1 is null ? null : Key(param1), null, null);
    }

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        for (var i = 0; i < Specials.Length; i++)
            reader.Add(Specials[i], "AVIF", PlayerSpecialRows.Ids[i]);

        var iron1 = reader.Add("000A01:Fallout4.esm", "PERK", "IronFist01", "Iron Fist");
        iron1.Scalars["PERK\\Description"] = "Iron Fist rank 1";
        iron1.Scalars["PERK\\NextPerk"] = "000A02:Fallout4.esm";
        iron1.Rows = [Row("GetBaseValue", Specials[0], 2), Row("GetLevel", null, 1)];
        var iron2 = reader.Add("000A02:Fallout4.esm", "PERK", "IronFist02", "Iron Fist");
        iron2.Scalars["PERK\\Description"] = "Iron Fist rank 2";
        iron2.Rows = [Row("GetBaseValue", Specials[0], 2), Row("GetLevel", null, 9)];

        var lock1 = reader.Add("000B01:Fallout4.esm", "PERK", "Locksmith01", "Locksmith");
        lock1.Scalars["PERK\\Description"] = "Locksmith rank 1";
        lock1.Rows = [Row("GetPermanentValue", Specials[1], 4), Row("GetLevel", null, 3)];

        var sneaky = reader.Add("000C01:Fallout4.esm", "PERK", "Sneak01", "Sneak");
        sneaky.Scalars["PERK\\Description"] = "Sneak rank 1";
        sneaky.Rows = [Row("HasPerk", "000A01:Fallout4.esm", 1), Row("GetLevel", null, 2)];

        return reader;
    }

    [Fact]
    public void Looping_rank_chain_starts_at_lowest_record_level_and_enforces_it()
    {
        var reader = new FakeRecordReader();
        var two = reader.Add("000E02:Fallout4.esm", "PERK", "Back02", "Strong Back");
        two.Scalars[RadiclePerkCatalog.LevelPath] = "10";
        two.Scalars["PERK\\NextPerk"] = "000E01:Fallout4.esm";
        var one = reader.Add("000E01:Fallout4.esm", "PERK", "Back01", "Strong Back");
        one.Scalars[RadiclePerkCatalog.LevelPath] = "0";
        one.Scalars["PERK\\NextPerk"] = "000E02:Fallout4.esm";
        var hidden = reader.Add("000F01:Fallout4.esm", "PERK", "Secret01", "Secret");
        hidden.Scalars[RadiclePerkCatalog.HiddenPath] = "1";
        var catalog = new RadiclePerkCatalog(reader);

        var def = Assert.Single(catalog.AllPlayable());
        var rank2 = catalog.RequirementsFor(def, 1, 5, [5, 5, 5, 5, 5, 5, 5], _ => 1);

        Assert.Equal("000E01:Fallout4.esm", def.Id);
        Assert.Equal(10, rank2.RequiredLevel);
        Assert.Equal(UnmetKind.Level, Assert.Single(rank2.Unmet).Kind);
    }

    [Fact]
    public void Gmst_curve_reads_base_bump_exponent_and_reminder()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GMST", "iXPBase").Scalars[GmstSettings.IntegerPath] = "150";
        reader.Add("000002:a.esm", "GMST", "iXPBumpBase").Scalars[GmstSettings.IntegerPath] = "50";
        reader.Add("000003:a.esm", "GMST", "fXPBumpExponent").Scalars[GmstSettings.FloatPath] = "1";
        reader.Add("000004:a.esm", "GMST", "iLevelUpReminder").Scalars[GmstSettings.IntegerPath] = "120000";

        var curve = XpCurve.Read(reader);

        Assert.Equal(150, curve.Base);
        Assert.Equal(50, curve.Bump);
        Assert.Equal(1.0, curve.Exponent);
        Assert.Equal(120.0, curve.ReminderSeconds);
        Assert.Equal(150, curve.TotalFor(2));
        Assert.Equal(350, curve.TotalFor(3));
    }

    [Fact]
    public void Gmst_exponent_changes_the_curve_above_linear()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GMST", "iXPBase").Scalars[GmstSettings.IntegerPath] = "100";
        reader.Add("000002:a.esm", "GMST", "iXPBumpBase").Scalars[GmstSettings.IntegerPath] = "10";
        reader.Add("000003:a.esm", "GMST", "fXPBumpExponent").Scalars[GmstSettings.FloatPath] = "2";

        var curve = XpCurve.Read(reader);

        Assert.Equal(2.0, curve.Exponent);
        Assert.Equal(210, curve.TotalFor(3));
        Assert.Equal(5, curve.LevelAt(curve.TotalFor(5)));
        Assert.Equal(4, curve.LevelAt(curve.TotalFor(5) - 1));
    }

    [Fact]
    public void Level_up_grants_perk_points_by_curve()
    {
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(250);

        Assert.Equal(3, PlayerExperience.Current.Level);
        Assert.Equal(2, ProgressionCurve.UnspentPerkPoints(PlayerExperience.Current.Level, PlayerExperience.Current.Spent, PlayerExperience.Current.SpentOnPerks));
    }

    [Fact]
    public void Perk_requirements_ignore_temporary_special_boosts()
    {
        var actors = new ActorStateService();
        actors.SetState("player", new ActorStateService.State());
        actors.SetActorValue("player", "Strength", 4);
        actors.ModifyActorValue("player", "Strength", ActorValueModifierKind.Permanent, 1);
        actors.ModifyActorValue("player", "Strength", ActorValueModifierKind.Temporary, 3);
        var read = PermanentSpecial.Read(actors, "player", id => id, _ => 2);

        Assert.Equal(5, read("Strength"));
        Assert.Equal(2, read("Luck"));
    }

    private sealed class Source : IBrowseProgressionSource
    {
        private readonly RadiclePerkCatalog _catalog;
        private readonly IReadOnlyList<SpecialEntry> _special;

        public Source(IRecordReader reader)
        {
            _catalog = new RadiclePerkCatalog(reader);
            _special = PlayerSpecialRows.Ids.Select(id => new SpecialEntry(id, id, 5)).ToArray();
            Owned = Array.Empty<OwnedPerk>();
        }

        public Source(IRecordReader reader, IReadOnlyList<OwnedPerk> owned)
        {
            _catalog = new RadiclePerkCatalog(reader);
            _special = PlayerSpecialRows.Ids.Select(id => new SpecialEntry(id, id, 5)).ToArray();
            Owned = owned;
        }

        public IReadOnlyList<OwnedPerk> Owned { get; }
        public IReadOnlyList<SpecialEntry> Special() => _special;
        public IReadOnlyList<OwnedPerk> Perks() => Owned;
        public RadiclePerkCatalog PerkCatalog() => _catalog;
    }

    private sealed class SourceWithOwned : IBrowseProgressionSource
    {
        private readonly RadiclePerkCatalog _catalog;
        private readonly IReadOnlyList<SpecialEntry> _special;
        private readonly IReadOnlyList<OwnedPerk> _owned;

        public SourceWithOwned(IRecordReader reader, IReadOnlyList<OwnedPerk> owned)
        {
            _catalog = new RadiclePerkCatalog(reader);
            _special = PlayerSpecialRows.Ids.Select(id => new SpecialEntry(id, id, 5)).ToArray();
            _owned = owned;
        }

        public IReadOnlyList<SpecialEntry> Special() => _special;
        public IReadOnlyList<OwnedPerk> Perks() => _owned;
        public RadiclePerkCatalog PerkCatalog() => _catalog;
    }

    [Fact]
    public void Catalog_lists_playable_perks_with_descriptions_and_slots()
    {
        var reader = Reader();
        var catalog = new RadiclePerkCatalog(reader);

        var defs = catalog.AllPlayable();

        Assert.Contains(defs, d => d.Name == "Iron Fist" && d.Ranks.Count == 2 && d.Ranks[0].Description == "Iron Fist rank 1");
        Assert.Contains(defs, d => d.Name == "Locksmith" && d.Column == 1);
        var iron = defs.Single(d => d.Name == "Iron Fist");
        Assert.Equal((0, 2), iron.Ranks[0].RequiredAttribute);
    }

    [Fact]
    public void Perk_purchase_is_gated_by_special_and_level()
    {
        var reader = Reader();
        using var progression = new BrowseProgression(new Source(reader));
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(200);

        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.True(iron.Available);

        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 1));
        Assert.Equal(1, PlayerPerks.Current.RankOf(iron.Id));

        var next = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.False(next.Available);
        Assert.Equal(ChooseResult.Locked, progression.TryChoose(iron.Id, 2));
    }

    [Fact]
    public void Perk_purchase_is_gated_by_previous_perk()
    {
        var reader = Reader();
        using var progression = new BrowseProgression(new Source(reader));
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(200);

        var sneak = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Sneak");
        Assert.False(sneak.Available);
        Assert.Equal(ChooseResult.Locked, progression.TryChoose(sneak.Id, 1));

        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 1));
        Assert.True(progression.Snapshot.Chart.Entries.Single(e => e.Name == "Sneak").Available);
        Assert.Equal(ChooseResult.Ok, progression.TryChoose(sneak.Id, 1));
    }

    [Fact]
    public void Special_purchase_and_perk_purchase_both_consume_points_and_persist()
    {
        var reader = Reader();
        using (var progression = new BrowseProgression(new Source(reader)))
        {
            PlayerExperience.Current.Add(100_000);
            var before = progression.Snapshot.PerkPoints;
            Assert.Equal(ChooseResult.Ok, progression.TryChoose("attr0", 6));
            Assert.Equal(before - 1, progression.Snapshot.PerkPoints);

            var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
            Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 1));
            Assert.Equal(before - 2, progression.Snapshot.PerkPoints);
        }

        var xpSections = PlayerExperience.Current.Sections();
        var perkSections = PlayerPerks.Current.Sections();
        Assert.Equal(1, PlayerExperience.Current.SpentOnPerks);

        PlayerExperience.Current.Clear();
        PlayerPerks.Current.Clear();
        PlayerExperience.Current.Apply(xpSections);
        PlayerPerks.Current.Apply(perkSections);

        using var reloaded = new BrowseProgression(new Source(reader));
        Assert.Equal(6, reloaded.Snapshot.Chart.Attributes[0]);
        Assert.Equal(1, PlayerPerks.Current.RankOf("000A01:Fallout4.esm"));
        var ironEntry = reloaded.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.Equal(1, ironEntry.CurrentRank);
        Assert.True(reloaded.Snapshot.PerkPoints > 0);
    }

    [Fact]
    public void A_save_without_rank_records_gets_them_back_when_it_loads()
    {
        var reader = Reader();
        using var progression = new BrowseProgression(new Source(reader));
        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        var saved = "[{\"perk\":\"" + iron.Id + "\",\"rank\":2}]";

        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8.GetBytes(saved) });

        Assert.True(PlayerPerks.Current.Has("000A02:Fallout4.esm"));

        PlayerPerks.Current.Remove("000A02:Fallout4.esm");
        PlayerExperience.Current.Add(1);

        Assert.False(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
    }

    [Fact]
    public void A_failed_rank_record_read_keeps_the_repair_pending_and_blocks_the_next_purchase()
    {
        var reader = Reader();
        var source = new Source(reader);
        using var progression = new BrowseProgression(source);
        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        var scalars = reader.Records["000A01:Fallout4.esm"].Scalars;
        var next = scalars["PERK\\NextPerk"];
        scalars.Remove("PERK\\NextPerk");

        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(900);
        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"" + iron.Id + "\",\"rank\":1}]") });
        var points = progression.Snapshot.PerkPoints;

        Assert.Equal(ChooseResult.Locked, progression.TryChoose(iron.Id, 2));
        Assert.Equal(points, progression.Snapshot.PerkPoints);
        Assert.Equal(1, PlayerPerks.Current.RankOf(iron.Id));

        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"" + iron.Id + "\",\"rank\":2}]") });
        Assert.Equal(new[] { iron.Id }, PlayerPerks.Current.PendingRankRepairs);

        scalars["PERK\\NextPerk"] = next;
        PlayerExperience.Current.Add(1);
        Assert.Empty(PlayerPerks.Current.PendingRankRepairs);
        Assert.True(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
    }

    [Fact]
    public void A_chain_cut_short_by_a_failed_read_does_not_complete_the_repair()
    {
        var reader = Reader();
        var scalars = reader.Records["000A01:Fallout4.esm"].Scalars;
        var next = scalars["PERK\\NextPerk"];
        scalars.Remove("PERK\\NextPerk");
        using var progression = new BrowseProgression(new Source(reader));

        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"000A01:Fallout4.esm\",\"rank\":2}]") });
        Assert.Single(PlayerPerks.Current.PendingRankRepairs);

        scalars["PERK\\NextPerk"] = next;
        PlayerExperience.Current.Add(1);
        Assert.Empty(PlayerPerks.Current.PendingRankRepairs);
        Assert.True(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
    }

    [Fact]
    public void A_legacy_row_on_a_chain_that_does_not_loop_stays_pending_until_it_reads_as_a_loop()
    {
        var reader = Reader();
        var head = reader.Add("000E01:Fallout4.esm", "PERK", "Back01", "Strong Back");
        head.Scalars[RadiclePerkCatalog.LevelPath] = "0";
        head.Scalars["PERK\\NextPerk"] = "000E02:Fallout4.esm";
        var tail = reader.Add("000E02:Fallout4.esm", "PERK", "Back02", "Strong Back");
        tail.Scalars[RadiclePerkCatalog.LevelPath] = "10";
        var legacy = reader.Add("000E03:Fallout4.esm", "PERK", "Back03", "Strong Back");
        legacy.Scalars[RadiclePerkCatalog.LevelPath] = "5";
        legacy.Scalars["PERK\\NextPerk"] = "000E01:Fallout4.esm";
        using var progression = new BrowseProgression(new Source(reader));

        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"000E03:Fallout4.esm\",\"rank\":2}]") });
        Assert.Equal(new[] { "000E03:Fallout4.esm" }, PlayerPerks.Current.PendingRankRepairs);

        tail.Scalars["PERK\\NextPerk"] = "000E03:Fallout4.esm";
        PlayerExperience.Current.Add(1);
        Assert.Empty(PlayerPerks.Current.PendingRankRepairs);
        Assert.Equal(2, PlayerPerks.Current.RankOf("000E01:Fallout4.esm"));
    }

    private static FakeRecordReader LoopingReader()
    {
        var reader = Reader();
        var two = reader.Add("000E02:Fallout4.esm", "PERK", "Back02", "Strong Back");
        two.Scalars[RadiclePerkCatalog.LevelPath] = "10";
        two.Scalars["PERK\\NextPerk"] = "000E01:Fallout4.esm";
        var one = reader.Add("000E01:Fallout4.esm", "PERK", "Back01", "Strong Back");
        one.Scalars[RadiclePerkCatalog.LevelPath] = "0";
        one.Scalars["PERK\\NextPerk"] = "000E02:Fallout4.esm";
        return reader;
    }

    [Fact]
    public void A_record_with_an_unread_level_does_not_keep_the_head()
    {
        var reader = LoopingReader();
        reader.Records["000E02:Fallout4.esm"].Scalars.Remove(RadiclePerkCatalog.LevelPath);

        Assert.Equal("000E01:Fallout4.esm", new RadiclePerkCatalog(reader).ReadChain("000E02:Fallout4.esm")!.Id);
    }

    [Fact]
    public void An_unread_head_level_leaves_an_old_save_row_pending()
    {
        var reader = LoopingReader();
        var scalars = reader.Records["000E01:Fallout4.esm"].Scalars;
        scalars.Remove(RadiclePerkCatalog.LevelPath);
        using var progression = new BrowseProgression(new Source(reader));

        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"000E01:Fallout4.esm\",\"rank\":2}]") });
        Assert.Equal(2, PlayerPerks.Current.RankOf("000E01:Fallout4.esm"));
        Assert.Single(PlayerPerks.Current.PendingRankRepairs);

        scalars[RadiclePerkCatalog.LevelPath] = "0";
        PlayerExperience.Current.Add(1);

        Assert.Equal(2, PlayerPerks.Current.RankOf("000E01:Fallout4.esm"));
        Assert.Empty(PlayerPerks.Current.PendingRankRepairs);
        Assert.True(PlayerPerks.Current.Has("000E02:Fallout4.esm"));
    }

    [Fact]
    public void A_perk_with_an_unread_head_level_cannot_be_bought()
    {
        var reader = LoopingReader();
        reader.Records["000E01:Fallout4.esm"].Scalars.Remove(RadiclePerkCatalog.LevelPath);
        using var progression = new BrowseProgression(new Source(reader));
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(2000);

        Assert.Equal(ChooseResult.Locked, progression.TryChoose("000E02:Fallout4.esm", 1));
    }

    [Fact]
    public void An_old_save_keyed_by_a_later_record_of_a_looping_chain_moves_to_its_head()
    {
        var reader = LoopingReader();
        using var progression = new BrowseProgression(new Source(reader));

        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"000E02:Fallout4.esm\",\"rank\":2}]") });
        PlayerExperience.Current.Add(1);

        Assert.Equal(2, PlayerPerks.Current.RankOf("000E01:Fallout4.esm"));
        Assert.Equal(0, PlayerPerks.Current.RankOf("000E02:Fallout4.esm"));
        Assert.True(PlayerPerks.Current.Has("000E02:Fallout4.esm"));
        Assert.Empty(PlayerPerks.Current.PendingRankRepairs);
        Assert.NotEqual(ChooseResult.Ok, progression.TryChoose("000E01:Fallout4.esm", 1));
    }

    [Fact]
    public void Buying_a_later_rank_does_not_re_add_a_removed_earlier_rank_record()
    {
        var reader = Reader();
        reader.Records["000A02:Fallout4.esm"].Scalars["PERK\\NextPerk"] = "000A03:Fallout4.esm";
        reader.Add("000A03:Fallout4.esm", "PERK", "IronFist03", "Iron Fist").Scalars["PERK\\Description"] = "Iron Fist rank 3";
        using var progression = new BrowseProgression(new Source(reader));
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(2000);
        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 1));
        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 2));
        PlayerPerks.Current.Remove("000A02:Fallout4.esm");

        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 3));

        Assert.False(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
        Assert.True(PlayerPerks.Current.Has("000A03:Fallout4.esm"));
    }

    [Fact]
    public void Removing_a_perk_drops_it_both_as_a_perk_and_as_a_rank_record()
    {
        PlayerPerks.Current.Add("000A02:Fallout4.esm");
        PlayerPerks.Current.Increment("000A01:Fallout4.esm", 2, new[] { "000A02:Fallout4.esm" });

        Assert.True(PlayerPerks.Current.Remove("000A02:Fallout4.esm"));

        Assert.False(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
    }

    [Fact]
    public void Second_rank_unlocks_at_its_level_and_stays_on_the_chain_root()
    {
        var reader = Reader();
        using var progression = new BrowseProgression(new Source(reader));
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(200);

        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.True(iron.Available);
        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 1));

        var locked = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.False(locked.Available);
        Assert.Equal(ChooseResult.Locked, progression.TryChoose(iron.Id, 2));

        var more = 9 - progression.Snapshot.Level;
        PlayerExperience.Current.Add(more * 100L);
        var ready = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        Assert.True(ready.Available);
        Assert.Equal(ChooseResult.Ok, progression.TryChoose(iron.Id, 2));
        Assert.Equal(2, PlayerPerks.Current.RankOf(iron.Id));
        Assert.Equal(0, PlayerPerks.Current.RankOf("000A02:Fallout4.esm"));
        Assert.True(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
        Assert.Equal(ChooseResult.AlreadyMax, progression.TryChoose(iron.Id, 3));

        PlayerPerks.Current.Remove("000A02:Fallout4.esm");
        PlayerPerks.Current.Apply(PlayerPerks.Current.Sections());
        PlayerExperience.Current.Add(1);
        Assert.False(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8
            .GetBytes("[{\"perk\":\"" + iron.Id + "\",\"rank\":2,\"records\":[\"000A02:Fallout4.esm\"]}]") });

        var saved = PlayerPerks.Current.Sections();
        PlayerPerks.Current.Clear();
        Assert.False(PlayerPerks.Current.Has("000A02:Fallout4.esm"));
        PlayerPerks.Current.Apply(saved);

        var held = new RadicleBarterPerks(reader, PlayerPerks.Current, string.Empty, null).Held(BarterActor.Player);
        Assert.Equal(new[] { (Key(iron.Id), 1), (Key("000A02:Fallout4.esm"), 1) }, held.Select(p => (p.Perk, p.Rank)));

        var twice = "[{\"perk\":\"" + iron.Id + "\",\"rank\":2,\"records\":[\"000A02:Fallout4.esm\"]},{\"perk\":\"000A02:Fallout4.esm\",\"rank\":1}]";
        PlayerPerks.Current.Apply(new Dictionary<string, byte[]> { [PlayerPerks.SectionName] = System.Text.Encoding.UTF8.GetBytes(twice) });

        var once = new RadicleBarterPerks(reader, PlayerPerks.Current, string.Empty, null).Held(BarterActor.Player);
        Assert.Single(once, p => p.Perk.Equals(Key("000A02:Fallout4.esm")));
    }

    [Fact]
    public void Loading_a_save_with_missing_or_malformed_perk_spent_leaves_spent_on_perks_at_zero()
    {
        PlayerExperience.Current.Apply(new Dictionary<string, byte[]>
        {
            [PlayerExperience.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"total\":1000,\"spent\":[0,0,0,0,0,0,0]}")
        });
        Assert.Equal(0, PlayerExperience.Current.SpentOnPerks);

        Assert.Throws<FormatException>(() => PlayerExperience.Current.Apply(new Dictionary<string, byte[]>
        {
            [PlayerExperience.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"total\":1000,\"spent\":[0,0,0,0,0,0,0],\"perkSpent\":\"many\"}")
        }));

        PlayerExperience.Current.Apply(new Dictionary<string, byte[]>
        {
            [PlayerExperience.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"total\":1000,\"spent\":[0,0,0,0,0,0,0],\"perkSpent\":999}")
        });
        Assert.Equal(ProgressionCurve.MaxPerkPoints, PlayerExperience.Current.SpentOnPerks);

        PlayerExperience.Current.Apply(new Dictionary<string, byte[]>
        {
            [PlayerExperience.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"total\":1000,\"spent\":[0,0,0,0,0,0,0],\"perkSpent\":-5}")
        });
        Assert.Equal(0, PlayerExperience.Current.SpentOnPerks);

        PlayerExperience.Current.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(0, PlayerExperience.Current.SpentOnPerks);
    }

    [Fact]
    public void Owned_non_playable_perk_stays_visible_when_catalog_is_present()
    {
        var catalogue = Reader();
        PlayerPerks.Current.Add("000D01:Fallout4.esm");
        var hiddenRecord = catalogue.Add("000D01:Fallout4.esm", "PERK", "Hidden01", "Hidden Gift");
        hiddenRecord.Scalars["PERK\\Description"] = "Hidden Gift rank 1";
        hiddenRecord.Scalars[RadiclePerkCatalog.PlayablePath] = "0";
        var source = new SourceWithOwned(catalogue, new[] { new OwnedPerk("000D01:Fallout4.esm", "Hidden Gift", 1, new[] { "Hidden Gift rank 1" }) });
        using var progression = new BrowseProgression(source);
        var entry = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Hidden Gift");
        Assert.Equal(1, entry.CurrentRank);
        Assert.False(entry.Available);
    }

    [Fact]
    public void Watcher_reminder_uses_curve_delay()
    {
        var watcher = new LevelUpWatcher(() => true) { PerkPoints = 2, ReminderDelaySeconds = 10 };
        var fired = 0;
        watcher.ReminderDue += _ => fired++;

        watcher.Tick(9);
        Assert.Equal(0, fired);
        watcher.Tick(1);
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Character_creation_point_total_comes_from_the_game_setting()
    {
        var records = new FakeRecordReader();
        records.Add("000001:Mod.esm", "GMST", "uSPECIALPoints").Scalars["GMST\\IntegerValue"] = "30";
        var model = SpecialAllocationFactory.CreateModel(records);
        Assert.Equal(23, model.Pool);
        Assert.Equal(3, model.Presets.Count);
        Assert.Equal(21, SpecialAllocationFactory.CreateModel().Pool);

        var setting = records.FindEditorId("uSPECIALPoints", "GMST")!;
        foreach (var (total, pool, presets) in new[] { (70, 63, 3), (71, 21, 3), (20, 13, 0) })
        {
            records.Records[setting].Scalars["GMST\\IntegerValue"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var next = SpecialAllocationFactory.CreateModel(records);
            Assert.Equal((pool, presets), (next.Pool, next.Presets.Count));
        }
    }

    [Fact]
    public void Zoom_toggle_hit_testing_perk_sound_cell_anim_and_reminder_only_gmst_work()
    {
        var reader = Reader();
        reader.Records["000A01:Fallout4.esm"].Scalars[RadiclePerkCatalog.SoundPath] = "000999:Fallout4.esm";
        reader.Add("000010:Fallout4.esm", "GMST", "iLevelUpReminder").Scalars[GmstSettings.IntegerPath] = "45000";
        Assert.Equal(45.0, XpCurve.Read(reader).ReminderSeconds);

        using var progression = new BrowseProgression(new Source(reader));
        PlayerExperience.Current.Curve = new XpCurve(100, 0);
        PlayerExperience.Current.Add(100);

        var iron = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Iron Fist");
        var lockpick = progression.Snapshot.Chart.Entries.Single(e => e.Name == "Locksmith");
        Assert.Equal("000999:Fallout4.esm", iron.SoundId);
        Assert.Null(lockpick.SoundId);

        var chart = new PerkChartController(PerkChartMode.Spend);
        var sounds = new List<string>();
        var perkSounds = new List<string?>();
        chart.SoundRequested += sounds.Add;
        chart.PerkSoundChanged += perkSounds.Add;
        chart.SetSnapshot(progression.Snapshot.Chart);

        Assert.True(chart.Select(iron.Id));
        Assert.Equal("000999:Fallout4.esm", chart.SelectedPerkSoundId);
        Assert.Equal("000999:Fallout4.esm", perkSounds[^1]);
        Assert.True(chart.Select("attr0"));
        Assert.Null(chart.SelectedPerkSoundId);
        Assert.Null(perkSounds[^1]);

        Assert.False(chart.IsZoomedOut);
        Assert.True(chart.Handle(MenuInputAction.SwitchView));
        Assert.True(chart.IsZoomedOut);
        Assert.Contains("levelup.zoom", sounds);
        Assert.Equal("UIPipBoyMapZoom", MenuSoundMap.EditorId("levelup.zoom"));
        Assert.False(chart.SetZoomedOut(true));
        Assert.True(chart.SetZoomedOut(false));
        Assert.False(chart.IsZoomedOut);

        var zoomedOut = LevelUpArt.GridPlace(-200, true);
        Assert.Equal(LevelUpArt.ZoomedOutScale / LevelUpArt.DesignScale, zoomedOut.Scale, 9);
        Assert.True(zoomedOut.Tx > 0);
        Assert.Equal(0, zoomedOut.Ty);

        Assert.Equal(new LevelUpCell(0, 0), LevelUpArt.CellAtStage(10, 10, 0, false));
        Assert.Equal(new LevelUpCell(10, 6), LevelUpArt.CellAtStage(zoomedOut.Tx + LevelUpArt.ViewWidth * (LevelUpArt.ZoomedOutScale / LevelUpArt.GridScale) - 1, LevelUpArt.ViewHeight - 1, -200, true));
        Assert.Null(LevelUpArt.CellAtStage(-1, 10, 0, false));
        Assert.Null(LevelUpArt.CellAtStage(double.NaN, 10, 0, false));
        Assert.Equal(iron.Id, LevelUpArt.EntryAtCell(progression.Snapshot.Chart.Entries, new LevelUpCell(2, 0))?.Id);

        var cellTemplate = LevelUpArt.Templates().Single(t => t.Name == LevelUpArt.CellTemplate(2, 0));
        Assert.True(cellTemplate.SelfFrames);
        Assert.Contains("border", cellTemplate.Omit!);

        var state = new LevelUpState(LevelUpArt.Placed(progression.Snapshot.Chart.Entries), iron.Id, 4, 2, 0.5, true, false, 1, false);
        var bindings = LevelUpArt.Build(state, 0, SwfTranslations.Empty, false, zoomedOut: true);
        Assert.Equal(zoomedOut, bindings.Place[LevelUpArt.Grid]);
        Assert.Equal(new SwfFrameDirective(1, true), bindings.Frames[LevelUpArt.CellPath(2, 0)]);
        Assert.Equal(new SwfFrameDirective(1, false), bindings.Frames[LevelUpArt.CellPath(0, 0)]);
        Assert.Equal(new SwfFrameDirective(0, false), bindings.Frames[LevelUpArt.CellPath(4, 1)]);
    }
}
