using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Replication;
using OpenCommonwealth.Net.Session;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class CoOpHardeningAndLocksTests
{
    [Fact]
    public void WorldInteractionLockManagerEnforcesExclusiveKindsAndTimeout()
    {
        var locks = new WorldInteractionLockManager();
        var host = new PlayerId(1u);
        var guest = new PlayerId(2u);

        Assert.True(locks.TryAcquire("pa:001", WorldInteractionLockKind.PowerArmorFrame, host, 10.0, out var owner));
        Assert.Equal(host, owner);

        Assert.True(locks.TryAcquire("pa:001", WorldInteractionLockKind.PowerArmorFrame, host, 15.0, out owner));
        Assert.Equal(host, owner);

        Assert.False(locks.TryAcquire("pa:001", WorldInteractionLockKind.PowerArmorFrame, guest, 16.0, out owner));
        Assert.Equal(host, owner);

        Assert.True(locks.TryAcquire("bench:001", WorldInteractionLockKind.Workbench, host, 20.0, out _));
        Assert.True(locks.TryAcquire("door:001", WorldInteractionLockKind.Lockpick, guest, 21.0, out _));
        Assert.True(locks.TryAcquire("term:001", WorldInteractionLockKind.Terminal, guest, 22.0, out _));

        Assert.True(locks.TryGetOwner("door:001", out var doorLock));
        Assert.NotNull(doorLock);
        Assert.Equal(WorldInteractionLockKind.Lockpick, doorLock!.Kind);
        Assert.Equal(guest, doorLock.Owner);

        var released = locks.ReleaseAllForPlayer(guest);
        Assert.Equal(2, released);
        Assert.False(locks.TryGetOwner("door:001", out _));
        Assert.False(locks.TryGetOwner("term:001", out _));
        Assert.True(locks.TryGetOwner("pa:001", out _));

        var expired = locks.ExpireStaleLocks(150.0, WorldInteractionLockManager.DefaultTimeoutSeconds);
        Assert.Equal(2, expired);
        Assert.False(locks.TryGetOwner("pa:001", out _));
        Assert.False(locks.TryGetOwner("bench:001", out _));
    }

    [Fact]
    public void CompanionOwnershipRegistryEnforcesSingleOwnerAndDisconnectRelease()
    {
        var registry = new CompanionOwnershipRegistry();
        var host = new PlayerId(1u);
        var guest = new PlayerId(2u);

        Assert.True(registry.TryClaim("0001D162:Fallout4.esm", host, out var owner));
        Assert.Equal(host, owner);
        Assert.True(registry.IsOwnedBy("0001D162:Fallout4.esm", host));
        Assert.False(registry.IsOwnedBy("0001D162:Fallout4.esm", guest));

        Assert.False(registry.TryClaim("0001D162:Fallout4.esm", guest, out owner));
        Assert.Equal(host, owner);

        Assert.True(registry.TryClaim("0001D162:Fallout4.esm", host, out owner));
        Assert.Equal(host, owner);

        Assert.Equal(1, registry.ReleaseAllForPlayer(host));
        Assert.False(registry.TryGetOwner("0001D162:Fallout4.esm", out _));
        Assert.True(registry.TryClaim("0001D162:Fallout4.esm", guest, out owner));
        Assert.Equal(guest, owner);
    }

    [Fact]
    public void TradeWireCodecRoundTripsCommandsSnapshotsAndPartyControls()
    {
        var actions = new[]
        {
            TradeWireAction.Request,
            TradeWireAction.Accept,
            TradeWireAction.SetItem,
            TradeWireAction.SetCaps,
            TradeWireAction.SetReady,
            TradeWireAction.Confirm,
            TradeWireAction.Cancel,
        };

        foreach (var action in actions)
        {
            var original = new TradeWireCommand(
                action,
                42u,
                new PlayerId(2u),
                "00023736:Fallout4.esm",
                15,
                true,
                "Test reason");
            var encoded = TradeWireCodec.EncodeCommand(original);
            Assert.True(TradeWireCodec.TryDecodeCommand(encoded, out var decoded));
            Assert.NotNull(decoded);
            Assert.Equal(original.Action, decoded!.Action);
            Assert.Equal(original.TradeId, decoded.TradeId);
            Assert.Equal(original.TargetPlayer, decoded.TargetPlayer);
            Assert.Equal(original.ItemKey, decoded.ItemKey);
            Assert.Equal(original.QuantityOrCaps, decoded.QuantityOrCaps);
            Assert.Equal(original.Flag, decoded.Flag);
            Assert.Equal(original.Reason, decoded.Reason);
        }

        var snapshot = new TradeSessionSnapshot(
            77u,
            new PlayerId(1u),
            new PlayerId(2u),
            TradeSessionState.BothReady,
            new TradeOfferSnapshot(
                new PlayerId(1u),
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["00023736:Fallout4.esm"] = 3,
                    ["0001F66C:Fallout4.esm"] = 24,
                },
                150,
                true,
                false),
            new TradeOfferSnapshot(
                new PlayerId(2u),
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["00004822:Fallout4.esm"] = 1,
                },
                50,
                true,
                true),
            "Ready to confirm");

        var encodedSnap = TradeWireCodec.EncodeSnapshot(snapshot);
        Assert.True(TradeWireCodec.TryDecodeSnapshot(encodedSnap, out var decodedSnap));
        Assert.NotNull(decodedSnap);
        Assert.Equal(snapshot.TradeId, decodedSnap!.TradeId);
        Assert.Equal(snapshot.Initiator, decodedSnap.Initiator);
        Assert.Equal(snapshot.Target, decodedSnap.Target);
        Assert.Equal(snapshot.State, decodedSnap.State);
        Assert.Equal(3, decodedSnap.InitiatorOffer.Items["00023736:Fallout4.esm"]);
        Assert.Equal(24, decodedSnap.InitiatorOffer.Items["0001F66C:Fallout4.esm"]);
        Assert.Equal(150, decodedSnap.InitiatorOffer.Caps);
        Assert.True(decodedSnap.InitiatorOffer.IsReady);
        Assert.False(decodedSnap.InitiatorOffer.IsConfirmed);
        Assert.Equal(1, decodedSnap.TargetOffer.Items["00004822:Fallout4.esm"]);
        Assert.Equal(50, decodedSnap.TargetOffer.Caps);
        Assert.True(decodedSnap.TargetOffer.IsReady);
        Assert.True(decodedSnap.TargetOffer.IsConfirmed);

        var sleepProp = TradeWireCodec.EncodeSleepProposal(8);
        Assert.True(TradeWireCodec.TryDecodePartyControl(sleepProp, out var kind, out var intArg, out var boolArg));
        Assert.Equal("SLEEP_PROPOSE", kind);
        Assert.Equal(8, intArg);
        Assert.False(boolArg);

        var sleepVote = TradeWireCodec.EncodeSleepVote(true);
        Assert.True(TradeWireCodec.TryDecodePartyControl(sleepVote, out kind, out intArg, out boolArg));
        Assert.Equal("SLEEP_VOTE", kind);
        Assert.True(boolArg);

        var reviveReq = TradeWireCodec.EncodeReviveRequest(new PlayerId(3u), true);
        Assert.True(TradeWireCodec.TryDecodePartyControl(reviveReq, out kind, out intArg, out boolArg));
        Assert.Equal("REVIVE_REQ", kind);
        Assert.Equal(3, intArg);
        Assert.True(boolArg);

        Assert.False(TradeWireCodec.TryDecodeCommand(string.Empty, out _));
        Assert.False(TradeWireCodec.TryDecodeCommand("BAD|PAYLOAD", out _));
        Assert.False(TradeWireCodec.TryDecodeSnapshot("NOT_A_SNAPSHOT", out _));
        Assert.False(TradeWireCodec.TryDecodePartyControl("GARBAGE", out _, out _, out _));
    }

    [Fact]
    public void MultiplayerChatServiceBlocksPrivilegedChannelsForNonAdmins()
    {
        var chat = new MultiplayerChatService();
        var host = new PlayerId(1u);
        var guest = new PlayerId(2u);
        var players = new List<(PlayerId Id, string Name, string? CellKey, EngineVector3 Position)>
        {
            (host, "Host", null, EngineVector3.Zero),
            (guest, "Guest", null, new EngineVector3(2.0, 0.0, 0.0)),
        };

        Assert.True(chat.ProcessPlayerMessage(
            guest,
            "Guest",
            "Fake admin announcement",
            ChatChannelKind.Admin,
            10.0,
            players,
            out var routedAdminBlocked,
            out _,
            out var err1,
            allowPrivilegedChannels: false));
        Assert.Null(err1);
        Assert.NotNull(routedAdminBlocked);
        Assert.Equal(ChatChannelKind.Global, routedAdminBlocked!.Channel);

        Assert.True(chat.ProcessPlayerMessage(
            guest,
            "Guest",
            "Fake system announcement",
            ChatChannelKind.System,
            11.0,
            players,
            out var routedSysBlocked,
            out _,
            out var err2,
            allowPrivilegedChannels: false));
        Assert.Null(err2);
        Assert.NotNull(routedSysBlocked);
        Assert.Equal(ChatChannelKind.Global, routedSysBlocked!.Channel);

        Assert.True(chat.ProcessPlayerMessage(
            host,
            "Host",
            "Server restart in 5 minutes",
            ChatChannelKind.Admin,
            12.0,
            players,
            out var routedAdminAllowed,
            out _,
            out var err3,
            allowPrivilegedChannels: true));
        Assert.Null(err3);
        Assert.NotNull(routedAdminAllowed);
        Assert.Equal(ChatChannelKind.Admin, routedAdminAllowed!.Channel);
    }

    [Fact]
    public void PartyGateCoordinatorDetectsPartyWipeAndClearsAllDowned()
    {
        var gates = new PartyGateCoordinator();
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var party = new[] { p1, p2 };

        Assert.False(gates.AreAllPlayersDowned(party));
        Assert.False(gates.AreAllPlayersDowned(Array.Empty<PlayerId>()));

        gates.SetDowned(p1, 10.0, 30.0);
        Assert.False(gates.AreAllPlayersDowned(party));

        gates.SetDowned(p2, 12.0, 30.0);
        Assert.True(gates.AreAllPlayersDowned(party));

        var cleared = gates.ClearAllDowned();
        Assert.Equal(2, cleared.Count);
        Assert.Contains(p1, cleared);
        Assert.Contains(p2, cleared);
        Assert.False(gates.IsDowned(p1));
        Assert.False(gates.IsDowned(p2));
        Assert.False(gates.AreAllPlayersDowned(party));
    }

    [Fact]
    public void CoOpDifficultyScalerAndRadstormShieldingPolicyRespectConfig()
    {
        var enabledCfg = new CoOpWorldRulesConfig(
            CoOpEnemyScalingEnabled: true,
            EnemyHpScalePerExtraPlayer: 0.35f,
            EnemyDamageScalePerExtraPlayer: 0.15f);
        Assert.Equal(1.0f, CoOpDifficultyScaler.ComputeHpMultiplier(1, enabledCfg), 4);
        Assert.Equal(1.7f, CoOpDifficultyScaler.ComputeHpMultiplier(3, enabledCfg), 4);
        Assert.Equal(1.3f, CoOpDifficultyScaler.ComputeDamageMultiplier(3, enabledCfg), 4);
        Assert.Equal(CoOpDifficultyScaler.ComputeHpMultiplier(8, enabledCfg), CoOpDifficultyScaler.ComputeHpMultiplier(20, enabledCfg), 4);

        var disabledCfg = enabledCfg with { CoOpEnemyScalingEnabled = false };
        Assert.Equal(1.0f, CoOpDifficultyScaler.ComputeHpMultiplier(4, disabledCfg), 4);
        Assert.Equal(1.0f, CoOpDifficultyScaler.ComputeDamageMultiplier(4, disabledCfg), 4);

        Assert.True(RadstormShieldingPolicy.ShouldApplyExteriorWeatherHazard(null));
        Assert.True(RadstormShieldingPolicy.ShouldApplyExteriorWeatherHazard("  "));
        Assert.False(RadstormShieldingPolicy.ShouldApplyExteriorWeatherHazard("Vault111"));
    }

    [Fact]
    public void EnemyTaggingAndInstancedLootIsolatePlayersAndResetByCell()
    {
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var tags = new EnemyTaggingTracker();

        tags.RecordDamageTag("raider:1", p1, 10f, 1.0);
        tags.RecordDamageTag("raider:1", p2, 5f, 2.0);
        Assert.Equal(new[] { p1, p2 }, tags.GetEligiblePlayers("raider:1"));
        Assert.Equal(new[] { p1, p2 }, tags.ConsumeTagsOnDeath("raider:1"));
        Assert.Empty(tags.GetEligiblePlayers("raider:1"));

        var loot = new InstancedLootRegistry(instancedMode: true);
        loot.RegisterContainerCell("chest:1", "CorvegaInt");
        loot.SeedContainerLootForPlayer("chest:1", p1, new[] { ("ammo:10mm", 12) });
        loot.SeedContainerLootForPlayer("chest:1", p2, new[] { ("ammo:10mm", 12) });

        Assert.True(loot.TryTakeInstancedItem("chest:1", p1, "ammo:10mm", 12, out var p1Taken));
        Assert.Equal(12, p1Taken);
        Assert.True(loot.HasLooted("chest:1", p1));
        Assert.False(loot.HasLooted("chest:1", p2));
        Assert.True(loot.TryTakeInstancedItem("chest:1", p2, "ammo:10mm", 12, out var p2Taken));
        Assert.Equal(12, p2Taken);
        Assert.True(loot.HasLooted("chest:1", p2));

        loot.ResetCellContainers("CorvegaInt");
        Assert.False(loot.HasLooted("chest:1", p1));
        Assert.False(loot.HasLooted("chest:1", p2));
    }

    [Fact]
    public void DroppedItemRegistryEnforcesSingleWinnerAntiDupePickup()
    {
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var drops = new DroppedItemRegistry();
        var item = drops.SpawnDrop(p1, "Commonwealth", null, new EngineVector3(10.0, 0.0, 10.0), "stimpak", 2, 1.0);

        Assert.False(drops.TryClaimPickup(item.DropId, p2, "Commonwealth", "Vault111", new EngineVector3(10.0, 0.0, 10.0), 5f, out _));
        Assert.False(drops.TryClaimPickup(item.DropId, p2, "Commonwealth", null, new EngineVector3(30.0, 0.0, 10.0), 5f, out _));

        Assert.True(drops.TryClaimPickup(item.DropId, p2, "Commonwealth", null, new EngineVector3(11.0, 0.0, 10.0), 5f, out var claimed));
        Assert.NotNull(claimed);
        Assert.Equal("stimpak", claimed!.Value.FormKey);
        Assert.False(drops.TryClaimPickup(item.DropId, p1, "Commonwealth", null, new EngineVector3(10.0, 0.0, 10.0), 5f, out _));
    }

    [Fact]
    public void ProjectileAndExplosiveAuthorityRespectsPvpMode()
    {
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var authority = new ProjectileAndExplosiveAuthority();
        var mine = authority.PlaceMine(ExplosiveKind.FragMine, p1, "Commonwealth", null, EngineVector3.Zero, 10f, 100f, 1.0);

        var candidates = new[]
        {
            (p1, "Commonwealth", (string?)null, new EngineVector3(2.0, 0.0, 0.0)),
            (p2, "Commonwealth", (string?)null, new EngineVector3(2.0, 0.0, 0.0)),
        };

        Assert.False(ProjectileAndExplosiveAuthority.CanSplashDamageTarget(p1, p2, PvpMode.Off));
        Assert.True(ProjectileAndExplosiveAuthority.CanSplashDamageTarget(p1, p2, PvpMode.Full));

        var offHits = authority.EvaluateDetonation(mine.ExplosiveId, EngineVector3.Zero, candidates, PvpMode.Off, allowSelfDamage: false);
        Assert.Empty(offHits);

        var fullHits = authority.EvaluateDetonation(mine.ExplosiveId, EngineVector3.Zero, candidates, PvpMode.Full, allowSelfDamage: false);
        Assert.Single(fullHits);
        Assert.Equal(p2, fullHits[0].Target);
        Assert.Equal(80f, fullHits[0].Damage, 2);
    }

    [Fact]
    public void PowerArmorOwnershipBlocksTheftAndAutoRecallsOrRecallsOnDisconnect()
    {
        var host = new PlayerId(1u);
        var guest = new PlayerId(2u);
        var owners = new PowerArmorOwnershipRegistry();

        Assert.True(owners.BindFrameOwner("pa:frame1", host, "acct:host", 10.0));
        Assert.True(owners.CanEnterFrame("pa:frame1", host, out _));
        Assert.False(owners.CanEnterFrame("pa:frame1", guest, out var owner));
        Assert.Equal(host, owner);
        Assert.False(owners.CanRemoveFusionCore("pa:frame1", guest));

        Assert.True(owners.MarkExited("pa:frame1", host, 20.0));
        Assert.Empty(owners.TickAutoRecall(79.0, 60.0));
        var recalled = owners.TickAutoRecall(80.0, 60.0);
        Assert.Single(recalled);
        Assert.Equal("pa:frame1", recalled[0].FrameRefKey);

        Assert.True(owners.BindFrameOwner("pa:frame2", guest, "acct:guest", 90.0));
        var disconnected = owners.RecallAllForPlayer(guest);
        Assert.Single(disconnected);
        Assert.Equal("pa:frame2", disconnected[0].FrameRefKey);
    }

    [Fact]
    public void MultiplayerChemBuffAndTeammateFastTravelRulesEnforceConstraints()
    {
        Assert.Null(MultiplayerChemBuffCalculator.ConvertSlowMoChemForMultiplayer("Jet", 10.0, isMultiplayer: false));
        var jet = MultiplayerChemBuffCalculator.ConvertSlowMoChemForMultiplayer("Jet", 10.0, isMultiplayer: true);
        Assert.NotNull(jet);
        Assert.True(jet!.FireRateMultiplier > 1.0f);
        Assert.Equal(10.0, jet.DurationSeconds, 3);

        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var pos = new EngineVector3(1.0, 2.0, 3.0);

        var combatBlocked = FastTravelToTeammateValidator.Validate(p1, p2, true, false, true, "Commonwealth", null, pos);
        Assert.False(combatBlocked.Allowed);
        Assert.False(combatBlocked.AdvancesServerClock);

        var encumberedBlocked = FastTravelToTeammateValidator.Validate(p1, p2, false, true, true, "Commonwealth", null, pos);
        Assert.False(encumberedBlocked.Allowed);
        Assert.False(encumberedBlocked.AdvancesServerClock);

        var allowed = FastTravelToTeammateValidator.Validate(p1, p2, false, false, true, "Commonwealth", "Vault111", pos);
        Assert.True(allowed.Allowed);
        Assert.False(allowed.AdvancesServerClock);
        Assert.Equal("Vault111", allowed.InteriorCellKey);
    }

    [Fact]
    public void PerPlayerCrimeRegistryIsolatesPerPlayerVsSharedBounties()
    {
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var crime = new PerPlayerCrimeRegistry();

        crime.RecordCrime(p1, "DiamondCity", 100, violent: true, nowSeconds: 10.0, sharedMode: false);
        Assert.Equal(100, crime.GetBounty(p1, "DiamondCity", violent: true));
        Assert.Equal(0, crime.GetBounty(p2, "DiamondCity", violent: true));
        Assert.True(crime.IsFactionHostileToPlayer(p1, "DiamondCity", 20.0));
        Assert.False(crime.IsFactionHostileToPlayer(p2, "DiamondCity", 20.0));

        crime.RecordCrime(p1, "Goodneighbor", 50, violent: false, nowSeconds: 10.0, sharedMode: true);
        Assert.Equal(50, crime.GetBounty(p1, "Goodneighbor", violent: false));
        Assert.Equal(50, crime.GetBounty(p2, "Goodneighbor", violent: false));
    }

    [Fact]
    public void SettlementPermissionsStashModerationAndCompanionPolicyEnforceRules()
    {
        var host = new PlayerId(1u);
        var guest = new PlayerId(2u);
        var perms = new SettlementPermissionGuard { Mode = (int)SettlementPermissionMode.HostOnly };
        Assert.True(perms.CanBuildOrScrap(host, "acct:host", isHost: true));
        Assert.False(perms.CanBuildOrScrap(guest, "acct:guest", isHost: false));
        perms.Mode = (int)SettlementPermissionMode.TrustedFriends;
        perms.AddTrustedAccount("acct:guest");
        Assert.True(perms.CanBuildOrScrap(guest, "acct:guest", isHost: false));
        perms.Mode = (int)SettlementPermissionMode.Everyone;
        Assert.True(perms.CanBuildOrScrap(guest, "acct:other", isHost: false));

        var stash = new PersonalStashLedger();
        Assert.True(stash.Deposit("acct:guest", "adhesive", 5));
        Assert.False(stash.TryWithdraw("acct:host", "adhesive", 1));
        Assert.True(stash.TryWithdraw("acct:guest", "adhesive", 3));
        Assert.Equal(2, stash.GetItems("acct:guest")["adhesive"]);

        var mod = new PlayerModerationRegistry();
        mod.MuteForViewer(host, guest);
        Assert.True(mod.IsMuted(host, guest));
        Assert.False(mod.IsGloballyMuted(guest));
        mod.MuteGlobal(guest);
        Assert.True(mod.IsGloballyMuted(guest));
        mod.RecordActivity(guest, 10.0);
        Assert.Contains(guest, mod.GetAfkPlayers(200.0, 120.0));
        mod.ClearPlayer(guest);
        Assert.False(mod.IsGloballyMuted(guest));

        var companions = new CompanionOwnershipRegistry { Policy = CompanionOwnershipPolicy.HostOnly };
        Assert.False(companions.TryClaim("dogmeat", guest, isHost: false, out _, out var hostOnlyReason));
        Assert.NotEmpty(hostOnlyReason);
        Assert.True(companions.TryClaim("dogmeat", host, isHost: true, out _, out _));

        companions.Policy = CompanionOwnershipPolicy.Disabled;
        Assert.False(companions.TryClaim("piper", host, isHost: true, out _, out var disabledReason));
        Assert.NotEmpty(disabledReason);
    }
}
