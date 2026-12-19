using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class ConsumableEffectsTests
{
    const string Buffout = "000B01:Test.esm", Mentats = "000B02:Test.esm";

    sealed class Effects : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => effectKey switch
        {
            "str" => new MagicEffectInfo(MagicEffectKind.PeakValueModifier, 0, "Strength"),
            _ => null,
        };
    }

    static PlayerVitals Vitals() => new(100, 50, 90, 40);

    [Fact]
    public void Special_buffs_raise_the_shown_value_and_mark_the_modifier()
    {
        var rows = PlayerSpecialRows.Build(_ => 4);

        var buffed = PlayerSpecialRows.WithBuffs(rows, id => id == "Strength" ? 2 : 0);

        Assert.Equal(new SpecialEntry("Strength", "Strength", 6, 2), buffed[0]);
        Assert.Equal(rows.Skip(1), buffed.Skip(1));
    }

    [Fact]
    public void Using_an_item_debits_it_before_the_consume_feedback_runs()
    {
        var reader = new FakeRecordReader();
        reader.Add(Buffout, "ALCH", name: "Buffout");
        reader.Add(Mentats, "ALCH", name: "Mentats");
        var items = new PlayerItems();
        items.Add(Buffout, 1);
        items.Add(Mentats, 1);
        var consumed = new List<string>();
        var effects = new Dictionary<string, IReadOnlyList<ConsumableEffect>>
        {
            [Buffout] = [new ConsumableEffect("str", 2, 60)],
            [Mentats] = [new ConsumableEffect("unknown", 2, 60)],
        };
        var host = new WeaponInventoryHost(new WeaponController(items), items, _ => null,
            new WeaponHostOptions(Vitals: Vitals(), Magic: new Effects(), Effects: effects.GetValueOrDefault)
            {
                Consumed = id => { consumed.Add(id); throw new InvalidOperationException("no sound"); },
            });
        var actions = new InventoryActions(items, new RecordItems(reader), reader, new PlayerEquipment(), host);

        Assert.Equal(InventoryActionStatus.Refused, actions.Use(Mentats).Status);
        Assert.Throws<InvalidOperationException>(() => actions.Use(Buffout));

        Assert.Equal(0, items.CountOf(Buffout));
        Assert.Equal(1, items.CountOf(Mentats));
        Assert.Equal(new[] { Buffout }, consumed);
    }

    [Fact]
    public void The_status_special_follows_buffs_applied_after_it_was_built()
    {
        var vitals = Vitals();
        var items = new PlayerItems();
        var status = new LivePlayerStatus(vitals: vitals, special: PlayerSpecialRows.Build(_ => 5));
        Assert.Equal(5, status.Special[0].Value);

        var host = new WeaponInventoryHost(new WeaponController(items), items, _ => null, new WeaponHostOptions(Vitals: vitals, Magic: new Effects()));
        Assert.True(host.ApplyEffects(Buffout, [new ConsumableEffect("str", 2, 60)]));

        Assert.Equal(new SpecialEntry("Strength", "Strength", 7, 2), status.Special[0]);
    }
}
