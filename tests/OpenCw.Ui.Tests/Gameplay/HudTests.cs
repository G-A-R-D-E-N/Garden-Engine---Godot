using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Layout;
using OpenCommonwealth.Services.Ui.Prompts;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class HudStateTests
{
    [Fact]
    public void HealthIsAClampedFraction()
    {
        var state = new HudState();
        state.SetHealth(50, 100);
        Assert.Equal(0.5, state.HealthFraction, 6);

        state.SetHealth(150, 100);
        Assert.Equal(100.0, state.HealthCurrent, 6);
        Assert.Equal(1.0, state.HealthFraction, 6);

        state.SetHealth(double.NaN, 100);
        Assert.Equal(100.0, state.HealthCurrent, 6);

        state.SetHealth(10, 0);
        Assert.Equal(0.0, state.HealthFraction, 6);
    }

    [Fact]
    public void FirstHealthValueNeverFlashes()
    {
        var state = new HudState();
        state.SetHealth(40, 100);
        Assert.Equal(0.0, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void LosingHealthFlashesAndDecays()
    {
        var state = new HudState();
        state.SetHealth(100, 100);
        state.SetHealth(90, 100);
        Assert.Equal(0.5, state.DamageFlashAlpha, 6);

        state.Tick(0.3);
        Assert.Equal(0.25, state.DamageFlashAlpha, 6);

        state.Tick(1);
        Assert.Equal(0.0, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void HealingDoesNotFlashAndABigHitFlashesHarder()
    {
        var state = new HudState();
        state.SetHealth(50, 100);
        state.SetHealth(80, 100);
        Assert.Equal(0.0, state.DamageFlashAlpha, 6);

        state.SetHealth(5, 100);
        Assert.Equal(1.0, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void ActionPointsAreClampedFractions()
    {
        var state = new HudState();
        state.SetActionPoints(30, 120);
        Assert.Equal(0.25, state.ActionPointsFraction, 6);
        state.SetActionPoints(-5, 120);
        Assert.Equal(0.0, state.ActionPointsFraction, 6);
    }

    [Fact]
    public void AmmoNeedsAWeaponAndNeverGoesNegative()
    {
        var state = new HudState();
        Assert.False(state.IsShown(HudElement.Ammo));

        state.SetAmmo(-3, 40);
        Assert.True(state.IsShown(HudElement.Ammo));
        Assert.Equal(0, state.Ammo.Clip);
        Assert.Equal(40, state.Ammo.Reserve);

        state.ClearAmmo();
        Assert.False(state.IsShown(HudElement.Ammo));
    }

    [Fact]
    public void HeadingWrapsIntoZeroToThreeSixty()
    {
        var state = new HudState();
        state.SetHeading(-90);
        Assert.Equal(270.0, state.CompassHeading, 6);
        state.SetHeading(725);
        Assert.Equal(5.0, state.CompassHeading, 6);
        state.SetHeading(double.PositiveInfinity);
        Assert.Equal(5.0, state.CompassHeading, 6);
    }

    [Fact]
    public void MarkersAreCopiedAndNonFiniteBearingsDropped()
    {
        var state = new HudState();
        var source = new List<CompassMarker>
        {
            new("a", 10, CompassMarkerKind.Location),
            new("b", double.NaN, CompassMarkerKind.Location),
        };
        state.SetMarkers(source);
        source.Clear();
        Assert.Single(state.Markers);
        Assert.Equal("a", state.Markers[0].Id);
    }

    [Fact]
    public void ObjectiveBannerRestartsOnlyWhenTheTextChanges()
    {
        var state = new HudState();
        state.SetObjective("  Find the key ");
        Assert.Equal("Find the key", state.ObjectiveText);
        Assert.Equal(1.0, state.ObjectiveEmphasis, 6);

        state.Tick(HudState.ObjectiveBannerSeconds - 0.5);
        Assert.Equal(0.5, state.ObjectiveEmphasis, 6);
        state.Tick(1);
        Assert.Equal(0.0, state.ObjectiveEmphasis, 6);

        state.SetObjective("Find the key");
        Assert.Equal(0.0, state.ObjectiveEmphasis, 6);

        state.SetObjective("Open the door");
        Assert.Equal(1.0, state.ObjectiveEmphasis, 6);

        state.SetObjective(null);
        Assert.False(state.IsShown(HudElement.Objective));
        Assert.Equal(0.0, state.ObjectiveEmphasis, 6);
    }

    [Fact]
    public void InteractionPromptClampsHoldProgressAndControlsVisibility()
    {
        var state = new HudState();
        Assert.False(state.IsShown(HudElement.Interaction));

        state.SetInteraction("Open", "Door", "E", 2);
        Assert.True(state.IsShown(HudElement.Interaction));
        Assert.Equal(1.0, state.Interaction!.Value.HoldProgress, 6);

        state.ClearInteraction();
        Assert.False(state.IsShown(HudElement.Interaction));
    }

    [Fact]
    public void InteractionPromptCarriesIconAndNotice()
    {
        var state = new HudState();
        state.SetInteraction("Open", "Door", "E", 0, "lock", "Locked");
        Assert.Equal(("lock", "Locked"), (state.Interaction!.Value.Icon, state.Interaction.Value.Notice));
        state.SetInteraction("Open", "Door", "E");
        Assert.Equal(("", ""), (state.Interaction!.Value.Icon, state.Interaction.Value.Notice));
    }

    [Theory]
    [InlineData(2.5, 18, "WG 2.5   VAL 18")]
    [InlineData(0.0, 0, "WG 0   VAL 0")]
    [InlineData(12.0, 100, "WG 12   VAL 100")]
    public void ItemDetailFormatsWeightAndValueLikeTheRollover(double weight, int value, string expected) =>
        Assert.Equal(expected, ActivationPromptDetail.ForItem(weight, value));

    [Fact]
    public void ItemDetailOmitsWhatTheRecordLacks()
    {
        Assert.Equal("VAL 5", ActivationPromptDetail.ForItem(null, 5));
        Assert.Equal("WG 1.5", ActivationPromptDetail.ForItem(1.5, null));
        Assert.Equal("Wt 1.5   Val 2", ActivationPromptDetail.ForItem(1.5, 2, "Wt", "Val"));
        Assert.Equal("", ActivationPromptDetail.ForItem(null, null));
        Assert.Equal("VAL 5", ActivationPromptDetail.ForItem(double.NaN, 5));
    }

    [Fact]
    public void RolloverRendersDetailOnlyWhenPresent()
    {
        var state = new HudState();
        state.SetInteraction("Take", "Key", "E", 0, "take", "", "WG 0.1   VAL 5");
        Assert.Single(HudArt.Build(state).Sprites, x => x.Label?.Text == "WG 0.1   VAL 5");
        state.SetInteraction("Take", "Key", "E");
        Assert.DoesNotContain(HudArt.Build(state).Sprites, x => x.Label?.Text?.StartsWith("WG ", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void ActivationPromptTextCarriesDetail()
    {
        Assert.Equal("", new ActivationPromptText("Key", "Take").Detail);
        Assert.Equal("WG 1   VAL 2", (new ActivationPromptText("Key", "Take") with { Detail = "WG 1   VAL 2" }).Detail);
    }

    private sealed class StubObjectMods(OmodModProperties entry) : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) => entry.Rows;
        public OmodModProperties? Mod(string modKey) => entry;
    }

    [Fact]
    public void ItemDetailFoldsAttachedObjectModWeightAndValue()
    {
        var armor = new ItemRecord("000A:Test.esm", "ARMO", "Combat Armor", 100, 10.0);
        var mods = new StubObjectMods(new OmodModProperties(ObjectModMath.ArmorFormType,
        [
            new OmodPropertyEntry((byte)OmodValueType.Float, 2, ArmorProperty.Weight, BitConverter.SingleToUInt32Bits(2.5f), 0u, 0f, null),
            new OmodPropertyEntry((byte)OmodValueType.Int, 2, ArmorProperty.Value, 25u, 0u, 0f, null),
        ]));
        Assert.Equal("WG 10   VAL 100", ActivationPromptDetail.ForRecord(armor, ItemState.Plain, mods));
        Assert.Equal("WG 12.5   VAL 125", ActivationPromptDetail.ForRecord(armor, new ItemState(["000M:Test.esm"]), mods));
        Assert.Equal("", ActivationPromptDetail.ForRecord(null, ItemState.Plain, mods));

        var liveAdapter = new RadicleObjectMods(
            _ => mods.Properties("000M:Test.esm"),
            null,
            _ => ObjectModMath.ArmorFormType);
        Assert.Equal("WG 12.5   VAL 125", ActivationPromptDetail.ForRecord(armor, new ItemState(["000M:Test.esm"]), liveAdapter));
    }

    [Fact]
    public void DefaultVisibilityFollowsContext()
    {
        var state = new HudState();
        Assert.True(state.IsShown(HudElement.Health));
        Assert.True(state.IsShown(HudElement.ActionPoints));
        Assert.True(state.IsShown(HudElement.Compass));
        Assert.True(state.IsShown(HudElement.Crosshair));
        Assert.True(state.IsShown(HudElement.Toasts));
        Assert.True(state.IsShown(HudElement.Subtitles));
        Assert.False(state.IsShown(HudElement.Ammo));
        Assert.False(state.IsShown(HudElement.Objective));

        state.Crosshair = CrosshairState.Hidden;
        Assert.False(state.IsShown(HudElement.Crosshair));
    }

    [Fact]
    public void ElementsCanBeSwitchedOffIndividually()
    {
        var state = new HudState();
        state.Settings.SetEnabled(HudElement.Compass, false);
        Assert.False(state.IsShown(HudElement.Compass));
        Assert.True(state.IsShown(HudElement.Health));
    }

    [Fact]
    public void HidingTheHudKeepsOnlySubtitles()
    {
        var state = new HudState { Hidden = true };
        foreach (var element in Enum.GetValues<HudElement>())
            Assert.Equal(element == HudElement.Subtitles, state.IsShown(element));

        state.Settings.SetEnabled(HudElement.Subtitles, false);
        Assert.False(state.IsShown(HudElement.Subtitles));
    }

    [Fact]
    public void AnIndoorQuestTargetPointsAtTheNearestDoorInThePlayersSpace()
    {
        var basement = new PlacementLocation(1, 1, 0, 0, "BASEMENT:Fallout4.esm", true, null);
        var hall = new PlacementLocation(2, 2, 0, 0, "HALL:Fallout4.esm", true, null);
        var street = new PlacementLocation(3, 4, 0, 0, "OUT:Fallout4.esm", false, "0000003C:Fallout4.esm");
        var doors = new Dictionary<string, PlacementLocation[]>
        {
            ["BASEMENT:Fallout4.esm"] = [hall],
            ["HALL:Fallout4.esm"] = [basement, street],
        };

        Assert.Equal(street, PlayTravelRouter.DoorToward(null, "0000003C:Fallout4.esm", "BASEMENT:Fallout4.esm", cell => doors[cell]));
        Assert.Equal(hall, PlayTravelRouter.DoorToward("HALL:Fallout4.esm", null, "BASEMENT:Fallout4.esm", cell => doors[cell]));
        Assert.Null(PlayTravelRouter.DoorToward(null, "000A7FF4:Fallout4.esm", "BASEMENT:Fallout4.esm", cell => doors[cell]));
    }

    [Fact]
    public void GeneralSubtitlesOffHidesTheHudLinesAndLeavesConversationSubtitlesOn()
    {
        var queue = new SubtitleQueue(s => s.Length * 10, 400, maxActive: 1);
        var state = new HudState { Subtitles = queue };
        state.Settings.GeneralSubtitles = false;
        state.Tick(0.1);

        queue.Add("ambient bark one", "Guard", 5);
        queue.Add("ambient bark two", "Guard", 5);
        Assert.False(state.IsShown(HudElement.Subtitles));
        Assert.True(state.Settings.IsEnabled(HudElement.Subtitles));
        Assert.Empty(queue.Visible);
        Assert.Equal(0, queue.PendingCount);

        queue.Add("scene reply line", "Codsworth", 5, conversation: true);
        Assert.True(state.IsShown(HudElement.Subtitles));
        Assert.Single(queue.Visible);

        state.Settings.GeneralSubtitles = true;
        state.Tick(0.1);
        queue.Tick(6);
        Assert.Empty(queue.Visible);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void HideTokensReleaseInAnyOrder()
    {
        var state = new HudState();
        int first = state.PushHidden();
        int second = state.PushHidden();
        Assert.True(state.Hidden);

        state.PopHidden(first);
        Assert.True(state.Hidden);
        state.PopHidden(second);
        Assert.False(state.Hidden);
    }

    [Fact]
    public void PoppingAnUnknownOrReleasedTokenChangesNothing()
    {
        var state = new HudState();
        int held = state.PushHidden();
        int other = state.PushHidden();
        state.PopHidden(other);
        state.PopHidden(other);
        state.PopHidden(0);
        state.PopHidden(999);
        Assert.True(state.Hidden);

        state.PopHidden(held);
        Assert.False(state.Hidden);
    }

    [Fact]
    public void TheManualHiddenFlagStaysIndependentOfTokens()
    {
        var state = new HudState();
        state.Hidden = true;
        int token = state.PushHidden();
        state.PopHidden(token);
        Assert.True(state.Hidden);

        state.Hidden = false;
        Assert.False(state.Hidden);
    }

    [Fact]
    public void TheInteractionPromptIsHiddenWhileAMenuIsOpenAndReturnsAfterwards()
    {
        var state = new HudState();
        state.SetInteraction("Trade", "Charlie", "E");
        Assert.True(state.IsShown(HudElement.Interaction));

        state.MenuOpen = true;
        Assert.False(state.IsShown(HudElement.Interaction));
        Assert.True(state.IsShown(HudElement.Health));
        Assert.True(state.Interaction.HasValue);

        state.MenuOpen = false;
        Assert.True(state.IsShown(HudElement.Interaction));
    }

    [Fact]
    public void LiveVitalsEnableAndFeedTheHealthBarOnceAndKeepAUserHide()
    {
        var state = new HudState();
        state.Settings.SetEnabled(HudElement.Health, false);
        var feed = new HudVitalsFeed();
        feed.Push(state, null);
        Assert.False(state.IsShown(HudElement.Health));

        var vitals = new PlayerVitals(100, 60, 80, 80);
        feed.Push(state, vitals);
        Assert.True(state.IsShown(HudElement.Health));
        Assert.Equal(0.6, state.HealthFraction, 6);

        state.Settings.SetEnabled(HudElement.Health, false);
        vitals.AddHealth(-10);
        feed.Push(state, vitals);
        Assert.False(state.IsShown(HudElement.Health));
        Assert.Equal(0.5, state.HealthFraction, 6);

        state.Settings.SetEnabled(HudElement.Health, false);
        feed.Reset();
        feed.Push(state, vitals);
        Assert.True(state.IsShown(HudElement.Health));
    }

    [Fact]
    public void QuestToastPolicySuppressesStartupAndBackgroundQuestsWhileAllowingPlayerQuests()
    {
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("War Never Changes", duringStartup: true, startGameEnabled: false));
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("War Never Changes", duringStartup: false, startGameEnabled: true));
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("REFaction Shared Lines", duringStartup: false, startGameEnabled: false));
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("BoS Freeform Master Quest", duringStartup: false, startGameEnabled: false));
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("default player rumor line", duringStartup: false, startGameEnabled: false));
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("01CC2A:Fallout4.esm", duringStartup: false, startGameEnabled: false));
        Assert.True(HudQuestToastPolicy.ShouldToastStarted("Out of Time", duringStartup: false, startGameEnabled: false));

        Assert.False(HudQuestToastPolicy.ShouldToastCompleted("War Never Changes", startGameEnabled: true, objectiveDisplayed: false));
        Assert.True(HudQuestToastPolicy.ShouldToastCompleted("War Never Changes", startGameEnabled: true, objectiveDisplayed: true));
        Assert.True(HudQuestToastPolicy.ShouldToastCompleted("Out of Time", startGameEnabled: false, objectiveDisplayed: false));

        Assert.False(HudQuestToastPolicy.ShouldToastStarted("Outside Entrance and Inside Entrance Dialogue", duringStartup: false, startGameEnabled: false, hasObjectives: false, questType: HudQuestToastPolicy.NoneQuestType));
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("Prewar Radio", duringStartup: false, startGameEnabled: false, hasObjectives: false, questType: HudQuestToastPolicy.NoneQuestType));
        Assert.False(HudQuestToastPolicy.ShouldToastCompleted("Prewar Radio", startGameEnabled: false, objectiveDisplayed: false, hasObjectives: false, questType: HudQuestToastPolicy.NoneQuestType));
        Assert.True(HudQuestToastPolicy.ShouldToastStarted("Out of Time", duringStartup: false, startGameEnabled: false, hasObjectives: true, questType: HudQuestToastPolicy.NoneQuestType));
        Assert.True(HudQuestToastPolicy.ShouldToastStarted("When Freedom Calls", duringStartup: false, startGameEnabled: false, hasObjectives: false, questType: 4));
        Assert.True(HudQuestToastPolicy.ShouldToastStarted("Out of Time", duringStartup: false, startGameEnabled: false, hasObjectives: false, questType: HudQuestToastPolicy.UnknownQuestType));
        Assert.True(HudQuestToastPolicy.ShouldToastCompleted("Out of Time", startGameEnabled: false, objectiveDisplayed: false, hasObjectives: false, questType: HudQuestToastPolicy.UnknownQuestType));
    }

    [Fact]
    public void QuestToastPolicyTryParseQuestTypeFailsOpenOnUnparsableValuesAndMapsSchemaNone()
    {
        Assert.False(HudQuestToastPolicy.TryParseQuestType(null, 0, out var missingType));
        Assert.Equal(HudQuestToastPolicy.UnknownQuestType, missingType);
        Assert.True(HudQuestToastPolicy.ShouldToastStarted("Out of Time", duringStartup: false, startGameEnabled: false, hasObjectives: false, questType: missingType));

        Assert.False(HudQuestToastPolicy.TryParseQuestType("not-a-number", 0, out var invalidType));
        Assert.Equal(HudQuestToastPolicy.UnknownQuestType, invalidType);
        Assert.True(HudQuestToastPolicy.ShouldToastCompleted("Out of Time", startGameEnabled: false, objectiveDisplayed: false, hasObjectives: false, questType: invalidType));

        Assert.True(HudQuestToastPolicy.TryParseQuestType("0", 0, out var noneType));
        Assert.Equal(HudQuestToastPolicy.NoneQuestType, noneType);
        Assert.False(HudQuestToastPolicy.ShouldToastStarted("Prewar Radio", duringStartup: false, startGameEnabled: false, hasObjectives: false, questType: noneType));

        Assert.True(HudQuestToastPolicy.TryParseQuestType("7", 7, out var schemaMappedNone));
        Assert.Equal(HudQuestToastPolicy.NoneQuestType, schemaMappedNone);

        Assert.True(HudQuestToastPolicy.TryParseQuestType("4", 0, out var mainQuestType));
        Assert.Equal(4, mainQuestType);
    }
}

public sealed class ActiveEffectsSettingTests
{
    [Theory]
    [InlineData("all", true, true)]
    [InlineData("detrimental", true, false)]
    [InlineData("off", false, false)]
    public void TheSettingPicksWhichEffectsTheHudShows(string setting, bool harmful, bool helpful)
    {
        var settings = new HudSettings { ActiveEffects = setting };

        Assert.Equal((harmful, helpful), (settings.ShowsEffect(true), settings.ShowsEffect(false)));
    }
}

public sealed class FloatingMarkerSettingsTests
{
    static double? Exe(string name) => name switch
    {
        "fFloatQuestMarkerFloatHeight" => 20,
        "fDoorMarkerDisplayHeight:Interface" => 64,
        "fFloatQuestMarkerMinDistance" => 1000,
        "fFloatQuestMarkerMaxDistance" => 2000,
        _ => null,
    };

    [Fact]
    public void HeightsAndRangeComeFromTheIniThenTheRecordThenTheExe()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", FloatingMarkerSettings.HeightSetting).Scalars[GmstSettings.FloatPath] = "30";
        var ini = OpenCommonwealth.Core.Fo4IniDocument.Parse("[Interface]\nfDoorMarkerDisplayHeight=70\n");

        Assert.Equal(new FloatingMarkerSettings(30, 70, 1000, 2000), FloatingMarkerSettings.Read(reader, ini, Exe));
        Assert.Null(FloatingMarkerSettings.Read(new FakeRecordReader(), OpenCommonwealth.Core.Fo4IniDocument.Empty, static _ => null));
    }

    [Theory]
    [InlineData(500, 1)]
    [InlineData(1000, 1)]
    [InlineData(1500, 0.5)]
    [InlineData(2000, 0)]
    [InlineData(2500, 0)]
    public void OpacityFadesBetweenTheNearAndFarDistances(double distance, double opacity) =>
        Assert.Equal(opacity, new FloatingMarkerSettings(20, 64, 1000, 2000).Opacity(distance), 6);
}

public sealed class HudStateGap9Tests
{
    [Fact]
    public void AmmoStartsEmptyAndHoldsTheExactReadout()
    {
        var state = new HudState();
        Assert.Equal(new AmmoReadout(false, 0, 0, false), state.Ammo);

        state.SetAmmo(30, 90, true);
        Assert.Equal(new AmmoReadout(true, 30, 90, true), state.Ammo);

        state.SetAmmo(-1, -2);
        Assert.Equal(new AmmoReadout(true, 0, 0, false), state.Ammo);

        state.ClearAmmo();
        Assert.Equal(new AmmoReadout(false, 0, 0, false), state.Ammo);
    }

    [Fact]
    public void TheInteractionPromptHoldsTheExactTextAndClampedProgress()
    {
        var state = new HudState();
        Assert.Null(state.Interaction);

        state.SetInteraction("Open", "Door", "E", 0.25);
        Assert.Equal(new InteractionPrompt("Open", "Door", "E", 0.25), state.Interaction);

        state.SetInteraction("Take", "Key", "F");
        Assert.Equal(new InteractionPrompt("Take", "Key", "F", 0), state.Interaction);

        state.SetInteraction("Take", "Key", "F", -3);
        Assert.Equal(0.0, state.Interaction!.Value.HoldProgress, 6);

        state.SetInteraction("Take", "Key", "F", double.NaN);
        Assert.Equal(0.0, state.Interaction!.Value.HoldProgress, 6);

        state.SetInteraction("Take", "Key", "F", double.PositiveInfinity);
        Assert.Equal(0.0, state.Interaction!.Value.HoldProgress, 6);

        state.ClearInteraction();
        Assert.Null(state.Interaction);
    }

    [Fact]
    public void HealthMaxFollowsTheLastFiniteReadingAndNeverGoesNegative()
    {
        var state = new HudState();
        Assert.Equal(1.0, state.HealthMax, 6);
        Assert.Equal(1.0, state.HealthCurrent, 6);

        state.SetHealth(50, 120);
        Assert.Equal(120.0, state.HealthMax, 6);
        Assert.Equal(50.0, state.HealthCurrent, 6);

        state.SetHealth(20, double.NaN);
        Assert.Equal(120.0, state.HealthMax, 6);
        Assert.Equal(50.0, state.HealthCurrent, 6);

        state.SetHealth(20, double.PositiveInfinity);
        Assert.Equal(120.0, state.HealthMax, 6);

        state.SetHealth(40, -5);
        Assert.Equal(0.0, state.HealthMax, 6);
        Assert.Equal(0.0, state.HealthCurrent, 6);
        Assert.Equal(0.0, state.HealthFraction, 6);
    }

    [Fact]
    public void ActionPointsMaxFollowsTheLastFiniteReadingAndNeverGoesNegative()
    {
        var state = new HudState();
        Assert.Equal(1.0, state.ActionPointsMax, 6);
        Assert.Equal(1.0, state.ActionPoints, 6);

        state.SetActionPoints(60, 90);
        Assert.Equal(90.0, state.ActionPointsMax, 6);
        Assert.Equal(60.0, state.ActionPoints, 6);

        state.SetActionPoints(5, double.NaN);
        Assert.Equal(90.0, state.ActionPointsMax, 6);
        Assert.Equal(60.0, state.ActionPoints, 6);

        state.SetActionPoints(100, 90);
        Assert.Equal(90.0, state.ActionPoints, 6);

        state.SetActionPoints(10, -1);
        Assert.Equal(0.0, state.ActionPointsMax, 6);
        Assert.Equal(0.0, state.ActionPoints, 6);
        Assert.Equal(0.0, state.ActionPointsFraction, 6);
    }

    [Fact]
    public void ActionPointsDimOnlyWhenFullAndIdleForTheDelay()
    {
        var state = new HudState();
        state.SetActionPoints(90, 90);
        state.Tick(HudState.ActionPointsDimDelaySeconds - 0.1);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.Tick(0.1);
        Assert.Equal(HudState.ActionPointsDimAlpha, state.ActionPointsAlpha, 6);

        state.SetActionPoints(89, 90);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.Tick(10);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.SetActionPoints(90, 90);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);
        state.Tick(HudState.ActionPointsDimDelaySeconds);
        Assert.Equal(HudState.ActionPointsDimAlpha, state.ActionPointsAlpha, 6);

        state.SetActionPoints(90, 90);
        Assert.Equal(HudState.ActionPointsDimAlpha, state.ActionPointsAlpha, 6);

        state.SetActionPoints(0, 0);
        state.Tick(10);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);
    }

    [Fact]
    public void ShrinkingTheMaximumToTheCurrentValueRestartsTheDimDelay()
    {
        var state = new HudState();
        state.SetActionPoints(50, 100);
        state.Tick(10);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.SetActionPoints(50, 50);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.Tick(HudState.ActionPointsDimDelaySeconds);
        Assert.Equal(HudState.ActionPointsDimAlpha, state.ActionPointsAlpha, 6);
    }

    [Theory]
    [InlineData(0.0, 0.3)]
    [InlineData(0.05, 0.4)]
    [InlineData(0.1, 0.5)]
    [InlineData(0.35, 1.0)]
    [InlineData(5.0, 1.0)]
    [InlineData(-4.0, 0.3)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(double.NegativeInfinity, 0.3)]
    public void AFlashStartsAtTheIntensityForTheFractionLost(double fraction, double alpha)
    {
        var state = new HudState();

        state.FlashDamage(fraction);

        Assert.Equal(alpha, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void AFlashFadesLinearlyOverTheFlashDuration()
    {
        var state = new HudState();
        state.FlashDamage(0.35);

        state.Tick(HudState.DamageFlashSeconds / 2);
        Assert.Equal(0.5, state.DamageFlashAlpha, 6);

        state.Tick(HudState.DamageFlashSeconds / 2);
        Assert.Equal(0.0, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void AWeakerFlashNeverLowersTheAlphaOfTheOneStillShowing()
    {
        var state = new HudState();
        state.FlashDamage(0.35);
        state.Tick(0.3);
        Assert.Equal(0.5, state.DamageFlashAlpha, 6);

        state.FlashDamage(0);

        Assert.Equal(0.5, state.DamageFlashAlpha, 6);
        state.Tick(0.3);
        Assert.Equal(0.25, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void ANonNumberDamageFlashIsIgnoredAndCannotPoisonLaterFlashes()
    {
        var state = new HudState();

        state.FlashDamage(double.NaN);
        Assert.Equal(0.0, state.DamageFlashAlpha, 6);

        state.FlashDamage(0.1);
        Assert.Equal(0.5, state.DamageFlashAlpha, 6);

        state.FlashDamage(double.NaN);
        Assert.Equal(0.5, state.DamageFlashAlpha, 6);
    }

    [Fact]
    public void ADropInHealthFlashesByTheFractionOfTheOldMaximum()
    {
        var state = new HudState();
        state.SetHealth(200, 200);

        state.SetHealth(150, 200);

        Assert.Equal(0.8, state.DamageFlashAlpha, 6);
    }
}

public sealed class HudFadeTests
{
    [Fact]
    public void FadeOutReachesBlackOnTimeAndFiresTheCallbackOnce()
    {
        var fade = new FadeController();
        int blackCalls = 0;
        fade.FadeOut(1, () => blackCalls++);

        fade.Tick(0.5);
        Assert.Equal(0.5, fade.Alpha, 6);
        Assert.Equal(0, blackCalls);
        Assert.False(fade.IsBlack);

        fade.Tick(0.5);
        Assert.Equal(1.0, fade.Alpha, 6);
        Assert.True(fade.IsBlack);
        Assert.Equal(1, blackCalls);

        fade.Tick(5);
        Assert.Equal(1, blackCalls);
        Assert.False(fade.IsBusy);
    }

    [Fact]
    public void BlinkRunsOutHoldInInOrder()
    {
        var fade = new FadeController();
        var events = new List<string>();
        fade.Blink(1, 0.5, 1, () => events.Add("black"), () => events.Add("clear"));

        fade.Tick(1);
        Assert.Equal(new[] { "black" }, events);
        Assert.True(fade.IsBlack);

        fade.Tick(0.25);
        Assert.True(fade.IsBlack);
        Assert.Single(events);

        fade.Tick(0.25);
        Assert.True(fade.IsBlack);

        fade.Tick(0.5);
        Assert.Equal(0.5, fade.Alpha, 6);
        Assert.Single(events);

        fade.Tick(0.5);
        Assert.Equal(new[] { "black", "clear" }, events);
        Assert.True(fade.IsClear);
        Assert.False(fade.IsBusy);
    }

    [Fact]
    public void OneBigStepRunsTheWholeQueueInOrder()
    {
        var fade = new FadeController();
        var events = new List<string>();
        fade.Blink(1, 1, 1, () => events.Add("black"), () => events.Add("clear"));
        fade.Tick(10);
        Assert.Equal(new[] { "black", "clear" }, events);
        Assert.True(fade.IsClear);
    }

    [Fact]
    public void QueuedFadesCarryLeftoverTimeIntoTheNextStep()
    {
        var fade = new FadeController();
        fade.FadeOut(1);
        fade.FadeIn(1);
        fade.Tick(1.5);
        Assert.Equal(0.5, fade.Alpha, 6);
    }

    [Fact]
    public void ACallbackMayQueueMoreWork()
    {
        var fade = new FadeController();
        fade.FadeOut(1, () => fade.FadeIn(1));
        fade.Tick(1.25);
        Assert.Equal(0.75, fade.Alpha, 6);
        fade.Tick(1);
        Assert.True(fade.IsClear);
    }

    [Fact]
    public void ACallbackMayCancelTheRest()
    {
        var fade = new FadeController();
        var cleared = false;
        fade.FadeOut(1, () => fade.Cancel());
        fade.FadeIn(1, () => cleared = true);
        fade.Tick(5);
        Assert.False(cleared);
        Assert.True(fade.IsBlack);
        Assert.False(fade.IsBusy);
    }

    [Fact]
    public void PartialFadesTakeProportionalTime()
    {
        var fade = new FadeController(0.5);
        fade.FadeIn(1);
        fade.Tick(0.25);
        Assert.Equal(0.25, fade.Alpha, 6);
        fade.Tick(0.25);
        Assert.True(fade.IsClear);
    }

    [Fact]
    public void CutJumpsAndDropsQueuedWorkWithoutCallbacks()
    {
        var fade = new FadeController();
        int calls = 0;
        fade.FadeOut(1, () => calls++);
        fade.Cut(true);
        Assert.True(fade.IsBlack);
        Assert.False(fade.IsBusy);
        fade.Tick(5);
        Assert.Equal(0, calls);

        fade.Cut(false);
        Assert.True(fade.IsClear);
    }

    [Fact]
    public void CancelKeepsTheCurrentAlpha()
    {
        var fade = new FadeController();
        fade.FadeOut(1);
        fade.Tick(0.25);
        fade.Cancel();
        fade.Tick(5);
        Assert.Equal(0.25, fade.Alpha, 6);
    }

    [Fact]
    public void ZeroLengthFadesCompleteOnTheNextTick()
    {
        var fade = new FadeController();
        int calls = 0;
        fade.FadeOut(0, () => calls++);
        fade.Tick(0);
        Assert.True(fade.IsBlack);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void FadeOutWhenAlreadyBlackStillFiresTheCallback()
    {
        var fade = new FadeController(1);
        int calls = 0;
        fade.FadeOut(1, () => calls++);
        fade.Tick(0);
        Assert.Equal(1, calls);
        Assert.True(fade.IsBlack);
    }

    [Fact]
    public void HoldOnlyWaits()
    {
        var fade = new FadeController();
        int calls = 0;
        fade.Hold(1, () => calls++);
        fade.Tick(0.75);
        Assert.Equal(0, calls);
        Assert.True(fade.IsBusy);
        fade.Tick(0.25);
        Assert.Equal(1, calls);
        Assert.True(fade.IsClear);
    }

    [Fact]
    public void BadDurationsAndStepsAreTreatedAsZero()
    {
        var fade = new FadeController();
        fade.FadeOut(double.NaN);
        fade.Tick(double.NaN);
        Assert.True(fade.IsBlack);

        fade.FadeIn(-3);
        fade.Tick(-1);
        Assert.True(fade.IsClear);
    }
}

public sealed class HudLoadingTests
{
    private static readonly string[] Tips = ["a", "b", "c"];

    [Fact]
    public void LoadingCardsComeFromUnconditionedLoadScreensWithText()
    {
        var records = new FakeRecordReader();
        var plain = records.Add("000001:Test.esm", "LSCR");
        plain.Scalars["LSCR\\Description"] = " A tip. ";
        plain.Links["NNAM"] = ["000002:Test.esm"];
        plain.Links["TNAM"] = ["000005:Test.esm"];
        var gated = records.Add("000003:Test.esm", "LSCR");
        gated.Scalars["LSCR\\Description"] = "Gated";
        gated.Conditions = 1;
        records.Add("000004:Test.esm", "LSCR");

        Assert.Equal(new LoadingCard("A tip.", "000002:Test.esm", "000005:Test.esm", "000001:Test.esm"), Assert.Single(LoadingCards.Read(records)));
    }

    [Fact]
    public void LoadingLimitsComeFromTheLoadScreenRecordWithGameDefaults()
    {
        var records = new FakeRecordReader();
        var screen = records.Add("000001:Test.esm", "LSCR");
        screen.Scalars["LSCR\\RotationMin"] = "-45";
        screen.Scalars["LSCR\\RotationMax"] = "90";
        screen.Scalars["LSCR\\ZoomMin"] = "-0.5";
        screen.Scalars["LSCR\\ZoomMax"] = "1.5";
        records.Add("000002:Test.esm", "LSCR");

        Assert.Equal(new LoadingLimits(-45f, 90f, -0.5f, 1.5f), LoadingCards.Limits(records, "000001:Test.esm"));
        Assert.Equal(new LoadingLimits(-180f, 180f, -1f, 1f), LoadingCards.Limits(records, "000002:Test.esm"));
    }

    [Theory]
    [InlineData("STAT")]
    [InlineData("SCOL")]
    public void LoadingModelPathComesFromTheModelRecordWhateverItsType(string signature)
    {
        var records = new FakeRecordReader();
        records.Add("000001:Test.esm", signature).Scalars[signature + "\\Model"] = "Test\\Thing.nif";
        records.Add("000002:Test.esm", signature);

        Assert.Equal("Test\\Thing.nif", LoadingCards.Model(records, "000001:Test.esm"));
        Assert.Null(LoadingCards.Model(records, "000002:Test.esm"));
        Assert.Null(LoadingCards.Model(records, "000003:Test.esm"));
    }

    [Fact]
    public void LoadingModelSpinsBetweenItsLimitsAndTurnsBack()
    {
        var motion = new LoadingMotion(new LoadingLimits(-45f, 45f, -1f, 1f));
        motion.Tick(1f);
        Assert.Equal(-0.08f, motion.Angle, 5);
        for (var i = 0; i < 20; i++) motion.Tick(1f);
        Assert.InRange(motion.Angle, -0.786f, 0.786f);
        var seen = new List<float>();
        for (var i = 0; i < 40; i++)
        {
            motion.Tick(1f);
            seen.Add(motion.Angle);
        }
        Assert.Equal(-MathF.PI / 4f, seen.Min(), 4);
        Assert.Equal(MathF.PI / 4f, seen.Max(), 4);
    }

    [Fact]
    public void DraggingTurnsAndZoomsTheLoadingModelAndHoldsTheSpin()
    {
        var motion = new LoadingMotion(new LoadingLimits(-180f, 180f, -0.5f, 1.5f));
        motion.Drag(600f, 240f);
        Assert.Equal(-1f, motion.Angle, 5);
        Assert.Equal(0.1f, motion.Zoom, 5);
        motion.Tick(0.9f);
        Assert.Equal(-1f, motion.Angle, 5);
        motion.Tick(0.2f);
        motion.Tick(1f);
        Assert.Equal(-1.08f, motion.Angle, 5);
        motion.Drag(0f, 10000f);
        Assert.Equal(1.5f, motion.Zoom, 5);
        motion.Drag(0f, -10000f);
        Assert.Equal(-0.5f, motion.Zoom, 5);
    }

    [Fact]
    public void LoadingHudSuppressionIsIdempotentBalancedAndSafeAcrossStateSwap()
    {
        var hudA = new HudState();
        var hudB = new HudState();
        var suppression = new LoadingHudSuppression();
        int otherToken = hudA.PushHidden();
        suppression.Sync(hudA, true);
        suppression.Sync(hudA, true);
        Assert.True(suppression.IsSuppressed);
        Assert.True(hudA.Hidden);
        hudA.PopHidden(otherToken);
        Assert.True(hudA.Hidden);
        suppression.Sync(hudB, true);
        Assert.False(hudA.Hidden);
        Assert.True(hudB.Hidden);
        suppression.Release();
        suppression.Release();
        Assert.False(suppression.IsSuppressed);
        Assert.False(hudB.Hidden);
        suppression.Sync(null, true);
        Assert.False(suppression.IsSuppressed);
    }

    [Fact]
    public void LoadingCatalogueNumberUsesFormIdModuloTenThousandWithFallback()
    {
        var cards = new[]
        {
            new LoadingCard("First", null, null, "00123456:Fallout4.esm"),
            new LoadingCard("Exact", null, null, "00002710:Fallout4.esm"),
            new LoadingCard("Sample", null, null, null),
        };
        Assert.Equal(3046, LoadingArt.ResolveCatalogueNumber(cards, 1));
        Assert.Equal(0, LoadingArt.ResolveCatalogueNumber(cards, 2));
        Assert.Equal(3, LoadingArt.ResolveCatalogueNumber(cards, 3));
        Assert.Equal(7, LoadingArt.ResolveCatalogueNumber(null, 7));
        var words = SwfTranslations.Parse(System.Text.Encoding.UTF8.GetBytes("$VDSGPrepend" + (char)9 + "VDSG No. "));
        var bindings = LoadingArt.Build("First", LoadingArt.ResolveCatalogueNumber(cards, 1), 1, words: words);
        Assert.Equal("VDSG No. 3046", bindings.Text[LoadingArt.NumberField]);
    }

    [Fact]
    public void LoadingNoRotationFlagLocksSpinAndDragRotationButAllowsZoom()
    {
        var records = new FakeRecordReader();
        records.Add("000001:Test.esm", "LSCR").Flags = LoadingCards.NoRotationFlag;
        records.Add("000002:Test.esm", "LSCR").Flags = 0u;
        var lockedLimits = LoadingCards.Limits(records, "000001:Test.esm");
        var openLimits = LoadingCards.Limits(records, "000002:Test.esm");
        Assert.False(lockedLimits.AllowRotation);
        Assert.True(openLimits.AllowRotation);
        var motion = new LoadingMotion(lockedLimits);
        motion.Tick(5f);
        motion.Drag(600f, 240f);
        motion.Tick(5f);
        Assert.Equal(0f, motion.Angle, 5);
        Assert.Equal(0.1f, motion.Zoom, 5);
    }

    [Fact]
    public void LoadingPoseComesFromTheTransformRecord()
    {
        var records = new FakeRecordReader();
        var transform = records.Add("000005:Test.esm", "TRNS");
        transform.Scalars["TRNS\\PositionX"] = "47";
        transform.Scalars["TRNS\\PositionY"] = "275";
        transform.Scalars["TRNS\\PositionZ"] = "-105.5";
        transform.Scalars["TRNS\\RotationZ"] = "3.683";

        Assert.Equal(new LoadingPose(47f, 275f, -105.5f, 0f, 0f, 3.683f, 1f), LoadingCards.Pose(records, "000005:Test.esm"));
        Assert.Null(LoadingCards.Pose(records, "000006:Test.esm"));
    }

    [Fact]
    public void TipsThatArriveAfterBeginShowOnTheOpenScreen()
    {
        var model = new LoadingModel();
        model.Begin(null);
        model.SetTips(Tips, 1);
        Assert.True(model.IsVisible);
        Assert.Equal("b", model.Tip);
    }

    [Fact]
    public void BeginShowsTheScreenAtZeroProgress()
    {
        var model = new LoadingModel();
        Assert.False(model.IsVisible);
        Assert.Equal(LoadingPhase.Idle, model.Phase);

        model.Begin("  Loading world ");
        Assert.True(model.IsVisible);
        Assert.Equal("Loading world", model.Title);
        Assert.Equal(0.0, model.Progress, 6);
    }

    [Fact]
    public void ProgressOnlyMovesForwardAndIsClamped()
    {
        var model = new LoadingModel();
        model.Begin("x");
        model.SetProgress(0.4);
        model.SetProgress(0.2);
        Assert.Equal(0.4, model.Progress, 6);
        model.SetProgress(double.NaN);
        Assert.Equal(0.4, model.Progress, 6);
        model.SetProgress(7);
        Assert.Equal(1.0, model.Progress, 6);
        Assert.True(model.IsVisible);
    }

    [Fact]
    public void CompletingEarlyWaitsForTheMinimumDisplayTime()
    {
        var model = new LoadingModel(minDisplaySeconds: 2);
        int finished = 0;
        model.Begin("x", onFinished: () => finished++);
        model.Complete();
        Assert.True(model.IsVisible);
        Assert.True(model.WorkComplete);
        Assert.Equal(1.0, model.Progress, 6);

        model.Tick(1);
        Assert.True(model.IsVisible);
        Assert.Equal(0, finished);

        model.Tick(1);
        Assert.False(model.IsVisible);
        Assert.Equal(LoadingPhase.Finished, model.Phase);
        Assert.Equal(1, finished);

        model.Tick(10);
        Assert.Equal(1, finished);
    }

    [Fact]
    public void CompletingAfterTheMinimumFinishesImmediately()
    {
        var model = new LoadingModel(minDisplaySeconds: 1);
        int finished = 0;
        model.Begin("x", onFinished: () => finished++);
        model.Tick(3);
        Assert.True(model.IsVisible);
        model.Complete();
        Assert.Equal(LoadingPhase.Finished, model.Phase);
        Assert.Equal(1, finished);
    }

    [Fact]
    public void CancelHidesImmediatelyAndSuppressesTheCallback()
    {
        var model = new LoadingModel(minDisplaySeconds: 0);
        int finished = 0;
        model.Begin("x", onFinished: () => finished++);
        Assert.True(model.Cancel());
        Assert.Equal(LoadingPhase.Cancelled, model.Phase);
        Assert.False(model.IsVisible);

        model.Complete();
        model.SetProgress(0.9);
        model.Tick(10);
        Assert.Equal(LoadingPhase.Cancelled, model.Phase);
        Assert.Equal(0.0, model.Progress, 6);
        Assert.Equal(0, finished);
        Assert.False(model.Cancel());
    }

    [Fact]
    public void CancelAfterFinishChangesNothing()
    {
        var model = new LoadingModel(minDisplaySeconds: 0);
        model.Begin("x");
        model.Complete();
        Assert.Equal(LoadingPhase.Finished, model.Phase);
        Assert.False(model.Cancel());
        Assert.Equal(LoadingPhase.Finished, model.Phase);
    }

    [Fact]
    public void CancelWhileIdleIsHarmless()
    {
        var model = new LoadingModel();
        Assert.False(model.Cancel());
        model.Complete();
        model.Tick(1);
        Assert.Equal(LoadingPhase.Idle, model.Phase);
    }

    [Fact]
    public void BeginAgainRestartsAndDropsTheOldCallback()
    {
        var model = new LoadingModel(minDisplaySeconds: 0);
        int first = 0;
        int second = 0;
        model.Begin("one", onFinished: () => first++);
        model.SetProgress(0.8);
        model.Begin("two", onFinished: () => second++);
        Assert.Equal(0.0, model.Progress, 6);
        Assert.Equal("two", model.Title);
        model.Complete();
        Assert.Equal(0, first);
        Assert.Equal(1, second);
    }

    [Fact]
    public void TipsRotateOnATimerAndWrap()
    {
        var model = new LoadingModel(tipSeconds: 4);
        model.Begin("x", Tips, firstTip: 1);
        Assert.Equal("b", model.Tip);

        model.Tick(3.5);
        Assert.Equal("b", model.Tip);
        model.Tick(0.5);
        Assert.Equal("c", model.Tip);

        model.Tick(8);
        Assert.Equal("b", model.Tip);
    }

    [Fact]
    public void NegativeFirstTipCountsFromTheEnd()
    {
        var model = new LoadingModel();
        model.Begin("x", Tips, firstTip: -1);
        Assert.Equal("c", model.Tip);
    }

    [Fact]
    public void BlankTipsAreIgnoredAndNoTipsMeansEmptyText()
    {
        var model = new LoadingModel();
        model.Begin("x", ["", "  ", " keep "]);
        Assert.Equal("keep", model.Tip);
        model.NextTip();
        Assert.Equal("keep", model.Tip);

        model.Begin("x");
        Assert.Empty(model.Tip);
        model.Tick(100);
        Assert.Empty(model.Tip);
    }

    [Fact]
    public void InfiniteStepDoesNotBreakTipRotation()
    {
        var model = new LoadingModel(tipSeconds: 4);
        model.Begin("x", Tips);
        model.NextTip();
        model.Tick(double.PositiveInfinity);
        model.Tick(double.NaN);
        Assert.Equal("b", model.Tip);
        Assert.Equal(0.0, model.Elapsed, 6);
        Assert.True(model.IsVisible);
    }

    [Fact]
    public void NextTipAdvancesManually()
    {
        var model = new LoadingModel();
        model.Begin("x", Tips);
        model.NextTip();
        Assert.Equal("b", model.Tip);
        model.NextTip();
        model.NextTip();
        Assert.Equal("a", model.Tip);
    }
}

public sealed class HudSettingsTests
{
    [Fact]
    public void ScaleAndSafeMarginAreClamped()
    {
        var settings = new HudSettings { Scale = 9, SafeMargin = -4 };
        Assert.Equal(HudSettings.MaxScale, settings.Scale, 6);
        Assert.Equal(0.0, settings.SafeMargin, 6);

        settings.Scale = 0.01;
        settings.SafeMargin = 5000;
        Assert.Equal(HudSettings.MinScale, settings.Scale, 6);
        Assert.Equal(HudSettings.MaxSafeMargin, settings.SafeMargin, 6);
    }

    [Fact]
    public void NonFiniteValuesAreIgnored()
    {
        var settings = new HudSettings { Scale = 1.25 };
        int version = settings.Version;
        settings.Scale = double.NaN;
        settings.SafeMargin = double.PositiveInfinity;
        settings.SetOffset(HudElement.Ammo, double.NaN, 1);
        Assert.Equal(1.25, settings.Scale, 6);
        Assert.Equal(0.0, settings.SafeMargin, 6);
        Assert.Equal(default(HudElementPlacement), settings.PlacementOf(HudElement.Ammo));
        Assert.Equal(version, settings.Version);
    }

    [Fact]
    public void VersionOnlyChangesWhenSomethingChanges()
    {
        var settings = new HudSettings();
        int start = settings.Version;
        settings.SetEnabled(HudElement.Ammo, true);
        settings.Scale = 1;
        settings.Palette = HudPaletteKind.Standard;
        settings.ResetPlacement(HudElement.Health);
        Assert.Equal(start, settings.Version);

        settings.SetEnabled(HudElement.Ammo, false);
        Assert.NotEqual(start, settings.Version);
        Assert.False(settings.IsEnabled(HudElement.Ammo));

        int afterToggle = settings.Version;
        settings.SetEnabled(HudElement.Ammo, false);
        Assert.Equal(afterToggle, settings.Version);
    }

    [Fact]
    public void PlacementCanBeSetAndReset()
    {
        var settings = new HudSettings();
        settings.SetOffset(HudElement.Health, 10, -20);
        settings.SetAnchor(HudElement.Health, HudAnchor.TopRight);
        Assert.Equal(new HudElementPlacement(HudAnchor.TopRight, 10, -20), settings.PlacementOf(HudElement.Health));

        settings.SetOffset(HudElement.Health, 99999, 0);
        Assert.Equal(HudSettings.MaxOffset, settings.PlacementOf(HudElement.Health).OffsetX, 6);

        settings.ResetPlacement(HudElement.Health);
        Assert.Equal(default(HudElementPlacement), settings.PlacementOf(HudElement.Health));
    }

    [Fact]
    public void RestoringTheStoredPlacementDoesNotBumpTheVersion()
    {
        var settings = new HudSettings();
        int start = settings.Version;
        settings.SetAnchor(HudElement.Health, null);
        settings.SetOffset(HudElement.Health, 0, 0);
        Assert.Equal(start, settings.Version);

        settings.SetOffset(HudElement.Health, 4, 4);
        int changed = settings.Version;
        Assert.NotEqual(start, changed);
        settings.SetOffset(HudElement.Health, 4, 4);
        settings.SetAnchor(HudElement.Health, null);
        Assert.Equal(changed, settings.Version);
    }

    [Fact]
    public void ResetAllRestoresDefaults()
    {
        var settings = new HudSettings { Scale = 1.5, SafeMargin = 40, Palette = HudPaletteKind.ColourBlindSafe };
        settings.SetEnabled(HudElement.Compass, false);
        settings.SetOffset(HudElement.Ammo, 5, 5);
        settings.ResetAll();
        Assert.Equal(1.0, settings.Scale, 6);
        Assert.Equal(0.0, settings.SafeMargin, 6);
        Assert.Equal(HudPaletteKind.Standard, settings.Palette);
        Assert.True(settings.IsEnabled(HudElement.Compass));
        Assert.Equal(default(HudElementPlacement), settings.PlacementOf(HudElement.Ammo));
    }

    [Theory]
    [InlineData(HudAnchor.TopLeft, HudAlign.Start, HudAlign.Start)]
    [InlineData(HudAnchor.TopCenter, HudAlign.Middle, HudAlign.Start)]
    [InlineData(HudAnchor.MiddleRight, HudAlign.End, HudAlign.Middle)]
    [InlineData(HudAnchor.Center, HudAlign.Middle, HudAlign.Middle)]
    [InlineData(HudAnchor.BottomLeft, HudAlign.Start, HudAlign.End)]
    [InlineData(HudAnchor.BottomRight, HudAlign.End, HudAlign.End)]
    public void AnchorsSplitIntoAxes(HudAnchor anchor, HudAlign horizontal, HudAlign vertical)
    {
        Assert.Equal(horizontal, HudAnchors.Horizontal(anchor));
        Assert.Equal(vertical, HudAnchors.Vertical(anchor));
    }

    [Theory]
    [InlineData(1.0, 0x5FD7A6FFu)]
    [InlineData(0.9, 0x5FD7A6FFu)]
    [InlineData(0.5, 0xF2C14EFFu)]
    [InlineData(0.26, 0xF2C14EFFu)]
    [InlineData(0.25, 0xE5533DFFu)]
    [InlineData(0.0, 0xE5533DFFu)]
    public void FractionPicksTheStandardHealthColour(double fraction, uint expected)
    {
        Assert.Equal(expected, HudPalette.Standard.ForFraction(fraction));
    }

    [Fact]
    public void NaNFractionIsTreatedAsCritical()
    {
        Assert.Equal(HudPalette.Standard.Critical, HudPalette.Standard.ForFraction(double.NaN));
    }

    [Fact]
    public void PaletteKindSelectsThePalette()
    {
        Assert.Same(HudPalette.Standard, HudPalette.For(HudPaletteKind.Standard));
        Assert.Same(HudPalette.ColourBlindSafe, HudPalette.For(HudPaletteKind.ColourBlindSafe));
    }

    [Fact]
    public void ColourBlindPaletteSeparatesGoodWarningAndCriticalByLuminance()
    {
        var palette = HudPalette.ColourBlindSafe;
        Assert.True(HudPalette.Contrast(palette.Good, palette.Warning) >= 1.5);
        Assert.True(HudPalette.Contrast(palette.Good, palette.Critical) >= 1.5);
        Assert.True(HudPalette.Contrast(palette.Warning, palette.Critical) >= 1.5);
        Assert.NotEqual(palette.Friendly, palette.Hostile);
    }

    [Fact]
    public void ColourBlindPaletteAvoidsRedGreenPairs()
    {
        var palette = HudPalette.ColourBlindSafe;
        Assert.Equal(0x56B4E9FFu, palette.Good);
        Assert.Equal(0xF0E442FFu, palette.Warning);
        Assert.Equal(0xD55E00FFu, palette.Critical);
    }

    [Fact]
    public void ContrastIsSymmetricAndBounded()
    {
        Assert.Equal(1.0, HudPalette.Contrast(0xFFFFFFFFu, 0xFFFFFFFFu), 6);
        Assert.Equal(HudPalette.Contrast(0x000000FFu, 0xFFFFFFFFu), HudPalette.Contrast(0xFFFFFFFFu, 0x000000FFu), 6);
        Assert.Equal(21.0, HudPalette.Contrast(0x000000FFu, 0xFFFFFFFFu), 6);
    }
}

public sealed class HudInstrumentsTests
{
    [Fact]
    public void Sneak_detection_tracks_hostile_awareness_and_aggro()
    {
        var hidden = SneakDetection.Evaluate(System.Array.Empty<SneakObservation>());
        Assert.Equal(SneakDetectionState.Hidden, hidden.State);
        var caution = SneakDetection.Evaluate(new[] { new SneakObservation(true, false, true, 0.4) });
        Assert.Equal(SneakDetectionState.Caution, caution.State);
        Assert.Equal(40, caution.Level);
        var danger = SneakDetection.Evaluate(new[] { new SneakObservation(true, true, false, 0), new SneakObservation(true, false, true, 0.4) });
        Assert.Equal(SneakDetectionState.Danger, danger.State);
        Assert.Equal(100, danger.Level);
        Assert.Equal(SneakDetectionState.Hidden, SneakDetection.Evaluate(new[] { new SneakObservation(false, true, true, 1) }).State);
        Assert.Equal(SneakDetectionState.Hidden, SneakDetection.Evaluate(System.Array.Empty<SneakObservation>()).State);
    }

    [Fact]
    public void Radiation_is_a_clamped_fraction_with_a_rounded_percent_and_bad_input_keeps_the_last_value()
    {
        var i = new HudInstruments();
        Assert.Equal(0, i.RadiationPercent);

        i.SetRadiation(0.25);
        Assert.Equal(25, i.RadiationPercent);
        i.SetRadiation(double.NaN);
        i.SetRadiation(-0.5);
        i.SetRadiation(double.PositiveInfinity);
        Assert.Equal(0.25, i.Radiation, 6);

        i.SetRadiation(3);
        Assert.Equal(1.0, i.Radiation, 6);
        Assert.Equal(100, i.RadiationPercent);
        i.SetRadiation(0);
        Assert.Equal(0, i.RadiationPercent);
    }

    [Fact]
    public void Ammo_counts_are_three_zero_padded_digits_capped_at_999()
    {
        Assert.Equal("007", HudText.Ammo(7));
        Assert.Equal("999", HudText.Ammo(1234));
        Assert.Equal("000", HudText.Ammo(-4));
        Assert.Equal("000", HudText.Ammo(0));
    }

    [Fact]
    public void Ten_effects_show_eight_and_blank_entries_and_line_breaks_are_cleaned()
    {
        var i = new HudInstruments();
        i.SetEffects(Enumerable.Range(1, 10).Select(n => $"Effect {n}").ToArray());
        Assert.Equal(8, i.Effects.Count);
        Assert.Equal("Effect 8", i.Effects[^1]);

        i.SetEffects(new[] { "", "  ", "A\nB" });
        Assert.Equal(new[] { "A B" }, i.Effects);

        i.SetEffects(null);
        Assert.Empty(i.Effects);
    }

    [Fact]
    public void Status_chips_cap_at_four_keep_insertion_order_and_replace_by_id()
    {
        var i = new HudInstruments();
        Assert.True(i.SetStatus("light", "Light on"));
        i.SetStatus("b", "B");
        i.SetStatus("c", "C");
        i.SetStatus("d", "D");

        Assert.False(i.SetStatus("e", "E"));
        Assert.True(i.SetStatus("b", "B2"));

        Assert.Equal(new[] { "light", "b", "c", "d" }, i.Chips.Select(c => c.Id).ToArray());
        Assert.Equal("B2", i.Chips[1].Text);
        Assert.True(i.ClearStatus("light"));
        Assert.False(i.ClearStatus("light"));
        Assert.True(i.SetStatus("e", "E"));
        Assert.Equal("e", i.Chips[^1].Id);
        Assert.False(i.SetStatus("", "x"));
    }

    [Fact]
    public void The_enemy_bar_fades_in_over_150_ms_and_out_over_300_ms_and_keeps_its_name_while_fading()
    {
        var i = new HudInstruments();
        i.SetEnemy("Raider", 0.5);
        Assert.Equal(0.0, i.EnemyAlpha, 6);
        i.Tick(0.075);
        Assert.Equal(0.5, i.EnemyAlpha, 6);
        i.Tick(0.1);
        Assert.Equal(1.0, i.EnemyAlpha, 6);

        i.ClearEnemy();
        i.Tick(0.15);
        Assert.Equal(0.5, i.EnemyAlpha, 6);
        Assert.Equal("Raider", i.EnemyName);
        i.Tick(0.2);
        Assert.Equal(0.0, i.EnemyAlpha, 6);
    }

    [Fact]
    public void Replacing_the_enemy_updates_in_place_without_a_fade_and_resets_details()
    {
        var i = new HudInstruments();
        i.SetEnemy("Raider", 1);
        i.SetEnemyDetails(12, true);
        i.Tick(1);

        i.SetEnemy("Raider", 0.4);
        Assert.Equal(1.0, i.EnemyAlpha, 6);
        Assert.Equal(0.4, i.EnemyHealth, 6);
        Assert.Equal(12, i.EnemyLevel);
        Assert.True(i.EnemyLegendary);

        i.SetEnemy("Mole rat", 2);
        Assert.Equal(1.0, i.EnemyAlpha, 6);
        Assert.Equal(1.0, i.EnemyHealth, 6);
        Assert.Null(i.EnemyLevel);
        Assert.False(i.EnemyLegendary);

        i.SetEnemy("Mole rat", double.NaN);
        Assert.Equal(1.0, i.EnemyHealth, 6);
    }

    [Fact]
    public void The_sneak_gap_steps_toward_the_target_and_snap_sets_it_at_once()
    {
        var i = new HudInstruments();
        i.SetSneak("HIDDEN", 100);
        Assert.Equal(0.0, i.SneakGap, 6);

        i.Tick(0.033);
        Assert.Equal(4.0, i.SneakGap, 6);
        for (int n = 0; n < 10; n++)
            i.Tick(0.033);
        Assert.Equal(41.0, i.SneakGap, 6);
        i.Tick(10);
        Assert.Equal(HudInstruments.MaxSneakGap, i.SneakGap, 6);

        i.SetSneak("DANGER", 0, snap: true);
        Assert.Equal(0.0, i.SneakGap, 6);
        Assert.Equal("DANGER", i.SneakText);
    }

    [Fact]
    public void A_small_sneak_change_uses_a_one_unit_step_and_empty_text_hides_it()
    {
        var i = new HudInstruments();
        i.SetSneak("HIDDEN", 5, snap: true);
        i.SetSneak("HIDDEN", 10);
        i.Tick(0.033);
        Assert.Equal(7.0, i.SneakGap, 6);

        i.SetSneak("", 50);
        Assert.Equal(string.Empty, i.SneakText);
        Assert.Equal(60.0, i.SneakGap, 6);
    }

    [Fact]
    public void The_critical_meter_flashes_between_full_and_40_percent_only_while_a_charge_is_ready()
    {
        var i = new HudInstruments();
        Assert.False(i.CriticalVisible);

        i.SetCritical(0.5, 0);
        i.Tick(0.1);
        Assert.Equal(1.0, i.CriticalAlpha, 6);

        i.SetCritical(1, 5);
        Assert.Equal(HudInstruments.MaxCharges, i.CriticalCharges);
        double low = 1, high = 0;
        for (int n = 0; n < 50; n++)
        {
            i.Tick(0.01);
            low = System.Math.Min(low, i.CriticalAlpha);
            high = System.Math.Max(high, i.CriticalAlpha);
        }
        Assert.InRange(low, 0.4, 0.45);
        Assert.InRange(high, 0.95, 1.0);

        i.ClearCritical();
        Assert.False(i.CriticalVisible);
        Assert.Equal(1.0, i.CriticalAlpha, 6);
    }

    [Fact]
    public void The_ap_preview_keeps_clamped_segments_and_null_clears_it()
    {
        var i = new HudInstruments();
        i.SetActionPointPreview(40, new[] { 0.2, double.NaN, 1.5 });

        Assert.Equal(40.0, i.ActionPointPreview);
        Assert.Equal(new[] { 0.2, 1.0 }, i.PreviewSegments);
        i.SetActionPointPreview(null, null);
        Assert.Null(i.ActionPointPreview);
        Assert.Empty(i.PreviewSegments);
    }

    [Fact]
    public void Hiding_a_group_hides_only_its_elements_keeps_values_and_survives_hud_hidden_toggles()
    {
        var state = new HudState();
        state.SetHealth(50, 100);
        state.Instruments.SetGroupVisible(HudGroup.Compass, false);

        Assert.False(state.IsShown(HudElement.Compass));
        Assert.True(state.IsShown(HudElement.Health));
        Assert.True(state.IsShown(HudElement.Toasts));
        state.Hidden = true;
        state.Hidden = false;
        Assert.False(state.IsShown(HudElement.Compass));
        Assert.Equal(0.5, state.HealthFraction, 6);

        state.Instruments.SetGroupVisible(HudGroup.Compass, true);
        Assert.True(state.IsShown(HudElement.Compass));
    }

    [Fact]
    public void Action_points_dim_to_half_two_seconds_after_reaching_full_and_brighten_on_change()
    {
        var state = new HudState();
        state.SetActionPoints(60, 100);
        state.Tick(5);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.SetActionPoints(100, 100);
        state.Tick(1.9);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);
        state.Tick(0.2);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);

        state.SetActionPoints(100, 100);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);
        state.SetActionPoints(90, 100);
        Assert.Equal(1.0, state.ActionPointsAlpha, 6);
    }
}

public sealed class HudInstrumentsEdgeTests
{
    [Fact]
    public void The_secondary_count_takes_zero_and_positive_values_ignores_negatives_and_clears_on_null()
    {
        var i = new HudInstruments();
        Assert.Null(i.SecondaryCount);

        i.SetSecondaryCount(5);
        i.SetSecondaryCount(-1);
        Assert.Equal(5, i.SecondaryCount);
        i.SetSecondaryCount(0);
        Assert.Equal(0, i.SecondaryCount);
        i.SetSecondaryCount(null);
        Assert.Null(i.SecondaryCount);
    }

    [Fact]
    public void Enemy_details_drop_a_negative_level_keep_zero_and_reset_when_the_bar_is_shown_again()
    {
        var i = new HudInstruments();
        i.SetEnemy("Raider", 1);

        i.SetEnemyDetails(-3, true);
        Assert.Null(i.EnemyLevel);
        Assert.True(i.EnemyLegendary);
        i.SetEnemyDetails(0, false);
        Assert.Equal(0, i.EnemyLevel);

        i.ClearEnemy();
        i.SetEnemy("Raider", 0.5);
        Assert.Null(i.EnemyLevel);

        i.SetEnemyDetails(7, true);
        i.SetEnemy(null, -4);
        Assert.Equal("", i.EnemyName);
        Assert.Equal(0.0, i.EnemyHealth);
        Assert.Null(i.EnemyLevel);
        Assert.False(i.EnemyLegendary);
    }

    [Fact]
    public void The_critical_meter_clamps_charges_and_fraction_and_ignores_a_non_finite_fraction()
    {
        var i = new HudInstruments();
        i.SetCritical(double.NaN, 2);
        Assert.False(i.CriticalVisible);
        Assert.Equal(0, i.CriticalCharges);

        i.SetCritical(0.5, 9);
        Assert.True(i.CriticalVisible);
        Assert.Equal(0.5, i.CriticalFraction);
        Assert.Equal(HudInstruments.MaxCharges, i.CriticalCharges);
        Assert.True(i.CriticalReady);

        i.SetCritical(double.PositiveInfinity, 1);
        Assert.Equal(HudInstruments.MaxCharges, i.CriticalCharges);

        i.SetCritical(2, -4);
        Assert.Equal(1.0, i.CriticalFraction);
        Assert.Equal(0, i.CriticalCharges);
        Assert.True(i.CriticalVisible);
        Assert.False(i.CriticalReady);
        Assert.Equal(1.0, i.CriticalAlpha);

        i.ClearCritical();
        Assert.False(i.CriticalVisible);
        Assert.Equal(0.0, i.CriticalFraction);
    }

    [Fact]
    public void The_sneak_text_is_trimmed_the_target_is_clamped_to_a_percent_and_a_non_finite_level_only_updates_the_text()
    {
        var i = new HudInstruments();

        i.SetSneak("  Hidden ", 50, snap: true);
        Assert.Equal("Hidden", i.SneakText);
        Assert.Equal(60.0, i.SneakGap, 6);

        i.SetSneak("Hidden", 250);
        Assert.Equal(60.0, i.SneakGap, 6);
        i.SetSneak("Danger", double.NaN, snap: true);
        Assert.Equal("Danger", i.SneakText);
        Assert.Equal(60.0, i.SneakGap, 6);

        i.SetSneak("", 100);
        Assert.Equal(120.0, i.SneakGap, 6);
        i.SetSneak(null, -5);
        Assert.Equal("", i.SneakText);
        Assert.Equal(0.0, i.SneakGap, 6);
    }

    [Fact]
    public void A_status_chip_keeps_its_id_untouched_trims_its_text_and_rejects_blank_input()
    {
        var i = new HudInstruments();

        Assert.True(i.SetStatus("rad", "  Irradiated "));
        Assert.Equal(new HudStatusChip("rad", "Irradiated"), Assert.Single(i.Chips));
        Assert.False(i.SetStatus("rad", "   "));
        Assert.False(i.SetStatus("  ", "x"));
        Assert.Equal("Irradiated", Assert.Single(i.Chips).Text);
        Assert.False(i.ClearStatus("missing"));
    }

    [Fact]
    public void Setting_no_effects_clears_the_old_ones()
    {
        var i = new HudInstruments();
        i.SetEffects(new[] { "Well rested" });
        Assert.Equal(new[] { "Well rested" }, i.Effects);

        i.SetEffects(null);
        Assert.Empty(i.Effects);
    }

    [Fact]
    public void The_ap_preview_accepts_zero_drops_non_finite_segments_and_clears_on_a_bad_projection()
    {
        var i = new HudInstruments();

        i.SetActionPointPreview(0, new[] { 0.5, double.NaN, 2, -1, double.PositiveInfinity });
        Assert.Equal(0.0, i.ActionPointPreview);
        Assert.Equal(new[] { 0.5, 1.0, 0.0 }, i.PreviewSegments);

        i.SetActionPointPreview(3, null);
        Assert.Equal(3.0, i.ActionPointPreview);
        Assert.Empty(i.PreviewSegments);

        i.SetActionPointPreview(4, new[] { 0.25 });
        i.SetActionPointPreview(-1, new[] { 0.25 });
        Assert.Null(i.ActionPointPreview);
        Assert.Empty(i.PreviewSegments);
        i.SetActionPointPreview(double.NaN, new[] { 0.25 });
        Assert.Null(i.ActionPointPreview);
        i.SetActionPointPreview(null, null);
        Assert.Null(i.ActionPointPreview);
    }

    [Fact]
    public void Showing_a_hidden_group_once_undoes_any_number_of_hides_and_every_group_starts_visible()
    {
        var i = new HudInstruments();
        Assert.All(Enum.GetValues<HudGroup>(), g => Assert.True(i.IsGroupVisible(g)));

        i.SetGroupVisible(HudGroup.Ammo, false);
        i.SetGroupVisible(HudGroup.Ammo, false);
        Assert.False(i.IsGroupVisible(HudGroup.Ammo));
        Assert.True(i.IsGroupVisible(HudGroup.Vitals));
        i.SetGroupVisible(HudGroup.Ammo, true);
        Assert.True(i.IsGroupVisible(HudGroup.Ammo));
    }

    [Fact]
    public void Zero_negative_and_non_finite_ticks_change_nothing()
    {
        var i = new HudInstruments();
        i.SetEnemy("Raider", 1);
        i.SetSneak("Hidden", 100);
        i.Tick(0);
        i.Tick(-1);
        i.Tick(double.NaN);
        i.Tick(double.PositiveInfinity);

        Assert.Equal(0.0, i.EnemyAlpha);
        Assert.Equal(0.0, i.SneakGap);
        i.Tick(0.075);
        Assert.Equal(0.5, i.EnemyAlpha, 6);
        Assert.Equal(8.0, i.SneakGap, 6);
    }
}

public sealed class SubtitleEdgeTests
{
    private static double Measure(string text) => text.Length * 10;

    [Fact]
    public void A_zero_fade_time_shows_every_line_at_full_alpha_from_the_first_frame()
    {
        var queue = new SubtitleQueue(Measure, 100) { FadeSeconds = 0 };

        queue.Add("hello", seconds: 2);

        Assert.Equal(1.0, Assert.Single(queue.Visible).Alpha);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.PositiveInfinity)]
    public void A_bad_requested_duration_falls_back_to_the_reading_time_with_its_floor(double seconds)
    {
        var queue = new SubtitleQueue(Measure, 100);

        queue.Add("hello", seconds: seconds);
        queue.Tick(1.19);
        Assert.Single(queue.Visible);
        queue.Tick(0.02);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void A_very_short_requested_duration_is_raised_to_half_a_second()
    {
        var queue = new SubtitleQueue(Measure, 100);

        queue.Add("hi", seconds: 0.1);
        queue.Tick(0.49);
        Assert.Single(queue.Visible);
        queue.Tick(0.02);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void Opening_a_dialogue_drops_queued_barks_and_keeps_queued_conversation_lines()
    {
        var queue = new SubtitleQueue(Measure, 100, maxActive: 1);

        queue.Add("one", "Guard", 1);
        queue.Add("two", "Guard", 1);
        queue.Add("three", "Guard", 1, conversation: true);
        queue.OpenDialogue();

        Assert.Equal(1, queue.PendingCount);
    }

    [Fact]
    public void The_speaker_is_trimmed_and_a_missing_speaker_is_empty()
    {
        var queue = new SubtitleQueue(Measure, 100, maxActive: 2);

        queue.Add("one", "  Piper  ");
        queue.Add("two");

        Assert.Equal(new[] { "Piper", "" }, queue.Visible.Select(v => v.Speaker));
    }
}

public sealed class LoadingEdgeTests
{
    [Fact]
    public void A_negative_or_non_finite_minimum_display_time_means_no_minimum()
    {
        foreach (var minimum in new[] { -5.0, double.NaN, double.PositiveInfinity })
        {
            var finished = 0;
            var model = new LoadingModel(minimum);
            model.Begin("Loading", onFinished: () => finished++);

            model.Complete();

            Assert.Equal(LoadingPhase.Finished, model.Phase);
            Assert.Equal(1, finished);
        }
    }

    [Fact]
    public void A_non_finite_tip_period_stops_the_rotation()
    {
        var model = new LoadingModel(1.5, double.NaN);
        model.Begin("Loading", new[] { "first", "second" });

        model.Tick(100);

        Assert.Equal("first", model.Tip);
    }

    [Fact]
    public void A_nan_progress_is_ignored_and_infinity_counts_as_complete()
    {
        var model = new LoadingModel();
        model.Begin("Loading");
        model.SetProgress(0.5);

        model.SetProgress(double.NaN);
        Assert.Equal(0.5, model.Progress);
        model.SetProgress(double.PositiveInfinity);
        Assert.Equal(1.0, model.Progress);
    }

    [Fact]
    public void Progress_complete_and_ticks_do_nothing_before_a_load_begins()
    {
        var model = new LoadingModel();

        model.SetProgress(0.5);
        model.Complete();
        model.Tick(5);

        Assert.Equal(LoadingPhase.Idle, model.Phase);
        Assert.Equal(0.0, model.Progress);
        Assert.Equal(0.0, model.Elapsed);
        Assert.False(model.WorkComplete);
    }

    [Fact]
    public void A_first_tip_past_the_end_wraps_modulo_the_tip_count()
    {
        var model = new LoadingModel();

        model.Begin("Loading", new[] { "a", "b", "c" }, firstTip: 5);

        Assert.Equal("c", model.Tip);
    }
}

public sealed class HudPlacementTests
{
    private const double StageW = 1280;
    private const double StageH = 720;

    private static LayoutRect Slot(HudElement element) =>
        HudLayouts.Default.Row(HudSlots.Key(element))!.Rect;

    private static HudPlaced Place(HudElement element, double areaW, double areaH, double margin = 0, double scale = 1,
        HudElementPlacement user = default) =>
        HudPlacement.Place(Slot(element), StageW, StageH, new LayoutRect(0, 0, areaW, areaH), margin, scale, user);

    private static void AssertRect(LayoutRect expected, LayoutRect actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
        Assert.Equal(expected.Width, actual.Width, 6);
        Assert.Equal(expected.Height, actual.Height, 6);
    }

    [Fact]
    public void DefaultLayoutHasOneUniqueSlotPerElement()
    {
        var keys = HudLayouts.Default.Rows.Select(row => row.Path).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var element in System.Enum.GetValues<HudElement>())
            Assert.Contains(HudSlots.Key(element), keys);
        Assert.Equal(HudSlots.Menu, HudLayouts.Default.Menu);
    }

    [Fact]
    public void DefaultSlotsStayInsideTheStageAndDoNotOverlap()
    {
        var rows = HudLayouts.Default.Rows;
        foreach (var row in rows)
        {
            Assert.True(row.Rect.X >= 0 && row.Rect.Y >= 0);
            Assert.True(row.Rect.X + row.Rect.Width <= StageW);
            Assert.True(row.Rect.Y + row.Rect.Height <= StageH);
        }
        for (int i = 0; i < rows.Count; i++)
            for (int j = i + 1; j < rows.Count; j++)
            {
                var a = rows[i].Rect;
                var b = rows[j].Rect;
                bool apart = a.X + a.Width <= b.X || b.X + b.Width <= a.X || a.Y + a.Height <= b.Y || b.Y + b.Height <= a.Y;
                Assert.True(apart, $"{rows[i].Path} overlaps {rows[j].Path}");
            }
    }

    [Fact]
    public void AtStageSizeEverySlotLandsWhereTheLayoutPutIt()
    {
        foreach (var element in System.Enum.GetValues<HudElement>())
        {
            var placed = Place(element, StageW, StageH);
            AssertRect(Slot(element), placed.Rect);
            Assert.Equal(1.0, placed.Scale, 6);
        }
    }

    [Fact]
    public void ScalingTheWindowScalesEdgeDistancesAndSizes()
    {
        var placed = Place(HudElement.Health, 1920, 1080);
        AssertRect(new LayoutRect(60, 996, 420, 30), placed.Rect);
        Assert.Equal(1.5, placed.Scale, 6);
    }

    [Fact]
    public void RightAndCentreSlotsStickToTheirEdgeOnAnUltrawideScreen()
    {
        var right = Place(HudElement.ActionPoints, 2560, 720).Rect;
        Assert.Equal(2560 - 40 - 280.0, right.X, 6);
        var centre = Place(HudElement.Compass, 2560, 720).Rect;
        Assert.Equal(1280 - 200.0, centre.X, 6);
    }

    [Fact]
    public void UserScaleGrowsTheWidgetButKeepsItsAnchoredEdge()
    {
        var left = Place(HudElement.Health, StageW, StageH, scale: 2);
        Assert.Equal(40.0, left.Rect.X, 6);
        Assert.Equal(560.0, left.Rect.Width, 6);
        Assert.Equal(2.0, left.Scale, 6);

        var right = Place(HudElement.ActionPoints, StageW, StageH, scale: 2).Rect;
        Assert.Equal(StageW - 40, right.X + right.Width, 6);
    }

    [Fact]
    public void SafeMarginInsetsEveryEdge()
    {
        var left = Place(HudElement.Health, StageW, StageH, margin: 30).Rect;
        Assert.Equal(70.0, left.X, 6);
        Assert.Equal(664.0 - 30, left.Y, 6);
    }

    [Fact]
    public void UserOffsetMovesTheWidget()
    {
        var moved = Place(HudElement.Health, StageW, StageH, user: new HudElementPlacement(null, 10, -5)).Rect;
        Assert.Equal(50.0, moved.X, 6);
        Assert.Equal(659.0, moved.Y, 6);
    }

    [Fact]
    public void AnchorOverrideSnapsToTheChosenCorner()
    {
        var rect = Place(HudElement.Health, StageW, StageH, user: new HudElementPlacement(HudAnchor.TopRight, 0, 0)).Rect;
        Assert.Equal(StageW - 280, rect.X, 6);
        Assert.Equal(0.0, rect.Y, 6);

        var centred = Place(HudElement.Health, StageW, StageH, user: new HudElementPlacement(HudAnchor.Center, 0, 0)).Rect;
        Assert.Equal((StageW - 280) / 2, centred.X, 6);
        Assert.Equal((StageH - 20) / 2, centred.Y, 6);
    }

    [Fact]
    public void OffsetsCannotPushAWidgetOutOfTheSafeArea()
    {
        var far = Place(HudElement.Health, StageW, StageH, margin: 20, user: new HudElementPlacement(null, 5000, 5000)).Rect;
        Assert.Equal(StageW - 20 - 280, far.X, 6);
        Assert.Equal(StageH - 20 - 20, far.Y, 6);

        var near = Place(HudElement.Health, StageW, StageH, margin: 20, user: new HudElementPlacement(null, -5000, -5000)).Rect;
        Assert.Equal(20.0, near.X, 6);
        Assert.Equal(20.0, near.Y, 6);
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1080)]
    [InlineData(1024, 768)]
    [InlineData(800, 600)]
    public void EverySlotStaysOnScreenAtCommonResolutions(double width, double height)
    {
        foreach (var element in System.Enum.GetValues<HudElement>())
        {
            var rect = Place(element, width, height).Rect;
            Assert.True(rect.X >= -1e-6 && rect.Y >= -1e-6, element.ToString());
            Assert.True(rect.X + rect.Width <= width + 1e-6, element.ToString());
            Assert.True(rect.Y + rect.Height <= height + 1e-6, element.ToString());
        }
    }

    [Fact]
    public void ReplacementLayoutRowsWinOverTheDefaults()
    {
        var custom = new MenuLayout(HudSlots.Menu, "default", 1920, 1080, [],
            [new LayoutRow("health", LayoutRowKind.Shape, 0, true, new LayoutRect(100, 900, 400, 40), null)]);
        var resolved = LayoutRows.Resolve(custom, HudLayouts.Default, HudSlots.Key(HudElement.Health));
        Assert.NotNull(resolved);
        Assert.Same(custom, resolved.Value.Layout);
        var compass = LayoutRows.Resolve(custom, HudLayouts.Default, HudSlots.Key(HudElement.Compass));
        Assert.Same(HudLayouts.Default, compass!.Value.Layout);
    }
}

public sealed class CompassGap9Tests
{
    private static readonly CompassMarker[] None = [];

    private static CompassMarker Marker(string id, double bearing, bool pinned = false, CompassMarkerKind kind = CompassMarkerKind.Location) =>
        new(id, bearing, kind, pinned);

    [Fact]
    public void Defaults_are_a_half_turn_window_with_four_degrees_of_hysteresis()
    {
        var model = new CompassModel();

        Assert.Equal(180.0, model.Span);
        Assert.Equal(4.0, model.Hysteresis);
        Assert.Empty(model.Ticks);
        Assert.Empty(model.Markers);
    }

    [Fact]
    public void The_constructor_takes_the_edge_values_and_rejects_nan()
    {
        var full = new CompassModel(360, 0);
        Assert.Equal(360.0, full.Span);
        Assert.Equal(0.0, full.Hysteresis);

        Assert.Throws<ArgumentOutOfRangeException>(() => new CompassModel(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CompassModel(180, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CompassModel(-90));
    }

    [Fact]
    public void Facing_north_lists_every_tick_in_order_with_exact_position_label_alpha_and_major()
    {
        var model = new CompassModel();
        model.Update(0, None);

        var expected = new (double Position, string? Label, double Alpha, bool Major)[]
        {
            (0, "N", 1, true),
            (1.0 / 6, null, 1, false),
            (2.0 / 6, null, 1, false),
            (3.0 / 6, "NE", 1, true),
            (4.0 / 6, null, 1, false),
            (5.0 / 6, null, (1 - 5.0 / 6) / 0.25, false),
            (1, "E", 0, true),
            (-1, "W", 0, true),
            (-5.0 / 6, null, (1 - 5.0 / 6) / 0.25, false),
            (-4.0 / 6, null, 1, false),
            (-3.0 / 6, "NW", 1, true),
            (-2.0 / 6, null, 1, false),
            (-1.0 / 6, null, 1, false),
        };

        Assert.Equal(expected.Length, model.Ticks.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Position, model.Ticks[i].Position, 9);
            Assert.Equal(expected[i].Label, model.Ticks[i].Label);
            Assert.Equal(expected[i].Alpha, model.Ticks[i].Alpha, 9);
            Assert.Equal(expected[i].Major, model.Ticks[i].Major);
        }
    }

    [Fact]
    public void A_narrow_span_keeps_only_the_ticks_inside_it_and_stretches_their_positions()
    {
        var model = new CompassModel(90);
        model.Update(0, None);

        Assert.Equal(
            new (string? Label, bool Major)[] { ("N", true), (null, false), (null, false), ("NE", true), ("NW", true), (null, false), (null, false) },
            model.Ticks.Select(t => (t.Label, t.Major)).ToArray());
        Assert.Equal(
            new[] { 0.0, 1.0 / 3, 2.0 / 3, 1.0, -1.0, -2.0 / 3, -1.0 / 3 },
            model.Ticks.Select(t => t.Position).ToArray(),
            new ToleranceComparer());
    }

    [Fact]
    public void A_full_turn_span_shows_all_twenty_four_ticks_with_the_rear_one_at_minus_one()
    {
        var model = new CompassModel(360);
        model.Update(0, None);

        Assert.Equal(24, model.Ticks.Count);
        var rear = model.Ticks.Single(t => t.Label == "S");
        Assert.Equal(-1.0, rear.Position, 9);
        Assert.Equal(0.0, rear.Alpha, 9);
    }

    [Fact]
    public void Update_replaces_the_previous_ticks_and_markers()
    {
        var model = new CompassModel();
        model.Update(0, [Marker("m", 10)]);
        model.Update(90, None);

        Assert.Empty(model.Markers);
        Assert.Equal(-1.0, model.Ticks.Single(t => t.Label == "N").Position, 9);
        Assert.Equal(13, model.Ticks.Count);
    }

    [Fact]
    public void Marker_views_keep_id_kind_and_input_order_with_exact_position_and_alpha()
    {
        var model = new CompassModel();
        model.Update(0, [
            Marker("q", 45, kind: CompassMarkerKind.Objective),
            Marker("h", -45, kind: CompassMarkerKind.Hostile),
            Marker("f", 0, kind: CompassMarkerKind.Friendly)]);

        Assert.Equal(
            new[]
            {
                new CompassMarkerView("q", CompassMarkerKind.Objective, 0.5, 1, false),
                new CompassMarkerView("h", CompassMarkerKind.Hostile, -0.5, 1, false),
                new CompassMarkerView("f", CompassMarkerKind.Friendly, 0, 1, false),
            },
            model.Markers.ToArray());
    }

    [Fact]
    public void A_marker_held_by_hysteresis_sits_on_the_edge_fully_faded_on_both_sides()
    {
        var model = new CompassModel(180, 4);
        model.Update(0, [Marker("r", 89), Marker("l", -89)]);

        model.Update(0, [Marker("r", 94), Marker("l", -94)]);

        Assert.Equal(
            new[]
            {
                new CompassMarkerView("r", CompassMarkerKind.Location, 1, 0, false),
                new CompassMarkerView("l", CompassMarkerKind.Location, -1, 0, false),
            },
            model.Markers.ToArray());
    }

    [Fact]
    public void Hysteresis_width_sets_how_far_past_the_edge_a_visible_marker_is_held()
    {
        var model = new CompassModel(180, 10);
        model.Update(0, [Marker("m", 90)]);
        Assert.Single(model.Markers);

        model.Update(0, [Marker("m", 100)]);
        Assert.Single(model.Markers);

        model.Update(0, [Marker("m", 100.5)]);
        Assert.Empty(model.Markers);

        var none = new CompassModel(180, 0);
        none.Update(0, [Marker("m", 90)]);
        none.Update(0, [Marker("m", 90.5)]);
        Assert.Empty(none.Markers);
    }

    [Fact]
    public void A_marker_dropped_from_the_input_loses_its_held_state()
    {
        var model = new CompassModel(180, 4);
        model.Update(0, [Marker("m", 89)]);
        model.Update(0, None);

        model.Update(0, [Marker("m", 92)]);

        Assert.Empty(model.Markers);
    }

    [Fact]
    public void A_pinned_marker_that_comes_back_in_range_is_a_normal_marker_again()
    {
        var model = new CompassModel(180, 4);
        model.Update(0, [Marker("m", 120, pinned: true)]);
        Assert.Equal(new CompassMarkerView("m", CompassMarkerKind.Location, 1, 1, true), model.Markers.Single());

        model.Update(0, [Marker("m", 45, pinned: true)]);

        Assert.Equal(new CompassMarkerView("m", CompassMarkerKind.Location, 0.5, 1, false), model.Markers.Single());
    }

    [Fact]
    public void A_marker_exactly_behind_with_no_history_pins_to_the_left()
    {
        var model = new CompassModel();
        model.Update(0, [Marker("m", 180, pinned: true)]);

        Assert.Equal(new CompassMarkerView("m", CompassMarkerKind.Location, -1, 1, true), model.Markers.Single());
    }

    [Fact]
    public void Hysteresis_width_also_sets_how_close_to_the_back_a_pinned_side_sticks()
    {
        var wide = new CompassModel(180, 10);
        wide.Update(0, [Marker("m", 179, pinned: true)]);
        wide.Update(0, [Marker("m", 185, pinned: true)]);
        Assert.Equal(1.0, wide.Markers.Single().Position, 9);

        var narrow = new CompassModel(180, 4);
        narrow.Update(0, [Marker("m", 179, pinned: true)]);
        narrow.Update(0, [Marker("m", 185, pinned: true)]);
        Assert.Equal(-1.0, narrow.Markers.Single().Position, 9);
    }

    [Fact]
    public void A_pinned_side_is_forgotten_after_the_marker_leaves_the_input()
    {
        var model = new CompassModel(180, 10);
        model.Update(0, [Marker("m", 179, pinned: true)]);
        model.Update(0, None);

        model.Update(0, [Marker("m", 185, pinned: true)]);

        Assert.Equal(-1.0, model.Markers.Single().Position, 9);
    }

    [Fact]
    public void An_infinite_heading_reads_as_north()
    {
        var model = new CompassModel();
        model.Update(double.PositiveInfinity, [Marker("m", 45)]);

        Assert.Equal(0.5, model.Markers.Single().Position, 9);
        Assert.Equal(0.0, model.Ticks.Single(t => t.Label == "N").Position, 9);
    }

    private sealed class ToleranceComparer : System.Collections.Generic.IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) < 1e-9;

        public int GetHashCode(double obj) => 0;
    }
}

public sealed class ContextPromptTests
{
    [Theory]
    [InlineData("Open the hatch\0", "Open the hatch")]
    [InlineData("  Pull lever \0\0", "Pull lever")]
    [InlineData("\0", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Activate_text_drops_trailing_nuls_and_blank_text(string? stored, string? expected)
    {
        Assert.Equal(expected, ActivationTexts.Clean(stored));
    }

    [Fact]
    public void Showing_details_stores_the_supplied_text_exactly()
    {
        var model = new ContextPromptModel();
        model.ShowDetails("Sample Door", "OPEN it", "e");

        Assert.True(model.Visible);
        Assert.Equal("Sample Door", model.TargetName);
        Assert.Equal("OPEN it", model.Action);
        Assert.Equal("e", model.Binding);
        Assert.Equal("e: OPEN it", model.ActionLine);
    }

    [Fact]
    public void Markup_looking_text_and_newlines_are_kept_literally()
    {
        var model = new ContextPromptModel();
        model.ShowDetails("[b]Door[/b]\nSecond line", "[color=red]Open[/color]\r\nmore", "[E]");

        Assert.Equal("[b]Door[/b]\nSecond line", model.TargetName);
        Assert.Equal("[color=red]Open[/color]\r\nmore", model.Action);
        Assert.Equal("[E]: [color=red]Open[/color]\r\nmore", model.ActionLine);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    [InlineData(null)]
    public void An_empty_or_whitespace_action_clears_the_display(string? action)
    {
        var model = new ContextPromptModel();
        model.ShowDetails("Door", "Open", "E");

        model.ShowDetails("Door", action, "E");

        Assert.False(model.Visible);
        Assert.Equal("", model.TargetName);
        Assert.Equal("", model.Action);
        Assert.Equal("", model.Binding);
        Assert.Equal("", model.ActionLine);
    }

    [Fact]
    public void An_empty_target_name_or_binding_is_allowed_and_nothing_is_invented()
    {
        var model = new ContextPromptModel();
        model.ShowDetails("", "Take", "");

        Assert.True(model.Visible);
        Assert.Equal("", model.TargetName);
        Assert.Equal("Take", model.ActionLine);

        model.ShowDetails(null, "Take", "   ");
        Assert.Equal("", model.TargetName);
        Assert.Equal("Take", model.ActionLine);
    }

    [Fact]
    public void Clearing_drops_all_retained_text_and_a_new_show_reuses_the_model()
    {
        var model = new ContextPromptModel();
        model.ShowDetails("Door", "Open", "E");
        model.ClearDetails();

        Assert.False(model.Visible);
        Assert.Equal("", model.TargetName);
        Assert.Equal("", model.Binding);

        model.ShowDetails("Crate", "Search", "F");
        Assert.True(model.Visible);
        Assert.Equal("Crate", model.TargetName);
    }

    [Fact]
    public void Clearing_before_anything_was_shown_is_harmless_and_does_not_change_the_version()
    {
        var model = new ContextPromptModel();
        int version = model.Version;

        model.ClearDetails();

        Assert.Equal(version, model.Version);
        Assert.False(model.Visible);
    }

    [Fact]
    public void The_version_moves_only_when_the_shown_text_changes()
    {
        var model = new ContextPromptModel();
        model.ShowDetails("Door", "Open", "E");
        int version = model.Version;

        model.ShowDetails("Door", "Open", "E");
        Assert.Equal(version, model.Version);

        model.ShowDetails("Door", "Close", "E");
        Assert.NotEqual(version, model.Version);
    }

    [Fact]
    public void Very_long_text_is_stored_whole_for_the_view_to_wrap_and_trim()
    {
        var model = new ContextPromptModel();
        string target = new string('x', 5000);
        model.ShowDetails(target, "Use", "E");

        Assert.Equal(5000, model.TargetName.Length);
    }

    [Fact]
    public void A_source_feeds_and_clears_the_prompt()
    {
        var source = new InMemoryContextPromptSource();
        var model = new ContextPromptModel();

        source.Set("Terminal", "Use", "E");
        model.Sync(source);
        Assert.Equal("E: Use", model.ActionLine);
        Assert.Equal("Terminal", model.TargetName);

        source.Clear();
        model.Sync(source);
        Assert.False(model.Visible);
        Assert.Equal("", model.ActionLine);
    }

    [Fact]
    public void A_source_with_a_blank_action_leaves_the_prompt_hidden()
    {
        var source = new InMemoryContextPromptSource();
        source.Set("Terminal", " ", "E");
        var model = new ContextPromptModel();

        model.Sync(source);

        Assert.False(model.Visible);
    }
}

public class ButtonTagsTests
{
    [Fact]
    public void AKnownTagShowsItsBoundKeyAndOtherTagsStay()
    {
        var text = ButtonTags.Fill("[Activate] to open, [PipBoy] map, [Jump] to hop, [pagebreak] <Alias=Name>",
            action => action switch { "activate" => "E", "ui_pipboy" => "TAB", _ => null });

        Assert.Equal("[E] to open, [TAB] map, [Jump] to hop, [pagebreak] <Alias=Name>", text);
    }

    [Fact]
    public void MenuTagsNameTheMouseButtonsAndTheAcceptKey()
    {
        var text = ButtonTags.Fill("[Click], hold [Mouse2], press [Accept]",
            action => action == "ui_accept" ? "ENTER" : null);

        Assert.Equal("[LEFT MOUSE], hold [RIGHT MOUSE], press [ENTER]", text);
    }

    [Fact]
    public void ThePowerArmourWarningNamesTheBoundActivateKey()
    {
        var source = new InMemoryPowerArmorSource();
        source.Bind("activate", "E");
        source.Set(new PowerArmorState([], 0, HasCore: false, WarningText: "Hold [Activate] to Exit."));
        var overlay = new PowerArmorHudModel();

        overlay.Sync(source);

        Assert.Equal("Hold [E] to Exit.", overlay.WarningText);
    }
}

public class ToastQueueTests
{
    static ToastOptions Exact(int maxVisible = 3, double minHold = 2, double maxHold = 8, double fadeIn = 0.25, double fadeOut = 0.5) => new()
    {
        MaxVisible = maxVisible,
        FadeIn = fadeIn,
        FadeOut = fadeOut,
        DisplayTimeMs = (int)System.Math.Round(minHold * 1000),
        ShortDisplayTimeMs = (int)System.Math.Round(minHold * 1000),
        ThrottleTimeMs = 0,
    };

    [Theory]
    [InlineData(ToastKind.Error, 5)]
    [InlineData(ToastKind.Warning, 4)]
    [InlineData(ToastKind.Quest, 3)]
    [InlineData(ToastKind.Discovery, 2)]
    [InlineData(ToastKind.Success, 1)]
    [InlineData(ToastKind.Info, 0)]
    [InlineData((ToastKind)99, 0)]
    public void Each_kind_has_its_own_priority_rank(ToastKind kind, int expected)
    {
        Assert.Equal(expected, ToastQueue.PriorityOf(kind));
    }

    [Fact]
    public void The_display_text_only_shows_a_count_once_a_toast_has_merged()
    {
        Assert.Equal("Saved", new ToastView(1, "Saved", ToastKind.Info, 1, 1, 1).DisplayText);
        Assert.Equal("Saved (x3)", new ToastView(1, "Saved", ToastKind.Info, 3, 1, 1).DisplayText);
    }

    [Fact]
    public void A_toast_counts_as_present_while_waiting_or_on_screen_and_not_after()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1, fadeIn: 0, fadeOut: 0));
        int first = queue.Enqueue("a", ToastKind.Info);
        int waiting = queue.Enqueue("b", ToastKind.Info);

        Assert.True(queue.Contains(first));
        Assert.True(queue.Contains(waiting));

        queue.Dismiss(first);
        queue.Tick(0.125);

        Assert.False(queue.Contains(first));
        Assert.True(queue.Contains(waiting));
    }

    [Fact]
    public void A_script_tip_goes_over_an_open_menu_and_a_plain_notice_does_not()
    {
        var state = new HudState { Toasts = new ToastQueue(), MenuOpen = true };
        state.Toasts.Show("Saved");
        Assert.False(state.ToastsOverMenu);

        state.Toasts.Enqueue("Pick a face part", ToastKind.Info, holdSeconds: 5, merge: false);
        Assert.True(state.ToastsOverMenu);
        state.PushHidden();
        Assert.True(state.IsShown(HudElement.Toasts));
        state.CharGenHudMode = 3;
        Assert.False(state.ToastsOverMenu);
        state.CharGenHudMode = 0;

        state.MenuOpen = false;
        Assert.False(state.ToastsOverMenu);
    }

    [Fact]
    public void PipBoy_suppresses_toasts_over_menu_even_for_help_tips()
    {
        var state = new HudState { Toasts = new ToastQueue(), MenuOpen = true, PipBoyOpen = true };
        state.Toasts.Enqueue("Move the mouse while holding [RIGHT MOUSE] to look around.", ToastKind.Info, holdSeconds: 5, merge: false);
        state.Toasts.Show("Discovered: Museum of Freedom", ToastKind.Discovery);

        Assert.False(state.ToastsOverMenu);
        Assert.False(state.IsShown(HudElement.Toasts));

        state.PipBoyOpen = false;
        Assert.True(state.ToastsOverMenu);
        Assert.True(state.IsShown(HudElement.Toasts));
    }

    [Fact]
    public void Notice_box_required_height_preserves_minimum_for_one_line_and_expands_for_wrapped_lines()
    {
        Assert.Equal(64, TextWrap.RequiredHeight(minHeight: 64, contentTop: 25, lineCount: 1, lineHeight: 23, bottomPad: 8));
        Assert.Equal(79, TextWrap.RequiredHeight(minHeight: 64, contentTop: 25, lineCount: 2, lineHeight: 23, bottomPad: 8));
        Assert.Equal(102, TextWrap.RequiredHeight(minHeight: 64, contentTop: 25, lineCount: 3, lineHeight: 23, bottomPad: 8));
        Assert.Equal(125, TextWrap.RequiredHeight(minHeight: 64, contentTop: 25, lineCount: 6, lineHeight: 23, bottomPad: 8));
    }

    [Fact]
    public void Text_is_trimmed_and_toasts_of_a_different_kind_do_not_merge()
    {
        var queue = new ToastQueue(Exact());

        int first = queue.Enqueue("  hi  ", ToastKind.Info);
        int same = queue.Enqueue("hi", ToastKind.Info);
        int other = queue.Enqueue("hi", ToastKind.Warning);

        Assert.Equal(first, same);
        Assert.NotEqual(first, other);
        Assert.Equal(2, queue.Visible.Count);
        Assert.Equal("hi", queue.Visible[0].Text);
        Assert.Equal(2, queue.Visible[0].Count);
        Assert.Equal(1, queue.Visible[1].Count);
    }

    [Fact]
    public void A_duplicate_of_a_waiting_toast_merges_into_it_and_shows_the_count_when_it_is_promoted()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1));
        queue.Enqueue("a", ToastKind.Info);
        int waiting = queue.Enqueue("b", ToastKind.Info);

        Assert.Equal(waiting, queue.Enqueue("b", ToastKind.Info));
        Assert.Equal(1, queue.PendingCount);

        queue.Tick(2.75);

        var shown = Assert.Single(queue.Visible);
        Assert.Equal(waiting, shown.Id);
        Assert.Equal(2, shown.Count);
        Assert.Equal("b (x2)", shown.DisplayText);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void Merging_raises_the_waiting_toast_rank_so_it_pushes_out_a_lower_visible_one()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1));
        queue.Enqueue("a", ToastKind.Info);
        queue.Enqueue("b", ToastKind.Info);
        Assert.Equal(0.0, queue.Visible[0].Alpha, 6);
        queue.Tick(0.125);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);

        queue.Enqueue("b", ToastKind.Info, priority: 4);

        Assert.Equal("a", queue.Visible[0].Text);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);
        queue.Tick(0.25);
        var shown = Assert.Single(queue.Visible);
        Assert.Equal("b", shown.Text);
        Assert.Equal(2, shown.Count);
    }

    [Fact]
    public void Dismissing_during_the_fade_in_continues_from_the_current_opacity()
    {
        var queue = new ToastQueue(Exact());
        int id = queue.Enqueue("a", ToastKind.Info);
        queue.Tick(0.125);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);

        queue.Dismiss(id);

        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);
        Assert.Equal(1.0, queue.Visible[0].Enter, 6);
        queue.Tick(0.125);
        Assert.Equal(0.25, queue.Visible[0].Alpha, 6);
        queue.Tick(0.125);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void A_toast_queued_without_merging_gets_its_own_id_and_hold_and_nothing_merges_into_it()
    {
        var queue = new ToastQueue(Exact());
        int old = queue.Enqueue("help", ToastKind.Info, holdSeconds: 3, merge: false);
        queue.Tick(0.25);

        queue.Dismiss(old);
        int fresh = queue.Enqueue("help", ToastKind.Info, holdSeconds: 6, merge: false);
        int plain = queue.Enqueue("help", ToastKind.Info);

        Assert.Equal(3, new[] { old, fresh, plain }.Distinct().Count());
        Assert.All(queue.Visible, toast => Assert.Equal(1, toast.Count));
        queue.Tick(5.5);
        Assert.Equal(fresh, Assert.Single(queue.Visible).Id);
    }

    [Fact]
    public void Dismissing_an_unknown_id_changes_nothing()
    {
        var queue = new ToastQueue(Exact());
        queue.Enqueue("a", ToastKind.Info);
        queue.Tick(0.25);

        queue.Dismiss(999);
        queue.Dismiss(-1);

        Assert.Single(queue.Visible);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);
    }

    [Fact]
    public void With_no_fade_a_toast_is_opaque_at_once_and_a_dismissed_one_is_transparent_at_once()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1, fadeIn: 0, fadeOut: 0));
        int id = queue.Enqueue("a", ToastKind.Info);

        Assert.Equal(1.0, queue.Visible[0].Alpha);
        Assert.Equal(1.0, queue.Visible[0].Enter);

        queue.Tick(0.5);
        Assert.Equal(1.0, queue.Visible[0].Alpha);

        queue.Dismiss(id);
        Assert.Equal(0.0, queue.Visible[0].Alpha);

        queue.Tick(0.125);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void Short_display_time_above_display_time_clamps_to_display_time()
    {
        var options = new ToastOptions { FadeIn = 0.25, FadeOut = 0.5, DisplayTimeMs = 3000, ShortDisplayTimeMs = 5000, ThrottleTimeMs = 0 };
        var queue = new ToastQueue(options);
        queue.Enqueue("a", ToastKind.Info);

        queue.Tick(0.25);
        queue.Tick(2.75);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);

        queue.Tick(0.25);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);
        queue.Tick(0.25);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void An_explicit_hold_that_is_not_a_positive_finite_number_is_ignored(double hold)
    {
        var queue = new ToastQueue(Exact());
        queue.Enqueue("a", ToastKind.Info, holdSeconds: hold);

        queue.Tick(0.25);
        queue.Tick(1.5);

        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);

        queue.Tick(0.5);
        queue.Tick(0.25);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);
    }
}

public sealed class HudHiddenClipTests
{
    [Fact]
    public void Hit_marker_is_idle_until_started()
    {
        var marker = new HudHitMarker();
        Assert.Null(marker.Frame);
        marker.Tick(1);
        Assert.Null(marker.Frame);
    }

    [Fact]
    public void Hit_marker_plays_the_vanilla_frames_at_the_movie_rate_then_stops()
    {
        var marker = new HudHitMarker();
        marker.Start();
        Assert.Equal(HudHitMarker.FirstFrame, marker.Frame);
        marker.Tick(1.5 / HudHitMarker.FrameRate);
        Assert.Equal(HudHitMarker.FirstFrame + 1, marker.Frame);
        marker.Tick(15.0 / HudHitMarker.FrameRate);
        Assert.Equal(HudHitMarker.LastFrame, marker.Frame);
        marker.Tick(1);
        Assert.Null(marker.Frame);
    }

    [Fact]
    public void Hit_marker_restarts_from_the_first_frame()
    {
        var marker = new HudHitMarker();
        marker.Start();
        marker.Tick(0.3);
        marker.Start();
        Assert.Equal(HudHitMarker.FirstFrame, marker.Frame);
    }

    [Fact]
    public void Hit_marker_ignores_negative_time()
    {
        var marker = new HudHitMarker();
        marker.Start();
        marker.Tick(-5);
        marker.Tick(double.NaN);
        Assert.Equal(HudHitMarker.FirstFrame, marker.Frame);
    }

    [Fact]
    public void State_tick_advances_the_hit_marker()
    {
        var state = new HudState();
        state.Hit.Start();
        state.Tick(HudHitMarker.Seconds + 0.01);
        Assert.Null(state.Hit.Frame);
    }

    [Fact]
    public void Hit_marker_stays_when_aiming_hides_the_reticle()
    {
        var state = new HudState { Crosshair = CrosshairState.Hidden };
        state.Hit.Start();
        Assert.Contains(HudArt.HitIndicator, HudArt.Build(state).Show);
    }

    [Fact]
    public void Hit_marker_stays_through_a_scope_but_not_a_hidden_hud()
    {
        var state = new HudState();
        state.Instruments.SetGroupVisible(HudGroup.Centre, false);
        state.Hit.Start();
        Assert.Contains(HudArt.HitIndicator, HudArt.Build(state).Show);
        state.PushHidden();
        Assert.DoesNotContain(HudArt.HitIndicator, HudArt.Build(state).Show);
    }

    [Fact]
    public void Hit_templates_cover_every_played_frame_once()
    {
        var hits = HudArt.Templates().Where(t => t.Path == HudArt.HitIndicator).ToList();
        Assert.Equal(HudHitMarker.LastFrame - HudHitMarker.FirstFrame + 1, hits.Count);
        Assert.Equal(hits.Count, hits.Select(t => t.Name).Distinct().Count());
        for (var frame = HudHitMarker.FirstFrame; frame <= HudHitMarker.LastFrame; frame++)
            Assert.Contains(hits, t => t.Name == HudArt.HitTemplate + frame && t.Frame == frame);
    }

    [Fact]
    public void Hit_marker_sprite_follows_the_crosshair_and_only_while_playing()
    {
        var state = new HudState();
        Assert.DoesNotContain(HudArt.Build(state).Sprites, x => x.Parent == HudArt.HitIndicator);
        state.Hit.Start();
        Assert.Contains(HudArt.HitIndicator, HudArt.Build(state).Show);
        var sprite = Assert.Single(HudArt.Build(state).Sprites, x => x.Parent == HudArt.HitIndicator);
        Assert.Equal(HudArt.HitTemplate + HudHitMarker.FirstFrame, sprite.Template);
        Assert.Equal(1, sprite.Alpha);
        state.Hit.Scale = 0.35;
        Assert.Equal(0.35, HudArt.Build(state).Sprites.Single(x => x.Parent == HudArt.HitIndicator).Alpha);
        state.Settings.SetEnabled(HudElement.Crosshair, false);
        Assert.DoesNotContain(HudArt.Build(state).Sprites, x => x.Parent == HudArt.HitIndicator);
    }

    [Fact]
    public void Hit_marker_clip_is_no_longer_force_hidden()
    {
        var b = HudArt.Build(new HudState());
        Assert.DoesNotContain(HudArt.HitIndicator, b.Hide);
        Assert.DoesNotContain(HudArt.RadsMeter, b.Show);
    }

    [Fact]
    public void Rads_meter_shows_only_while_radiation_is_rising()
    {
        var state = new HudState();
        state.SetHealth(80, 100);
        Assert.Contains(HudArt.RadsMeter, HudArt.Build(state).Hide);
        state.Instruments.SetRadiationRate(2.4);
        var b = HudArt.Build(state);
        Assert.Contains(HudArt.RadsMeter, b.Show);
        Assert.DoesNotContain(HudArt.RadsMeter, b.Hide);
        Assert.Equal("+2", b.Text[HudArt.RadsMeter + "/RadsNumber_tf"]);
        state.Instruments.SetRadiationRate(0);
        Assert.Contains(HudArt.RadsMeter, HudArt.Build(state).Hide);
    }

    [Fact]
    public void Rads_number_never_reads_below_one_and_ignores_bad_rates()
    {
        var state = new HudState();
        state.Instruments.SetRadiationRate(0.2);
        Assert.Equal("+1", HudArt.Build(state).Text[HudArt.RadsMeter + "/RadsNumber_tf"]);
        state.Instruments.SetRadiationRate(double.NaN);
        Assert.Equal(0, state.Instruments.RadiationRate);
        state.Instruments.SetRadiationRate(-3);
        Assert.Equal(0, state.Instruments.RadiationRate);
    }

    [Fact]
    public void Rads_meter_follows_the_health_meter_visibility()
    {
        var state = new HudState();
        state.Instruments.SetRadiationRate(5);
        state.Settings.SetEnabled(HudElement.Health, false);
        Assert.Contains(HudArt.RadsMeter, HudArt.Build(state).Hide);
        state.Settings.SetEnabled(HudElement.Health, true);
        state.Instruments.SetGroupVisible(HudGroup.Vitals, false);
        Assert.Contains(HudArt.RadsMeter, HudArt.Build(state).Hide);
    }

    [Fact]
    public void Vitals_report_the_positive_rads_dose_rate()
    {
        var vitals = new PlayerVitals(100, 100, 90, 90);
        Assert.Equal(0, vitals.RadsRate);
        vitals.QueueRads(10, 5);
        Assert.Equal(2, vitals.RadsRate, 6);
        vitals.QueueRads(-30, 10);
        Assert.Equal(2, vitals.RadsRate, 6);
        vitals.Tick(5);
        Assert.Equal(0, vitals.RadsRate, 6);
    }
}

public class HudReadoutArtTests
{
    private static HudState Full()
    {
        var s = new HudState();
        s.SetActionPoints(60, 80);
        s.Instruments.SetEnemy("Raider", 0.5);
        s.Instruments.SetEnemyDetails(14, true, true);
        s.Instruments.Tick(1);
        s.Instruments.SetActionPointPreview(30, null);
        s.Instruments.SetCritical(0.7, 2);
        s.Instruments.SetEffectIcons(new[] { HudEffectIcon.Chems, HudEffectIcon.Thirst });
        s.Experience.Sync(5, 0.25);
        s.Experience.Gain(40);
        s.Experience.Sync(6, 0.1);
        s.Location.Announce("Concord");
        s.Location.Tick(0.6);
        s.Toasts = new ToastQueue();
        s.Toasts.Show("Quicksave complete");
        s.Toasts.Tick(0.5);
        s.PowerArmor.Apply(new PowerArmorState(null, 0.1));
        s.PowerArmor.Tick(1);
        return s;
    }

    [Fact]
    public void Experience_popup_follows_gains_and_level_ups()
    {
        var xp = new HudExperience();
        xp.Sync(3, 0.5);
        Assert.False(xp.Active);
        Assert.False(xp.LevelUp);
        xp.Gain(0);
        xp.Gain(-4);
        Assert.False(xp.Active);
        xp.Gain(25);
        Assert.True(xp.Active);
        Assert.Equal(25, xp.LastGain);
        Assert.Equal(1, xp.Alpha);
        xp.Sync(4, 0.1);
        Assert.True(xp.LevelUp);
        Assert.Equal(4, xp.Level);
        xp.Tick(HudExperience.PopupSeconds - HudExperience.FadeSeconds / 2);
        Assert.Equal(0.5, xp.Alpha, 6);
        xp.Tick(1);
        Assert.False(xp.Active);
        Assert.False(xp.LevelUp);
        xp.Sync(4, double.NaN);
        Assert.Equal(0.1, xp.Progress, 6);
        xp.Sync(2, 7);
        Assert.Equal(1, xp.Progress);
        Assert.False(xp.LevelUp);
    }

    [Fact]
    public void Loading_a_save_does_not_pop_a_level_up()
    {
        var xp = new HudExperience();
        xp.Sync(12, 0.3);
        Assert.False(xp.Active);
        Assert.False(xp.LevelUp);
    }

    [Fact]
    public void A_level_jump_without_a_gain_does_not_pop_a_level_up()
    {
        var xp = new HudExperience();
        xp.Sync(1, 0);
        xp.Sync(12, 0.3);
        Assert.Equal(12, xp.Level);
        Assert.False(xp.Active);
        Assert.False(xp.LevelUp);
        xp.Gain(10);
        xp.Sync(12, 0.4);
        Assert.False(xp.LevelUp);
        xp.Sync(13, 0.1);
        Assert.False(xp.LevelUp);
    }

    [Fact]
    public void A_later_gain_keeps_an_active_level_up_text()
    {
        var xp = new HudExperience();
        xp.Sync(1, 0);
        xp.Gain(100);
        xp.Sync(2, 0.1);
        Assert.True(xp.LevelUp);
        xp.Gain(5);
        Assert.True(xp.LevelUp);
        Assert.Equal(5, xp.LastGain);
        xp.Tick(HudExperience.PopupSeconds + 1);
        Assert.False(xp.LevelUp);
    }

    [Fact]
    public void Player_experience_reports_each_gain()
    {
        var xp = new PlayerExperience();
        var gains = new List<long>();
        xp.Gained += gains.Add;
        Assert.False(xp.Add(0));
        Assert.True(xp.Add(15));
        Assert.True(xp.Add(5));
        Assert.Equal(new long[] { 15, 5 }, gains);
    }

    [Fact]
    public void Location_announces_a_change_and_fades()
    {
        var l = new HudLocation();
        l.Set("Sanctuary");
        Assert.Equal("Sanctuary", l.Name);
        Assert.Equal(0, l.Alpha);
        l.Set("Concord");
        Assert.Equal(0, l.Alpha);
        l.Tick(0.01);
        l.Set("Diamond City");
        l.Tick(HudLocation.FadeSeconds / 2);
        Assert.InRange(l.Alpha, 0.01, 0.99);
        l.Tick(HudLocation.FadeSeconds);
        Assert.Equal(1, l.Alpha);
        l.Tick(4.0);
        Assert.InRange(l.Alpha, 0.01, 0.99);
        l.Tick(10);
        Assert.Equal(0, l.Alpha);
        l.Set("  ");
        Assert.Equal("", l.Name);
    }

    [Fact]
    public void Location_announces_again_after_the_name_was_lost()
    {
        var l = new HudLocation();
        l.Set("Sanctuary");
        l.Set(null);
        Assert.Equal("", l.Name);
        Assert.Equal(0, l.Alpha);
        l.Set("Concord");
        l.Tick(HudLocation.FadeSeconds);
        Assert.Equal(1, l.Alpha);
    }

    [Theory]
    [InlineData(10, 5, 5, true)]
    [InlineData(10, 5, 6, false)]
    [InlineData(3, 5, 5, false)]
    [InlineData(10, 5, null, false)]
    public void Skull_needs_a_readable_level_difference(int enemy, int player, int? difference, bool expected) =>
        Assert.Equal(expected, HudEnemyRules.ShowsSkull(enemy, player, difference));

    [Fact]
    public void Legendary_needs_the_legendary_keyword_on_the_npc()
    {
        var reader = new FakeRecordReader();
        reader.Add("000003:Fallout4.esm", "DFOB", LegendaryTemplates.KeywordDefaultObject).Scalars["DFOB\\Object"] = "000001:Fallout4.esm";
        reader.Add("000010:Fallout4.esm", "NPC_").Links["KWDA"] = ["000002:Fallout4.esm", "000001:Fallout4.esm"];
        reader.Add("000011:Fallout4.esm", "NPC_").Links["KWDA"] = ["000002:Fallout4.esm"];
        reader.Add("000012:Fallout4.esm", "NPC_").Scalars[NpcRecordRows.RacePath] = "000020:Fallout4.esm";
        reader.Add("000020:Fallout4.esm", "RACE").Links["KWDA"] = ["000001:Fallout4.esm"];
        Assert.True(LegendaryTemplates.IsLegendary(reader, "000010:Fallout4.esm", "ref"));
        Assert.False(LegendaryTemplates.IsLegendary(reader, "000011:Fallout4.esm", "ref"));
        Assert.True(LegendaryTemplates.IsLegendary(reader, "000012:Fallout4.esm", "ref"));
        Assert.True(LegendaryTemplates.IsLegendary(reader, "000011:Fallout4.esm", "ref", (_, _) => true));
        Assert.False(LegendaryTemplates.IsLegendary(new FakeRecordReader(), "000010:Fallout4.esm", "ref"));
    }

    private sealed class EnvSource(RadicleEnvironment environment) : IRecordSource
    {
        public RadicleEnvironment Environment => environment;

        public StringTables Strings => null!;
    }

    [Fact]
    public void Editor_id_lookups_answer_the_same_when_asked_again()
    {
        const string name = "EditorIds.esp";
        using var file = PluginFile.Create(name);
        file.SetNextFormId(0x800);
        file.CreateRecord("KYWD", "EncTypeLegendary");

        var directory = Directory.CreateTempSubdirectory("garden-editorid-");
        try
        {
            var path = Path.Combine(directory.FullName, name);
            file.Write(path);
            using var environment = RadicleEnvironment.Load(new[] { path });
            var reader = new RadicleRecordReader(new EnvSource(environment));
            for (var ask = 0; ask < 2; ask++)
            {
                Assert.Equal("000800:" + name, reader.FindEditorId("EncTypeLegendary", "KYWD"));
                Assert.Null(reader.FindEditorId("EncTypeLegendary", "NPC_"));
                Assert.Null(reader.FindEditorId("Missing", "KYWD"));
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Legendary_reads_the_keyword_link_through_radicle()
    {
        const string name = "LegendaryNpcs.esp";
        using var file = PluginFile.Create(name);
        file.SetNextFormId(0x800);
        file.CreateRecord("KYWD", "EncTypeLegendary");
        file.SetNextFormId(0x801);
        file.CreateRecord("KYWD", "EncTypeRaider");
        file.SetNextFormId(0x802);
        var defaultObject = file.CreateRecord("DFOB", LegendaryTemplates.KeywordDefaultObject);
        file.SetSubrecordBytes(defaultObject, "DATA", BitConverter.GetBytes(0x800u));
        file.SetNextFormId(0x810);
        var legendary = file.CreateRawRecord("NPC_", 131);
        file.SetSubrecordBytes(legendary, "KSIZ", BitConverter.GetBytes(2u));
        file.SetSubrecordBytes(legendary, "KWDA", BitConverter.GetBytes(0x801u).Concat(BitConverter.GetBytes(0x800u)).ToArray());
        file.SetNextFormId(0x811);
        var plain = file.CreateRawRecord("NPC_", 131);
        file.SetSubrecordBytes(plain, "KSIZ", BitConverter.GetBytes(1u));
        file.SetSubrecordBytes(plain, "KWDA", BitConverter.GetBytes(0x801u));
        file.SetNextFormId(0x812);
        file.CreateRawRecord("NPC_", 131);

        var directory = Directory.CreateTempSubdirectory("garden-legendary-");
        try
        {
            var path = Path.Combine(directory.FullName, name);
            file.Write(path);
            using var environment = RadicleEnvironment.Load(new[] { path });
            var reader = new RadicleRecordReader(new EnvSource(environment));
            Assert.True(LegendaryTemplates.IsLegendary(reader, "000810:" + name, "ref"));
            Assert.False(LegendaryTemplates.IsLegendary(reader, "000811:" + name, "ref"));
            Assert.False(LegendaryTemplates.IsLegendary(reader, "000812:" + name, "ref"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Effect_icons_keep_only_real_frames_up_to_the_cap()
    {
        var i = new HudInstruments();
        i.SetEffectIcons(new[] { HudEffectIcon.None, 0, -3, HudEffectIcon.Max + 1, HudEffectIcon.Chems });
        Assert.Equal(new[] { HudEffectIcon.Chems }, i.EffectIcons);
        i.SetEffectIcons(Enumerable.Repeat(HudEffectIcon.Hunger, 20).ToArray());
        Assert.Equal(HudInstruments.MaxEffects, i.EffectIcons.Count);
        i.SetEffectIcons(null);
        Assert.Empty(i.EffectIcons);
    }

    [Fact]
    public void Enemy_skull_clears_with_a_new_target()
    {
        var i = new HudInstruments();
        i.SetEnemy("Raider", 1);
        i.SetEnemyDetails(20, false, true);
        Assert.True(i.EnemySkull);
        i.SetEnemy("Ghoul", 1);
        Assert.False(i.EnemySkull);
    }

    [Fact]
    public void Idle_state_hides_every_new_widget_and_binds_nothing_extra()
    {
        var b = HudArt.Build(new HudState());
        foreach (var path in new[] { HudArt.Notifications, HudArt.Location, HudArt.Crit, HudArt.PowerArmorWarning, HudArt.ActionPoints + "/Optional_mc" })
            Assert.Contains(path, b.Hide);
        Assert.DoesNotContain(b.Sprites, x => x.Parent is HudArt.Messages or HudArt.Effects || x.Parent.StartsWith(HudArt.Crit));
        Assert.DoesNotContain(HudArt.Effects, b.Show);
    }

    [Fact]
    public void Experience_popup_binds_the_xp_meter()
    {
        var s = Full();
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Notifications, b.Show);
        Assert.DoesNotContain(HudArt.Notifications, b.Hide);
        Assert.Contains(HudArt.Experience, b.Show);
        Assert.Equal("40", b.Text[HudArt.Experience + "/NumberText"]);
        Assert.Equal(0.1, b.FillX[HudArt.Experience + "/LevelUPBar/MeterBarInternal_mc"], 6);
        Assert.Equal("LEVEL 6", b.Text[HudArt.Experience + "/LeveUpTextClip/textField"]);
        Assert.Contains(HudArt.Experience + "/LeveUpTextClip", b.Show);
        foreach (var other in new[] { "/QuestUpdates_mc", "/TutorialText_mc", "/PromptMessageHolder_mc", "/ObjectiveUpdates_mc", "/QuestVaultBoy_mc" })
            Assert.Contains(HudArt.Notifications + other, b.Hide);

        s.Experience.Sync(6, 0.2);
        s.Experience.Gain(5);
        b = HudArt.Build(s);
        Assert.Contains(HudArt.Experience + "/LeveUpTextClip", b.Show);
        Assert.Equal("LEVEL 6", b.Text[HudArt.Experience + "/LeveUpTextClip/textField"]);
        Assert.Equal("5", b.Text[HudArt.Experience + "/NumberText"]);
        s.Experience.Tick(10);
        b = HudArt.Build(s);
        Assert.DoesNotContain(HudArt.Experience + "/LeveUpTextClip/textField", b.Text.Keys);
        for (var i = 0; i < 100; i++)
            s.Toasts!.Tick(0.5);
        b = HudArt.Build(s);
        Assert.Contains(HudArt.Notifications, b.Hide);
    }

    [Fact]
    public void Toasts_become_labels_under_messages_and_follow_the_setting()
    {
        var s = Full();
        s.Experience.Tick(10);
        s.Toasts!.Show("Second toast");
        s.Toasts.Tick(1);
        var b = HudArt.Build(s);
        var rows = b.Sprites.Where(x => x.Parent == HudArt.Messages).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Quicksave complete", rows[0].Label!.Text);
        Assert.Equal(0, rows[0].Y);
        Assert.Equal(26.0, rows[1].Y);
        Assert.Contains(HudArt.Messages, b.Show);
        Assert.Contains(HudArt.Experience, b.Hide);

        s.Settings.SetEnabled(HudElement.Toasts, false);
        b = HudArt.Build(s);
        Assert.Contains(HudArt.Notifications, b.Hide);
        Assert.DoesNotContain(b.Sprites, x => x.Parent == HudArt.Messages);
    }

    [Fact]
    public void Quest_discovery_objective_and_tutorial_banners_route_to_their_vanilla_clips_with_fade_alpha()
    {
        var s = new HudState { Toasts = new ToastQueue(new ToastOptions { MaxVisible = 6, FadeIn = 0.2, FadeOut = 0.4, DisplayTimeMs = 2000, ShortDisplayTimeMs = 2000, ThrottleTimeMs = 0 }) };
        s.Toasts.Show("Started: Out of Time", ToastKind.Quest);
        s.Toasts.Show("Talk to Codsworth", ToastKind.Quest);
        s.Toasts.Enqueue("Press [Activate] to interact.", ToastKind.Info, merge: false);
        s.Toasts.Show("Stimpak added", ToastKind.Info);
        s.Toasts.Tick(0.1);
        var b = HudArt.Build(s);

        Assert.Contains(HudNotificationsArt.QuestUpdates, b.Show);
        Assert.Contains(HudNotificationsArt.QuestVaultBoy, b.Show);
        Assert.Equal("STARTED:", b.Text[HudNotificationsArt.QuestUpdates + "/UpdateType_tf"]);
        Assert.Equal("OUT OF TIME", b.Text[HudNotificationsArt.QuestUpdates + "/QuestName_tf"]);
        Assert.Equal(0.5, b.Alpha[HudNotificationsArt.QuestUpdates], 6);
        Assert.Equal(0.5, b.Alpha[HudNotificationsArt.QuestVaultBoy], 6);

        Assert.Contains(HudNotificationsArt.ObjectiveUpdates, b.Show);
        var obj = Assert.Single(b.Sprites, x => x.Parent == HudNotificationsArt.ObjectiveUpdates);
        Assert.Equal("Talk to Codsworth", obj.Label!.Text);
        Assert.Equal(0.5, obj.Alpha, 6);

        Assert.Contains(HudNotificationsArt.TutorialText, b.Show);
        Assert.Equal("Press [Activate] to interact.", b.Text[HudNotificationsArt.TutorialText + "/TutorialText_tf"]);
        Assert.Equal(0.5, b.Alpha[HudNotificationsArt.TutorialText], 6);

        var msg = Assert.Single(b.Sprites, x => x.Parent == HudArt.Messages);
        Assert.Equal("Stimpak added", msg.Label!.Text);

        s.Experience.Gain(25);
        Assert.Equal(new SwfPlace(1, 0, HudNotificationsArt.ObjectiveXpOffsetY), HudArt.Build(s).Place[HudNotificationsArt.ObjectiveUpdates]);

        s.Settings.TutorialHints = false;
        Assert.Contains(HudNotificationsArt.TutorialText, HudArt.Build(s).Hide);

        var disc = new HudState { Toasts = new ToastQueue() };
        disc.Toasts.Show("Discovered Sanctuary Hills", ToastKind.Discovery);
        disc.Toasts.Tick(0.5);
        var db = HudArt.Build(disc);
        Assert.Equal("DISCOVERED", db.Text[HudNotificationsArt.QuestUpdates + "/UpdateType_tf"]);
        Assert.Equal("SANCTUARY HILLS", db.Text[HudNotificationsArt.QuestUpdates + "/QuestName_tf"]);
        Assert.Contains(HudNotificationsArt.QuestVaultBoy, db.Hide);

        var edge = new HudState { Toasts = new ToastQueue(new ToastOptions { MaxVisible = 8 }) };
        edge.Toasts.Show("Started: First Quest", ToastKind.Quest);
        edge.Toasts.Show("Started: Second Quest", ToastKind.Quest);
        edge.Toasts.Show("Completed: Talk to Codsworth in Sanctuary Hills right away", ToastKind.Objective);
        edge.Toasts.Show("Failed: Defend the bridge", ToastKind.Objective);
        edge.Toasts.Enqueue("First tip", ToastKind.Info, merge: false);
        edge.Toasts.Enqueue("Second tip", ToastKind.Info, merge: false);
        edge.Toasts.Tick(0.5);
        var eb = HudArt.Build(edge);

        Assert.Equal("FIRST QUEST", eb.Text[HudNotificationsArt.QuestUpdates + "/QuestName_tf"]);
        var objs = eb.Sprites.Where(x => x.Parent == HudNotificationsArt.ObjectiveUpdates).ToList();
        Assert.Equal(2, objs.Count);
        Assert.Equal("Completed: Talk to Codsworth in Sanctuary Hills right away", objs[0].Label!.Text);
        Assert.Equal("Failed: Defend the bridge", objs[1].Label!.Text);
        var firstLines = HudNotificationsArt.ObjectiveLines(objs[0].Label!.Text);
        Assert.True(firstLines > 1);
        Assert.Equal(firstLines * HudNotificationsArt.ObjectivePitch, objs[1].Y, 6);

        var overflow = eb.Sprites.Where(x => x.Parent == HudArt.Messages).Select(x => x.Label!.Text).ToList();
        Assert.Contains("Started: Second Quest", overflow);
        Assert.Contains("Second tip", overflow);
    }

    [Fact]
    public void Action_point_preview_drives_the_optional_bar_and_dims_the_main_bar()
    {
        var s = Full();
        var b = HudArt.Build(s);
        var optional = HudArt.ActionPoints + "/Optional_mc";
        Assert.Contains(optional, b.Show);
        Assert.DoesNotContain(optional, b.Hide);
        Assert.Contains(HudArt.ActionPoints + "/ActionPointSegments_mc", b.Hide);
        Assert.Equal(new SwfFill(30 / 80.0, HudArt.ActionPointsBarWidth), b.FillRight[optional + "/MeterBarInternal_mc"]);
        Assert.Equal(new SwfFill(60 / 80.0, HudArt.ActionPointsBarWidth), b.FillRight[HudArt.ActionPoints + "/MeterBar_mc/MeterBarInternal_mc"]);
        Assert.Equal(0.45, b.Alpha[HudArt.ActionPoints + "/MeterBar_mc"]);

        s.Instruments.SetActionPointPreview(null, null);
        b = HudArt.Build(s);
        Assert.Contains(optional, b.Hide);
        Assert.DoesNotContain(HudArt.ActionPoints + "/MeterBar_mc", b.Alpha.Keys);
    }

    [Fact]
    public void Critical_meter_fills_flashes_and_counts_stars()
    {
        var s = Full();
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Crit, b.Show);
        Assert.Equal(0.7, b.FillX[HudArt.Crit + "/MeterBar_mc/MeterBarInternal_mc"], 6);
        Assert.Equal(s.Instruments.CriticalAlpha, b.Alpha[HudArt.Crit]);
        var stars = b.Sprites.Where(x => x.Parent == HudArt.Crit + "/CritMeterStars_mc").ToList();
        Assert.Equal(new[] { HudArt.CritFullTemplate, HudArt.CritFullTemplate, HudArt.CritEmptyTemplate }, stars.Select(x => x.Template));
        Assert.Equal(new[] { 0.0, 22.0, 44.0 }, stars.Select(x => x.X));

        s.Instruments.SetGroupVisible(HudGroup.Centre, false);
        b = HudArt.Build(s);
        Assert.Contains(HudArt.Crit, b.Hide);
        Assert.DoesNotContain(b.Sprites, x => x.Parent.StartsWith(HudArt.Crit));

        s.Instruments.SetGroupVisible(HudGroup.Centre, true);
        s.Instruments.ClearCritical();
        Assert.Contains(HudArt.Crit, HudArt.Build(s).Hide);
    }

    [Fact]
    public void Enemy_skull_shows_with_the_enemy_only()
    {
        var s = Full();
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Enemy + "/SkullIcon_mc", b.Show);
        s.Instruments.SetEnemyDetails(14, true, false);
        Assert.Contains(HudArt.Enemy + "/SkullIcon_mc", HudArt.Build(s).Hide);
        s.Instruments.ClearEnemy();
        s.Instruments.Tick(5);
        Assert.Contains(HudArt.Enemy, HudArt.Build(s).Hide);
    }

    [Fact]
    public void Location_text_binds_with_fade_and_group_visibility()
    {
        var s = Full();
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Location, b.Show);
        Assert.Equal("Concord", b.Text[HudArt.Location + "/RegionText"]);
        Assert.Equal(1, b.Alpha[HudArt.Location]);
        s.Instruments.SetGroupVisible(HudGroup.Vitals, false);
        Assert.Contains(HudArt.Location, HudArt.Build(s).Hide);
        s.Instruments.SetGroupVisible(HudGroup.Vitals, true);
        s.Location.Tick(10);
        Assert.Contains(HudArt.Location, HudArt.Build(s).Hide);
    }

    [Fact]
    public void Effect_icons_stack_below_the_widget_and_shift_in_power_armour()
    {
        var s = Full();
        var b = HudArt.Build(s);
        var icons = b.Sprites.Where(x => x.Parent == HudArt.Effects).ToList();
        Assert.Equal(new[] { HudArt.EffectTemplate + HudEffectIcon.Chems, HudArt.EffectTemplate + HudEffectIcon.Thirst }, icons.Select(x => x.Template));
        Assert.All(icons, x => Assert.Equal(0.6, x.Scale));
        Assert.Equal(25.66, icons[1].Y - icons[0].Y, 6);
        Assert.Equal(61.52, icons[0].X, 6);
        Assert.Equal(26.52, icons[0].Y, 6);
        Assert.Contains(HudArt.Effects, b.Show);

        s.Instruments.SetGroupVisible(HudGroup.Effects, false);
        Assert.DoesNotContain(HudArt.Build(s).Sprites, x => x.Parent == HudArt.Effects);
    }

    [Fact]
    public void Power_armour_warning_text_binds_with_the_model_alpha()
    {
        var s = Full();
        var b = HudArt.Build(s);
        var tf = HudArt.PowerArmorWarning + "/WarningTextHolder_mc/PowerArmorLowBatteryWarning_tf";
        Assert.Contains(HudArt.PowerArmorWarning, b.Show);
        Assert.Equal("Power low", b.Text[tf]);
        Assert.Equal(s.PowerArmor.WarningAlpha, b.Alpha[HudArt.PowerArmorWarning]);
        s.Instruments.SetGroupVisible(HudGroup.PowerArmor, false);
        Assert.Contains(HudArt.PowerArmorWarning, HudArt.Build(s).Hide);
        s.Instruments.SetGroupVisible(HudGroup.PowerArmor, true);
        s.PowerArmor.Apply(null);
        Assert.Contains(HudArt.PowerArmorWarning, HudArt.Build(s).Hide);
    }

    [Fact]
    public void Power_armour_hud_switches_to_amber_tint_and_drives_dials_headlamp_and_six_limb_parts()
    {
        var s = new HudState();
        var custom = HudColor.FromBytes(40, 200, 120);
        s.Settings.Tint = custom;
        Assert.Equal(custom, PowerArmorHudArt.ActiveTint(s));

        var parts = new[]
        {
            new PowerArmorPart(PowerArmorPartId.Head, 1.0),
            new PowerArmorPart(PowerArmorPartId.Torso, 0.8),
            new PowerArmorPart(PowerArmorPartId.LeftArm, 0.15),
            new PowerArmorPart(PowerArmorPartId.RightArm, 0.0, IsBroken: true),
            new PowerArmorPart(PowerArmorPartId.LeftLeg, 0.5),
        };
        s.PowerArmor.Apply(new PowerArmorState(parts, 0.15, CoreLowThreshold: 0.2)
        {
            HealthFraction = 0.5,
            ActionPointsFraction = 1.0,
            RadiationFraction = 0.25,
            CoreCount = 4,
            HeadlampOn = true,
        });
        s.PowerArmor.Tick(1);

        Assert.Equal(HudColor.PowerArmorAmber, PowerArmorHudArt.ActiveTint(s));
        var b = HudArt.Build(s);
        var hpNeedle = Assert.Single(b.Sprites, x => x.Parent == PowerArmorHudArt.HealthDialParent && x.Bar is not null);
        var apNeedle = Assert.Single(b.Sprites, x => x.Parent == PowerArmorHudArt.ActionPointsDialParent && x.Bar is not null);
        var radNeedle = Assert.Single(b.Sprites, x => x.Parent == PowerArmorHudArt.RadiationDialParent && x.Bar is not null);
        var coreNeedle = Assert.Single(b.Sprites, x => x.Parent == PowerArmorHudArt.CoreDialParent && x.Bar is not null);
        Assert.Equal(-Math.PI / 2, hpNeedle.Rotation, 6);
        Assert.Equal(PowerArmorHudArt.DialRadians(1.0), apNeedle.Rotation, 6);
        Assert.Equal(PowerArmorHudArt.DialRadians(0.25), radNeedle.Rotation, 6);
        Assert.Equal(PowerArmorHudArt.DialRadians(0.15), coreNeedle.Rotation, 6);
        Assert.Contains(PowerArmorHudArt.RadiationDialParent, b.Show);
        Assert.DoesNotContain(PowerArmorHudArt.RadiationDialParent, b.Hide);
        Assert.Equal("", b.Text[PowerArmorHudArt.RadiationDialParent + "/RadsNumber_tf"]);
        Assert.Equal("4", b.Text[PowerArmorHudArt.CoreCountField]);
        Assert.Contains(PowerArmorHudArt.HeadlampWidget, b.Show);
        Assert.DoesNotContain(PowerArmorHudArt.HeadlampWidget, b.Hide);
        Assert.Contains(HudArt.PowerArmorWarning, b.Show);
        Assert.Equal(1.0, b.Alpha[PowerArmorHudArt.PartPath(PowerArmorPartId.Head)], 6);
        Assert.Equal(PowerArmorHudArt.LowConditionAlpha, b.Alpha[PowerArmorHudArt.PartPath(PowerArmorPartId.LeftArm)], 6);
        Assert.Equal(PowerArmorHudArt.BrokenPartAlpha, b.Alpha[PowerArmorHudArt.PartPath(PowerArmorPartId.RightArm)], 6);
        Assert.Contains(PowerArmorHudArt.PartPath(PowerArmorPartId.RightLeg), b.Hide);

        s.PowerArmor.Apply(null);
        Assert.Equal(custom, PowerArmorHudArt.ActiveTint(s));
        var exited = HudArt.Build(s);
        Assert.Contains(PowerArmorHudArt.HeadlampWidget, exited.Hide);
        Assert.Contains(HudArt.PowerArmorCoreDial, exited.Hide);
        Assert.Contains(PowerArmorHudArt.PartPath(PowerArmorPartId.Head), exited.Hide);
    }

    [Fact]
    public void Power_armour_session_caches_fusion_core_count_and_supplies_live_headlamp_state()
    {
        var items = new OpenCommonwealth.Services.Ui.Trade.PlayerItems();
        items.Add("CORE_A", 3);
        items.Add("JUNK_B", 2);
        var checks = 0;
        var headlamp = false;
        var session = new PowerArmorSession(_ => true, id => { checks++; return id == "CORE_A"; }, items)
        {
            HeadlampOn = () => headlamp,
        };
        var frame = session.Frame("frame_1");
        Assert.Equal(PowerArmorRefusal.None, session.Enter(frame));

        var first = Assert.IsType<PowerArmorState>(session.Current);
        Assert.Equal(3, first.CoreCount);
        Assert.False(first.HeadlampOn);
        Assert.Equal(2, checks);

        var second = Assert.IsType<PowerArmorState>(session.Current);
        Assert.Equal(3, second.CoreCount);
        Assert.Equal(2, checks);

        headlamp = true;
        items.Add("CORE_A", 2);
        var third = Assert.IsType<PowerArmorState>(session.Current);
        Assert.Equal(5, third.CoreCount);
        Assert.True(third.HeadlampOn);
        Assert.Equal(2, checks);

        items.Remove("CORE_A", 1);
        var fourth = Assert.IsType<PowerArmorState>(session.Current);
        Assert.Equal(4, fourth.CoreCount);
    }

    [Fact]
    public void Followers_honour_the_toggle_of_the_element_they_follow()
    {
        var s = Full();
        s.Settings.SetEnabled(HudElement.Compass, false);
        Assert.Contains(HudArt.Crit, HudArt.Build(s).Hide);
        s.Settings.SetEnabled(HudElement.Compass, true);
        s.Settings.SetEnabled(HudElement.ActionPoints, false);
        var b = HudArt.Build(s);
        Assert.DoesNotContain(b.Sprites, x => x.Parent == HudArt.Effects);
        Assert.DoesNotContain(HudArt.Effects, b.Show);
        s.Settings.SetEnabled(HudElement.ActionPoints, true);
    }

    [Fact]
    public void Power_armour_warning_survives_the_ammo_readout_being_off()
    {
        var s = Full();
        s.Settings.SetEnabled(HudElement.Ammo, false);
        s.Settings.Scale = 1.5;
        var b = HudArt.Build(s, 2560, 1080, null);
        Assert.Contains(HudArt.PowerArmorWarning, b.Show);
        Assert.DoesNotContain(HudArt.PowerArmorWarning, b.Hide);
        Assert.Equal("Power low", b.Text[HudArt.PowerArmorWarning + "/WarningTextHolder_mc/PowerArmorLowBatteryWarning_tf"]);
        Assert.Contains(HudArt.PowerArmorWarning, b.Place.Keys);
        Assert.Contains(HudArt.Ammo, b.Hide);
    }

    [Theory]
    [InlineData("Quicksave complete", 1)]
    [InlineData("", 1)]
    [InlineData("a\nb", 2)]
    [InlineData("a\n\nb", 3)]
    [InlineData("a\n", 2)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", 2)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb cccccccccccccccccccccccccccccc", 3)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 4)]
    public void Toast_line_count_wraps_by_word_at_the_label_width(string text, int lines) => Assert.Equal(lines, HudArt.ToastLines(text));

    [Fact]
    public void A_wrapped_toast_pushes_the_next_toast_down_by_its_line_count()
    {
        var s = new HudState { Toasts = new ToastQueue() };
        s.Toasts.Show("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb cccccccccccccccccccccccccccccc");
        s.Toasts.Show("Short");
        s.Toasts.Tick(1);
        var rows = HudArt.Build(s).Sprites.Where(x => x.Parent == HudArt.Messages).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(0.0, rows[0].Y);
        Assert.Equal(80.0, rows[0].Label!.Height);
        Assert.True(rows[0].Label!.Wrap);
        Assert.Equal(78.0, rows[1].Y);
        Assert.Equal(28.0, rows[1].Label!.Height);
    }

    [Fact]
    public void Power_armour_warning_shows_without_a_weapon()
    {
        var s = Full();
        Assert.False(s.Ammo.HasWeapon);
        Assert.Contains(HudArt.PowerArmorWarning, HudArt.Build(s).Show);
    }

    [Fact]
    public void Hidden_hud_hides_the_groups_that_hold_the_new_widgets()
    {
        var s = Full();
        s.Hidden = true;
        var b = HudArt.Build(s);
        foreach (var group in new[] { "LeftMeters_mc", "RightMeters_mc", "BottomCenterGroup_mc", HudArt.Notifications })
            Assert.Contains(group, b.Hide);
        Assert.Empty(b.Sprites);
    }

    private static void AssertPlace(double scale, double tx, double ty, SwfPlace actual)
    {
        Assert.Equal(scale, actual.Scale, 6);
        Assert.Equal(tx, actual.Tx, 6);
        Assert.Equal(ty, actual.Ty, 6);
    }

    [Fact]
    public void Followers_reuse_the_placement_of_their_group_and_the_toast_slot_is_identity_by_default()
    {
        Assert.True(HudStagePlacement.Compute(HudElement.Toasts, new HudSettings(), 1280, 720).IsIdentity);
        var s = Full();
        s.Settings.Scale = 1.5;
        s.Settings.SafeMargin = 20;
        var b = HudArt.Build(s, 2560, 1080, null);
        AssertPlace(1.5, -10.5, -360.5, b.Place[HudArt.Location]);
        AssertPlace(1.5, -320.0 / 3, -362, b.Place[HudArt.Crit]);
        AssertPlace(1.5, -610.0 / 3, -360.5, b.Place[HudArt.Effects]);
        AssertPlace(1.5, -608.5 / 3, -342.1, b.Place[HudArt.PowerArmorWarning]);
        AssertPlace(1.5, -10.5, 2, b.Place[HudArt.Notifications]);
    }

    [Fact]
    public void Signature_changes_with_every_new_binding()
    {
        var s = Full();
        var before = HudArt.Build(s).Signature();
        s.Instruments.SetActionPointPreview(10, null);
        var after = HudArt.Build(s).Signature();
        Assert.NotEqual(before, after);
        s.Instruments.SetEffectIcons(new[] { HudEffectIcon.Disease });
        Assert.NotEqual(after, HudArt.Build(s).Signature());
        Assert.Equal(HudArt.Build(s).Signature(), HudArt.Build(s).Signature());
        Assert.NotEqual(new SwfBindings { Sprites = { new SwfSprite("a", "p", 0, 0, 1) } }.Signature(), new SwfBindings { Sprites = { new SwfSprite("a", "p", 0, 0, 1, null, null, 1.25) } }.Signature());
    }

    [Fact]
    public void New_templates_are_unique_and_named()
    {
        var names = HudArt.Templates().Select(t => t.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Contains(HudArt.CritFullTemplate, names);
        foreach (var frame in HudEffectIcon.Used)
            Assert.Contains(HudArt.EffectTemplate + frame, names);
    }
}

public class HudVanillaArtTests
{
    private const string Ini = "[General]\niHUDColorR=1\n[Interface]\nbShowCompass=1\niHUDColorR=200\niHUDColorG=100\niHUDColorB=50\n[Pipboy]\niHUDColorB=9\n";

    [Fact]
    public void Prefs_read_the_interface_section_only()
    {
        var c = HudPrefs.Parse(Ini);
        Assert.Equal(200 / 255.0, c.R, 6);
        Assert.Equal(100 / 255.0, c.G, 6);
        Assert.Equal(50 / 255.0, c.B, 6);
    }

    [Fact]
    public void Prefs_fall_back_per_component_and_for_empty_input()
    {
        Assert.Equal(HudColor.Default, HudPrefs.Parse(null));
        Assert.Equal(HudColor.Default, HudPrefs.Parse(""));
        Assert.Equal(HudColor.Default, HudPrefs.Parse("[Interface]\nbShowCompass=1\n"));
        var partial = HudPrefs.Parse("[interface]\r\nIHUDCOLORG = 128 \r\niHUDColorB=abc\r\n");
        Assert.Equal(HudColor.Default.R, partial.R);
        Assert.Equal(128 / 255.0, partial.G, 6);
        Assert.Equal(HudColor.Default.B, partial.B);
    }

    [Theory]
    [InlineData(0, HudColor.Min)]
    [InlineData(-40, HudColor.Min)]
    [InlineData(255, 1.0)]
    [InlineData(999, 1.0)]
    public void Prefs_clamp_to_the_game_range(int value, double expected)
    {
        var c = HudPrefs.Parse($"[Interface]\niHUDColorR={value}\niHUDColorG={value}\niHUDColorB={value}\n");
        Assert.Equal(expected, c.R, 9);
        Assert.Equal(expected, c.G, 9);
        Assert.Equal(expected, c.B, 9);
    }

    [Fact]
    public void Load_returns_the_default_for_a_missing_file_and_reads_a_real_one()
    {
        Assert.Equal(HudColor.Default, HudPrefs.Load(Path.Combine(Path.GetTempPath(), "ge-missing-" + Guid.NewGuid().ToString("N") + ".ini")));
        var path = Path.Combine(Path.GetTempPath(), "ge-prefs-" + Guid.NewGuid().ToString("N") + ".ini");
        File.WriteAllText(path, Ini);
        try
        {
            Assert.Equal(200 / 255.0, HudPrefs.Load(path).R, 6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Settings_tint_clamps_bumps_the_version_and_resets()
    {
        var settings = new HudSettings();
        Assert.Equal(HudColor.Default, settings.Tint);
        var version = settings.Version;
        settings.Tint = new HudColor(2, -1, 0.5);
        Assert.Equal(new HudColor(1, HudColor.Min, 0.5), settings.Tint);
        Assert.Equal(version + 1, settings.Version);
        settings.Tint = new HudColor(2, -1, 0.5);
        Assert.Equal(version + 1, settings.Version);
        settings.Tint = new HudColor(double.NaN, 0.5, 0.5);
        Assert.Equal(new HudColor(1, HudColor.Min, 0.5), settings.Tint);
        settings.ResetAll();
        Assert.Equal(HudColor.Default, settings.Tint);
    }

    [Fact]
    public void Placement_is_the_identity_at_the_stage_size_and_defaults()
    {
        foreach (var element in HudStagePlacement.Elements.Keys)
            Assert.True(HudStagePlacement.Compute(element, new HudSettings(), 1280, 720).IsIdentity, element.ToString());
    }

    [Fact]
    public void Placement_follows_user_scale_and_safe_margin()
    {
        var settings = new HudSettings { Scale = 2 };
        var health = HudStagePlacement.Compute(HudElement.Health, settings, 1280, 720);
        Assert.Equal(2, health.Scale, 6);
        Assert.Equal(-61, health.Tx, 6);
        Assert.Equal(-681, health.Ty, 6);

        var margin = HudStagePlacement.Compute(HudElement.Health, new HudSettings { SafeMargin = 20 }, 1280, 720);
        Assert.Equal(1, margin.Scale, 6);
        Assert.Equal(20, margin.Tx, 6);
        Assert.Equal(-20, margin.Ty, 6);
        var ap = HudStagePlacement.Compute(HudElement.ActionPoints, new HudSettings { SafeMargin = 20 }, 1280, 720);
        Assert.Equal(-20, ap.Tx, 6);
    }

    [Fact]
    public void Placement_keeps_the_centre_on_a_wide_screen_and_uses_the_stage_fit()
    {
        double fit = 1080 / 720.0;
        var compass = HudStagePlacement.Compute(HudElement.Compass, new HudSettings(), 2560, 1080);
        Assert.Equal(1, compass.Scale, 6);
        Assert.Equal(2560 / 2 / fit - 640, compass.Tx, 6);
        var health = HudStagePlacement.Compute(HudElement.Health, new HudSettings(), 2560, 1080);
        Assert.Equal(0, health.Tx, 6);
        var ap = HudStagePlacement.Compute(HudElement.ActionPoints, new HudSettings(), 2560, 1080);
        Assert.Equal(2560 / fit - 1280, ap.Tx, 6);
        var rollover = HudStagePlacement.Compute(HudElement.Interaction, new HudSettings(), 2560, 1080);
        Assert.Equal(2560 / 2 / fit - 640, rollover.Tx, 6);
        var qm = new QuickContainerModel();
        qm.Set("Crate", ["Ammo"], 0);
        var qb = HudArt.Build(new HudState { QuickContainer = qm }, 2560, 1080, null);
        Assert.Equal(2560 / 2 / fit - 640, qb.Place[QuickContainerArt.Widget].Tx, 6);
    }

    [Fact]
    public void Compass_ticks_become_direction_sprites_scaled_to_the_bar()
    {
        var s = new HudState();
        s.SetHeading(0);
        var b = HudArt.Build(s);
        var north = Assert.Single(b.Sprites, x => x.Label?.Text == "N");
        Assert.Equal(0, north.X, 6);
        Assert.Equal(HudCompassArt.Parent, north.Parent);
        Assert.Equal(HudCompassArt.DirectionTemplate, north.Template);
        Assert.All(b.Sprites, x => Assert.InRange(x.X, -HudCompassArt.HalfWidth, HudCompassArt.HalfWidth));
        s.SetHeading(90);
        var shifted = HudArt.Build(s).Sprites.Single(x => x.Label?.Text == "E");
        Assert.Equal(0, shifted.X, 6);
    }

    [Fact]
    public void Compass_markers_use_their_kind_template_and_edge_position()
    {
        var s = new HudState();
        s.SetHeading(0);
        s.SetMarkers(new[] { new CompassMarker("q", 45, CompassMarkerKind.Objective), new CompassMarker("h", 350, CompassMarkerKind.Hostile) });
        var sprites = HudArt.Build(s).Sprites;
        var quest = sprites.Single(x => x.Template == HudCompassArt.MarkerTemplate(CompassMarkerKind.Objective));
        Assert.Equal(45.0 / 90 * HudCompassArt.HalfWidth, quest.X, 6);
        var hostile = sprites.Single(x => x.Template == HudCompassArt.MarkerTemplate(CompassMarkerKind.Hostile));
        Assert.Equal(-10.0 / 90 * HudCompassArt.HalfWidth, hostile.X, 6);
        Assert.Equal(HudCompassArt.PixelOffset(7), HudCompassArt.HalfWidth);
    }

    [Fact]
    public void Compass_is_absent_when_hidden_by_settings()
    {
        var s = new HudState();
        s.Settings.SetEnabled(HudElement.Compass, false);
        var b = HudArt.Build(s);
        Assert.Empty(b.Sprites);
        Assert.Contains(HudStagePlacement.Elements[HudElement.Compass].Path, b.Hide);
    }

    [Fact]
    public void Crosshair_states_pick_the_vanilla_pieces()
    {
        var ticks = HudArt.CrosshairBase + "/CrosshairTicks_mc";
        var s = new HudState { Crosshair = CrosshairState.Default };
        var b = HudArt.Build(s);
        Assert.Contains(ticks, b.Show);
        Assert.Contains(ticks + "/Left", b.Show);
        Assert.Contains(HudArt.CrosshairBase + "/CrosshairClips_mc", b.Hide);
        Assert.DoesNotContain(b.Sprites, x => x.Template == HudArt.ActivateTemplate);

        s.Crosshair = CrosshairState.Interactable;
        b = HudArt.Build(s);
        Assert.Contains(ticks, b.Hide);
        Assert.Contains(b.Sprites, x => x.Template == HudArt.ActivateTemplate);

        s.Crosshair = CrosshairState.Sneaking;
        Assert.Contains(HudArt.Build(s).Sprites, x => x.Template == HudArt.DotTemplate);

        s.Crosshair = CrosshairState.Hidden;
        b = HudArt.Build(s);
        Assert.Contains(HudStagePlacement.Elements[HudElement.Crosshair].Path, b.Hide);
        Assert.DoesNotContain(b.Sprites, x => x.Parent == HudArt.CrosshairBase);
    }

    [Fact]
    public void Interaction_prompt_feeds_the_rollover_widget()
    {
        var s = new HudState();
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Rollover, b.Hide);
        s.SetInteraction("Open", "Metal Footlocker", "E");
        b = HudArt.Build(s);
        Assert.DoesNotContain(HudArt.Rollover, b.Hide);
        Assert.Equal("Metal Footlocker", b.Text[HudArt.Rollover + "/RolloverName_tf"]);
        Assert.Contains(b.HintBars, x => x.Path == HudArt.Rollover + "/ButtonHintBar_mc" && x.Hints.Any(h => h.Key == "E)" && h.Text == "OPEN"));
        Assert.Contains(HudArt.Rollover + "/ButtonHintBar_mc/ButtonBracket_Left_mc", b.Hide);
        Assert.Contains(HudArt.Rollover + "/ButtonHintBar_mc/ButtonBracket_Right_mc", b.Hide);
        s.SetInteraction("Sleep", "", "");
        b = HudArt.Build(s);
        Assert.Equal("Sleep", b.Text[HudArt.Rollover + "/RolloverName_tf"]);
        Assert.DoesNotContain(b.Sprites, x => x.Parent == HudArt.Rollover);
    }

    [Fact]
    public void Interaction_prompt_is_not_drawn_while_a_menu_is_open()
    {
        var s = new HudState();
        s.SetInteraction("Trade", "Charlie", "E");
        s.MenuOpen = true;
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Rollover, b.Hide);
        Assert.DoesNotContain(b.Sprites, x => x.Parent == HudArt.Rollover);
        s.MenuOpen = false;
        Assert.DoesNotContain(HudArt.Rollover, HudArt.Build(s).Hide);
    }

    [Fact]
    public void Enemy_sneak_radiation_and_secondary_count_are_fed()
    {
        var s = new HudState();
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Enemy, b.Hide);
        Assert.Contains(HudArt.Stealth, b.Hide);
        Assert.Contains(HudArt.Explosive, b.Hide);
        Assert.Contains(HudArt.Health + "/RadsBar_mc", b.Hide);

        s.Instruments.SetEnemy("Raider", 0.4);
        s.Instruments.Tick(1);
        s.Instruments.SetSneak("Hidden", 20, true);
        s.Instruments.SetRadiation(0.25);
        s.Instruments.SetSecondaryCount(3);
        b = HudArt.Build(s);
        Assert.Contains(HudArt.Enemy, b.Show);
        Assert.Equal("RAIDER", b.Text[HudArt.Enemy + "/DisplayText_tf"]);
        Assert.Equal(0.4, b.FillX[HudArt.Enemy + "/MeterBar_mc/MeterBarInternal_mc"], 6);
        Assert.Contains(HudArt.Enemy + "/LegendaryIcon_mc", b.Hide);
        Assert.Equal("HIDDEN", b.Text[HudArt.Stealth + "/StealthTextInstance"]);
        Assert.True(b.Place[HudArt.Stealth + "/BracketRightInstance"].Tx > 0);
        Assert.Equal(-b.Place[HudArt.Stealth + "/BracketRightInstance"].Tx, b.Place[HudArt.Stealth + "/BracketLeftInstance"].Tx, 6);
        Assert.Equal(new SwfFill(0.25, HudArt.RadsBarWidth), b.FillRight[HudArt.Health + "/RadsBar_mc/MeterBarInternal_mc"]);
        Assert.Equal("03", b.Text[HudArt.Explosive + "/AvailableCount_tf"]);
    }

    [Fact]
    public void Semantic_warning_colors_tint_rads_hostile_pips_and_danger_stealth_red()
    {
        var s = new HudState();
        s.Instruments.SetRadiation(0.3);
        s.Instruments.SetSneak("Danger", 100, true);
        s.SetMarkers([
            new CompassMarker("h", 10, CompassMarkerKind.Hostile),
            new CompassMarker("q", -10, CompassMarkerKind.Objective),
        ]);
        var b = HudArt.Build(s);
        var red = HudArt.WarningRed(s);
        Assert.Equal(red, b.SpeechTint[HudArt.RadsBar]);
        Assert.Equal(red, b.SpeechTint[HudArt.StealthText]);
        Assert.Equal(HudArt.HostileRed(s), b.Sprites.Single(x => x.Template == HudCompassArt.MarkerTemplate(CompassMarkerKind.Hostile)).Rgb);
        Assert.Null(b.Sprites.Single(x => x.Template == HudCompassArt.MarkerTemplate(CompassMarkerKind.Objective)).Rgb);

        s.Instruments.SetSneak("Caution", 50, true);
        var caution = HudArt.Build(s);
        Assert.False(caution.SpeechTint.ContainsKey(HudArt.StealthText));

        s.Instruments.SetSneak("Hidden", 0, true);
        s.Instruments.SetRadiation(0);
        var clear = HudArt.Build(s);
        Assert.False(clear.SpeechTint.ContainsKey(HudArt.RadsBar));
        Assert.False(clear.SpeechTint.ContainsKey(HudArt.StealthText));
    }

    [Fact]
    public void Hidden_hud_hides_every_group_and_group_toggles_hide_elements()
    {
        var s = new HudState();
        s.PushHidden();
        var b = HudArt.Build(s);
        Assert.Contains("LeftMeters_mc", b.Hide);
        Assert.Contains("CenterGroup_mc", b.Hide);
        Assert.Empty(b.Sprites);

        var t = new HudState();
        t.Instruments.SetGroupVisible(HudGroup.Vitals, false);
        Assert.Contains(HudArt.Health, HudArt.Build(t).Hide);
    }

    [Fact]
    public void Action_points_dim_and_meters_follow_the_state()
    {
        var s = new HudState();
        s.SetActionPoints(20, 80);
        var b = HudArt.Build(s);
        Assert.Equal(new SwfFill(0.25, HudArt.ActionPointsBarWidth), b.FillRight[HudArt.ActionPoints + "/MeterBar_mc/MeterBarInternal_mc"]);
        Assert.Equal(s.ActionPointsAlpha, b.Alpha[HudArt.ActionPoints], 6);
    }

    [Fact]
    public void User_scale_and_margin_reach_the_bindings_as_places()
    {
        var s = new HudState();
        s.SetAmmo(5, 50);
        s.Instruments.SetSecondaryCount(2);
        Assert.Empty(HudArt.Build(s).Place);
        s.Settings.Scale = 1.5;
        var b = HudArt.Build(s, 1280, 720, null);
        Assert.Equal(1.5, b.Place[HudArt.Health].Scale, 6);
        Assert.Equal(b.Place[HudArt.Ammo], b.Place[HudArt.Explosive]);
    }

    [Fact]
    public void Signature_changes_with_content_and_not_with_insertion_order()
    {
        var a = new SwfBindings();
        a.Hide.Add("a");
        a.Hide.Add("b");
        var b = new SwfBindings();
        b.Hide.Add("b");
        b.Hide.Add("a");
        Assert.Equal(a.Signature(), b.Signature());
        b.Text["x"] = "1";
        Assert.NotEqual(a.Signature(), b.Signature());
        var c = new SwfBindings();
        c.Sprites.Add(new SwfSprite("t", "p", 1, 2, 1));
        var d = new SwfBindings();
        d.Sprites.Add(new SwfSprite("t", "p", 1, 3, 1));
        Assert.NotEqual(c.Signature(), d.Signature());
    }

    private static SwfBindings FingerprintPage(string text, double spriteY)
    {
        var b = new SwfBindings();
        b.Hide.Add("Page_mc/Icon_mc");
        b.Text["Page_mc/Name_tf"] = text;
        b.Lists["Page_mc/List"] = [new SwfListRow("10mm Pistol", true), new SwfListRow("Stimpak x3", false)];
        b.Sprites.Add(new SwfSprite("t", "Page_mc/Holder", 4, spriteY, 1, new SwfSpriteText("Label", 0, 0, 100, 20, 18, false)));
        return b;
    }

    [Fact]
    public void Sized_fingerprint_is_stable_for_equal_content_and_changes_with_content_or_size()
    {
        var a = FingerprintPage("Name", 2);
        Assert.Equal(a.ContentFingerprint(1152, 648), FingerprintPage("Name", 2).ContentFingerprint(1152, 648));
        Assert.NotEqual(a.ContentFingerprint(1152, 648), a.ContentFingerprint(1280, 648));
        Assert.NotEqual(a.ContentFingerprint(1152, 648), a.ContentFingerprint(1152, 720));
        Assert.NotEqual(a.ContentFingerprint(1152, 648), FingerprintPage("Other", 2).ContentFingerprint(1152, 648));
        Assert.NotEqual(a.ContentFingerprint(1152, 648), FingerprintPage("Name", 3).ContentFingerprint(1152, 648));
    }

    [Fact]
    public void Sized_fingerprint_does_not_allocate_per_call()
    {
        var page = FingerprintPage("Name", 2);
        ulong sink = 0;
        for (int i = 0; i < 200; i++) sink ^= page.ContentFingerprint(1152, 648);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) sink ^= page.ContentFingerprint(1152, 648);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(sink);
        Assert.True(allocated < 1000 * 32, $"ContentFingerprint allocated {allocated} bytes over 1000 calls");
    }

    [Fact]
    public void Reset_restores_the_baseline_tint_not_the_compiled_default()
    {
        var settings = new HudSettings();
        var prefs = new HudColor(0.5, 0.25, 0.75);
        settings.BaselineTint = prefs;
        Assert.Equal(prefs, settings.Tint);
        settings.Tint = new HudColor(1, 1, 1);
        settings.ResetAll();
        Assert.Equal(prefs, settings.Tint);
        settings.BaselineTint = new HudColor(double.NaN, 0, 0);
        Assert.Equal(prefs, settings.BaselineTint);
    }

    [Fact]
    public void Top_group_is_placed_with_margin_scale_and_stays_centred_on_a_wide_screen()
    {
        Assert.True(HudStagePlacement.ComputeTop(new HudSettings(), 1280, 720).IsIdentity);
        double fit = 1080 / 720.0;
        var wide = HudStagePlacement.ComputeTop(new HudSettings(), 2560, 1080);
        Assert.Equal(1, wide.Scale, 6);
        Assert.Equal(2560 / 2 / fit - 640, wide.Tx, 6);
        Assert.Equal(0, wide.Ty, 6);
        var margin = HudStagePlacement.ComputeTop(new HudSettings { SafeMargin = 20 }, 1280, 720);
        Assert.Equal(0, margin.Tx, 6);
        Assert.Equal(20, margin.Ty, 6);
        var scaled = HudStagePlacement.ComputeTop(new HudSettings { Scale = 1.5 }, 1280, 720);
        Assert.Equal(1.5, scaled.Scale, 6);
        Assert.Equal(487 - 538 * 1.5, scaled.Tx, 6);
        Assert.Equal(30 - 30 * 1.5, scaled.Ty, 6);
        var s = new HudState();
        s.Settings.Scale = 1.5;
        var b = HudArt.Build(s, 2560, 1080, null);
        Assert.True(b.Place.ContainsKey(HudStagePlacement.TopPath));
        s.Instruments.SetSneak("Hidden", 10, true);
        Assert.True(HudArt.Build(s, 2560, 1080, null).Place.ContainsKey(HudArt.Stealth + "/BracketLeftInstance"));
        Assert.False(HudArt.Build(new HudState(), 1280, 720, null).Place.ContainsKey(HudStagePlacement.TopPath));
    }

    [Fact]
    public void Explosive_count_is_placed_and_shown_without_a_weapon()
    {
        var s = new HudState();
        s.Settings.Scale = 1.2;
        s.Instruments.SetSecondaryCount(3);
        var b = HudArt.Build(s, 1280, 720, null);
        Assert.Contains(HudArt.Ammo, b.Hide);
        Assert.Contains(HudArt.Explosive, b.Show);
        Assert.Equal(HudStagePlacement.Compute(HudElement.Ammo, s.Settings, 1280, 720), b.Place[HudArt.Explosive]);
        Assert.DoesNotContain(HudArt.Ammo, b.Place.Keys);
        s.Instruments.SetGroupVisible(HudGroup.Ammo, false);
        b = HudArt.Build(s, 1280, 720, null);
        Assert.Contains(HudArt.Explosive, b.Hide);
        Assert.DoesNotContain(HudArt.Explosive, b.Place.Keys);
    }

    [Fact]
    public void Interaction_notice_and_hold_progress_are_drawn()
    {
        var s = new HudState();
        s.SetInteraction("Open", "Safe", "E", 0.4, "", "Requires a key");
        var sprites = HudArt.Build(s).Sprites.Where(x => x.Parent == HudArt.Rollover).ToList();
        Assert.Contains(sprites, x => x.Label?.Text == "Requires a key");
        var bar = Assert.Single(sprites, x => x.Bar is not null).Bar!;
        Assert.Equal(0.4, bar.Fraction, 6);
        s.SetInteraction("Open", "Safe", "E");
        var plain = HudArt.Build(s);
        sprites = plain.Sprites.Where(x => x.Parent == HudArt.Rollover).ToList();
        Assert.DoesNotContain(sprites, x => x.Bar is not null);
        Assert.Contains(plain.HintBars, x => x.Path == HudArt.Rollover + "/ButtonHintBar_mc" && x.Hints.Any(h => h.Key == "E)" && h.Text == "OPEN"));
        s.SetInteraction("Open", "Safe", "E", 1.7);
        Assert.Equal(1, HudArt.Build(s).Sprites.Single(x => x.Bar is not null).Bar!.Fraction, 6);
    }

    [Fact]
    public void Signature_ignores_sub_step_motion_but_not_real_changes()
    {
        SwfBindings Sprite(double x, double alpha, double fraction)
        {
            var b = new SwfBindings();
            b.Sprites.Add(new SwfSprite("t", "p", x, 3, alpha, null, new SwfSpriteBar(0, 0, 10, 2, fraction)));
            return b;
        }
        Assert.Equal(Sprite(10.0, 1, 0.5).Signature(), Sprite(10.1, 0.98, 0.505).Signature());
        Assert.NotEqual(Sprite(10.0, 1, 0.5).Signature(), Sprite(10.6, 1, 0.5).Signature());
        Assert.NotEqual(Sprite(10.0, 1, 0.5).Signature(), Sprite(10.0, 0.8, 0.5).Signature());
        Assert.NotEqual(Sprite(10.0, 1, 0.5).Signature(), Sprite(10.0, 1, 0.6).Signature());
        var s = new HudState();
        s.SetHeading(30);
        var first = HudArt.Build(s, 1280, 720, new CompassModel()).Signature();
        s.SetHeading(30.001);
        Assert.Equal(first, HudArt.Build(s, 1280, 720, new CompassModel()).Signature());
        s.SetHeading(40);
        Assert.NotEqual(first, HudArt.Build(s, 1280, 720, new CompassModel()).Signature());
    }

    [Fact]
    public void Signature_tells_the_key_and_notice_roles_apart_when_the_text_matches()
    {
        SwfBindings Role(double y, int size)
        {
            var b = new SwfBindings();
            b.Sprites.Add(new SwfSprite("", HudArt.Rollover, 0, 0, 1, new SwfSpriteText("E", -16, y, 32, 28, size, true)));
            return b;
        }
        Assert.NotEqual(Role(20, 20).Signature(), Role(102, 20).Signature());
        Assert.NotEqual(Role(20, 20).Signature(), Role(20, 18).Signature());
        Assert.Equal(Role(20, 20).Signature(), Role(20, 20).Signature());
    }
}

public sealed class QuickContainerSubtitleArtTests
{
    private static HudState Speaking(string speaker = "Piper", string text = "Hello there")
    {
        var s = new HudState { Subtitles = new SubtitleQueue(t => t.Length, 100) };
        s.Subtitles.Add(text, speaker, 5);
        s.Subtitles.Tick(0.5);
        return s;
    }

    private static HudState Looting(int count, int selected = 0, bool controller = false, string name = "Footlocker")
    {
        var model = new QuickContainerModel { Controller = controller };
        model.Set(name, Enumerable.Range(0, count).Select(i => "Item " + i), selected);
        return new HudState { QuickContainer = model };
    }

    [Fact]
    public void Neither_clip_is_force_hidden_any_more_and_both_hide_when_idle()
    {
        var b = HudArt.Build(new HudState());
        Assert.Contains(SubtitleArt.Clip, b.Hide);
        Assert.Contains(QuickContainerArt.Widget, b.Hide);
        Assert.DoesNotContain(SubtitleArt.Clip, HudArt.Build(Speaking()).Hide);
        Assert.DoesNotContain(QuickContainerArt.Widget, HudArt.Build(Looting(1)).Hide);
    }

    [Fact]
    public void A_live_subtitle_shows_the_speaker_and_text_fields_with_the_queue_fade()
    {
        var b = HudArt.Build(Speaking());
        foreach (var path in DialogueArt.SubtitleFields)
            Assert.Contains(path, b.Show);
        Assert.Equal("Piper", b.Text[SubtitleArt.Clip + "/SpeakerName_tf"]);
        Assert.Equal("Hello there", b.Text[SubtitleArt.Clip + "/SubtitleText_tf"]);
        Assert.Equal(1, b.Alpha[SubtitleArt.Clip]);
    }

    [Fact]
    public void A_page_reaches_the_field_line_by_line_and_later_entries_wait_for_the_single_slot()
    {
        var s = new HudState { Subtitles = new SubtitleQueue(t => t.Length, 8, maxActive: 1) };
        s.Subtitles.Add("alpha beta gamma", "A", 5);
        s.Subtitles.Add("one two", "B", 5);
        Assert.Single(s.Subtitles.Visible);
        var b = HudArt.Build(s);
        Assert.Equal("A", b.Text[SubtitleArt.Clip + "/SpeakerName_tf"]);
        Assert.Equal("alpha\nbeta", b.Text[SubtitleArt.Clip + "/SubtitleText_tf"]);
        s.Subtitles.Tick(4);
        Assert.Equal("gamma", HudArt.Build(s).Text[SubtitleArt.Clip + "/SubtitleText_tf"]);
    }

    [Fact]
    public void The_subtitle_setting_hides_the_clip_and_the_size_choice_zooms_about_the_bottom_centre()
    {
        var s = Speaking();
        s.Settings.SetEnabled(HudElement.Subtitles, false);
        Assert.Contains(SubtitleArt.Clip, HudArt.Build(s).Hide);
        var t = Speaking();
        t.SubtitleSize = 1.5;
        var place = HudArt.Build(t).Place[SubtitleArt.Clip];
        Assert.Equal(1.5, place.Scale, 6);
        Assert.Equal(SubtitleArt.AnchorX, place.Scale * SubtitleArt.AnchorX + place.Tx, 6);
        Assert.Equal(SubtitleArt.AnchorY, place.Scale * SubtitleArt.AnchorY + place.Ty, 6);
        Assert.False(HudArt.Build(Speaking()).Place.ContainsKey(SubtitleArt.Clip));
    }

    [Fact]
    public void A_hidden_hud_keeps_only_the_subtitle_clip_while_one_is_live()
    {
        var s = Speaking();
        s.Hidden = true;
        var b = HudArt.Build(s);
        Assert.DoesNotContain("BottomCenterGroup_mc", b.Hide);
        foreach (var other in SubtitleArt.Siblings.Concat(["LeftMeters_mc", "CenterGroup_mc"]))
            Assert.Contains(other, b.Hide);
        Assert.Contains(SubtitleArt.Clip + "/SubtitleText_tf", b.Show);
        Assert.Contains("BottomCenterGroup_mc", HudArt.Build(new HudState { Hidden = true }).Hide);
    }

    [Fact]
    public void The_quick_list_binds_the_name_rows_selection_ink_and_the_bottom_anchored_shift()
    {
        var b = HudArt.Build(Looting(3, 1));
        Assert.Contains(HudArt.Rollover, b.Hide);
        Assert.Equal("FOOTLOCKER", b.Text[QuickContainerArt.NameField]);
        Assert.Equal(new SwfPlace(1, 0, 60), b.Place[QuickContainerArt.ListItems]);
        Assert.Equal(b.Place[QuickContainerArt.ListItems], b.Place[QuickContainerArt.UpperBracket]);
        Assert.Equal(b.Place[QuickContainerArt.ListItems], b.Place[QuickContainerArt.NameClip]);
        Assert.Contains(QuickContainerArt.Row(3), b.Hide);
        Assert.Contains(QuickContainerArt.Row(4), b.Hide);
        Assert.Contains(QuickContainerArt.Row(1) + "/SelectionIndicator_mc", b.Show);
        Assert.Contains(QuickContainerArt.Row(0) + "/SelectionIndicator_mc", b.Hide);
        foreach (var icon in new[] { "BetterIcon_mc", "FavoriteIcon_mc", "LegendaryIcon_mc", "TaggedForSearchIcon_mc", "ItemName_tf" })
            Assert.Contains(QuickContainerArt.Row(2) + "/" + icon, b.Hide);
        var labels = b.Sprites.Where(x => x.Parent.StartsWith(QuickContainerArt.ListItems)).ToDictionary(x => x.Parent, x => x.Label!);
        Assert.Equal(QuickContainerArt.SelectedInk, labels[QuickContainerArt.Row(1)].Rgb);
        Assert.Equal(QuickContainerArt.Ink, labels[QuickContainerArt.Row(0)].Rgb);
        Assert.True(labels[QuickContainerArt.Row(0)].Shrink);
    }

    [Fact]
    public void A_full_list_has_no_shift_and_a_longer_list_windows_around_the_selection()
    {
        Assert.Equal(new SwfPlace(1, 0, 0), HudArt.Build(Looting(5)).Place[QuickContainerArt.ListItems]);
        var b = HudArt.Build(Looting(8, 7));
        Assert.Equal("Item 3", b.Sprites.Single(x => x.Parent == QuickContainerArt.Row(0)).Label!.Text);
        var last = b.Sprites.Single(x => x.Parent == QuickContainerArt.Row(4)).Label!;
        Assert.Equal("Item 7", last.Text);
        Assert.Equal(QuickContainerArt.SelectedInk, last.Rgb);
    }

    [Fact]
    public void The_hint_bar_carries_the_take_word_and_key_or_pad_glyph_and_no_brackets()
    {
        var keys = HudArt.Build(Looting(2)).HintBars.Single();
        Assert.Equal(QuickContainerArt.HintBar, keys.Path);
        Assert.Equal(new SwfBarHint("E", SwfHintBars.NoGlyph, "TAKE"), Assert.Single(keys.Hints));
        Assert.Equal(new SwfBarHint("", 'C', "TAKE"), Assert.Single(HudArt.Build(Looting(2, controller: true)).HintBars.Single().Hints));
        var b = HudArt.Build(Looting(2));
        Assert.Contains(QuickContainerArt.HintBar + "/ButtonBracket_Left_mc", b.Hide);
        Assert.Contains(QuickContainerArt.HintBar + "/ButtonBracket_Right_mc", b.Hide);
    }

    [Fact]
    public void An_empty_list_keeps_the_header_and_drops_the_hint_and_every_row()
    {
        var b = HudArt.Build(Looting(0));
        Assert.Empty(b.HintBars);
        Assert.Contains(QuickContainerArt.HintBar, b.Hide);
        Assert.Equal(new SwfPlace(1, 0, 120), b.Place[QuickContainerArt.ListItems]);
        for (var i = 0; i < QuickContainerArt.Rows; i++)
            Assert.Contains(QuickContainerArt.Row(i), b.Hide);
    }

    [Fact]
    public void Row_text_follows_the_widget_truncation_and_the_name_follows_its_upper_casing()
    {
        var long42 = new string('x', 42);
        Assert.Equal(long42, QuickContainerArt.ItemText(long42));
        Assert.Equal(new string('x', 39) + "...", QuickContainerArt.ItemText(long42 + "y"));
        Assert.Equal("$KEY", QuickContainerArt.NameText("$KEY"));
        var model = new QuickContainerModel();
        model.Set("a", ["1", "2"], 9);
        Assert.Equal(1, model.Selected);
        model.Move(-5);
        Assert.Equal(0, model.Selected);
    }
}

public sealed class HudExtraSamplesTests
{
    [Fact]
    public void Every_scenario_runs_forward_in_time_and_ends_cleanly()
    {
        Assert.True(HudExtraSamples.PowerArmorSteps.Zip(HudExtraSamples.PowerArmorSteps.Skip(1), (a, b) => a.At < b.At).All(ok => ok));
        Assert.True(HudExtraSamples.ScopeSteps.Zip(HudExtraSamples.ScopeSteps.Skip(1), (a, b) => a.At < b.At).All(ok => ok));
        Assert.True(HudExtraSamples.ActionHintSteps.Zip(HudExtraSamples.ActionHintSteps.Skip(1), (a, b) => a.At < b.At).All(ok => ok));
        Assert.True(HudExtraSamples.ContextPromptSteps.Zip(HudExtraSamples.ContextPromptSteps.Skip(1), (a, b) => a.At < b.At).All(ok => ok));
        Assert.Null(HudExtraSamples.PowerArmorSteps[^1].Value);
        Assert.Null(HudExtraSamples.ScopeSteps[^1].Value);
        Assert.Null(HudExtraSamples.ContextPromptSteps[^1].Value);
    }

    [Fact]
    public void The_power_armor_script_reaches_a_warning_a_broken_part_and_no_core()
    {
        var model = new PowerArmorHudModel();
        var steps = HudExtraSamples.PowerArmorSteps.Where(s => s.Value is not null).ToArray();

        model.Apply(steps[0].Value);
        Assert.False(model.WarningActive);
        model.Apply(steps[2].Value);
        Assert.True(model.WarningActive);
        Assert.Contains(model.Parts, p => p.Broken);
        model.Apply(steps[^1].Value);
        Assert.True(model.NoCore);
    }

    [Fact]
    public void The_scope_script_covers_distinct_overlays()
    {
        var states = HudExtraSamples.ScopeSteps.Select(s => s.Value).Where(v => v is not null).ToArray();

        Assert.Equal(4, states.Select(s => s!.Overlay).Distinct().Count());
        Assert.All(states, s => Assert.InRange(s!.Overlay, 0, WeaponScopeSource.OverlayCount - 1));
    }

    [Fact]
    public void The_action_hint_script_has_unique_valid_names_and_a_disabled_option()
    {
        var source = new InMemoryActionHintSource();
        source.Set(HudExtraSamples.ActionHintSpecs);
        var model = new ActionHintBarModel(source);
        model.Sync();

        Assert.Equal(HudExtraSamples.ActionHintSpecs.Count, model.Items.Count);
        Assert.Equal(0, model.Rejected);
        Assert.Contains(model.Items, i => !i.Enabled);
        Assert.Contains(HudExtraSamples.ActionHintSteps, s => s.Value.Controller);
        Assert.Contains(HudExtraSamples.ActionHintSteps, s => s.Value.Held.Count > 0);
    }

    [Fact]
    public void The_context_prompt_script_has_a_long_target_and_a_missing_binding()
    {
        var details = HudExtraSamples.ContextPromptSteps.Select(s => s.Value).Where(v => v is not null).Select(v => v!.Value).ToArray();

        Assert.Contains(details, d => d.Target.Length > 60);
        Assert.Contains(details, d => d.Binding.Length == 0);
        Assert.All(details, d => Assert.False(string.IsNullOrWhiteSpace(d.Action)));
    }
}

public sealed class HudDeathScreenTests
{
    sealed class Harness
    {
        public readonly DeathScreenModel Model;
        public readonly List<string> Cues = new();
        public readonly List<DeathChoice> Chosen = new();
        public readonly List<DeathChoice> Performed = new();
        public string? Error;

        public Harness(DeathInfo? info = null)
        {
            Model = new DeathScreenModel(info ?? new DeathInfo("Shot", true, "Quick save", true), choice =>
            {
                Performed.Add(choice);
                return Error;
            });
            Model.CueRequested += Cues.Add;
            Model.Chosen += Chosen.Add;
        }

        public void Run(double seconds)
        {
            for (double t = 0; t < seconds - 1e-9; t += 0.01)
                Model.Tick(0.01);
        }
    }

    [Fact]
    public void The_list_is_invisible_and_unfocused_until_2800_ms_then_the_first_enabled_action_has_focus()
    {
        var h = new Harness();
        h.Run(2.7);
        Assert.Equal(0.0, h.Model.ActionsAlpha, 6);
        Assert.Equal(DeathPhase.Intro, h.Model.Phase);
        Assert.DoesNotContain(h.Model.Actions, a => a.Focused);
        Assert.False(h.Model.Activate(0));

        h.Run(0.4);

        Assert.Equal(1.0, h.Model.ActionsAlpha, 6);
        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
        Assert.Equal(0, h.Model.FocusedIndex);
        Assert.Equal(new[] { DeathScreenModel.WarnCue, DeathScreenModel.OpenCue }, h.Cues);
    }

    [Fact]
    public void The_timeline_fades_tint_title_and_cause_in_order()
    {
        var h = new Harness();
        h.Run(0.6);
        Assert.InRange(h.Model.TintAlpha, 0.34, 0.36);
        Assert.Equal(0.0, h.Model.TitleAlpha, 6);
        Assert.False(h.Model.TreePaused);
        h.Run(0.7);
        Assert.Equal(DeathScreenModel.TintMaxAlpha, h.Model.TintAlpha, 6);
        Assert.True(h.Model.TreePaused);
        Assert.InRange(h.Model.TitleAlpha, 0.01, 0.99);
        Assert.Equal(0.0, h.Model.CauseAlpha, 6);
        h.Run(0.9);
        Assert.Equal(1.0, h.Model.TitleAlpha, 6);
        Assert.InRange(h.Model.CauseAlpha, 0.49, 0.51);
        Assert.Equal("Shot", h.Model.CauseLine);
    }

    [Fact]
    public void An_empty_cause_is_omitted()
    {
        var h = new Harness(new DeathInfo(CanLoadOther: true));
        h.Run(3.2);
        Assert.Equal(0.0, h.Model.CauseAlpha, 6);
    }

    [Fact]
    public void Confirm_before_the_list_skips_once_and_the_next_confirm_activates_the_focused_action()
    {
        var h = new Harness();
        h.Run(0.5);

        Assert.True(h.Model.Confirm());
        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
        Assert.Equal(1.0, h.Model.ActionsAlpha, 6);
        Assert.Empty(h.Chosen);
        Assert.False(h.Model.Skip());

        Assert.True(h.Model.Confirm());
        Assert.Equal(new[] { DeathChoice.LoadLast }, h.Chosen);
    }

    [Fact]
    public void Without_a_last_save_load_last_is_disabled_skipped_by_focus_and_never_chosen()
    {
        var h = new Harness(new DeathInfo(HasLastSave: false, CanLoadOther: true));
        h.Run(3.2);

        Assert.False(h.Model.Actions[0].Enabled);
        Assert.Equal(1, h.Model.FocusedIndex);
        h.Model.Move(-1);
        Assert.Equal(1, h.Model.FocusedIndex);
        h.Model.Hover(0);
        Assert.Equal(1, h.Model.FocusedIndex);
        Assert.False(h.Model.Activate(0));
        Assert.Empty(h.Chosen);
    }

    [Fact]
    public void Focus_moves_without_wrapping()
    {
        var h = new Harness();
        h.Run(3.2);
        h.Model.Move(-1);
        Assert.Equal(0, h.Model.FocusedIndex);
        for (int i = 0; i < 6; i++)
            h.Model.Move(1);
        Assert.Equal(3, h.Model.FocusedIndex);
    }

    [Fact]
    public void Cancel_does_nothing_but_request_an_error_cue()
    {
        var h = new Harness();
        h.Run(3.2);
        h.Cues.Clear();

        h.Model.Cancel();

        Assert.Equal(new[] { DeathScreenModel.ErrorCue }, h.Cues);
        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
        Assert.Empty(h.Chosen);
    }

    [Fact]
    public void Main_menu_and_quit_ask_first_and_cancelling_returns_focus_with_no_event()
    {
        foreach (int index in new[] { 2, 3 })
        {
            var h = new Harness();
            h.Run(3.2);

            Assert.True(h.Model.Activate(index));
            Assert.Equal(DeathPhase.Confirming, h.Model.Phase);
            Assert.Equal(DeathChoice.ReturnToMainMenu + (index - 2), h.Model.PendingConfirm);
            Assert.Empty(h.Chosen);

            Assert.True(h.Model.ResolveConfirm(false));
            Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
            Assert.Equal(index, h.Model.FocusedIndex);
            Assert.Empty(h.Chosen);

            h.Model.Activate(index);
            h.Model.ResolveConfirm(true);
            Assert.Single(h.Chosen);
        }
    }

    [Fact]
    public void A_confirmation_is_not_offered_while_the_list_is_still_fading_in()
    {
        var h = new Harness();
        h.Run(2.85);

        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
        Assert.False(h.Model.Activate(2));
        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
    }

    [Fact]
    public void Activation_raises_chosen_once_even_when_repeated_and_runs_the_callback_after_the_400_ms_fade()
    {
        var h = new Harness();
        h.Run(3.2);

        Assert.True(h.Model.Activate(1));
        Assert.False(h.Model.Activate(1));
        Assert.False(h.Model.Confirm());

        Assert.Equal(new[] { DeathChoice.LoadOther }, h.Chosen);
        Assert.Equal(0.0, h.Model.ActionsAlpha, 6);
        h.Run(0.2);
        Assert.InRange(h.Model.CurtainAlpha, 0.4, 0.6);
        Assert.Empty(h.Performed);
        h.Run(0.3);

        Assert.Equal(new[] { DeathChoice.LoadOther }, h.Performed);
        Assert.Equal(DeathPhase.Done, h.Model.Phase);
        Assert.Equal(1.0, h.Model.CurtainAlpha, 6);
    }

    [Fact]
    public void A_failed_callback_restores_the_buttons_and_shows_the_message_for_five_seconds()
    {
        var h = new Harness { Error = "Cannot read" };
        h.Run(3.2);
        h.Model.Activate(0);
        h.Cues.Clear();
        h.Run(0.5);

        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
        Assert.Equal("Cannot read", h.Model.CauseLine);
        Assert.Equal(1.0, h.Model.ActionsAlpha, 6);
        Assert.Equal(0.0, h.Model.CurtainAlpha, 6);
        Assert.Contains(DeathScreenModel.ErrorCue, h.Cues);
        h.Run(4.8);
        Assert.Equal("Cannot read", h.Model.CauseLine);
        h.Run(0.4);
        Assert.Equal("Shot", h.Model.CauseLine);

        h.Error = null;
        Assert.True(h.Model.Activate(0));
        Assert.Equal(2, h.Chosen.Count);
    }

    [Fact]
    public void Auto_reload_counts_down_and_chooses_the_last_save()
    {
        var h = new Harness(new DeathInfo("Shot", true, "Quick save", true, 3));
        h.Run(2.9);
        Assert.True(h.Model.CountdownActive);
        Assert.InRange(h.Model.AutoReloadRemaining, 2.7, 3.0);

        h.Run(3.2);

        Assert.Equal(new[] { DeathChoice.LoadLast }, h.Chosen);
    }

    [Fact]
    public void Navigation_cancels_auto_reload_for_good()
    {
        var h = new Harness(new DeathInfo("Shot", true, "Quick save", true, 3));
        h.Run(3.0);
        h.Model.Move(1);
        Assert.False(h.Model.CountdownActive);

        h.Run(5);

        Assert.Empty(h.Chosen);
        Assert.Equal(DeathPhase.Interactive, h.Model.Phase);
    }

    [Fact]
    public void Auto_reload_does_nothing_without_a_last_save()
    {
        var h = new Harness(new DeathInfo("Shot", false, "", true, 1));
        h.Run(6);
        Assert.Empty(h.Chosen);
    }

    [Fact]
    public void Hide_unpauses_the_tree_and_a_second_call_does_nothing()
    {
        var h = new Harness();
        h.Run(2);
        Assert.True(h.Model.TreePaused);

        Assert.True(h.Model.Hide());
        Assert.False(h.Model.Hide());

        Assert.False(h.Model.TreePaused);
        Assert.Equal(DeathPhase.Hidden, h.Model.Phase);
        h.Model.Tick(1);
        Assert.False(h.Model.Activate(0));
    }

    [Fact]
    public void Ignored_ticks_and_non_finite_info_do_not_break_the_screen()
    {
        var h = new Harness(new DeathInfo("x", true, "l", true, double.NaN));
        h.Model.Tick(double.NaN);
        h.Model.Tick(-3);
        Assert.Equal(DeathPhase.Intro, h.Model.Phase);
        h.Run(3.2);
        Assert.False(h.Model.CountdownActive);
    }

    [Fact]
    public void A_callback_that_hides_the_screen_leaves_the_phase_hidden()
    {
        DeathScreenModel? model = null;
        model = new DeathScreenModel(new DeathInfo("Shot", true, "Quick save", true), _ =>
        {
            model!.Hide();
            return null;
        });
        for (double t = 0; t < 3.2; t += 0.01)
            model.Tick(0.01);
        Assert.True(model.Activate(0));
        for (double t = 0; t < 0.5; t += 0.01)
            model.Tick(0.01);

        Assert.Equal(DeathPhase.Hidden, model.Phase);
        Assert.False(model.TreePaused);
        Assert.Equal(0.0, model.CurtainAlpha, 6);
    }

    [Fact]
    public void A_successful_callback_ends_in_done_so_the_menu_can_close_itself()
    {
        var h = new Harness();
        h.Run(3.2);
        h.Model.Activate(0);
        h.Run(0.5);

        Assert.Equal(DeathPhase.Done, h.Model.Phase);
        Assert.True(h.Model.Hide());
        Assert.False(h.Model.TreePaused);
    }
}

public sealed class HudSubtitleTests
{
    private static double Measure(string text) => text.Length * 10;

    private static SubtitleQueue Queue(double width = 100, int maxLines = 2, int maxActive = 2) =>
        new(Measure, width, maxLines, maxActive);

    [Fact]
    public void WrapBreaksOnWordsWhenTheWidthIsExceeded()
    {
        Assert.Equal(new[] { "hello", "world foo" }, TextWrap.Wrap("hello world foo", 100, Measure));
    }

    [Fact]
    public void WrapSplitsAWordThatCannotFit()
    {
        Assert.Equal(new[] { "abcdefghij", "klmno" }, TextWrap.Wrap("abcdefghijklmno", 100, Measure));
        Assert.Equal(new[] { "hi", "abcdefghij", "klmno" }, TextWrap.Wrap("hi abcdefghijklmno", 100, Measure));
    }

    [Fact]
    public void WrapNeverSplitsASurrogatePair()
    {
        string word = string.Concat(Enumerable.Repeat("😀", 8));
        var lines = TextWrap.Wrap(word, 90, text => text.Length * 10);
        Assert.Equal(new[] { string.Concat(Enumerable.Repeat("😀", 5)), string.Concat(Enumerable.Repeat("😀", 3)) }, lines);
        Assert.All(lines, line =>
        {
            Assert.False(char.IsLowSurrogate(line[0]), "starts with a lone low surrogate");
            Assert.False(char.IsHighSurrogate(line[^1]), "ends with a lone high surrogate");
        });
        Assert.Equal(word, string.Concat(lines));
    }

    [Fact]
    public void WrapKeepsParagraphsAndIgnoresBlankInput()
    {
        Assert.Equal(new[] { "a", "b" }, TextWrap.Wrap("a\r\n\nb", 100, Measure));
        Assert.Empty(TextWrap.Wrap("   ", 100, Measure));
        Assert.Empty(TextWrap.Wrap("", 100, Measure));
    }

    [Fact]
    public void WrapWithoutAWidthLeavesLinesAlone()
    {
        Assert.Equal(new[] { "one two three" }, TextWrap.Wrap("one two three", 0, Measure));
    }

    [Fact]
    public void WrapNeverProducesALineWiderThanTheLimit()
    {
        var lines = TextWrap.Wrap("the quick brown fox jumps over the lazy dog again and again", 70, Measure);
        Assert.All(lines, line => Assert.True(Measure(line) <= 70, line));
        Assert.Equal("thequickbrownfoxjumpsoverthelazydogagainandagain", string.Concat(lines.Select(l => l.Replace(" ", ""))));
    }

    [Fact]
    public void ALineShowsWithItsSpeakerAndExpiresOnTime()
    {
        var queue = Queue();
        queue.Add("hello world foo", "Ann", seconds: 2);
        var view = Assert.Single(queue.Visible);
        Assert.Equal("Ann", view.Speaker);
        Assert.Equal(new[] { "hello", "world foo" }, view.Lines);

        queue.Tick(1.5);
        Assert.Single(queue.Visible);
        queue.Tick(0.5);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void DurationDefaultsToReadingSpeedWithAFloor()
    {
        var queue = Queue(width: 1000);
        queue.CharsPerSecond = 10;
        queue.MinSeconds = 1;
        queue.Add(new string('x', 50));
        queue.Tick(4.5);
        Assert.Single(queue.Visible);
        queue.Tick(0.5);
        Assert.Empty(queue.Visible);

        queue.Add("hi");
        queue.Tick(0.75);
        Assert.Single(queue.Visible);
        queue.Tick(0.25);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void LongTextIsPagedByTheLineLimitWithTheTimeSplit()
    {
        var queue = Queue(width: 50, maxLines: 1);
        queue.Add("aaaa bbbb cccc dddd", "Ann", seconds: 8);
        Assert.Equal(3, queue.PendingCount);
        Assert.Equal("aaaa", Assert.Single(queue.Visible).Lines[0]);

        queue.Tick(2);
        Assert.Equal("bbbb", Assert.Single(queue.Visible).Lines[0]);
        queue.Tick(2);
        Assert.Equal("cccc", Assert.Single(queue.Visible).Lines[0]);
        queue.Tick(2);
        Assert.Equal("dddd", Assert.Single(queue.Visible).Lines[0]);
        queue.Tick(2);
        Assert.Empty(queue.Visible);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void DifferentSpeakersShowTogetherUpToTheActiveLimit()
    {
        var queue = Queue(maxActive: 2);
        queue.Add("hi", "A", seconds: 2);
        queue.Add("yo", "B", seconds: 2);
        queue.Add("hey", "C", seconds: 2);
        Assert.Equal(new[] { "A", "B" }, queue.Visible.Select(v => v.Speaker).ToArray());
        Assert.Equal(1, queue.PendingCount);

        queue.Tick(2);
        Assert.Equal("C", Assert.Single(queue.Visible).Speaker);
    }

    [Fact]
    public void ASpeakerNeverTalksOverThemselves()
    {
        var queue = Queue();
        queue.Add("first", "A", seconds: 2);
        queue.Add("second", "A", seconds: 2);
        Assert.Equal("first", Assert.Single(queue.Visible).Lines[0]);
        Assert.Equal(1, queue.PendingCount);

        queue.Tick(2);
        Assert.Equal("second", Assert.Single(queue.Visible).Lines[0]);
    }

    [Fact]
    public void ALaterSpeakerIsNotBlockedBySkippedSameSpeakerLines()
    {
        var queue = Queue();
        queue.Add("a1", "A", seconds: 2);
        queue.Add("a2", "A", seconds: 2);
        queue.Add("b1", "B", seconds: 2);
        Assert.Equal(new[] { "A", "B" }, queue.Visible.Select(v => v.Speaker).ToArray());
        Assert.Equal(1, queue.PendingCount);
    }

    [Fact]
    public void FadeEnvelopeRampsInAndOut()
    {
        var queue = Queue();
        queue.Add("hello", "A", seconds: 2);
        Assert.Equal(0.0, queue.Visible[0].Alpha, 6);

        queue.Tick(1);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);

        queue.Tick(0.9);
        Assert.Equal(0.1 / 0.15, queue.Visible[0].Alpha, 3);
    }

    [Fact]
    public void DisablingClearsAndBlocksNewLines()
    {
        var queue = Queue();
        queue.Add("hello", "A", seconds: 2);
        queue.Enabled = false;
        Assert.Empty(queue.Visible);

        queue.Add("again", "A", seconds: 2);
        Assert.Empty(queue.Visible);

        queue.Enabled = true;
        queue.Add("back", "A", seconds: 2);
        Assert.Single(queue.Visible);
    }

    [Fact]
    public void WidthChangesApplyToLaterLines()
    {
        var queue = Queue(width: 1000);
        queue.Add("hello world", "A", seconds: 2);
        Assert.Single(queue.Visible[0].Lines);

        queue.MaxWidth = 60;
        queue.Add("hello world", "B", seconds: 2);
        Assert.Equal(2, queue.Visible[1].Lines.Count);
    }

    [Fact]
    public void BlankTextAndBadArgumentsAreHandled()
    {
        var queue = Queue();
        queue.Add("   ", "A");
        Assert.Empty(queue.Visible);
        Assert.Throws<System.ArgumentNullException>(() => new SubtitleQueue(null!, 100));
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new SubtitleQueue(Measure, 100, maxLines: 0));
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new SubtitleQueue(Measure, 100, maxActive: 0));
    }

    [Fact]
    public void A_subtitle_split_into_pages_stays_long_and_only_an_overflowing_one_is_wide()
    {
        var queue = Queue();
        queue.Add("one two three four five six seven", "NPC");
        Assert.True(queue.HasLongVisible);
        Assert.False(queue.HasWideVisible);

        var narrow = Queue(width: 50);
        narrow.Add("one two three four five six seven", "NPC");
        Assert.True(narrow.HasWideVisible);
    }

    [Fact]
    public void Nearer_speakers_are_promoted_first_across_close_distances()
    {
        var queue = Queue(width: 1000, maxActive: 1);
        queue.ShowSubtitle(new SubtitleRequest { Text = "block", Speaker = "X", Seconds = 2, Priority = SubtitlePriority.Force });
        foreach (var (text, distance) in new[] { ("a", 102.0), ("b", 101.0), ("c", 100.0) })
            queue.ShowSubtitle(new SubtitleRequest { Text = text, Speaker = text, Seconds = 2, Distance = distance });

        queue.Tick(2);

        Assert.Equal("c", Assert.Single(queue.Visible).Lines[0]);
    }

    [Fact]
    public void The_pending_cap_drops_low_priority_lines_before_high_priority_ones()
    {
        var queue = Queue(width: 1000, maxActive: 1);
        queue.Add("first", "A", seconds: 2, conversation: true);
        queue.Add("next", "A", seconds: 2, conversation: true);
        for (var i = 0; i < SubtitleQueue.MaxPending; i++) queue.Add($"line{i}", "B", seconds: 2);

        queue.Tick(2);

        Assert.Equal("next", Assert.Single(queue.Visible).Lines[0]);
    }

    [Fact]
    public void PendingLinesAreCappedAndTheOldestAreDropped()
    {
        var queue = Queue(width: 1000);
        for (var i = 0; i < 100; i++) queue.Add($"line{i}", "A", seconds: 2);

        Assert.Equal(SubtitleQueue.MaxPending, queue.PendingCount);
        Assert.Equal("line0", Assert.Single(queue.Visible).Lines[0]);

        queue.Tick(2);
        Assert.Equal($"line{100 - SubtitleQueue.MaxPending}", Assert.Single(queue.Visible).Lines[0]);
        Assert.Equal(SubtitleQueue.MaxPending - 1, queue.PendingCount);

        for (var i = 0; i < SubtitleQueue.MaxPending - 1; i++) queue.Tick(2);
        Assert.Equal("line99", Assert.Single(queue.Visible).Lines[0]);
        Assert.Equal(0, queue.PendingCount);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-100.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ANonPositiveOrNonFiniteWidthIsRefused(double maxWidth)
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new SubtitleQueue(Measure, maxWidth));
        var queue = Queue();
        Assert.Throws<System.ArgumentOutOfRangeException>(() => queue.MaxWidth = maxWidth);
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    [InlineData(-1.0)]
    public void ANonFiniteOrNonPositiveTickDoesNotAdvanceOrExpireSubtitles(double dt)
    {
        var queue = Queue();
        queue.Add("hello", "A", seconds: 2);
        queue.Tick(dt);
        var view = Assert.Single(queue.Visible);
        Assert.Equal("hello", view.Lines[0]);
        Assert.Equal(0.0, view.Alpha, 6);

        queue.Tick(1);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);
        queue.Tick(1);
        Assert.Empty(queue.Visible);
    }
}

public sealed class HudToastTests
{
    private static ToastOptions Exact(int maxVisible = 3, int maxPending = 12) => new()
    {
        MaxVisible = maxVisible,
        MaxPending = maxPending,
        FadeIn = 0.25,
        FadeOut = 0.5,
        DisplayTimeMs = 2000,
        ShortDisplayTimeMs = 2000,
        ThrottleTimeMs = 0,
    };

    private static double Lifetime(string text, ToastKind kind, ToastOptions options)
    {
        var queue = new ToastQueue(options);
        queue.Show(text, kind);
        double elapsed = 0;
        while (queue.Visible.Count > 0 && elapsed < 100)
        {
            queue.Tick(0.125);
            elapsed += 0.125;
        }
        return elapsed;
    }

    [Fact]
    public void ShowIsVisibleImmediatelyAndFadesIn()
    {
        var queue = new ToastQueue(Exact());
        queue.Show("Saved");
        var toast = Assert.Single(queue.Visible);
        Assert.Equal("Saved", toast.Text);
        Assert.Equal(ToastKind.Info, toast.Kind);
        Assert.Equal(1, toast.Count);
        Assert.Equal(0.0, toast.Alpha, 6);

        queue.Tick(0.125);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);
        Assert.Equal(0.5, queue.Visible[0].Enter, 6);
    }

    [Fact]
    public void LifecycleIsFadeInHoldFadeOutThenGone()
    {
        var queue = new ToastQueue(Exact());
        queue.Show("Saved");
        queue.Tick(0.25);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);
        Assert.Equal(1.0, queue.Visible[0].Enter, 6);

        queue.Tick(2);
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);

        queue.Tick(0.25);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);

        queue.Tick(0.25);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void ALargeStepCarriesThroughEveryPhase()
    {
        var queue = new ToastQueue(Exact());
        queue.Show("Saved");
        queue.Tick(100);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void DuplicatesMergeIntoOneToastWithACount()
    {
        var queue = new ToastQueue(Exact());
        queue.Show("Saved");
        queue.Show("Saved");
        queue.Show("Saved");
        var toast = Assert.Single(queue.Visible);
        Assert.Equal(3, toast.Count);
        Assert.Equal("Saved (x3)", toast.DisplayText);

        queue.Show("Saved", ToastKind.Warning);
        Assert.Equal(2, queue.Visible.Count);
    }

    [Fact]
    public void MergingRestartsTheHoldTime()
    {
        var queue = new ToastQueue(Exact());
        queue.Show("Saved");
        queue.Tick(0.25);
        queue.Tick(1.5);
        queue.Show("Saved");
        queue.Tick(1.5);
        Assert.Equal(1.0, Assert.Single(queue.Visible).Alpha, 6);
    }

    [Fact]
    public void MergingBringsAFadingToastBack()
    {
        var queue = new ToastQueue(Exact());
        queue.Show("Saved");
        queue.Tick(0.25);
        queue.Tick(2);
        queue.Tick(0.25);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);

        queue.Show("Saved");
        Assert.Equal(1.0, queue.Visible[0].Alpha, 6);
    }

    [Fact]
    public void ExtraToastsWaitForASlotInOrder()
    {
        var queue = new ToastQueue(Exact(maxVisible: 3));
        foreach (var text in new[] { "a", "b", "c", "d", "e" }) queue.Show(text);
        Assert.Equal(new[] { "a", "b", "c" }, queue.Visible.Select(t => t.Text).ToArray());
        Assert.Equal(2, queue.PendingCount);

        queue.Tick(100);
        Assert.Equal(new[] { "d", "e" }, queue.Visible.Select(t => t.Text).ToArray());
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void HigherPriorityPendingToastsGoFirstAndEvictTheLowestVisible()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1));
        queue.Show("info");
        queue.Show("a");
        queue.Show("boom", ToastKind.Error);
        Assert.Equal(2, queue.PendingCount);

        queue.Tick(0.01);
        Assert.Equal("boom", Assert.Single(queue.Visible).Text);
        Assert.Equal(1, queue.PendingCount);
    }

    [Fact]
    public void EqualOrHigherPriorityVisibleToastsAreNotEvicted()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1));
        queue.Show("first", ToastKind.Error);
        queue.Show("second", ToastKind.Error);
        queue.Tick(0.25);
        queue.Tick(0.75);
        var toast = Assert.Single(queue.Visible);
        Assert.Equal("first", toast.Text);
        Assert.Equal(1.0, toast.Alpha, 6);
    }

    [Fact]
    public void PendingOverflowDropsTheOldestLowestPriorityToast()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1, maxPending: 2));
        foreach (var text in new[] { "a", "b", "c", "d" }) queue.Show(text);
        Assert.Equal(2, queue.PendingCount);

        queue.Tick(100);
        Assert.Equal("c", Assert.Single(queue.Visible).Text);
    }

    [Fact]
    public void ZeroPendingStillShowsToastsWhenThereIsRoom()
    {
        var queue = new ToastQueue(Exact(maxVisible: 2, maxPending: 0));
        queue.Show("a");
        queue.Show("b");
        queue.Show("c");
        Assert.Equal(2, queue.Visible.Count);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void BlankTextIsRejected()
    {
        var queue = new ToastQueue(Exact());
        Assert.Equal(-1, queue.Enqueue("   ", ToastKind.Info));
        queue.Show("");
        Assert.Empty(queue.Visible);
        Assert.Equal(0, queue.PendingCount);

        queue.Show("  padded  ");
        Assert.Equal("padded", queue.Visible[0].Text);
    }

    [Fact]
    public void HoldUsesFixedDisplayTimeRegardlessOfLengthOrKind()
    {
        var options = new ToastOptions
        {
            FadeIn = 0,
            FadeOut = 0,
            DisplayTimeMs = 5000,
            ShortDisplayTimeMs = 2500,
            ThrottleTimeMs = 0,
        };
        Assert.Equal(5.0, Lifetime("abcd", ToastKind.Info, options), 6);
        Assert.Equal(5.0, Lifetime(new string('x', 40), ToastKind.Warning, options), 6);
    }

    [Fact]
    public void ExplicitHoldOverridesTheEstimate()
    {
        var queue = new ToastQueue(Exact());
        queue.Enqueue("long wait", ToastKind.Info, holdSeconds: 6);
        queue.Tick(0.25);
        queue.Tick(5.5);
        Assert.Equal(1.0, Assert.Single(queue.Visible).Alpha, 6);
        queue.Tick(0.5);
        queue.Tick(0.5);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void DismissFadesAVisibleToastAndDropsAPendingOne()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1));
        int first = queue.Enqueue("first", ToastKind.Info);
        int second = queue.Enqueue("second", ToastKind.Info);
        queue.Dismiss(second);
        Assert.Equal(0, queue.PendingCount);

        queue.Tick(0.25);
        queue.Dismiss(first);
        queue.Tick(0.25);
        Assert.Equal(0.5, queue.Visible[0].Alpha, 6);
        queue.Tick(0.25);
        Assert.Empty(queue.Visible);
    }

    [Fact]
    public void ClearRemovesEverything()
    {
        var queue = new ToastQueue(Exact(maxVisible: 1));
        queue.Show("a");
        queue.Show("b");
        queue.Clear();
        Assert.Empty(queue.Visible);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void KindsRankErrorsAboveInfo()
    {
        Assert.True(ToastQueue.PriorityOf(ToastKind.Error) > ToastQueue.PriorityOf(ToastKind.Warning));
        Assert.True(ToastQueue.PriorityOf(ToastKind.Warning) > ToastQueue.PriorityOf(ToastKind.Quest));
        Assert.True(ToastQueue.PriorityOf(ToastKind.Quest) > ToastQueue.PriorityOf(ToastKind.Info));
    }

    [Fact]
    public void ConstructorRejectsBadOptions()
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new ToastQueue(new ToastOptions { MaxVisible = 0 }));
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new ToastQueue(new ToastOptions { MaxPending = -1 }));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Layout;
using Xunit;





public sealed class HudCompassTests
{
    [Theory]
    [InlineData(0, -1, 0)]
    [InlineData(1, 0, 90)]
    [InlineData(0, 1, 180)]
    [InlineData(-1, 0, 270)]
    public void BearingTreatsMinusZAsNorthAndPlusXAsEast(double dx, double dz, double expected) =>
        Assert.Equal(expected, CompassModel.Bearing(dx, dz), 6);

    private static readonly CompassMarker[] None = [];

    private static CompassMarker Marker(string id, double bearing, bool pinned = false) =>
        new(id, bearing, CompassMarkerKind.Location, pinned);

    [Theory]
    [InlineData(350, 10, -20)]
    [InlineData(10, 350, 20)]
    [InlineData(0, 180, -180)]
    [InlineData(180, 0, -180)]
    [InlineData(90, 90, 0)]
    [InlineData(725, 5, 0)]
    [InlineData(-10, 10, -20)]
    public void DeltaWrapsToTheShortestSignedAngle(double bearing, double heading, double expected)
    {
        Assert.Equal(expected, CompassModel.Delta(bearing, heading), 6);
    }

    [Theory]
    [InlineData(-90, 270)]
    [InlineData(360, 0)]
    [InlineData(725, 5)]
    [InlineData(0, 0)]
    public void HeadingNormalisesIntoOneTurn(double input, double expected)
    {
        Assert.Equal(expected, CompassModel.Normalize360(input), 6);
    }

    [Theory]
    [InlineData(359.6, 0)]
    [InlineData(359.4, 359)]
    [InlineData(-0.4, 0)]
    [InlineData(90.5, 90)]
    public void WholeDegreesNeverReadsThreeSixty(double heading, int expected)
    {
        Assert.Equal(expected, CompassModel.WholeDegrees(heading));
    }

    [Theory]
    [InlineData(0, "N")]
    [InlineData(44, "NE")]
    [InlineData(350, "N")]
    [InlineData(180, "S")]
    [InlineData(225, "SW")]
    [InlineData(270, "W")]
    public void CardinalNamesTheNearestPoint(double heading, string expected)
    {
        Assert.Equal(expected, CompassModel.Cardinal(heading));
    }

    [Theory]
    [InlineData(22.5, "NE")]
    [InlineData(67.5, "E")]
    [InlineData(112.5, "SE")]
    [InlineData(157.5, "S")]
    [InlineData(202.5, "SW")]
    [InlineData(247.5, "W")]
    [InlineData(292.5, "NW")]
    [InlineData(337.5, "N")]
    public void CardinalExactBoundaryGoesToTheNextPointClockwise(double heading, string expected)
    {
        Assert.Equal(expected, CompassModel.Cardinal(heading));
    }

    [Fact]
    public void FacingNorthPutsNInTheMiddleOfAHalfTurnWindow()
    {
        var model = new CompassModel();
        model.Update(0, None);
        Assert.Equal(13, model.Ticks.Count);
        var north = model.Ticks.Single(tick => tick.Label == "N");
        Assert.Equal(0.0, north.Position, 6);
        Assert.Equal(1.0, north.Alpha, 6);
        Assert.True(north.Major);
        Assert.Contains(model.Ticks, tick => tick.Label == "E" && System.Math.Abs(tick.Position - 1) < 1e-9);
        Assert.Contains(model.Ticks, tick => tick.Label == "W" && System.Math.Abs(tick.Position + 1) < 1e-9);
    }

    [Fact]
    public void TicksWrapAroundNorth()
    {
        var model = new CompassModel();
        model.Update(350, None);
        var north = model.Ticks.Single(tick => tick.Label == "N");
        Assert.Equal(10.0 / 90, north.Position, 6);
        Assert.Contains(model.Ticks, tick => System.Math.Abs(tick.Position + 5.0 / 90) < 1e-9);
    }

    [Fact]
    public void MarkerPositionIsRelativeToHeadingAcrossTheWrap()
    {
        var model = new CompassModel();
        model.Update(355, [Marker("m", 5)]);
        var view = Assert.Single(model.Markers);
        Assert.Equal(10.0 / 90, view.Position, 6);
        Assert.False(view.Pinned);
    }

    [Fact]
    public void MarkersFadeTowardTheEdges()
    {
        var model = new CompassModel();
        model.Update(0, [Marker("mid", 0), Marker("edge", 81)]);
        Assert.Equal(1.0, model.Markers.Single(m => m.Id == "mid").Alpha, 6);
        Assert.Equal(0.4, model.Markers.Single(m => m.Id == "edge").Alpha, 6);
    }

    [Fact]
    public void UnpinnedMarkersOutOfRangeDisappearAndPinnedOnesStickToTheEdge()
    {
        var model = new CompassModel();
        model.Update(0, [Marker("a", 180), Marker("b", 120, pinned: true), Marker("c", 240, pinned: true)]);
        Assert.DoesNotContain(model.Markers, m => m.Id == "a");
        var right = model.Markers.Single(m => m.Id == "b");
        Assert.True(right.Pinned);
        Assert.Equal(1.0, right.Position, 6);
        var left = model.Markers.Single(m => m.Id == "c");
        Assert.True(left.Pinned);
        Assert.Equal(-1.0, left.Position, 6);
    }

    [Fact]
    public void HysteresisKeepsAMarkerFromFlickeringAtTheEdge()
    {
        var model = new CompassModel(180, 4);
        model.Update(0, [Marker("m", 89)]);
        Assert.Single(model.Markers);

        model.Update(0, [Marker("m", 92)]);
        var held = Assert.Single(model.Markers);
        Assert.Equal(1.0, held.Position, 6);

        model.Update(0, [Marker("m", 95)]);
        Assert.Empty(model.Markers);

        model.Update(0, [Marker("m", 92)]);
        Assert.Empty(model.Markers);

        model.Update(0, [Marker("m", 90)]);
        Assert.Single(model.Markers);
    }

    [Fact]
    public void PinnedMarkerKeepsItsSideNearTheBackOfTheCompass()
    {
        var model = new CompassModel(180, 4);
        model.Update(0, [Marker("m", 179, pinned: true)]);
        Assert.Equal(1.0, model.Markers[0].Position, 6);

        model.Update(0, [Marker("m", 181, pinned: true)]);
        Assert.Equal(1.0, model.Markers[0].Position, 6);

        model.Update(0, [Marker("m", 200, pinned: true)]);
        Assert.Equal(-1.0, model.Markers[0].Position, 6);
    }

    [Fact]
    public void NonFiniteInputIsIgnored()
    {
        var model = new CompassModel();
        model.Update(double.NaN, [Marker("bad", double.NaN), Marker("ok", 10)]);
        var view = Assert.Single(model.Markers);
        Assert.Equal("ok", view.Id);
        Assert.Equal(10.0 / 90, view.Position, 6);
    }

    [Fact]
    public void ConstructorRejectsBadSettings()
    {
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new CompassModel(0));
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new CompassModel(361));
        Assert.Throws<System.ArgumentOutOfRangeException>(() => new CompassModel(180, -1));
    }
}

public sealed class CompassMarkerFeedTests
{
    [Fact]
    public void Quest_targets_project_bearing_distance_and_door_kind()
    {
        var markers = CompassMarkerProjection.ProjectQuests(0, 0, [
            new CompassTarget("north", 0, -100, CompassMarkerKind.Objective, true),
            new CompassTarget("door", 100, 0, CompassMarkerKind.QuestDoor, true),
        ]);
        Assert.Equal(2, markers.Count);
        var north = markers.Single(m => m.Id == "north");
        Assert.Equal(0.0, north.Bearing, 6);
        Assert.Equal(100.0, north.Distance, 6);
        Assert.Equal(CompassMarkerKind.Objective, north.Kind);
        var door = markers.Single(m => m.Id == "door");
        Assert.Equal(90.0, door.Bearing, 6);
        Assert.Equal(100.0, door.Distance, 6);
        Assert.Equal(CompassMarkerKind.QuestDoor, door.Kind);
        Assert.True(door.Pinned);
    }

    [Fact]
    public void Quest_targets_are_never_distance_culled()
    {
        var markers = CompassMarkerProjection.ProjectQuests(0, 0, [
            new CompassTarget("far", 0, -100000, CompassMarkerKind.Objective, true),
        ]);
        Assert.Single(markers);
        Assert.Equal(100000.0, markers[0].Distance, 6);
    }

    [Fact]
    public void Location_markers_cull_beyond_the_gmst_range_but_quests_do_not()
    {
        var locations = new[]
        {
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("near", "Near", "location", 0, -50, Discovered: true),
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("far", "Far", "location", 0, -500, Discovered: false),
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("edge", "Edge", "location", 50, 0, Discovered: false),
        };
        var markers = CompassMarkerProjection.ProjectLocations(0, 0, locations, 100);
        Assert.Equal(["near", "edge"], markers.Select(m => m.Id).ToArray());
        Assert.Equal(CompassMarkerKind.Location, markers.Single(m => m.Id == "near").Kind);
        Assert.True(markers.Single(m => m.Id == "near").Discovered);
        var edge = markers.Single(m => m.Id == "edge");
        Assert.Equal(CompassMarkerKind.LocationUndiscovered, edge.Kind);
        Assert.False(edge.Discovered);
        Assert.Equal(90.0, edge.Bearing, 6);
        Assert.Equal(50.0, edge.Distance, 6);
    }

    [Fact]
    public void Location_markers_without_a_finite_positive_range_are_not_culled()
    {
        var locations = new[] { new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("far", "Far", "location", 0, -5000) };
        Assert.Single(CompassMarkerProjection.ProjectLocations(0, 0, locations, null));
        Assert.Single(CompassMarkerProjection.ProjectLocations(0, 0, locations, 0));
        Assert.Single(CompassMarkerProjection.ProjectLocations(0, 0, locations, double.NaN));
    }

    [Fact]
    public void Hostile_compass_range_is_the_base_plus_perception_times_the_mult()
    {
        var records = new FakeRecordReader();
        records.Add("1:gmst", "GMST", CompassMarkerProjection.HostileBaseSetting).Scalars[GmstSettings.FloatPath] = "100";
        records.Add("2:gmst", "GMST", CompassMarkerProjection.HostileMultSetting).Scalars[GmstSettings.FloatPath] = "10";
        records.Add("3:gmst", "GMST", CompassMarkerProjection.SurvivalHostileBaseSetting).Scalars[GmstSettings.FloatPath] = "50";
        records.Add("4:gmst", "GMST", CompassMarkerProjection.SurvivalHostileMultSetting).Scalars[GmstSettings.FloatPath] = "5";
        Assert.Equal(150.0, CompassMarkerProjection.HostileRange(records, 5, false)!.Value, 6);
        Assert.Equal(75.0, CompassMarkerProjection.HostileRange(records, 5, true)!.Value, 6);
        Assert.Null(CompassMarkerProjection.HostileRange(new FakeRecordReader(), 5, false));
    }

    [Fact]
    public void Gmst_range_reads_the_shipped_location_distance_setting()
    {
        var reader = new FakeRecordReader();
        reader.Add("1:gmst", "GMST", "fHUDCompassLocationMaxDist").Scalars[GmstSettings.FloatPath] = "321";
        Assert.Equal(321.0, CompassMarkerProjection.LocationRange(reader)!.Value, 6);
        Assert.Null(CompassMarkerProjection.LocationRange(new FakeRecordReader()));
    }

    [Fact]
    public void Bearing_wraps_across_north_for_projected_markers()
    {
        var west = CompassMarkerProjection.ProjectQuests(0, 0, [new CompassTarget("w", -1, -10, CompassMarkerKind.Objective, true)]).Single();
        Assert.InRange(west.Bearing, 354, 356);
        var model = new CompassModel();
        model.Update(355, [west]);
        Assert.Equal(CompassModel.Delta(west.Bearing, 355) / 90, model.Markers.Single().Position, 6);
        Assert.InRange(model.Markers.Single().Position, -0.02, 0.02);
    }

    [Fact]
    public void Kind_classification_follows_type_and_discovery()
    {
        Assert.Equal(CompassMarkerKind.Location, CompassMarker.KindOfMapMarker(new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("a", "A", "location", 0, 0, Discovered: true)));
        Assert.Equal(CompassMarkerKind.LocationUndiscovered, CompassMarker.KindOfMapMarker(new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("a", "A", "location", 0, 0, Discovered: false)));
        Assert.Equal(CompassMarkerKind.QuestDoor, CompassMarker.KindOfMapMarker(new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("a", "A", "Quest_Door", 0, 0, Discovered: false)));
        Assert.Equal(CompassMarkerKind.Objective, CompassMarker.KindOfQuestTarget(false));
        Assert.Equal(CompassMarkerKind.QuestDoor, CompassMarker.KindOfQuestTarget(true));
    }

    [Fact]
    public void Non_finite_target_positions_are_dropped()
    {
        var markers = CompassMarkerProjection.ProjectQuests(0, 0, [
            new CompassTarget("bad", double.NaN, 0, CompassMarkerKind.Objective, true),
            new CompassTarget("ok", 0, -10, CompassMarkerKind.Objective, true),
        ]);
        Assert.Single(markers);
        Assert.Equal("ok", markers[0].Id);
    }

    [Fact]
    public void Compass_view_carries_distance_discovery_and_kind_through()
    {
        var model = new CompassModel();
        var projected = CompassMarkerProjection.ProjectLocations(0, 0, [
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("vault", "Vault", "location", 30, -40, Discovered: false),
        ], null).Single();
        model.Update(0, [projected]);
        var view = model.Markers.Single();
        Assert.Equal(CompassMarkerKind.LocationUndiscovered, view.Kind);
        Assert.False(view.Discovered);
        Assert.Equal(50.0, view.Distance, 6);
    }

    [Fact]
    public void Elevation_chevrons_and_quest_distance_readout_follow_gmst_and_power_armor_rules()
    {
        var records = new FakeRecordReader();
        records.Add("1:gmst", "GMST", CompassMarkerProjection.ElevationThresholdSetting).Scalars[GmstSettings.FloatPath] = "250";
        Assert.Equal(250.0, CompassMarkerProjection.ElevationThreshold(records)!.Value, 6);
        Assert.Null(CompassMarkerProjection.ElevationThreshold(new FakeRecordReader()));
        var origin = new CompassOrigin(0, 10, 0);
        var targets = new[]
        {
            new CompassTarget("above", 0, -5, CompassMarkerKind.Objective, true) { Y = 15 },
            new CompassTarget("below", 0, -50, CompassMarkerKind.QuestDoor, true) { Y = 5 },
            new CompassTarget("far", 0, -120, CompassMarkerKind.Objective, true) { Y = 30 },
            new CompassTarget("custom", 0, -9, CompassMarkerKind.Custom, true) { Y = 25 },
            new CompassTarget("hostile", 0, -20, CompassMarkerKind.Hostile, true) { Y = 15 },
        };
        var projected = new List<CompassMarker>();
        CompassMarkerProjection.ProjectQuestsInto(origin, targets, 3.0, projected);
        var model = new CompassModel();
        model.Update(0, projected);
        var normal = new SwfBindings();
        HudCompassArt.Add(normal, model, powerArmor: false);
        var pa = new SwfBindings();
        HudCompassArt.Add(pa, model, powerArmor: true);
        var normalMarkers = normal.Sprites.Where(s => s.Template != HudCompassArt.DirectionTemplate).ToList();
        var paMarkers = pa.Sprites.Where(s => s.Template != HudCompassArt.DirectionTemplate).ToList();
        Assert.Equal(1, normalMarkers[0].Overrides![HudCompassArt.MarkerIconClip].Frame);
        Assert.Equal("07", normalMarkers[0].Overrides![HudCompassArt.DistanceField].Text);
        Assert.Equal(2, normalMarkers[1].Overrides![HudCompassArt.MarkerIconClip].Frame);
        Assert.Equal("50", normalMarkers[1].Overrides![HudCompassArt.DistanceField].Text);
        Assert.Equal(0, normalMarkers[2].Overrides![HudCompassArt.MarkerIconClip].Frame);
        Assert.Equal("", normalMarkers[2].Overrides![HudCompassArt.DistanceField].Text);
        Assert.Equal(0, normalMarkers[3].Overrides![HudCompassArt.MarkerIconClip].Frame);
        Assert.Equal("09", normalMarkers[3].Overrides![HudCompassArt.DistanceField].Text);
        Assert.Equal(1, normalMarkers[4].Overrides![HudCompassArt.MarkerIconClip].Frame);
        Assert.False(normalMarkers[4].Overrides!.ContainsKey(HudCompassArt.DistanceField));
        Assert.All(paMarkers, s => Assert.Equal(0, s.Overrides![HudCompassArt.MarkerIconClip].Frame));
        Assert.Equal("", paMarkers[0].Overrides![HudCompassArt.DistanceField].Text);
        Assert.Equal("", paMarkers[3].Overrides![HudCompassArt.DistanceField].Text);
        var repeat = new SwfBindings();
        HudCompassArt.Add(repeat, model, powerArmor: false);
        var repeatMarkers = repeat.Sprites.Where(s => s.Template != HudCompassArt.DirectionTemplate).ToList();
        Assert.Same(normalMarkers[0].Overrides, repeatMarkers[0].Overrides);
        Assert.Same(normalMarkers[4].Overrides, repeatMarkers[4].Overrides);
        var zeroThreshold = new FakeRecordReader();
        zeroThreshold.Add("2:gmst", "GMST", CompassMarkerProjection.ElevationThresholdSetting).Scalars[GmstSettings.FloatPath] = "0";
        Assert.Equal(0.0, CompassMarkerProjection.ElevationThreshold(zeroThreshold)!.Value, 6);
    }

    [Fact]
    public void Location_scale_alpha_survival_range_and_15_and_48_caps_match_gmsts()
    {
        var records = new FakeRecordReader();
        records.Add("1:gmst", "GMST", CompassMarkerProjection.LocationMaxSetting).Scalars[GmstSettings.FloatPath] = "12000";
        records.Add("2:gmst", "GMST", CompassMarkerProjection.SurvivalLocationMaxSetting).Scalars[GmstSettings.FloatPath] = "4000";
        records.Add("3:gmst", "GMST", CompassMarkerProjection.LocationMinPercentSizeSetting).Scalars[GmstSettings.FloatPath] = "50";
        records.Add("4:gmst", "GMST", CompassMarkerProjection.LocationMaxPercentSizeSetting).Scalars[GmstSettings.FloatPath] = "100";
        records.Add("5:gmst", "GMST", CompassMarkerProjection.LocationMinFadeAlphaSetting).Scalars[GmstSettings.FloatPath] = "25";
        records.Add("6:gmst", "GMST", CompassMarkerProjection.LocationFadeStartSetting).Scalars[GmstSettings.IntegerPath] = "100";
        records.Add("7:gmst", "GMST", CompassMarkerProjection.LocationFullAlphaSetting).Scalars[GmstSettings.IntegerPath] = "50";
        Assert.Equal(12000.0, CompassMarkerProjection.LocationRange(records, survival: false)!.Value, 6);
        Assert.Equal(4000.0, CompassMarkerProjection.LocationRange(records, survival: true)!.Value, 6);
        var display = CompassMarkerProjection.LocationDisplay(records);
        Assert.Equal(1.0, display.ScaleOf(0, 100), 6);
        Assert.Equal(0.5, display.ScaleOf(100, 100), 6);
        Assert.Equal(1.0, display.AlphaOf(50, 100), 6);
        Assert.Equal(0.25, display.AlphaOf(100, 100), 6);
        Assert.Equal(1.0, CompassLocationDisplay.Empty.ScaleOf(80, 100), 6);
        Assert.Equal(1.0, CompassLocationDisplay.Empty.AlphaOf(80, 100), 6);
        var many = Enumerable.Range(1, 25).Reverse()
            .Select(i => new OpenCommonwealth.Services.Ui.PipBoy.MapMarker($"loc{i}", $"Loc {i}", "location", 0, -i * 10, Discovered: true))
            .ToArray();
        var into = new List<CompassMarker>();
        CompassMarkerProjection.ProjectLocationsInto(new CompassOrigin(0, 0, 0), many, 500, display, into);
        Assert.Equal(CompassMarkerProjection.MaxLocationMarkers, into.Count);
        Assert.Equal("loc1", into[0].Id);
        Assert.Equal("loc15", into[^1].Id);
        Assert.True(into[0].Scale > into[^1].Scale);
        var state = new HudState();
        var overflow = Enumerable.Range(0, 60).Select(i => new CompassMarker($"m{i}", i % 360, CompassMarkerKind.Objective, true)).ToList();
        state.SetMarkers(overflow);
        Assert.Equal(CompassMarkerProjection.MaxHudMarkers, state.Markers.Count);
    }
}

public sealed class HudNotificationAndCrosshairParityTests
{
    [Fact]
    public void Toast_timing_uses_fo4_defaults_short_queue_pacing_and_throttle()
    {
        var defaults = new ToastOptions();
        Assert.Equal(5000, defaults.DisplayTimeMs);
        Assert.Equal(2500, defaults.ShortDisplayTimeMs);
        Assert.Equal(5000, defaults.ThrottleTimeMs);

        var ini = OpenCommonwealth.Core.Fo4IniDocument.Parse("[Interface]\nuHUDMessageThrottleTimeMS=3500\n");
        var read = ToastOptions.Read(null, ini);
        Assert.Equal(5000, read.DisplayTimeMs);
        Assert.Equal(2500, read.ShortDisplayTimeMs);
        Assert.Equal(3500, read.ThrottleTimeMs);

        var queued = new ToastQueue(new ToastOptions { MaxVisible = 1, FadeIn = 0, FadeOut = 0 });
        queued.Show("First");
        queued.Show("Second");
        queued.Tick(2.5);
        Assert.Equal("Second", Assert.Single(queued.Visible).Text);

        var throttled = new ToastQueue(new ToastOptions { FadeIn = 0, FadeOut = 0, DisplayTimeMs = 1000, ThrottleTimeMs = 5000 });
        int firstId = throttled.Enqueue("Dup", ToastKind.Info);
        Assert.True(firstId > 0);
        throttled.Dismiss(firstId);
        throttled.Tick(0.1);
        Assert.Equal(-1, throttled.Enqueue("Dup", ToastKind.Info));
        throttled.Tick(5.0);
        Assert.True(throttled.Enqueue("Dup", ToastKind.Info) > 0);
    }

    [Fact]
    public void Notification_channels_unhide_tutorial_and_prompt_alongside_messages()
    {
        var s = new HudState { Toasts = new ToastQueue(new ToastOptions { FadeIn = 0, FadeOut = 0, ThrottleTimeMs = 0 }) };
        s.Toasts.Enqueue("Press E to activate", ToastKind.Info, merge: false);
        var b = HudArt.Build(s);
        Assert.Contains(HudArt.Notifications, b.Show);
        Assert.Contains(HudNotificationsArt.TutorialText, b.Show);
        Assert.Contains(HudArt.Messages, b.Hide);
        Assert.Contains(HudNotificationsArt.PromptMessage, b.Hide);
        Assert.Equal("Press E to activate", b.Text[HudNotificationsArt.TutorialText + "/TutorialText_tf"]);

        s.Toasts.Show("Stimpak added");
        b = HudArt.Build(s);
        Assert.Contains(HudArt.Messages, b.Show);
        Assert.Contains(HudNotificationsArt.TutorialText, b.Show);
        Assert.Contains(b.Sprites, x => x.Parent == HudArt.Messages && x.Label?.Text == "Stimpak added");

        s.PromptMessage = "Press R to reload";
        b = HudArt.Build(s);
        Assert.Contains(HudNotificationsArt.PromptMessage, b.Show);
        Assert.Contains(b.Sprites, x => x.Parent == HudNotificationsArt.PromptMessage && x.Label?.Text == "Press R to reload");

        var promptOnly = new HudState { PromptMessage = "Press R to reload" };
        b = HudArt.Build(promptOnly);
        Assert.Contains(HudArt.Notifications, b.Show);
        Assert.Contains(HudNotificationsArt.PromptMessage, b.Show);
    }

    [Fact]
    public void Wide_subtitles_and_sleep_wait_menu_auto_hide_hud_elements()
    {
        var s = new HudState
        {
            Subtitles = new SubtitleQueue(t => t.Length * 10, 50, maxLines: 3),
        };
        Assert.True(s.IsShown(HudElement.Compass));
        Assert.True(s.IsShown(HudElement.Health));
        Assert.True(s.IsShown(HudElement.ActionPoints));

        s.SleepWaitMenuOpen = true;
        Assert.False(s.IsShown(HudElement.Compass));
        Assert.True(s.IsShown(HudElement.Health));
        Assert.True(s.IsShown(HudElement.ActionPoints));
        Assert.Contains(HudStagePlacement.Elements[HudElement.Compass].Path, HudArt.Build(s).Hide);

        s.SleepWaitMenuOpen = false;
        s.Subtitles.Add("one two three four five six seven", "NPC");
        Assert.True(s.IsWideSubtitleActive);
        Assert.False(s.IsShown(HudElement.Compass));
        Assert.False(s.IsShown(HudElement.Health));
        Assert.False(s.IsShown(HudElement.ActionPoints));
        var b = HudArt.Build(s);
        Assert.Contains(HudStagePlacement.Elements[HudElement.Compass].Path, b.Hide);
        Assert.Contains(HudStagePlacement.Elements[HudElement.Health].Path, b.Hide);
        Assert.Contains(HudStagePlacement.Elements[HudElement.ActionPoints].Path, b.Hide);
    }

    [Fact]
    public void Crosshair_rules_and_art_match_1p_3p_ads_mount_and_command()
    {
        Assert.Equal(CrosshairState.Hidden, HudCrosshairRules.Resolve(new CrosshairContext { FirstPerson = true, Aiming = true, RangedWeaponDrawn = true }));
        Assert.Equal(CrosshairState.Sneaking, HudCrosshairRules.Resolve(new CrosshairContext { FirstPerson = false, Aiming = true, RangedWeaponDrawn = true }));
        Assert.Equal(CrosshairState.Hidden, HudCrosshairRules.Resolve(new CrosshairContext { FirstPerson = false, OnMount = true, RangedWeaponDrawn = true }));
        Assert.Equal(CrosshairState.Default, HudCrosshairRules.Resolve(new CrosshairContext { FirstPerson = true, OnMount = true, RangedWeaponDrawn = true }));
        Assert.Equal(CrosshairState.Command, HudCrosshairRules.Resolve(new CrosshairContext { FirstPerson = true, CommandMode = true, RangedWeaponDrawn = true }));

        var s = new HudState { Crosshair = CrosshairState.Default, FirstPerson = true };
        s.Scope.Sync(new AimingOnlyScopeSource(true));
        Assert.Contains(HudStagePlacement.Elements[HudElement.Crosshair].Path, HudArt.Build(s).Hide);

        s.FirstPerson = false;
        var thirdAds = HudArt.Build(s);
        Assert.DoesNotContain(HudStagePlacement.Elements[HudElement.Crosshair].Path, thirdAds.Hide);
        Assert.Contains(thirdAds.Sprites, x => x.Template == HudArt.DotTemplate);

        s.Scope.Sync(new AimingOnlyScopeSource(false));
        s.Crosshair = CrosshairState.Command;
        Assert.Contains(HudArt.Build(s).Sprites, x => x.Template == HudArt.CommandTemplate);
    }

    private sealed class AimingOnlyScopeSource(bool aiming) : IScopeSource
    {
        public ScopeState? Current => null;
        public bool Aiming => aiming;
    }
}

public sealed class HudCombatIndicatorsTests
{
    [Fact]
    public void Crosshair_spread_expands_on_movement_and_bloom_tightens_on_ads_and_moves_all_four_arms()
    {
        var still = HudCrosshairSpread.ComputeTargetRadius(false, false, 1.5, 5.0, 0.5);
        var moving = HudCrosshairSpread.ComputeTargetRadius(false, true, 1.5, 5.0, 0.5);
        var aiming = HudCrosshairSpread.ComputeTargetRadius(true, true, 1.5, 5.0, 0.5);

        Assert.True(moving > still);
        Assert.True(aiming < still);
        Assert.Equal(HudCrosshairSpread.DefaultRadius, HudCrosshairSpread.ComputeTargetRadius(false, true, null, null, null), 6);
        Assert.Equal(HudCrosshairSpread.DefaultRadius, HudCrosshairSpread.ComputeTargetRadius(true, true, 1.5, 5.0, 0), 6);

        var hud = new HudState();
        hud.CrosshairSpread.SetTarget(31);
        hud.CrosshairSpread.AddBloom(8);
        var expanded = hud.CrosshairSpread.CurrentRadius;
        Assert.True(expanded > 31);

        var b = HudArt.Build(hud);
        var delta = expanded - HudCombatIndicatorsArt.DefaultTickRadius;
        Assert.Equal(-delta, b.Place[HudArt.CrosshairBase + "/CrosshairTicks_mc/Left"].Tx, 6);
        Assert.Equal(-delta, b.Place[HudArt.CrosshairBase + "/CrosshairTicks_mc/Up"].Ty, 6);
        Assert.Equal(delta, b.Place[HudArt.CrosshairBase + "/CrosshairTicks_mc/Right"].Tx, 6);
        Assert.Equal(delta, b.Place[HudArt.CrosshairBase + "/CrosshairTicks_mc/Down"].Ty, 6);

        hud.Tick(0.5);
        Assert.True(hud.CrosshairSpread.CurrentRadius < expanded);
        hud.CrosshairSpread.SetTarget(50);
        hud.Tick(1);
        hud.CrosshairSpread.SetTarget(HudCrosshairSpread.DefaultRadius);
        hud.CrosshairSpread.AddBloom(5);
        Assert.True(hud.CrosshairSpread.CurrentRadius >= 50);
    }

    [Fact]
    public void Directional_hit_indicator_unhides_rotates_by_bearing_and_fades_out_over_time()
    {
        Assert.Equal(0, HudDirectionalHitIndicator.RelativeBearingRadians(0, -1, 0, -5), 6);
        Assert.Equal(Math.PI / 2, HudDirectionalHitIndicator.RelativeBearingRadians(0, -1, 5, 0), 6);
        Assert.Equal(-Math.PI / 2, HudDirectionalHitIndicator.RelativeBearingRadians(0, -1, -5, 0), 6);
        Assert.Equal(Math.PI, Math.Abs(HudDirectionalHitIndicator.RelativeBearingRadians(0, -1, 0, 5)), 6);

        var hud = new HudState();
        var idle = HudArt.Build(hud);
        Assert.Contains(HudCombatIndicatorsArt.DirectionalHitBase, idle.Hide);

        hud.DirectionalHits.Record(Math.PI / 2, 1.0);
        var active = HudArt.Build(hud);
        Assert.DoesNotContain(HudCombatIndicatorsArt.DirectionalHitBase, active.Hide);
        Assert.Contains(HudCombatIndicatorsArt.DirectionalHitBase, active.Show);
        var arc = Assert.Single(active.Sprites, s => s.Template == HudCombatIndicatorsArt.DirectionalHitTemplate);
        Assert.Equal(0, arc.Rotation, 6);
        Assert.Equal(1, arc.Alpha, 6);

        hud.Tick(0.5);
        var faded = Assert.Single(HudArt.Build(hud).Sprites, s => s.Template == HudCombatIndicatorsArt.DirectionalHitTemplate);
        Assert.Equal(0.5, faded.Alpha, 6);

        hud.Tick(0.6);
        Assert.Contains(HudCombatIndicatorsArt.DirectionalHitBase, HudArt.Build(hud).Hide);
    }

    [Fact]
    public void Explosive_indicator_unhides_rotates_and_selects_matching_icon_override()
    {
        var hud = new HudState();
        Assert.Contains(HudCombatIndicatorsArt.ExplosiveBase, HudArt.Build(hud).Hide);

        hud.Explosives.Set([new ExplosiveIndicatorEntry(0, ExplosiveIndicatorKind.Grenade, 1)]);
        var b = HudArt.Build(hud);
        Assert.DoesNotContain(HudCombatIndicatorsArt.ExplosiveBase, b.Hide);
        Assert.Contains(HudCombatIndicatorsArt.ExplosiveBase, b.Show);
        var sprite = Assert.Single(b.Sprites, s => s.Template == HudCombatIndicatorsArt.ExplosiveTemplate);
        Assert.Equal(Math.PI, sprite.Rotation, 6);
        Assert.Equal(0, sprite.Overrides![HudCombatIndicatorsArt.MineIcon].Alpha);
        Assert.Equal(0, sprite.Overrides[HudCombatIndicatorsArt.CarIcon].Alpha);
        Assert.DoesNotContain(HudCombatIndicatorsArt.GrenadeIcon, sprite.Overrides.Keys);
        hud.DirectionalHits.Record(0, 1.0);
        hud.Instruments.SetGroupVisible(HudGroup.Centre, false);
        var hidden = HudArt.Build(hud);
        Assert.Contains(HudCombatIndicatorsArt.DirectionalHitBase, hidden.Hide);
        Assert.Contains(HudCombatIndicatorsArt.ExplosiveBase, hidden.Hide);
        Assert.Equal(3.5, HudExplosiveIndicatorModel.WarningRadiusMeters(3.5, true, 0, 1.0 / 70.0), 6);
        Assert.Equal(2.0, HudExplosiveIndicatorModel.WarningRadiusMeters(140.0, false, 0, 1.0 / 70.0), 6);
        Assert.Equal(5.0, HudExplosiveIndicatorModel.WarningRadiusMeters(2.0, true, 350.0, 1.0 / 70.0), 6);
    }
}

}
