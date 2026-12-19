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
            record.Scalars["EXPL\\ISRadius"] = "900";
            record.Scalars["EXPL\\ImageSpaceModifier"] = "000123:fo4.esm";
            return reader;
        }

        [Fact]
        public void Falloff_IsFullInsideInnerRadius_AndLinearToOuter()
        {
            var explosion = Make();
            Assert.Equal(1.0, ExplosionDelivery.FalloffAt(explosion, 50));
            Assert.Equal(0.5, ExplosionDelivery.FalloffAt(explosion, 300));
            Assert.Equal(0.0, ExplosionDelivery.FalloffAt(explosion, 500));
            Assert.Equal(0.0, ExplosionDelivery.FalloffAt(explosion, 900));
        }

        [Fact]
        public void ResolveHits_AppliesFalloffDamage_AndFlagsKnockdownFromRecordMagnitude()
        {
            var explosion = Make(stagger: 3);
            var hits = ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("npc", 300)]);
            Assert.Single(hits);
            Assert.Equal(150.0, hits[0].MitigatedDamage);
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
            Assert.Equal(0.125, inside.ShakeStrength, 6);
            Assert.Equal("000123:fo4.esm", inside.ImageSpaceModifier);
            Assert.Equal(0.5, inside.ImageSpaceWeight, 6);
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
            Assert.Equal(50.0, hits[0].Force);
        }

        [Fact]
        public void ResolveHits_FullyMitigatedDamage_StillKnocksDown()
        {
            var explosion = Make(damage: 300f, stagger: 3);
            var hits = ExplosionDelivery.ResolveHits(explosion, [new ExplosionTarget("npc", 300, double.PositiveInfinity)]);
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
            Assert.Equal(62.5, impulse.Force);
        }

        [Fact]
        public void CameraEffects_ShakeSecondsUsesKnockbackTime()
        {
            var explosion = Make(isRadius: 900f, imad: "000123:fo4.esm");
            var custom = ExplosionDelivery.CameraEffectsAt(explosion, 450, new KnockbackSettings(TimeSeconds: 0.9, ForceMax: 40));
            Assert.Equal(0.9, custom.ShakeSeconds, 6);
            Assert.Equal(0.125, custom.ShakeStrength, 6);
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
