using System.Buffers.Binary;
using System.Diagnostics;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Steam;

public sealed class SteamP2pTransport : INetTransport
{
    public const int DefaultVirtualPort = 0;
    public const int MaxPollBatchSize = 64;
    public const int DefaultMaxPayloadBytes = 262_144;
    public const int DefaultMaxMessagesPerPoll = 1024;
    public const int DefaultMaxMessagesPerPeerPerPoll = 256;
    public const int MaxAuthTicketBytes = 4096;

    internal const byte FrameKindAuthTicket = 0x01;
    internal const byte FrameKindAppData = 0x02;

    private readonly ISteamNativeApi _steam;
    private readonly uint _appId;
    private readonly Dictionary<PeerId, PeerEntry> _peersById = new();
    private readonly Dictionary<uint, PeerEntry> _peersByConnection = new();
    private readonly Dictionary<uint, int> _pollCountsByConnection = new();
    private readonly List<SteamConnectionStatusEvent> _statusScratch = new();
    private readonly List<SteamAuthTicketValidationEvent> _authValidationScratch = new();
    private readonly List<SteamReceivedMessage> _receiveScratch = new();

    private SteamListenSocket _listenSocket = SteamListenSocket.Invalid;
    private SteamPollGroup _pollGroup = SteamPollGroup.Invalid;
    private SteamAuthTicketHandle _localAuthTicket = SteamAuthTicketHandle.Invalid;
    private uint _nextPeerId = 2u;
    private int _maxPeers = 8;
    private bool _disposed;

    public SteamP2pTransport(
        ISteamNativeApi steam,
        uint appId = SteamFlatNativeApi.SpacewarDevAppId,
        int virtualPort = DefaultVirtualPort,
        bool requireAuthTicket = true)
    {
        ArgumentNullException.ThrowIfNull(steam);
        _steam = steam;
        _appId = appId == 0u ? SteamFlatNativeApi.SpacewarDevAppId : appId;
        VirtualPort = virtualPort;
        RequireAuthTicket = requireAuthTicket;
    }

    public bool IsRunning { get; private set; }

    public bool IsServer { get; private set; }

    public int VirtualPort { get; }

    public bool RequireAuthTicket { get; set; }

    public bool IsRelayOnly => true;

    public int MaxPayloadBytes { get; set; } = DefaultMaxPayloadBytes;

    public int MaxMessagesPerPoll { get; set; } = DefaultMaxMessagesPerPoll;

    public int MaxMessagesPerPeerPerPoll { get; set; } = DefaultMaxMessagesPerPeerPerPoll;

    public double PendingAuthTimeoutSeconds { get; set; } = 10.0;

    public PeerId ServerPeerId => PeerId.LoopbackHost;

    public int ConnectedPeerCount
    {
        get
        {
            var count = 0;
            foreach (var entry in _peersById.Values)
            {
                if (entry.ConnectedNotified)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public byte[]? OverrideAuthTicketForTesting { get; set; }

    public SteamId64? OverrideAuthClaimedSteamIdForTesting { get; set; }

    public bool StartServer(NetListenConfig config)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop();

        if (!_steam.IsInitialized && !_steam.Initialize(_appId))
        {
            return false;
        }

        _pollGroup = _steam.CreatePollGroup();
        if (!_pollGroup.IsValid)
        {
            return false;
        }

        _listenSocket = _steam.CreateListenSocketP2P(VirtualPort);
        if (!_listenSocket.IsValid)
        {
            _steam.DestroyPollGroup(_pollGroup);
            _pollGroup = SteamPollGroup.Invalid;
            return false;
        }

        _maxPeers = Math.Max(1, config.MaxPeers);
        _nextPeerId = 2u;
        IsServer = true;
        IsRunning = true;
        return true;
    }

    public bool Connect(NetEndpoint endpoint)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop();

        if (!_steam.IsInitialized && !_steam.Initialize(_appId))
        {
            return false;
        }

        _pollGroup = _steam.CreatePollGroup();
        if (!_pollGroup.IsValid)
        {
            return false;
        }

        SteamNetConnection connection;
        var targetSteamId = new SteamId64(endpoint.SteamId);
        if (endpoint.Kind == NetEndpointKind.SteamLobby)
        {
            var lobbyOwner = endpoint.LobbyId != 0UL
                ? _steam.GetLobbyOwner(new SteamLobbyId(endpoint.LobbyId))
                : SteamId64.Invalid;
            if (lobbyOwner.IsValid)
            {
                targetSteamId = lobbyOwner;
            }

            if (!targetSteamId.IsValid)
            {
                CleanupClientStartFailure();
                return false;
            }

            connection = _steam.ConnectP2P(targetSteamId, VirtualPort);
        }
        else if (endpoint.Kind == NetEndpointKind.SteamP2p)
        {
            if (!targetSteamId.IsValid)
            {
                CleanupClientStartFailure();
                return false;
            }

            connection = _steam.ConnectP2P(targetSteamId, VirtualPort);
        }
        else
        {
            CleanupClientStartFailure();
            return false;
        }

        if (!connection.IsValid)
        {
            CleanupClientStartFailure();
            return false;
        }

        _steam.SetConnectionPollGroup(connection, _pollGroup);
        var entry = new PeerEntry(PeerId.LoopbackHost, connection, targetSteamId);
        _peersById[entry.PeerId] = entry;
        _peersByConnection[connection.Handle] = entry;

        IsServer = false;
        IsRunning = true;
        return true;
    }

    public void Stop()
    {
        if (!IsRunning && !_listenSocket.IsValid && !_pollGroup.IsValid && _peersById.Count == 0)
        {
            return;
        }

        var closeReason = IsServer
            ? MapDisconnectReasonToSteamCode(DisconnectReason.HostShutdown)
            : MapDisconnectReasonToSteamCode(DisconnectReason.Graceful);
        var closeMessage = IsServer ? "Host shutting down" : "Client disconnecting";

        foreach (var entry in new List<PeerEntry>(_peersById.Values))
        {
            if (IsServer && entry.Authenticated && entry.RemoteSteamId.IsValid)
            {
                _steam.EndAuthSession(entry.RemoteSteamId);
            }

            _steam.CloseConnection(entry.Connection, closeReason, closeMessage, enableLinger: true);
        }

        _peersById.Clear();
        _peersByConnection.Clear();
        _pollCountsByConnection.Clear();

        if (_localAuthTicket.IsValid)
        {
            _steam.CancelAuthTicket(_localAuthTicket);
            _localAuthTicket = SteamAuthTicketHandle.Invalid;
        }

        if (_listenSocket.IsValid)
        {
            _steam.CloseListenSocket(_listenSocket);
            _listenSocket = SteamListenSocket.Invalid;
        }

        if (_pollGroup.IsValid)
        {
            _steam.DestroyPollGroup(_pollGroup);
            _pollGroup = SteamPollGroup.Invalid;
        }

        IsRunning = false;
        IsServer = false;
    }

    public void PollEvents(INetEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (_disposed || !IsRunning)
        {
            return;
        }

        _steam.RunCallbacks();

        _statusScratch.Clear();
        _steam.DrainConnectionStatusEvents(_statusScratch);
        for (var i = 0; i < _statusScratch.Count; i++)
        {
            HandleStatusEvent(_statusScratch[i], sink);
        }

        if (IsServer)
        {
            SweepExpiredPendingPeers(sink);
            DrainRevokedAuthTickets(sink);
        }

        if (!_pollGroup.IsValid)
        {
            return;
        }

        var maxPerPoll = Math.Max(1, MaxMessagesPerPoll);
        var maxPerPeer = Math.Max(1, MaxMessagesPerPeerPerPoll);
        var totalProcessed = 0;
        _pollCountsByConnection.Clear();

        while (totalProcessed < maxPerPoll)
        {
            _receiveScratch.Clear();
            var batchLimit = Math.Min(MaxPollBatchSize, maxPerPoll - totalProcessed);
            var count = _steam.ReceiveMessagesOnPollGroup(_pollGroup, _receiveScratch, batchLimit);
            if (count <= 0)
            {
                break;
            }

            for (var i = 0; i < _receiveScratch.Count; i++)
            {
                var msg = _receiveScratch[i];
                var connHandle = msg.Connection.Handle;
                _pollCountsByConnection.TryGetValue(connHandle, out var peerCount);
                peerCount++;
                _pollCountsByConnection[connHandle] = peerCount;

                if (peerCount > maxPerPeer)
                {
                    if (IsServer && _peersByConnection.TryGetValue(connHandle, out var abusiveEntry))
                    {
                        RejectPeerWithError(abusiveEntry, DisconnectReason.TransportError, "Message rate limit exceeded", sink);
                    }

                    continue;
                }

                HandleReceivedMessage(msg, sink);
                totalProcessed++;
            }

            if (count < batchLimit)
            {
                break;
            }
        }
    }

    public bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (_disposed || !IsRunning || !peer.IsValid || payload.IsEmpty || payload.Length > Math.Max(1, MaxPayloadBytes))
        {
            return false;
        }

        if (!_peersById.TryGetValue(peer, out var entry))
        {
            return false;
        }

        if (IsServer && RequireAuthTicket && !entry.Authenticated)
        {
            return false;
        }

        var frame = BuildDataFrame(channel, payload);
        return _steam.SendMessageToConnection(
            entry.Connection,
            frame,
            MapChannelToSendFlags(channel),
            (int)channel);
    }

    public void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null)
    {
        if (_disposed || !IsRunning || payload.IsEmpty || payload.Length > Math.Max(1, MaxPayloadBytes) || _peersById.Count == 0)
        {
            return;
        }

        var frame = BuildDataFrame(channel, payload);
        var flags = MapChannelToSendFlags(channel);
        foreach (var entry in _peersById.Values)
        {
            if (exclude.HasValue && entry.PeerId == exclude.Value)
            {
                continue;
            }

            if (IsServer && RequireAuthTicket && !entry.Authenticated)
            {
                continue;
            }

            _steam.SendMessageToConnection(entry.Connection, frame, flags, (int)channel);
        }
    }

    public void Disconnect(PeerId peer, DisconnectReason reason, string detail = "")
    {
        if (!_peersById.TryGetValue(peer, out var entry))
        {
            return;
        }

        _peersById.Remove(peer);
        _peersByConnection.Remove(entry.Connection.Handle);

        if (IsServer && entry.Authenticated && entry.RemoteSteamId.IsValid)
        {
            _steam.EndAuthSession(entry.RemoteSteamId);
        }

        if (!IsServer && _localAuthTicket.IsValid)
        {
            _steam.CancelAuthTicket(_localAuthTicket);
            _localAuthTicket = SteamAuthTicketHandle.Invalid;
        }

        _steam.CloseConnection(
            entry.Connection,
            MapDisconnectReasonToSteamCode(reason),
            detail ?? string.Empty,
            enableLinger: reason == DisconnectReason.Graceful);
    }

    public int GetRoundTripTimeMs(PeerId peer)
    {
        if (!_peersById.TryGetValue(peer, out var entry))
        {
            return -1;
        }

        return _steam.GetConnectionRealTimeStatus(entry.Connection, out var status) ? status.PingMs : -1;
    }

    public bool TryGetPeerSteamId(PeerId peer, out SteamId64 steamId)
    {
        if (_peersById.TryGetValue(peer, out var entry) && entry.RemoteSteamId.IsValid)
        {
            steamId = entry.RemoteSteamId;
            return true;
        }

        steamId = SteamId64.Invalid;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Stop();
        _disposed = true;
    }

    public static SteamSendFlags MapChannelToSendFlags(DeliveryChannel channel)
    {
        return channel switch
        {
            DeliveryChannel.Control => SteamSendFlags.ReliableNoNagle,
            DeliveryChannel.WorldEvents => SteamSendFlags.Reliable,
            DeliveryChannel.Gameplay => SteamSendFlags.ReliableNoNagle,
            DeliveryChannel.Snapshots => SteamSendFlags.UnreliableNoDelay,
            _ => SteamSendFlags.Reliable,
        };
    }

    public static int MapDisconnectReasonToSteamCode(DisconnectReason reason)
    {
        return reason switch
        {
            DisconnectReason.Graceful => 1000,
            DisconnectReason.HostShutdown => 1001,
            DisconnectReason.Kicked => 1002,
            DisconnectReason.Banned => 1003,
            DisconnectReason.ServerFull => 1004,
            DisconnectReason.ModMismatch => 1005,
            DisconnectReason.ProtocolMismatch => 1006,
            DisconnectReason.AuthFailed => 2001,
            DisconnectReason.TransportError => 2002,
            DisconnectReason.Timeout => 5003,
            _ => 2002,
        };
    }

    public static DisconnectReason MapSteamCodeToDisconnectReason(int endReason, SteamConnectionState state)
    {
        return endReason switch
        {
            1000 => DisconnectReason.Graceful,
            1001 => DisconnectReason.HostShutdown,
            1002 => DisconnectReason.Kicked,
            1003 => DisconnectReason.Banned,
            1004 => DisconnectReason.ServerFull,
            1005 => DisconnectReason.ModMismatch,
            1006 => DisconnectReason.ProtocolMismatch,
            2001 => DisconnectReason.AuthFailed,
            2002 => DisconnectReason.TransportError,
            >= 5000 and <= 5999 => DisconnectReason.Timeout,
            0 when state == SteamConnectionState.ClosedByPeer => DisconnectReason.Graceful,
            _ => state == SteamConnectionState.ProblemDetectedLocally
                ? DisconnectReason.TransportError
                : DisconnectReason.Graceful,
        };
    }

    internal static byte[] BuildAuthFrame(SteamId64 claimedSteamId, ReadOnlySpan<byte> ticketBytes)
    {
        var frame = new byte[1 + 8 + 2 + ticketBytes.Length];
        frame[0] = FrameKindAuthTicket;
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(1, 8), claimedSteamId.Value);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(9, 2), (ushort)ticketBytes.Length);
        ticketBytes.CopyTo(frame.AsSpan(11));
        return frame;
    }

    internal static bool TryParseAuthFrame(
        ReadOnlySpan<byte> frame,
        out SteamId64 claimedSteamId,
        out ReadOnlySpan<byte> ticketBytes)
    {
        claimedSteamId = SteamId64.Invalid;
        ticketBytes = ReadOnlySpan<byte>.Empty;
        if (frame.Length < 11 || frame.Length > 11 + MaxAuthTicketBytes || frame[0] != FrameKindAuthTicket)
        {
            return false;
        }

        var rawSteamId = BinaryPrimitives.ReadUInt64LittleEndian(frame.Slice(1, 8));
        var ticketLength = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(9, 2));
        if (rawSteamId == 0UL || ticketLength == 0 || ticketLength > MaxAuthTicketBytes || frame.Length != 11 + ticketLength)
        {
            return false;
        }

        claimedSteamId = new SteamId64(rawSteamId);
        ticketBytes = frame.Slice(11, ticketLength);
        return true;
    }

    internal static byte[] BuildDataFrame(DeliveryChannel channel, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[2 + payload.Length];
        frame[0] = FrameKindAppData;
        frame[1] = (byte)channel;
        payload.CopyTo(frame.AsSpan(2));
        return frame;
    }

    internal static bool TryParseDataFrame(
        ReadOnlySpan<byte> frame,
        out DeliveryChannel channel,
        out ReadOnlySpan<byte> payload)
    {
        channel = DeliveryChannel.Control;
        payload = ReadOnlySpan<byte>.Empty;
        if (frame.Length < 2 || frame[0] != FrameKindAppData)
        {
            return false;
        }

        var rawChannel = frame[1];
        if (rawChannel > (byte)DeliveryChannel.Snapshots)
        {
            return false;
        }

        channel = (DeliveryChannel)rawChannel;
        payload = frame.Slice(2);
        return true;
    }

    private void HandleStatusEvent(SteamConnectionStatusEvent ev, INetEventSink sink)
    {
        if (IsServer)
        {
            HandleServerStatusEvent(ev, sink);
        }
        else
        {
            HandleClientStatusEvent(ev, sink);
        }
    }

    private void HandleServerStatusEvent(SteamConnectionStatusEvent ev, INetEventSink sink)
    {
        if (ev.NewState == SteamConnectionState.Connecting && ev.ListenSocket == _listenSocket)
        {
            SweepExpiredPendingPeers(sink);
            if (_peersById.Count >= _maxPeers)
            {
                _steam.CloseConnection(
                    ev.Connection,
                    MapDisconnectReasonToSteamCode(DisconnectReason.ServerFull),
                    "Server full",
                    enableLinger: false);
                return;
            }

            if (!_steam.AcceptConnection(ev.Connection))
            {
                _steam.CloseConnection(
                    ev.Connection,
                    MapDisconnectReasonToSteamCode(DisconnectReason.TransportError),
                    "Failed to accept connection",
                    enableLinger: false);
                return;
            }

            _steam.SetConnectionPollGroup(ev.Connection, _pollGroup);
            var peerId = new PeerId(_nextPeerId++);
            var entry = new PeerEntry(peerId, ev.Connection, ev.RemoteSteamId)
            {
                Authenticated = !RequireAuthTicket,
            };
            _peersById[peerId] = entry;
            _peersByConnection[ev.Connection.Handle] = entry;
            return;
        }

        if (!_peersByConnection.TryGetValue(ev.Connection.Handle, out var existing))
        {
            return;
        }

        if (ev.NewState == SteamConnectionState.Connected)
        {
            if (ev.RemoteSteamId.IsValid)
            {
                existing.RemoteSteamId = ev.RemoteSteamId;
            }

            if (!RequireAuthTicket && !existing.ConnectedNotified)
            {
                existing.Authenticated = true;
                existing.ConnectedNotified = true;
                sink.OnPeerConnected(existing.PeerId, FormatAccountId(existing.RemoteSteamId, existing.PeerId));
            }

            return;
        }

        if (ev.NewState is SteamConnectionState.ClosedByPeer or SteamConnectionState.ProblemDetectedLocally)
        {
            _peersById.Remove(existing.PeerId);
            _peersByConnection.Remove(existing.Connection.Handle);
            if (existing.Authenticated && existing.RemoteSteamId.IsValid)
            {
                _steam.EndAuthSession(existing.RemoteSteamId);
            }

            _steam.CloseConnection(existing.Connection, 0, string.Empty, enableLinger: false);
            if (existing.ConnectedNotified)
            {
                var reason = MapSteamCodeToDisconnectReason(ev.EndReason, ev.NewState);
                sink.OnPeerDisconnected(existing.PeerId, reason, ev.DebugMessage);
            }
        }
    }

    private void HandleClientStatusEvent(SteamConnectionStatusEvent ev, INetEventSink sink)
    {
        if (!_peersByConnection.TryGetValue(ev.Connection.Handle, out var serverEntry))
        {
            return;
        }

        if (ev.NewState == SteamConnectionState.Connected)
        {
            if (ev.RemoteSteamId.IsValid)
            {
                serverEntry.RemoteSteamId = ev.RemoteSteamId;
            }

            if (RequireAuthTicket && !TrySendClientAuthTicket(serverEntry, out var authFailure))
            {
                _peersById.Remove(serverEntry.PeerId);
                _peersByConnection.Remove(serverEntry.Connection.Handle);
                if (_localAuthTicket.IsValid)
                {
                    _steam.CancelAuthTicket(_localAuthTicket);
                    _localAuthTicket = SteamAuthTicketHandle.Invalid;
                }

                _steam.CloseConnection(
                    serverEntry.Connection,
                    MapDisconnectReasonToSteamCode(DisconnectReason.AuthFailed),
                    authFailure,
                    enableLinger: false);
                sink.OnPeerDisconnected(serverEntry.PeerId, DisconnectReason.AuthFailed, authFailure);
                return;
            }

            if (!serverEntry.ConnectedNotified)
            {
                serverEntry.Authenticated = true;
                serverEntry.ConnectedNotified = true;
                sink.OnPeerConnected(serverEntry.PeerId, FormatAccountId(serverEntry.RemoteSteamId, serverEntry.PeerId));
            }

            return;
        }

        if (ev.NewState is SteamConnectionState.ClosedByPeer or SteamConnectionState.ProblemDetectedLocally)
        {
            _peersById.Remove(serverEntry.PeerId);
            _peersByConnection.Remove(serverEntry.Connection.Handle);
            if (_localAuthTicket.IsValid)
            {
                _steam.CancelAuthTicket(_localAuthTicket);
                _localAuthTicket = SteamAuthTicketHandle.Invalid;
            }

            _steam.CloseConnection(serverEntry.Connection, 0, string.Empty, enableLinger: false);
            var reason = MapSteamCodeToDisconnectReason(ev.EndReason, ev.NewState);
            sink.OnPeerDisconnected(serverEntry.PeerId, reason, ev.DebugMessage);
        }
    }

    private bool TrySendClientAuthTicket(PeerEntry serverEntry, out string failureDetail)
    {
        failureDetail = string.Empty;
        byte[] ticketBytes;
        if (OverrideAuthTicketForTesting != null)
        {
            ticketBytes = OverrideAuthTicketForTesting;
        }
        else
        {
            var ticket = _steam.GetAuthSessionTicket(serverEntry.RemoteSteamId);
            if (!ticket.IsValid)
            {
                failureDetail = "Failed to acquire Steam auth session ticket";
                return false;
            }

            _localAuthTicket = ticket.Handle;
            ticketBytes = ticket.Data;
        }

        if (ticketBytes.Length == 0 || ticketBytes.Length > MaxAuthTicketBytes)
        {
            failureDetail = "Steam auth session ticket length is invalid";
            return false;
        }

        var claimedId = OverrideAuthClaimedSteamIdForTesting ?? _steam.LocalSteamId;
        if (!claimedId.IsValid)
        {
            failureDetail = "Local SteamID64 is invalid for auth ticket transmission";
            return false;
        }

        var frame = BuildAuthFrame(claimedId, ticketBytes);
        if (!_steam.SendMessageToConnection(
                serverEntry.Connection,
                frame,
                SteamSendFlags.ReliableNoNagle,
                (int)DeliveryChannel.Control))
        {
            failureDetail = "Failed to send Steam auth session ticket frame";
            return false;
        }

        return true;
    }

    private void HandleReceivedMessage(SteamReceivedMessage message, INetEventSink sink)
    {
        if (!_peersByConnection.TryGetValue(message.Connection.Handle, out var entry))
        {
            return;
        }

        var span = message.Payload.AsSpan();
        if (span.IsEmpty)
        {
            return;
        }

        var maxAllowedFrame = Math.Max(1, MaxPayloadBytes) + 2;
        if (span.Length > maxAllowedFrame)
        {
            if (IsServer)
            {
                RejectPeerWithError(entry, DisconnectReason.TransportError, "Payload exceeds maximum allowed size", sink);
            }

            return;
        }

        if (span[0] == FrameKindAuthTicket)
        {
            if (!IsServer)
            {
                return;
            }

            HandleServerAuthTicket(entry, message.RemoteSteamId, span, sink);
            return;
        }

        if (TryParseDataFrame(span, out var channel, out var appPayload))
        {
            if (IsServer && RequireAuthTicket && !entry.Authenticated)
            {
                RejectPeerWithError(entry, DisconnectReason.AuthFailed, "Unauthenticated payload rejected", sink);
                return;
            }

            sink.OnDataReceived(entry.PeerId, appPayload, channel);
        }
    }

    private void HandleServerAuthTicket(
        PeerEntry entry,
        SteamId64 messageSteamId,
        ReadOnlySpan<byte> frame,
        INetEventSink sink)
    {
        if (entry.Authenticated)
        {
            return;
        }

        if (!TryParseAuthFrame(frame, out var claimedSteamId, out var ticketBytes))
        {
            RejectPeerWithError(entry, DisconnectReason.AuthFailed, "Malformed Steam auth ticket", sink);
            return;
        }

        var transportSteamId = entry.RemoteSteamId.IsValid ? entry.RemoteSteamId : messageSteamId;
        if (!transportSteamId.IsValid)
        {
            RejectPeerWithError(entry, DisconnectReason.AuthFailed, "Missing verified Steam connection identity", sink);
            return;
        }

        if (entry.RemoteSteamId.IsValid && messageSteamId.IsValid && entry.RemoteSteamId != messageSteamId)
        {
            RejectPeerWithError(entry, DisconnectReason.AuthFailed, "Steam connection identity mismatch", sink);
            return;
        }

        if (claimedSteamId != transportSteamId)
        {
            RejectPeerWithError(entry, DisconnectReason.AuthFailed, "Steam auth identity mismatch", sink);
            return;
        }

        var authResult = _steam.BeginAuthSession(ticketBytes, transportSteamId);
        if (authResult != SteamAuthBeginResult.Ok)
        {
            RejectPeerWithError(entry, DisconnectReason.AuthFailed, $"Steam auth failed: {authResult}", sink);
            return;
        }

        entry.RemoteSteamId = transportSteamId;
        entry.Authenticated = true;
        if (!entry.ConnectedNotified)
        {
            entry.ConnectedNotified = true;
            sink.OnPeerConnected(entry.PeerId, transportSteamId.ToAccountId());
        }
    }

    private void RejectPeerWithError(PeerEntry entry, DisconnectReason reason, string detail, INetEventSink sink)
    {
        _peersById.Remove(entry.PeerId);
        _peersByConnection.Remove(entry.Connection.Handle);
        if (IsServer && entry.Authenticated && entry.RemoteSteamId.IsValid)
        {
            _steam.EndAuthSession(entry.RemoteSteamId);
        }

        _steam.CloseConnection(
            entry.Connection,
            MapDisconnectReasonToSteamCode(reason),
            detail,
            enableLinger: false);

        if (entry.ConnectedNotified)
        {
            sink.OnPeerDisconnected(entry.PeerId, reason, detail);
        }
    }

    private void CleanupClientStartFailure()
    {
        if (_pollGroup.IsValid)
        {
            _steam.DestroyPollGroup(_pollGroup);
            _pollGroup = SteamPollGroup.Invalid;
        }
    }

    private static string FormatAccountId(SteamId64 steamId, PeerId peerId)
    {
        return steamId.IsValid ? steamId.ToAccountId() : $"steam:peer:{peerId}";
    }

    private void SweepExpiredPendingPeers(INetEventSink sink)
    {
        if (!IsServer || !RequireAuthTicket || PendingAuthTimeoutSeconds <= 0.0 || _peersById.Count == 0)
        {
            return;
        }

        var nowTicks = Stopwatch.GetTimestamp();
        List<PeerEntry>? expired = null;
        foreach (var entry in _peersById.Values)
        {
            if (!entry.Authenticated &&
                Stopwatch.GetElapsedTime(entry.AcceptedTimestamp, nowTicks).TotalSeconds >= PendingAuthTimeoutSeconds)
            {
                expired ??= new List<PeerEntry>();
                expired.Add(entry);
            }
        }

        if (expired is not null)
        {
            for (var i = 0; i < expired.Count; i++)
            {
                RejectPeerWithError(expired[i], DisconnectReason.AuthFailed, "Steam auth ticket timed out", sink);
            }
        }
    }

    private void DrainRevokedAuthTickets(INetEventSink sink)
    {
        _authValidationScratch.Clear();
        _steam.DrainAuthTicketValidationEvents(_authValidationScratch);
        for (var i = 0; i < _authValidationScratch.Count; i++)
        {
            var ev = _authValidationScratch[i];
            if (ev.Response == SteamAuthSessionResponse.Ok || !ev.SteamId.IsValid)
            {
                continue;
            }

            List<PeerEntry>? revoked = null;
            foreach (var entry in _peersById.Values)
            {
                if (entry.RemoteSteamId == ev.SteamId)
                {
                    revoked ??= new List<PeerEntry>();
                    revoked.Add(entry);
                }
            }

            if (revoked is not null)
            {
                for (var r = 0; r < revoked.Count; r++)
                {
                    RejectPeerWithError(revoked[r], DisconnectReason.AuthFailed, $"Steam auth ticket revoked: {ev.Response}", sink);
                }
            }
        }
    }

    private sealed class PeerEntry(PeerId peerId, SteamNetConnection connection, SteamId64 remoteSteamId)
    {
        public PeerId PeerId { get; } = peerId;
        public SteamNetConnection Connection { get; } = connection;
        public SteamId64 RemoteSteamId { get; set; } = remoteSteamId;
        public long AcceptedTimestamp { get; } = Stopwatch.GetTimestamp();
        public bool Authenticated { get; set; }
        public bool ConnectedNotified { get; set; }
    }
}
