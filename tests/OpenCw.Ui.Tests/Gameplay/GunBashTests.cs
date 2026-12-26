using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class GunBashTests
{
    private static WeaponInfo Gun() =>
        new(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1) { SecondaryDamage = 6 }, new WeaponTiming(new WeaponAnimationTiming(0.1, 2, 0.5), new WeaponPerformance(5, 0, 10)), new WeaponLinks(null, null, null, 1));

    private static WeaponInfo Bat() =>
        new(new WeaponCore(4, null, 0, 12, 100, 0, 0), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.5), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    private static WeaponInfo Nade() =>
        new(new WeaponCore(10, null, 0, 150, 0, 0, 0), new WeaponTiming(new WeaponAnimationTiming(0, 0, 0.3), new WeaponPerformance(0, 0, 0)), new WeaponLinks(null, null, null));

    private static (WeaponController Controller, List<WeaponAttack> Hits) Drawn(WeaponInfo info)
    {
        var store = new PlayerItems();
        store.Add("AMMO1", 30);
        var controller = new WeaponController(store);
        var hits = new List<WeaponAttack>();
        controller.Attacked += hits.Add;
        Assert.True(controller.Equip("W1", info, clip: info.Capacity));
        controller.Draw();
        return (controller, hits);
    }

    [Fact]
    public void RangedBashSpendsApKeepsAmmoAndRaisesABashAttack()
    {
        var (c, hits) = Drawn(Gun());
        double ap = 50;
        double spent = 0;
        c.ActionPointsProvider = () => ap;
        c.ActionPointsSpender = cost => { ap -= cost; spent += cost; };

        Assert.Equal(FireResult.Fired, c.Bash());

        var hit = Assert.Single(hits);
        Assert.Equal(AttackKind.Bash, hit.Kind);
        Assert.Equal(6, hit.TotalDamage);
        Assert.Equal(1, hit.StaggerMagnitude);
        Assert.Equal(10, spent);
        Assert.Equal(6, c.Clip);
    }

    [Fact]
    public void BashWithoutEnoughApFailsAndSpendsNothing()
    {
        var (c, hits) = Drawn(Gun());
        double spent = 0;
        c.ActionPointsProvider = () => 9;
        c.ActionPointsSpender = cost => spent += cost;

        Assert.Equal(FireResult.NoActionPoints, c.Bash());
        Assert.Empty(hits);
        Assert.Equal(0, spent);
        Assert.Equal(WeaponState.Ready, c.State);
    }

    [Fact]
    public void BashUsesMeleeSettingsApCostWhenWeaponActionPointCostIsZero()
    {
        var gun = new WeaponInfo(
            new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 1),
            new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0)),
            new WeaponLinks(null, null, null, 1));
        var (c, _) = Drawn(gun);
        double spent = 0;
        c.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(ActionPointCost: 25));
        c.ActionPointsProvider = () => 100;
        c.ActionPointsSpender = cost => spent += cost;

        Assert.Equal(FireResult.Fired, c.Bash());
        Assert.Equal(25, spent);
        c.Update(1.0);
        c.MeleeSettings = MeleeCombatSettings.Read(id => id == MeleeCombatSettings.BashActionPointsSettingId ? 18 : null);
        Assert.Equal(FireResult.Fired, c.Bash());
        Assert.Equal(43, spent);
    }

    [Fact]
    public void WeaponInfoReaderReadsSecondaryDamage()
    {
        var read = WeaponInfo.Read(p => p switch { "WEAP\\AnimationType" => "9", "WEAP\\BaseDamage" => "50", "WEAP\\SecondaryDamage" => "4", _ => null }, _ => null);
        Assert.Equal(4, read.SecondaryDamage);
    }

    [Fact]
    public void SharedAltAndGGestureDefersAltTapUntilGestureEnds()
    {
        var gesture = new SharedBashThrowGesture();

        Assert.Equal((true, false, false), gesture.Poll(bashDown: true, throwDown: false));
        Assert.Equal((true, false, false), gesture.Poll(bashDown: true, throwDown: true));
        Assert.Equal((true, false, false), gesture.Poll(bashDown: false, throwDown: true));
        Assert.Equal((false, true, true), gesture.Poll(bashDown: false, throwDown: false));
        Assert.Equal((false, false, false), gesture.Poll(bashDown: false, throwDown: false));

        Assert.Equal((true, false, false), gesture.Poll(bashDown: false, throwDown: true));
        Assert.Equal((false, true, false), gesture.Poll(bashDown: false, throwDown: false));
    }

    [Fact]
    public void BashHasACooldownBeforeTheNextBash()
    {
        var (c, hits) = Drawn(Gun());

        Assert.Equal(FireResult.Fired, c.Bash());
        Assert.Equal(WeaponState.Attacking, c.State);
        Assert.Equal(FireResult.Busy, c.Bash());
        c.Update(0.25);
        Assert.Equal(FireResult.Busy, c.Bash());
        c.Update(0.5);
        Assert.Equal(FireResult.Fired, c.Bash());
        Assert.Equal(2, hits.Count);
    }

    [Fact]
    public void BashNeedsADrawnWeapon()
    {
        var store = new PlayerItems();
        var c = new WeaponController(store);
        Assert.Equal(FireResult.NoWeapon, c.Bash());
        Assert.True(c.Equip("W1", Gun(), clip: 6));
        Assert.Equal(FireResult.NotReady, c.Bash());
    }

    [Fact]
    public void BashWithAThrowableDrawnIsUnsupported()
    {
        var (c, hits) = Drawn(Nade());

        Assert.Equal(FireResult.Unsupported, c.Bash());
        Assert.Empty(hits);
    }

    [Fact]
    public void MeleeBashIsAPowerAttack()
    {
        var (c, hits) = Drawn(Bat());
        c.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2.0, ActionPointCost: 30));
        double spent = 0;
        c.ActionPointsProvider = () => 50;
        c.ActionPointsSpender = cost => spent += cost;

        Assert.Equal(FireResult.Fired, c.Bash());

        var hit = Assert.Single(hits);
        Assert.Equal(AttackKind.Swing, hit.Kind);
        Assert.True(hit.PowerAttack);
        Assert.Equal(30, spent);

        c.Update(1.0);
        c.ActionPointsProvider = () => 5;
        Assert.Equal(FireResult.NoActionPoints, c.Bash());
        Assert.Single(hits);
    }

    [Fact]
    public void SheathedWeaponDrawsOnActionWithoutFiringAndThenFires()
    {
        var (c, hits) = Drawn(Gun());
        c.Sheathe();
        Assert.False(c.TryDrawOnAction(wantAttack: false, wantReload: false));
        Assert.True(c.TryDrawOnAction(wantAttack: true, wantReload: false));
        Assert.Equal(WeaponState.Ready, c.State);
        Assert.Empty(hits);
        Assert.Equal(6, c.Clip);

        c.Sheathe();
        Assert.True(c.TryDrawOnAction(wantAttack: false, wantReload: true));
        Assert.False(c.TryDrawOnAction(wantAttack: true, wantReload: false));
        Assert.Equal(FireResult.Fired, c.Fire());
        Assert.Single(hits);
    }

    [Fact]
    public void MeleeSwingsOnPressWithoutWaitingForRelease()
    {
        var (c, hits) = Drawn(Bat());
        bool held = false;

        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.016, ref held));

        var hit = Assert.Single(hits);
        Assert.False(hit.PowerAttack);
        Assert.True(held);
        Assert.Null(c.TickMeleeTrigger(false, 0.016, ref held));
        Assert.Single(hits);
    }

    [Fact]
    public void HoldingTheMeleeTriggerPastTheChargeFiresOnePowerAttack()
    {
        var (c, hits) = Drawn(Bat());
        c.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2.0, ActionPointCost: 30));
        double ap = 100;
        c.ActionPointsProvider = () => ap;
        c.ActionPointsSpender = cost => ap -= cost;
        bool held = false;

        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.1, ref held));
        c.Update(1.0);
        Assert.Null(c.TickMeleeTrigger(true, 0.2, ref held));
        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.4, ref held));
        c.Update(1.0);
        Assert.Null(c.TickMeleeTrigger(true, 1.0, ref held));

        Assert.Equal(2, hits.Count);
        Assert.False(hits[0].PowerAttack);
        Assert.True(hits[1].PowerAttack);
        Assert.Equal(70, ap);
        Assert.Null(c.TickMeleeTrigger(false, 0.1, ref held));
        Assert.Equal(0, c.PowerAttackHeldSeconds);
    }

    [Fact]
    public void HeldMeleePowerAttackFallsBackToNothingWhenApIsShort()
    {
        var (c, hits) = Drawn(Bat());
        c.MeleeSettings = new MeleeCombatSettings(new MeleeAttackTuning(DamageMultiplier: 2.0, ActionPointCost: 30));
        c.ActionPointsProvider = () => 5;
        bool held = false;

        Assert.Equal(FireResult.Fired, c.TickMeleeTrigger(true, 0.1, ref held));
        c.Update(1.0);
        Assert.Null(c.TickMeleeTrigger(true, 1.0, ref held));

        Assert.Single(hits);
    }

    [Fact]
    public void ShortAltTapIsNotAThrowAndLongHoldIs()
    {
        var hold = new ThrowHold(0.3);

        Assert.False(hold.Tick(true, false, 0.1));
        Assert.False(hold.Armed);
        Assert.False(hold.Tick(false, true, 0.0));

        Assert.False(hold.Tick(true, false, 0.2));
        Assert.False(hold.Tick(true, false, 0.2));
        Assert.True(hold.Armed);
        Assert.True(hold.HoldExceeded);
        Assert.True(hold.Tick(false, true, 0.0));

        Assert.False(hold.Tick(true, false, 0.4, null, canArm: false));
        Assert.False(hold.Armed);
        Assert.True(hold.HoldExceeded);
        Assert.False(hold.Tick(false, true, 0.0, null, canArm: false));
        Assert.False(hold.HoldExceeded);

        hold.Cool(1.0);
        Assert.False(hold.Tick(true, false, 0.4, "grenade"));
        Assert.False(hold.Armed);
        Assert.True(hold.HoldExceeded);
        Assert.False(hold.Tick(false, true, 0.0, "grenade"));
    }

    [Fact]
    public void FavouritesCrossOpensOnFAndAltIsTheBashKey()
    {
        Assert.Equal('F', FavouritesCrossModel.OpenKey);
        Assert.Contains(DefaultBindableActions.All, action => action.Id == "bash" && action.KeyboardPrimary == "Alt");
        Assert.DoesNotContain(DefaultBindableActions.All, action => action.KeyboardPrimary == "F" || action.KeyboardSecondary == "F");
    }
}
