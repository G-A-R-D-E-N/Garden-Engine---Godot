using System;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Steam;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class SteamP2pCoOpTests
{
    private sealed class RecordingSink : INetEventSink
    {
        public List<(PeerId Peer, string AccountId)> Connected { get; } = new();

        public List<(PeerId Peer, DisconnectReason Reason, string Detail)> Disconnected { get; } = new();

        public List<(PeerId Peer, DeliveryChannel Channel, byte[] Payload)> Messages { get; } = new();

        public void OnPeerConnected(PeerId peer, string accountId) => Connected.Add((peer, accountId));

        public void OnPeerDisconnected(PeerId peer, DisconnectReason reason, string detail) =>
            Disconnected.Add((peer, reason, detail));

        public void OnDataReceived(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel) =>
            Messages.Add((peer, channel, payload.ToArray()));
    }

    private static ServerModManifest CreateManifest(
        ushort protocolVersion = NetProtocol.ProtocolVersion,
        string radicleCommit = "radicle-01234567",
        string extraPlugin = "")
    {
        var plugins = new List<PluginManifestEntry>
        {
            new("Fallout4.esm", 385_000_000L, 638_100_000_000_000_000L),
            new("DLCCoast.esm", 95_000_000L, 638_100_000_000_000_050L),
        };
        if (!string.IsNullOrEmpty(extraPlugin))
        {
            plugins.Add(new PluginManifestEntry(extraPlugin, 1024L, 638_100_000_000_000_099L));
        }
        return ServerModManifest.Create(protocolVersion, radicleCommit, plugins);
    }

    [Fact]
    public void SteamLobbyCreationParityChecksAndConnectLobbyArgParsing()
    {
        var fabric = new FakeSteamNetworkFabric { SimulatedPingMs = 31 };
        using var hostSteam = fabric.CreatePeer(76561198000000101UL, "HostNate");
        using var goodGuestSteam = fabric.CreatePeer(76561198000000102UL, "FriendNora");
        using var badModGuestSteam = fabric.CreatePeer(76561198000000103UL, "ModMismatchGuest");
        using var badProtoGuestSteam = fabric.CreatePeer(76561198000000104UL, "ProtoMismatchGuest");

        var hostManifest = CreateManifest();
        var hostLobby = new SteamLobbyService(hostSteam);
        var created = hostLobby.CreateCoOpLobby(
            SteamLobbyPrivacy.FriendsOnly,
            maxPlayers: 4,
            localManifest: hostManifest,
            questMode: QuestSyncMode.SharedWorld,
            serverName: "Sanctuary Friends");

        Assert.NotNull(created);
        Assert.True(hostLobby.IsInLobby);
        Assert.True(hostLobby.IsLobbyOwner);
        Assert.True(hostLobby.InviteFriendViaOverlay());
        Assert.Contains(created!.LobbyId, hostSteam.OverlayInviteHistory);

        Assert.False(created.Metadata.ContainsKey("ip"));
        Assert.False(created.Metadata.ContainsKey("host_ip"));
        Assert.False(created.Metadata.ContainsKey("port"));

        var argFormats = new[]
        {
            new[] { "--fullscreen", "+connect_lobby", created.LobbyId.ToString() },
            new[] { $"+connect_lobby={created.LobbyId}" },
            new[] { $"+connect_lobby {created.LobbyId}" },
        };
        foreach (var args in argFormats)
        {
            var parsed = SteamLobbyService.ParseConnectLobbyArg(args);
            Assert.Equal(created.LobbyId, parsed);
        }
        Assert.False(SteamLobbyService.TryParseConnectLobbyArg(new[] { "--no-lobby", "+connect_lobby", "not-a-number" }, out _));

        var badModLobby = new SteamLobbyService(badModGuestSteam);
        var modReject = badModLobby.JoinLobbyWithParityCheck(created.LobbyId, CreateManifest(extraPlugin: "ExtraCheat.esp"));
        Assert.False(modReject.Succeeded);
        Assert.Equal(DisconnectReason.ModMismatch, modReject.FailureReason);
        Assert.False(badModLobby.IsInLobby);

        var badProtoLobby = new SteamLobbyService(badProtoGuestSteam);
        var protoReject = badProtoLobby.JoinLobbyWithParityCheck(created.LobbyId, CreateManifest(protocolVersion: 99));
        Assert.False(protoReject.Succeeded);
        Assert.Equal(DisconnectReason.ProtocolMismatch, protoReject.FailureReason);

        var goodGuestLobby = new SteamLobbyService(goodGuestSteam);
        var accepted = goodGuestLobby.JoinLobbyWithParityCheck(created.LobbyId, hostManifest);
        Assert.True(accepted.Succeeded);
        Assert.Equal(hostSteam.LocalSteamId, accepted.HostSteamId);
        Assert.Equal(NetEndpointKind.SteamP2p, accepted.ConnectEndpoint.Kind);
        Assert.Equal(string.Empty, accepted.ConnectEndpoint.Host);
        Assert.Equal((ushort)0, accepted.ConnectEndpoint.Port);
        Assert.Equal(hostSteam.LocalSteamId.Value, accepted.ConnectEndpoint.SteamId);
    }

    [Fact]
    public void SteamP2pFullCoOpSessionAll4ChannelsAuthAndGracefulHostShutdown()
    {
        var fabric = new FakeSteamNetworkFabric { SimulatedPingMs = 28 };
        using var hostSteam = fabric.CreatePeer(76561198000000201UL, "Host");
        using var guestSteam = fabric.CreatePeer(76561198000000202UL, "Guest");
        using var hostTransport = new SteamP2pTransport(hostSteam, requireAuthTicket: true);
        using var guestTransport = new SteamP2pTransport(guestSteam, requireAuthTicket: true);

        Assert.True(hostTransport.IsRelayOnly);
        Assert.False(guestTransport.Connect(new NetEndpoint(NetEndpointKind.UdpIpPort, "127.0.0.1", 27015)));

        var hostSink = new RecordingSink();
        var guestSink = new RecordingSink();

        Assert.True(hostTransport.StartServer(new NetListenConfig(MaxPeers: 4, UseSteamP2p: true, ServerName: "SDR Co-Op")));
        Assert.True(guestTransport.Connect(new NetEndpoint(NetEndpointKind.SteamP2p, SteamId: hostSteam.LocalSteamId.Value)));

        for (var i = 0; i < 6; i++)
        {
            hostTransport.PollEvents(hostSink);
            guestTransport.PollEvents(guestSink);
        }

        Assert.Single(hostSink.Connected);
        Assert.Equal(guestSteam.LocalSteamId.ToAccountId(), hostSink.Connected[0].AccountId);
        Assert.Single(guestSink.Connected);

        var guestPeerOnHost = hostSink.Connected[0].Peer;
        Assert.True(hostTransport.TryGetPeerSteamId(guestPeerOnHost, out var verifiedSteamId));
        Assert.Equal(guestSteam.LocalSteamId, verifiedSteamId);
        Assert.Equal(28, hostTransport.GetRoundTripTimeMs(guestPeerOnHost));
        Assert.Equal(28, guestTransport.GetRoundTripTimeMs(PeerId.LoopbackHost));

        foreach (var channel in Enum.GetValues<DeliveryChannel>())
        {
            var clientMsg = Encoding.UTF8.GetBytes($"c2s:{channel}");
            var hostMsg = Encoding.UTF8.GetBytes($"s2c:{channel}");
            Assert.True(guestTransport.Send(PeerId.LoopbackHost, clientMsg, channel));
            Assert.True(hostTransport.Send(guestPeerOnHost, hostMsg, channel));
        }

        hostTransport.PollEvents(hostSink);
        guestTransport.PollEvents(guestSink);

        Assert.Equal(4, hostSink.Messages.Count);
        Assert.Equal(4, guestSink.Messages.Count);
        foreach (var channel in Enum.GetValues<DeliveryChannel>())
        {
            Assert.Contains(hostSink.Messages, m => m.Channel == channel && Encoding.UTF8.GetString(m.Payload) == $"c2s:{channel}");
            Assert.Contains(guestSink.Messages, m => m.Channel == channel && Encoding.UTF8.GetString(m.Payload) == $"s2c:{channel}");
        }

        hostTransport.Stop();
        guestTransport.PollEvents(guestSink);
        Assert.Single(guestSink.Disconnected);
        Assert.Equal(DisconnectReason.HostShutdown, guestSink.Disconnected[0].Reason);
    }

    [Fact]
    public void SteamP2pRejectsForgedAuthTicketAndClaimedSteamIdMismatch()
    {
        var fabric = new FakeSteamNetworkFabric();
        using var hostSteam = fabric.CreatePeer(76561198000000301UL, "Host");
        using var forgedSteam = fabric.CreatePeer(76561198000000302UL, "Forged");
        using var spoofedSteam = fabric.CreatePeer(76561198000000303UL, "Spoofer");

        using var hostTransport = new SteamP2pTransport(hostSteam, requireAuthTicket: true);
        using var forgedTransport = new SteamP2pTransport(forgedSteam, requireAuthTicket: true)
        {
            OverrideAuthTicketForTesting = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4 },
        };
        using var spoofedTransport = new SteamP2pTransport(spoofedSteam, requireAuthTicket: true)
        {
            OverrideAuthClaimedSteamIdForTesting = new SteamId64(76561198000009999UL),
        };

        var hostSink = new RecordingSink();
        var forgedSink = new RecordingSink();
        var spoofedSink = new RecordingSink();

        Assert.True(hostTransport.StartServer(new NetListenConfig(MaxPeers: 4, UseSteamP2p: true)));
        Assert.True(forgedTransport.Connect(new NetEndpoint(NetEndpointKind.SteamP2p, SteamId: hostSteam.LocalSteamId.Value)));
        Assert.True(spoofedTransport.Connect(new NetEndpoint(NetEndpointKind.SteamP2p, SteamId: hostSteam.LocalSteamId.Value)));

        for (var i = 0; i < 6; i++)
        {
            hostTransport.PollEvents(hostSink);
            forgedTransport.PollEvents(forgedSink);
            spoofedTransport.PollEvents(spoofedSink);
        }

        Assert.Empty(hostSink.Connected);
        Assert.Contains(forgedSink.Disconnected, static d => d.Reason == DisconnectReason.AuthFailed);
        Assert.Contains(spoofedSink.Disconnected, static d => d.Reason == DisconnectReason.AuthFailed);
    }

    [Fact]
    public void SteamGameServerTransportAdvertisesAuthenticatesAndStopsCleanly()
    {
        var fabric = new FakeSteamNetworkFabric { SimulatedPingMs = 19 };
        using var serverSteam = fabric.CreatePeer(76561198000000401UL, "DedServer");
        using var clientSteam = fabric.CreatePeer(76561198000000402UL, "DedClient");

        var gsConfig = SteamGameServerConfig.Default with
        {
            BindIp = "127.0.0.1",
            GamePort = 27055,
            ServerName = "Commonwealth Dedicated",
            MapName = "SanctuaryHills",
            MaxPlayers = 16,
        };

        using var serverTransport = new SteamGameServerTransport(serverSteam, gsConfig, requireAuthTicket: true);
        using var clientTransport = new SteamGameServerTransport(clientSteam, gsConfig, requireAuthTicket: true);

        var manifest = CreateManifest();
        Assert.True(serverTransport.StartServer(new NetListenConfig(Port: 27055, MaxPeers: 16, ServerName: "Commonwealth Dedicated")));
        serverTransport.UpdateBrowserMetadata("SanctuaryHills", manifest, QuestSyncMode.SharedWorld, "pve");

        var advertised = fabric.GetAdvertisedGameServers();
        Assert.Single(advertised);
        Assert.True(advertised[0].IsActive);
        Assert.Equal("SanctuaryHills", advertised[0].MapName);
        Assert.Equal(manifest.PluginsHash, advertised[0].KeyValues[SteamLobbyService.KeyPluginHash]);

        var serverSink = new RecordingSink();
        var clientSink = new RecordingSink();
        Assert.True(clientTransport.Connect(new NetEndpoint(NetEndpointKind.UdpIpPort, "127.0.0.1", 27055)));

        for (var i = 0; i < 6; i++)
        {
            serverTransport.PollEvents(serverSink);
            clientTransport.PollEvents(clientSink);
        }

        Assert.Single(serverSink.Connected);
        Assert.Single(clientSink.Connected);

        var pingPayload = Encoding.UTF8.GetBytes("hello-dedicated");
        Assert.True(clientTransport.Send(PeerId.LoopbackHost, pingPayload, DeliveryChannel.Control));
        serverTransport.PollEvents(serverSink);
        Assert.Single(serverSink.Messages);
        Assert.Equal("hello-dedicated", Encoding.UTF8.GetString(serverSink.Messages[0].Payload));

        serverTransport.Stop();
        clientTransport.PollEvents(clientSink);
        Assert.Contains(clientSink.Disconnected, static d => d.Reason == DisconnectReason.HostShutdown);
    }

    [Fact]
    public void SteamLobbyServicePollsMidGameLobbyJoinRequestedInvites()
    {
        var fabric = new FakeSteamNetworkFabric();
        using var hostSteam = fabric.CreatePeer(76561198000000501UL, "Host");
        using var guestSteam = fabric.CreatePeer(76561198000000502UL, "Guest");

        var hostLobby = new SteamLobbyService(hostSteam);
        var created = hostLobby.CreateCoOpLobby(
            SteamLobbyPrivacy.FriendsOnly,
            maxPlayers: 4,
            localManifest: CreateManifest(),
            questMode: QuestSyncMode.SharedWorld,
            serverName: "Mid-Game Invite Test");
        Assert.NotNull(created);

        var guestLobby = new SteamLobbyService(guestSteam);
        Assert.True(guestSteam.Initialize());
        var received = new List<SteamLobbyJoinRequestedEvent>();
        guestLobby.LobbyJoinRequested += ev => received.Add(ev);

        Assert.Equal(0, guestLobby.PollIncomingInvites());
        Assert.Empty(received);

        guestSteam.SimulateLobbyJoinRequested(created!.LobbyId, hostSteam.LocalSteamId);
        Assert.Equal(1, guestLobby.PollIncomingInvites());
        Assert.Single(received);
        Assert.Equal(created.LobbyId, received[0].LobbyId);
        Assert.Equal(hostSteam.LocalSteamId, received[0].FriendSteamId);

        Assert.Equal(0, guestLobby.PollIncomingInvites());
        Assert.Single(received);
    }

    [Fact]
    public void InviteFriendViaOverlayChecksOverlayEnabledState()
    {
        var fabric = new FakeSteamNetworkFabric();
        using var hostSteam = fabric.CreatePeer(76561198000000601UL, "OverlayHost");
        var lobby = new SteamLobbyService(hostSteam);

        Assert.False(lobby.InviteFriendViaOverlay(out var noLobbyMsg));
        Assert.Equal("No active Steam lobby.", noLobbyMsg);

        var created = lobby.CreateCoOpLobby(
            SteamLobbyPrivacy.FriendsOnly,
            maxPlayers: 4,
            localManifest: CreateManifest(),
            questMode: QuestSyncMode.SharedWorld,
            serverName: "Overlay Check");
        Assert.NotNull(created);

        Assert.True(lobby.IsOverlayEnabled);
        Assert.True(lobby.InviteFriendViaOverlay(out var okMsg));
        Assert.Equal("Opened Steam Invite Overlay.", okMsg);

        hostSteam.OverlayEnabled = false;
        Assert.False(lobby.IsOverlayEnabled);
        Assert.False(lobby.InviteFriendViaOverlay(out var disabledMsg));
        Assert.Equal("Steam Overlay is disabled. Enable the Steam Overlay in Steam Settings or share your Join Code.", disabledMsg);
    }
}
