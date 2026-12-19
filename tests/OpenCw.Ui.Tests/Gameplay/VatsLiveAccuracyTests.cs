using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Vats;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public class VatsLiveAccuracyTests
{
    private static WeaponInfo RangedWeapon(
        float? minCone = 1.5f,
        float? maxCone = 4.0f,
        float? sightsMult = 0.65f,
        float? stability = 0.5f,
        double maxRange = 1500.0,
        bool hasScope = false,
        bool automatic = false) =>
        new(
            new WeaponCore(AnimationType: 8, AmmoKey: "000100:Fallout4.esm", Capacity: 12, BaseDamage: 24, Reach: 1, MaxRange: maxRange, ProjectileCount: 1),
            new WeaponTiming(
                new WeaponAnimationTiming(0.2, 2.0, 0.2),
                new WeaponPerformance(0, 1.0, 20.0),
                new WeaponTimingFlags(automatic: automatic, hasScope: hasScope)),
            new WeaponLinks(Recoil: null, ZoomKey: null, ProjectileKey: null)
            {
                AimConeMinDegrees = minCone,
                AimConeMaxDegrees = maxCone,
                AimConeIronSightsMultiplier = sightsMult,
                AimBaseStability = stability,
            });

    private static OmodPropertyEntry FloatMod(byte functionType, ushort property, float value) =>
        new((byte)OmodValueType.Float, functionType, property, BitConverter.SingleToUInt32Bits(value), 0, value, null);

    [Fact]
    public void PrecisionAimModelProducesHigherLiveVatsChanceThanWideSpread()
    {
        var settings = VatsTestSettings.Exe;
        var precision = RangedWeapon(minCone: 0.5f, maxCone: 1.5f, maxRange: 1800.0);
        var spread = RangedWeapon(minCone: 4.0f, maxCone: 12.0f, maxRange: 1800.0);

        var precisionChance = VatsChance.Fraction(settings, new VatsChanceInput(600f, precision.AnimationType, (float)precision.MaxRange, precision.AimConeMaxDegrees, VatsAssumptions.ConservativeWeaponAccuracy, 5f, 0, 1f, 75));
        var spreadChance = VatsChance.Fraction(settings, new VatsChanceInput(600f, spread.AnimationType, (float)spread.MaxRange, spread.AimConeMaxDegrees, VatsAssumptions.ConservativeWeaponAccuracy, 5f, 0, 1f, 75));

        Assert.NotNull(precisionChance);
        Assert.NotNull(spreadChance);
        Assert.True(precisionChance > spreadChance, $"Expected precision VATS chance ({precisionChance}) > spread ({spreadChance})");
    }

    [Fact]
    public void WeaponInfoReaderReadsAllAimModelAccuracyFields()
    {
        const string aimKey = "000800:Fallout4.esm";
        var aimFields = new Dictionary<string, string>
        {
            ["AMDL\\ConeOfFireMinAngle"] = "1.25",
            ["AMDL\\ConeOfFireMaxAngle"] = "4.5",
            ["AMDL\\ConeOfFireIronSightsMult"] = "0.55",
            ["AMDL\\StabilityBaseStability"] = "0.85",
        };
        var weaponFields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "8",
            ["WEAP\\MaxRange"] = "1800",
        };

        var weapon = WeaponInfo.Read(
            p => weaponFields.GetValueOrDefault(p),
            p => p == "WEAP\\AimModel" ? aimKey : null,
            linkedField: (k, p) => k == aimKey ? aimFields.GetValueOrDefault(p) : null);

        Assert.Equal(1.25f, weapon.AimConeMinDegrees);
        Assert.Equal(4.5f, weapon.AimConeMaxDegrees);
        Assert.Equal(0.55f, weapon.AimConeIronSightsMultiplier);
        Assert.Equal(0.85f, weapon.AimBaseStability);
    }

    [Fact]
    public void OmodAccuracyModsRaiseVatsHitChanceViaGmstConeAndRange()
    {
        var settings = VatsTestSettings.Exe;
        var stock = RangedWeapon(minCone: 3.0f, maxCone: 8.0f, sightsMult: 0.9f, stability: 0.1f, maxRange: 900.0, hasScope: false);
        var modded = ObjectModMath.Apply(stock, [
            FloatMod(1, WeaponProperty.AimModelMinConeDegrees, -0.5f),
            FloatMod(1, WeaponProperty.AimModelMaxConeDegrees, -0.5f),
            FloatMod(1, WeaponProperty.AimModelConeIronSightsMult, -0.35f),
            FloatMod(2, WeaponProperty.AimModelBaseStability, 0.7f),
            FloatMod(1, WeaponProperty.MaxRange, 0.5f),
        ]);

        Assert.True(modded.AimConeMinDegrees < stock.AimConeMinDegrees);
        Assert.True(modded.AimConeMaxDegrees < stock.AimConeMaxDegrees);
        Assert.True(modded.AimConeIronSightsMultiplier < stock.AimConeIronSightsMultiplier);
        Assert.True(modded.AimBaseStability > stock.AimBaseStability);
        Assert.True(modded.MaxRange > stock.MaxRange);

        var stockChance = VatsChance.Fraction(settings, new VatsChanceInput(600f, stock.AnimationType, (float)stock.MaxRange, stock.AimConeMaxDegrees, VatsAssumptions.ConservativeWeaponAccuracy, 5f, 0, 1f, 75));
        var moddedChance = VatsChance.Fraction(settings, new VatsChanceInput(600f, modded.AnimationType, (float)modded.MaxRange, modded.AimConeMaxDegrees, VatsAssumptions.ConservativeWeaponAccuracy, 5f, 0, 1f, 75));

        Assert.NotNull(stockChance);
        Assert.NotNull(moddedChance);
        Assert.True(moddedChance > stockChance, $"Expected modded VATS chance ({moddedChance}) > stock ({stockChance})");
    }

    [Fact]
    public void MeleeWeaponReturnsNullFromRangedVatsChance()
    {
        var settings = VatsTestSettings.Exe;
        var melee = new WeaponInfo(
            new WeaponCore(AnimationType: 3, AmmoKey: null, Capacity: 0, BaseDamage: 30, Reach: 1.2, MaxRange: 0, ProjectileCount: 1),
            new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 1, 25)),
            new WeaponLinks(null, null, null));

        var chance = VatsChance.Fraction(settings, new VatsChanceInput(100f, melee.AnimationType, (float)melee.MaxRange, melee.AimConeMaxDegrees, VatsAssumptions.ConservativeWeaponAccuracy, 5f, 0, 1f, 75));
        Assert.Null(chance);
    }
}
