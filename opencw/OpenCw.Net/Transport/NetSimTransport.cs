using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Transport;

public sealed record NetSimConfig(
    int BaseRttMs = 60,
    int JitterMs = 15,
    double PacketLossRate = 0.0,
    double ReorderRate = 0.0,
    int Seed = 1337,
    int RetransmitTimeoutMs = 100,
    int MaxRetransmits = 32,
    int ReorderExtraDelayMs = 40);

public sealed class NetSimStats
{
    public long PacketsSent { get; internal set; }

    public long PacketsDelivered { get; internal set; }

    public long PacketsDropped { get; internal set; }

    public long PacketsReordered { get; internal set; }

    public long PacketsRetransmitted { get; internal set; }
}

public sealed class NetSimFabric
{
    private readonly object _gate = new();
    private readonly Random _rng;
    private readonly List<NetSimWireFrame> _inFlight = new();
    private readonly Dictionary<uint, NetSimTransport> _endpoints = new();
    private uint _nextEndpointId = 2u;
    private long _currentTimeMs;

    public NetSimFabric(NetSimConfig? config = null)
    {
        Config = config ?? new NetSimConfig();
        _rng = new Random(Config.Seed);
    }

    public NetSimConfig Config { get; }

    public NetSimStats Stats { get; } = new();

    public long CurrentTimeMs
    {
        get
        {
            lock (_gate)
            {
                return _currentTimeMs;
            }
        }
    }

    public NetSimTransport CreateServerTransport(string accountId = "sim-server")
    {
        lock (_gate)
        {
            var server = new NetSimTransport(this, 1u, accountId);
            _endpoints[1u] = server;
            return server;
        }
    }

    public NetSimTransport CreateClientTransport(string accountId)
    {
        lock (_gate)
        {
            var id = _nextEndpointId++;
            var client = new NetSimTransport(this, id, accountId);
            _endpoints[id] = client;
            return client;
        }
    }

    public void AdvanceTimeMs(long deltaMs)
    {
        if (deltaMs <= 0)
        {
            return;
        }
        lock (_gate)
        {
            _currentTimeMs += deltaMs;
        }
    }

    internal void SendWireFrame(
        uint fromEndpointId,
        uint toEndpointId,
        NetSimFrameKind kind,
        DeliveryChannel channel,
        uint sequence,
        uint ackSequence,
        long sentTimeMs,
        byte[]? payload,
        DisconnectReason reason = DisconnectReason.Graceful,
        string text = "")
    {
        lock (_gate)
        {
            Stats.PacketsSent++;
            if (Config.PacketLossRate > 0.0 && _rng.NextDouble() < Config.PacketLossRate)
            {
                Stats.PacketsDropped++;
                return;
            }

            var oneWay = Math.Max(1, Config.BaseRttMs / 2);
            var jitter = Config.JitterMs > 0 ? _rng.Next(-Config.JitterMs, Config.JitterMs + 1) : 0;
            var delay = Math.Max(1, oneWay + jitter);

            if (Config.ReorderRate > 0.0 && _rng.NextDouble() < Config.ReorderRate)
            {
                delay += Math.Max(1, Config.ReorderExtraDelayMs) + _rng.Next(1, 25);
                Stats.PacketsReordered++;
            }

            _inFlight.Add(new NetSimWireFrame(
                fromEndpointId,
                toEndpointId,
                kind,
                channel,
                sequence,
                ackSequence,
                sentTimeMs,
                _currentTimeMs + delay,
                payload,
                reason,
                text));
        }
    }

    internal List<NetSimWireFrame> DrainDueFrames(uint receiverEndpointId)
    {
        var ready = new List<NetSimWireFrame>();
        lock (_gate)
        {
            for (var i = _inFlight.Count - 1; i >= 0; i--)
            {
                var frame = _inFlight[i];
                if (frame.ToEndpointId == receiverEndpointId && frame.DeliverAtMs <= _currentTimeMs)
                {
                    ready.Add(frame);
                    _inFlight.RemoveAt(i);
                    Stats.PacketsDelivered++;
                }
            }
        }
        ready.Sort(static (a, b) => a.DeliverAtMs.CompareTo(b.DeliverAtMs));
        return ready;
    }

    internal bool HasServerListening()
    {
        lock (_gate)
        {
            return _endpoints.TryGetValue(1u, out var server) && server.IsRunning && server.IsServer;
        }
    }

    internal void RecordRetransmit()
    {
        lock (_gate)
        {
            Stats.PacketsRetransmitted++;
        }
    }
}

internal enum NetSimFrameKind : byte
{
    ConnectReq = 1,
    ConnectAck = 2,
    Data = 3,
    Ack = 4,
    Disconnect = 5,
}

internal readonly record struct NetSimWireFrame(
    uint FromEndpointId,
    uint ToEndpointId,
    NetSimFrameKind Kind,
    DeliveryChannel Channel,
    uint Sequence,
    uint AckSequence,
    long SentTimeMs,
    long DeliverAtMs,
    byte[]? Payload,
    DisconnectReason Reason,
    string Text);

public sealed class NetSimTransport : INetTransport
{
    private sealed class ReliableChannelState
    {
        public uint NextSendSeq = 1u;
        public uint ExpectedRecvSeq = 1u;
        public uint LastUnreliableRecvSeq;
        public readonly Dictionary<uint, PendingOutbound> PendingOut = new();
        public readonly Dictionary<uint, byte[]> ReorderBuffer = new();
    }

    private sealed class PendingOutbound
    {
        public PendingOutbound(uint sequence, byte[] payload, long initialSendMs)
        {
            Sequence = sequence;
            Payload = payload;
            InitialSendMs = initialSendMs;
            LastSendMs = initialSendMs;
        }

        public uint Sequence { get; }

        public byte[] Payload { get; }

        public long InitialSendMs { get; }

        public long LastSendMs { get; set; }

        public int Retries { get; set; }
    }

    private sealed class SimPeerState
    {
        public SimPeerState(PeerId peerId, uint endpointId, string accountId)
        {
            PeerId = peerId;
            EndpointId = endpointId;
            AccountId = accountId;
            Channels = new[]
            {
                new ReliableChannelState(),
                new ReliableChannelState(),
                new ReliableChannelState(),
                new ReliableChannelState(),
            };
        }

        public PeerId PeerId { get; }

        public uint EndpointId { get; }

        public string AccountId { get; }

        public ReliableChannelState[] Channels { get; }

        public double SmoothedRttMs { get; set; }
    }

    private readonly NetSimFabric _fabric;
    private readonly uint _endpointId;
    private readonly string _accountId;
    private readonly Dictionary<PeerId, SimPeerState> _peers = new();
    private readonly Dictionary<uint, PeerId> _endpointToPeer = new();
    private bool _isRunning;
    private bool _isServer;
    private bool _connectingToServer;
    private long _lastConnectAttemptMs;
    private int _maxPeers = 64;
    private bool _disposed;

    internal NetSimTransport(NetSimFabric fabric, uint endpointId, string accountId)
    {
        _fabric = fabric;
        _endpointId = endpointId;
        _accountId = string.IsNullOrWhiteSpace(accountId) ? $"sim-peer-{endpointId}" : accountId;
    }

    public uint EndpointId => _endpointId;

    public bool IsRunning => _isRunning;

    public bool IsServer => _isServer;

    public bool StartServer(NetListenConfig config)
    {
        if (_disposed)
        {
            return false;
        }
        _isServer = true;
        _isRunning = true;
        _maxPeers = Math.Max(1, config.MaxPeers);
        return true;
    }

    public bool Connect(NetEndpoint endpoint)
    {
        if (_disposed || !_fabric.HasServerListening())
        {
            return false;
        }
        _isServer = false;
        _isRunning = true;
        _connectingToServer = true;
        _lastConnectAttemptMs = _fabric.CurrentTimeMs;
        _fabric.SendWireFrame(
            _endpointId,
            1u,
            NetSimFrameKind.ConnectReq,
            DeliveryChannel.Control,
            0u,
            0u,
            _fabric.CurrentTimeMs,
            null,
            DisconnectReason.Graceful,
            _accountId);
        return true;
    }

    public void Stop()
    {
        if (!_isRunning)
        {
            return;
        }
        var reason = _isServer ? DisconnectReason.HostShutdown : DisconnectReason.Graceful;
        var detail = _isServer ? "Host stopped." : "Client stopped.";
        var peersSnapshot = new List<SimPeerState>(_peers.Values);
        for (var i = 0; i < peersSnapshot.Count; i++)
        {
            var peer = peersSnapshot[i];
            _fabric.SendWireFrame(
                _endpointId,
                peer.EndpointId,
                NetSimFrameKind.Disconnect,
                DeliveryChannel.Control,
                0u,
                0u,
                _fabric.CurrentTimeMs,
                null,
                reason,
                detail);
        }
        _peers.Clear();
        _endpointToPeer.Clear();
        _connectingToServer = false;
        _isRunning = false;
    }

    public void PollEvents(INetEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (!_isRunning)
        {
            return;
        }

        var now = _fabric.CurrentTimeMs;

        if (_connectingToServer && now - _lastConnectAttemptMs >= Math.Max(20, _fabric.Config.RetransmitTimeoutMs))
        {
            _lastConnectAttemptMs = now;
            _fabric.RecordRetransmit();
            _fabric.SendWireFrame(
                _endpointId,
                1u,
                NetSimFrameKind.ConnectReq,
                DeliveryChannel.Control,
                0u,
                0u,
                now,
                null,
                DisconnectReason.Graceful,
                _accountId);
        }

        var frames = _fabric.DrainDueFrames(_endpointId);
        for (var i = 0; i < frames.Count; i++)
        {
            HandleFrame(frames[i], sink, now);
        }

        ProcessRetransmissions(sink, now);
    }

    public bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (!_isRunning || !_peers.TryGetValue(peer, out var state))
        {
            return false;
        }
        var copy = payload.ToArray();
        var channelState = state.Channels[(int)channel];
        var seq = channelState.NextSendSeq++;
        var now = _fabric.CurrentTimeMs;
        if (IsReliable(channel))
        {
            channelState.PendingOut[seq] = new PendingOutbound(seq, copy, now);
        }
        _fabric.SendWireFrame(
            _endpointId,
            state.EndpointId,
            NetSimFrameKind.Data,
            channel,
            seq,
            0u,
            now,
            copy);
        return true;
    }

    public void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null)
    {
        if (!_isRunning)
        {
            return;
        }
        foreach (var peerId in _peers.Keys)
        {
            if (exclude.HasValue && exclude.Value == peerId)
            {
                continue;
            }
            Send(peerId, payload, channel);
        }
    }

    public void Disconnect(PeerId peer, DisconnectReason reason, string detail = "")
    {
        if (!_peers.TryGetValue(peer, out var state))
        {
            return;
        }
        _peers.Remove(peer);
        _endpointToPeer.Remove(state.EndpointId);
        _fabric.SendWireFrame(
            _endpointId,
            state.EndpointId,
            NetSimFrameKind.Disconnect,
            DeliveryChannel.Control,
            0u,
            0u,
            _fabric.CurrentTimeMs,
            null,
            reason,
            detail ?? string.Empty);
    }

    public int GetRoundTripTimeMs(PeerId peer)
    {
        if (_peers.TryGetValue(peer, out var state))
        {
            return state.SmoothedRttMs > 0.0 ? (int)Math.Round(state.SmoothedRttMs) : _fabric.Config.BaseRttMs;
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Stop();
    }

    private void HandleFrame(NetSimWireFrame frame, INetEventSink sink, long now)
    {
        if (frame.Kind == NetSimFrameKind.ConnectReq)
        {
            if (!_isServer)
            {
                return;
            }
            if (!_endpointToPeer.TryGetValue(frame.FromEndpointId, out var peerId))
            {
                if (_peers.Count >= _maxPeers)
                {
                    _fabric.SendWireFrame(
                        _endpointId,
                        frame.FromEndpointId,
                        NetSimFrameKind.Disconnect,
                        DeliveryChannel.Control,
                        0u,
                        0u,
                        now,
                        null,
                        DisconnectReason.ServerFull,
                        "Server is full.");
                    return;
                }
                peerId = new PeerId(frame.FromEndpointId);
                var peerState = new SimPeerState(peerId, frame.FromEndpointId, frame.Text);
                _peers[peerId] = peerState;
                _endpointToPeer[frame.FromEndpointId] = peerId;
                sink.OnPeerConnected(peerId, peerState.AccountId);
            }
            _fabric.SendWireFrame(
                _endpointId,
                frame.FromEndpointId,
                NetSimFrameKind.ConnectAck,
                DeliveryChannel.Control,
                0u,
                0u,
                frame.SentTimeMs,
                null,
                DisconnectReason.Graceful,
                _accountId);
            return;
        }

        if (frame.Kind == NetSimFrameKind.ConnectAck)
        {
            if (_isServer)
            {
                return;
            }
            _connectingToServer = false;
            if (!_endpointToPeer.ContainsKey(frame.FromEndpointId))
            {
                var serverPeer = PeerId.LoopbackHost;
                var serverState = new SimPeerState(serverPeer, frame.FromEndpointId, frame.Text)
                {
                    SmoothedRttMs = Math.Max(1.0, now - frame.SentTimeMs),
                };
                _peers[serverPeer] = serverState;
                _endpointToPeer[frame.FromEndpointId] = serverPeer;
                sink.OnPeerConnected(serverPeer, serverState.AccountId);
            }
            return;
        }

        if (frame.Kind == NetSimFrameKind.Disconnect)
        {
            if (_endpointToPeer.TryGetValue(frame.FromEndpointId, out var discPeer))
            {
                _endpointToPeer.Remove(frame.FromEndpointId);
                _peers.Remove(discPeer);
                sink.OnPeerDisconnected(discPeer, frame.Reason, frame.Text);
            }
            else if (_connectingToServer && frame.FromEndpointId == 1u)
            {
                _connectingToServer = false;
                sink.OnPeerDisconnected(PeerId.LoopbackHost, frame.Reason, frame.Text);
            }
            return;
        }

        if (frame.Kind == NetSimFrameKind.Ack)
        {
            if (_endpointToPeer.TryGetValue(frame.FromEndpointId, out var ackPeerId) &&
                _peers.TryGetValue(ackPeerId, out var ackPeer))
            {
                var ch = ackPeer.Channels[(int)frame.Channel];
                if (ch.PendingOut.Remove(frame.AckSequence, out var acked))
                {
                    var sampleRtt = Math.Max(1.0, now - acked.InitialSendMs);
                    ackPeer.SmoothedRttMs = ackPeer.SmoothedRttMs <= 0.0
                        ? sampleRtt
                        : (ackPeer.SmoothedRttMs * 0.8) + (sampleRtt * 0.2);
                }
            }
            return;
        }

        if (frame.Kind == NetSimFrameKind.Data)
        {
            if (!_endpointToPeer.TryGetValue(frame.FromEndpointId, out var dataPeerId) ||
                !_peers.TryGetValue(dataPeerId, out var dataPeer))
            {
                return;
            }
            var payload = frame.Payload ?? Array.Empty<byte>();
            var channelState = dataPeer.Channels[(int)frame.Channel];
            if (IsReliable(frame.Channel))
            {
                _fabric.SendWireFrame(
                    _endpointId,
                    frame.FromEndpointId,
                    NetSimFrameKind.Ack,
                    frame.Channel,
                    0u,
                    frame.Sequence,
                    frame.SentTimeMs,
                    null);

                if (frame.Sequence < channelState.ExpectedRecvSeq)
                {
                    return;
                }
                if (frame.Sequence == channelState.ExpectedRecvSeq)
                {
                    channelState.ExpectedRecvSeq++;
                    sink.OnDataReceived(dataPeerId, payload, frame.Channel);
                    while (channelState.ReorderBuffer.Remove(channelState.ExpectedRecvSeq, out var buffered))
                    {
                        channelState.ExpectedRecvSeq++;
                        sink.OnDataReceived(dataPeerId, buffered, frame.Channel);
                    }
                }
                else if (!channelState.ReorderBuffer.ContainsKey(frame.Sequence))
                {
                    channelState.ReorderBuffer[frame.Sequence] = payload;
                }
            }
            else
            {
                if (frame.Sequence > channelState.LastUnreliableRecvSeq)
                {
                    channelState.LastUnreliableRecvSeq = frame.Sequence;
                    sink.OnDataReceived(dataPeerId, payload, frame.Channel);
                }
            }
        }
    }

    private void ProcessRetransmissions(INetEventSink sink, long now)
    {
        var timeoutMs = Math.Max(20, _fabric.Config.RetransmitTimeoutMs);
        var maxRetries = Math.Max(1, _fabric.Config.MaxRetransmits);
        List<PeerId>? timedOutPeers = null;

        foreach (var pair in _peers)
        {
            var peer = pair.Value;
            var peerFailed = false;
            for (var c = 0; c < peer.Channels.Length && !peerFailed; c++)
            {
                var channel = (DeliveryChannel)c;
                if (!IsReliable(channel))
                {
                    continue;
                }
                var chState = peer.Channels[c];
                foreach (var pending in chState.PendingOut.Values)
                {
                    if (now - pending.LastSendMs >= timeoutMs)
                    {
                        if (pending.Retries >= maxRetries)
                        {
                            peerFailed = true;
                            break;
                        }
                        pending.Retries++;
                        pending.LastSendMs = now;
                        _fabric.RecordRetransmit();
                        _fabric.SendWireFrame(
                            _endpointId,
                            peer.EndpointId,
                            NetSimFrameKind.Data,
                            channel,
                            pending.Sequence,
                            0u,
                            now,
                            pending.Payload);
                    }
                }
            }
            if (peerFailed)
            {
                timedOutPeers ??= new List<PeerId>();
                timedOutPeers.Add(pair.Key);
            }
        }

        if (timedOutPeers is not null)
        {
            for (var i = 0; i < timedOutPeers.Count; i++)
            {
                var peerId = timedOutPeers[i];
                if (_peers.Remove(peerId, out var removed))
                {
                    _endpointToPeer.Remove(removed.EndpointId);
                    sink.OnPeerDisconnected(peerId, DisconnectReason.Timeout, "Reliable retransmission limit exceeded.");
                }
            }
        }
    }

    private static bool IsReliable(DeliveryChannel channel) => channel != DeliveryChannel.Snapshots;
}
