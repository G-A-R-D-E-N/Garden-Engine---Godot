using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class WorkshopDefenseTests
{
    private static WorkshopDefenseSettings Settings(double baseChance = 0.30, double perDefense = 0.01, double perCitizen = 0.02, double cooldown = 7, double guardRating = 5, double lossPerPoint = 2)
    {
        return new WorkshopDefenseSettings(baseChance, perDefense, perCitizen, cooldown, guardRating, lossPerPoint, "0000A0:a.esm");
    }

    private static WeaponInfo Weapon(double damage, double ammo, double range = 100, double attackSeconds = 0) =>
        new(new WeaponCore(7, "ammo", 0, damage, 0, range, 1), new WeaponTiming(new WeaponAnimationTiming(0, 0, attackSeconds), new WeaponPerformance(ammo, 0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));

    [Fact]
    public void RatingSumsOnlyPoweredTurretsAndAssignedGuardPosts()
    {
        var objects = new[]
        {
            new DefenseObjectState("turret-on", 3, 2, true, false, "weapon", false),
            new DefenseObjectState("turret-off", 4, 5, true, false, "weapon", false),
            new DefenseObjectState("guard-post", 1, 0, false, true, null, true),
            new DefenseObjectState("guard-idle", 1, 0, false, true, null, false),
            new DefenseObjectState("wall", 9, 0, false, false, null, false),
        };
        var evaluator = new WorkshopDefenseEvaluator(Settings(), objects, 2);
        var rating = evaluator.Rating();
        Assert.True(evaluator.IsPowered("turret-on"));
        Assert.False(evaluator.IsPowered("turret-off"));
        Assert.Equal(8, rating.Total);
        Assert.Equal(3, rating.TurretRating);
        Assert.Equal(5, rating.GuardRating);
        Assert.Equal(1, rating.PoweredTurrets);
        Assert.Equal(1, rating.UnpoweredTurrets);
        Assert.Equal(1, rating.AssignedGuards);
    }

    [Fact]
    public void RatingFallsBackToItemSafetyWhenGuardRatingSettingAbsent()
    {
        var settings = new WorkshopDefenseSettings(0.2, 0.01, 0, 1, null, null, null);
        var objects = new[] { new DefenseObjectState("post", 2, 0, false, true, null, true) };
        var rating = new WorkshopDefenseEvaluator(settings, objects, 0).Rating();
        Assert.Equal(2, rating.GuardRating);
    }

    [Fact]
    public void TurretFiresOnlyWhenPoweredAndCooldownHasElapsed()
    {
        var objects = new[]
        {
            new DefenseObjectState("on", 3, 1, true, false, "weapon", false),
            new DefenseObjectState("off", 3, 9, true, false, "weapon", false),
        };
        var evaluator = new WorkshopDefenseEvaluator(Settings(), objects, 1);
        var targets = new[]
        {
            new DefenseTarget("near-friend", 1, false, true),
            new DefenseTarget("far-hostile", 50, true, true),
            new DefenseTarget("near-hostile", 10, true, true),
            new DefenseTarget("dead-hostile", 2, true, false),
        };
        Func<string, WeaponInfo?> weaponOf = _ => Weapon(10, 5, attackSeconds: 2);
        Assert.Null(evaluator.TryFire("off", targets, 0, weaponOf));
        var shot = evaluator.TryFire("on", targets, 0, weaponOf);
        Assert.NotNull(shot);
        Assert.Equal("near-hostile", shot.TargetId);
        Assert.Equal(15, shot.Damage);
        Assert.Equal("weapon", shot.WeaponKey);
        Assert.Null(evaluator.TryFire("on", targets, 1, weaponOf));
        Assert.NotNull(evaluator.TryFire("on", targets, 2, weaponOf));

        var rebuilt = new WorkshopDefenseEvaluator(Settings(), objects, 1, evaluator);
        Assert.Null(rebuilt.TryFire("on", targets, 3, weaponOf));
        Assert.NotNull(rebuilt.TryFire("on", targets, 4, weaponOf));

        var unpowered = new WorkshopDefenseEvaluator(Settings(), objects, 0, rebuilt);
        Assert.Null(unpowered.TryFire("on", targets, 10, weaponOf));
        var repowered = new WorkshopDefenseEvaluator(Settings(), objects, 1, unpowered);
        Assert.NotNull(repowered.TryFire("on", targets, 10, weaponOf));
    }

    [Fact]
    public void A_turret_with_unknown_demand_is_powered_only_while_the_grid_powers_it()
    {
        var objects = new[]
        {
            new DefenseObjectState("laser", 3, 0, true, false, "weapon", false) { PowerDemandUnknown = true },
            new DefenseObjectState("post", 2, 0, false, true, null, true),
        };
        var grid = new WorkshopPowerGrid();
        grid.Register(new PowerNodeState("gen", PowerNodeKind.Generator, 5, 0, 0, 0, 0, Connectable: true));
        grid.Register(new PowerNodeState("laser", PowerNodeKind.Consumer, 0, 0, 1, 0, 0, Connectable: true));

        var unwired = new WorkshopDefenseEvaluator(Settings(), objects, 5, null, grid.IsPowered);
        Assert.False(unwired.IsPowered("laser"));
        Assert.True(unwired.IsPowered("post"));
        Assert.False(new WorkshopDefenseEvaluator(Settings(), objects, 5).IsPowered("laser"));

        Assert.True(grid.Connect("gen", "laser").Connected);
        Assert.True(new WorkshopDefenseEvaluator(Settings(), objects, 0, null, grid.IsPowered).IsPowered("laser"));

        var two = objects.Append(new DefenseObjectState("laser2", 3, 0, true, false, "weapon", false) { PowerDemandUnknown = true }).ToArray();
        grid.Register(new PowerNodeState("laser2", PowerNodeKind.Consumer, 0, 0, 2, 0, 0, Connectable: true));
        Assert.True(grid.Connect("gen", "laser2").Connected);
        var wired = new WorkshopDefenseEvaluator(Settings(), two, 0, null, grid.IsPowered);
        Assert.True(wired.IsPowered("laser") && wired.IsPowered("laser2"));

        Assert.Equal(5, grid.LiveSupply(new HashSet<string> { "gen", "laser" }));
        Assert.Equal(0, grid.LiveSupply(new HashSet<string> { "laser" }));
        Assert.Null(grid.LiveSupply(new HashSet<string> { "another-settlement" }));
    }

    [Fact]
    public void A_settlement_sim_item_that_needs_power_carries_its_demand_and_waits_for_the_grid()
    {
        var reader = new FakeRecordReader();
        reader.Add("000041:a.esm", "ACTI", "WorkshopTurretLaser");
        PowerFixtures.Workshop(reader);
        PowerFixtures.Consumer(reader, "000041:a.esm", "2");
        var built = new BuiltObjectLedger().Add("000001:a.esm", "000051:a.esm", "000041:a.esm", 0, 0, 0, 0);

        var item = LedgerRecipeItems.ItemOf(reader, built);
        var state = WorkshopDefenseRecords.StateOf(reader, built.Token, built.Base, item, false);
        var grid = new WorkshopPowerGrid();

        Assert.Equal((2, false), (state.PowerRequired, state.PowerDemandUnknown));
        Assert.False(new WorkshopDefenseEvaluator(Settings(), [state], 100, null, grid.IsPowered).IsPowered(built.Token));
    }

    [Fact]
    public void TurretDoesNotFireWithoutRecordWeaponDamageOrRange()
    {
        var objects = new[] { new DefenseObjectState("on", 3, 0, true, false, "weapon", false) };
        var targets = new[] { new DefenseTarget("hostile", 1, true, true) };
        var evaluator = new WorkshopDefenseEvaluator(Settings(), objects, 0);
        Assert.Null(evaluator.TryFire("on", targets, 0, _ => null));
        Assert.Null(evaluator.TryFire("on", targets, 0, _ => Weapon(0, 0)));
        Assert.Null(evaluator.TryFire("on", targets, 0, _ => Weapon(5, 0, range: 0)));
        Assert.Null(evaluator.TryFire("on", targets, 0, _ => Weapon(5, 0, range: 0.5)));
    }

    [Fact]
    public void AttackChanceUsesDefensePopulationAndCooldown()
    {
        var evaluator = new WorkshopDefenseEvaluator(Settings(), Array.Empty<DefenseObjectState>(), 0);
        var clear = evaluator.AssessAttack(population: 5, defenseRating: 10, daysSinceLastAttack: 99, roll: 0.29);
        Assert.Equal(0.30, clear.Chance);
        Assert.True(clear.Triggered);
        Assert.False(evaluator.AssessAttack(5, 10, 99, 0.30).Triggered);
        var reduced = evaluator.AssessAttack(0, 100, 99, roll: 0);
        Assert.Equal(0, reduced.Chance);
        var boosted = evaluator.AssessAttack(10, 0, 99, roll: 0.49);
        Assert.Equal(0.50, boosted.Chance);
        Assert.True(boosted.Triggered);
        var cooling = evaluator.AssessAttack(10, 0, daysSinceLastAttack: 6, roll: 0);
        Assert.True(cooling.InCooldown);
        Assert.Equal(0, cooling.Chance);
        Assert.False(cooling.Triggered);
    }

    [Fact]
    public void AttackChanceAbsentSettingStaysUnknownAndNeverTriggers()
    {
        var settings = new WorkshopDefenseSettings(null, 0.01, 0.01, 7, 5, 2, null);
        var evaluator = new WorkshopDefenseEvaluator(settings, Array.Empty<DefenseObjectState>(), 0);
        var assessed = evaluator.AssessAttack(99, 0, 99, roll: 0);
        Assert.Null(assessed.Chance);
        Assert.False(assessed.Triggered);
    }

    [Fact]
    public void RaidResolutionReportsWinLossAndCapturedSettlement()
    {
        var evaluator = new WorkshopDefenseEvaluator(Settings(), Array.Empty<DefenseObjectState>(), 0);
        var defended = evaluator.ResolveRaid(defenseRating: 30, attackerStrength: 20);
        Assert.True(defended.DefendersWin);
        Assert.Equal(0, defended.AttackersRemaining);
        Assert.Equal(20, defended.AttackerLoss);
        Assert.Equal(0, defended.DefenderLossPoints);
        Assert.False(defended.SettlementCaptured);
        var breached = evaluator.ResolveRaid(defenseRating: 10, attackerStrength: 25);
        Assert.False(breached.DefendersWin);
        Assert.Equal(15, breached.AttackersRemaining);
        Assert.Equal(10, breached.AttackerLoss);
        Assert.Equal(30, breached.DefenderLossPoints);
        Assert.True(breached.SettlementCaptured);
    }

    [Fact]
    public void SettingsReadGmstsAndSafetyActorValueThroughRecordReader()
    {
        var reader = new FakeRecordReader();
        reader.Add("0000A0:a.esm", "AVIF", "WorkshopRatingSafety");
        reader.Records["0000A0:a.esm"].Scalars["AVIF\\DefaultValue"] = "12";
        void Gmst(string id, string editorId, string floatValue)
        {
            reader.Add(id, "GMST", editorId);
            reader.Records[id].Scalars["GMST\\FloatValue"] = floatValue;
        }
        Gmst("0000B0:a.esm", "fWorkshopAttackChanceBase", "0.35");
        Gmst("0000B1:a.esm", "fWorkshopAttackChancePerDefense", "0.01");
        Gmst("0000B2:a.esm", "fWorkshopAttackChancePerPopulation", "0.02");
        reader.Add("0000B3:a.esm", "GMST", "iWorkshopAttackCooldown");
        reader.Records["0000B3:a.esm"].Scalars["GMST\\IntegerValue"] = "7";
        Gmst("0000B4:a.esm", "iWorkshopGuardDefenseRating", "4");
        var settings = WorkshopDefenseSettings.Read(reader);
        Assert.Equal(0.35, settings.BaseAttackChance);
        Assert.Equal(0.01, settings.ChancePerDefensePoint);
        Assert.Equal(0.02, settings.ChancePerPopulationPoint);
        Assert.Equal(7, settings.AttackCooldownDays);
        Assert.Equal(4, settings.GuardDefenseRating);
        Assert.Equal("0000A0:a.esm", settings.SafetyActorValueId);
        Assert.Equal(12, settings.SafetyActorValueDefault);
    }

    [Fact]
    public void TurretAndGuardClassificationUseKeywordAndWeaponLinkIds()
    {
        var reader = new FakeRecordReader();
        reader.Add("off:a.esm", "STAT", "Off01", "Off");
        reader.Add("guard:a.esm", "CONT", "Guard01", "Guard Post");
        reader.Add("postkw:a.esm", "KYWD", "WorkshopGuardPost");
        reader.Records["guard:a.esm"].Links["KWDA"] = new[] { "postkw:a.esm" };
        reader.Add("weapon:a.esm", "WEAP", "TurretGun", "Turret Gun");
        reader.Records["off:a.esm"].Links["WEAP"] = new[] { "weapon:a.esm" };
        var poweredTurret = new WorkshopItem("r1", "Turret") { PowerRequired = 2, Produces = new WorkshopOutput(Safety: 3) };
        var unpoweredTurret = new WorkshopItem("r2", "Turret") { Produces = new WorkshopOutput(Safety: 1) };
        var guard = new WorkshopItem("r3", "Post") { Produces = new WorkshopOutput(Safety: 1) };
        Assert.True(WorkshopDefenseRecords.IsTurret(reader, "off:a.esm", unpoweredTurret));
        Assert.Equal("weapon:a.esm", WorkshopDefenseRecords.WeaponKeyOf(reader, "off:a.esm"));
        Assert.True(WorkshopDefenseRecords.IsTurret(reader, "missing:a.esm", poweredTurret));
        Assert.True(WorkshopDefenseRecords.IsGuardPost(reader, "guard:a.esm", guard));
        Assert.True(WorkshopDefenseRecords.StateOf(reader, "obj", "off:a.esm", unpoweredTurret, false).IsTurret);
        Assert.True(WorkshopDefenseRecords.StateOf(reader, "obj2", "guard:a.esm", guard, true).IsGuardPost);
    }

    [Fact]
    public void WeaponRecordReadsDamageAmmoAndRangeFromScalars()
    {
        var reader = new FakeRecordReader();
        reader.Add("weapon:a.esm", "WEAP", "TurretGun");
        var record = reader.Records["weapon:a.esm"];
        record.Scalars["WEAP\\BaseDamage"] = "11";
        record.Scalars["WEAP\\MaxRange"] = "2500";
        record.Scalars["WEAP\\AnimationAttackSeconds"] = "0.5";
        record.Scalars["WEAP\\Speed"] = "2";
        reader.Add("ammo:a.esm", "AMMO", "TurretAmmo");
        reader.Records["ammo:a.esm"].Scalars["AMMO\\Damage"] = "4";
        record.Links["Ammo"] = new[] { "ammo:a.esm" };
        var weapon = WorkshopDefenseRecords.ReadWeapon(reader, "weapon:a.esm");
        Assert.NotNull(weapon);
        Assert.Equal(11, weapon.BaseDamage);
        Assert.Equal(4, weapon.AmmoDamage);
        Assert.Equal(2500, weapon.MaxRange);
        Assert.Equal(0.25, weapon.Scaled(weapon.AttackSeconds));
    }

    [Fact]
    public void LedgerStatesFeedEvaluatorWithAssignmentsAndPower()
    {
        var reader = new FakeRecordReader();
        reader.Add("turret:a.esm", "STAT", "Turret01");
        reader.Add("postkw:a.esm", "KYWD", "WorkshopGuardPost");
        reader.Add("post:a.esm", "CONT", "Post01");
        reader.Records["post:a.esm"].Links["KWDA"] = new[] { "postkw:a.esm" };
        var ledger = new BuiltObjectLedger();
        var turretBuilt = ledger.Add("cell", "recipe-turret", "turret:a.esm", 0, 0, 0, 0);
        var postBuilt = ledger.Add("cell", "recipe-post", "post:a.esm", 0, 0, 0, 0);
        var items = new Dictionary<string, WorkshopItem>
        {
            ["recipe-turret"] = new("recipe-turret", "Turret") { PowerRequired = 2, Produces = new WorkshopOutput(Safety: 3) },
            ["recipe-post"] = new("recipe-post", "Post") { Produces = new WorkshopOutput(Safety: 1) },
        };
        var assignments = new SettlerAssignments();
        assignments.Assign("settler-a", postBuilt.Token, false);
        var states = WorkshopDefenseRecords.StatesOf(reader, ledger, items, assignments);
        var rating = new WorkshopDefenseEvaluator(Settings(), states, 2).Rating();
        Assert.Equal(8, rating.Total);
        Assert.Equal(1, rating.AssignedGuards);
        Assert.Equal(1, rating.PoweredTurrets);
        var unpowered = new WorkshopDefenseEvaluator(Settings(), states, 0).Rating();
        Assert.Equal(5, unpowered.Total);
        Assert.Equal(1, unpowered.UnpoweredTurrets);
    }
}
