using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;
using OmodValueType = Radicle.Interop.OmodValueType;
using PerkEntryPointEffect = Radicle.Interop.PerkEntryPointEffect;
using PerkEntryPointsRecord = Radicle.Interop.PerkEntryPointsRecord;

namespace OpenCw.Ui.Tests;

public class MeleeStrengthDamageTests
{
    static WeaponInfo Weapon(int animationType, double baseDamage, string? ammo = null, double ammoDamage = 0, double secondary = 0) =>
        new(new WeaponCore(animationType, ammo, 6, baseDamage, 1, 0, 1) { SecondaryDamage = secondary },
            new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0.5), new WeaponPerformance(ammoDamage, 0, 0)), new WeaponLinks(null, null, null));

    static StrengthDamageSettings Settings(double melee = 0.1, double unarmed = 0.6, List<string>? warnings = null) =>
        new() { MeleeMult = melee, UnarmedMult = unarmed, Warn = message => warnings?.Add(message) };

    static WeaponController Holding(WeaponInfo info, DerivedStrengthDamage derived)
    {
        var store = new PlayerItems();
        store.Add("AMMO1", 10);
        var controller = new WeaponController(store) { StrengthDamageProvider = () => derived };
        Assert.True(controller.Equip("W1", info, clip: 6));
        controller.Draw();
        return controller;
    }

    static WeaponAttack Attack(WeaponController controller, bool power = false)
    {
        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire(power);
        return Assert.Single(attacks);
    }

    [Theory]
    [InlineData(1, 1, 0, 22)]
    [InlineData(6, 10, 0, 40)]
    [InlineData(1, 7, 0, 34)]
    [InlineData(1, 5, 0.25, 35)]
    public void StrengthAndItsModifiersMultiplyMeleeDamage(int animationType, double strength, double modifier, double expected)
    {
        var controller = Holding(Weapon(animationType, 20), Settings().Derive(strength, modifier));

        Assert.Equal(expected, Attack(controller).Damage, 6);
        Assert.Equal(expected, controller.ListedDamage!.Value, 6);
    }

    [Fact]
    public void AFiredGunTakesNoStrength()
    {
        var controller = Holding(Weapon(9, 20, "AMMO1", ammoDamage: 5), Settings().Derive(10));

        var attack = Attack(controller);

        Assert.Equal(25, attack.Damage + attack.AmmoDamage, 6);
    }

    [Fact]
    public void AGunWithoutAmmoSwingsItsSecondaryDamage()
    {
        var struck = StrengthDamage.Applied(Weapon(9, 20, secondary: 10), Settings().Derive(5));

        Assert.Equal(15, struck.BaseDamage, 6);
    }

    [Fact]
    public void HandToHandAddsUnarmedDamageAndNoMeleeFactor()
    {
        var controller = Holding(Weapon(0, 10), Settings().Derive(5));

        Assert.Equal(13, Attack(controller).Damage, 6);
    }

    [Fact]
    public void TypedDamageOnAMeleeWeaponIsNotMultiplied()
    {
        var weapon = Weapon(1, 20) with { Typed = [new WeaponTypedDamage("000001:Test.esm", 8)] };

        var attack = Attack(Holding(weapon, Settings().Derive(10)));

        Assert.Equal(40, attack.Damage, 6);
        Assert.Equal(8, Assert.Single(attack.Typed).Amount, 6);
    }

    [Fact]
    public void AMissingMeleeSettingLeavesDamageUnmultipliedAndWarnsOnce()
    {
        var warnings = new List<string>();
        var settings = new StrengthDamageSettings { UnarmedMult = 0.6, Warn = warnings.Add };

        var derived = settings.Derive(10, 0.25);
        settings.Derive(10, 0.25);

        Assert.Equal(20, StrengthDamage.Applied(Weapon(1, 20), derived).BaseDamage, 6);
        Assert.Contains(StrengthDamageSettings.MeleeSetting, Assert.Single(warnings));
    }

    [Fact]
    public void UnreadStrengthKeepsTheStoredUnarmedDamageAndNoMeleeBonus()
    {
        var derived = Settings().Derive(null, 0.25, 8);

        Assert.Equal(new DerivedStrengthDamage(0, 8), derived);
    }

    [Fact]
    public void TheFactorsComeFromTheirGameSettings()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", StrengthDamageSettings.MeleeSetting).Scalars[GmstSettings.FloatPath] = "0.25";
        reader.Add("000002:Test.esm", "GMST", StrengthDamageSettings.UnarmedSetting).Scalars[GmstSettings.FloatPath] = "0.5";

        Assert.True(StrengthDamageSettings.TryRead(reader, out var settings));

        Assert.Equal(new DerivedStrengthDamage(1, 2), settings.Derive(4));
    }

    [Theory]
    [InlineData(StrengthDamageSettings.MeleeSetting)]
    [InlineData("000001:Test.esm|" + GmstSettings.FloatPath)]
    public void AStrengthSettingThatCannotBeReadIsNotTakenAsMissing(string failing)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", StrengthDamageSettings.MeleeSetting).Scalars[GmstSettings.FloatPath] = "0.25";
        reader.Add("000002:Test.esm", "GMST", StrengthDamageSettings.UnarmedSetting).Scalars[GmstSettings.FloatPath] = "0.5";
        reader.Failing.Add(failing);

        Assert.False(StrengthDamageSettings.TryRead(reader, out _));
        reader.Failing.Clear();

        Assert.True(StrengthDamageSettings.TryRead(reader, out var settings));
        Assert.Equal(new DerivedStrengthDamage(1, 2), settings.Derive(4));
    }

    [Fact]
    public void StrengthSettingsNoPluginDefinesStillCountAsRead() =>
        Assert.True(StrengthDamageSettings.TryRead(new FakeRecordReader(), out _));

    [Fact]
    public void APowerAttackScalesTheStrengthenedDamage()
    {
        var controller = Holding(Weapon(1, 20), Settings().Derive(5));
        controller.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2), shape: new MeleeShapeTuning(SneakAttackMultiplier: 1));

        Assert.Equal(60, Attack(controller, power: true).Damage, 6);
    }

    [Fact]
    public void AnNpcHitSplitsByTheStrengthenedWeaponItsDamageCameFrom()
    {
        var held = Weapon(1, 20) with { Typed = [new WeaponTypedDamage("DMGT1", 20)] };
        var struck = StrengthDamage.Applied(held, new DerivedStrengthDamage(1, 0));
        var tunables = OpenCommonwealth.NpcCombatProfile.From(OpenCommonwealth.CombatTunables.Default, struck, 0, 100, null);

        var carried = tunables.Attack.DamageWeapon!;
        var weights = WeaponDamageChannels.Of(carried.BaseDamage, carried.Typed, new Dictionary<string, DamageType> { ["DMGT1"] = DamageType.Energy });
        var split = DamageResistanceCurve.Split(tunables.AttackDamage, weights);

        Assert.Equal(2, split.Count);
        Assert.Equal((DamageType.Ballistic, 40.0), (split[0].Type, split[0].Amount));
        Assert.Equal((DamageType.Energy, 20.0), (split[1].Type, split[1].Amount));
    }

    [Fact]
    public void AnNpcWhoseStrengthLeavesNoDamageDoesNotGetTheBaselineDamage()
    {
        var held = Weapon(1, 20);
        var struck = StrengthDamage.Applied(held, new DerivedStrengthDamage(-1, 0));

        var tunables = OpenCommonwealth.NpcCombatProfile.From(OpenCommonwealth.CombatTunables.Default, struck, 0, 100, null, recorded: held);

        Assert.Equal(0f, tunables.AttackDamage);
    }
}

public class RangedFalloffTests
{
    static WeaponInfo Gun(double? min = 500, double max = 2000, double? outside = 0.5) =>
        new(new WeaponCore(9, "AMMO1", 6, 40, 0, max, 1) { MinRange = min, OutOfRangeDamageMult = outside },
            new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    static WeaponController Holding(WeaponInfo info, float? rangePerk = null)
    {
        var store = new PlayerItems();
        store.Add("AMMO1", 10);
        var controller = new WeaponController(store);
        if (rangePerk is { } factor)
        {
            var perk = new FormKey("Test.esm", 0x500);
            var record = new PerkEntryPointsRecord(perk, [new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModWeaponRange, PerkEntryPointEvaluator.MultiplyValue, (byte)1, factor, [])]);
            controller.Perks = new PerkEntryPointEvaluator(_ => [new HeldPerk(perk, 1)], _ => record, (_, _) => true);
        }
        Assert.True(controller.Equip("W1", info, clip: 6));
        controller.Draw();
        return controller;
    }

    static double DamageAt(WeaponInfo info, double distance, float? rangePerk = null) =>
        Holding(info, rangePerk).Struck(info, distance).BaseDamage;

    [Theory]
    [InlineData(0, 40)]
    [InlineData(500, 40)]
    [InlineData(1250, 30)]
    [InlineData(2000, 20)]
    [InlineData(5000, 20)]
    public void DamageFallsLinearlyBetweenTheTwoRanges(double distance, double expected) =>
        Assert.Equal(expected, DamageAt(Gun(), distance), 4);

    [Fact]
    public void ARangePerkStretchesBothRanges() =>
        Assert.Equal(35.5556, DamageAt(Gun(), 1250, rangePerk: 1.5f), 4);

    [Theory]
    [InlineData(500, 2000, 1.0, 5000, 40)]
    [InlineData(500, 2000, 0.0, 2000, 0)]
    [InlineData(1000, 1000, 0.5, 1000, 40)]
    [InlineData(1000, 1000, 0.5, 1000.1, 20)]
    [InlineData(2000, 1000, 0.5, 1500, 40)]
    [InlineData(2000, 1000, 0.5, 2500, 20)]
    public void TheEdgeRangesFollowTheNearRangeFirst(double min, double max, double outside, double distance, double expected) =>
        Assert.Equal(expected, DamageAt(Gun(min, max, outside), distance), 4);

    [Fact]
    public void APerkThatDrivesDamageBelowZeroIsNotUndoneByRange()
    {
        var perk = new FormKey("Test.esm", 0x501);
        var record = new PerkEntryPointsRecord(perk, [new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, (byte)1, -30f, [])]);
        var controller = Holding(Gun());
        controller.Perks = new PerkEntryPointEvaluator(_ => [new HeldPerk(perk, 1)], _ => record, (_, _) => true);
        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire();
        var attack = Assert.Single(attacks);

        Assert.Equal(10, attack.Damage, 4);
        Assert.Equal(0, controller.AtRange(attack, 5000).Damage, 4);
    }

    [Fact]
    public void AShotThatFallsOffToNothingStillCarriesAFlatDamagePerk()
    {
        var perk = new FormKey("Test.esm", 0x503);
        var record = new PerkEntryPointsRecord(perk, [new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, (byte)1, 10f, [])]);
        var gun = Gun(outside: 0) with { Typed = [new WeaponTypedDamage("000001:Test.esm", 10)] };
        var controller = Holding(gun);
        controller.Perks = new PerkEntryPointEvaluator(_ => [new HeldPerk(perk, 1)], _ => record, (_, _) => true);
        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire();

        var far = controller.AtRange(Assert.Single(attacks), 5000);
        var (info, factor) = controller.PerkedAt(gun, 5000);

        Assert.Equal(8, far.Damage, 4);
        Assert.Equal(2, Assert.Single(far.Typed).Amount, 4);
        Assert.Equal(10, (info.BaseDamage + info.AmmoDamage + info.TypedDamage) * factor, 4);
    }

    [Fact]
    public void RangeThatBringsDamageBackAboveZeroRebuildsItFromTheUnperkedShot()
    {
        var perk = new FormKey("Test.esm", 0x502);
        var record = new PerkEntryPointsRecord(perk, [new PerkEntryPointEffect(0, 0, PerkEntryPointEvaluator.ModWeaponAttackDamage, PerkEntryPointEvaluator.AddValue, (byte)1, -55f, [])]);
        var controller = Holding(Gun(outside: 1.5) with { Typed = [new WeaponTypedDamage("000001:Test.esm", 10)] });
        controller.Perks = new PerkEntryPointEvaluator(_ => [new HeldPerk(perk, 1)], _ => record, (_, _) => true);
        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire();
        var attack = Assert.Single(attacks);

        var far = controller.AtRange(attack, 1250);

        Assert.Equal(0, attack.Damage, 4);
        Assert.Equal(6, far.Damage, 4);
        Assert.Equal(1.5, Assert.Single(far.Typed).Amount, 4);
    }

    [Fact]
    public void AnOwnersRangeFactorIsReadForEveryShot()
    {
        var factor = 1.0;
        var profile = new RangedFalloffProfile(Gun(), () => factor);
        Assert.Equal(0.75, profile.Multiplier(1250)!.Value, 4);

        factor = 3;

        Assert.Equal(1, profile.Multiplier(1250)!.Value, 4);
    }

    [Fact]
    public void AMeleeSwingHasNoFalloff()
    {
        var blade = new WeaponInfo(new WeaponCore(1, null, 0, 40, 1, 2000, 1) { MinRange = 500, OutOfRangeDamageMult = 0.5 },
            new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

        Assert.Equal(40, DamageAt(blade, 5000), 4);
    }

    [Fact]
    public void TypedDamageFallsOffWithTheShot()
    {
        var gun = Gun() with { Typed = [new WeaponTypedDamage("000001:Test.esm", 10)] };
        var controller = Holding(gun);

        Assert.Equal(7.5, Assert.Single(controller.Struck(gun, 1250).Typed).Amount, 4);

        var attacks = new List<WeaponAttack>();
        controller.Attacked += attacks.Add;
        controller.Fire();
        var attack = controller.AtRange(Assert.Single(attacks), 1250);

        Assert.Equal(30, attack.Damage, 4);
        Assert.Equal(7.5, Assert.Single(attack.Typed).Amount, 4);
    }

    [Theory]
    [InlineData(null, 0.5)]
    [InlineData(500.0, null)]
    public void AWeaponMissingAFalloffValueKeepsFullDamage(double? min, double? outside)
    {
        var gun = Gun(min, outside: outside);

        Assert.Null(RangedFalloff.Multiplier(gun, 1250));
        Assert.Equal(40, DamageAt(gun, 1250), 4);
    }

    [Fact]
    public void TheWeaponRecordSuppliesTheFalloffAndSecondaryValues()
    {
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "9",
            ["WEAP\\MinRange"] = "500",
            ["WEAP\\OutOfRangeDamageMult"] = "1.5",
            ["WEAP\\SecondaryDamage"] = "7",
        };

        var info = WeaponInfo.Read(path => fields.GetValueOrDefault(path), _ => null, _ => 0);

        Assert.Equal(500, info.Core.MinRange);
        Assert.Equal(1.5, info.Core.OutOfRangeDamageMult);
        Assert.Equal(7, info.Core.SecondaryDamage);
    }

    [Fact]
    public void ObjectModsChangeTheFalloffValues()
    {
        static OmodPropertyEntry Set(ushort property, float value) =>
            new((byte)OmodValueType.Float, 0, property, System.BitConverter.SingleToUInt32Bits(value), 0, 0f, null);

        var modded = ObjectModMath.Apply(Gun(),
            [Set(WeaponProperty.MinRange, 800), Set(WeaponProperty.OutOfRangeDamageMult, 0.25f), Set(WeaponProperty.SecondaryDamage, 9)]);

        Assert.Equal(800, modded.Core.MinRange);
        Assert.Equal(0.25, modded.Core.OutOfRangeDamageMult);
        Assert.Equal(9, modded.Core.SecondaryDamage);
    }
}
