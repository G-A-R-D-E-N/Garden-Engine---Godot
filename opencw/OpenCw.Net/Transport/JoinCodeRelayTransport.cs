using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;

namespace OpenCommonwealth.Net.Transport;

public enum RelayControlEventKind : byte
{
    PeerJoined = 1,
    PeerLeft = 2,
    HolePunchSucceeded = 3,
}

public sealed record RelayRoomMetadata(
    string JoinCode,
    string HostAccountId,
    string ServerName,
    string PluginsHash,
    string RadicleCommit,
    ushort ProtocolVersion,
    int MaxPeers,
    bool RelayOnly = true,
    string DirectHostHint = "",
    ushort DirectPortHint = 0);

public sealed record RelayJoinResult(
    bool Succeeded,
    string JoinCode,
    RelayRoomMetadata? Room,
    bool UsedDirectPunch,
    DisconnectReason FailureReason,
    string Detail);

public sealed record RelayControlEvent(
    RelayControlEventKind Kind,
    uint RemoteEndpointId,
    string AccountId,
    DisconnectReason Reason,
    string Detail);

public readonly record struct RelayPacket(
    uint SenderEndpointId,
    byte[] Payload,
    DeliveryChannel Channel);

public interface IRendezvousRelayClient
{
    bool IsConnected { get; }

    uint AllocateEndpointId();

    string CreateRoom(RelayRoomMetadata metadata, uint hostEndpointId, string? preferredCode = null);

    bool CloseRoom(string joinCode, uint hostEndpointId);

    RelayJoinResult JoinRoom(
        string joinCode,
        uint clientEndpointId,
        string clientAccountId,
        string? localPluginsHash = null,
        ushort localProtocolVersion = 0,
        bool clientRelayOnly = true);

    bool LeaveRoom(string joinCode, uint endpointId, DisconnectReason reason, string detail, bool notifyRemovedPeer = false);

    bool TryHolePunch(string joinCode, uint fromEndpointId, uint toEndpointId);

    bool SendRelayed(string joinCode, uint fromEndpointId, uint toEndpointId, ReadOnlySpan<byte> payload, DeliveryChannel channel);

    IReadOnlyList<RelayControlEvent> DrainControlEvents(uint endpointId);

    IReadOnlyList<RelayPacket> DrainPackets(uint endpointId);

    int GetEstimatedRttMs(uint fromEndpointId, uint toEndpointId);
}

public sealed class FakeRelayRendezvous : IRendezvousRelayClient
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private sealed class RoomState
    {
        public RoomState(RelayRoomMetadata metadata, uint hostEndpointId)
        {
            Metadata = metadata;
            HostEndpointId = hostEndpointId;
        }

        public RelayRoomMetadata Metadata { get; }

        public uint HostEndpointId { get; }

        public Dictionary<uint, string> Members { get; } = new();

        public HashSet<(uint A, uint B)> DirectLinks { get; } = new();
    }

    private sealed class EndpointQueues
    {
        public List<RelayControlEvent> Control { get; } = new();

        public List<RelayPacket> Packets { get; } = new();
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, RoomState> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, EndpointQueues> _queues = new();
    private readonly Random _rng;
    private uint _nextEndpointId = 100u;

    public FakeRelayRendezvous(int seed = 4242)
    {
        _rng = new Random(seed);
    }

    public bool IsConnected { get; set; } = true;

    public bool AllowHolePunch { get; set; }

    public int SimulatedRelayRttMs { get; set; } = 48;

    public int SimulatedDirectRttMs { get; set; } = 18;

    public long TotalRelayedPackets { get; private set; }

    public long TotalDirectPunchedPackets { get; private set; }

    public uint AllocateEndpointId()
    {
        lock (_gate)
        {
            var id = _nextEndpointId++;
            _queues[id] = new EndpointQueues();
            return id;
        }
    }

    public string CreateRoom(RelayRoomMetadata metadata, uint hostEndpointId, string? preferredCode = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        lock (_gate)
        {
            EnsureQueueLocked(hostEndpointId);
            var formatted = !string.IsNullOrWhiteSpace(preferredCode)
                ? JoinCodeRelayTransport.NormalizeJoinCode(preferredCode)
                : GenerateUniqueCodeLocked();
            var finalMeta = metadata.RelayOnly
                ? metadata with
                {
                    JoinCode = formatted,
                    RelayOnly = true,
                    DirectHostHint = string.Empty,
                    DirectPortHint = 0,
                }
                : metadata with { JoinCode = formatted };
            var room = new RoomState(finalMeta, hostEndpointId);
            room.Members[hostEndpointId] = metadata.HostAccountId;
            _rooms[formatted] = room;
            return formatted;
        }
    }

    public bool CloseRoom(string joinCode, uint hostEndpointId)
    {
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        lock (_gate)
        {
            if (!_rooms.TryGetValue(normalized, out var room) || room.HostEndpointId != hostEndpointId)
            {
                return false;
            }
            foreach (var member in room.Members)
            {
                if (member.Key == hostEndpointId)
                {
                    continue;
                }
                EnsureQueueLocked(member.Key).Control.Add(new RelayControlEvent(
                    RelayControlEventKind.PeerLeft,
                    hostEndpointId,
                    room.Metadata.HostAccountId,
                    DisconnectReason.HostShutdown,
                    "Host closed relay room."));
            }
            _rooms.Remove(normalized);
            return true;
        }
    }

    public RelayJoinResult JoinRoom(
        string joinCode,
        uint clientEndpointId,
        string clientAccountId,
        string? localPluginsHash = null,
        ushort localProtocolVersion = 0,
        bool clientRelayOnly = true)
    {
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        if (!JoinCodeRelayTransport.IsValidJoinCode(normalized))
        {
            return new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Invalid join code format.");
        }

        lock (_gate)
        {
            if (!IsConnected)
            {
                return new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Rendezvous service is unavailable.");
            }
            if (!_rooms.TryGetValue(normalized, out var room))
            {
                return new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Join code room not found.");
            }
            if (localProtocolVersion != 0 && room.Metadata.ProtocolVersion != 0 && localProtocolVersion != room.Metadata.ProtocolVersion)
            {
                return new RelayJoinResult(false, normalized, SanitizeMetadata(room.Metadata, clientRelayOnly), false, DisconnectReason.ProtocolMismatch, "Protocol version mismatch.");
            }
            if (!string.IsNullOrEmpty(localPluginsHash) &&
                !string.IsNullOrEmpty(room.Metadata.PluginsHash) &&
                !string.Equals(localPluginsHash, room.Metadata.PluginsHash, StringComparison.OrdinalIgnoreCase))
            {
                return new RelayJoinResult(false, normalized, SanitizeMetadata(room.Metadata, clientRelayOnly), false, DisconnectReason.ModMismatch, "Plugin manifest hash mismatch.");
            }
            var nonHostCount = room.Members.Count - (room.Members.ContainsKey(room.HostEndpointId) ? 1 : 0);
            if (!room.Members.ContainsKey(clientEndpointId) && nonHostCount >= Math.Max(1, room.Metadata.MaxPeers))
            {
                return new RelayJoinResult(false, normalized, SanitizeMetadata(room.Metadata, clientRelayOnly), false, DisconnectReason.ServerFull, "Relay room is full.");
            }

            EnsureQueueLocked(clientEndpointId);
            EnsureQueueLocked(room.HostEndpointId);
            room.Members[clientEndpointId] = clientAccountId ?? string.Empty;

            var effectiveRelayOnly = room.Metadata.RelayOnly || clientRelayOnly;
            var punched = false;
            if (!effectiveRelayOnly && AllowHolePunch)
            {
                punched = true;
                room.DirectLinks.Add(OrderPair(clientEndpointId, room.HostEndpointId));
            }

            _queues[room.HostEndpointId].Control.Add(new RelayControlEvent(
                RelayControlEventKind.PeerJoined,
                clientEndpointId,
                clientAccountId ?? string.Empty,
                DisconnectReason.Graceful,
                string.Empty));
            _queues[clientEndpointId].Control.Add(new RelayControlEvent(
                RelayControlEventKind.PeerJoined,
                room.HostEndpointId,
                room.Metadata.HostAccountId,
                DisconnectReason.Graceful,
                string.Empty));

            if (punched)
            {
                _queues[room.HostEndpointId].Control.Add(new RelayControlEvent(
                    RelayControlEventKind.HolePunchSucceeded,
                    clientEndpointId,
                    clientAccountId ?? string.Empty,
                    DisconnectReason.Graceful,
                    "Direct NAT hole-punch established."));
                _queues[clientEndpointId].Control.Add(new RelayControlEvent(
                    RelayControlEventKind.HolePunchSucceeded,
                    room.HostEndpointId,
                    room.Metadata.HostAccountId,
                    DisconnectReason.Graceful,
                    "Direct NAT hole-punch established."));
            }

            return new RelayJoinResult(
                true,
                normalized,
                SanitizeMetadata(room.Metadata, effectiveRelayOnly),
                punched,
                DisconnectReason.Graceful,
                effectiveRelayOnly ? "Joined relay-only room." : "Joined relay room.");
        }
    }

    public bool LeaveRoom(string joinCode, uint endpointId, DisconnectReason reason, string detail, bool notifyRemovedPeer = false)
    {
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        lock (_gate)
        {
            if (!_rooms.TryGetValue(normalized, out var room))
            {
                return false;
            }
            if (endpointId == room.HostEndpointId)
            {
                return CloseRoom(normalized, endpointId);
            }
            if (!room.Members.Remove(endpointId, out var accountId))
            {
                return false;
            }
            room.DirectLinks.Remove(OrderPair(endpointId, room.HostEndpointId));
            if (notifyRemovedPeer)
            {
                EnsureQueueLocked(endpointId).Control.Add(new RelayControlEvent(
                    RelayControlEventKind.PeerLeft,
                    room.HostEndpointId,
                    room.Metadata.HostAccountId,
                    reason,
                    detail ?? string.Empty));
            }
            else
            {
                EnsureQueueLocked(room.HostEndpointId).Control.Add(new RelayControlEvent(
                    RelayControlEventKind.PeerLeft,
                    endpointId,
                    accountId,
                    reason,
                    detail ?? string.Empty));
            }
            return true;
        }
    }

    public bool TryHolePunch(string joinCode, uint fromEndpointId, uint toEndpointId)
    {
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        lock (_gate)
        {
            if (!AllowHolePunch || !_rooms.TryGetValue(normalized, out var room))
            {
                return false;
            }
            if (room.Metadata.RelayOnly)
            {
                return false;
            }
            if (!room.Members.ContainsKey(fromEndpointId) || !room.Members.ContainsKey(toEndpointId))
            {
                return false;
            }
            room.DirectLinks.Add(OrderPair(fromEndpointId, toEndpointId));
            return true;
        }
    }

    public bool SendRelayed(string joinCode, uint fromEndpointId, uint toEndpointId, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        lock (_gate)
        {
            if (!IsConnected || !_rooms.TryGetValue(normalized, out var room))
            {
                return false;
            }
            if (!room.Members.ContainsKey(fromEndpointId) || !room.Members.ContainsKey(toEndpointId))
            {
                return false;
            }
            if (!room.Metadata.RelayOnly && room.DirectLinks.Contains(OrderPair(fromEndpointId, toEndpointId)))
            {
                TotalDirectPunchedPackets++;
            }
            else
            {
                TotalRelayedPackets++;
            }
            EnsureQueueLocked(toEndpointId).Packets.Add(new RelayPacket(fromEndpointId, payload.ToArray(), channel));
            return true;
        }
    }

    public IReadOnlyList<RelayControlEvent> DrainControlEvents(uint endpointId)
    {
        lock (_gate)
        {
            if (!_queues.TryGetValue(endpointId, out var queue) || queue.Control.Count == 0)
            {
                return Array.Empty<RelayControlEvent>();
            }
            var copy = queue.Control.ToArray();
            queue.Control.Clear();
            return copy;
        }
    }

    public IReadOnlyList<RelayPacket> DrainPackets(uint endpointId)
    {
        lock (_gate)
        {
            if (!_queues.TryGetValue(endpointId, out var queue) || queue.Packets.Count == 0)
            {
                return Array.Empty<RelayPacket>();
            }
            var copy = queue.Packets.ToArray();
            queue.Packets.Clear();
            return copy;
        }
    }

    public int GetEstimatedRttMs(uint fromEndpointId, uint toEndpointId)
    {
        lock (_gate)
        {
            var pair = OrderPair(fromEndpointId, toEndpointId);
            foreach (var room in _rooms.Values)
            {
                if (!room.Metadata.RelayOnly && room.DirectLinks.Contains(pair))
                {
                    return SimulatedDirectRttMs;
                }
            }
            return SimulatedRelayRttMs;
        }
    }

    public bool TryGetRoomMetadata(string joinCode, out RelayRoomMetadata? metadata)
    {
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        lock (_gate)
        {
            if (_rooms.TryGetValue(normalized, out var room))
            {
                metadata = SanitizeMetadata(room.Metadata, room.Metadata.RelayOnly);
                return true;
            }
            metadata = null;
            return false;
        }
    }

    private static RelayRoomMetadata SanitizeMetadata(RelayRoomMetadata metadata, bool relayOnly)
    {
        if (!relayOnly && !metadata.RelayOnly)
        {
            return metadata;
        }
        return metadata with
        {
            RelayOnly = true,
            DirectHostHint = string.Empty,
            DirectPortHint = 0,
        };
    }

    private EndpointQueues EnsureQueueLocked(uint endpointId)
    {
        if (!_queues.TryGetValue(endpointId, out var queue))
        {
            queue = new EndpointQueues();
            _queues[endpointId] = queue;
        }
        return queue;
    }

    private string GenerateUniqueCodeLocked()
    {
        var chars = new char[9];
        for (var attempt = 0; attempt < 128; attempt++)
        {
            for (var i = 0; i < 4; i++)
            {
                chars[i] = CodeAlphabet[_rng.Next(CodeAlphabet.Length)];
            }
            chars[4] = '-';
            for (var i = 5; i < 9; i++)
            {
                chars[i] = CodeAlphabet[_rng.Next(CodeAlphabet.Length)];
            }
            var candidate = new string(chars);
            if (!_rooms.ContainsKey(candidate))
            {
                return candidate;
            }
        }
        return JoinCodeRelayTransport.GenerateRandomJoinCode();
    }

    private static (uint A, uint B) OrderPair(uint a, uint b) => a <= b ? (a, b) : (b, a);
}

public sealed class JoinCodeRelayTransport : INetTransport
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly IRendezvousRelayClient _rendezvous;
    private readonly Dictionary<PeerId, uint> _peerToEndpoint = new();
    private readonly Dictionary<uint, PeerId> _endpointToPeer = new();
    private uint _localEndpointId;
    private uint _nextPeerIdValue = 2u;
    private bool _isRunning;
    private bool _isServer;
    private bool _disposed;

    public JoinCodeRelayTransport(
        IRendezvousRelayClient rendezvous,
        string localAccountId = "gog:local",
        string pluginsHash = "",
        string radicleCommit = "",
        ushort protocolVersion = NetProtocol.ProtocolVersion,
        bool relayOnly = true)
    {
        ArgumentNullException.ThrowIfNull(rendezvous);
        _rendezvous = rendezvous;
        LocalAccountId = string.IsNullOrWhiteSpace(localAccountId) ? "gog:local" : localAccountId.Trim();
        PluginsHash = pluginsHash ?? string.Empty;
        RadicleCommit = radicleCommit ?? string.Empty;
        ProtocolVersion = protocolVersion;
        RelayOnly = relayOnly;
    }

    public string LocalAccountId { get; set; }

    public string PluginsHash { get; set; }

    public string RadicleCommit { get; set; }

    public ushort ProtocolVersion { get; set; }

    public bool RelayOnly { get; set; } = true;

    public bool ForceRelay
    {
        get => RelayOnly;
        set => RelayOnly = value;
    }

    public string? PreferredJoinCode { get; set; }

    public string ActiveJoinCode { get; private set; } = string.Empty;

    public bool UsedDirectHolePunch { get; private set; }

    public RelayJoinResult? LastJoinResult { get; private set; }

    public bool IsRunning => _isRunning;

    public bool IsServer => _isServer;

    public bool StartServer(NetListenConfig config)
    {
        if (_disposed || !_rendezvous.IsConnected)
        {
            return false;
        }
        Stop();
        _localEndpointId = _rendezvous.AllocateEndpointId();
        var metadata = new RelayRoomMetadata(
            string.Empty,
            LocalAccountId,
            config.ServerName,
            PluginsHash,
            RadicleCommit,
            ProtocolVersion,
            Math.Max(1, config.MaxPeers),
            RelayOnly,
            string.Empty,
            RelayOnly ? (ushort)0 : config.Port);
        ActiveJoinCode = _rendezvous.CreateRoom(metadata, _localEndpointId, PreferredJoinCode);
        _isServer = true;
        _isRunning = !string.IsNullOrEmpty(ActiveJoinCode);
        return _isRunning;
    }

    public bool Connect(NetEndpoint endpoint)
    {
        if (_disposed || endpoint.Kind != NetEndpointKind.RelayJoinCode || !_rendezvous.IsConnected)
        {
            return false;
        }
        var normalized = NormalizeJoinCode(endpoint.JoinCode);
        if (!IsValidJoinCode(normalized))
        {
            LastJoinResult = new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Invalid join code format.");
            return false;
        }
        Stop();
        _localEndpointId = _rendezvous.AllocateEndpointId();
        var result = _rendezvous.JoinRoom(normalized, _localEndpointId, LocalAccountId, PluginsHash, ProtocolVersion, RelayOnly);
        LastJoinResult = result;
        if (!result.Succeeded)
        {
            return false;
        }
        ActiveJoinCode = result.JoinCode;
        UsedDirectHolePunch = !RelayOnly && result.UsedDirectPunch;
        _isServer = false;
        _isRunning = true;
        return true;
    }

    public void Stop()
    {
        if (!_isRunning)
        {
            return;
        }
        if (!string.IsNullOrEmpty(ActiveJoinCode))
        {
            if (_isServer)
            {
                _rendezvous.CloseRoom(ActiveJoinCode, _localEndpointId);
            }
            else
            {
                _rendezvous.LeaveRoom(ActiveJoinCode, _localEndpointId, DisconnectReason.Graceful, "Client left relay room.");
            }
        }
        _peerToEndpoint.Clear();
        _endpointToPeer.Clear();
        ActiveJoinCode = string.Empty;
        UsedDirectHolePunch = false;
        _isRunning = false;
        _isServer = false;
    }

    public void PollEvents(INetEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (!_isRunning)
        {
            return;
        }

        var controlEvents = _rendezvous.DrainControlEvents(_localEndpointId);
        for (var i = 0; i < controlEvents.Count; i++)
        {
            var ev = controlEvents[i];
            if (ev.Kind == RelayControlEventKind.PeerJoined)
            {
                if (!_endpointToPeer.TryGetValue(ev.RemoteEndpointId, out var peerId))
                {
                    peerId = _isServer ? new PeerId(_nextPeerIdValue++) : PeerId.LoopbackHost;
                    _endpointToPeer[ev.RemoteEndpointId] = peerId;
                    _peerToEndpoint[peerId] = ev.RemoteEndpointId;
                    if (!RelayOnly)
                    {
                        UsedDirectHolePunch = _rendezvous.TryHolePunch(ActiveJoinCode, _localEndpointId, ev.RemoteEndpointId) || UsedDirectHolePunch;
                    }
                    // Relay account claims are not cryptographically verified by the relay; do not promote them as verified transport identities.
                    sink.OnPeerConnected(peerId, string.Empty);
                }
            }
            else if (ev.Kind == RelayControlEventKind.HolePunchSucceeded)
            {
                if (!RelayOnly)
                {
                    UsedDirectHolePunch = true;
                }
            }
            else if (ev.Kind == RelayControlEventKind.PeerLeft)
            {
                if (_endpointToPeer.Remove(ev.RemoteEndpointId, out var leftPeer))
                {
                    _peerToEndpoint.Remove(leftPeer);
                    sink.OnPeerDisconnected(leftPeer, ev.Reason, ev.Detail);
                }
            }
        }

        var packets = _rendezvous.DrainPackets(_localEndpointId);
        for (var i = 0; i < packets.Count; i++)
        {
            var packet = packets[i];
            if (_endpointToPeer.TryGetValue(packet.SenderEndpointId, out var senderPeer))
            {
                sink.OnDataReceived(senderPeer, packet.Payload, packet.Channel);
            }
        }
    }

    public bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (!_isRunning || string.IsNullOrEmpty(ActiveJoinCode) || !_peerToEndpoint.TryGetValue(peer, out var remoteEndpointId))
        {
            return false;
        }
        return _rendezvous.SendRelayed(ActiveJoinCode, _localEndpointId, remoteEndpointId, payload, channel);
    }

    public void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null)
    {
        if (!_isRunning)
        {
            return;
        }
        foreach (var pair in _peerToEndpoint)
        {
            if (exclude.HasValue && exclude.Value == pair.Key)
            {
                continue;
            }
            _rendezvous.SendRelayed(ActiveJoinCode, _localEndpointId, pair.Value, payload, channel);
        }
    }

    public void Disconnect(PeerId peer, DisconnectReason reason, string detail = "")
    {
        if (!_peerToEndpoint.Remove(peer, out var remoteEndpointId))
        {
            return;
        }
        _endpointToPeer.Remove(remoteEndpointId);
        if (!string.IsNullOrEmpty(ActiveJoinCode))
        {
            _rendezvous.LeaveRoom(
                ActiveJoinCode,
                _isServer ? remoteEndpointId : _localEndpointId,
                reason,
                detail ?? string.Empty,
                notifyRemovedPeer: _isServer);
        }
    }

    public int GetRoundTripTimeMs(PeerId peer)
    {
        if (_peerToEndpoint.TryGetValue(peer, out var remoteEndpointId))
        {
            return _rendezvous.GetEstimatedRttMs(_localEndpointId, remoteEndpointId);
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

    public static string NormalizeJoinCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }
        var cleaned = new StringBuilder(8);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = char.ToUpperInvariant(raw[i]);
            if (char.IsAsciiLetterOrDigit(c))
            {
                cleaned.Append(c);
            }
        }
        if (cleaned.Length != 8)
        {
            return cleaned.ToString();
        }
        return string.Concat(cleaned.ToString(0, 4), "-", cleaned.ToString(4, 4));
    }

    public static bool IsValidJoinCode(string? code)
    {
        var normalized = NormalizeJoinCode(code);
        if (normalized.Length != 9 || normalized[4] != '-')
        {
            return false;
        }
        for (var i = 0; i < normalized.Length; i++)
        {
            if (i == 4)
            {
                continue;
            }
            if (!char.IsAsciiLetterOrDigit(normalized[i]))
            {
                return false;
            }
        }
        return true;
    }

    public static string GenerateRandomJoinCode()
    {
        Span<byte> randomBytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(randomBytes);
        var chars = new char[9];
        for (var i = 0; i < 4; i++)
        {
            chars[i] = CodeAlphabet[randomBytes[i] % CodeAlphabet.Length];
        }
        chars[4] = '-';
        for (var i = 0; i < 4; i++)
        {
            chars[5 + i] = CodeAlphabet[randomBytes[4 + i] % CodeAlphabet.Length];
        }
        return new string(chars);
    }
}
