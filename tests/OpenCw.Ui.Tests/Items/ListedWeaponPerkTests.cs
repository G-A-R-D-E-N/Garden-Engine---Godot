using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class ListedWeaponPerkTests
{
    private const string Rifle = "000100:Synthetic.esp";
    private const string Pistol = "000101:Synthetic.esp";
    private const string Mod = "000102:Synthetic.esp";
    private static readonly FormKey Perk = new("Synthetic.esp", 0x200);
    private static readonly FormKey RifleKeyword = new("Synthetic.esp", 0x201);

    private sealed class Perks(PerkEntryPointsRecord record) : IBarterPerkSource
    {
        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => [new HeldPerk(Perk, 1)];

        public PerkEntryPointsRecord? EntryPoints(FormKey perk) => record;

        public IRecipeFacts? Facts(BarterActor actor) => null;
    }

    private sealed class KeywordMod : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) =>
            [new((byte)OmodValueType.FormInt, 2, WeaponProperty.Keywords, 0, 0, 0, RifleKeyword)];
    }

    private static PerkEntryPointsRecord Damage(sbyte tab, byte function = PerkEntryPointEvaluator.MultiplyValue, float value = 2f)
    {
        var condition = new RecipeCondition(
            new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, RifleKeyword, null, null);
        var effect = new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModWeaponAttackDamage, function, 1, value,
            [new PerkEntryPointTab(tab, [condition])]);
        return new PerkEntryPointsRecord(Perk, [effect]);
    }

    private static ListedWeaponPerks Listed(sbyte tab, byte function = PerkEntryPointEvaluator.MultiplyValue, float value = 2f)
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP").Links["KWDA"] = [RecordKey.Format(RifleKeyword)];
        reader.Add(Pistol, "WEAP");
        return new ListedWeaponPerks(reader, new Perks(Damage(tab, function, value)), new KeywordMod());
    }

    private static PerkEntryPointEvaluator Evaluator() =>
        new(_ => [new HeldPerk(Perk, 1)], _ => Damage(1), (_, _) => true);

    private static InventoryItem Weapon(string id, params string[] mods) => new(id, id, "Weapons", 1, 1)
    {
        EquipSlot = PlayerInventoryItems.WeaponSlot,
        State = new ItemState(mods),
        Stats = [new(PlayerInventoryItems.DamageStat, 10), new(PipBoyItemCardStats.EnergyDamageStat, 4), new(PipBoyItemCardStats.RangeStat, 100)],
    };

    private static double[] Values(InventoryItem item) => item.Stats!.Select(stat => stat.Value).ToArray();

    [Fact]
    public void AWeaponTabConditionIsTestedAgainstEachListedWeapon()
    {
        var perks = Listed(1);

        Assert.Equal(new double[] { 20, 8, 100 }, Values(perks.Apply(Weapon(Rifle))));
        Assert.Equal(new double[] { 10, 4, 100 }, Values(perks.Apply(Weapon(Pistol))));
        Assert.Equal(new double[] { 20, 8, 100 }, Values(perks.Apply(Weapon(Pistol, Mod))));
    }

    [Theory]
    [InlineData(true, false, 20)]
    [InlineData(false, false, 10)]
    [InlineData(false, true, 20)]
    public void AShotTestsAWeaponTabConditionAgainstTheHeldWeaponAndItsMods(bool keyword, bool modded, double expected)
    {
        var store = new PlayerItems();
        store.Add("AMMO1", 10);
        var controller = new WeaponController(store, mods: new KeywordMod()) { Perks = Evaluator() };
        var info = new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 10, 0, 3000, 1),
            new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0), WeaponTimingFlags.None),
            new WeaponLinks(null, null, null) { Keywords = keyword ? [RecordKey.Format(RifleKeyword)] : [] });
        Assert.True(controller.Equip(Rifle, info, clip: 6, item: new ItemState(modded ? [Mod] : [])));
        controller.Draw();
        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;

        controller.Fire();

        Assert.Equal(expected, Assert.Single(attacks).Damage, 3);
    }

    [Fact]
    public void AnEvaluatorWithNoWeaponSkipsAWeaponTabEffect() =>
        Assert.Equal(10, Evaluator().WeaponDamage("Player", 10));

    [Fact]
    public void ATargetTabNeverAppliesToAListedWeapon() =>
        Assert.Equal(new double[] { 10, 4, 100 }, Values(Listed(2).Apply(Weapon(Rifle))));

    [Fact]
    public void AnAddValuePerkKeepsTypedDamageOnThePhysicalFactor() =>
        Assert.Equal(new double[] { 20, 8, 100 }, Values(Listed(1, PerkEntryPointEvaluator.AddValue, 14f).Apply(Weapon(Rifle))));
}
