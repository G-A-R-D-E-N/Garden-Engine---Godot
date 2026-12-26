using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SquadTests
{
    private sealed class FakeVehicleAdapter : ISquadVehicleAdapter
    {
        private readonly List<SquadVehicleSeat> _seats;
        private readonly Dictionary<int, string?> _occupants = new();

        public FakeVehicleAdapter(string mountKey, bool isVertibird, IEnumerable<SquadVehicleSeat> seats)
        {
            MountKey = mountKey;
            IsVertibird = isVertibird;
            _seats = seats.ToList();
        }

        public string MountKey { get; }
        public bool IsVertibird { get; }

        public IReadOnlyList<SquadVehicleSeat> GetSeats() =>
            _seats.Select(s => s with { IsOccupied = _occupants.ContainsKey(s.SeatIndex) && !string.IsNullOrEmpty(_occupants[s.SeatIndex]) }).ToArray();

        public string? OccupantKeyOf(int seatIndex) => _occupants.GetValueOrDefault(seatIndex);

        public void SetSeatOccupant(int seatIndex, string? npcRefKey) => _occupants[seatIndex] = npcRefKey;
    }

    private static SquadRoster CreateRoster(SquadConfig? config = null) =>
        new(new CompanionRoster(), SquadOwner.Local) { Config = config ?? SquadConfig.Default };

    [Fact]
    public void Recruit_EnforcesDefaultCap_KeepsDogmeatFree_AndSyncsLeaderToLegacyRoster()
    {
        var legacy = new CompanionRoster();
        var roster = new SquadRoster(legacy, SquadOwner.Local);

        Assert.Equal(SquadRecruitOutcome.RecruitedAsLeader,
            roster.Recruit(new SquadRecruitRequest("piper", "base_piper", "Piper", SquadOwner.Local)));
        Assert.Equal("piper", legacy.Current?.RefKey);

        for (var i = 1; i <= SquadConfig.DefaultMaxExtraAllies; i++)
        {
            Assert.Equal(SquadRecruitOutcome.RecruitedAsAlly,
                roster.Recruit(new SquadRecruitRequest($"ally{i}", $"base_{i}", $"Ally {i}", SquadOwner.Local)));
        }

        // Full at 1 Leader + 5 extra Allies.
        Assert.Equal(SquadRecruitOutcome.CapacityFull,
            roster.Recruit(new SquadRecruitRequest("ally6", "base_6", "Ally 6", SquadOwner.Local)));

        // Dogmeat never takes a slot even when squad is full.
        Assert.Equal(SquadRecruitOutcome.RecruitedAsFreeDogmeat,
            roster.Recruit(new SquadRecruitRequest("dogmeat", "base_dog", "Dogmeat", SquadOwner.Local, IsDogmeat: true)));
        Assert.Equal(SquadConfig.DefaultMaxExtraAllies, roster.ExtraSlotCount(SquadOwner.Local));
        Assert.Equal("piper", legacy.Current?.RefKey);

        // Promoting Ally 2 swaps the vanilla Leader alias without dismissing Piper.
        Assert.True(roster.PromoteLeader("ally2", SquadOwner.Local));
        Assert.Equal("ally2", legacy.Current?.RefKey);
        Assert.Equal(SquadRole.Leader, roster.Find("ally2")!.Role);
        Assert.Equal(SquadRole.Ally, roster.Find("piper")!.Role);
    }

    [Fact]
    public void Recruit_SupportsEightPlusAndUnlimitedAndHudOnlyMode()
    {
        var eightCap = CreateRoster(new SquadConfig { MaxExtraAllies = 8 });
        Assert.Equal(SquadRecruitOutcome.RecruitedAsLeader,
            eightCap.Recruit(new SquadRecruitRequest("lead", "b", "Lead", SquadOwner.Local)));
        for (var i = 1; i <= 8; i++)
            Assert.Equal(SquadRecruitOutcome.RecruitedAsAlly,
                eightCap.Recruit(new SquadRecruitRequest($"m{i}", "b", $"M{i}", SquadOwner.Local)));
        Assert.Equal(SquadRecruitOutcome.CapacityFull,
            eightCap.Recruit(new SquadRecruitRequest("m9", "b", "M9", SquadOwner.Local)));

        var unlimited = CreateRoster(new SquadConfig { UnlimitedSquad = true });
        unlimited.Recruit(new SquadRecruitRequest("lead", "b", "Lead", SquadOwner.Local));
        for (var i = 1; i <= 15; i++)
            Assert.Equal(SquadRecruitOutcome.RecruitedAsAlly,
                unlimited.Recruit(new SquadRecruitRequest($"u{i}", "b", $"U{i}", SquadOwner.Local)));
        Assert.Equal(16, unlimited.Count);

        var hudOnly = CreateRoster(new SquadConfig { MultiCompanionEnabled = false });
        Assert.Equal(SquadRecruitOutcome.RecruitedAsLeader,
            hudOnly.Recruit(new SquadRecruitRequest("solo", "b", "Solo", SquadOwner.Local)));
        Assert.Equal(SquadRecruitOutcome.CapacityFull,
            hudOnly.Recruit(new SquadRecruitRequest("extra", "b", "Extra", SquadOwner.Local)));
    }

    [Fact]
    public void OwnershipPolicy_IsolatesCoOpPeers_AndReleasesOnDisconnect()
    {
        var peerA = new SquadOwner(1u, 1u);
        var peerB = new SquadOwner(2u, 2u);
        var roster = new SquadRoster(new CompanionRoster(), peerA);

        roster.Recruit(new SquadRecruitRequest("piper", "b", "Piper", peerA));
        roster.Recruit(new SquadRecruitRequest("preston", "b", "Preston", peerB));

        // Peer B cannot claim Piper or dismiss/promote Peer A's squadmate.
        Assert.Equal(SquadRecruitOutcome.UnauthorizedOwner,
            roster.Recruit(new SquadRecruitRequest("piper", "b", "Piper", peerB), callerIsHostAuthority: false));
        Assert.False(roster.Dismiss("piper", peerB, callerIsHostAuthority: false));
        Assert.False(roster.PromoteLeader("piper", peerB, callerIsHostAuthority: false));
        Assert.False(roster.ApplyCommand(new SquadCommandRequest(peerB, false, SquadTacticalOrder.Hold, MemberRefKey: "piper")));

        // SharedWorld alias belongs only to host's primary Leader.
        Assert.True(SquadOwnershipPolicy.ShouldHoldVanillaQuestAlias(roster.Find("piper")!, isSharedWorldCoOp: true, hostOwner: peerA));
        Assert.False(SquadOwnershipPolicy.ShouldHoldVanillaQuestAlias(roster.Find("preston")!, isSharedWorldCoOp: true, hostOwner: peerA));

        // Disconnect cleanup releases only Peer B's members.
        Assert.Equal(1, roster.ReleaseAllForOwner(peerB));
        Assert.Null(roster.Find("preston"));
        Assert.NotNull(roster.Find("piper"));
    }

    [Fact]
    public void DoorwayYield_PushesBlockingAllyBehindPlayerInNarrowCorridor()
    {
        var result = SquadDoorwayYield.Evaluate(new DoorwayYieldQuery(
            PlayerPosition: Vector3.Zero,
            PlayerForward: new Vector3(0f, 0f, -1f),
            SelfPosition: new Vector3(0.1f, 0f, -1.0f),
            SelfRadiusMeters: 0.45f,
            SlotIndex: 0,
            SquadCount: 3,
            PlayerMovingTowardSelf: true,
            NarrowSpaceDetected: true));

        Assert.True(result.ShouldYield);
        Assert.True(result.AdjustedGoal.Z > 0f);
        Assert.True(result.PriorityBoost > 1f);

        var wedge = SquadDoorwayYield.FormationOffset(SquadFormation.Wedge, 0, 4, 0f);
        var column = SquadDoorwayYield.FormationOffset(SquadFormation.Column, 1, 4, 0f);
        var flanks = SquadDoorwayYield.ComputeFlankPositions(new Vector3(0f, 0f, -10f), Vector3.Zero, 3);
        Assert.True(wedge.Z > 0f);
        Assert.True(column.Z > wedge.Z);
        Assert.Equal(3, flanks.Count);
    }

    [Fact]
    public void ReviveCoordinator_AssignsNearestHealthyRescuerAtomically_AndRespectsRepairKits()
    {
        var coord = new SquadReviveCoordinator();
        var candidates = new[]
        {
            new SquadReviveCandidate("downed", new Vector3(0f, 0f, 0f), IsDowned: true, NeedsRepairKit: false, InVehicle: false, IsAlive: true, 0, 0),
            new SquadReviveCandidate("far", new Vector3(18f, 0f, 0f), IsDowned: false, NeedsRepairKit: false, InVehicle: false, IsAlive: true, 2, 0),
            new SquadReviveCandidate("near", new Vector3(4f, 0f, 0f), IsDowned: false, NeedsRepairKit: false, InVehicle: false, IsAlive: true, 1, 0),
            new SquadReviveCandidate("robotDown", new Vector3(2f, 0f, 0f), IsDowned: true, NeedsRepairKit: true, InVehicle: false, IsAlive: true, 0, 0),
        };

        var assigned = coord.UpdateAssignments(candidates, playerStimpaks: 0, playerRepairKits: 1, autoReviveEnabled: true, nowSeconds: 10.0);
        Assert.Equal(2, assigned.Count);
        Assert.Equal("near", coord.AssignmentForDowned("downed")?.RescuerRefKey);
        Assert.Equal("far", coord.AssignmentForDowned("robotDown")?.RescuerRefKey);
        Assert.True(coord.AssignmentForDowned("robotDown")!.UsesRepairKit);

        // Re-running must not double-assign the same downed member.
        var second = coord.UpdateAssignments(candidates, playerStimpaks: 2, playerRepairKits: 2, autoReviveEnabled: true, nowSeconds: 11.0);
        Assert.Empty(second);

        Assert.True(SquadReviveCoordinator.CanCompleteRevive(new Vector3(1.5f, 0f, 0f), Vector3.Zero));
        coord.Complete("downed");
        Assert.Null(coord.AssignmentForDowned("downed"));
    }

    [Fact]
    public void TacticalPlanner_HandlesRevive_Focus_Flank_Stealth_Hold_AndScavenge()
    {
        var members = new[]
        {
            new SquadMemberEntry("rescuer", "b", "R", SquadRole.Leader, SquadOwner.Local, false, SquadPortraitKind.Human),
            new SquadMemberEntry("flanker", "b", "F", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human,
                Order: SquadTacticalOrder.Flank, Engagement: SquadEngagementMode.Aggressive, TargetRefKey: "raider1"),
            new SquadMemberEntry("stealth", "b", "S", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human,
                Order: SquadTacticalOrder.Stealth),
            new SquadMemberEntry("looter", "b", "L", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Dog,
                Order: SquadTacticalOrder.Scavenge),
            new SquadMemberEntry("downed", "b", "D", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human,
                Telemetry: SquadMemberTelemetry.Empty with { IsDowned = true }),
        };

        var ctx = new SquadTickContext(
            PlayerPosition: Vector3.Zero,
            PlayerYawRadians: 0f,
            PlayerMoving: false,
            PlayerSneaking: false,
            NarrowSpaceDetected: false,
            Formation: SquadFormation.Wedge,
            Config: SquadConfig.Default,
            MemberPositions: new Dictionary<string, Vector3>
            {
                ["rescuer"] = new(1f, 0f, 2f),
                ["flanker"] = new(-2f, 0f, 0f),
                ["stealth"] = new(2f, 0f, 2f),
                ["looter"] = new(0f, 0f, 1f),
                ["downed"] = new(4f, 0f, 0f),
            },
            HostilePositions: new Dictionary<string, Vector3> { ["raider1"] = new(0f, 0f, -12f) },
            LootPositions: new Dictionary<string, Vector3> { ["item1"] = new(3f, 0f, -3f) },
            ReviveAssignments: [new SquadReviveAssignment("rescuer", "downed", false, 0.0)]);

        var dirs = SquadTacticalPlanner.PlanTick(members, ctx).ToDictionary(d => d.RefKey);
        Assert.Equal(SquadActionKind.ReviveAlly, dirs["rescuer"].Action);
        Assert.True(dirs["rescuer"].HoldFire);
        Assert.Equal(SquadActionKind.MoveTo, dirs["flanker"].Action);
        Assert.True(dirs["flanker"].ShouldRun);
        Assert.Equal(SquadActionKind.StealthFollow, dirs["stealth"].Action);
        Assert.True(dirs["stealth"].HoldFire);
        Assert.Equal(SquadActionKind.ScavengeTarget, dirs["looter"].Action);
        Assert.Equal("item1", dirs["looter"].TargetRefKey);
        Assert.Equal(SquadActionKind.HoldPosition, dirs["downed"].Action);
    }

    [Fact]
    public void AffinityAndPerks_PropagatesLikesDislikes_ScalesAllies_AndDiffsSharedPerks()
    {
        var store = new CompanionAffinityStore();
        store.RegisterProfile("piper", new CompanionAffinityProfile(
            new Dictionary<string, AffinityReaction> { [CompanionAffinityStore.EventLockpick] = AffinityReaction.Like },
            IdolizedPerkId: "perk_piper"));
        store.RegisterProfile("strong", new CompanionAffinityProfile(
            new Dictionary<string, AffinityReaction> { [CompanionAffinityStore.EventLockpick] = AffinityReaction.Dislike },
            IdolizedPerkId: "perk_strong"));

        var roster = CreateRoster(new SquadConfig { SharedAffinityEnabled = true, AllyAffinityMultiplier = 0.5, PerkSharingEnabled = true });
        roster.Recruit(new SquadRecruitRequest("piper", "b", "Piper", SquadOwner.Local, SharedPerkId: "perk_piper"));
        roster.Recruit(new SquadRecruitRequest("strong", "b", "Strong", SquadOwner.Local, SharedPerkId: "perk_strong"));

        var results = SquadAffinityAndPerks.PropagateAffinityEvent(
            roster, store, SquadOwner.Local, CompanionAffinityStore.EventLockpick, nowGameHours: 5.0);
        Assert.Equal(2, results.Count);
        Assert.Equal(CompanionAffinityStore.DefaultLikeDelta, store.GetAffinity("piper"));
        Assert.Equal(CompanionAffinityStore.DefaultDislikeDelta * 0.5, store.GetAffinity("strong"));

        var active = SquadAffinityAndPerks.ComputeActiveSharedPerks(roster.Members, roster.Config);
        var diff = SquadAffinityAndPerks.ReconcileSharedPerks(["perk_old", "perk_piper"], active);
        Assert.Equal(["perk_strong"], diff.AddedPerks);
        Assert.Equal(["perk_old"], diff.RemovedPerks);
    }

    [Fact]
    public void LoadoutService_PlansMedicalAndAmmoTopUp()
    {
        var members = new[]
        {
            new SquadLoadoutSnapshot("a1", "Piper", "10mm", "ammo_10mm", 20, StimpakCount: 1, RepairKitCount: 0, 50f, 150f, false),
            new SquadLoadoutSnapshot("r1", "Codsworth", "Saw", null, -1, StimpakCount: 0, RepairKitCount: 0, 40f, 200f, true),
        };

        var medOps = SquadLoadoutService.PlanMedicalDistribution(members, playerStimpaks: 10, playerRepairKits: 5, "stimpak", "kit");
        Assert.Equal(2, medOps.Count);
        Assert.Equal(2, medOps[0].Count);
        Assert.Equal("kit", medOps[1].ItemKey);

        var ammoOps = SquadLoadoutService.PlanAmmoTopUp(members, new Dictionary<string, int> { ["ammo_10mm"] = 100 });
        Assert.Single(ammoOps);
        Assert.Equal(40, ammoOps[0].Count);
        Assert.Contains("STIM:1", SquadLoadoutService.FormatSummaryLine(members[0]));
    }

    [Fact]
    public void VehicleBoarding_PrioritizesGunnerSeats_UsesNpcPrefix_AndDismountsCleanly()
    {
        var roster = CreateRoster();
        roster.Recruit(new SquadRecruitRequest("piper", "b", "Piper", SquadOwner.Local));
        roster.Recruit(new SquadRecruitRequest("dan", "b", "Danse", SquadOwner.Local));
        roster.ApplyCommand(new SquadCommandRequest(SquadOwner.Local, true, SquadTacticalOrder.Follow, MemberRefKey: "dan", Engagement: SquadEngagementMode.Aggressive));
        roster.Recruit(new SquadRecruitRequest("dogmeat", "b", "Dogmeat", SquadOwner.Local, IsDogmeat: true));

        var vehicle = new FakeVehicleAdapter("vertibird_01", isVertibird: true,
        [
            new SquadVehicleSeat(0, SquadVehicleSeatRole.Driver, Vector3.Zero, false, false),
            new SquadVehicleSeat(1, SquadVehicleSeatRole.CoPilot, new Vector3(1f, 0f, 0f), false, false),
            new SquadVehicleSeat(2, SquadVehicleSeatRole.Gunner, new Vector3(-1f, 0f, -1f), true, false),
            new SquadVehicleSeat(3, SquadVehicleSeatRole.Passenger, new Vector3(1f, 0f, -1f), false, false),
        ]);
        var mountState = new ActorMountState();

        var boarded = SquadVehicleBoarding.BoardSquad(roster, SquadOwner.Local, vehicle, mountState, nowSeconds: 1.0);
        Assert.Equal(3, boarded.Count);
        Assert.Equal("npc:dan", vehicle.OccupantKeyOf(2)); // Aggressive takes gunner seat.
        Assert.Equal("npc:piper", vehicle.OccupantKeyOf(1)); // Leader takes co-pilot.
        Assert.Equal("npc:dogmeat", vehicle.OccupantKeyOf(3)); // Dogmeat takes passenger.
        Assert.True(mountState.IsRidingMount("dan"));

        var exited = SquadVehicleBoarding.DismountSquad(roster, SquadOwner.Local, "vertibird_01", vehicle, mountState);
        Assert.Equal(3, exited);
        Assert.False(mountState.IsRidingMount("dan"));
        Assert.Null(vehicle.OccupantKeyOf(2));
    }

    [Fact]
    public void SaveSection_RoundTripsFullSquadAndRejectsCorruptPayload()
    {
        var roster = CreateRoster();
        roster.Recruit(new SquadRecruitRequest("piper", "base_p", "Piper", SquadOwner.Local, SharedPerkId: "perk_p", InitialAffinity: 450.0));
        roster.Recruit(new SquadRecruitRequest("dogmeat", "base_d", "Dogmeat", SquadOwner.Local, IsDogmeat: true));
        roster.ApplyCommand(new SquadCommandRequest(SquadOwner.Local, true, SquadTacticalOrder.Flank, MemberRefKey: "piper", Destination: new Vector3(3f, 1f, -5f), Formation: SquadFormation.Spread));
        roster.SetVehicleSeat("dogmeat", "car_1", 1, SquadVehicleSeatRole.Passenger);
        roster.SetDisallowed("bad_npc", true);

        var sections = SquadSaveSection.Write(roster);
        Assert.True(sections.ContainsKey(SquadSaveSection.SectionName));

        var restored = CreateRoster();
        SquadSaveSection.Apply(sections, restored);
        Assert.Equal(2, restored.Count);
        Assert.Equal(SquadFormation.Spread, restored.Formation);
        Assert.True(restored.IsDisallowed("bad_npc"));
        Assert.Equal(450.0, restored.Find("piper")!.Affinity);
        Assert.Equal(SquadTacticalOrder.Flank, restored.Find("piper")!.Order);
        Assert.Equal("car_1", restored.Find("dogmeat")!.VehicleMountKey);
        Assert.Equal(1, restored.Find("dogmeat")!.VehicleSeatIndex);

        var bad = new Dictionary<string, byte[]> { [SquadSaveSection.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":99}") };
        Assert.Throws<FormatException>(() => SquadSaveSection.Apply(bad, restored));
    }
}
