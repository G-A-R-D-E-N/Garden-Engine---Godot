using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public sealed class ExplosionParityTests
    {
        private static ExplosionInfo Make(float damage = 300f, float force = 100f, float inner = 100f, float outer = 500f, int stagger = 0, float isRadius = 0f, string? imad = null) =>
            new(new ExplosionBlast(damage, force, 0u, stagger), new ExplosionRadii(inner, outer), new ExplosionImageSpace(isRadius, imad));

        private static FakeRecordReader Reader()
        {
            var reader = new FakeRecordReader();
            var record = reader.Add("000001:fo4.esm", "EXPL");
            record.Scalars["EXPL\\Damage"] = "300";
            record.Scalars["EXPL\\Force"] = "100";
            record.Scalars["EXPL\\InnerRadius"] = "100";
            record.Scalars["EXPL\\OuterRadius"] = "500";
            record.Scalars["EXPL\\Flags"] = "0";
            record.Scalars["EXPL\\StaggerMagnitude"] = "3";
            record.Scalars["EXPL\\ImageSpaceRadius"] = "900";
            record.Scalars["EXPL\\Enchantment"] = "000124:fo4.esm";
            record.Scalars["EXPL\\ImageSpaceModifier"] = "000123:fo4.esm";
            return reader;
        }

        [Fact]
        public void Falloff_IsFullInsideInnerRadius_AndQuadraticToOuter()
        {
            var explosion = Make();
            Assert.Equal(1.0, ExplosionDelivery.FalloffAt(explosion, 50));
            Assert.Equal(0.75, ExplosionDelivery.FalloffAt(explosion, 300));
            Assert.Equal(0.0, ExplosionDelivery.FalloffAt(explosion, 500));
            Assert.Equal(0.0, ExplosionDelivery.FalloffAt(explosion, 900));
        }

        [Fact]
        public void ResolveHits_AppliesFalloffDamage_AndFlagsKnockdownFromRecordMagnitude()
        {
            var explosion = Make(stagger: 3);
            var hits = ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("npc", 300)]);
            Assert.Single(hits);
            Assert.Equal(225.0, hits[0].MitigatedDamage);
            Assert.True(hits[0].Knockdown);
            var calm = ExplosionDelivery.ResolveHits(Make(stagger: 1), [new ExplosionTarget("npc", 300)]);
            Assert.False(calm[0].Knockdown);
            Assert.Empty(ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("far", 9999)]));
        }

        [Fact]
        public void ImpulseAt_IsRadial_CappedByGmSt_AndAbsentOutsideOuter()
        {
            var explosion = Make(force: 1000f);
            var impulse = ExplosionDelivery.ImpulseAt(explosion, 300, 400, 0, 250);
            Assert.NotNull(impulse);
            Assert.Equal(0.6, impulse!.DirectionX, 6);
            Assert.Equal(0.8, impulse.DirectionY, 6);
            Assert.Equal(KnockbackSettings.Default.ForceMaxValue, impulse.Force);
            Assert.Null(ExplosionDelivery.ImpulseAt(explosion, 1, 0, 0, 500));
            Assert.Null(ExplosionDelivery.ImpulseAt(explosion, 1, 0, 0, -1));
            Assert.Null(ExplosionDelivery.ImpulseAt(Make(force: 0), 1, 0, 0, 10));
        }

        [Fact]
        public void CameraEffects_ShakeUsesFalloff_AndImadUsesIsRadius()
        {
            var explosion = Make(isRadius: 900f, imad: "000123:fo4.esm");
            var inside = ExplosionDelivery.CameraEffectsAt(explosion, 450);
            Assert.Equal(0.234375, inside.ShakeStrength, 6);
            Assert.Equal("000123:fo4.esm", inside.ImageSpaceModifier);
            Assert.Equal(0.75, inside.ImageSpaceWeight, 6);
            var outside = ExplosionDelivery.CameraEffectsAt(explosion, 900);
            Assert.Equal(0.0, outside.ShakeStrength);
            Assert.Null(outside.ImageSpaceModifier);
            var noImad = ExplosionDelivery.CameraEffectsAt(Make(), 10);
            Assert.Null(noImad.ImageSpaceModifier);
            Assert.Equal(0.0, noImad.ImageSpaceWeight);
        }

        [Fact]
        public void RecordReader_CarriesIsRadiusAndImadLink()
        {
            var info = ExplosionRecords.Read(Reader(), "000001:fo4.esm");
            Assert.NotNull(info);
            Assert.Equal(900f, info!.ImageSpace!.Value.Radius);
            Assert.Equal("000123:fo4.esm", info.ImageSpace.Value.Modifier);
            Assert.Equal("000124:fo4.esm", info.ObjectEffect);
        }

        [Fact]
        public void RecordReader_AbsentIsRadiusAndImad_ReadAsNoEffect()
        {
            var reader = new FakeRecordReader();
            var record = reader.Add("000002:fo4.esm", "EXPL");
            record.Scalars["EXPL\\Damage"] = "10";
            record.Scalars["EXPL\\Force"] = "5";
            record.Scalars["EXPL\\InnerRadius"] = "0";
            record.Scalars["EXPL\\OuterRadius"] = "100";
            record.Scalars["EXPL\\Flags"] = "0";
            var info = ExplosionRecords.Read(reader, "000002:fo4.esm");
            Assert.NotNull(info);
            Assert.Equal(0f, info!.ImageSpace!.Value.Radius);
            Assert.Null(info.ImageSpace.Value.Modifier);
            Assert.Null(info.ObjectEffect);
        }

        [Theory]
        [InlineData("junk")]
        [InlineData("NaN")]
        [InlineData("Infinity")]
        public void RecordReader_InvalidIsRadius_SuppressesTheImageSpaceModifier(string radius)
        {
            var reader = Reader();
            reader.Records["000001:fo4.esm"].Scalars["EXPL\\ImageSpaceRadius"] = radius;
            var info = ExplosionRecords.Read(reader, "000001:fo4.esm");
            Assert.NotNull(info);
            Assert.Null(info!.ImageSpaceModifier);
            Assert.Null(ExplosionDelivery.CameraEffectsAt(info, 5000).ImageSpaceModifier);
        }

        [Fact]
        public void RecordReader_UnreadIsRadius_SuppressesTheImageSpaceModifier()
        {
            var reader = Reader();
            reader.Failing.Add("000001:fo4.esm|EXPL\\ImageSpaceRadius");
            var info = ExplosionRecords.Read(reader, "000001:fo4.esm");
            Assert.NotNull(info);
            Assert.Null(info!.ImageSpaceModifier);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("0")]
        public void RecordReader_NoIsRadius_KeepsTheModifierAtFullStrength(string? radius)
        {
            var reader = Reader();
            var scalars = reader.Records["000001:fo4.esm"].Scalars;
            if (radius is null) scalars.Remove("EXPL\\ImageSpaceRadius");
            else scalars["EXPL\\ImageSpaceRadius"] = radius;
            var effects = ExplosionDelivery.CameraEffectsAt(ExplosionRecords.Read(reader, "000001:fo4.esm")!, 5000);
            Assert.Equal("000123:fo4.esm", effects.ImageSpaceModifier);
            Assert.Equal(1.0, effects.ImageSpaceWeight);
        }

        [Fact]
        public void DamageFor_AnUnreadWeaponLandsNoDamage_EvenWithAddingPerks()
        {
            var damage = ExplosionDelivery.DamageFor(Flagged(0u), 0.75, null, value => value + 25, value => value + 5, weaponUnread: true);
            Assert.Equal(0.0, damage.Health);
            Assert.Empty(damage.Typed);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void WeaponTypedRead_NoWeaponIsNotAFailedLookup(string? key)
        {
            Assert.True(WeaponDamageChannels.TryReadFor(null, key, out var withoutRecords));
            Assert.True(WeaponDamageChannels.TryReadFor(Reader(), key, out var withRecords));
            Assert.Null(withoutRecords);
            Assert.Null(withRecords);
        }

        [Theory]
        [InlineData("junk")]
        [InlineData("000999:fo4.esm")]
        [InlineData("000001:fo4.esm")]
        public void WeaponTypedRead_AnInvalidMissingOrNonWeaponKeyIsUnread(string key)
        {
            Assert.False(WeaponDamageChannels.TryReadFor(Reader(), key, out var typed));
            Assert.Null(typed);
        }

        [Fact]
        public void WeaponTypedRead_AWeaponWithoutALoadOrderIsUnread()
        {
            Assert.False(WeaponDamageChannels.TryReadFor(null, "000100:fo4.esm", out var typed));
            Assert.Null(typed);
        }

        [Fact]
        public void WeaponTypedRead_AReadWeaponCarriesItsTypedDamage_AndAFailedReadIsUnread()
        {
            var reader = new FakeRecordReader();
            var weapon = reader.Add("000100:fo4.esm", "WEAP");
            Assert.True(WeaponDamageChannels.TryReadFor(reader, "000100:fo4.esm", out var none));
            Assert.Empty(none!);
            weapon.Lists["WEAP\\DamageType"] = ["000101:fo4.esm"];
            weapon.Lists["WEAP\\DamageAmount"] = ["40"];
            Assert.True(WeaponDamageChannels.TryReadFor(reader, "000100:fo4.esm", out var typed));
            Assert.Equal(40.0, Assert.Single(typed!).Amount);
            reader.Failing.Add("000100:fo4.esm|WEAP\\DamageAmount");
            Assert.False(WeaponDamageChannels.TryReadFor(reader, "000100:fo4.esm", out var unread));
            Assert.Null(unread);
        }

        private static readonly ExplosionFlagMasks Masks = new(16u, 4u, 8u);

        private static ExplosionInfo Flagged(uint flags, int stagger = 0, float damage = 100f) =>
            new(new ExplosionBlast(damage, 100f, flags, stagger), new ExplosionRadii(100f, 500f)) { FlagMasks = Masks };

        [Theory]
        [InlineData(0.0, 100.0)]
        [InlineData(100.0, 100.0)]
        [InlineData(300.0, 75.0)]
        [InlineData(400.0, 43.75)]
        [InlineData(500.0, 0.0)]
        [InlineData(600.0, 0.0)]
        public void DamageFor_ScalesHealthByTheQuadraticPower(double distance, double expected)
        {
            var explosion = Flagged(0u);
            var power = ExplosionDelivery.FalloffAt(explosion, distance);
            Assert.Equal(expected, ExplosionDelivery.DamageFor(explosion, power).Health, 9);
            Assert.Equal(expected > 0 ? 1 : 0, ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("npc", distance)]).Count);
        }

        [Fact]
        public void Falloff_WithOuterEqualToInner_ReachesOnlyTheInnerRadius()
        {
            var explosion = Make(inner: 100f, outer: 100f);
            Assert.Equal(1.0, ExplosionDelivery.FalloffAt(explosion, 100));
            Assert.Equal(0.0, ExplosionDelivery.FalloffAt(explosion, 101));
        }

        [Theory]
        [InlineData(100f, 500f, 500f)]
        [InlineData(100f, 0f, 100f)]
        [InlineData(300f, 100f, 300f)]
        public void ReachOf_IsTheLargerOfTheTwoRadii(float inner, float outer, float expected)
        {
            Assert.Equal(expected, ExplosionDelivery.ReachOf(Make(inner: inner, outer: outer)));
        }

        [Fact]
        public void InReach_IncludesExactlyTheReach_ExcludesBeyondIt_AndZeroReachIncludesNothing()
        {
            var explosion = Make(inner: 100f, outer: 500f);
            Assert.True(ExplosionDelivery.InReach(explosion, 500));
            Assert.False(ExplosionDelivery.InReach(explosion, 500.0001));
            Assert.False(ExplosionDelivery.InReach(Make(inner: 0f, outer: 0f), 0));
            Assert.False(ExplosionDelivery.InReach(null!, 0));
        }

        [Fact]
        public void InnerRadiusOnly_HasFullPowerExactlyAtItsInnerRadius()
        {
            var explosion = Make(inner: 100f, outer: 0f);
            Assert.True(ExplosionDelivery.InReach(explosion, 100));
            Assert.Equal(1.0, ExplosionDelivery.FalloffAt(explosion, 100));
        }

        [Fact]
        public void ResolveHits_BlockedTargetIsSkipped_UnlessTheRecordIgnoresLineOfSight()
        {
            var blocked = new ExplosionTarget("npc", 300, Visible: false);
            Assert.Empty(ExplosionDelivery.ResolveHits(Flagged(0u), [blocked]));
            Assert.Single(ExplosionDelivery.ResolveHits(Flagged(16u), [blocked]));
        }

        [Fact]
        public void CameraEffects_ReachABlockedPlayerBeyondTheDamageRadius()
        {
            var explosion = Make(outer: 200f, isRadius: 1000f, imad: "000123:fo4.esm");
            Assert.Empty(ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("player", 500, IsPlayer: true, Visible: false)]));
            Assert.Equal(0.75, ExplosionDelivery.CameraEffectsAt(explosion, 500).ImageSpaceWeight, 9);
        }

        [Fact]
        public void CameraEffects_NoImageSpaceRadius_IsFullStrength()
        {
            var effects = ExplosionDelivery.CameraEffectsAt(Make(imad: "000123:fo4.esm"), 5000);
            Assert.Equal("000123:fo4.esm", effects.ImageSpaceModifier);
            Assert.Equal(1.0, effects.ImageSpaceWeight);
        }

        [Theory]
        [InlineData(12u, false, true)]
        [InlineData(12u, true, false)]
        [InlineData(4u, false, true)]
        [InlineData(4u, true, true)]
        [InlineData(0u, false, false)]
        [InlineData(0u, true, false)]
        public void ResolveHits_KnockdownAndPushFollowTheRecordFlags(uint flags, bool isPlayer, bool expected)
        {
            var hit = Assert.Single(ExplosionDelivery.ResolveHits(Flagged(flags, stagger: 3), [new ExplosionTarget("t", 300, IsPlayer: isPlayer)]));
            Assert.Equal(expected, hit.Knockdown);
            Assert.Equal(expected ? 75.0 : 0.0, hit.Force);
        }

        [Fact]
        public void HitStagger_StaysBelowKnockdown_WhenTheFlagsRefuseIt()
        {
            Assert.Equal(2, Flagged(0u, stagger: 4).HitStaggerFor(false));
            Assert.Equal(1, Flagged(0u, stagger: 1).HitStaggerFor(false));
            Assert.Equal(4, Flagged(4u, stagger: 4).HitStaggerFor(false));
            Assert.Equal(4, Make(stagger: 4).HitStaggerFor(false));
            Assert.Null(Make().FlagKnockdown(false));
        }

        [Fact]
        public void DamageFor_ScalesWeaponTypedDamage_AndRunsOwnerThenTargetPerksOnHealthOnly()
        {
            var damage = ExplosionDelivery.DamageFor(Flagged(0u), 0.75, [new WeaponTypedDamage("000200:fo4.esm", 40)], value => value + 25, value => value * 2);
            Assert.Equal(200.0, damage.Health, 9);
            Assert.Equal(30.0, Assert.Single(damage.Typed).Amount, 9);
        }

        [Theory]
        [InlineData(false, 1f)]
        [InlineData(true, 0f)]
        public void EffectDamage_KillsAProtectedActorOnlyWhenThePlayerCastIt(bool casterIsPlayer, float health)
        {
            var state = new ActorState(10, null) { Protection = ActorProtection.Protected };
            state.SetHealth(100f);
            var target = ActorStateTarget.CastBy(state, "caster", casterIsPlayer);
            Assert.True(target.Change(TrackedActorValue.Health, -500));
            Assert.Equal(health, state.Health);
        }

        [Fact]
        public void EffectDamage_WithNoCaster_KillsWithoutBlame()
        {
            var state = new ActorState(10, null);
            state.SetHealth(100f);
            Assert.True(ActorStateTarget.CastBy(state, null, false).Change(TrackedActorValue.Health, -500));
            Assert.True(state.IsDead);
            Assert.Null(state.Killer);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TimedEffectDamage_StopsOnceTheStruckActorNoLongerHoldsTheReference(bool replaced)
        {
            var state = new ActorState(10, null);
            state.SetHealth(100f);
            var struck = new object();
            object? registered = struck;
            var applier = new EffectApplier();
            var target = ActorStateTarget.CastBy(state, "caster", true, ActorStateTarget.WhileRegistered(struck, () => true, () => registered));
            applier.Apply(target, new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 200, 10));
            applier.Tick(2);
            Assert.Equal(60f, state.Health);
            registered = replaced ? new object() : null;
            applier.Tick(8);
            Assert.Equal(60f, state.Health);
            Assert.False(state.IsDead);
            Assert.Equal(0, applier.Active);
        }

        [Fact]
        public void EffectDamage_ReportsTheFirstDamageOnly()
        {
            var state = new ActorState(10, null);
            state.SetHealth(100f);
            var reported = new List<float?>();
            var target = ActorStateTarget.CastBy(state, "caster", true, firstHit: () => reported.Add(state.Health));
            var applier = new EffectApplier();
            applier.Apply(target, new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 40, 4));
            Assert.Empty(reported);
            applier.Tick(1);
            applier.Tick(1);
            applier.Apply(target, new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, 5, 0));
            Assert.Equal(75f, state.Health);
            Assert.Equal(new float?[] { 90f }, reported);
        }

        [Fact]
        public void Geometry_ClosestPointIsOnTheBodySurface()
        {
            var side = ExplosionGeometry.ClosestOnCapsule(new(4f, 0f, 0f), 2f, 0.5f);
            Assert.Equal(new System.Numerics.Vector3(0.5f, 0f, 0f), side);
            var below = ExplosionGeometry.ClosestOnCapsule(new(0f, -4.5f, 0f), 2f, 0.5f);
            Assert.Equal(new System.Numerics.Vector3(0f, -1f, 0f), below);
            var inside = ExplosionGeometry.ClosestOnCapsule(new(0.1f, 0.2f, 0f), 2f, 0.5f);
            Assert.Equal(new System.Numerics.Vector3(0.1f, 0.2f, 0f), inside);
            var box = ExplosionGeometry.ClosestOnBox(new(5f, 0f, -5f), new(2f, 2f, 4f));
            Assert.Equal(new System.Numerics.Vector3(1f, 0f, -2f), box);
        }

        [Fact]
        public void RecordReader_WrongSignature_IsRefused()
        {
            var reader = new FakeRecordReader();
            reader.Add("000003:fo4.esm", "STAT");
            Assert.Null(ExplosionRecords.Read(reader, "000003:fo4.esm"));
        }

        [Fact]
        public void ResolveHits_ZeroDamageExplosion_StillKnocksDown()
        {
            var explosion = Make(damage: 0f, stagger: 3);
            var hits = ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("npc", 300)]);
            Assert.Single(hits);
            Assert.Equal(0.0, hits[0].MitigatedDamage);
            Assert.True(hits[0].Knockdown);
            Assert.Equal(75.0, hits[0].Force);
        }

        [Fact]
        public void ResolveHits_FullyMitigatedDamage_StillKnocksDown()
        {
            var explosion = Make(damage: 300f, stagger: 3);
            var hits = ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("npc", 300, double.PositiveInfinity)], TestResistance.Every(TestResistance.Rule()));
            Assert.Single(hits);
            Assert.True(hits[0].MitigatedDamage < 300.0);
            Assert.True(hits[0].Knockdown);
            var zeroDamage = Make(damage: 0f, stagger: 1);
            Assert.False(ExplosionDelivery.ResolveHits(zeroDamage, [new ExplosionTarget("npc", 300)])[0].Knockdown);
        }

        [Fact]
        public void ImpulseAt_ZeroDamageExplosion_StillDeliversBlast()
        {
            var explosion = Make(damage: 0f, stagger: 3, force: 100f);
            var impulse = ExplosionDelivery.ImpulseAt(explosion, 3, 4, 0, 250);
            Assert.NotNull(impulse);
            Assert.Equal(0.6, impulse!.DirectionX, 6);
            Assert.Equal(0.8, impulse.DirectionY, 6);
            Assert.Equal(85.9375, impulse.Force);
        }

        [Fact]
        public void CameraEffects_ShakeSecondsUsesKnockbackTime()
        {
            var explosion = Make(isRadius: 900f, imad: "000123:fo4.esm");
            var custom = ExplosionDelivery.CameraEffectsAt(explosion, 450, new KnockbackSettings(TimeSeconds: 0.9, ForceMax: 40));
            Assert.Equal(0.9, custom.ShakeSeconds, 6);
            Assert.Equal(0.234375, custom.ShakeStrength, 6);
            var vanilla = ExplosionDelivery.CameraEffectsAt(explosion, 450);
            Assert.Equal(KnockbackSettings.Default.TimeSecondsValue, vanilla.ShakeSeconds);
            var outside = ExplosionDelivery.CameraEffectsAt(explosion, 900, new KnockbackSettings(TimeSeconds: 0.9, ForceMax: 40));
            Assert.Equal(0.0, outside.ShakeStrength);
            Assert.Equal(0.9, outside.ShakeSeconds, 6);
        }

        [Fact]
        public void KnockbackSettings_ReadGmStTunables()
        {
            var reader = new FakeRecordReader();
            var time = reader.Add("000010:fo4.esm", "GMST", KnockbackSettings.TimeSetting);
            time.Scalars[GmstSettings.FloatPath] = "0.45";
            var force = reader.Add("000011:fo4.esm", "GMST", KnockbackSettings.ForceMaxSetting);
            force.Scalars[GmstSettings.FloatPath] = "200";
            var settings = KnockbackRecordSettings.Read(reader);
            Assert.Equal(0.45, settings.TimeSeconds, 6);
            Assert.Equal(200.0, settings.ForceMax, 6);
        }

        [Fact]
        public void KnockbackSettings_MissingGmSt_KeepsVanillaDefaults()
        {
            var settings = KnockbackRecordSettings.Read(new FakeRecordReader());
            Assert.Equal(KnockbackSettings.Default.TimeSeconds, settings.TimeSeconds);
            Assert.Equal(KnockbackSettings.Default.ForceMax, settings.ForceMax);
        }
    }
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

public class PlacedMineTests
{
    const string Proj = "000E40:Test.esm", Expl = "000E41:Test.esm", Weap = "000E42:Test.esm", Ref = "000E43:Test.esm";

    static FakeRecordReader Reader(string proximity)
    {
        var reader = new FakeRecordReader();
        var proj = reader.Add(Proj, "PROJ", "TestMineProjectile");
        proj.Scalars["PROJ\\Speed"] = "0";
        proj.Scalars["PROJ\\Flags"] = (ProjectileFlagNames.MaskOf(ProjectileFlagNames.Mine) | ProjectileFlagNames.MaskOf(ProjectileFlagNames.Proximity))
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        proj.Scalars["PROJ\\ExplosionProximity"] = proximity;
        proj.Scalars["PROJ\\ExplosionType"] = Expl;
        proj.Scalars["PROJ\\DefaultWeaponSource"] = Weap;
        reader.Add(Weap, "WEAP", "TestMine", "Test Mine");
        return reader;
    }

    [Fact]
    public void PlacedMineReadsExplosionAndItemFromRecords()
    {
        var mine = PlacedMines.Read(Reader("128"), Proj);
        Assert.NotNull(mine);
        Assert.Equal(Expl, mine.Projectile.ExplosionKey);
        Assert.Equal(Weap, mine.ItemKey);
        Assert.Equal("Test Mine", mine.Name);
        Assert.Null(PlacedMines.Read(Reader("128"), Weap));
    }

    [Fact]
    public void PlacedMineTripsOnceAndOnlyInsideItsRadius()
    {
        var mine = PlacedMines.Read(Reader("128"), Proj)!;
        var ledger = new ContainerLedger();
        Assert.False(PlacedMines.Trip(mine, Ref, ledger, mine.Projectile.TriggerRadius + 0.1));
        Assert.False(ledger.IsTaken(Ref));
        Assert.True(PlacedMines.Trip(mine, Ref, ledger, mine.Projectile.TriggerRadius * 0.5));
        Assert.False(PlacedMines.Trip(mine, Ref, ledger, 0));
    }

    [Fact]
    public void DisarmedPlacedMineGivesItsItemAndStaysGoneAfterReload()
    {
        var mine = PlacedMines.Read(Reader("128"), Proj)!;
        var ledger = new ContainerLedger();
        var items = new PlayerItems();
        Assert.True(PlacedMines.Disarm(mine, Ref, ledger, items));
        Assert.False(PlacedMines.Disarm(mine, Ref, ledger, items));
        Assert.Equal(1, items.CountOf(Weap));

        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, items), loaded, new PlayerItems());
        Assert.True(loaded.IsTaken(Ref));
        Assert.False(PlacedMines.Trip(mine, Ref, loaded, 0));
    }
}
}
