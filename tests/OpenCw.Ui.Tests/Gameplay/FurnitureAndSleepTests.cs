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
        var now = new GameClock(0, 600);
        var enemy = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 3, EnemiesNearby = true }, now);
        var air = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 3, Airborne = true, BedIsSleepFurniture = true }, now);
        var swim = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 3, Swimming = true }, now);
        var rads = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 3, RadiationRate = 2, BedIsSleepFurniture = true }, now);
        var waitRads = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 3, RadiationRate = 2 }, now);

        Assert.True(enemy.Blocked);
        Assert.Contains("enemies", enemy.BlockMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(now, enemy.NewClock);
        Assert.True(air.Blocked);
        Assert.False(air.RestoresCondition);
        Assert.True(swim.Blocked);
        Assert.True(rads.Blocked);
        Assert.True(waitRads.Blocked);
    }

    [Fact]
    public void Wait_advances_clock_without_restoring_and_clamps_to_the_menu_hours()
    {
        var now = new GameClock(1, 23 * 60);
        var outcome = SleepWaitService.Apply(new SleepWaitContext { Mode = WaitMode.Wait, Hours = 99 }, now);

        Assert.False(outcome.Blocked);
        Assert.Equal(SleepWaitHours.Max, outcome.Hours);
        Assert.Equal(now.AddHours(SleepWaitHours.Max), outcome.NewClock);
        Assert.False(outcome.RestoresCondition);
    }

    [Fact]
    public void Wait_duration_model_blocks_confirm_with_gate_states_and_menu_range()
    {
        var context = new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 3, EnemiesNearby = true, BedIsSleepFurniture = true };
        var options = SleepWaitHours.Options(SleepWaitGate.BlocksFor(context), WaitMode.Sleep, false, SleepBedType.Bed);
        var model = new WaitDurationModel(new GameClock(0, 600), WaitMode.Sleep, options);
        model.SetActiveStates(SleepWaitGate.ActiveStatesFor(context));

        Assert.False(model.CanConfirm);
        Assert.Contains("enemies", model.BlockMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(model.Confirm());
        Assert.Equal(SleepWaitHours.Max, model.MaxHours);
    }
}
}

namespace OpenCw.Ui.Tests.Gameplay
{
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;
using SleepWaitContext = OpenCommonwealth.Services.Ui.Dialogs.SleepWaitContext;

[Collection("PlayerHealth")]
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

    [Fact]
    public void A_failed_cell_lookup_is_unknown_and_a_cell_without_a_location_is_empty()
    {
        Assert.Null(OwnedBedRule.CellLocation(null));
        Assert.Equal("", OwnedBedRule.CellLocation(() => null));
        Assert.Equal("000003:Fallout4.esm", OwnedBedRule.CellLocation(() => "000003:Fallout4.esm"));
    }

    [Theory]
    [InlineData(true, true, false, true, false, true)]
    [InlineData(true, false, false, false, true, false)]
    [InlineData(false, false, true, false, false, true)]
    [InlineData(false, false, true, true, true, false)]
    [InlineData(false, false, false, false, true, true)]
    [InlineData(false, false, false, false, false, false)]
    public void Owned_bed_is_open_once_its_location_is_cleared_or_its_owner_is_gone(bool inLocation, bool cleared, bool factionOwner, bool memberLoaded, bool ownerDead, bool exempt) =>
        Assert.Equal(exempt, OwnedBedRule.Exempt(inLocation, cleared, factionOwner, () => memberLoaded, () => ownerDead));

    [Fact]
    public void A_faction_bed_stays_refused_while_a_loaded_actor_may_be_a_member()
    {
        Assert.True(OwnedBedRule.MayHaveLoadedMember(new int?[] { -1, null }));
        Assert.True(OwnedBedRule.MayHaveLoadedMember(new int?[] { -1, 0 }));
        Assert.False(OwnedBedRule.MayHaveLoadedMember(new int?[] { -1, -1 }));
        Assert.False(OwnedBedRule.MayHaveLoadedMember(Array.Empty<int?>()));
    }

    [Theory]
    [InlineData(null, "refA", "base", true)]
    [InlineData(null, "refA", "other", false)]
    [InlineData("refB", "refA", "base", false)]
    [InlineData("refB", "refB", "base", true)]
    public void A_named_owner_reference_is_the_only_actor_that_counts_as_the_owner(string? designatedRef, string actorRef, string actorBase, bool isOwner) =>
        Assert.Equal(isOwner, OwnedBedRule.IsOwnerActor(designatedRef, "base", actorRef, actorBase, (a, b) => a == b));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bed_sleep_restores_condition_on_every_difficulty(bool survival)
    {
        var context = new SleepWaitContext { Mode = WaitMode.Sleep, Hours = 1, BedIsSleepFurniture = true, Survival = survival };

        Assert.True(SleepWaitService.Apply(context, new GameClock(0, 600)).RestoresCondition);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    public void A_seated_player_is_not_airborne(bool grounded, bool swimming, bool seated, bool airborne) =>
        Assert.Equal(airborne, SleepWaitGate.IsAirborne(grounded, swimming, seated));

    [Fact]
    public void Can_pass_time_enforces_all_ten_gates_with_distinct_sleep_and_wait_gmsts_and_cancel_sound()
    {
        var cases = new (SleepWaitContext Ctx, string ExpectedState)[]
        {
            (new SleepWaitContext { CantWaitHere = true }, SleepWaitGate.CantWaitHereState),
            (new SleepWaitContext { Swimming = true }, SleepWaitGate.CantWaitHereState),
            (new SleepWaitContext { InCharGen = true }, SleepWaitGate.CantWaitHereState),
            (new SleepWaitContext { Trespassing = true }, SleepWaitGate.TrespassState),
            (new SleepWaitContext { WarnToLeave = true }, SleepWaitGate.WarnToLeaveState),
            (new SleepWaitContext { Airborne = true }, SleepWaitGate.AirborneState),
            (new SleepWaitContext { AlarmActive = true }, SleepWaitGate.AlarmState),
            (new SleepWaitContext { EnemiesNearby = true }, SleepWaitGate.EnemiesState),
            (new SleepWaitContext { TakingHealthDamage = true }, SleepWaitGate.HealthDamageState),
            (new SleepWaitContext { TakingRadDamage = true }, SleepWaitGate.RadiationState),
            (new SleepWaitContext { KnockedOut = true }, SleepWaitGate.KnockedOutState),
            (new SleepWaitContext { InSynchronizedScene = true }, SleepWaitGate.KnockedOutState),
        };
        foreach (var (ctx, state) in cases)
        {
            var sleep = SleepWaitGate.Evaluate(ctx, WaitMode.Sleep);
            var wait = SleepWaitGate.Evaluate(ctx, WaitMode.Wait);
            Assert.False(sleep.Allowed);
            Assert.False(wait.Allowed);
            Assert.Equal(state, sleep.State);
            Assert.Equal(state, wait.State);
            Assert.Equal(SleepWaitGate.FailureSound, sleep.Sound);
            Assert.Equal(SleepWaitGate.FailureSound, wait.Sound);
        }
        Assert.False(SleepWaitGate.Evaluate(new SleepWaitContext { InCombat = true }, WaitMode.Wait).Allowed);
        Assert.Equal(SleepWaitGate.BedOccupiedState, SleepWaitGate.Evaluate(new SleepWaitContext { BedOccupied = true }, WaitMode.Sleep).State);
        Assert.Equal(SleepWaitGate.OwnedBedState, SleepWaitGate.Evaluate(new SleepWaitContext { BedOwnedByOther = true }, WaitMode.Sleep).State);
        Assert.True(SleepWaitGate.Evaluate(new SleepWaitContext { BedOwnedByOther = true, BedLocationCleared = true }, WaitMode.Sleep).Allowed);
        Assert.True(SleepWaitGate.Evaluate(new SleepWaitContext { BedOwnedByOther = true, BedOwnerDead = true }, WaitMode.Sleep).Allowed);
        Assert.True(SleepWaitGate.Evaluate(new SleepWaitContext { BedOwnedByOther = true, BedOwnerAbsent = true }, WaitMode.Sleep).Allowed);
        Assert.True(SleepWaitGate.Evaluate(new SleepWaitContext { BedOccupied = true, PlayerAlreadyUsingBed = true }, WaitMode.Sleep).Allowed);
        Assert.False(SleepWaitGate.Evaluate(new SleepWaitContext { BedHasCantWaitKeyword = true }, WaitMode.Wait).Allowed);
    }

    [Fact]
    public void Survival_bed_caps_limit_sleep_hours_and_wait_duration_model_remembers_last_hours()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Fallout4.esm", "KYWD", FurnitureSleepFacts.SleepingBagKeywordEditorId);
        reader.Add("000101:Fallout4.esm", "KYWD", FurnitureSleepFacts.MattressKeywordEditorId);
        reader.Add("000200:Fallout4.esm", "FURN", "Bag").Links["KWDA"] = new[] { "000100:Fallout4.esm" };
        reader.Add("000201:Fallout4.esm", "FURN", "Mat").Links["KWDA"] = new[] { "000101:Fallout4.esm" };
        reader.Add("000202:Fallout4.esm", "FURN", "Bed");
        Assert.Equal(SleepBedType.SleepingBag, FurnitureSleepFacts.BedTypeOf(reader, "000200:Fallout4.esm"));
        Assert.Equal(SleepBedType.Mattress, FurnitureSleepFacts.BedTypeOf(reader, "000201:Fallout4.esm"));
        Assert.Equal(SleepBedType.Bed, FurnitureSleepFacts.BedTypeOf(reader, "000202:Fallout4.esm"));
        Assert.Equal(3, SleepWaitHours.MaxFor(WaitMode.Sleep, true, SleepBedType.SleepingBag));
        Assert.Equal(5, SleepWaitHours.MaxFor(WaitMode.Sleep, true, SleepBedType.Mattress));
        Assert.Equal(24, SleepWaitHours.MaxFor(WaitMode.Sleep, true, SleepBedType.Bed));
        Assert.Equal(24, SleepWaitHours.MaxFor(WaitMode.Sleep, false, SleepBedType.SleepingBag));
        try
        {
            WaitDurationModel.ResetRememberedHours();
            var first = WaitDurationModel.OpenRemembered(new GameClock(0, 480), WaitMode.Sleep);
            first.SetHours(8);
            Assert.NotNull(first.Confirm());
            Assert.Equal(8, WaitDurationModel.LastChosenHours);
            var bagOptions = SleepWaitHours.Options(Array.Empty<ModeBlock>(), WaitMode.Sleep, true, SleepBedType.SleepingBag);
            var second = WaitDurationModel.OpenRemembered(new GameClock(0, 600), WaitMode.Sleep, bagOptions);
            Assert.Equal(3, second.Hours);
            Assert.Equal(3, second.MaxHours);
        }
        finally { WaitDurationModel.ResetRememberedHours(); }
    }

    [Fact]
    public void Cell_header_and_data_flags_feed_the_rest_refusals()
    {
        var reader = new FakeRecordReader();
        var bit = ((IRecordReader)reader).RecordFlagBit("CELL", RestCellFacts.CantWaitHeaderFlag)!.Value;
        var mask = ((IRecordReader)reader).SchemaValue("CELL", RestCellFacts.DataFlagsPath, RestCellFacts.WarnToLeaveDataFlag);
        Assert.Equal(19, bit);
        Assert.Equal(0x200L, mask!.Value);
        var barred = reader.Add("000400:Fallout4.esm", "CELL", "Barred");
        barred.Flags = 1u << bit;
        barred.Scalars[RestCellFacts.DataFlagsPath] = "1";
        var warned = reader.Add("000401:Fallout4.esm", "CELL", "Warned");
        warned.Flags = 0;
        warned.Scalars[RestCellFacts.DataFlagsPath] = "513";

        Assert.True(RestCellFacts.CantWait(reader, "000400:Fallout4.esm"));
        Assert.False(RestCellFacts.CantWait(reader, "000401:Fallout4.esm"));
        Assert.False(RestCellFacts.CantWait(reader, null));
        Assert.True(RestCellFacts.WarnsToLeave(reader, "000401:Fallout4.esm"));
        Assert.False(RestCellFacts.WarnsToLeave(reader, "000400:Fallout4.esm"));
        Assert.False(RestCellFacts.WarnsToLeave(null, "000401:Fallout4.esm"));
    }

    [Fact]
    public void Survival_difficulty_confirmation_and_one_way_lockout_follow_fo4_pause_rules()
    {
        var choices = new[]
        {
            new SettingChoice("normal", "Normal"),
            new SettingChoice("very_hard", "Very Hard"),
            new SettingChoice("survival", "Survival"),
        };
        Assert.Equal(SurvivalTransitionKind.None, SurvivalDifficultyPolicy.ClassifyTransition("normal", "survival", false, false));
        Assert.Equal(SurvivalTransitionKind.EnterSurvival, SurvivalDifficultyPolicy.ClassifyTransition("normal", "survival", true, false));
        Assert.Equal(SurvivalTransitionKind.ExitSurvival, SurvivalDifficultyPolicy.ClassifyTransition("survival", "very_hard", true, false));
        Assert.Equal(SurvivalTransitionKind.BlockedOptedOut, SurvivalDifficultyPolicy.ClassifyTransition("very_hard", "survival", true, true));
        var enterSpec = SurvivalDifficultyPolicy.ConfirmationFor(SurvivalTransitionKind.EnterSurvival, k => k == SurvivalDifficultyPolicy.EnterConfirmKey ? "Enter?" : k);
        var exitSpec = SurvivalDifficultyPolicy.ConfirmationFor(SurvivalTransitionKind.ExitSurvival, k => k == SurvivalDifficultyPolicy.ExitConfirmKey ? "Exit?" : k);
        Assert.Equal("Enter?", enterSpec!.Body);
        Assert.Equal("Exit?", exitSpec!.Body);
        Assert.True(SurvivalDifficultyPolicy.ShouldLockOutOnExit(SurvivalTransitionKind.ExitSurvival, true));
        Assert.DoesNotContain(SurvivalDifficultyPolicy.AvailableChoices(choices, true, true), c => c.Id == "survival");
        var rows = SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, true, "normal", survivalAvailable: false);
        Assert.DoesNotContain(rows[0].Options, o => o.Id == "survival");
        try
        {
            GameDifficulty.Configure(new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", 5);
            GameDifficulty.SetSurvivalOptedOut(false);
            GameDifficulty.Set("survival");
            Assert.True(GameDifficulty.IsSurvival);
            GameDifficulty.SetSurvivalOptedOut(true);
            Assert.False(GameDifficulty.IsSurvival);
            Assert.False(GameDifficulty.IsSurvivalAvailable);
            GameDifficulty.Set("survival");
            Assert.False(GameDifficulty.IsSurvival);
        }
        finally
        {
            GameDifficulty.SetSurvivalOptedOut(false);
            GameDifficulty.Set("normal");
        }
    }
}
}
