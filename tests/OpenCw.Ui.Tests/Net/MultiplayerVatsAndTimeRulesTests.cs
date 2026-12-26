using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Session;
using Xunit;

namespace OpenCw.Ui.Tests.Net;

public sealed class MultiplayerVatsAndTimeRulesTests
{
    [Fact]
    public void ConsensusSlowMo_RequiresAllCombatClusterPlayersInVatsInSameCell()
    {
        var vats = new MultiplayerVatsAuthority();
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var cluster = new (PlayerId, string?)[] { (p1, "Vault81Secret"), (p2, "Vault81Secret") };

        vats.EnterVats(p1, "Vault81Secret");
        Assert.False(vats.IsConsensusSlowMoActive(cluster, VatsMode.RealTime));
        Assert.False(vats.IsConsensusSlowMoActive(cluster, VatsMode.ConsensusSlowMotion));

        vats.EnterVats(p2, "Commonwealth");
        Assert.False(vats.IsConsensusSlowMoActive(cluster, VatsMode.ConsensusSlowMotion));

        vats.EnterVats(p2, "Vault81Secret");
        Assert.True(vats.IsConsensusSlowMoActive(cluster, VatsMode.ConsensusSlowMotion));
        Assert.False(vats.IsConsensusSlowMoActive(cluster, VatsMode.RealTime));

        vats.ExitVats(p1);
        Assert.False(vats.IsConsensusSlowMoActive(cluster, VatsMode.ConsensusSlowMotion));
    }

    [Fact]
    public void VatsShotValidation_EnforcesApCritLosAndRange()
    {
        var p1 = new PlayerId(1u);

        var behindCover = MultiplayerVatsAuthority.ValidateVatsShot(
            p1, currentAp: 50f, apCost: 20f, useCritical: false, critCharge: 0f,
            targetAlive: true, hasLineOfSight: false, distanceMeters: 15.0, maxRangeMeters: 60.0);
        Assert.False(behindCover.Allowed);

        var lowAp = MultiplayerVatsAuthority.ValidateVatsShot(
            p1, currentAp: 10f, apCost: 20f, useCritical: false, critCharge: 0f,
            targetAlive: true, hasLineOfSight: true, distanceMeters: 15.0, maxRangeMeters: 60.0);
        Assert.False(lowAp.Allowed);

        var spoofedCrit = MultiplayerVatsAuthority.ValidateVatsShot(
            p1, currentAp: 50f, apCost: 20f, useCritical: true, critCharge: 0.5f,
            targetAlive: true, hasLineOfSight: true, distanceMeters: 15.0, maxRangeMeters: 60.0);
        Assert.False(spoofedCrit.Allowed);

        var validCrit = MultiplayerVatsAuthority.ValidateVatsShot(
            p1, currentAp: 50f, apCost: 20f, useCritical: true, critCharge: 1.0f,
            targetAlive: true, hasLineOfSight: true, distanceMeters: 15.0, maxRangeMeters: 60.0);
        Assert.True(validCrit.Allowed);
        Assert.True(validCrit.CriticalAuthorized);
    }

    [Fact]
    public void Vault81MoleRatDisease_OnlyInfectsDirectVictimNeverCompanionOrTeammate()
    {
        var afflictions = new PerPlayerAfflictionRegistry();
        var host = new PlayerId(1u);
        var guest = new PlayerId(2u);

        // Companion bitten -> must NOT infect host
        Assert.False(afflictions.RecordDirectHitAffliction(
            host, actualHitPlayer: host, hitWasCompanion: true,
            "Vault81MoleRatDisease", "MaxHealth -10"));
        Assert.False(afflictions.HasAffliction(host, "Vault81MoleRatDisease"));

        // Guest bitten -> must NOT infect host, ONLY guest
        Assert.False(afflictions.RecordDirectHitAffliction(
            host, actualHitPlayer: guest, hitWasCompanion: false,
            "Vault81MoleRatDisease", "MaxHealth -10"));
        Assert.True(afflictions.RecordDirectHitAffliction(
            guest, actualHitPlayer: guest, hitWasCompanion: false,
            "Vault81MoleRatDisease", "MaxHealth -10"));

        Assert.False(afflictions.HasAffliction(host, "Vault81MoleRatDisease"));
        Assert.True(afflictions.HasAffliction(guest, "Vault81MoleRatDisease"));

        // Curing guest does not affect others and clears guest cleanly
        Assert.True(afflictions.CureAffliction(guest, "Vault81MoleRatDisease"));
        Assert.False(afflictions.HasAffliction(guest, "Vault81MoleRatDisease"));
    }

    [Fact]
    public void PauseAndTimeScalePolicy_BlocksWorldFreezeAndTimeScaleInMultiplayer()
    {
        Assert.True(MultiplayerPausePolicy.ShouldAllowWorldPause(isNetworked: false));
        Assert.False(MultiplayerPausePolicy.ShouldAllowWorldPause(isNetworked: true));

        Assert.True(MultiplayerPausePolicy.ShouldAllowGlobalTimeScaleChange(isNetworked: false, VatsMode.SlowMotion, false));
        Assert.False(MultiplayerPausePolicy.ShouldAllowGlobalTimeScaleChange(isNetworked: true, VatsMode.RealTime, true));
        Assert.False(MultiplayerPausePolicy.ShouldAllowGlobalTimeScaleChange(isNetworked: true, VatsMode.ConsensusSlowMotion, false));
        Assert.True(MultiplayerPausePolicy.ShouldAllowGlobalTimeScaleChange(isNetworked: true, VatsMode.ConsensusSlowMotion, true));

        Assert.False(MultiplayerPausePolicy.ShouldAllowGuestQuickSaveLoad(isNetworked: true, isHost: false));
        Assert.True(MultiplayerPausePolicy.ShouldAllowGuestQuickSaveLoad(isNetworked: true, isHost: true));
    }
}
