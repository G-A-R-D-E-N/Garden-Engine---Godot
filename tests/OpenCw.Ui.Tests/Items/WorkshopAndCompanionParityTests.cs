using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class WorkshopAndCompanionParityTests
{
    [Fact]
    public void Artillery_smoke_classifies_and_plans_salvo_from_manned_owned_piece()
    {
        Assert.True(ArtilleryClassifier.IsArtillerySmokeGrenade("MinutemenArtillerySmokeGrenade"));
        Assert.True(ArtilleryClassifier.IsArtilleryPiece("WorkshopArtillery", "Artillery Piece"));
        Assert.False(ArtilleryClassifier.IsArtillerySmokeGrenade("FragGrenade"));

        var pieces = new[]
        {
            new ArtilleryPieceState("p-unmanned", "s-1", 0, 0, 0, Assigned: false),
            new ArtilleryPieceState("p-too-close", "s-1", 10, 0, 0, Assigned: true),
            new ArtilleryPieceState("p-enemy", "s-enemy", 120, 0, 0, Assigned: true),
            new ArtilleryPieceState("p-good", "s-1", 150, 0, 0, Assigned: true),
        };
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "s-1" };
        var plan = ArtilleryPlanner.TryPlanBarrage(0, 0, 0, nowSeconds: 10.0, pieces, owned, salvoCount: 4, initialDelaySeconds: 5.0, intervalSeconds: 2.0, flightSeconds: 3.0, seed: 42);

        Assert.NotNull(plan);
        Assert.Equal("p-good", plan!.PieceId);
        Assert.Equal("s-1", plan.SettlementId);
        Assert.Equal(4, plan.Shells.Count);
        Assert.All(plan.Shells, s => Assert.Equal(ArtilleryConstants.DefaultDamage, s.Damage));

        var scheduler = new ArtilleryBarrageScheduler();
        scheduler.Schedule(plan);
        Assert.Equal(4, scheduler.ActiveCount);
        Assert.Empty(scheduler.CollectDueImpacts(17.9));
        var first = scheduler.CollectDueImpacts(18.0);
        Assert.Single(first);
        Assert.Equal(3, scheduler.ActiveCount);
        Assert.Equal(3, scheduler.CollectDueImpacts(100.0).Count);
        Assert.Equal(0, scheduler.ActiveCount);
    }

    [Fact]
    public void Workshop_traps_trigger_respect_power_and_require_repair_when_single_use()
    {
        Assert.Equal(WorkshopTrapKind.Flamethrower, WorkshopTrapClassifier.Classify(["WorkshopTrapFlamethrower"]));
        Assert.Equal(WorkshopTrapKind.PressurePlate, WorkshopTrapClassifier.Classify(null, "TrapPressurePlate01"));
        Assert.Equal(WorkshopTrapKind.TeslaArc, WorkshopTrapClassifier.Classify(null, null, "Tesla Arc Trap"));
        Assert.Equal(WorkshopTrapKind.SpikeTrap, WorkshopTrapClassifier.Classify(null, "WorkshopSpikeTrap"));

        var model = new WorkshopTrapRuntimeModel();
        model.Register(WorkshopTrapClassifier.DefaultSpec("plate-1", WorkshopTrapKind.PressurePlate, 0, 0, 0, linkedTrapToken: "flame-1"));
        model.Register(WorkshopTrapClassifier.DefaultSpec("flame-1", WorkshopTrapKind.Flamethrower, 5, 0, 0));
        model.Register(WorkshopTrapClassifier.DefaultSpec("spike-1", WorkshopTrapKind.SpikeTrap, 10, 0, 0));

        var actorAtPlate = new[] { new TrapActorSample("raider-1", 0.2, 0, 0) };
        var unpowered = model.Tick(1.0, actorAtPlate, _ => false);
        Assert.Single(unpowered);
        Assert.Equal("plate-1", unpowered[0].TrapToken);
        Assert.Equal(WorkshopTrapState.Armed, model.StateOf("flame-1"));

        Assert.Empty(model.Tick(2.0, actorAtPlate, _ => true));
        var powered = model.Tick(5.0, actorAtPlate, token => token == "flame-1");
        Assert.Equal(2, powered.Count);
        Assert.Contains(powered, a => a.TrapToken == "flame-1" && a.Damage > 0 && a.HitActorKeys.Count == 0);

        var actorsWithLocalVictim = new[]
        {
            new TrapActorSample("raider-1", 0.2, 0, 0),
            new TrapActorSample("raider-flame", 5.2, 0, 0),
        };
        var localPowered = model.Tick(9.0, actorsWithLocalVictim, token => token == "flame-1");
        Assert.Contains(localPowered, a => a.TrapToken == "flame-1" && a.Damage > 0 && a.HitActorKeys.Contains("raider-flame") && !a.HitActorKeys.Contains("raider-1"));

        var actorAtSpike = new[] { new TrapActorSample("raider-2", 10.5, 0, 0) };
        var spikeHit = model.Tick(6.0, actorAtSpike, _ => true);
        Assert.Single(spikeHit);
        Assert.True(spikeHit[0].RequiresRepair);
        Assert.Equal(WorkshopTrapState.Broken, model.StateOf("spike-1"));
        Assert.False(model.Rearm("spike-1"));
        Assert.True(model.Repair("spike-1"));
        Assert.Equal(WorkshopTrapState.Armed, model.StateOf("spike-1"));
    }

    [Fact]
    public void Power_node_classifier_maps_logic_gates_and_powered_traps()
    {
        Assert.Equal(PowerNodeKind.LogicAnd, PowerNodeClassifier.KindOf(new(["WorkshopLogicGateAND"]), 0, 0));
        Assert.Equal(PowerNodeKind.LogicOr, PowerNodeClassifier.KindOf(new(["WorkshopLogicGateOR"]), 0, 0));
        Assert.Equal(PowerNodeKind.LogicNot, PowerNodeClassifier.KindOf(new(["WorkshopLogicGateNOT"]), 0, 0));
        Assert.Equal(PowerNodeKind.LogicCounter, PowerNodeClassifier.KindOf(new(["WorkshopPowerCounter"]), 0, 0));
        Assert.Equal(PowerNodeKind.Consumer, PowerNodeClassifier.KindOf(new(["WorkshopTrapFlamethrower"]), 0, 1));
    }

    [Fact]
    public void Turret_requires_line_of_sight_firing_arc_and_checks_player_damage_for_attribution()
    {
        var settings = new WorkshopDefenseSettings(null, null, null, null, null, null, null);
        var turret = new DefenseObjectState("t-1", safety: 5, powerRequired: 0, isTurret: true, isGuardPost: false, weaponKey: "w-1", assigned: false)
        {
            FiringArcDegrees = 90.0,
        };
        var weapon = new WeaponInfo(
            new WeaponCore(7, "ammo", 0, 20, 0, 1000, 1),
            new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0), WeaponTimingFlags.None),
            new WeaponLinks(null, null, null));
        var evaluator = new WorkshopDefenseEvaluator(settings, [turret], generatedPower: 10);

        var blockedAndOutsideArc = new[]
        {
            new DefenseTarget("behind-wall", distance: 100, hostile: true, alive: true) { HasLineOfSight = false, BearingDegrees = 0 },
            new DefenseTarget("behind-turret", distance: 100, hostile: true, alive: true) { HasLineOfSight = true, BearingDegrees = 120 },
        };
        Assert.Null(evaluator.TryFire("t-1", blockedAndOutsideArc, 1.0, _ => weapon));

        var valid = new[]
        {
            new DefenseTarget("in-arc", distance: 250, hostile: true, alive: true) { HasLineOfSight = true, BearingDegrees = 30 },
        };
        var shot = evaluator.TryFire("t-1", valid, 1.0, _ => weapon);
        Assert.NotNull(shot);
        Assert.Equal("in-arc", shot!.TargetId);

        Assert.False(WorkshopDefenseEvaluator.ShouldAttributeTurretKillToPlayer(0.0));
        Assert.True(WorkshopDefenseEvaluator.ShouldAttributeTurretKillToPlayer(1.5));
    }

    [Fact]
    public void Vendor_income_and_provisioner_brahmin_helpers_compute_valid_values()
    {
        Assert.Equal(0, VendorIncomeCalculator.DailyIncome(0, 10));
        Assert.Equal(0, VendorIncomeCalculator.DailyIncome(5, 0));
        Assert.Equal(15, VendorIncomeCalculator.DailyIncome(10, 10));
        Assert.Equal(50, VendorIncomeCalculator.DailyIncome(100, 30, maxDailyIncome: 50));

        var route = new RouteInfo("r-1", "s-a", "s-b", "prov-1");
        var brahmin = ProvisionerBrahminPlanner.PlanFor(route);
        Assert.NotNull(brahmin);
        Assert.Equal("prov-1#brahmin", brahmin!.BrahminId);
        var follow = ProvisionerBrahminPlanner.FollowPoint(10, 0, 20, forwardX: 1, forwardZ: 0, distanceMeters: 4.0);
        Assert.Equal(6.0, follow.X, 4);
        Assert.Equal(20.0, follow.Z, 4);
    }

    [Fact]
    public void Companion_command_mode_classifies_all_contextual_orders()
    {
        var session = new CompanionCommandSession();
        Assert.True(session.Enter("comp-1"));

        var stay = session.Issue(new CompanionCommandTargetFacts("comp-1", false, false, false, false, false, false, true), 0, 0, 0);
        Assert.Equal(CompanionOrderKind.Stay, stay?.Kind);

        Assert.True(session.Enter("comp-1"));
        var attack = session.Issue(new CompanionCommandTargetFacts("raider-1", false, true, false, false, false, false, false), 1, 2, 3);
        Assert.Equal(CompanionOrderKind.Attack, attack?.Kind);

        Assert.True(session.Enter("comp-1"));
        var hack = session.Issue(new CompanionCommandTargetFacts("term-1", false, false, false, false, false, true, false), 0, 0, 0);
        Assert.Equal(CompanionOrderKind.Hack, hack?.Kind);

        Assert.True(session.Enter("comp-1"));
        var lockpick = session.Issue(new CompanionCommandTargetFacts("safe-1", false, false, true, false, true, false, false), 0, 0, 0);
        Assert.Equal(CompanionOrderKind.Lockpick, lockpick?.Kind);

        Assert.True(session.Enter("comp-1"));
        var fetch = session.Issue(new CompanionCommandTargetFacts("item-1", false, false, false, true, false, false, false), 0, 0, 0);
        Assert.Equal(CompanionOrderKind.Fetch, fetch?.Kind);

        Assert.True(session.Enter("comp-1"));
        var inspect = session.Issue(new CompanionCommandTargetFacts("box-1", false, false, true, false, false, false, false), 0, 0, 0);
        Assert.Equal(CompanionOrderKind.Inspect, inspect?.Kind);

        Assert.True(session.Enter("comp-1"));
        var move = session.Issue(new CompanionCommandTargetFacts(null, true, false, false, false, false, false, false), 5, 0, 6);
        Assert.Equal(CompanionOrderKind.Move, move?.Kind);

        Assert.Contains(CompanionMenuEntry.Command, CompanionCommandMenu.Entries(true, FollowerState.Follow, false, CompanionMenuLocks.None));
    }

    [Fact]
    public void Companion_dismiss_picker_lists_settlements_and_commits_selection()
    {
        var settlements = new[]
        {
            new SettlementInfo("s-sanctuary", "Sanctuary", Array.Empty<SettlementMetric>()),
            new SettlementInfo("s-redrocket", "Red Rocket", Array.Empty<SettlementMetric>()),
        };
        string? chosen = null;
        var picker = CompanionDismissFlow.TryCreatePicker(settlements, "s-redrocket", id =>
        {
            chosen = id;
            return new ActionResult(true);
        });

        Assert.NotNull(picker);
        Assert.Equal("s-redrocket", picker!.Selected?.Id);
        Assert.True(picker.Handle(MenuInputAction.Accept));
        Assert.True(picker.IsConfirming);
        Assert.True(picker.Handle(MenuInputAction.Accept));
        Assert.Equal("s-redrocket", chosen);
        Assert.Equal("s-sanctuary", CompanionDismissFlow.FallbackHomeId(settlements, null));
    }

    [Fact]
    public void Companion_ammo_consumes_inventory_for_non_default_and_falls_back_when_empty()
    {
        var ammo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["ammo-556"] = 1 };
        int Count(string key) => ammo.GetValueOrDefault(key);
        void Consume(string key, int n) => ammo[key] = Math.Max(0, Count(key) - n);

        var first = CompanionAmmoRules.ResolveShotWeapon("rifle-mod", "ammo-556", "default-pistol", Count, Consume, isCompanion: true);
        Assert.Equal("rifle-mod", first.ActiveWeaponKey);
        Assert.True(first.UsesInventoryAmmo);
        Assert.False(first.FellBackToDefault);
        Assert.Equal(0, Count("ammo-556"));

        var second = CompanionAmmoRules.ResolveShotWeapon("rifle-mod", "ammo-556", "default-pistol", Count, Consume, isCompanion: true);
        Assert.Equal("default-pistol", second.ActiveWeaponKey);
        Assert.False(second.UsesInventoryAmmo);
        Assert.True(second.FellBackToDefault);

        var ownDefault = CompanionAmmoRules.ResolveShotWeapon("default-pistol", "ammo-10mm", "default-pistol", Count, Consume, isCompanion: true);
        Assert.Equal("default-pistol", ownDefault.ActiveWeaponKey);
        Assert.False(ownDefault.UsesInventoryAmmo);

        Assert.False(CompanionAmmoRules.HasGrenadeAmmo("frag", _ => 0, isCompanion: true));
        Assert.True(CompanionAmmoRules.HasGrenadeAmmo("frag", _ => 2, isCompanion: true));
    }

    [Fact]
    public void Dogmeat_behaviors_and_survival_bleedout_abandonment_work_cleanly()
    {
        Assert.True(DogmeatIdentity.IsDogmeat("Dogmeat"));
        Assert.True(DogmeatIdentity.IsDogmeat(null, null, "Dogmeat"));
        Assert.False(DogmeatIdentity.IsDogmeat("Piper"));
        Assert.False(DogmeatBehaviorRules.CountsTowardLoneWanderer(isDogmeat: true));
        Assert.True(DogmeatBehaviorRules.CountsTowardLoneWanderer(isDogmeat: false));

        var teammates = new PlayerTeammates();
        Assert.Equal(0, teammates.CountWith("dogmeat-ref", key => key == "dogmeat-ref"));
        Assert.Equal(1, teammates.CountWith("piper-ref", key => key == "dogmeat-ref"));

        Assert.True(DogmeatBehaviorRules.CanPinTarget(true, true, 3.0f, 0.0f));
        Assert.False(DogmeatBehaviorRules.CanPinTarget(true, true, 6.0f, 0.0f));
        Assert.False(DogmeatBehaviorRules.CanPinTarget(true, true, 2.0f, 1.0f));

        var found = DogmeatBehaviorRules.PickSearchTarget(0, 0, 0,
        [
            new DogmeatSearchCandidate("far", DogmeatSearchKind.Item, 20, 0, 0),
            new DogmeatSearchCandidate("near", DogmeatSearchKind.Item, 5, 0, 0),
            new DogmeatSearchCandidate("enemy", DogmeatSearchKind.Enemy, 1, 0, 0),
        ], DogmeatSearchKind.Item);
        Assert.Equal("near", found?.RefKey);

        Assert.Equal(DogmeatAlertBarkKind.Enemy, DogmeatBehaviorRules.ChooseAlertBark(true, true, 10, double.NegativeInfinity));
        Assert.Equal(DogmeatAlertBarkKind.None, DogmeatBehaviorRules.ChooseAlertBark(true, true, 12, 10));
        Assert.Equal(DogmeatAlertBarkKind.Loot, DogmeatBehaviorRules.ChooseAlertBark(false, true, 20, 10));

        Assert.False(CompanionBleedoutAbandonment.ShouldDismissOnAbandon(false, true, 100, 300));
        Assert.False(CompanionBleedoutAbandonment.ShouldDismissOnAbandon(true, true, 20, 300));
        Assert.True(CompanionBleedoutAbandonment.ShouldDismissOnAbandon(true, true, 80, 150));
    }
}
