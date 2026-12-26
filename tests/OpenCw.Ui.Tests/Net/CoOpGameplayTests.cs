using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Net.Transport;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class CoOpGameplayTests
{
    [Fact]
    public void CoOpLobbyStateTransitionsWaitingThroughPostCryoCharGenIntoWorld()
    {
        var lobby = new CoOpLobbyState();
        var host = new PlayerId(1u);
        var guest1 = new PlayerId(2u);
        var guest2 = new PlayerId(3u);

        Assert.Equal(CoOpLobbyPhase.WaitingForHost, lobby.Phase);

        lobby.UpsertMember(new LobbyMemberState(host, "steam:76561198000000001", "HostNate", AccountPlatform.Steam, IsHost: true, IsReady: true, IsCharGenComplete: false));
        lobby.UpsertMember(new LobbyMemberState(guest1, "gog:12345", "GogNora", AccountPlatform.Gog, IsHost: false, IsReady: false, IsCharGenComplete: false));
        lobby.UpsertMember(new LobbyMemberState(guest2, "steam:76561198000000003", "SteamBuddy", AccountPlatform.Steam, IsHost: false, IsReady: false, IsCharGenComplete: false));

        Assert.False(lobby.AllGuestsReady);
        Assert.True(lobby.SetMemberReady(guest1, true));
        Assert.False(lobby.AllGuestsReady);
        Assert.True(lobby.SetMemberReady(guest2, true));
        Assert.True(lobby.AllGuestsReady);

        var directive = lobby.BeginLaunch(CoOpStartMode.NewGamePostCryoPod);
        Assert.NotNull(directive);
        Assert.Equal(CoOpStartMode.NewGamePostCryoPod, directive!.StartMode);
        Assert.Equal("Vault111Cryo", directive.PostCryoConfig.CellKey);
        Assert.Equal(CoOpLobbyPhase.Launching, lobby.Phase);

        lobby.EnterPostCryoCharGen();
        Assert.Equal(CoOpLobbyPhase.PostCryoCharGen, lobby.Phase);
        Assert.False(lobby.EnterWorldIfAllCharGenDone());

        lobby.SetMemberCharGenComplete(host, true);
        lobby.SetMemberCharGenComplete(guest1, true);
        Assert.False(lobby.AllCharGenComplete);
        Assert.False(lobby.EnterWorldIfAllCharGenDone());

        lobby.SetMemberCharGenComplete(guest2, true);
        Assert.True(lobby.AllCharGenComplete);
        Assert.True(lobby.EnterWorldIfAllCharGenDone());
        Assert.Equal(CoOpLobbyPhase.InWorld, lobby.Phase);

        var lateJoiner = new PlayerId(4u);
        Assert.True(lobby.ShouldLateJoinerRunCharGen(lateJoiner, hasExistingProfile: false));
        Assert.False(lobby.ShouldLateJoinerRunCharGen(lateJoiner, hasExistingProfile: true));

        lobby.Reset();
        Assert.Equal(CoOpLobbyPhase.WaitingForHost, lobby.Phase);
    }

    [Fact]
    public void PartyGateCoordinatorHandlesTimeSkipConsensusDoorGatherAndReviveOrBleedout()
    {
        var gates = new PartyGateCoordinator();
        var p1 = new PlayerId(1u);
        var p2 = new PlayerId(2u);
        var active = new[] { p1, p2 };

        var proposal = gates.ProposeTimeSkip(p1, hours: 8, active, nowSeconds: 10.0);
        Assert.NotNull(proposal);
        Assert.NotNull(gates.ActiveTimeSkipProposal);
        Assert.Equal(TimeSkipVoteOutcome.Pending, gates.VoteTimeSkip(p1, accept: true, nowSeconds: 11.0));
        Assert.Equal(TimeSkipVoteOutcome.Rejected, gates.VoteTimeSkip(p2, accept: false, nowSeconds: 12.0));
        Assert.Null(gates.ActiveTimeSkipProposal);

        Assert.NotNull(gates.ProposeTimeSkip(p1, hours: 4, active, nowSeconds: 20.0));
        Assert.Equal(TimeSkipVoteOutcome.Approved, gates.VoteTimeSkip(p2, accept: true, nowSeconds: 21.0));
        Assert.Null(gates.ActiveTimeSkipProposal);

        gates.EnterDoorWait(p1, "door:vault111", "Commonwealth");
        Assert.False(gates.AreAllAtDoor("door:vault111", active));
        Assert.Single(gates.GetWaitingPlayers("door:vault111"));

        gates.EnterDoorWait(p2, "door:vault111", "Commonwealth");
        Assert.True(gates.AreAllAtDoor("door:vault111", active));
        gates.LeaveDoorWait(p2);
        Assert.False(gates.AreAllAtDoor("door:vault111", active));

        gates.SetDowned(p1, nowSeconds: 100.0, bleedoutSeconds: 30.0);
        Assert.True(gates.IsDowned(p1));
        Assert.True(gates.GetRemainingBleedoutSeconds(p1, nowSeconds: 110.0) > 19.0);
        Assert.False(gates.TryRevive(p2, p1, reviverHasStimpak: false));
        Assert.True(gates.TryRevive(p2, p1, reviverHasStimpak: true));
        Assert.False(gates.IsDowned(p1));

        gates.SetDowned(p2, nowSeconds: 200.0, bleedoutSeconds: 30.0);
        Assert.Empty(gates.TickBleedouts(nowSeconds: 229.0));
        var expired = gates.TickBleedouts(nowSeconds: 230.5);
        Assert.Single(expired);
        Assert.Equal(p2, expired[0]);
        Assert.False(gates.IsDowned(p2));
    }

    [Fact]
    public void ReplicatedQuestJournalHydratesSnapshotsAppliesDeltasAndFiresEvents()
    {
        var journal = new ReplicatedQuestJournal();
        var updates = new List<QuestStateDeltaMessage>();
        var changeCount = 0;
        journal.QuestUpdated += updates.Add;
        journal.JournalChanged += () => changeCount++;

        var initial = new[]
        {
            new QuestStateDeltaMessage("MQ101", 10, IsRunning: true, IsCompleted: false, IsFailed: false, ObjectiveIndex: 0, ObjectiveDisplayed: true, ObjectiveCompleted: false),
            new QuestStateDeltaMessage("SQ01", 100, IsRunning: false, IsCompleted: true, IsFailed: false, ObjectiveIndex: 0, ObjectiveDisplayed: false, ObjectiveCompleted: true),
        };
        journal.ApplySnapshot(initial);
        Assert.Equal(2, journal.Count);
        Assert.Single(journal.GetActiveQuests());
        Assert.True(changeCount >= 1);

        var delta = new QuestStateDeltaMessage("MQ101", 20, IsRunning: true, IsCompleted: false, IsFailed: false, ObjectiveIndex: 1, ObjectiveDisplayed: true, ObjectiveCompleted: false);
        journal.ApplyDelta(delta);
        Assert.True(journal.TryGetQuest("mq101", out var current));
        Assert.NotNull(current);
        Assert.Equal(20, current!.CurrentStage);
        Assert.Single(updates);
        Assert.Equal(20, updates[0].CurrentStage);

        journal.Clear();
        Assert.Equal(0, journal.Count);
    }

    [Fact]
    public void UdpRendezvousRelayClientEnforcesRelayOnlyZeroIpContractAndFraming()
    {
        using var client = new UdpRendezvousRelayClient("127.0.0.1", 27020);
        Assert.False(client.TryHolePunch("ABCD-EFGH", 1u, 2u));

        var frame = new byte[RelayWireProtocol.HeaderBytes];
        RelayWireProtocol.WriteHeader(frame, RelayWireProtocol.PacketData);
        Assert.True(RelayWireProtocol.TryValidateHeader(frame, out var packetType));
        Assert.Equal(RelayWireProtocol.PacketData, packetType);
        Assert.False(RelayWireProtocol.TryValidateHeader(new byte[] { 0, 1, 2 }, out _));

        var encoded = new List<byte>();
        RelayWireProtocol.WriteString(encoded, "GRDN-7K4M");
        RelayWireProtocol.WriteUInt32(encoded, 42u);
        var offset = 0;
        Assert.True(RelayWireProtocol.TryReadString(encoded.ToArray(), ref offset, out var joinCode));
        Assert.Equal("GRDN-7K4M", joinCode);
        Assert.True(RelayWireProtocol.TryReadUInt32(encoded.ToArray(), ref offset, out var endpointId));
        Assert.Equal(42u, endpointId);
    }

    [Fact]
    public void NetPlayerReplicaCodecRoundTripsKinematicAndAppearanceAndRejectsTruncation()
    {
        Assert.Equal(PlayerControlAuthority.LocalPredicted, (PlayerControlAuthority)0);
        Assert.NotEqual(PlayerControlAuthority.RemoteReplicated, PlayerControlAuthority.ServerAuthoritative);

        var flags = NetPlayerStateFlags.Grounded | NetPlayerStateFlags.Crouching | NetPlayerStateFlags.Aiming | NetPlayerStateFlags.WeaponDrawn;
        var kinematic = new NetPlayerKinematicState(
            new PlayerId(2u),
            new EngineVector3(120.5, 4.25, -310.75),
            new EngineVector3(1.5, 0.0, -2.25),
            YawRad: 1.2,
            PitchRad: -0.35,
            MoveModeIndex: 2,
            MoveDirX: 0.5f,
            MoveDirY: -1.0f,
            CrouchBlend: 0.75f,
            Flags: flags);

        var kWriter = new PacketWriter();
        NetPlayerReplicaCodec.WriteKinematic(kWriter, kinematic);
        var kBytes = kWriter.ToArray();
        var kReader = new PacketReader(kBytes);
        Assert.True(NetPlayerReplicaCodec.TryReadKinematic(ref kReader, out var readKinematic));
        Assert.Equal(kinematic.PlayerId, readKinematic.PlayerId);
        Assert.True(kinematic.Position.DistanceTo(readKinematic.Position) < 0.001);
        Assert.Equal(kinematic.MoveModeIndex, readKinematic.MoveModeIndex);
        Assert.Equal(kinematic.Flags, readKinematic.Flags);

        for (var cut = 0; cut < kBytes.Length; cut++)
        {
            var truncReader = new PacketReader(kBytes.AsSpan(0, cut));
            Assert.False(NetPlayerReplicaCodec.TryReadKinematic(ref truncReader, out _));
        }

        var appearance = new NetPlayerAppearanceState(
            new PlayerId(2u),
            "Female",
            "{\"hair\":\"bob_01\"}",
            "00004822:Fallout4.esm",
            new[] { "0001CB8D:Fallout4.esm", "000E5881:Fallout4.esm" });

        var aWriter = new PacketWriter();
        NetPlayerReplicaCodec.WriteAppearance(aWriter, appearance);
        var aBytes = aWriter.ToArray();
        var aReader = new PacketReader(aBytes);
        Assert.True(NetPlayerReplicaCodec.TryReadAppearance(ref aReader, out var readAppearance));
        Assert.Equal(appearance.PlayerId, readAppearance.PlayerId);
        Assert.Equal("Female", readAppearance.BodySex);
        Assert.Equal("{\"hair\":\"bob_01\"}", readAppearance.AppearancePresetJson);
        Assert.Equal("00004822:Fallout4.esm", readAppearance.EquippedWeaponFormKey);
        Assert.Equal(2, readAppearance.EquippedArmorFormKeys.Count);

        var shortReader = new PacketReader(aBytes.AsSpan(0, Math.Max(0, aBytes.Length - 3)));
        Assert.False(NetPlayerReplicaCodec.TryReadAppearance(ref shortReader, out _));
    }
}
