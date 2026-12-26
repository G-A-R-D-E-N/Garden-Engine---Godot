using System.Numerics;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class TracerRulesTests
{
    [Fact]
    public void TracerColorConvertsLightBytesAndProvidesNeutral()
    {
        var c = TracerColor.FromLightBytes(255, 128, 0);
        Assert.Equal(1f, c.R, 5);
        Assert.Equal(128f / 255f, c.G, 5);
        Assert.Equal(0f, c.B, 5);
        Assert.Equal(new TracerColor(1f, 1f, 1f), TracerColor.Neutral);
    }

    [Fact]
    public void MuzzleAndTracerColorResolveViaAmmoProjectileAndModOverride()
    {
        var reader = new FakeRecordReader();
        var light = reader.Add("L1", "LIGH");
        light.Scalars[LightRows.RedPath] = "255";
        light.Scalars[LightRows.GreenPath] = "51";
        light.Scalars[LightRows.BluePath] = "0";
        var ammoProj = reader.Add("P1", "PROJ");
        ammoProj.Scalars["PROJ\\Model"] = @"Effects\Bullet.nif";
        ammoProj.Scalars["PROJ\\MuzzleFlashModel"] = @"Effects\Muzzle10mm.nif";
        ammoProj.Scalars["PROJ\\MuzzleFlashDuration"] = "0.12";
        ammoProj.Scalars["PROJ\\Light"] = "L1";
        var modProj = reader.Add("P2", "PROJ");
        modProj.Scalars["PROJ\\MuzzleFlashModel"] = @"Effects\MuzzleLaser.nif";
        var ammo = reader.Add("A1", "AMMO");
        ammo.Scalars["AMMO\\Projectile"] = "P1";
        var weap = reader.Add("W1", "WEAP");
        weap.Scalars["WEAP\\Ammo"] = "A1";

        var muzzle = ProjectileEffectRecords.MuzzleFor(reader, "W1", default, default);
        Assert.NotNull(muzzle);
        Assert.Equal(@"Effects\Muzzle10mm.nif", muzzle.ModelPath);
        Assert.Equal(0.12, muzzle.DurationSeconds, 5);
        Assert.Equal(TracerColor.FromLightBytes(255, 51, 0), ProjectileEffectRecords.TracerColorFor(reader, "W1"));

        var modded = ProjectileEffectRecords.MuzzleFor(reader, "W1", default, default, "P2");
        Assert.NotNull(modded);
        Assert.Equal(@"Effects\MuzzleLaser.nif", modded.ModelPath);
        Assert.Null(ProjectileEffectRecords.TracerColorFor(reader, "W1", "P2"));
    }

    [Fact]
    public void MuzzleOriginOffsetsAlongCameraAxes()
    {
        var origin = MuzzleOrigin.Compute(new Vector3(1, 2, 3), -Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
        Assert.Equal(1 + MuzzleOrigin.Right, origin.X, 5);
        Assert.Equal(2 - MuzzleOrigin.Down, origin.Y, 5);
        Assert.Equal(3 - MuzzleOrigin.Forward, origin.Z, 5);
    }

    [Fact]
    public void MuzzleOriginResolvesWeaponBoneBeforeHandFallback()
    {
        Assert.Equal(4, MuzzleOrigin.ResolveBoneIndex(name => name switch { "Weapon" => 4, "RArm_Hand" => 7, _ => -1 }));
        Assert.Equal(9, MuzzleOrigin.ResolveBoneIndex(name => name == "WEAPON" ? 9 : -1));
        Assert.Equal(7, MuzzleOrigin.ResolveBoneIndex(name => name == "RArm_Hand" ? 7 : -1));
        Assert.Equal(-1, MuzzleOrigin.ResolveBoneIndex(_ => -1));
    }

    [Fact]
    public void SpawnFillsDistinctSlotsThenExpires()
    {
        var pool = new TracerPoolState(3);
        var slots = new[] { pool.Spawn(0.1f), pool.Spawn(0.1f), pool.Spawn(0.1f) };
        Assert.Equal(3, slots.Distinct().Count());
        Assert.Equal(3, pool.ActiveCount);
        pool.Advance(0.2f);
        Assert.Equal(0, pool.ActiveCount);
        Assert.False(pool.IsActive(0));
    }

    [Fact]
    public void FullPoolRecyclesWithoutExceedingCapacity()
    {
        var pool = new TracerPoolState(2);
        var first = pool.Spawn();
        pool.Spawn();
        var recycled = pool.Spawn();
        Assert.Equal(first, recycled);
        Assert.Equal(2, pool.ActiveCount);
        Assert.InRange(recycled, 0, pool.Capacity - 1);
    }

    [Fact]
    public void FreedSlotIsReusedBeforeRecycling()
    {
        var pool = new TracerPoolState(2);
        var a = pool.Spawn(0.05f);
        var b = pool.Spawn(1f);
        pool.Advance(0.06f);
        Assert.False(pool.IsActive(a));
        var c = pool.Spawn(0.05f);
        Assert.Equal(a, c);
        Assert.Equal(2, pool.ActiveCount);
        Assert.True(pool.IsActive(b));
        Assert.Equal(b, pool.Spawn(0.05f));
        Assert.Equal(2, pool.ActiveCount);
    }

    [Fact]
    public void AlphaFadesLinearlyToZero()
    {
        var pool = new TracerPoolState(1);
        var slot = pool.Spawn(0.1f);
        Assert.Equal(1f, pool.Alpha(slot), 5);
        pool.Advance(0.05f);
        Assert.Equal(0.5f, pool.Alpha(slot), 3);
        pool.Advance(0.06f);
        Assert.Equal(0f, pool.Alpha(slot), 5);
    }

    [Fact]
    public void InvalidAdvanceAndCapacityAreRejectedOrIgnored()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TracerPoolState(0));
        var pool = new TracerPoolState(1);
        pool.Spawn();
        pool.Advance(float.NaN);
        pool.Advance(-1f);
        Assert.Equal(1, pool.ActiveCount);
    }
}
