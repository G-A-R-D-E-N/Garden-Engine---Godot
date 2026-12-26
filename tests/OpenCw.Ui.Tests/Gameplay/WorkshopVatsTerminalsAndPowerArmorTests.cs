using System;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class WorkshopVatsTerminalsAndPowerArmorTests
{
    private sealed class AlwaysHitSink : IVatsShotSink
    {
        public bool CriticalArmed => false;
        public int Hits { get; private set; }
        public bool CanTarget(string targetId) => true;
        public bool TryConsumeRound() => true;
        public void SpendActionPoints(int cost) { }
        public void ApplyDamage(string targetId, string partId) => Hits++;
    }

    [Fact]
    public void PowerFlowsThroughPylonsSwitchesAndLogicGates()
    {
        var grid = new WorkshopPowerGrid();
        grid.Register(new PowerNodeState("gen", PowerNodeKind.Generator, 10, 0, 0, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("pylon", PowerNodeKind.Pylon, 0, 0, 1, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("gateA", PowerNodeKind.LogicOr, 0, 0, 2, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("gateB", PowerNodeKind.LogicAnd, 0, 0, 3, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("lampA", PowerNodeKind.Consumer, 0, 1, 4, 0, 0, Connectable: true));
        var rev0 = grid.Revision;
        Assert.True(grid.Connect("gen", "pylon").Connected);
        Assert.True(grid.Revision > rev0);
        Assert.True(grid.Connect("pylon", "gateA").Connected);
        Assert.True(grid.Connect("gateA", "gateB").Connected);
        Assert.True(grid.Connect("gateB", "lampA").Connected);
        Assert.True(grid.IsPowered("lampA"));
        Assert.True(grid.Disconnect("pylon", "gen"));
        Assert.False(grid.IsPowered("lampA"));
        Assert.False(grid.Disconnect("gen", "pylon"));

        var switchedGrid = new WorkshopPowerGrid();
        switchedGrid.Register(new PowerNodeState("gen", PowerNodeKind.Generator, 10, 0, 0, 0, 0, Connectable: true));
        switchedGrid.Register(new PowerNodeState("and", PowerNodeKind.LogicAnd, 0, 0, 1, 0, 0, Connectable: true));
        switchedGrid.Register(new PowerNodeState("sw", PowerNodeKind.Switch, 0, 0, 2, 0, 0, SwitchOn: true, Connectable: true));
        switchedGrid.Register(new PowerNodeState("lamp", PowerNodeKind.Consumer, 0, 1, 3, 0, 0, Connectable: true));
        switchedGrid.Connect("gen", "and");
        switchedGrid.Connect("and", "sw");
        switchedGrid.Connect("sw", "lamp");
        Assert.True(switchedGrid.IsPowered("and"));
        Assert.True(switchedGrid.IsPowered("sw"));
        Assert.True(switchedGrid.IsPowered("lamp"));
        switchedGrid.SetSwitch("sw", false);
        Assert.False(switchedGrid.IsPowered("lamp"));

        var notChain = new WorkshopPowerGrid();
        notChain.Register(new PowerNodeState("g", PowerNodeKind.Generator, 10, 0, 0, 0, 0, Connectable: true));
        notChain.Register(new PowerNodeState("notA", PowerNodeKind.LogicNot, 0, 0, 1, 0, 0, Connectable: true));
        notChain.Register(new PowerNodeState("pyl", PowerNodeKind.Pylon, 0, 0, 2, 0, 0, Connectable: true));
        notChain.Register(new PowerNodeState("notB", PowerNodeKind.LogicNot, 0, 0, 3, 0, 0, Connectable: true));
        notChain.Register(new PowerNodeState("c", PowerNodeKind.Consumer, 0, 1, 4, 0, 0, Connectable: true));
        notChain.Connect("g", "notA");
        notChain.Connect("notA", "pyl");
        notChain.Connect("pyl", "notB");
        notChain.Connect("notB", "c");
        var poweredBefore = notChain.IsPowered("c");
        Assert.True(poweredBefore);
        Assert.False(notChain.IsPowered("pyl"));
        notChain.Register(new PowerNodeState("unwiredNot", PowerNodeKind.LogicNot, 0, 0, 9, 0, 0, Connectable: true));
        Assert.Equal(poweredBefore, notChain.IsPowered("c"));
        Assert.False(notChain.IsPowered("unwiredNot"));

    }

    [Fact]
    public void SettlementDefenseCountsOnlyPoweredObjects()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "AVIF", SettlementResourceFacts.SafetyAvEditorId);
        reader.Add("000004:Test.esm", "KYWD", RecordWorkshopCatalog.WorkObjectKeywordEditorId);
        var guard = reader.Add("000010:Test.esm", "FURN", "GuardPost");
        guard.Links["KWDA"] = ["000004:Test.esm"];
        guard.Lists["FURN\\" + SettlementResourceFacts.PropertyActorValuePath] = ["000001:Test.esm"];
        guard.Lists["FURN\\" + SettlementResourceFacts.PropertyValuePath] = ["2"];
        var calc = new SettlementResourceCalculator(reader);
        var placed = new (string, string)[] { ("g1", "000010:Test.esm") };
        Assert.Equal(0, calc.Compute(new SettlementComputeRequest(placed, [], 1, 50, true, 0.1)).Values[SettlementStat.Defense]);
        Assert.Equal(2, calc.Compute(new SettlementComputeRequest(placed, ["g1"], 1, 50, true, 0.1)).Values[SettlementStat.Defense]);
    }

    [Fact]
    public void VatsPlaybackAppliesRequestedCriticals()
    {
        var fake = new FakeVatsTargets { InitialTargetId = "A", CriticalReady = true };
        var part = new VatsPart("head", "Head", 80, 100, false, 20, new VatsPoint(960, 300));
        fake.Targets.Add(new VatsTarget("A", "Raider", 10, 100, true, new List<VatsResistance>(), [part]));
        var model = new VatsMenuModel(fake);
        int crits = 0;
        model.CriticalRequested += () => crits++;
        model.Begin();
        model.Arm();
        model.Handle(VatsCommand.Queue);
        model.Handle(VatsCommand.Queue);
        var run = new VatsPlaybackRun(model, new AlwaysHitSink(), () => 0.1, interval: 0.25);
        model.Handle(VatsCommand.Accept);
        Assert.True(model.Handle(VatsCommand.Critical));
        run.Tick(double.NaN);
        Assert.Equal(VatsPhase.Playback, model.Phase);
        run.Tick(0.25);
        Assert.True(model.Handle(VatsCommand.Critical));
        Assert.Equal(2, crits);
        run.Tick(0.25);
        run.Tick(0.25);
        Assert.Equal(VatsPhase.Closed, model.Phase);
    }

    [Fact]
    public void SeededHomesPersistOnceLoadedAndAssigningAJobDropsTheRoute()
    {
        var routes = new SettlementRoutes();
        Assert.True(routes.NoteHome("ann", "s1", seeded: true));
        Assert.DoesNotContain(SettlementRoutes.HomesSectionName, routes.Sections().Keys);
        routes.Apply(new Dictionary<string, byte[]> { [SettlementRoutes.HomesSectionName] = Encoding.UTF8.GetBytes("""[{"settler":"ann","home":"s1"}]""") });
        Assert.Contains(SettlementRoutes.HomesSectionName, routes.Sections().Keys);

        var supply = new SupplyLineGraph();
        Assert.True(routes.AssignCaravan("ann", "s1", "s2", true));
        Assert.True(supply.TryAdd("s1", "s2", "ann", out _, out _));
        var command = new SettlerCommandSession(new SettlerAssignments(), routes, supply);
        Assert.True(command.Start("ann", new SettlerFacts(true)));
        Assert.Equal(CommandOutcome.Assigned, command.Give(new CommandTarget("crop1", true, true, false)).Outcome);
        Assert.Null(routes.RouteOf("ann"));
        Assert.Null(supply.RouteOf("ann"));
    }

    [Fact]
    public void RestoringNonFiniteActionStateStaysFinite()
    {
        var restored = PlayerActionStateRules.ResolveRestored(new ControllerActionSnapshot(float.NaN, -5f, false), 100f, 2f);
        Assert.Equal(100f, restored.ActionPoints);
        Assert.Equal(0f, restored.RecoveryDelay);
        var corrupt = PlayerActionStateRules.ResolveRestored(new ControllerActionSnapshot(float.NaN, float.NaN, false), float.PositiveInfinity, 2f);
        Assert.Equal(0f, corrupt.ActionPoints);
        Assert.Equal(2f, corrupt.RecoveryDelay);
    }

    [Fact]
    public void TerminalLockoutComesFromTheGameSetting()
    {
        var reader = new FakeRecordReader();
        reader.EngineDefaults[TerminalGmstSettings.LockoutExeSetting] = 10;
        Assert.Equal(10.0, TerminalGmstSettings.Read(reader).LockoutSeconds);
    }

    [Fact]
    public void TurretsDealAmmoDamage()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "AMMO", "Ammo556").Scalars["AMMO\\Damage"] = "4";
        var weap = reader.Add("000020:Test.esm", "WEAP", "TurretGun");
        weap.Scalars["WEAP\\BaseDamage"] = "10";
        weap.Scalars["WEAP\\MaxRange"] = "50";
        weap.Scalars["WEAP\\AnimationAttackSeconds"] = "0.5";
        weap.Scalars["WEAP\\Ammo"] = "000010:Test.esm";
        Assert.Equal(4.0, OpenCommonwealth.Services.Combat.WeaponAnimTimings.ReadFrom(reader, "000020:Test.esm")!.Weapon.AmmoDamage);
        var turretWeapon = WorkshopDefenseRecords.ReadWeapon(reader, "000020:Test.esm")!;
        var eval = new WorkshopDefenseEvaluator(new WorkshopDefenseSettings(null, null, null, null, null, null, null),
            [new DefenseObjectState("t1", 5, 0, true, false, "000020:Test.esm", false)], 10);
        var targets = new DefenseTarget[] { new("raider", 10, true, true) };
        Assert.Equal(14.0, eval.TryFire("t1", targets, 1.0, _ => turretWeapon)!.Damage);
        Assert.Null(eval.TryFire("t1", targets, double.NaN, _ => turretWeapon));
    }

    [Fact]
    public void PowerArmorHudWarnsWithoutACore()
    {
        var proj = new PowerArmorHudProjection(new PowerArmorHudSettings { LowCoreThreshold = 0.2, LowPartThreshold = 0.25, RadMax = 1000, CompassColor = 0 });
        var noCore = proj.Project(new PowerArmorState([], 0.42, 0, 0.2, false, "T-45", true, null), 1.0, 1.0, 0.0);
        Assert.True(noCore.WarningActive);
        Assert.Equal(0, noCore.CorePercent);
    }

    [Fact]
    public void PowerArmorStationKeepsTheSwappedPieceCondition()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "FURN", "PAStation").BenchType = (int)FurnitureBenchType.PowerArmor;
        reader.Add("000002:Test.esm", "CMPO", "c_Steel");
        reader.Add("000003:Test.esm", "KYWD", "dn_PowerArmor_Torso");
        reader.Add("000011:Test.esm", "ARMO", "T45Torso").Links["KWDA"] = ["000003:Test.esm"];
        reader.Add("000012:Test.esm", "ARMO", "T60Torso").Links["KWDA"] = ["000003:Test.esm"];
        reader.AddRecipe("000021:Test.esm", "000011:Test.esm", "000001:Test.esm", [], ("000002:Test.esm", 2u), ("000002:Test.esm", 2u));
        var items = new PlayerItems();
        items.Add("000002:Test.esm", 3);
        items.Add("000012:Test.esm", 1);
        var frame = new PowerArmorFrame("frame1", "FURN1") { StationKey = "000001:Test.esm" };
        frame.SetPiece(PowerArmorPartId.Torso, "000011:Test.esm");
        frame.SetCondition(PowerArmorPartId.Torso, 0.25);
        var svc = new PowerArmorStationService(reader, items);
        Assert.Equal(PowerArmorStationRefusal.MissingComponents, svc.Repair(frame, PowerArmorPartId.Torso));
        Assert.Equal(3, items.CountOf("000002:Test.esm"));
        Assert.Equal(PowerArmorStationRefusal.None, svc.InstallPiece(frame, "000012:Test.esm"));
        Assert.Equal(0.25, Assert.Single(items.Entries, e => e.Id == "000011:Test.esm").State.Condition);
    }

    private static (SettlerAssignmentsProvider Provider, SettlementRoutes Routes, SupplyLineGraph Supply) Provisioner(bool perk)
    {
        SettlementInfo[] places = [new("s1", "Sanctuary", []), new("s2", "Hill", []), new("s3", "Farm", [])];
        var roster = new WorkshopRoster(places[0], () => [new SettlerInfo("ann", "Ann", "s1")],
            () => [new WorkObject("crop1", "Crop", true, false)]);
        var routes = new SettlementRoutes();
        var supply = new SupplyLineGraph();
        var provider = new SettlerAssignmentsProvider(roster, new SettlerAssignments(), routes, supply: supply,
            destinations: () => places, canAssignCaravan: () => perk);
        Assert.True(routes.NoteHome("ann", "s1"));
        Assert.True(routes.AssignCaravan("ann", "s1", "s2", true));
        Assert.True(supply.TryAdd("s1", "s2", "ann", out _, out _));
        return (provider, routes, supply);
    }

    [Fact]
    public void ANewCaravanDestinationIsReportedOnceAndARefusalIsNot()
    {
        var (provider, _, _) = Provisioner(perk: true);
        var sent = new List<(string, string)>();
        provider.CaravanAssigned = (settler, settlement) => sent.Add((settler, settlement));

        Assert.True(provider.AssignCaravan("ann", "s3").Ok);
        Assert.True(provider.AssignCaravan("ann", "s3").Ok);
        Assert.False(provider.AssignCaravan("ann", "s1").Ok);

        Assert.Equal(new[] { ("ann", "s3") }, sent);
    }

    [Fact]
    public void MovingAProvisionerRelinksOnlyWithLocalLeader()
    {
        var (provider, routes, supply) = Provisioner(perk: true);
        Assert.Equal(string.Empty, provider.MoveHome("ann", "s3").Reason);
        Assert.Equal("s3", supply.RouteOf("ann")?.EndA);

        (provider, routes, supply) = Provisioner(perk: false);
        Assert.Equal(SettlerCommandText.RouteRemovedText + " " + SupplyLineGate.LocalLeaderText, provider.MoveHome("ann", "s3").Reason);
        Assert.Null(supply.RouteOf("ann"));
        Assert.Null(routes.RouteOf("ann"));
    }

    [Fact]
    public void MovingAProvisionerToTheFarEndSaysTheRouteIsGone()
    {
        var (provider, _, supply) = Provisioner(perk: true);

        Assert.Equal(SettlerCommandText.RouteRemovedText, provider.MoveHome("ann", "s2").Reason);
        Assert.Null(supply.RouteOf("ann"));
    }

    [Fact]
    public void AssigningAJobSaysTheSupplyRouteIsGone()
    {
        var (provider, _, supply) = Provisioner(perk: true);

        Assert.Equal(SettlerCommandText.RouteRemovedText, provider.AssignJob("ann", "crop1").Reason);
        Assert.Null(supply.RouteOf("ann"));
        Assert.Contains(SettlerCommandText.RouteRemovedText,
            SettlerCommandText.Toast(new CommandResult(CommandOutcome.Assigned, RouteRemoved: true), _ => null));
    }
}
