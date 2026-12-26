using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Transport;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class TransportSoakTests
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

    [Fact]
    public void LoopbackTransportExchangesAllChannelsAndPropagatesHostShutdown()
    {
        var (server, client) = LoopbackTransport.CreatePair("local:host");
        using (server)
        using (client)
        {
            var serverSink = new RecordingSink();
            var clientSink = new RecordingSink();

            Assert.True(server.StartServer(NetListenConfig.Default));
            Assert.True(client.Connect(NetEndpoint.Loopback));

            server.PollEvents(serverSink);
            client.PollEvents(clientSink);

            Assert.Single(serverSink.Connected);
            Assert.Equal("local:host", serverSink.Connected[0].AccountId);
            Assert.Single(clientSink.Connected);
            Assert.Equal(0, server.GetRoundTripTimeMs(PeerId.LoopbackHost));
            Assert.Equal(0, client.GetRoundTripTimeMs(PeerId.LoopbackHost));

            foreach (var channel in Enum.GetValues<DeliveryChannel>())
            {
                var payload = new byte[] { (byte)channel, 0xAA, 0x55 };
                Assert.True(client.Send(PeerId.LoopbackHost, payload, channel));
                server.Broadcast(payload, channel);
            }

            server.PollEvents(serverSink);
            client.PollEvents(clientSink);

            Assert.Equal(4, serverSink.Messages.Count);
            Assert.Equal(4, clientSink.Messages.Count);

            server.Broadcast(new byte[] { 1 }, DeliveryChannel.Control, exclude: PeerId.LoopbackHost);
            client.PollEvents(clientSink);
            Assert.Equal(4, clientSink.Messages.Count);

            server.Stop();
            client.PollEvents(clientSink);
            Assert.Single(clientSink.Disconnected);
            Assert.Equal(DisconnectReason.HostShutdown, clientSink.Disconnected[0].Reason);
        }
    }

    [Theory]
    [InlineData(2, 50, 10, 0.05, 0.10, 101)]
    [InlineData(8, 120, 25, 0.05, 0.15, 202)]
    [InlineData(32, 250, 40, 0.05, 0.20, 303)]
    public void NetSimTransportSoakHandlesLossJitterAndReorderingAcrossClientCounts(
        int clientCount,
        int baseRttMs,
        int jitterMs,
        double lossRate,
        double reorderRate,
        int seed)
    {
        var fabric = new NetSimFabric(new NetSimConfig(
            BaseRttMs: baseRttMs,
            JitterMs: jitterMs,
            PacketLossRate: lossRate,
            ReorderRate: reorderRate,
            Seed: seed,
            RetransmitTimeoutMs: Math.Max(80, baseRttMs),
            MaxRetransmits: 64,
            ReorderExtraDelayMs: 35));

        using var server = fabric.CreateServerTransport("sim-server");
        var serverSink = new RecordingSink();
        Assert.True(server.StartServer(new NetListenConfig(MaxPeers: clientCount + 4)));

        var clients = new NetSimTransport[clientCount];
        var clientSinks = new RecordingSink[clientCount];
        try
        {
            for (var i = 0; i < clientCount; i++)
            {
                clients[i] = fabric.CreateClientTransport($"sim-client-{i + 1}");
                clientSinks[i] = new RecordingSink();
                Assert.True(clients[i].Connect(new NetEndpoint(NetEndpointKind.UdpIpPort, "127.0.0.1", 27015)));
            }

            for (var step = 0; step < 800 && (serverSink.Connected.Count < clientCount || !AllConnected(clientSinks)); step++)
            {
                fabric.AdvanceTimeMs(20);
                server.PollEvents(serverSink);
                for (var i = 0; i < clientCount; i++)
                {
                    clients[i].PollEvents(clientSinks[i]);
                }
            }

            Assert.Equal(clientCount, serverSink.Connected.Count);
            for (var i = 0; i < clientCount; i++)
            {
                Assert.Single(clientSinks[i].Connected);
            }

            const int reliableMessagesPerClient = 12;
            const int snapshotMessagesPerClient = 8;

            for (var seq = 1; seq <= reliableMessagesPerClient; seq++)
            {
                for (var i = 0; i < clientCount; i++)
                {
                    var packet = new byte[8];
                    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), i);
                    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4, 4), seq);
                    var channel = (seq % 3) switch
                    {
                        0 => DeliveryChannel.Control,
                        1 => DeliveryChannel.WorldEvents,
                        _ => DeliveryChannel.Gameplay,
                    };
                    Assert.True(clients[i].Send(PeerId.LoopbackHost, packet, channel));
                }

                if (seq <= snapshotMessagesPerClient)
                {
                    var snap = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(snap, seq);
                    server.Broadcast(snap, DeliveryChannel.Snapshots);
                }

                fabric.AdvanceTimeMs(25);
                server.PollEvents(serverSink);
                for (var i = 0; i < clientCount; i++)
                {
                    clients[i].PollEvents(clientSinks[i]);
                }
            }

            var expectedTotalReliable = clientCount * reliableMessagesPerClient;
            for (var step = 0; step < 1500 && CountNonSnapshot(serverSink) < expectedTotalReliable; step++)
            {
                fabric.AdvanceTimeMs(25);
                server.PollEvents(serverSink);
                for (var i = 0; i < clientCount; i++)
                {
                    clients[i].PollEvents(clientSinks[i]);
                }
            }

            Assert.Equal(expectedTotalReliable, CountNonSnapshot(serverSink));
            Assert.True(fabric.Stats.PacketsDropped > 0);
            Assert.True(fabric.Stats.PacketsRetransmitted > 0);

            var perClientPerChannelSeqs = new Dictionary<(int ClientIdx, DeliveryChannel Channel), List<int>>();
            foreach (var msg in serverSink.Messages)
            {
                if (msg.Channel == DeliveryChannel.Snapshots)
                {
                    continue;
                }
                var clientIdx = BinaryPrimitives.ReadInt32LittleEndian(msg.Payload.AsSpan(0, 4));
                var seq = BinaryPrimitives.ReadInt32LittleEndian(msg.Payload.AsSpan(4, 4));
                var key = (clientIdx, msg.Channel);
                if (!perClientPerChannelSeqs.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    perClientPerChannelSeqs[key] = list;
                }
                list.Add(seq);
            }

            foreach (var list in perClientPerChannelSeqs.Values)
            {
                for (var i = 1; i < list.Count; i++)
                {
                    Assert.True(list[i] > list[i - 1], "Reliable channel delivered out of order.");
                }
            }

            for (var i = 0; i < clientCount; i++)
            {
                var lastSnap = 0;
                foreach (var msg in clientSinks[i].Messages)
                {
                    if (msg.Channel != DeliveryChannel.Snapshots)
                    {
                        continue;
                    }
                    var snapSeq = BinaryPrimitives.ReadInt32LittleEndian(msg.Payload);
                    Assert.True(snapSeq > lastSnap, "Snapshots channel failed to drop older sequence.");
                    lastSnap = snapSeq;
                }
            }
        }
        finally
        {
            for (var i = 0; i < clientCount; i++)
            {
                clients[i]?.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(32)]
    public void UdpNetTransportLocalhostEphemeralPortsSoak(int clientCount)
    {
        using var server = new UdpNetTransport("udp-server");
        server.DiscoveryPluginsHash = "TESTHASH123";
        var serverSink = new RecordingSink();
        Assert.True(server.StartServer(new NetListenConfig(Port: 0, MaxPeers: clientCount + 4, EnableLanDiscovery: true, ServerName: "LocalUDP")));
        var port = server.LocalPort;
        Assert.True(port > 0);

        var clients = new UdpNetTransport[clientCount];
        var clientSinks = new RecordingSink[clientCount];
        try
        {
            for (var i = 0; i < clientCount; i++)
            {
                clients[i] = new UdpNetTransport($"udp-client-{i + 1}");
                clientSinks[i] = new RecordingSink();
                Assert.True(clients[i].Connect(new NetEndpoint(NetEndpointKind.UdpIpPort, "127.0.0.1", port)));
            }

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && (serverSink.Connected.Count < clientCount || !AllConnected(clientSinks)))
            {
                server.PollEvents(serverSink);
                for (var i = 0; i < clientCount; i++)
                {
                    clients[i].PollEvents(clientSinks[i]);
                }
                Thread.Sleep(2);
            }

            Assert.Equal(clientCount, serverSink.Connected.Count);
            Assert.True(AllConnected(clientSinks));

            const int messagesPerClient = 6;
            for (var m = 1; m <= messagesPerClient; m++)
            {
                for (var i = 0; i < clientCount; i++)
                {
                    var payload = new byte[8];
                    BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), i);
                    BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4, 4), m);
                    Assert.True(clients[i].Send(PeerId.LoopbackHost, payload, DeliveryChannel.Gameplay));
                }

                var broadcast = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(broadcast, m);
                server.Broadcast(broadcast, DeliveryChannel.WorldEvents);
            }

            var expectedServerMsgs = clientCount * messagesPerClient;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 5000 &&
                   (serverSink.Messages.Count < expectedServerMsgs || !AllReceivedAtLeast(clientSinks, messagesPerClient)))
            {
                server.PollEvents(serverSink);
                for (var i = 0; i < clientCount; i++)
                {
                    clients[i].PollEvents(clientSinks[i]);
                }
                Thread.Sleep(2);
            }

            Assert.Equal(expectedServerMsgs, serverSink.Messages.Count);
            for (var i = 0; i < clientCount; i++)
            {
                Assert.True(clientSinks[i].Messages.Count >= messagesPerClient);
            }
        }
        finally
        {
            for (var i = 0; i < clientCount; i++)
            {
                clients[i]?.Dispose();
            }
        }
    }

    private static int CountNonSnapshot(RecordingSink sink)
    {
        var count = 0;
        for (var i = 0; i < sink.Messages.Count; i++)
        {
            if (sink.Messages[i].Channel != DeliveryChannel.Snapshots)
            {
                count++;
            }
        }
        return count;
    }

    private static bool AllConnected(RecordingSink[] sinks)
    {
        for (var i = 0; i < sinks.Length; i++)
        {
            if (sinks[i].Connected.Count == 0)
            {
                return false;
            }
        }
        return true;
    }

    private static bool AllReceivedAtLeast(RecordingSink[] sinks, int minCount)
    {
        for (var i = 0; i < sinks.Length; i++)
        {
            if (sinks[i].Messages.Count < minCount)
            {
                return false;
            }
        }
        return true;
    }
}
