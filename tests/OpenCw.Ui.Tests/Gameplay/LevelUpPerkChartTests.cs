using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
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
    public void Gmst_curve_reads_base_bump_exponent_and_reminder()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:a.esm", "GMST", "iXPBase").Scalars[GmstSettings.IntegerPath] = "150";
        reader.Add("000002:a.esm", "GMST", "iXPBumpBase").Scalars[GmstSettings.IntegerPath] = "50";
        reader.Add("000003:a.esm", "GMST", "fXPBumpExponent").Scalars[GmstSettings.FloatPath] = "1";
        reader.Add("000004:a.esm", "GMST", "iLevelUpReminderDelay").Scalars[GmstSettings.IntegerPath] = "120";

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
        Assert.Equal(ChooseResult.AlreadyMax, progression.TryChoose(iron.Id, 3));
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
        hiddenRecord.Scalars[RadiclePerkCatalog.DataFlagsPath] = "0";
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
}
