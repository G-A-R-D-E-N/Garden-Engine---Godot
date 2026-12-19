namespace OpenCw.Ui.Tests.Gameplay
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

public sealed class FurnitureAndSleepTests
{
    private static FakeRecordReader ReaderWithGmst(params (string Id, string EditorId, string Path, string Value)[] rows)
    {
        var reader = new FakeRecordReader();
        foreach (var row in rows)
        {
            var record = reader.Add(row.Id, "GMST", row.EditorId);
            record.Scalars[row.Path] = row.Value;
        }
        return reader;
    }

    private static SleepWaitSettings Settings(int healPerHour = 0, int wellRested = 6) =>
        new(1, 12, wellRested, healPerHour > 0 ? healPerHour / 100.0 : 0, "000201:Fallout4.esm", "000202:Fallout4.esm");

    [Fact]
    public void Sleep_settings_read_wait_limits_and_spells_from_gmst_and_spel_records()
    {
        var reader = ReaderWithGmst(
            ("000001:Fallout4.esm", "iMinWaitHours", GmstSettings.IntegerPath, "2"),
            ("000002:Fallout4.esm", "iMaxWaitHours", GmstSettings.IntegerPath, "9"),
            ("000003:Fallout4.esm", "iHoursToWellRested", GmstSettings.IntegerPath, "5"),
            ("000004:Fallout4.esm", "fSleepHealFractionPerHour", GmstSettings.FloatPath, "0.25"));
        reader.Add("000201:Fallout4.esm", "SPEL", "WellRested");
        reader.Add("000202:Fallout4.esm", "SPEL", "LoversEmbrace");

        var settings = SleepWaitSettings.Read(reader);

        Assert.Equal(2, settings.MinHours);
        Assert.Equal(9, settings.MaxHours);
        Assert.Equal(5, settings.WellRestedHours);
        Assert.Equal(0.25, settings.HealFractionPerHour);
        Assert.Equal("000201:Fallout4.esm", settings.WellRestedSpell);
        Assert.Equal("000202:Fallout4.esm", settings.LoversEmbraceSpell);
        Assert.Equal(0.5, settings.HealFractionFor(2));
        Assert.True(settings.GrantsWellRested(5, true));
        Assert.False(settings.GrantsWellRested(5, false));
    }

    [Fact]
    public void Sleep_settings_heal_fully_when_no_gmst_scales_the_heal()
    {
        var settings = SleepWaitSettings.Read(new FakeRecordReader());
        Assert.Equal(1, settings.MinHours);
        Assert.Equal(24, settings.MaxHours);
        Assert.Equal(0, settings.WellRestedHours);
        Assert.Equal(1, settings.HealFractionFor(1));
        Assert.Equal(0, settings.HealFractionFor(0));
    }

    [Fact]
    public void Furn_sleep_flag_is_read_from_the_kywd_keyword_not_a_hardcoded_list()
    {
        var reader = new FakeRecordReader();
        reader.Add("00009306:Fallout4.esm", "KYWD", "IsSleepFurniture");
        var workbenchBed = reader.Add("000300:Fallout4.esm", "FURN", "BedA");
        workbenchBed.Links["KWDA"] = new[] { "00009306:Fallout4.esm" };
        var chair = reader.Add("000301:Fallout4.esm", "FURN", "ChairA");

        Assert.True(FurnitureSleepFacts.IsSleepFurniture(reader, "000300:Fallout4.esm"));
        Assert.False(FurnitureSleepFacts.IsSleepFurniture(reader, "000301:Fallout4.esm"));
        Assert.False(FurnitureSleepFacts.IsSleepFurniture(reader, "000302:Fallout4.esm"));
    }

    [Fact]
    public void Owned_bed_requires_sleep_furniture_and_workshop_bed_keyword_or_player_ownership()
    {
        var reader = new FakeRecordReader();
        reader.Add("00009306:Fallout4.esm", "KYWD", "IsSleepFurniture");
        reader.Add("00009307:Fallout4.esm", "KYWD", "WorkshopBedObject");
        var owned = reader.Add("000310:Fallout4.esm", "FURN", "OwnedBed");
        owned.Links["KWDA"] = new[] { "00009306:Fallout4.esm", "00009307:Fallout4.esm" };
        var wild = reader.Add("000311:Fallout4.esm", "FURN", "WildBed");
        wild.Links["KWDA"] = new[] { "00009306:Fallout4.esm" };
        var chair = reader.Add("000312:Fallout4.esm", "FURN", "Chair");
        chair.Links["KWDA"] = new[] { "00009307:Fallout4.esm" };

        Assert.True(FurnitureSleepFacts.IsOwnedBed(reader, "000310:Fallout4.esm", _ => false));
        Assert.True(FurnitureSleepFacts.IsOwnedBed(reader, "000311:Fallout4.esm", _ => true));
        Assert.False(FurnitureSleepFacts.IsOwnedBed(reader, "000311:Fallout4.esm", _ => false));
        Assert.False(FurnitureSleepFacts.IsOwnedBed(reader, "000312:Fallout4.esm", _ => true));
    }

    [Fact]
    public void Wait_and_sleep_are_blocked_by_enemies_airborne_swimming_and_sleep_radiation()
    {
        var settings = Settings();
        var now = new GameClock(0, 600);
        var enemy = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 3, EnemiesNearby = true }, settings, now, 50, 100);
        var air = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 3, Airborne = true, BedIsSleepFurniture = true }, settings, now, 50, 100);
        var swim = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 3, Swimming = true }, settings, now, 50, 100);
        var rads = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 3, RadiationRate = 2, BedIsSleepFurniture = true }, settings, now, 50, 100);
        var waitRads = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 3, RadiationRate = 2 }, settings, now, 50, 100);

        Assert.True(enemy.Blocked);
        Assert.Contains("enemies", enemy.BlockMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(now, enemy.NewClock);
        Assert.True(air.Blocked);
        Assert.True(swim.Blocked);
        Assert.True(rads.Blocked);
        Assert.False(waitRads.Blocked);
    }

    [Fact]
    public void Wait_advances_clock_without_healing_and_clamps_to_gmst_limits()
    {
        var settings = Settings();
        var now = new GameClock(1, 23 * 60);
        var outcome = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 99 }, settings, now, 20, 100);

        Assert.False(outcome.Blocked);
        Assert.Equal(now.AddHours(12), outcome.NewClock);
        Assert.Equal(0, outcome.HealAmount);
        Assert.Empty(outcome.SpellIds);
    }

    [Fact]
    public void Bed_sleep_heals_by_gmst_fraction_and_grants_well_rested_only_on_owned_bed()
    {
        var settings = Settings(healPerHour: 10, wellRested: 4);
        var now = new GameClock(0, 20 * 60);
        var owned = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 4, BedKey = "000310:Fallout4.esm", BedIsSleepFurniture = true, BedOwned = true, SpousePresent = true }, settings, now, 20, 100);
        var wild = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 4, BedKey = "000311:Fallout4.esm", BedIsSleepFurniture = true, BedOwned = false, SpousePresent = true }, settings, now, 20, 100);
        var shortSleep = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 2, BedIsSleepFurniture = true, BedOwned = true }, settings, now, 20, 100);

        Assert.Equal(now.AddHours(4), owned.NewClock);
        Assert.Equal(32, owned.HealAmount);
        Assert.True(owned.WellRested);
        Assert.True(owned.LoversEmbrace);
        Assert.Equal(new[] { "000201:Fallout4.esm", "000202:Fallout4.esm" }, owned.SpellIds);
        Assert.False(wild.WellRested);
        Assert.False(wild.LoversEmbrace);
        Assert.Empty(wild.SpellIds);
        Assert.Equal(16, shortSleep.HealAmount);
        Assert.False(shortSleep.WellRested);
    }

    [Fact]
    public void Wait_duration_model_blocks_confirm_with_gate_states_and_gmst_range()
    {
        var context = new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 3, EnemiesNearby = true, BedIsSleepFurniture = true };
        var settings = Settings();
        var options = settings.ToWaitOptions(SleepWaitGate.BlocksFor(context));
        var model = new WaitDurationModel(new GameClock(0, 600), WaitMode.Sleep, options);
        model.SetActiveStates(SleepWaitGate.ActiveStatesFor(context));

        Assert.False(model.CanConfirm);
        Assert.Contains("enemies", model.BlockMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(model.Confirm());
        Assert.Equal(12, model.MaxHours);
    }
}
}

namespace OpenCw.Ui.Tests.Gameplay
{
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;
using SleepWaitContext = OpenCommonwealth.Services.Ui.Dialogs.SleepWaitContext;

public sealed class BedSleepRuleTests
{
    [Fact]
    public void Bed_owned_by_someone_else_is_refused_with_the_gmst_message()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", OwnedBedRule.MessageSetting).Scalars[GmstSettings.StringPath] = "owned bed text";

        Assert.Equal("owned bed text", OwnedBedRule.Refusal(reader, "000002:Fallout4.esm", false));
        Assert.Null(OwnedBedRule.Refusal(reader, "000002:Fallout4.esm", true));
        Assert.Null(OwnedBedRule.Refusal(reader, null, false));
        Assert.Null(OwnedBedRule.Refusal(reader, "", false));
        Assert.Equal("", OwnedBedRule.Refusal(new FakeRecordReader(), "000002:Fallout4.esm", false));
    }

    [Theory]
    [InlineData(false, 80)]
    [InlineData(true, 0)]
    public void Bed_sleep_restores_all_health_except_in_survival(bool survival, double healed)
    {
        var settings = SleepWaitSettings.Read(new FakeRecordReader());
        var context = new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 1, BedIsSleepFurniture = true, Survival = survival };

        Assert.Equal(healed, SleepWaitService.Apply(context, settings, new GameClock(0, 600), 20, 100).HealAmount);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    public void A_seated_player_is_not_airborne(bool grounded, bool swimming, bool seated, bool airborne) =>
        Assert.Equal(airborne, SleepWaitRules.IsAirborne(grounded, swimming, seated));
}
}
