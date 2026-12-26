using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;

namespace OpenCommonwealth.Net.Transport;

public sealed record LanServerBeacon(
    string ServerName,
    string HostAddress,
    ushort Port,
    int CurrentPlayers,
    int MaxPlayers,
    ushort ProtocolVersion,
    string PluginsHash);

public sealed class UdpNetTransport : INetTransport
{
    public const int MaxDatagramBytes = 4096;
    public const int MaxPendingOutboundPerChannel = 256;
    public const int AbsoluteMaxPeers = 128;
    public const int MaxDiscoveredBeacons = 64;
    public const int MaxPendingAuthChallenges = 128;

    private const byte Magic0 = 0x47;
    private const byte Magic1 = 0x45;
    private const int HeaderSize = 20;
    private const int ReceiveBufferSize = MaxDatagramBytes + HeaderSize + 64;
    private const int SioUdpConnReset = -1744830452;

    private enum FrameType : byte
    {
        ConnectReq = 1,
        ConnectAck = 2,
        Data = 3,
        Ack = 4,
        Heartbeat = 5,
        Disconnect = 6,
        DiscoveryProbe = 7,
        DiscoveryReply = 8,
        AuthChallenge = 9,
        AuthResponse = 10,
    }

    private sealed class OutboundPacket
    {
        public OutboundPacket(uint sequence, byte[] frameBytes, long initialSendMs)
        {
            Sequence = sequence;
            FrameBytes = frameBytes;
            InitialSendMs = initialSendMs;
            LastSendMs = initialSendMs;
        }

        public uint Sequence { get; }

        public byte[] FrameBytes { get; }

        public long InitialSendMs { get; }

        public long LastSendMs { get; set; }

        public int Retries { get; set; }
    }

    private sealed class ChannelState
    {
        public uint NextSendSeq = 1u;
        public uint ExpectedRecvSeq = 1u;
        public uint LastUnreliableRecvSeq;
        public readonly Dictionary<uint, OutboundPacket> PendingOut = new();
        public readonly Dictionary<uint, byte[]> ReorderBuffer = new();
    }

    private sealed class UdpPeerState
    {
        public UdpPeerState(PeerId peerId, IPEndPoint endPoint, uint sessionToken, string accountId, bool isAuthenticated, long nowMs)
        {
            PeerId = peerId;
            EndPoint = endPoint;
            SessionToken = sessionToken;
            AccountId = accountId;
            IsAuthenticated = isAuthenticated;
            LastReceivedMs = nowMs;
            LastSentMs = nowMs;
            Channels = new[]
            {
                new ChannelState(),
                new ChannelState(),
                new ChannelState(),
                new ChannelState(),
            };
        }

        public PeerId PeerId { get; }

        public IPEndPoint EndPoint { get; }

        public uint SessionToken { get; }

        public string AccountId { get; }

        public bool IsAuthenticated { get; }

        public ChannelState[] Channels { get; }

        public long LastReceivedMs { get; set; }

        public long LastSentMs { get; set; }

        public double SmoothedRttMs { get; set; }
    }

    private readonly record struct PendingAuthEntry(
        CrossPlayChallenge Challenge,
        uint SessionToken,
        long IssuedMonotonicMs);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _receiveBuffer = new byte[ReceiveBufferSize];
    private readonly Dictionary<PeerId, UdpPeerState> _peers = new();
    private readonly Dictionary<string, PeerId> _endpointMap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingAuthEntry> _pendingAuth = new(StringComparer.Ordinal);
    private readonly List<LanServerBeacon> _discoveredBeacons = new();
    private readonly Dictionary<string, (LanServerBeacon Beacon, long ExpiresAtMs)> _discoveredBeaconMap = new(StringComparer.Ordinal);
    private long _discoveryActiveUntilMs;
    private Socket? _socket;
    private IPEndPoint? _connectingTarget;
    private uint _localSessionToken;
    private uint _nextPeerIdValue = 2u;
    private long _lastConnectSendMs;
    private NetListenConfig _listenConfig = NetListenConfig.Default;
    private bool _isRunning;
    private bool _isServer;
    private bool _disposed;

    public UdpNetTransport(string localAccountId = "udp-client")
    {
        LocalAccountId = string.IsNullOrWhiteSpace(localAccountId) ? "udp-client" : localAccountId;
    }

    public string LocalAccountId { get; set; }

    public string DiscoveryPluginsHash { get; set; } = string.Empty;

    public bool RequireChallengeAuth { get; set; }

    public bool AllowTrustedLanAccountClaims { get; set; }

    public CrossPlayIdentityProvider? IdentityProvider { get; set; }

    public CrossPlayIdentitySecret? LocalIdentitySecret { get; set; }

    public int HeartbeatIntervalMs { get; set; } = 2000;

    public int HeartbeatTimeoutMs { get; set; } = 10000;

    public int BaseRetransmitMs { get; set; } = 80;

    public int MaxRetransmits { get; set; } = 24;

    public long SocketErrorCount { get; private set; }

    public int LastSocketErrorCode { get; private set; }

    public string LastErrorMessage { get; private set; } = string.Empty;

    public ushort LocalPort
    {
        get
        {
            if (_socket?.LocalEndPoint is IPEndPoint ep)
            {
                return (ushort)ep.Port;
            }
            return 0;
        }
    }

    public bool IsRunning => _isRunning;

    public bool IsServer => _isServer;

    public bool IsPeerAuthenticated(PeerId peer) =>
        _peers.TryGetValue(peer, out var state) && state.IsAuthenticated;

    public bool StartServer(NetListenConfig config)
    {
        if (_disposed)
        {
            return false;
        }
        Stop();
        try
        {
            var socket = CreateUdpSocket(RecordSocketError);
            socket.Bind(new IPEndPoint(IPAddress.Any, config.Port));
            _socket = socket;
            _listenConfig = config with { MaxPeers = Math.Clamp(config.MaxPeers, 1, AbsoluteMaxPeers) };
            _isServer = true;
            _isRunning = true;
            _localSessionToken = CreateSessionToken();
            return true;
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
            return false;
        }
    }

    public bool Connect(NetEndpoint endpoint)
    {
        if (_disposed || endpoint.Kind != NetEndpointKind.UdpIpPort || endpoint.Port == 0)
        {
            return false;
        }
        Stop();
        try
        {
            var hostText = string.IsNullOrWhiteSpace(endpoint.Host) ? "127.0.0.1" : endpoint.Host.Trim();
            if (!IPAddress.TryParse(hostText, out var address))
            {
                var addresses = Dns.GetHostAddresses(hostText);
                address = Array.Find(addresses, static a => a.AddressFamily == AddressFamily.InterNetwork);
                if (address is null)
                {
                    return false;
                }
            }

            var socket = CreateUdpSocket(RecordSocketError);
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            _socket = socket;
            _isServer = false;
            _isRunning = true;
            _localSessionToken = CreateSessionToken();
            _connectingTarget = new IPEndPoint(address, endpoint.Port);
            _lastConnectSendMs = NowMs();

            var claimedId = LocalIdentitySecret?.AccountId.Format() ?? LocalAccountId;
            var connectPayload = Encoding.UTF8.GetBytes(claimedId);
            SendRaw(_connectingTarget, BuildFrame(FrameType.ConnectReq, DeliveryChannel.Control, 0u, 0u, 0u, _localSessionToken, connectPayload));
            return true;
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
            return false;
        }
    }

    public void Stop()
    {
        if (!_isRunning && _socket is null)
        {
            return;
        }
        var reason = _isServer ? DisconnectReason.HostShutdown : DisconnectReason.Graceful;
        var detail = _isServer ? "Server shutting down." : "Client disconnected.";
        var payload = BuildDisconnectPayload(reason, detail);
        foreach (var peer in _peers.Values)
        {
            SendRaw(peer.EndPoint, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, peer.SessionToken, payload));
        }
        _peers.Clear();
        _endpointMap.Clear();
        _pendingAuth.Clear();
        _connectingTarget = null;
        _isRunning = false;
        try
        {
            _socket?.Close();
            _socket?.Dispose();
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
        }
        catch (ObjectDisposedException ex)
        {
            RecordSocketError(ex);
        }
        _socket = null;
    }

    public void PollEvents(INetEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var socket = _socket;
        if (!_isRunning || socket is null)
        {
            return;
        }

        var now = NowMs();
        DrainIncomingDatagrams(socket, sink, now);

        if (_connectingTarget is not null && !_isServer && now - _lastConnectSendMs >= Math.Max(50, BaseRetransmitMs))
        {
            _lastConnectSendMs = now;
            var claimedId = LocalIdentitySecret?.AccountId.Format() ?? LocalAccountId;
            var connectPayload = Encoding.UTF8.GetBytes(claimedId);
            SendRaw(_connectingTarget, BuildFrame(FrameType.ConnectReq, DeliveryChannel.Control, 0u, 0u, 0u, _localSessionToken, connectPayload));
        }

        PruneExpiredAuthChallenges(now);
        MaintainPeers(sink, now);
    }

    public bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (!_isRunning || _socket is null || payload.Length > MaxDatagramBytes || !_peers.TryGetValue(peer, out var state))
        {
            return false;
        }
        var ch = state.Channels[(int)channel];
        if (IsReliable(channel) && ch.PendingOut.Count >= MaxPendingOutboundPerChannel)
        {
            return false;
        }
        var seq = ch.NextSendSeq++;
        var ackSeq = ch.ExpectedRecvSeq > 1u ? ch.ExpectedRecvSeq - 1u : 0u;
        var ackBits = BuildAckBitfield(ch, ackSeq);
        var frame = BuildFrame(FrameType.Data, channel, seq, ackSeq, ackBits, state.SessionToken, payload);
        var now = NowMs();
        if (IsReliable(channel))
        {
            ch.PendingOut[seq] = new OutboundPacket(seq, frame, now);
        }
        state.LastSentMs = now;
        return SendRaw(state.EndPoint, frame);
    }

    public void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null)
    {
        if (!_isRunning || payload.Length > MaxDatagramBytes)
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
        if (!_peers.Remove(peer, out var state))
        {
            return;
        }
        _endpointMap.Remove(EndpointKey(state.EndPoint));
        var payload = BuildDisconnectPayload(reason, detail ?? string.Empty);
        SendRaw(state.EndPoint, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, state.SessionToken, payload));
    }

    public int GetRoundTripTimeMs(PeerId peer)
    {
        if (_peers.TryGetValue(peer, out var state))
        {
            return (int)Math.Round(state.SmoothedRttMs);
        }
        return 0;
    }

    public bool SendDiscoveryProbe(ushort targetPort, string targetAddress = "255.255.255.255")
    {
        if (_socket is null || targetPort == 0)
        {
            return false;
        }
        var resolvedAddress = string.IsNullOrWhiteSpace(targetAddress)
            ? IPAddress.Broadcast
            : (IPAddress.TryParse(targetAddress.Trim(), out var parsed) ? parsed : null);
        if (resolvedAddress is null)
        {
            return false;
        }
        var frame = BuildFrame(FrameType.DiscoveryProbe, DeliveryChannel.Control, 0u, 0u, 0u, _localSessionToken, ReadOnlySpan<byte>.Empty);
        if (!SendRaw(new IPEndPoint(resolvedAddress, targetPort), frame))
        {
            return false;
        }
        _discoveryActiveUntilMs = _clock.ElapsedMilliseconds + 5000L;
        return true;
    }

    public IReadOnlyList<LanServerBeacon> DrainDiscoveredBeacons()
    {
        var now = _clock.ElapsedMilliseconds;
        PruneExpiredBeacons(now);
        if (_discoveredBeaconMap.Count == 0 && _discoveredBeacons.Count == 0)
        {
            return Array.Empty<LanServerBeacon>();
        }
        var copy = new List<LanServerBeacon>(_discoveredBeaconMap.Count);
        foreach (var entry in _discoveredBeaconMap.Values)
        {
            copy.Add(entry.Beacon);
        }
        _discoveredBeaconMap.Clear();
        _discoveredBeacons.Clear();
        return copy;
    }

    private void PruneExpiredBeacons(long now)
    {
        if (_discoveredBeaconMap.Count == 0)
        {
            return;
        }
        List<string>? expired = null;
        foreach (var pair in _discoveredBeaconMap)
        {
            if (pair.Value.ExpiresAtMs <= now)
            {
                expired ??= new List<string>();
                expired.Add(pair.Key);
            }
        }
        if (expired is not null)
        {
            for (var i = 0; i < expired.Count; i++)
            {
                _discoveredBeaconMap.Remove(expired[i]);
            }
        }
    }

    public static IReadOnlyList<LanServerBeacon> ProbeLanServers(ushort targetPort, int timeoutMs = 300, string? targetAddress = null)
    {
        var results = new List<LanServerBeacon>();
        if (targetPort == 0)
        {
            return results;
        }
        IPAddress address;
        if (string.IsNullOrWhiteSpace(targetAddress))
        {
            address = IPAddress.Broadcast;
        }
        else if (!IPAddress.TryParse(targetAddress.Trim(), out var parsed))
        {
            return results;
        }
        else
        {
            address = parsed;
        }

        using var socket = CreateUdpSocket(null);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            var probe = BuildFrame(FrameType.DiscoveryProbe, DeliveryChannel.Control, 0u, 0u, 0u, CreateSessionToken(), ReadOnlySpan<byte>.Empty);
            socket.SendTo(probe, new IPEndPoint(address, targetPort));

            var buffer = new byte[MaxDatagramBytes + HeaderSize];
            var watch = Stopwatch.StartNew();
            var limitMs = Math.Clamp(timeoutMs, 20, 5000);
            while (watch.ElapsedMilliseconds < limitMs && results.Count < MaxDiscoveredBeacons)
            {
                var remainingMicros = (int)Math.Max(1000, (limitMs - watch.ElapsedMilliseconds) * 1000);
                if (!socket.Poll(Math.Min(remainingMicros, 25000), SelectMode.SelectRead))
                {
                    continue;
                }
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                var read = socket.ReceiveFrom(buffer, ref remote);
                if (read >= HeaderSize &&
                    read <= MaxDatagramBytes + HeaderSize &&
                    buffer[0] == Magic0 &&
                    buffer[1] == Magic1 &&
                    (FrameType)buffer[2] == FrameType.DiscoveryReply &&
                    remote is IPEndPoint ipEndPoint &&
                    TryParseBeacon(buffer.AsSpan(HeaderSize, read - HeaderSize), ipEndPoint, out var beacon))
                {
                    results.Add(beacon!);
                }
            }
        }
        catch (SocketException ex)
        {
            Trace.WriteLine($"[UdpNetTransport] ProbeLanServers failed: {ex.SocketErrorCode}");
        }
        return results;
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

    private void DrainIncomingDatagrams(Socket socket, INetEventSink sink, long now)
    {
        var totalBytesRead = 0;
        const int maxBytesPerPoll = MaxDatagramBytes * 64;
        for (var packetIndex = 0; packetIndex < 256 && totalBytesRead < maxBytesPerPoll; packetIndex++)
        {
            if (!socket.Poll(0, SelectMode.SelectRead))
            {
                break;
            }
            EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
            int received;
            try
            {
                received = socket.ReceiveFrom(_receiveBuffer, ref remoteEp);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.WouldBlock or SocketError.TimedOut)
            {
                break;
            }
            catch (SocketException ex)
            {
                RecordSocketError(ex);
                break;
            }
            catch (ObjectDisposedException ex)
            {
                RecordSocketError(ex);
                break;
            }

            totalBytesRead += Math.Max(0, received);
            if (received < HeaderSize || received > MaxDatagramBytes + HeaderSize || remoteEp is not IPEndPoint senderEp)
            {
                continue;
            }
            if (_receiveBuffer[0] != Magic0 || _receiveBuffer[1] != Magic1)
            {
                continue;
            }

            var frameType = (FrameType)_receiveBuffer[2];
            var channelRaw = _receiveBuffer[3];
            if (channelRaw > 3)
            {
                continue;
            }
            var channel = (DeliveryChannel)channelRaw;
            var sequence = BinaryPrimitives.ReadUInt32LittleEndian(_receiveBuffer.AsSpan(4, 4));
            var ackSeq = BinaryPrimitives.ReadUInt32LittleEndian(_receiveBuffer.AsSpan(8, 4));
            var ackBits = BinaryPrimitives.ReadUInt32LittleEndian(_receiveBuffer.AsSpan(12, 4));
            var sessionToken = BinaryPrimitives.ReadUInt32LittleEndian(_receiveBuffer.AsSpan(16, 4));
            var payloadSpan = _receiveBuffer.AsSpan(HeaderSize, received - HeaderSize);

            HandleDatagram(senderEp, frameType, channel, sequence, ackSeq, ackBits, sessionToken, payloadSpan, sink, now);
        }
    }

    private void HandleDatagram(
        IPEndPoint senderEp,
        FrameType frameType,
        DeliveryChannel channel,
        uint sequence,
        uint ackSeq,
        uint ackBits,
        uint sessionToken,
        ReadOnlySpan<byte> payload,
        INetEventSink sink,
        long now)
    {
        var epKey = EndpointKey(senderEp);

        if (frameType == FrameType.DiscoveryProbe)
        {
            if (_isServer && _listenConfig.EnableLanDiscovery)
            {
                var replyPayload = BuildBeaconPayload(_listenConfig.ServerName, LocalPort, _peers.Count, _listenConfig.MaxPeers, NetProtocol.ProtocolVersion, DiscoveryPluginsHash);
                SendRaw(senderEp, BuildFrame(FrameType.DiscoveryReply, DeliveryChannel.Control, 0u, 0u, 0u, _localSessionToken, replyPayload));
            }
            return;
        }

        if (frameType == FrameType.DiscoveryReply)
        {
            if (now <= _discoveryActiveUntilMs && TryParseBeacon(payload, senderEp, out var beacon))
            {
                PruneExpiredBeacons(now);
                var beaconKey = $"{beacon!.HostAddress}:{beacon.Port}";
                if (_discoveredBeaconMap.ContainsKey(beaconKey) || _discoveredBeaconMap.Count < MaxDiscoveredBeacons)
                {
                    _discoveredBeaconMap[beaconKey] = (beacon, now + 10000L);
                }
            }
            return;
        }

        if (frameType == FrameType.ConnectReq)
        {
            if (!_isServer)
            {
                return;
            }
            if (_endpointMap.TryGetValue(epKey, out var existingPeerId) && _peers.TryGetValue(existingPeerId, out var existing))
            {
                existing.LastReceivedMs = now;
                var reAckPayload = Encoding.UTF8.GetBytes(_listenConfig.ServerName);
                SendRaw(senderEp, BuildFrame(FrameType.ConnectAck, DeliveryChannel.Control, 0u, 0u, 0u, existing.SessionToken, reAckPayload));
                return;
            }
            if (_peers.Count >= Math.Clamp(_listenConfig.MaxPeers, 1, AbsoluteMaxPeers))
            {
                var fullPayload = BuildDisconnectPayload(DisconnectReason.ServerFull, "Server is full.");
                SendRaw(senderEp, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, sessionToken, fullPayload));
                return;
            }

            if (RequireChallengeAuth || IdentityProvider is not null)
            {
                if (IdentityProvider is null)
                {
                    var authErr = BuildDisconnectPayload(DisconnectReason.AuthFailed, "Server identity provider is not configured.");
                    SendRaw(senderEp, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, sessionToken, authErr));
                    return;
                }
                if (!_pendingAuth.TryGetValue(epKey, out var pending))
                {
                    if (_pendingAuth.Count >= MaxPendingAuthChallenges)
                    {
                        return;
                    }
                    var challenge = CrossPlayIdentityProvider.IssueChallenge(_listenConfig.ServerName);
                    pending = new PendingAuthEntry(challenge, sessionToken, now);
                    _pendingAuth[epKey] = pending;
                }
                var challengePayload = BuildChallengePayload(pending.Challenge);
                SendRaw(senderEp, BuildFrame(FrameType.AuthChallenge, DeliveryChannel.Control, 0u, 0u, 0u, pending.SessionToken, challengePayload));
                return;
            }

            var trustedAccountId = AllowTrustedLanAccountClaims && payload.Length > 0 && payload.Length <= 128
                ? Encoding.UTF8.GetString(payload)
                : $"udp:{epKey}";
            AdmitServerPeer(senderEp, epKey, sessionToken, trustedAccountId, isAuthenticated: false, sink, now);
            return;
        }

        if (frameType == FrameType.AuthChallenge)
        {
            if (_isServer || sessionToken != _localSessionToken || _connectingTarget is null)
            {
                return;
            }
            if (LocalIdentitySecret is null || !TryParseChallengePayload(payload, out var challenge))
            {
                return;
            }
            var token = CrossPlayIdentityProvider.SignChallenge(LocalIdentitySecret, challenge);
            SendRaw(senderEp, BuildFrame(FrameType.AuthResponse, DeliveryChannel.Control, 0u, 0u, 0u, _localSessionToken, token.ToBytes()));
            return;
        }

        if (frameType == FrameType.AuthResponse)
        {
            if (!_isServer || IdentityProvider is null)
            {
                return;
            }
            if (!_pendingAuth.TryGetValue(epKey, out var pending) || pending.SessionToken != sessionToken)
            {
                var authFail = BuildDisconnectPayload(DisconnectReason.AuthFailed, "Missing or invalid authentication challenge.");
                SendRaw(senderEp, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, sessionToken, authFail));
                return;
            }
            var verified = IdentityProvider.VerifyRegisteredToken(payload, pending.Challenge);
            _pendingAuth.Remove(epKey);
            if (!verified.IsValid)
            {
                var authFail = BuildDisconnectPayload(DisconnectReason.AuthFailed, verified.Detail);
                SendRaw(senderEp, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, sessionToken, authFail));
                return;
            }
            AdmitServerPeer(senderEp, epKey, sessionToken, verified.AccountId.Format(), isAuthenticated: true, sink, now);
            return;
        }

        if (frameType == FrameType.ConnectAck)
        {
            if (_isServer || sessionToken != _localSessionToken)
            {
                return;
            }
            _connectingTarget = null;
            if (!_endpointMap.ContainsKey(epKey))
            {
                var serverPeerId = PeerId.LoopbackHost;
                var serverName = payload.Length > 0 && payload.Length <= 128 ? Encoding.UTF8.GetString(payload) : epKey;
                var serverPeer = new UdpPeerState(serverPeerId, senderEp, _localSessionToken, serverName, LocalIdentitySecret is not null, now);
                _peers[serverPeerId] = serverPeer;
                _endpointMap[epKey] = serverPeerId;
                sink.OnPeerConnected(serverPeerId, serverName);
            }
            return;
        }

        if (frameType == FrameType.Heartbeat)
        {
            if (_endpointMap.TryGetValue(epKey, out var hbPeerId) && _peers.TryGetValue(hbPeerId, out var hbPeer) && hbPeer.SessionToken == sessionToken)
            {
                hbPeer.LastReceivedMs = now;
            }
            return;
        }

        if (frameType == FrameType.Disconnect)
        {
            if (_endpointMap.TryGetValue(epKey, out var discPeerId) && _peers.TryGetValue(discPeerId, out var discPeer) && discPeer.SessionToken == sessionToken)
            {
                _endpointMap.Remove(epKey);
                _peers.Remove(discPeerId);
                ParseDisconnectPayload(payload, out var reason, out var detail);
                sink.OnPeerDisconnected(discPeerId, reason, detail);
            }
            else if (_connectingTarget is not null && EndpointKey(_connectingTarget) == epKey && sessionToken == _localSessionToken)
            {
                _connectingTarget = null;
                ParseDisconnectPayload(payload, out var reason, out var detail);
                sink.OnPeerDisconnected(PeerId.LoopbackHost, reason, detail);
            }
            return;
        }

        if (frameType == FrameType.Ack)
        {
            if (_endpointMap.TryGetValue(epKey, out var ackPeerId) && _peers.TryGetValue(ackPeerId, out var ackPeer) && ackPeer.SessionToken == sessionToken)
            {
                ackPeer.LastReceivedMs = now;
                ProcessAcks(ackPeer, channel, ackSeq, ackBits, now);
            }
            return;
        }

        if (frameType == FrameType.Data)
        {
            if (!_endpointMap.TryGetValue(epKey, out var dataPeerId) || !_peers.TryGetValue(dataPeerId, out var dataPeer) || dataPeer.SessionToken != sessionToken)
            {
                return;
            }
            dataPeer.LastReceivedMs = now;
            ProcessAcks(dataPeer, channel, ackSeq, ackBits, now);

            var ch = dataPeer.Channels[(int)channel];
            if (IsReliable(channel))
            {
                if (sequence == ch.ExpectedRecvSeq)
                {
                    ch.ExpectedRecvSeq++;
                    sink.OnDataReceived(dataPeerId, payload, channel);
                    while (ch.ReorderBuffer.Remove(ch.ExpectedRecvSeq, out var queued))
                    {
                        ch.ExpectedRecvSeq++;
                        sink.OnDataReceived(dataPeerId, queued, channel);
                    }
                }
                else if (sequence > ch.ExpectedRecvSeq && ch.ReorderBuffer.Count < MaxPendingOutboundPerChannel)
                {
                    ch.ReorderBuffer.TryAdd(sequence, payload.ToArray());
                }

                var newAckSeq = ch.ExpectedRecvSeq > 1u ? ch.ExpectedRecvSeq - 1u : 0u;
                var newAckBits = BuildAckBitfield(ch, newAckSeq);
                SendRaw(dataPeer.EndPoint, BuildFrame(FrameType.Ack, channel, 0u, newAckSeq, newAckBits, dataPeer.SessionToken, ReadOnlySpan<byte>.Empty));
                dataPeer.LastSentMs = now;
            }
            else
            {
                if ((int)(sequence - ch.LastUnreliableRecvSeq) > 0)
                {
                    ch.LastUnreliableRecvSeq = sequence;
                    sink.OnDataReceived(dataPeerId, payload, channel);
                }
            }
        }
    }

    private void AdmitServerPeer(
        IPEndPoint senderEp,
        string epKey,
        uint sessionToken,
        string accountId,
        bool isAuthenticated,
        INetEventSink sink,
        long now)
    {
        if (_peers.Count >= Math.Clamp(_listenConfig.MaxPeers, 1, AbsoluteMaxPeers))
        {
            var fullPayload = BuildDisconnectPayload(DisconnectReason.ServerFull, "Server is full.");
            SendRaw(senderEp, BuildFrame(FrameType.Disconnect, DeliveryChannel.Control, 0u, 0u, 0u, sessionToken, fullPayload));
            return;
        }
        var peerId = new PeerId(_nextPeerIdValue++);
        var peerState = new UdpPeerState(peerId, senderEp, sessionToken, accountId, isAuthenticated, now);
        _peers[peerId] = peerState;
        _endpointMap[epKey] = peerId;
        sink.OnPeerConnected(peerId, accountId);

        var ackPayload = Encoding.UTF8.GetBytes(_listenConfig.ServerName);
        SendRaw(senderEp, BuildFrame(FrameType.ConnectAck, DeliveryChannel.Control, 0u, 0u, 0u, sessionToken, ackPayload));
    }

    private void PruneExpiredAuthChallenges(long now)
    {
        if (_pendingAuth.Count == 0)
        {
            return;
        }
        List<string>? expired = null;
        foreach (var pair in _pendingAuth)
        {
            if (now - pair.Value.IssuedMonotonicMs > 15000)
            {
                expired ??= new List<string>();
                expired.Add(pair.Key);
            }
        }
        if (expired is not null)
        {
            for (var i = 0; i < expired.Count; i++)
            {
                _pendingAuth.Remove(expired[i]);
            }
        }
    }

    private void MaintainPeers(INetEventSink sink, long now)
    {
        List<PeerId>? timedOut = null;
        var hbInterval = Math.Max(200, HeartbeatIntervalMs);
        var hbTimeout = Math.Max(hbInterval * 2, HeartbeatTimeoutMs);

        foreach (var pair in _peers)
        {
            var peer = pair.Value;
            if (now - peer.LastReceivedMs >= hbTimeout)
            {
                timedOut ??= new List<PeerId>();
                timedOut.Add(pair.Key);
                continue;
            }

            var retransmitMs = (long)Math.Clamp(peer.SmoothedRttMs > 0.0 ? peer.SmoothedRttMs * 2.0 : BaseRetransmitMs, Math.Max(30, BaseRetransmitMs), 1000.0);
            var failedRetransmit = false;

            for (var c = 0; c < peer.Channels.Length && !failedRetransmit; c++)
            {
                if (!IsReliable((DeliveryChannel)c))
                {
                    continue;
                }
                var ch = peer.Channels[c];
                foreach (var pending in ch.PendingOut.Values)
                {
                    if (now - pending.LastSendMs >= retransmitMs)
                    {
                        if (pending.Retries >= MaxRetransmits)
                        {
                            failedRetransmit = true;
                            break;
                        }
                        pending.Retries++;
                        pending.LastSendMs = now;
                        peer.LastSentMs = now;
                        SendRaw(peer.EndPoint, pending.FrameBytes);
                    }
                }
            }

            if (failedRetransmit)
            {
                timedOut ??= new List<PeerId>();
                timedOut.Add(pair.Key);
                continue;
            }

            if (now - peer.LastSentMs >= hbInterval)
            {
                peer.LastSentMs = now;
                SendRaw(peer.EndPoint, BuildFrame(FrameType.Heartbeat, DeliveryChannel.Control, 0u, 0u, 0u, peer.SessionToken, ReadOnlySpan<byte>.Empty));
            }
        }

        if (timedOut is not null)
        {
            for (var i = 0; i < timedOut.Count; i++)
            {
                var id = timedOut[i];
                if (_peers.Remove(id, out var peer))
                {
                    _endpointMap.Remove(EndpointKey(peer.EndPoint));
                    sink.OnPeerDisconnected(id, DisconnectReason.Timeout, "Peer heartbeat timed out.");
                }
            }
        }
    }

    private static void ProcessAcks(UdpPeerState peer, DeliveryChannel channel, uint ackSeq, uint ackBits, long now)
    {
        if (!IsReliable(channel) || (ackSeq == 0u && ackBits == 0u))
        {
            return;
        }
        var ch = peer.Channels[(int)channel];
        if (ch.PendingOut.Count == 0)
        {
            return;
        }
        List<uint>? toRemove = null;
        foreach (var seq in ch.PendingOut.Keys)
        {
            var isAcked = seq <= ackSeq;
            if (!isAcked && seq > ackSeq)
            {
                var bitOffset = seq - ackSeq - 1u;
                if (bitOffset < 32u && (ackBits & (1u << (int)bitOffset)) != 0u)
                {
                    isAcked = true;
                }
            }
            if (isAcked)
            {
                toRemove ??= new List<uint>();
                toRemove.Add(seq);
            }
        }
        if (toRemove is not null)
        {
            for (var i = 0; i < toRemove.Count; i++)
            {
                if (ch.PendingOut.Remove(toRemove[i], out var packet))
                {
                    var rtt = Math.Max(0.5, now - packet.InitialSendMs);
                    peer.SmoothedRttMs = peer.SmoothedRttMs <= 0.0 ? rtt : (peer.SmoothedRttMs * 0.8) + (rtt * 0.2);
                }
            }
        }
    }

    private static uint BuildAckBitfield(ChannelState ch, uint ackSeq)
    {
        uint bits = 0u;
        foreach (var seq in ch.ReorderBuffer.Keys)
        {
            if (seq > ackSeq)
            {
                var offset = seq - ackSeq - 1u;
                if (offset < 32u)
                {
                    bits |= 1u << (int)offset;
                }
            }
        }
        return bits;
    }

    private static byte[] BuildFrame(
        FrameType type,
        DeliveryChannel channel,
        uint sequence,
        uint ackSeq,
        uint ackBits,
        uint sessionToken,
        ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[HeaderSize + payload.Length];
        buffer[0] = Magic0;
        buffer[1] = Magic1;
        buffer[2] = (byte)type;
        buffer[3] = (byte)channel;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), ackSeq);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), ackBits);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), sessionToken);
        if (payload.Length > 0)
        {
            payload.CopyTo(buffer.AsSpan(HeaderSize));
        }
        return buffer;
    }

    private static byte[] BuildChallengePayload(CrossPlayChallenge challenge)
    {
        var writer = new PacketWriter(96);
        writer.WriteUInt64(challenge.Nonce);
        writer.WriteInt64(challenge.IssuedUtcTicks);
        writer.WriteString(challenge.ServerId);
        return writer.ToArray();
    }

    private static bool TryParseChallengePayload(ReadOnlySpan<byte> payload, out CrossPlayChallenge challenge)
    {
        var reader = new PacketReader(payload);
        if (reader.TryReadUInt64(out var nonce) &&
            reader.TryReadInt64(out var ticks) &&
            reader.TryReadString(out var serverId, 128))
        {
            challenge = new CrossPlayChallenge(nonce, ticks, serverId);
            return true;
        }
        challenge = default;
        return false;
    }

    private static byte[] BuildDisconnectPayload(DisconnectReason reason, string detail)
    {
        var writer = new PacketWriter(64);
        writer.WriteByte((byte)reason);
        writer.WriteString(detail);
        return writer.ToArray();
    }

    private static void ParseDisconnectPayload(ReadOnlySpan<byte> payload, out DisconnectReason reason, out string detail)
    {
        var reader = new PacketReader(payload);
        if (reader.TryReadByte(out var raw) && Enum.IsDefined((DisconnectReason)raw) && reader.TryReadString(out var text, 512))
        {
            reason = (DisconnectReason)raw;
            detail = text;
            return;
        }
        reason = DisconnectReason.Graceful;
        detail = string.Empty;
    }

    private static byte[] BuildBeaconPayload(string serverName, ushort port, int currentPlayers, int maxPlayers, ushort protocolVersion, string pluginsHash)
    {
        var writer = new PacketWriter(128);
        writer.WriteString(serverName);
        writer.WriteUInt16(port);
        writer.WriteVarInt32(currentPlayers);
        writer.WriteVarInt32(maxPlayers);
        writer.WriteUInt16(protocolVersion);
        writer.WriteString(pluginsHash);
        return writer.ToArray();
    }

    private static bool TryParseBeacon(ReadOnlySpan<byte> payload, IPEndPoint sender, out LanServerBeacon? beacon)
    {
        beacon = null;
        var reader = new PacketReader(payload);
        if (!reader.TryReadString(out var serverName, 128) ||
            !reader.TryReadUInt16(out var port) ||
            !reader.TryReadVarInt32(out var current) ||
            !reader.TryReadVarInt32(out var max) ||
            !reader.TryReadUInt16(out var protocol) ||
            !reader.TryReadString(out var pluginsHash, 128))
        {
            return false;
        }
        beacon = new LanServerBeacon(serverName, sender.Address.ToString(), port, current, max, protocol, pluginsHash);
        return true;
    }

    private bool SendRaw(IPEndPoint destination, byte[] frame)
    {
        var socket = _socket;
        if (socket is null)
        {
            return false;
        }
        try
        {
            socket.SendTo(frame, destination);
            return true;
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
            return false;
        }
        catch (ObjectDisposedException ex)
        {
            RecordSocketError(ex);
            return false;
        }
    }

    private void RecordSocketError(Exception ex)
    {
        SocketErrorCount++;
        LastErrorMessage = ex.Message;
        if (ex is SocketException sockEx)
        {
            LastSocketErrorCode = sockEx.ErrorCode;
        }
    }

    private static Socket CreateUdpSocket(Action<Exception>? onIoControlError)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            Blocking = false,
            EnableBroadcast = true,
        };
        if (OperatingSystem.IsWindows())
        {
            try
            {
                socket.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch (SocketException ex)
            {
                if (onIoControlError is not null)
                {
                    onIoControlError(ex);
                }
                else
                {
                    Trace.WriteLine($"[UdpNetTransport] IOControl skipped: {ex.SocketErrorCode}");
                }
            }
            catch (PlatformNotSupportedException ex)
            {
                if (onIoControlError is not null)
                {
                    onIoControlError(ex);
                }
                else
                {
                    Trace.WriteLine($"[UdpNetTransport] IOControl unsupported: {ex.Message}");
                }
            }
        }
        return socket;
    }

    private static string EndpointKey(IPEndPoint endPoint) => $"{endPoint.Address}:{endPoint.Port}";

    private static uint CreateSessionToken() => unchecked((uint)Environment.TickCount64 ^ (uint)Guid.NewGuid().GetHashCode());

    private static bool IsReliable(DeliveryChannel channel) => channel != DeliveryChannel.Snapshots;

    private long NowMs() => _clock.ElapsedMilliseconds;
}
