using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Transport;

public static class RelayWireProtocol
{
    public const uint Magic = 0x47524C59u;
    public const byte Version = 1;
    public const int MaxDatagramBytes = 4096;
    public const int HeaderBytes = 6;

    public const byte PacketCreateRoom = 1;
    public const byte PacketCreateRoomAck = 2;
    public const byte PacketJoinRoom = 3;
    public const byte PacketJoinRoomAck = 4;
    public const byte PacketLeaveRoom = 5;
    public const byte PacketCloseRoom = 6;
    public const byte PacketData = 7;
    public const byte PacketControlEvent = 8;
    public const byte PacketHeartbeat = 9;

    public static bool TryValidateHeader(ReadOnlySpan<byte> datagram, out byte packetType)
    {
        packetType = 0;
        if (datagram.Length < HeaderBytes || datagram.Length > MaxDatagramBytes)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(0, 4)) != Magic)
        {
            return false;
        }

        if (datagram[4] != Version)
        {
            return false;
        }

        packetType = datagram[5];
        return true;
    }

    public static void WriteHeader(Span<byte> buffer, byte packetType)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(0, 4), Magic);
        buffer[4] = Version;
        buffer[5] = packetType;
    }

    public static void WriteString(List<byte> output, string? value)
    {
        var text = value ?? string.Empty;
        var byteCount = Encoding.UTF8.GetByteCount(text);
        if (byteCount > ushort.MaxValue)
        {
            byteCount = ushort.MaxValue;
        }

        Span<byte> lenBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(lenBuf, (ushort)byteCount);
        output.Add(lenBuf[0]);
        output.Add(lenBuf[1]);
        if (byteCount == 0)
        {
            return;
        }

        var encoded = Encoding.UTF8.GetBytes(text);
        var count = Math.Min(encoded.Length, byteCount);
        for (var i = 0; i < count; i++)
        {
            output.Add(encoded[i]);
        }
    }

    public static bool TryReadString(ReadOnlySpan<byte> data, ref int offset, out string value)
    {
        value = string.Empty;
        if (offset + 2 > data.Length)
        {
            return false;
        }

        var len = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
        offset += 2;
        if (offset + len > data.Length)
        {
            return false;
        }

        value = len == 0 ? string.Empty : Encoding.UTF8.GetString(data.Slice(offset, len));
        offset += len;
        return true;
    }

    public static void WriteUInt32(List<byte> output, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        output.Add(buf[0]);
        output.Add(buf[1]);
        output.Add(buf[2]);
        output.Add(buf[3]);
    }

    public static bool TryReadUInt32(ReadOnlySpan<byte> data, ref int offset, out uint value)
    {
        value = 0u;
        if (offset + 4 > data.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        offset += 4;
        return true;
    }

    public static void WriteUInt16(List<byte> output, ushort value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buf, value);
        output.Add(buf[0]);
        output.Add(buf[1]);
    }

    public static bool TryReadUInt16(ReadOnlySpan<byte> data, ref int offset, out ushort value)
    {
        value = 0;
        if (offset + 2 > data.Length)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
        offset += 2;
        return true;
    }

    public static byte[] BeginPacket(byte packetType, int initialCapacity = 64)
    {
        _ = initialCapacity;
        var header = new byte[HeaderBytes];
        WriteHeader(header, packetType);
        return header;
    }
}

public sealed class UdpRendezvousRelayClient : IRendezvousRelayClient, IDisposable
{
    private const int ReceiveBufferSize = RelayWireProtocol.MaxDatagramBytes;
    private const int DefaultRequestTimeoutMs = 2500;
    private const int PollSleepMs = 5;

    private readonly object _gate = new();
    private readonly IPEndPoint _relayEndPoint;
    private readonly Socket _socket;
    private readonly byte[] _receiveBuffer = new byte[ReceiveBufferSize];
    private readonly Dictionary<uint, Queue<RelayControlEvent>> _controlQueues = new();
    private readonly Dictionary<uint, Queue<RelayPacket>> _packetQueues = new();
    private readonly Dictionary<string, uint> _roomTokens = new(StringComparer.OrdinalIgnoreCase);

    private uint _nextLocalEndpointId = 1u;
    private bool _disposed;
    private string _activeRoomCode = string.Empty;
    private uint _activeRoomToken;
    private uint _activeEndpointId;
    private int _socketErrorCount;
    private SocketError _lastSocketError = SocketError.Success;
    private string _lastErrorMessage = string.Empty;

    public UdpRendezvousRelayClient(string relayHost, ushort relayPort)
    {
        if (string.IsNullOrWhiteSpace(relayHost))
        {
            throw new ArgumentException("Relay host must be specified.", nameof(relayHost));
        }

        if (relayPort == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(relayPort), "Relay port must be greater than zero.");
        }

        if (!IPAddress.TryParse(relayHost.Trim(), out var ip))
        {
            var addresses = Dns.GetHostAddresses(relayHost.Trim());
            if (addresses.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            ip = addresses[0];
        }

        _relayEndPoint = new IPEndPoint(ip, relayPort);
        _socket = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp)
        {
            Blocking = false,
        };
        var bindIp = ip.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        _socket.Bind(new IPEndPoint(bindIp, 0));
        IsConnected = true;
    }

    public bool IsConnected { get; private set; }

    public bool RelayOnly => true;

    public int RequestTimeoutMs { get; set; } = DefaultRequestTimeoutMs;

    public int SocketErrorCount
    {
        get
        {
            lock (_gate)
            {
                return _socketErrorCount;
            }
        }
    }

    public SocketError LastSocketError
    {
        get
        {
            lock (_gate)
            {
                return _lastSocketError;
            }
        }
    }

    public string LastErrorMessage
    {
        get
        {
            lock (_gate)
            {
                return _lastErrorMessage;
            }
        }
    }

    public uint AllocateEndpointId()
    {
        lock (_gate)
        {
            uint id;
            do
            {
                id = (uint)RandomNumberGenerator.GetInt32(1000, int.MaxValue);
            }
            while (_controlQueues.ContainsKey(id) || _packetQueues.ContainsKey(id));
            _nextLocalEndpointId = id + 1u;
            EnsureQueuesLocked(id);
            return id;
        }
    }

    public string CreateRoom(RelayRoomMetadata metadata, uint hostEndpointId, string? preferredCode = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (_disposed || !IsConnected)
        {
            return string.Empty;
        }

        var normalizedPreferred = string.IsNullOrWhiteSpace(preferredCode)
            ? string.Empty
            : JoinCodeRelayTransport.NormalizeJoinCode(preferredCode);

        var frame = new List<byte>(192);
        frame.AddRange(RelayWireProtocol.BeginPacket(RelayWireProtocol.PacketCreateRoom));
        RelayWireProtocol.WriteUInt32(frame, hostEndpointId);
        RelayWireProtocol.WriteString(frame, normalizedPreferred);
        RelayWireProtocol.WriteString(frame, metadata.HostAccountId);
        RelayWireProtocol.WriteString(frame, metadata.ServerName);
        RelayWireProtocol.WriteString(frame, metadata.PluginsHash);
        RelayWireProtocol.WriteString(frame, metadata.RadicleCommit);
        RelayWireProtocol.WriteUInt16(frame, metadata.ProtocolVersion);
        RelayWireProtocol.WriteUInt16(frame, (ushort)Math.Clamp(metadata.MaxPeers, 1, 256));

        if (!SendDatagram(frame.ToArray()))
        {
            return string.Empty;
        }

        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < RequestTimeoutMs)
        {
            if (TryAwaitAck(
                    RelayWireProtocol.PacketCreateRoomAck,
                    out var ackBytes))
            {
                var span = ackBytes.AsSpan();
                var offset = RelayWireProtocol.HeaderBytes;
                if (offset + 1 > span.Length)
                {
                    return string.Empty;
                }

                var ok = span[offset++] != 0;
                if (!ok ||
                    !RelayWireProtocol.TryReadString(span, ref offset, out var joinCode) ||
                    !RelayWireProtocol.TryReadUInt32(span, ref offset, out var roomToken))
                {
                    return string.Empty;
                }

                lock (_gate)
                {
                    var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
                    _roomTokens[normalized] = roomToken;
                    _activeRoomCode = normalized;
                    _activeRoomToken = roomToken;
                    _activeEndpointId = hostEndpointId;
                    return normalized;
                }
            }

            Thread.Sleep(PollSleepMs);
        }

        return string.Empty;
    }

    public bool CloseRoom(string joinCode, uint hostEndpointId)
    {
        if (_disposed || !IsConnected)
        {
            return false;
        }

        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        uint token;
        lock (_gate)
        {
            if (!_roomTokens.TryGetValue(normalized, out token))
            {
                return false;
            }

            _roomTokens.Remove(normalized);
            if (string.Equals(_activeRoomCode, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _activeRoomCode = string.Empty;
                _activeRoomToken = 0u;
            }
        }

        var frame = new List<byte>(48);
        frame.AddRange(RelayWireProtocol.BeginPacket(RelayWireProtocol.PacketCloseRoom));
        RelayWireProtocol.WriteString(frame, normalized);
        RelayWireProtocol.WriteUInt32(frame, token);
        RelayWireProtocol.WriteUInt32(frame, hostEndpointId);
        return SendDatagram(frame.ToArray());
    }

    public RelayJoinResult JoinRoom(
        string joinCode,
        uint clientEndpointId,
        string clientAccountId,
        string? localPluginsHash = null,
        ushort localProtocolVersion = 0,
        bool clientRelayOnly = true)
    {
        _ = clientRelayOnly;
        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        if (_disposed || !IsConnected)
        {
            return new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Relay client is disconnected.");
        }

        if (!JoinCodeRelayTransport.IsValidJoinCode(normalized))
        {
            return new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Invalid Join Code format.");
        }

        var frame = new List<byte>(160);
        frame.AddRange(RelayWireProtocol.BeginPacket(RelayWireProtocol.PacketJoinRoom));
        RelayWireProtocol.WriteString(frame, normalized);
        RelayWireProtocol.WriteUInt32(frame, clientEndpointId);
        RelayWireProtocol.WriteString(frame, clientAccountId ?? string.Empty);
        RelayWireProtocol.WriteString(frame, localPluginsHash ?? string.Empty);
        RelayWireProtocol.WriteUInt16(frame, localProtocolVersion);

        if (!SendDatagram(frame.ToArray()))
        {
            return new RelayJoinResult(false, normalized, null, false, DisconnectReason.TransportError, "Failed to send relay join request.");
        }

        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < RequestTimeoutMs)
        {
            if (TryAwaitAck(RelayWireProtocol.PacketJoinRoomAck, out var ackBytes))
            {
                return ParseJoinAck(normalized, clientEndpointId, ackBytes);
            }

            Thread.Sleep(PollSleepMs);
        }

        return new RelayJoinResult(false, normalized, null, false, DisconnectReason.Timeout, "Timed out waiting for relay room join response.");
    }

    public bool LeaveRoom(
        string joinCode,
        uint endpointId,
        DisconnectReason reason,
        string detail,
        bool notifyRemovedPeer = false)
    {
        if (_disposed || !IsConnected)
        {
            return false;
        }

        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        uint token;
        lock (_gate)
        {
            _roomTokens.TryGetValue(normalized, out token);
        }

        var frame = new List<byte>(96);
        frame.AddRange(RelayWireProtocol.BeginPacket(RelayWireProtocol.PacketLeaveRoom));
        RelayWireProtocol.WriteString(frame, normalized);
        RelayWireProtocol.WriteUInt32(frame, token);
        RelayWireProtocol.WriteUInt32(frame, endpointId);
        frame.Add((byte)reason);
        frame.Add(notifyRemovedPeer ? (byte)1 : (byte)0);
        RelayWireProtocol.WriteString(frame, detail ?? string.Empty);
        return SendDatagram(frame.ToArray());
    }

    public bool TryHolePunch(string joinCode, uint fromEndpointId, uint toEndpointId)
    {
        _ = joinCode;
        _ = fromEndpointId;
        _ = toEndpointId;
        return false;
    }

    public bool SendRelayed(
        string joinCode,
        uint fromEndpointId,
        uint toEndpointId,
        ReadOnlySpan<byte> payload,
        DeliveryChannel channel)
    {
        if (_disposed || !IsConnected || payload.IsEmpty)
        {
            return false;
        }

        var normalized = JoinCodeRelayTransport.NormalizeJoinCode(joinCode);
        uint token;
        lock (_gate)
        {
            if (!_roomTokens.TryGetValue(normalized, out token))
            {
                return false;
            }
        }

        var codeBytes = Encoding.UTF8.GetBytes(normalized);
        var totalSize = RelayWireProtocol.HeaderBytes + 2 + codeBytes.Length + 4 + 4 + 4 + 1 + 2 + payload.Length;
        if (totalSize > RelayWireProtocol.MaxDatagramBytes)
        {
            return false;
        }

        var frame = new List<byte>(totalSize);
        frame.AddRange(RelayWireProtocol.BeginPacket(RelayWireProtocol.PacketData));
        RelayWireProtocol.WriteString(frame, normalized);
        RelayWireProtocol.WriteUInt32(frame, token);
        RelayWireProtocol.WriteUInt32(frame, fromEndpointId);
        RelayWireProtocol.WriteUInt32(frame, toEndpointId);
        frame.Add((byte)channel);
        RelayWireProtocol.WriteUInt16(frame, (ushort)payload.Length);
        for (var i = 0; i < payload.Length; i++)
        {
            frame.Add(payload[i]);
        }

        return SendDatagram(frame.ToArray());
    }

    public void SendHeartbeat()
    {
        string code;
        uint token;
        uint endpointId;
        lock (_gate)
        {
            if (_disposed || !IsConnected || string.IsNullOrEmpty(_activeRoomCode) || _activeRoomToken == 0u)
            {
                return;
            }

            code = _activeRoomCode;
            token = _activeRoomToken;
            endpointId = _activeEndpointId;
        }

        var frame = new List<byte>(48);
        frame.AddRange(RelayWireProtocol.BeginPacket(RelayWireProtocol.PacketHeartbeat));
        RelayWireProtocol.WriteString(frame, code);
        RelayWireProtocol.WriteUInt32(frame, token);
        RelayWireProtocol.WriteUInt32(frame, endpointId);
        SendDatagram(frame.ToArray());
    }

    public IReadOnlyList<RelayControlEvent> DrainControlEvents(uint endpointId)
    {
        PumpIncoming();
        lock (_gate)
        {
            if (!_controlQueues.TryGetValue(endpointId, out var queue) || queue.Count == 0)
            {
                return Array.Empty<RelayControlEvent>();
            }

            var list = new List<RelayControlEvent>(queue.Count);
            while (queue.Count > 0)
            {
                list.Add(queue.Dequeue());
            }

            return list;
        }
    }

    public IReadOnlyList<RelayPacket> DrainPackets(uint endpointId)
    {
        PumpIncoming();
        lock (_gate)
        {
            if (!_packetQueues.TryGetValue(endpointId, out var queue) || queue.Count == 0)
            {
                return Array.Empty<RelayPacket>();
            }

            var list = new List<RelayPacket>(queue.Count);
            while (queue.Count > 0)
            {
                list.Add(queue.Dequeue());
            }

            return list;
        }
    }

    public int GetEstimatedRttMs(uint fromEndpointId, uint toEndpointId)
    {
        _ = fromEndpointId;
        _ = toEndpointId;
        return -1;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsConnected = false;
        try
        {
            _socket.Close();
            _socket.Dispose();
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
        }
        catch (ObjectDisposedException ex)
        {
            Trace.WriteLine($"UdpRendezvousRelayClient dispose ignored: {ex.Message}");
        }
    }

    private RelayJoinResult ParseJoinAck(string joinCode, uint clientEndpointId, byte[] ackBytes)
    {
        var span = ackBytes.AsSpan();
        var offset = RelayWireProtocol.HeaderBytes;
        if (offset + 1 > span.Length)
        {
            return new RelayJoinResult(false, joinCode, null, false, DisconnectReason.TransportError, "Malformed relay join ack.");
        }

        var succeeded = span[offset++] != 0;
        if (!succeeded)
        {
            if (offset + 1 > span.Length)
            {
                return new RelayJoinResult(false, joinCode, null, false, DisconnectReason.TransportError, "Relay join failed.");
            }

            var reason = (DisconnectReason)span[offset++];
            RelayWireProtocol.TryReadString(span, ref offset, out var detail);
            return new RelayJoinResult(false, joinCode, null, false, reason, detail);
        }

        if (!RelayWireProtocol.TryReadUInt32(span, ref offset, out var roomToken) ||
            !RelayWireProtocol.TryReadString(span, ref offset, out var hostAccountId) ||
            !RelayWireProtocol.TryReadString(span, ref offset, out var serverName) ||
            !RelayWireProtocol.TryReadString(span, ref offset, out var pluginsHash) ||
            !RelayWireProtocol.TryReadString(span, ref offset, out var radicleCommit) ||
            !RelayWireProtocol.TryReadUInt16(span, ref offset, out var protocolVersion) ||
            !RelayWireProtocol.TryReadUInt16(span, ref offset, out var maxPeers))
        {
            return new RelayJoinResult(false, joinCode, null, false, DisconnectReason.TransportError, "Truncated relay join metadata.");
        }

        lock (_gate)
        {
            _roomTokens[joinCode] = roomToken;
            _activeRoomCode = joinCode;
            _activeRoomToken = roomToken;
            _activeEndpointId = clientEndpointId;
        }

        var room = new RelayRoomMetadata(
            JoinCode: joinCode,
            HostAccountId: hostAccountId,
            ServerName: serverName,
            PluginsHash: pluginsHash,
            RadicleCommit: radicleCommit,
            ProtocolVersion: protocolVersion,
            MaxPeers: maxPeers,
            RelayOnly: true,
            DirectHostHint: string.Empty,
            DirectPortHint: 0);

        return new RelayJoinResult(true, joinCode, room, false, DisconnectReason.Graceful, "Joined relay room (relay-only).");
    }

    private bool TryAwaitAck(byte expectedPacketType, out byte[] matchedBytes)
    {
        matchedBytes = Array.Empty<byte>();
        if (_disposed)
        {
            return false;
        }

        while (true)
        {
            var received = ReceiveSingleDatagram();
            if (received == null)
            {
                return false;
            }

            if (!RelayWireProtocol.TryValidateHeader(received, out var packetType))
            {
                continue;
            }

            if (packetType == expectedPacketType)
            {
                matchedBytes = received;
                return true;
            }

            DispatchAsyncPacket(packetType, received);
        }
    }

    private void PumpIncoming()
    {
        if (_disposed)
        {
            return;
        }

        while (true)
        {
            var received = ReceiveSingleDatagram();
            if (received == null)
            {
                break;
            }

            if (!RelayWireProtocol.TryValidateHeader(received, out var packetType))
            {
                continue;
            }

            DispatchAsyncPacket(packetType, received);
        }
    }

    private void DispatchAsyncPacket(byte packetType, byte[] datagram)
    {
        var span = datagram.AsSpan();
        var offset = RelayWireProtocol.HeaderBytes;

        if (packetType == RelayWireProtocol.PacketData)
        {
            if (!RelayWireProtocol.TryReadUInt32(span, ref offset, out var senderEndpointId) ||
                !RelayWireProtocol.TryReadUInt32(span, ref offset, out var targetEndpointId) ||
                offset + 1 > span.Length)
            {
                return;
            }

            var channel = (DeliveryChannel)span[offset++];
            if (!RelayWireProtocol.TryReadUInt16(span, ref offset, out var payloadLen) ||
                offset + payloadLen > span.Length)
            {
                return;
            }

            var payload = span.Slice(offset, payloadLen).ToArray();
            lock (_gate)
            {
                EnsureQueuesLocked(targetEndpointId);
                _packetQueues[targetEndpointId].Enqueue(new RelayPacket(senderEndpointId, payload, channel));
            }

            return;
        }

        if (packetType == RelayWireProtocol.PacketControlEvent)
        {
            if (!RelayWireProtocol.TryReadUInt32(span, ref offset, out var targetEndpointId) ||
                offset + 1 > span.Length)
            {
                return;
            }

            var kind = (RelayControlEventKind)span[offset++];
            if (!RelayWireProtocol.TryReadUInt32(span, ref offset, out var remoteEndpointId) ||
                !RelayWireProtocol.TryReadString(span, ref offset, out var accountId) ||
                offset + 1 > span.Length)
            {
                return;
            }

            var reason = (DisconnectReason)span[offset++];
            if (!RelayWireProtocol.TryReadString(span, ref offset, out var detail))
            {
                return;
            }

            lock (_gate)
            {
                EnsureQueuesLocked(targetEndpointId);
                _controlQueues[targetEndpointId].Enqueue(new RelayControlEvent(kind, remoteEndpointId, accountId, reason, detail));
            }
        }
    }

    private bool SendDatagram(byte[] data)
    {
        if (_disposed || data.Length > RelayWireProtocol.MaxDatagramBytes)
        {
            return false;
        }

        try
        {
            var sent = _socket.SendTo(data, _relayEndPoint);
            return sent == data.Length;
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
            return false;
        }
        catch (ObjectDisposedException ex)
        {
            Trace.WriteLine($"UdpRendezvousRelayClient send failed (disposed): {ex.Message}");
            return false;
        }
    }

    private byte[]? ReceiveSingleDatagram()
    {
        if (_disposed)
        {
            return null;
        }

        EndPoint remote = _relayEndPoint.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPEndPoint(IPAddress.IPv6Any, 0)
            : new IPEndPoint(IPAddress.Any, 0);

        try
        {
            var count = _socket.ReceiveFrom(_receiveBuffer, ref remote);
            if (count <= 0)
            {
                return null;
            }

            if (remote is not IPEndPoint senderEp ||
                senderEp.Port != _relayEndPoint.Port ||
                !senderEp.Address.Equals(_relayEndPoint.Address))
            {
                return null;
            }

            var copy = new byte[count];
            Buffer.BlockCopy(_receiveBuffer, 0, copy, 0, count);
            return copy;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.WouldBlock or SocketError.TimedOut)
        {
            return null;
        }
        catch (SocketException ex)
        {
            RecordSocketError(ex);
            return null;
        }
        catch (ObjectDisposedException ex)
        {
            Trace.WriteLine($"UdpRendezvousRelayClient receive stopped (disposed): {ex.Message}");
            return null;
        }
    }

    private void RecordSocketError(SocketException ex)
    {
        lock (_gate)
        {
            _socketErrorCount++;
            _lastSocketError = ex.SocketErrorCode;
            _lastErrorMessage = ex.Message;
        }

        Trace.WriteLine($"UdpRendezvousRelayClient socket error ({ex.SocketErrorCode}): {ex.Message}");
    }

    private void EnsureQueuesLocked(uint endpointId)
    {
        if (!_controlQueues.ContainsKey(endpointId))
        {
            _controlQueues[endpointId] = new Queue<RelayControlEvent>();
        }

        if (!_packetQueues.ContainsKey(endpointId))
        {
            _packetQueues[endpointId] = new Queue<RelayPacket>();
        }
    }
}
