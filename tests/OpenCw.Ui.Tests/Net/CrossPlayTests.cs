using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Net.Steam;
using OpenCommonwealth.Net.Transport;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class CrossPlayTests
{
    private sealed class RecordingSink : INetEventSink
    {
        public List<(PeerId Peer, string AccountId)> Connected { get; } = new();

        public List<(PeerId Peer, DeliveryChannel Channel, byte[] Payload)> Messages { get; } = new();

        public void OnPeerConnected(PeerId peer, string accountId) => Connected.Add((peer, accountId));

        public void OnPeerDisconnected(PeerId peer, DisconnectReason reason, string detail) { }

        public void OnDataReceived(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel) =>
            Messages.Add((peer, channel, payload.ToArray()));
    }

    private static ServerModManifest CreateSharedManifest() =>
        ServerModManifest.Create(
            NetProtocol.ProtocolVersion,
            "radicle-crossplay-01",
            new[]
            {
                new PluginManifestEntry("Fallout4.esm", 385_000_000L, 638_100_000_000_000_000L),
            });

    [Fact]
    public void JoinCodeRelayTransportDefaultsToRelayOnlyAndNeverLeaksPeerIps()
    {
        var rendezvous = new FakeRelayRendezvous(seed: 777) { AllowHolePunch = true };
        using var host = new JoinCodeRelayTransport(rendezvous, localAccountId: "gog:host01", pluginsHash: "HASH1", radicleCommit: "PIN1");
        using var guest = new JoinCodeRelayTransport(rendezvous, localAccountId: "steam:76561198000001001", pluginsHash: "HASH1", radicleCommit: "PIN1");

        Assert.True(host.RelayOnly);
        Assert.True(host.ForceRelay);
        Assert.True(guest.RelayOnly);
        Assert.True(guest.ForceRelay);

        Assert.True(host.StartServer(new NetListenConfig(Port: 27099, MaxPeers: 4, ServerName: "Privacy Co-Op")));
        Assert.True(JoinCodeRelayTransport.IsValidJoinCode(host.ActiveJoinCode));

        Assert.True(guest.Connect(NetEndpoint.ForJoinCode(host.ActiveJoinCode)));
        Assert.NotNull(guest.LastJoinResult);
        Assert.True(guest.LastJoinResult!.Succeeded);
        Assert.NotNull(guest.LastJoinResult.Room);
        Assert.True(guest.LastJoinResult.Room!.RelayOnly);
        Assert.Equal(string.Empty, guest.LastJoinResult.Room.DirectHostHint);
        Assert.Equal((ushort)0, guest.LastJoinResult.Room.DirectPortHint);
        Assert.False(guest.LastJoinResult.UsedDirectPunch);
        Assert.False(guest.UsedDirectHolePunch);

        var hostSink = new RecordingSink();
        var guestSink = new RecordingSink();
        host.PollEvents(hostSink);
        guest.PollEvents(guestSink);

        Assert.Single(hostSink.Connected);
        Assert.Single(guestSink.Connected);

        var msg = Encoding.UTF8.GetBytes("relay-only-payload");
        Assert.True(guest.Send(PeerId.LoopbackHost, msg, DeliveryChannel.Control));
        host.PollEvents(hostSink);
        Assert.Single(hostSink.Messages);
        Assert.Equal("relay-only-payload", Encoding.UTF8.GetString(hostSink.Messages[0].Payload));

        Assert.Equal(0L, rendezvous.TotalDirectPunchedPackets);
        Assert.True(rendezvous.TotalRelayedPackets > 0L);
    }

    [Fact]
    public void CompositeTransportMultiplexesSteamRelayAndUdpSimultaneously()
    {
        var steamFabric = new FakeSteamNetworkFabric { SimulatedPingMs = 22 };
        using var hostSteamApi = steamFabric.CreatePeer(76561198000002001UL, "SteamHost");
        using var guestSteamApi = steamFabric.CreatePeer(76561198000002002UL, "SteamFriend");
        var rendezvous = new FakeRelayRendezvous(seed: 888);

        var steamHostChild = new SteamP2pTransport(hostSteamApi, requireAuthTicket: true);
        var relayHostChild = new JoinCodeRelayTransport(rendezvous, localAccountId: hostSteamApi.LocalSteamId.ToAccountId());
        var udpHostChild = new UdpNetTransport("udp-host");

        using var compositeHost = new CompositeTransport(steamHostChild, relayHostChild, udpHostChild);
        using var steamClient = new SteamP2pTransport(guestSteamApi, requireAuthTicket: true);
        using var relayClient = new JoinCodeRelayTransport(rendezvous, localAccountId: "gog:player_alpha");
        using var udpClient = new UdpNetTransport("local:lan_guest");

        Assert.True(compositeHost.StartServer(new NetListenConfig(Port: 0, MaxPeers: 8, UseSteamP2p: true, EnableCrossPlayUdp: true, ServerName: "TripleHost")));
        Assert.Equal(3, compositeHost.ActiveTransportCount);
        Assert.True(udpHostChild.LocalPort > 0);
        Assert.True(JoinCodeRelayTransport.IsValidJoinCode(relayHostChild.ActiveJoinCode));

        Assert.True(steamClient.Connect(new NetEndpoint(NetEndpointKind.SteamP2p, SteamId: hostSteamApi.LocalSteamId.Value)));
        Assert.True(relayClient.Connect(NetEndpoint.ForJoinCode(relayHostChild.ActiveJoinCode)));
        Assert.True(udpClient.Connect(new NetEndpoint(NetEndpointKind.UdpIpPort, "127.0.0.1", udpHostChild.LocalPort)));

        var hostSink = new RecordingSink();
        var steamSink = new RecordingSink();
        var relaySink = new RecordingSink();
        var udpSink = new RecordingSink();

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 3000 &&
               (hostSink.Connected.Count < 3 || steamSink.Connected.Count < 1 || relaySink.Connected.Count < 1 || udpSink.Connected.Count < 1))
        {
            compositeHost.PollEvents(hostSink);
            steamClient.PollEvents(steamSink);
            relayClient.PollEvents(relaySink);
            udpClient.PollEvents(udpSink);
            Thread.Sleep(2);
        }

        Assert.Equal(3, hostSink.Connected.Count);
        var uniquePeerIds = new HashSet<PeerId>();
        foreach (var entry in hostSink.Connected)
        {
            Assert.True(uniquePeerIds.Add(entry.Peer), "CompositeTransport emitted a duplicate PeerId across child transports.");
            Assert.True(compositeHost.TryGetChildTransport(entry.Peer, out var child, out _));
            Assert.NotNull(child);
        }

        var broadcastBytes = Encoding.UTF8.GetBytes("hello-all-platforms");
        compositeHost.Broadcast(broadcastBytes, DeliveryChannel.WorldEvents);

        sw.Restart();
        while (sw.ElapsedMilliseconds < 3000 &&
               (steamSink.Messages.Count < 1 || relaySink.Messages.Count < 1 || udpSink.Messages.Count < 1))
        {
            compositeHost.PollEvents(hostSink);
            steamClient.PollEvents(steamSink);
            relayClient.PollEvents(relaySink);
            udpClient.PollEvents(udpSink);
            Thread.Sleep(2);
        }

        Assert.Equal("hello-all-platforms", Encoding.UTF8.GetString(steamSink.Messages[0].Payload));
        Assert.Equal("hello-all-platforms", Encoding.UTF8.GetString(relaySink.Messages[0].Payload));
        Assert.Equal("hello-all-platforms", Encoding.UTF8.GetString(udpSink.Messages[0].Payload));
    }

    [Fact]
    public void MixedCoOpSessionSteamHostWithSteamFriendAndGogFriendExchangesInputsAndSnapshots()
    {
        var manifest = CreateSharedManifest();
        var steamFabric = new FakeSteamNetworkFabric { SimulatedPingMs = 25 };
        using var hostSteamApi = steamFabric.CreatePeer(76561198000003001UL, "SteamHost");
        using var friendSteamApi = steamFabric.CreatePeer(76561198000003002UL, "SteamFriend");
        var rendezvous = new FakeRelayRendezvous(seed: 999);

        var idProvider = new CrossPlayIdentityProvider();
        var gogSecret = CrossPlayIdentityProvider.CreatePersistentIdentity(AccountPlatform.Gog, "987654321");
        idProvider.RegisterSecret(gogSecret);
        var challenge = CrossPlayIdentityProvider.IssueChallenge("mixed-coop-host");
        var gogAuthTokenBytes = CrossPlayIdentityProvider.SignChallenge(gogSecret, challenge).ToBytes();

        var hostLobbyService = new SteamLobbyService(hostSteamApi);
        var lobbyInfo = hostLobbyService.CreateCoOpLobby(SteamLobbyPrivacy.FriendsOnly, 4, manifest, QuestSyncMode.SharedWorld, "Mixed Co-Op");
        Assert.NotNull(lobbyInfo);

        var hostSteamTransport = new SteamP2pTransport(hostSteamApi, requireAuthTicket: true);
        var hostRelayTransport = new JoinCodeRelayTransport(
            rendezvous,
            localAccountId: hostSteamApi.LocalSteamId.ToAccountId(),
            pluginsHash: manifest.PluginsHash,
            radicleCommit: manifest.RadicleCommit);
        var hostComposite = new CompositeTransport(hostSteamTransport, hostRelayTransport);

        var serverConfig = new NetServerConfig(
            new NetListenConfig(Port: 0, MaxPeers: 8, UseSteamP2p: true, EnableCrossPlayUdp: true, ServerName: "Mixed Co-Op"),
            manifest,
            QuestSyncMode.SharedWorld,
            VatsMode.RealTime,
            PvpMode.Off);

        using var server = new NetAuthorityServer(hostComposite, serverConfig);
        server.VerifyAuthTicket = (accountId, ticket) =>
        {
            if (accountId.StartsWith("gog:", StringComparison.OrdinalIgnoreCase))
            {
                var verified = idProvider.VerifyRegisteredToken(ticket, challenge);
                return verified.IsValid && string.Equals(verified.AccountId.Format(), accountId, StringComparison.OrdinalIgnoreCase);
            }
            return accountId.StartsWith("steam:", StringComparison.OrdinalIgnoreCase);
        };

        var receivedInputs = new List<PlayerId>();
        server.PlayerInputReceived += (session, cmd) =>
        {
            receivedInputs.Add(session.Player);
            session.Position = new EngineVector3(session.Position.X + cmd.MoveX, session.Position.Y, session.Position.Z + cmd.MoveY);
        };

        Assert.True(server.Start());

        var friendLobby = new SteamLobbyService(friendSteamApi);
        var lobbyJoin = friendLobby.JoinLobbyWithParityCheck(lobbyInfo!.LobbyId, manifest);
        Assert.True(lobbyJoin.Succeeded);

        using var steamFriendClient = new NetReplicaClient(
            new SteamP2pTransport(friendSteamApi, requireAuthTicket: true),
            new NetClientConfig(manifest, friendSteamApi.LocalSteamId.ToAccountId(), "SteamFriend"));
        using var gogFriendClient = new NetReplicaClient(
            new JoinCodeRelayTransport(rendezvous, gogSecret.AccountId.Format(), manifest.PluginsHash, manifest.RadicleCommit),
            new NetClientConfig(manifest, gogSecret.AccountId.Format(), "GogFriend", AuthTicket: gogAuthTokenBytes));

        var steamChatReceived = new List<ChatMessage>();
        var gogDoorReceived = new List<DoorStateDeltaMessage>();
        steamFriendClient.MessageReceived += (msg, _) =>
        {
            if (msg is ChatMessage chat)
            {
                steamChatReceived.Add(chat);
            }
        };
        gogFriendClient.MessageReceived += (msg, _) =>
        {
            if (msg is DoorStateDeltaMessage door)
            {
                gogDoorReceived.Add(door);
            }
        };

        Assert.True(steamFriendClient.Connect(lobbyJoin.ConnectEndpoint));
        Assert.True(gogFriendClient.Connect(NetEndpoint.ForJoinCode(hostRelayTransport.ActiveJoinCode)));

        var simTime = 0.0;
        for (var tick = 0; tick < 15; tick++)
        {
            simTime += 0.05;
            server.Tick(0.05);
            steamFriendClient.Poll(simTime);
            gogFriendClient.Poll(simTime);
        }

        Assert.Equal(NetClientState.Connected, steamFriendClient.State);
        Assert.Equal(NetClientState.Connected, gogFriendClient.State);
        Assert.NotEqual(steamFriendClient.LocalPlayerId, gogFriendClient.LocalPlayerId);

        steamFriendClient.SendPlayerInput(1.0f, 0.0f, 0.5, 0.0, 0u, 0.05f, new EngineVector3(1, 0, 0), new EngineVector3(1, 0, 0));
        gogFriendClient.SendPlayerInput(0.0f, 1.0f, 1.0, 0.0, 0u, 0.05f, new EngineVector3(0, 0, 1), new EngineVector3(0, 0, 1));
        server.BroadcastMessage(new ChatMessage(gogFriendClient.LocalPlayerId, "GogFriend", "Cross-play works!", 0));
        server.BroadcastMessage(new DoorStateDeltaMessage("door:vault111", true, false, 0));

        for (var tick = 0; tick < 10; tick++)
        {
            simTime += 0.05;
            server.Tick(0.05);
            steamFriendClient.Poll(simTime);
            gogFriendClient.Poll(simTime);
        }

        Assert.Contains(steamFriendClient.LocalPlayerId, receivedInputs);
        Assert.Contains(gogFriendClient.LocalPlayerId, receivedInputs);
        Assert.Single(steamChatReceived);
        Assert.Equal("Cross-play works!", steamChatReceived[0].Text);
        Assert.Single(gogDoorReceived);
        Assert.True(gogDoorReceived[0].IsOpen);
        Assert.True(steamFriendClient.TryGetLastEntityState(gogFriendClient.LocalEntityId, out _));
        Assert.True(gogFriendClient.TryGetLastEntityState(steamFriendClient.LocalEntityId, out _));
    }

    [Fact]
    public void GogHostWithoutSteamAndSteamFriendJoinByCodeWorksCleanly()
    {
        var manifest = CreateSharedManifest();
        var rendezvous = new FakeRelayRendezvous(seed: 1234);

        var gogHostTransport = new JoinCodeRelayTransport(
            rendezvous,
            localAccountId: "gog:sole_host",
            pluginsHash: manifest.PluginsHash,
            radicleCommit: manifest.RadicleCommit);

        using var server = new NetAuthorityServer(
            gogHostTransport,
            new NetServerConfig(
                new NetListenConfig(Port: 0, MaxPeers: 4, UseSteamP2p: false, EnableCrossPlayUdp: true, ServerName: "GOG Host"),
                manifest));
        Assert.True(server.Start());
        Assert.True(JoinCodeRelayTransport.IsValidJoinCode(gogHostTransport.ActiveJoinCode));

        using var steamFriendClient = new NetReplicaClient(
            new JoinCodeRelayTransport(
                rendezvous,
                localAccountId: "steam:76561198000004002",
                pluginsHash: manifest.PluginsHash,
                radicleCommit: manifest.RadicleCommit),
            new NetClientConfig(manifest, "steam:76561198000004002", "SteamBuddy"));

        Assert.True(steamFriendClient.Connect(NetEndpoint.ForJoinCode(gogHostTransport.ActiveJoinCode)));

        var simTime = 0.0;
        for (var i = 0; i < 12; i++)
        {
            simTime += 0.05;
            server.Tick(0.05);
            steamFriendClient.Poll(simTime);
        }

        Assert.Equal(NetClientState.Connected, steamFriendClient.State);
        Assert.True(steamFriendClient.LocalPlayerId.IsValid);
        Assert.Equal(0L, rendezvous.TotalDirectPunchedPackets);
    }

    [Fact]
    public void CrossPlayAccountIdParsingSafeFileNamesAndChallengeResponseSecurity()
    {
        var steamAccount = CrossPlayAccountId.ForSteam(76561198012345678UL);
        Assert.Equal("steam:76561198012345678", steamAccount.Format());
        Assert.Equal("steam_76561198012345678", steamAccount.ToSafeFileName());
        Assert.True(CrossPlayAccountId.TryParse("steam:76561198012345678", out var parsedSteam));
        Assert.Equal(steamAccount, parsedSteam);

        var gogAccount = CrossPlayAccountId.ForGog("Vault/Dweller:42!");
        Assert.Equal("gog:Vault/Dweller:42!", gogAccount.Format());
        var gogSafe = gogAccount.ToSafeFileName();
        Assert.StartsWith("gog_", gogSafe, StringComparison.Ordinal);
        Assert.DoesNotContain("/", gogSafe, StringComparison.Ordinal);
        Assert.DoesNotContain(":", gogSafe, StringComparison.Ordinal);
        Assert.True(CrossPlayAccountId.TryParse(gogAccount.Format(), out var parsedGog));
        Assert.Equal(gogAccount, parsedGog);

        var distinctA = CrossPlayAccountId.ForGog("player/alpha").ToSafeFileName();
        var distinctB = CrossPlayAccountId.ForGog("player:alpha").ToSafeFileName();
        var distinctC = CrossPlayAccountId.ForGog("player_alpha").ToSafeFileName();
        Assert.NotEqual(distinctA, distinctB);
        Assert.NotEqual(distinctA, distinctC);
        Assert.NotEqual(distinctB, distinctC);

        Assert.False(CrossPlayAccountId.TryParse("unknown:123", out _));
        Assert.False(CrossPlayAccountId.TryParse("gog:", out _));

        var secret = CrossPlayIdentityProvider.CreatePersistentIdentity(AccountPlatform.Gog, "gog-user-77");
        var exported = secret.ExportBase64();
        Assert.True(CrossPlayIdentitySecret.TryImportBase64(exported, out var imported));
        Assert.NotNull(imported);
        Assert.Equal(secret.AccountId, imported!.AccountId);
        Assert.Equal(secret.SecretKey, imported.SecretKey);

        var provider = new CrossPlayIdentityProvider();
        provider.RegisterSecret(secret);
        var nowTicks = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc).Ticks;
        var challenge = CrossPlayIdentityProvider.IssueChallenge("server-alpha", nowTicks);
        var token = CrossPlayIdentityProvider.SignChallenge(secret, challenge);
        var wireBytes = token.ToBytes();

        var tampered = wireBytes.AsSpan().ToArray();
        tampered[tampered.Length - 1] ^= 0xFF;
        var tamperResult = provider.VerifyRegisteredToken(tampered, challenge, nowUtcTicks: nowTicks + TimeSpan.TicksPerSecond);
        Assert.False(tamperResult.IsValid);

        var expiredResult = provider.VerifyRegisteredToken(
            wireBytes,
            challenge,
            maxAge: TimeSpan.FromSeconds(30),
            nowUtcTicks: nowTicks + TimeSpan.FromMinutes(5).Ticks);
        Assert.False(expiredResult.IsValid);

        var okResult = provider.VerifyRegisteredToken(wireBytes, challenge, nowUtcTicks: nowTicks + TimeSpan.TicksPerSecond);
        Assert.True(okResult.IsValid);
        Assert.Equal(secret.AccountId, okResult.AccountId);

        var replayResult = provider.VerifyRegisteredToken(wireBytes, challenge, nowUtcTicks: nowTicks + (2 * TimeSpan.TicksPerSecond));
        Assert.False(replayResult.IsValid);
    }
}
