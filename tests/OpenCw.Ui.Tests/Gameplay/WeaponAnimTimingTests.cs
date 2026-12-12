using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public class WeaponAnimTimingTests
{
    private const string RifleKey = "Fallout4.esm:00004822";
    private const string AmmoKey = "Fallout4.esm:0001F66B";

    private static WeaponInfo SampleRifle(double fireSeconds = 0.25, double reloadSeconds = 2.0, double attackSeconds = 0.6) =>
        new(
            AnimationType: 8,
            AmmoKey: AmmoKey,
            Capacity: 6,
            BaseDamage: 24,
            Reach: 1.0,
            MaxRange: 100.0,
            ProjectileCount: 1,
            Flags: 0,
            FireSeconds: fireSeconds,
            ReloadSeconds: reloadSeconds,
            AttackSeconds: attackSeconds);

    private static (WeaponController Controller, List<WeaponAnimPhase> Phases) BuildController(WeaponInfo rifle, int reserve = 24)
    {
        var items = new PlayerItems();
        items.Add(RifleKey, 1);
        items.Add(AmmoKey, reserve);
        var controller = new WeaponController(items);
        var phases = new List<WeaponAnimPhase>();
        controller.AnimPhase += e => phases.Add(e.Phase);
        Assert.True(controller.Equip(RifleKey, rifle, clip: 0));
        controller.Draw();
        return (controller, phases);
    }

    [Fact]
    public void ReadFrom_reads_weap_durations_and_marker_fractions_and_returns_zero_for_non_scaled_phases()
    {
        var reader = new FakeRecordReader();
        var weap = reader.Add(RifleKey, "WEAP", "HuntingRifle", "Hunting Rifle");
        weap.Scalars["WEAP\\AnimationType"] = "8";
        weap.Scalars["WEAP\\Capacity"] = "5";
        weap.Scalars["WEAP\\BaseDamage"] = "37";
        weap.Scalars["WEAP\\AnimationFireSeconds"] = "0.4";
        weap.Scalars["WEAP\\AnimationReloadSeconds"] = "2.5";
        weap.Scalars["WEAP\\AnimationAttackSeconds"] = "0.7";
        weap.Links["WEAP\\Ammo"] = [AmmoKey];
        var ammo = reader.Add(AmmoKey, "AMMO", "Ammo308");
        ammo.Scalars["AMMO\\Damage"] = "5";

        var timings = WeaponAnimTimings.ReadFrom(reader, RifleKey, (animType, marker) =>
            animType == 8 && marker == "MagIn" ? 0.4 :
            animType == 8 && marker == "Bolt" ? 0.8 : null);

        Assert.NotNull(timings);
        Assert.Equal(RifleKey, timings!.WeaponKey);
        Assert.Equal(0.4, timings.DurationFor(WeaponAnimPhase.Fire), 6);
        Assert.Equal(2.5, timings.DurationFor(WeaponAnimPhase.Reload), 6);
        Assert.Equal(0.0, timings.DurationFor(WeaponAnimPhase.Equip), 6);
        Assert.Equal(0.0, timings.DurationFor(WeaponAnimPhase.Sheathe), 6);
        Assert.Equal(0.0, timings.DurationFor(WeaponAnimPhase.MagIn), 6);
        Assert.Equal(0.0, timings.DurationFor(WeaponAnimPhase.Bolt), 6);
        Assert.Equal(0.0, timings.DurationFor(WeaponAnimPhase.ReloadComplete), 6);
        Assert.Equal(1.0, timings.MagInSeconds!.Value, 6);
        Assert.Equal(2.0, timings.BoltSeconds!.Value, 6);
    }

    [Fact]
    public void Reloading_same_weapon_twice_raises_magin_bolt_and_complete_both_times()
    {
        var rifle = SampleRifle(reloadSeconds: 2.0);
        var timings = WeaponAnimTimings.Of(rifle, magInSeconds: 0.8, boltSeconds: 1.5, weaponKey: RifleKey);
        var (controller, phases) = BuildController(rifle);
        Assert.True(controller.SetReloadEvents(timings.ReloadEvents(), timings.ReloadSeconds));

        Assert.True(controller.Reload());
        controller.Update(0.9);
        controller.Update(0.7);
        controller.Update(0.5);

        Assert.Equal([WeaponAnimPhase.MagIn, WeaponAnimPhase.Bolt, WeaponAnimPhase.ReloadComplete], phases);
        Assert.Equal(rifle.Capacity, controller.Clip);

        phases.Clear();
        Assert.True(controller.TryConsumeRound());
        Assert.True(controller.Reload());
        controller.Update(0.9);
        controller.Update(0.7);
        controller.Update(0.5);

        Assert.Equal([WeaponAnimPhase.MagIn, WeaponAnimPhase.Bolt, WeaponAnimPhase.ReloadComplete], phases);
    }

    [Fact]
    public void Mid_reload_SetReloadEvents_updates_pending_events_and_remaining_duration()
    {
        var rifle = SampleRifle(reloadSeconds: 2.0);
        var initial = WeaponAnimTimings.Of(rifle, magInSeconds: 1.0, boltSeconds: 1.8, weaponKey: RifleKey);
        var updated = WeaponAnimTimings.Of(rifle, magInSeconds: 0.4, boltSeconds: 1.2, weaponKey: RifleKey);
        var (controller, phases) = BuildController(rifle);
        Assert.True(controller.SetReloadEvents(initial.ReloadEvents(), 2.0));

        Assert.True(controller.Reload());
        controller.Update(0.5);
        Assert.Empty(phases);

        Assert.True(controller.SetReloadEvents(updated.ReloadEvents(), 1.5));
        controller.Update(0.8);
        Assert.Equal([WeaponAnimPhase.Bolt], phases);
        Assert.Equal(WeaponState.Reloading, controller.State);

        controller.Update(0.3);
        Assert.Equal([WeaponAnimPhase.Bolt, WeaponAnimPhase.ReloadComplete], phases);
        Assert.Equal(WeaponState.Ready, controller.State);
    }

    [Fact]
    public void Mid_reload_SetReloadEvents_finishes_when_new_duration_already_elapsed()
    {
        var rifle = SampleRifle(reloadSeconds: 2.0);
        var (controller, phases) = BuildController(rifle);
        Assert.True(controller.SetReloadEvents([], 2.0));

        Assert.True(controller.Reload());
        controller.Update(1.2);
        Assert.Equal(WeaponState.Reloading, controller.State);

        Assert.True(controller.SetReloadEvents([], 1.0));
        Assert.Equal(WeaponState.Ready, controller.State);
        Assert.Equal([WeaponAnimPhase.ReloadComplete], phases);
    }

    [Fact]
    public void Single_large_step_raises_magin_before_bolt_and_checks_synced_timestamps()
    {
        var rifle = SampleRifle(reloadSeconds: 2.0);
        var first = WeaponAnimTimings.Of(rifle, magInSeconds: 0.6, boltSeconds: 1.2, weaponKey: RifleKey);
        var shifted = WeaponAnimTimings.Of(rifle, magInSeconds: 0.7, boltSeconds: 1.3, weaponKey: RifleKey);
        var (controller, phases) = BuildController(rifle);

        Assert.True(controller.SetReloadEvents(first.ReloadEvents(), first.ReloadSeconds));
        Assert.True(controller.HasSyncedReloadEvents(first.ReloadEvents(), first.ReloadSeconds));
        Assert.False(controller.HasSyncedReloadEvents(shifted.ReloadEvents(), shifted.ReloadSeconds));

        Assert.True(controller.Reload());
        controller.Update(2.1);

        Assert.Equal([WeaponAnimPhase.MagIn, WeaponAnimPhase.Bolt, WeaponAnimPhase.ReloadComplete], phases);
    }

    [Fact]
    public void TimingCache_caches_positive_and_negative_reads_and_invalidates_on_key_weapon_or_session_change()
    {
        var rifle = SampleRifle(reloadSeconds: 2.0);
        var moddedRifle = SampleRifle(reloadSeconds: 1.4);
        int reads = 0;
        bool hasSession = true;
        WeaponAnimTimings? nextRead = WeaponAnimTimings.Of(rifle, magInSeconds: 0.7, boltSeconds: 1.4, weaponKey: RifleKey);

        var cache = new WeaponTimingCache(
            _ => { reads++; return nextRead; },
            () => hasSession,
            _ => true);

        var first = cache.GetOrResolve(rifle, RifleKey, session: 1);
        var second = cache.GetOrResolve(rifle, RifleKey, session: 1);
        Assert.Same(first, second);
        Assert.Equal(1, reads);
        Assert.False(cache.NeedsClipRetry);

        nextRead = null;
        Assert.Null(cache.GetOrResolve(rifle, RifleKey, session: 2));
        Assert.Null(cache.GetOrResolve(rifle, RifleKey, session: 2));
        Assert.Equal(2, reads);

        nextRead = WeaponAnimTimings.Of(moddedRifle, magInSeconds: 0.5, boltSeconds: 1.0, weaponKey: RifleKey);
        var updated = cache.GetOrResolve(moddedRifle, RifleKey, session: 2);
        Assert.Same(nextRead, updated);
        Assert.Equal(3, reads);

        hasSession = false;
        nextRead = null;
        var fallback = cache.GetOrResolve(moddedRifle, "Fallout4.esm:00009999", session: 2);
        Assert.NotNull(fallback);
        Assert.Equal(1.4, fallback!.ReloadSeconds, 6);
        Assert.Same(fallback, cache.GetOrResolve(moddedRifle, "Fallout4.esm:00009999", session: 2));
        Assert.Equal(4, reads);
    }

    [Fact]
    public void TimingCache_retries_late_reload_clip_and_refreshes_markers_when_clip_arrives()
    {
        var rifle = SampleRifle(reloadSeconds: 2.0);
        bool clipAvailable = false;
        int reads = 0;

        var cache = new WeaponTimingCache(
            key =>
            {
                reads++;
                return clipAvailable
                    ? WeaponAnimTimings.Of(rifle, magInSeconds: 0.8, boltSeconds: 1.6, weaponKey: key)
                    : WeaponAnimTimings.Of(rifle, ReloadMarkers.None, weaponKey: key);
            },
            () => true,
            _ => clipAvailable,
            retrySeconds: 2f);

        var initial = cache.GetOrResolve(rifle, RifleKey, session: 1);
        Assert.NotNull(initial);
        Assert.Null(initial!.MagInSeconds);
        Assert.True(cache.NeedsClipRetry);
        Assert.Equal(1, reads);

        Assert.False(cache.PollLateReloadClip(1.0f, rifle));
        Assert.Same(initial, cache.GetOrResolve(rifle, RifleKey, session: 1));
        Assert.Equal(1, reads);

        Assert.False(cache.PollLateReloadClip(1.1f, rifle));
        Assert.True(cache.NeedsClipRetry);
        Assert.Equal(1, reads);

        clipAvailable = true;
        Assert.False(cache.PollLateReloadClip(1.0f, rifle));
        Assert.True(cache.PollLateReloadClip(1.1f, rifle));
        Assert.False(cache.NeedsClipRetry);

        var refreshed = cache.GetOrResolve(rifle, RifleKey, session: 1);
        Assert.NotNull(refreshed);
        Assert.Equal(0.8, refreshed!.MagInSeconds!.Value, 6);
        Assert.Equal(1.6, refreshed.BoltSeconds!.Value, 6);
        Assert.Equal(2, reads);
    }
}
