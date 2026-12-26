using System.Globalization;
using Radicle.Interop;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;

namespace OpenCw.Ui.Tests;

public class SwimSettingsTests
{
    private static SwimSettings Gmst(params (string Id, string Value)[] rows)
    {
        var byId = new System.Collections.Generic.Dictionary<string, double?>();
        foreach (var (id, value) in rows)
            byId[id] = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        return SwimSettings.Read(id => byId.GetValueOrDefault(id));
    }

    [Fact]
    public void BreathCapacityScalesWithEnduranceThroughTheMult()
    {
        var settings = Gmst((SwimSettings.BreathBaseSetting, "10"), (SwimSettings.BreathMultSetting, "0.5"));
        Assert.Equal(10, settings.BreathCapacity(0));
        Assert.Equal(15, settings.BreathCapacity(10));
        Assert.Equal(20, settings.BreathCapacity(20));
    }

    [Fact]
    public void MissingBreathBaseMeansNoBreathMeterRatherThanAnInventedDuration()
    {
        var settings = Gmst((SwimSettings.BreathMultSetting, "0.5"));
        Assert.False(settings.HasBreath);
        Assert.Equal(0, settings.BreathCapacity(10));
        var meter = new BreathMeter(settings);
        var tick = meter.Tick(1, true, 10);
        Assert.Equal(0, tick.DrowningDamage);
        Assert.False(meter.Visible);
    }

    [Fact]
    public void SwimSettingsAreReadThroughTheGmstFloatPath()
    {
        var reader = new FakeRecordReader();
        void Add(string id, string editorId, string value) =>
            reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;
        Add("000001:Test.esm", SwimSettings.BreathBaseSetting, "12");
        Add("000002:Test.esm", SwimSettings.BreathMultSetting, "0.25");
        Add("000003:Test.esm", SwimSettings.BreathDamageSetting, "3");
        Add("000004:Test.esm", SwimSettings.SubmergedDepthSetting, "70");
        Add("000005:Test.esm", SwimSettings.MoveSwimMultSetting, "0.8");
        Add("000006:Test.esm", SwimSettings.MoveSwimRunMultSetting, "1.1");
        var settings = SwimRecordSettings.ReadSwim(reader);
        Assert.Equal(12, settings.BreathBase);
        Assert.Equal(0.25, settings.BreathMult);
        Assert.Equal(3, settings.BreathDamage);
        Assert.Equal(70, settings.SubmergedDepth);
        Assert.Equal(0.8, settings.MoveSwimMult);
        Assert.Equal(1.1, settings.MoveSwimRunMult);
        Assert.Equal(1, settings.SubmergedDepthMeters(70));
    }

    [Fact]
    public void MissingGmstsDegradeToEmptySettings()
    {
        var settings = SwimRecordSettings.ReadSwim(new FakeRecordReader());
        Assert.Equal(SwimSettings.Empty, settings);
        Assert.Equal(0, settings.DrowningDamagePerSecond);
        Assert.Equal(0, settings.SwimSpeedMult(false));
    }

    [Theory]
    [InlineData("not a number")]
    [InlineData("NaN")]
    [InlineData("-5")]
    [InlineData("0")]
    public void UnreadableOrNonPositiveGmstsAreTreatedAsMissing(string raw)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", SwimSettings.BreathBaseSetting).Scalars[GmstSettings.FloatPath] = raw;
        Assert.Equal(SwimSettings.Empty, SwimRecordSettings.ReadSwim(reader));
    }

    [Fact]
    public void SwimSpeedMultPrefersRunAndFallsBackToWalkMult()
    {
        var settings = new SwimSettings(null, null, null, null, 0.8, 1.2);
        Assert.Equal(0.8, settings.SwimSpeedMult(false));
        Assert.Equal(1.2, settings.SwimSpeedMult(true));
        var walkOnly = new SwimSettings(null, null, null, null, 0.8, null);
        Assert.Equal(0.8, walkOnly.SwimSpeedMult(true));
    }
}

public class BreathMeterTests
{
    private static BreathMeter Meter(double breathDamage = 4) =>
        new(new SwimSettings(10, 0.5, breathDamage, 70, null, null));

    [Fact]
    public void SubmergingDrainsBreathAndZeroAppliesDrowningDamagePerSecond()
    {
        var meter = Meter();
        var first = meter.Tick(3, true, 10);
        Assert.Equal(12, first.Breath);
        Assert.Equal(0, first.DrowningDamage);
        var emptied = meter.Tick(15, true, 10);
        Assert.Equal(0, emptied.Breath);
        Assert.Equal(15, meter.Capacity);
        Assert.Equal(12, emptied.DrowningDamage);
        Assert.True(meter.IsDrowning);
        var next = meter.Tick(0.5, true, 10);
        Assert.Equal(2, next.DrowningDamage);
    }

    [Fact]
    public void SurfacingRecoversBreathAtTheDrainRate()
    {
        var meter = Meter();
        meter.Tick(5, true, 10);
        Assert.Equal(10, meter.Breath);
        var surfaced = meter.Tick(2, false, 10);
        Assert.Equal(12, surfaced.Breath);
        Assert.False(meter.IsSubmerged);
    }

    [Fact]
    public void DrowningDamageFlowsIntoPlayerVitals()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var meter = Meter(10);
        var tick = meter.Tick(100, true, 0);
        Assert.True(tick.Drowning);
        vitals.AddHealth(-tick.DrowningDamage);
        Assert.True(vitals.Health < 100);
    }

    [Fact]
    public void WaterDamageAndRadiationApplyWhileInWaterEvenAboveTheSurface()
    {
        var meter = Meter();
        var water = new WaterTypeInfo(2, 0.5, 0);
        var tick = meter.Tick(2, false, 10, water, inWater: true);
        Assert.Equal(4, tick.DrowningDamage);
        Assert.Equal(1, tick.Radiation);
        Assert.Equal(15, tick.Breath);
    }

    [Fact]
    public void MissingBreathSettingsStillApplyWaterHazardWithoutDrowning()
    {
        var meter = new BreathMeter(SwimSettings.Empty);
        var water = new WaterTypeInfo(3, 0, 0);
        var tick = meter.Tick(2, true, 10, water, inWater: true);
        Assert.Equal(6, tick.DrowningDamage);
        Assert.False(tick.Drowning);
        Assert.True(double.IsPositiveInfinity(tick.Breath));
    }

    [Fact]
    public void WaterBreathingSkipsBreathDrainAndDrowning()
    {
        var meter = Meter(10);
        var tick = meter.Tick(30, headSubmerged: true, endurance: 0, water: null, inWater: true, waterBreathing: true);
        Assert.Equal(10, tick.Breath);
        Assert.Equal(0, tick.DrowningDamage);
        Assert.False(tick.Submerged);
        Assert.False(tick.Drowning);
        Assert.False(meter.Visible);
    }

    [Fact]
    public void HeadSubmergedUsesDepthAndBuoyantRestSitsAtTheSurface()
    {
        Assert.True(SwimRules.HeadSubmerged(9, 10, 0.5));
        Assert.False(SwimRules.HeadSubmerged(9.8, 10, 0.5));
        Assert.Equal(10 - 1.71 + 0.5, SwimRules.BuoyantTargetY(10, 1.71, 0.5));
    }
}

public class WaterTypeRecordTests
{
    private const string Water = "0000AA:Test.esm";
    private const string Spell = "0000AB:Test.esm";
    private const string Effect = "0000AC:Test.esm";
    private const string Rads = "0000AD:Test.esm";
    private const string Health = "0000B0:Test.esm";
    private const string Perk = "0000AE:Test.esm";
    private const string Faction = "0000AF:Test.esm";
    private const string Player = "000007:Test.esm";

    private sealed class Facts(bool perk = false, bool faction = false, string id = Player) : IRecipeFacts
    {
        public double? Level => 1;

        public bool? HasPerk(FormKey form) => perk;

        public bool? HasKeyword(FormKey form) => false;

        public bool? InFaction(FormKey form) => faction;

        public bool? IsId(FormKey form) => form.Equals(FakeRecordReader.Key(id));

        public double? Global(FormKey form) => null;

        public int ItemCount(FormKey form) => 0;
    }

    private static RecordCondition Zero(string function, string form) =>
        new(new RadicleCondition(0, 0, RadicleConditionIds.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null), null, FakeRecordReader.Key(form), null, null);

    private static FakeRecordReader Irradiated(out FakeRecord spell, out FakeRecord effect, float magnitude = 10, bool conditional = false)
    {
        var reader = new FakeRecordReader();
        var water = reader.Add(Water, "WATR", "IrradiatedWater");
        water.Scalars[WaterContactSpell.FlagsPath] = "3";
        water.Scalars[WaterContactSpell.ContactSpellPath] = Spell;
        spell = reader.Add(Spell, "SPEL", "WaterRadiationHazard");
        spell.Effects = [new MagicEffectRow(Effect, magnitude, 0, conditional)];
        reader.Add(Rads, "AVIF", "Rads");
        effect = reader.Add(Effect, "MGEF", "WaterRadiationHazardEffect");
        effect.Conditions = 0;
        effect.Scalars["MGEF\\Archetype"] = "0";
        effect.Scalars["MGEF\\Flags"] = "5";
        effect.Links["AVIF"] = [Rads];
        return reader;
    }

    [Fact]
    public void ContactSpellMagnitudeBecomesTheRadiationRate()
    {
        var reader = Irradiated(out _, out _);
        Assert.Equal(new WaterTypeInfo(0, 10, 3), WaterContactSpell.Read(reader, Water).Rates(new Facts()));
        Assert.Equal(new WaterTypeInfo(0, 10, 3), WaterContactSpell.Read(reader, "IrradiatedWater").Rates(new Facts()));
    }

    [Fact]
    public void HealthContactSpellRatesDamagePerSecond()
    {
        var reader = Irradiated(out _, out var effect, magnitude: 4);
        reader.Add(Health, "AVIF", "Health");
        effect.Links["AVIF"] = [Health];
        var water = WaterContactSpell.Read(reader, Water).Rates(new Facts());
        Assert.Equal(4, water.DamagePerSecond);
        Assert.Equal(0, water.RadiationPerSecond);
    }

    [Fact]
    public void SpellAndEffectConditionsExemptThePlayer()
    {
        var reader = Irradiated(out var spell, out var effect, conditional: true);
        spell.EffectRows[0] = [Zero("HasPerk", Perk)];
        effect.Conditions = 1;
        effect.Rows = [Zero("GetInFaction", Faction), Zero("GetIsID", Player)];
        var water = WaterContactSpell.Read(reader, Water);
        Assert.Equal(0, water.Rates(new Facts(id: Player)).RadiationPerSecond);
        effect.Rows = [Zero("GetInFaction", Faction), Zero("GetIsID", Perk)];
        water = WaterContactSpell.Read(reader, Water);
        Assert.Equal(10, water.Rates(new Facts()).RadiationPerSecond);
        Assert.Equal(0, water.Rates(new Facts(perk: true)).RadiationPerSecond);
        Assert.Equal(0, water.Rates(new Facts(faction: true)).RadiationPerSecond);
    }

    [Fact]
    public void ConditionalEffectWithUnreadableConditionsIsRefused()
    {
        var reader = Irradiated(out _, out _, conditional: true);
        Assert.Equal(0, WaterContactSpell.Read(reader, Water).Rates(new Facts()).RadiationPerSecond);
    }

    [Fact]
    public void UnusableContactRowsDoNotDropTheReadableSibling()
    {
        var reader = Irradiated(out var spell, out _);
        spell.Effects = [new MagicEffectRow("", 5, 0, false), new MagicEffectRow(Effect, float.PositiveInfinity, 0, false), new MagicEffectRow(Effect, 10, 0, true)];
        spell.EffectRows[2] = [Zero("HasPerk", Perk)];
        var water = WaterContactSpell.Read(reader, Water);
        Assert.Equal(10, water.Rates(new Facts()).RadiationPerSecond);
        Assert.Equal(0, water.Rates(new Facts(perk: true)).RadiationPerSecond);
    }

    [Fact]
    public void WaterWithoutContactSpellOrNonWaterIsHarmless()
    {
        var reader = Irradiated(out _, out _);
        reader.Records[Water].Scalars.Remove(WaterContactSpell.ContactSpellPath);
        Assert.Empty(WaterContactSpell.Read(reader, Water).Effects);
        Assert.Empty(WaterContactSpell.Read(reader, Spell).Effects);
        Assert.Empty(WaterContactSpell.Read(reader, "0000CC:Test.esm").Effects);
        Assert.Empty(WaterContactSpell.Read(reader, null).Effects);
    }
}

public class HudBreathTests
{
    [Fact]
    public void HudShowsBreathOnlyWhileVisibleAndTracksFraction()
    {
        var hud = new HudState();
        hud.SetBreath(5, 10, true);
        Assert.True(hud.ShowBreath);
        Assert.Equal(0.5, hud.BreathFraction);
        hud.SetBreath(10, 10, false);
        Assert.False(hud.ShowBreath);
        Assert.Equal(1, hud.BreathFraction);
        hud.ClearBreath();
        Assert.False(hud.BreathVisible);
    }

    [Fact]
    public void HudIgnoresNonFiniteBreath()
    {
        var hud = new HudState();
        hud.SetBreath(double.NaN, 10, true);
        Assert.False(hud.BreathVisible);
    }
}
