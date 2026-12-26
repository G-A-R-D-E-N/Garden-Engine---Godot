using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class HouseInteractionTests
{
    private static bool Offers(IReadOnlyCollection<string> groups, string? baseType) =>
        (baseType != null && ItemPickup.ItemBaseTypes.Contains(baseType))
        || groups.Any(g => g is "furniture" or "containers" or "doors" or "teleport_doors" or "actors" or "terminals" or "activators");

    [Theory]
    [InlineData("Crib Mobile")]
    [InlineData("Washer")]
    [InlineData("Dryer")]
    public void NamedTriggerVolumeActivatorsArePickableInteractables(string baseName)
    {
        var info = new PickCandidateInfo(
            ["trigger_volumes", "activators"],
            "Activator",
            baseName,
            null,
            IsTriggerVolume: true,
            IsDisabled: false,
            IsParentActivateOnly: false,
            CanCarry: false);

        Assert.True(InteractionPickPolicy.IsPickableArea(info));
        Assert.Equal(PickTier.Interactable, InteractionPickPolicy.Classify(info, Offers));
    }

    [Theory]
    [InlineData("AcousticSpace", "trigger_volumes", "")]
    [InlineData("Activator", "trigger_volumes,activators", "")]
    [InlineData("Activator", "trigger_volumes,activators", "   ")]
    public void UnnamedOrNonActivatorTriggerVolumesAreIgnored(string baseType, string groupsCsv, string baseName)
    {
        var info = new PickCandidateInfo(
            groupsCsv.Split(','),
            baseType,
            baseName,
            null,
            IsTriggerVolume: true,
            IsDisabled: false,
            IsParentActivateOnly: false,
            CanCarry: false);

        Assert.False(InteractionPickPolicy.IsPickableArea(info));
        Assert.Equal(PickTier.Ignore, InteractionPickPolicy.Classify(info, Offers));
    }

    [Theory]
    [InlineData("Activator", "activators")]
    [InlineData("Container", "containers")]
    public void UnnamedDecorativeActivatorsAndContainersAreSilentAndIgnored(string baseType, string group)
    {
        var info = new PickCandidateInfo(
            [group],
            baseType,
            "",
            null,
            IsTriggerVolume: false,
            IsDisabled: false,
            IsParentActivateOnly: false,
            CanCarry: false);

        Assert.True(InteractionPickPolicy.IsSilentUnnamed([group], baseType, "", null));
        Assert.Equal(PickTier.Ignore, InteractionPickPolicy.Classify(info, Offers));
    }

    [Fact]
    public void UnnamedActivatorWithExplicitActivateTextRemainsInteractable()
    {
        var info = new PickCandidateInfo(
            ["activators"],
            "Activator",
            "",
            "Spin",
            IsTriggerVolume: false,
            IsDisabled: false,
            IsParentActivateOnly: false,
            CanCarry: false);

        Assert.False(InteractionPickPolicy.IsSilentUnnamed(["activators"], "Activator", "", "Spin"));
        Assert.Equal(PickTier.Interactable, InteractionPickPolicy.Classify(info, Offers));
    }

    [Theory]
    [InlineData("Activator", "activators", "Shaun")]
    [InlineData("Activator", "activators", "You're SPECIAL!")]
    [InlineData("Activator", "activators", "Grognak Comic")]
    [InlineData("Activator", "activators", "Coffee Cup")]
    [InlineData("Activator", "activators", "Holotape Player")]
    [InlineData("Door", "doors", "Refrigerator")]
    [InlineData("Furniture", "furniture", "Stool")]
    [InlineData("Npc", "actors", "Codsworth")]
    [InlineData("Npc", "actors", "")]
    [InlineData("Book", "movable", "You're SPECIAL!")]
    [InlineData("Holotape", "movable", "Hi Honey!")]
    public void NamedHouseObjectsAndActorsClassifyAsInteractable(string baseType, string group, string baseName)
    {
        var info = new PickCandidateInfo(
            [group],
            baseType,
            baseName,
            null,
            IsTriggerVolume: false,
            IsDisabled: false,
            IsParentActivateOnly: false,
            CanCarry: false);

        Assert.Equal(PickTier.Interactable, InteractionPickPolicy.Classify(info, Offers));
    }

    [Fact]
    public void DisabledOrParentActivateOnlyObjectsAreIgnored()
    {
        var disabledCoffeePot = new PickCandidateInfo(
            ["initially_disabled", "activators"],
            "Activator",
            "Coffee Pot",
            null,
            IsTriggerVolume: false,
            IsDisabled: true,
            IsParentActivateOnly: false,
            CanCarry: false);

        var parentOnly = disabledCoffeePot with { IsDisabled = false, IsParentActivateOnly = true };

        Assert.Equal(PickTier.Ignore, InteractionPickPolicy.Classify(disabledCoffeePot, Offers));
        Assert.Equal(PickTier.Ignore, InteractionPickPolicy.Classify(parentOnly, Offers));
    }

    [Fact]
    public void PreferAreaOverBodyPrefersTriggerActivatorOverStaticOrUnnamedContainer()
    {
        Assert.True(InteractionPickPolicy.PreferAreaOverBody(1.4, 1.2, PickTier.Ignore));
        Assert.False(InteractionPickPolicy.PreferAreaOverBody(1.4, 1.2, PickTier.Ignore, sameTarget: false));
        Assert.True(InteractionPickPolicy.PreferAreaOverBody(1.21, 1.2, PickTier.Ignore, sameTarget: false));
        Assert.True(InteractionPickPolicy.PreferAreaOverBody(1.4, null, PickTier.Ignore));
        Assert.True(InteractionPickPolicy.PreferAreaOverBody(1.1, 1.5, PickTier.Interactable));
        Assert.False(InteractionPickPolicy.PreferAreaOverBody(1.6, 1.2, PickTier.Interactable));
        Assert.True(InteractionPickPolicy.IsSilentUnnamed(["furniture"], "Furniture", "", null));
        Assert.False(InteractionPickPolicy.IsSilentUnnamed(["furniture"], "Furniture", "Bed", null));
    }

    [Fact]
    public void SelectBestFindsConeInteractableWhenCenterRayHitsStaticOrCarryable()
    {
        var best = InteractionPickPolicy.SelectBest(
        [
            new PickHit<string>("Res01PlayerHouseInterior", PickTier.Ignore, IsCenterRay: true, Distance: 1.0),
            new PickHit<string>("SanctACT_BabyBook01", PickTier.Interactable, IsCenterRay: false, Distance: 1.4),
            new PickHit<string>("SanctACT_GrognakMar", PickTier.Interactable, IsCenterRay: false, Distance: 1.2),
        ]);

        Assert.Equal("SanctACT_GrognakMar", best);
    }

    [Fact]
    public void ShouldRunAimPickRespectsUrgentMovingAndStationaryCadence()
    {
        for (int tick = 0; tick < 12; tick++)
        {
            Assert.True(InteractionPickPolicy.ShouldRunAimPick(urgent: true, moved: false, tick));
            Assert.Equal((tick & 1) == 0, InteractionPickPolicy.ShouldRunAimPick(urgent: false, moved: true, tick));
            Assert.Equal((tick % 6) == 0, InteractionPickPolicy.ShouldRunAimPick(urgent: false, moved: false, tick));
        }
    }

    [Fact]
    public void RecordSkippedAreaCarriesExclusionsAcrossConeRaysAndResetsOnNewPick()
    {
        var exclude = new List<int> { 999 };
        bool usingAreaExclude = false;

        InteractionPickPolicy.RecordSkippedArea(areaId: 101, playerId: 1, exclude, ref usingAreaExclude);
        Assert.True(usingAreaExclude);
        Assert.Equal([1, 101], exclude);

        InteractionPickPolicy.RecordSkippedArea(areaId: 202, playerId: 1, exclude, ref usingAreaExclude);
        Assert.Equal([1, 101, 202], exclude);

        usingAreaExclude = false;
        InteractionPickPolicy.RecordSkippedArea(areaId: 303, playerId: 1, exclude, ref usingAreaExclude);
        Assert.Equal([1, 303], exclude);
    }

    [Fact]
    public void SelectBestPrefersCenterInteractableAndFallsBackToCenterCarryable()
    {
        var centerWins = InteractionPickPolicy.SelectBest(
        [
            new PickHit<string>("MQ101BabyActivatorREF", PickTier.Interactable, IsCenterRay: true, Distance: 1.5),
            new PickHit<string>("MQ101CribMobileActivator", PickTier.Interactable, IsCenterRay: false, Distance: 1.0),
        ]);
        Assert.Equal("MQ101BabyActivatorREF", centerWins);

        var carryFallback = InteractionPickPolicy.SelectBest(
        [
            new PickHit<string>("Vault_VaultSuitBox", PickTier.Carryable, IsCenterRay: true, Distance: 1.1),
            new PickHit<string>("Res01PlayerHouseInterior", PickTier.Ignore, IsCenterRay: false, Distance: 0.9),
        ]);
        Assert.Equal("Vault_VaultSuitBox", carryFallback);

        var nothing = InteractionPickPolicy.SelectBest(
        [
            new PickHit<string>("Res01PlayerHouseInterior", PickTier.Ignore, IsCenterRay: true, Distance: 0.8),
        ]);
        Assert.Null(nothing);
    }
}

public sealed class FurnitureStateFlowTests
{
    [Fact]
    public void FurnitureOccupancy_reserves_syncs_releases_and_evicts_cleanly()
    {
        var table = new OpenCommonwealth.Services.FurnitureOccupancy();
        int evictedA = 0;
        int evictedB = 0;
        int synced = 0;

        Assert.True(table.TryReserve(100UL, 0, 1UL, () => evictedA++));
        Assert.False(table.TryReserve(100UL, 0, 2UL));
        Assert.True(table.TryReserve(100UL, 1, 2UL, () => evictedB++));
        Assert.Equal(2, table.Count);
        Assert.Equal(1, table.HeldBy(1UL));

        table.JoinSync(100UL, 2, 1UL, () => synced++);
        Assert.Equal(0, synced);
        table.JoinSync(100UL, 2, 2UL, () => synced++);
        Assert.Equal(2, synced);

        table.Evict(100UL);
        Assert.Equal(0, table.Count);
        Assert.Equal(1, evictedA);
        Assert.Equal(1, evictedB);
        Assert.True(table.IsFree(100UL, 0, 3UL));
    }

    [Fact]
    public void FurnitureSequence_and_PlayerSeatFlow_transition_enter_pose_sync_and_exit()
    {
        var clips = new OpenCommonwealth.Services.FurnitureClips("enter.hkx", "pose.hkx", "exit.hkx", "quick.hkx", "sync.hkx");
        var seq = new OpenCommonwealth.Services.FurnitureSequence();
        var flow = new OpenCommonwealth.Services.PlayerSeatFlow();
        flow.Begin();

        seq.Begin(clips);
        Assert.Equal(OpenCommonwealth.Services.FurnitureState.Entering, seq.State);
        Assert.Equal("enter.hkx", seq.Current);
        Assert.False(seq.Loop);

        seq.Finished();
        Assert.Equal(OpenCommonwealth.Services.FurnitureState.Posed, seq.State);
        Assert.Equal("pose.hkx", seq.Current);
        Assert.True(seq.Loop);

        Assert.True(seq.StartSync());
        Assert.Equal("sync.hkx", seq.Current);
        Assert.False(seq.Loop);
        seq.Finished();
        Assert.Equal("pose.hkx", seq.Current);

        Assert.True(flow.Hold(seq.State, () => { seq.RequestExit(quick: true); return seq.State; }));
        Assert.Equal(OpenCommonwealth.Services.FurnitureState.Exiting, seq.State);
        Assert.Equal("quick.hkx", seq.Current);
        Assert.Equal(OpenCommonwealth.Services.SeatTick.Idle, flow.Tick(seq.State, seated: true));

        seq.Finished();
        Assert.Equal(OpenCommonwealth.Services.FurnitureState.None, seq.State);
        Assert.Equal(OpenCommonwealth.Services.SeatTick.Complete, flow.Tick(seq.State, seated: false));
    }
}

public sealed class ActivationPromptBlockTests
{
    [Fact]
    public void ActivationPrompt_lives_in_OpenCw_Simulation_and_resolves_prompts_and_hold_progress()
    {
        Assert.Equal("OpenCw.Simulation", typeof(OpenCommonwealth.Services.ActivationPrompt).Assembly.GetName().Name);

        var sit = OpenCommonwealth.Services.ActivationPrompt.For(["furniture"], "Chair", "node", OpenCommonwealth.Services.FurnitureUse.Sit);
        Assert.Equal("Chair", sit.Target);
        Assert.Equal("Sit", sit.Verb);
        Assert.Equal("sit", sit.Icon);

        var lockedDoor = OpenCommonwealth.Services.ActivationPrompt.For(
            ["doors"],
            "Metal Door",
            "node",
            OpenCommonwealth.Services.FurnitureUse.None,
            new OpenCommonwealth.Services.ActivationPromptContext(Lock: OpenCommonwealth.Services.PromptLock.Pickable));
        Assert.NotNull(lockedDoor);
        Assert.Equal("Locked", lockedDoor!.Value.Notice);
        Assert.Equal("lock", lockedDoor.Value.Icon);

        Assert.Equal("", OpenCommonwealth.Services.ActivationNotice.ForBlocked(hidesText: true));
        Assert.Equal(OpenCommonwealth.Services.ActivationNotice.Blocked, OpenCommonwealth.Services.ActivationNotice.ForBlocked(hidesText: false));
        Assert.Equal(0.0, OpenCommonwealth.Services.ActivationHold.Progress(0.10, 0.5, true), 5);
        Assert.Equal(0.5, OpenCommonwealth.Services.ActivationHold.Progress(0.25, 0.5, true), 5);
        Assert.Equal(0.0, OpenCommonwealth.Services.ActivationHold.Progress(0.25, 0.5, false), 5);
    }
}
