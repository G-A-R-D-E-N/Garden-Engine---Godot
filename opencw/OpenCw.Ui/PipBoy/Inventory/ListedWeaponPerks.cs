using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed class ListedWeaponPerks(IRecordReader reader, IBarterPerkSource source, IObjectModRecords? mods = null, Func<string, string, double?>? actorValue = null)
{
    public InventoryItem Apply(InventoryItem item)
    {
        if (item.EquipSlot != PlayerInventoryItems.WeaponSlot || item.Stats is not { } stats || item.State is not { } state)
            return item;
        var weapon = new WeaponConditionFacts(item.Id, Keywords(item.Id, state));
        var evaluator = PerkEntryPointEvaluator.ForPlayer(source, actorValue);
        evaluator.WeaponFacts = () => weapon;
        double Damage(double value) => evaluator.ApplyOr(PerkEntryPointEvaluator.ModWeaponAttackDamage, "Player", value);
        static bool IsDamage(ItemStat stat) => stat.Text is null && (stat.Name == PlayerInventoryItems.DamageStat || stat.Name.EndsWith(" damage", StringComparison.Ordinal));
        var total = stats.Where(IsDamage).Sum(stat => stat.Value);
        var scaled = Damage(total);
        var factor = total > 0 && double.IsFinite(scaled) && scaled >= 0 ? scaled / total : 1;
        return item with
        {
            Stats = stats.Select(stat => IsDamage(stat) ? stat with { Value = stat.Value * factor } : stat).ToArray(),
        };
    }

    private IReadOnlyList<string> Keywords(string id, ItemState state)
    {
        IReadOnlyList<string> keywords = reader.KeywordsOf(id);
        if (state.Mods.Count == 0 || mods is null) return keywords;
        var stub = new WeaponInfo(new WeaponCore(0, null, 0, 0, 0, 0, 1), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0), new WeaponPerformance(0, 0, 0)),
            new WeaponLinks(null, null, null) { Keywords = keywords });
        return ObjectModMath.Apply(stub, ObjectModMath.RowsOf(state.Mods, mods)).Links.Keywords;
    }

}
