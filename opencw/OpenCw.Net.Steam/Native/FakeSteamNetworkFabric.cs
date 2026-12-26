using System.Buffers.Binary;

namespace OpenCommonwealth.Net.Steam;

public sealed class FakeSteamNetworkFabric
{
    private const uint TicketMagic = 0x47455354u;
    private const int TicketByteLength = 32;

    private readonly object _gate = new();
    private readonly Dictionary<SteamId64, PeerRecord> _peers = new();
    private readonly Dictionary<uint, ListenSocketRecord> _listenSockets = new();
    private readonly Dictionary<uint, ConnectionRecord> _connections = new();
    private readonly Dictionary<uint, PollGroupRecord> _pollGroups = new();
    private readonly Dictionary<ulong, LobbyRecord> _lobbies = new();
    private readonly Dictionary<uint, AuthTicketRecord> _tickets = new();
    private readonly HashSet<(SteamId64 Verifier, SteamId64 Client)> _activeAuthSessions = new();
    private readonly HashSet<(SteamId64 A, SteamId64 B)> _friendships = new();
    private readonly Dictionary<SteamId64, GameServerRecord> _gameServers = new();

    private uint _nextListenSocket = 100u;
    private uint _nextConnection = 1000u;
    private uint _nextPollGroup = 500u;
    private uint _nextTicketHandle = 9000u;
    private ulong _nextLobbyId = 109775241000000001UL;
    private long _nextMessageSequence = 1L;
    private long _clockUs = 1_000_000L;

    public int SimulatedPingMs { get; set; } = 24;

    public bool EnforceFriendList { get; set; }

    public FakeSteamNativeApi CreatePeer(ulong steamId, string personaName, uint appId = 480u)
    {
        return new FakeSteamNativeApi(this, new SteamId64(steamId), personaName, appId);
    }

    public void RegisterFriendship(SteamId64 a, SteamId64 b)
    {
        lock (_gate)
        {
            _friendships.Add((a, b));
            _friendships.Add((b, a));
        }
    }

    public void SimulatePeerProblem(SteamId64 peerId, int endReason, string debugMessage = "Simulated network drop")
    {
        lock (_gate)
        {
            var peerConnections = new List<ConnectionRecord>();
            foreach (var conn in _connections.Values)
            {
                if (conn.Owner == peerId && conn.State != SteamConnectionState.None)
                {
                    peerConnections.Add(conn);
                }
            }

            foreach (var conn in peerConnections)
            {
                CloseConnectionInternal(conn, endReason, debugMessage, SteamConnectionState.ProblemDetectedLocally);
            }
        }
    }

    public IReadOnlyList<SteamGameServerAdvertisement> GetAdvertisedGameServers()
    {
        lock (_gate)
        {
            var list = new List<SteamGameServerAdvertisement>(_gameServers.Count);
            foreach (var rec in _gameServers.Values)
            {
                list.Add(new SteamGameServerAdvertisement(
                    rec.ServerSteamId,
                    rec.Config,
                    rec.IsActive,
                    rec.CurrentPlayers,
                    rec.MapName,
                    rec.ServerTags,
                    new Dictionary<string, string>(rec.KeyValues, StringComparer.Ordinal)));
            }

            return list;
        }
    }

    internal void RegisterPeer(SteamId64 steamId, string personaName, uint appId)
    {
        lock (_gate)
        {
            if (!_peers.TryGetValue(steamId, out var rec))
            {
                rec = new PeerRecord(steamId, personaName, appId);
                _peers[steamId] = rec;
            }
            else
            {
                rec.PersonaName = personaName;
                rec.AppId = appId;
            }
        }
    }

    internal void UnregisterPeer(SteamId64 steamId)
    {
        lock (_gate)
        {
            var socketsToClose = new List<uint>();
            foreach (var kvp in _listenSockets)
            {
                if (kvp.Value.Owner == steamId)
                {
                    socketsToClose.Add(kvp.Key);
                }
            }

            foreach (var id in socketsToClose)
            {
                _listenSockets.Remove(id);
            }

            var connsToClose = new List<ConnectionRecord>();
            foreach (var conn in _connections.Values)
            {
                if (conn.Owner == steamId)
                {
                    connsToClose.Add(conn);
                }
            }

            foreach (var conn in connsToClose)
            {
                CloseConnectionInternal(conn, 1000, "Peer shutdown", SteamConnectionState.ClosedByPeer);
            }

            var lobbiesToLeave = new List<ulong>();
            foreach (var lobby in _lobbies.Values)
            {
                if (lobby.Members.Contains(steamId))
                {
                    lobbiesToLeave.Add(lobby.LobbyId);
                }
            }

            foreach (var lobbyId in lobbiesToLeave)
            {
                LeaveLobbyInternal(steamId, lobbyId);
            }

            _gameServers.Remove(steamId);
        }
    }

    internal SteamListenSocket CreateListenSocketP2P(SteamId64 owner, int localVirtualPort)
    {
        lock (_gate)
        {
            var handle = _nextListenSocket++;
            _listenSockets[handle] = new ListenSocketRecord(
                handle,
                owner,
                isIp: false,
                virtualPort: localVirtualPort,
                bindIp: string.Empty,
                ipPort: 0);
            return new SteamListenSocket(handle);
        }
    }

    internal SteamListenSocket CreateListenSocketIP(SteamId64 owner, string bindIp, ushort port)
    {
        lock (_gate)
        {
            var handle = _nextListenSocket++;
            _listenSockets[handle] = new ListenSocketRecord(
                handle,
                owner,
                isIp: true,
                virtualPort: 0,
                bindIp: string.IsNullOrWhiteSpace(bindIp) ? "0.0.0.0" : bindIp,
                ipPort: port);
            return new SteamListenSocket(handle);
        }
    }

    internal bool CloseListenSocket(SteamId64 owner, SteamListenSocket socket)
    {
        lock (_gate)
        {
            if (!_listenSockets.TryGetValue(socket.Handle, out var rec) || rec.Owner != owner)
            {
                return false;
            }

            _listenSockets.Remove(socket.Handle);
            return true;
        }
    }

    internal SteamNetConnection ConnectP2P(SteamId64 clientSteamId, SteamId64 remoteSteamId, int remoteVirtualPort)
    {
        lock (_gate)
        {
            ListenSocketRecord? targetSocket = null;
            foreach (var sock in _listenSockets.Values)
            {
                if (!sock.IsIp && sock.Owner == remoteSteamId && sock.VirtualPort == remoteVirtualPort)
                {
                    targetSocket = sock;
                    break;
                }
            }

            return EstablishConnectionPairLocked(clientSteamId, remoteSteamId, targetSocket, "No P2P listen socket found");
        }
    }

    internal SteamNetConnection ConnectByIPAddress(SteamId64 clientSteamId, string ipAddress, ushort port)
    {
        lock (_gate)
        {
            ListenSocketRecord? targetSocket = null;
            var normalizedIp = string.IsNullOrWhiteSpace(ipAddress) ? "127.0.0.1" : ipAddress.Trim();
            foreach (var sock in _listenSockets.Values)
            {
                if (!sock.IsIp || sock.IpPort != port)
                {
                    continue;
                }

                if (string.Equals(sock.BindIp, "0.0.0.0", StringComparison.Ordinal) ||
                    string.Equals(sock.BindIp, "::", StringComparison.Ordinal) ||
                    string.Equals(sock.BindIp, normalizedIp, StringComparison.OrdinalIgnoreCase))
                {
                    targetSocket = sock;
                    break;
                }
            }

            var remoteId = targetSocket?.Owner ?? SteamId64.Invalid;
            return EstablishConnectionPairLocked(clientSteamId, remoteId, targetSocket, "No IP listen socket bound at endpoint");
        }
    }

    internal bool AcceptConnection(SteamId64 owner, SteamNetConnection connection)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection.Handle, out var serverConn) ||
                serverConn.Owner != owner ||
                serverConn.State != SteamConnectionState.Connecting)
            {
                return false;
            }

            var oldServerState = serverConn.State;
            serverConn.State = SteamConnectionState.Connected;
            EnqueueStatusEventLocked(
                serverConn.Owner,
                new SteamConnectionStatusEvent(
                    new SteamNetConnection(serverConn.Handle),
                    new SteamListenSocket(serverConn.ListenSocketHandle),
                    serverConn.RemoteSteamId,
                    oldServerState,
                    SteamConnectionState.Connected,
                    0,
                    string.Empty));

            if (serverConn.PeerConnectionHandle != 0u &&
                _connections.TryGetValue(serverConn.PeerConnectionHandle, out var clientConn) &&
                clientConn.State == SteamConnectionState.Connecting)
            {
                var oldClientState = clientConn.State;
                clientConn.State = SteamConnectionState.Connected;
                EnqueueStatusEventLocked(
                    clientConn.Owner,
                    new SteamConnectionStatusEvent(
                        new SteamNetConnection(clientConn.Handle),
                        SteamListenSocket.Invalid,
                        clientConn.RemoteSteamId,
                        oldClientState,
                        SteamConnectionState.Connected,
                        0,
                        string.Empty));
            }

            return true;
        }
    }

    internal bool CloseConnection(SteamId64 owner, SteamNetConnection connection, int reason, string debugMessage)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection.Handle, out var conn) || conn.Owner != owner)
            {
                return false;
            }

            CloseConnectionInternal(conn, reason, debugMessage, SteamConnectionState.ClosedByPeer);
            return true;
        }
    }

    internal SteamPollGroup CreatePollGroup(SteamId64 owner)
    {
        lock (_gate)
        {
            var handle = _nextPollGroup++;
            _pollGroups[handle] = new PollGroupRecord(handle, owner);
            return new SteamPollGroup(handle);
        }
    }

    internal bool DestroyPollGroup(SteamId64 owner, SteamPollGroup pollGroup)
    {
        lock (_gate)
        {
            if (!_pollGroups.TryGetValue(pollGroup.Handle, out var group) || group.Owner != owner)
            {
                return false;
            }

            foreach (var conn in _connections.Values)
            {
                if (conn.PollGroupHandle == pollGroup.Handle)
                {
                    conn.PollGroupHandle = 0u;
                }
            }

            _pollGroups.Remove(pollGroup.Handle);
            return true;
        }
    }

    internal bool SetConnectionPollGroup(SteamId64 owner, SteamNetConnection connection, SteamPollGroup pollGroup)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection.Handle, out var conn) || conn.Owner != owner)
            {
                return false;
            }

            if (pollGroup.IsValid && (!_pollGroups.TryGetValue(pollGroup.Handle, out var group) || group.Owner != owner))
            {
                return false;
            }

            conn.PollGroupHandle = pollGroup.Handle;
            return true;
        }
    }

    internal bool SendMessageToConnection(
        SteamId64 owner,
        SteamNetConnection connection,
        ReadOnlySpan<byte> payload,
        SteamSendFlags sendFlags,
        int channel)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection.Handle, out var localConn) ||
                localConn.Owner != owner ||
                localConn.State != SteamConnectionState.Connected ||
                payload.IsEmpty)
            {
                return false;
            }

            if (localConn.PeerConnectionHandle == 0u ||
                !_connections.TryGetValue(localConn.PeerConnectionHandle, out var remoteConn) ||
                remoteConn.State != SteamConnectionState.Connected)
            {
                return false;
            }

            _ = sendFlags;
            var copy = payload.ToArray();
            _clockUs += 100L;
            var seq = _nextMessageSequence++;
            remoteConn.Inbox.Enqueue(new QueuedMessage(
                seq,
                new SteamReceivedMessage(
                    new SteamNetConnection(remoteConn.Handle),
                    owner,
                    copy,
                    channel,
                    _clockUs)));
            return true;
        }
    }

    internal int ReceiveMessagesOnPollGroup(
        SteamId64 owner,
        SteamPollGroup pollGroup,
        List<SteamReceivedMessage> destination,
        int maxMessages)
    {
        lock (_gate)
        {
            if (!pollGroup.IsValid ||
                !_pollGroups.TryGetValue(pollGroup.Handle, out var group) ||
                group.Owner != owner ||
                maxMessages <= 0)
            {
                return 0;
            }

            var added = 0;
            while (added < maxMessages)
            {
                ConnectionRecord? earliestConn = null;
                long earliestSeq = long.MaxValue;
                foreach (var conn in _connections.Values)
                {
                    if (conn.Owner != owner || conn.PollGroupHandle != pollGroup.Handle || conn.Inbox.Count == 0)
                    {
                        continue;
                    }

                    var peek = conn.Inbox.Peek();
                    if (peek.Sequence < earliestSeq)
                    {
                        earliestSeq = peek.Sequence;
                        earliestConn = conn;
                    }
                }

                if (earliestConn == null)
                {
                    break;
                }

                destination.Add(earliestConn.Inbox.Dequeue().Message);
                added++;
            }

            return added;
        }
    }

    internal bool GetConnectionRealTimeStatus(
        SteamId64 owner,
        SteamNetConnection connection,
        out SteamConnectionRealTimeStatus status)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connection.Handle, out var conn) || conn.Owner != owner)
            {
                status = default;
                return false;
            }

            status = new SteamConnectionRealTimeStatus(
                conn.State,
                conn.State == SteamConnectionState.Connected ? SimulatedPingMs : -1,
                conn.State == SteamConnectionState.Connected ? 1.0f : 0.0f,
                conn.State == SteamConnectionState.Connected ? 1.0f : 0.0f,
                20.0f,
                20.0f,
                0,
                0);
            return true;
        }
    }

    internal void DrainConnectionStatusEvents(SteamId64 owner, List<SteamConnectionStatusEvent> destination)
    {
        lock (_gate)
        {
            if (!_peers.TryGetValue(owner, out var peer) || peer.StatusEvents.Count == 0)
            {
                return;
            }

            destination.AddRange(peer.StatusEvents);
            peer.StatusEvents.Clear();
        }
    }

    internal SteamLobbyId CreateLobby(SteamId64 owner, SteamLobbyPrivacy privacy, int maxMembers)
    {
        lock (_gate)
        {
            if (maxMembers <= 0)
            {
                return SteamLobbyId.Invalid;
            }

            var id = _nextLobbyId++;
            var lobby = new LobbyRecord(id, owner, privacy, maxMembers);
            lobby.Members.Add(owner);
            _lobbies[id] = lobby;
            return new SteamLobbyId(id);
        }
    }

    internal void RecordLobbyInvite(SteamId64 inviter, SteamLobbyId lobbyId, SteamId64? invitee = null)
    {
        lock (_gate)
        {
            if (!_lobbies.TryGetValue(lobbyId.Value, out var lobby))
            {
                return;
            }

            if (lobby.Members.Contains(inviter))
            {
                lobby.InviteOpened = true;
                if (invitee.HasValue && invitee.Value.IsValid)
                {
                    lobby.InvitedPeers.Add(invitee.Value);
                }
            }
        }
    }

    internal bool JoinLobby(SteamId64 peer, SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            if (!_lobbies.TryGetValue(lobbyId.Value, out var lobby))
            {
                return false;
            }

            if (lobby.Members.Contains(peer))
            {
                return true;
            }

            if (lobby.Members.Count >= lobby.MaxMembers)
            {
                return false;
            }

            if (lobby.Privacy == SteamLobbyPrivacy.Private &&
                !lobby.InviteOpened &&
                !lobby.InvitedPeers.Contains(peer))
            {
                return false;
            }

            if (lobby.Privacy == SteamLobbyPrivacy.FriendsOnly &&
                EnforceFriendList &&
                !_friendships.Contains((lobby.Owner, peer)) &&
                !lobby.InvitedPeers.Contains(peer))
            {
                return false;
            }

            lobby.Members.Add(peer);
            return true;
        }
    }

    internal void LeaveLobby(SteamId64 peer, SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            LeaveLobbyInternal(peer, lobbyId.Value);
        }
    }

    internal bool SetLobbyData(SteamId64 caller, SteamLobbyId lobbyId, string key, string value)
    {
        lock (_gate)
        {
            if (!_lobbies.TryGetValue(lobbyId.Value, out var lobby) || lobby.Owner != caller || string.IsNullOrEmpty(key))
            {
                return false;
            }

            lobby.Metadata[key] = value ?? string.Empty;
            return true;
        }
    }

    internal string GetLobbyData(SteamLobbyId lobbyId, string key)
    {
        lock (_gate)
        {
            if (!_lobbies.TryGetValue(lobbyId.Value, out var lobby) || string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            return lobby.Metadata.TryGetValue(key, out var val) ? val : string.Empty;
        }
    }

    internal IReadOnlyDictionary<string, string> GetAllLobbyData(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            if (!_lobbies.TryGetValue(lobbyId.Value, out var lobby))
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            return new Dictionary<string, string>(lobby.Metadata, StringComparer.Ordinal);
        }
    }

    internal IReadOnlyList<SteamLobbyInfo> RequestLobbyList(IReadOnlyDictionary<string, string>? stringFilters)
    {
        lock (_gate)
        {
            var results = new List<SteamLobbyInfo>();
            foreach (var lobby in _lobbies.Values)
            {
                if (lobby.Privacy != SteamLobbyPrivacy.Public)
                {
                    continue;
                }

                if (stringFilters != null && !MatchesFilters(lobby.Metadata, stringFilters))
                {
                    continue;
                }

                results.Add(ToLobbyInfo(lobby));
            }

            return results;
        }
    }

    internal SteamId64 GetLobbyOwner(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            return _lobbies.TryGetValue(lobbyId.Value, out var lobby) ? lobby.Owner : SteamId64.Invalid;
        }
    }

    internal int GetNumLobbyMembers(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            return _lobbies.TryGetValue(lobbyId.Value, out var lobby) ? lobby.Members.Count : 0;
        }
    }

    internal bool TryGetLobbyInfo(SteamLobbyId lobbyId, out SteamLobbyInfo info)
    {
        lock (_gate)
        {
            if (!_lobbies.TryGetValue(lobbyId.Value, out var lobby))
            {
                info = new SteamLobbyInfo(
                    SteamLobbyId.Invalid,
                    SteamId64.Invalid,
                    SteamLobbyPrivacy.Private,
                    0,
                    0,
                    new Dictionary<string, string>(StringComparer.Ordinal));
                return false;
            }

            info = ToLobbyInfo(lobby);
            return true;
        }
    }

    internal SteamAuthTicket IssueAuthTicket(SteamId64 issuer, uint appId, SteamId64 targetIdentity)
    {
        lock (_gate)
        {
            var handle = _nextTicketHandle++;
            var bytes = new byte[TicketByteLength];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), TicketMagic);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), appId);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8, 8), issuer.Value);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16, 8), targetIdentity.Value);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24, 4), handle);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28, 4), appId ^ handle ^ 0x5A3C9611u);

            _tickets[handle] = new AuthTicketRecord(handle, issuer, appId, targetIdentity, bytes);
            return new SteamAuthTicket(new SteamAuthTicketHandle(handle), (byte[])bytes.Clone());
        }
    }

    internal void CancelAuthTicket(SteamId64 issuer, SteamAuthTicketHandle handle)
    {
        lock (_gate)
        {
            if (_tickets.TryGetValue(handle.Value, out var rec) && rec.Issuer == issuer)
            {
                rec.Cancelled = true;
            }
        }
    }

    internal SteamAuthBeginResult BeginAuthSession(
        SteamId64 verifier,
        uint verifierAppId,
        ReadOnlySpan<byte> ticket,
        SteamId64 claimedSteamId)
    {
        lock (_gate)
        {
            if (ticket.Length != TicketByteLength || !claimedSteamId.IsValid)
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            var magic = BinaryPrimitives.ReadUInt32LittleEndian(ticket[0..4]);
            if (magic != TicketMagic)
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            var appId = BinaryPrimitives.ReadUInt32LittleEndian(ticket[4..8]);
            var issuer = new SteamId64(BinaryPrimitives.ReadUInt64LittleEndian(ticket[8..16]));
            var handle = BinaryPrimitives.ReadUInt32LittleEndian(ticket[24..28]);
            var check = BinaryPrimitives.ReadUInt32LittleEndian(ticket[28..32]);

            if (check != (appId ^ handle ^ 0x5A3C9611u))
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            if (!_tickets.TryGetValue(handle, out var record))
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            if (record.Cancelled)
            {
                return SteamAuthBeginResult.ExpiredTicket;
            }

            if (!ticket.SequenceEqual(record.Bytes))
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            if (issuer != claimedSteamId || record.Issuer != claimedSteamId)
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            if (record.TargetIdentity.IsValid && record.TargetIdentity != verifier)
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            if (appId != verifierAppId)
            {
                return SteamAuthBeginResult.GameMismatch;
            }

            if (!_activeAuthSessions.Add((verifier, claimedSteamId)))
            {
                return SteamAuthBeginResult.DuplicateRequest;
            }

            return SteamAuthBeginResult.Ok;
        }
    }

    internal void EndAuthSession(SteamId64 verifier, SteamId64 steamId)
    {
        lock (_gate)
        {
            _activeAuthSessions.Remove((verifier, steamId));
        }
    }

    internal void RegisterGameServer(SteamId64 serverSteamId, SteamGameServerConfig config)
    {
        lock (_gate)
        {
            _gameServers[serverSteamId] = new GameServerRecord(serverSteamId, config);
        }
    }

    internal void UnregisterGameServer(SteamId64 serverSteamId)
    {
        lock (_gate)
        {
            _gameServers.Remove(serverSteamId);
        }
    }

    internal void AdvertiseGameServer(
        SteamId64 serverSteamId,
        bool active,
        int currentPlayers,
        string mapName,
        string serverTags)
    {
        lock (_gate)
        {
            if (!_gameServers.TryGetValue(serverSteamId, out var rec))
            {
                return;
            }

            rec.IsActive = active;
            rec.CurrentPlayers = currentPlayers;
            rec.MapName = mapName ?? string.Empty;
            rec.ServerTags = serverTags ?? string.Empty;
        }
    }

    internal void SetGameServerKeyValue(SteamId64 serverSteamId, string key, string value)
    {
        lock (_gate)
        {
            if (!_gameServers.TryGetValue(serverSteamId, out var rec) || string.IsNullOrEmpty(key))
            {
                return;
            }

            rec.KeyValues[key] = value ?? string.Empty;
        }
    }

    private SteamNetConnection EstablishConnectionPairLocked(
        SteamId64 clientSteamId,
        SteamId64 remoteSteamId,
        ListenSocketRecord? targetSocket,
        string failureMessage)
    {
        var clientHandle = _nextConnection++;
        var clientConn = new ConnectionRecord(
            clientHandle,
            clientSteamId,
            remoteSteamId,
            listenSocketHandle: 0u,
            peerConnectionHandle: 0u,
            SteamConnectionState.Connecting);
        _connections[clientHandle] = clientConn;

        if (targetSocket == null)
        {
            clientConn.State = SteamConnectionState.ProblemDetectedLocally;
            EnqueueStatusEventLocked(
                clientSteamId,
                new SteamConnectionStatusEvent(
                    new SteamNetConnection(clientHandle),
                    SteamListenSocket.Invalid,
                    remoteSteamId,
                    SteamConnectionState.Connecting,
                    SteamConnectionState.ProblemDetectedLocally,
                    5003,
                    failureMessage));
            return new SteamNetConnection(clientHandle);
        }

        var serverHandle = _nextConnection++;
        var serverConn = new ConnectionRecord(
            serverHandle,
            targetSocket.Owner,
            clientSteamId,
            listenSocketHandle: targetSocket.Handle,
            peerConnectionHandle: clientHandle,
            SteamConnectionState.Connecting);
        clientConn.PeerConnectionHandle = serverHandle;
        clientConn.RemoteSteamId = targetSocket.Owner;
        _connections[serverHandle] = serverConn;

        EnqueueStatusEventLocked(
            targetSocket.Owner,
            new SteamConnectionStatusEvent(
                new SteamNetConnection(serverHandle),
                new SteamListenSocket(targetSocket.Handle),
                clientSteamId,
                SteamConnectionState.None,
                SteamConnectionState.Connecting,
                0,
                string.Empty));

        return new SteamNetConnection(clientHandle);
    }

    private void CloseConnectionInternal(
        ConnectionRecord conn,
        int reason,
        string debugMessage,
        SteamConnectionState remoteTerminalState)
    {
        var peerHandle = conn.PeerConnectionHandle;
        conn.State = SteamConnectionState.None;
        conn.PeerConnectionHandle = 0u;
        conn.PollGroupHandle = 0u;
        conn.Inbox.Clear();
        _connections.Remove(conn.Handle);

        if (peerHandle != 0u && _connections.TryGetValue(peerHandle, out var peerConn))
        {
            var oldPeerState = peerConn.State;
            peerConn.State = remoteTerminalState;
            peerConn.PeerConnectionHandle = 0u;
            EnqueueStatusEventLocked(
                peerConn.Owner,
                new SteamConnectionStatusEvent(
                    new SteamNetConnection(peerConn.Handle),
                    new SteamListenSocket(peerConn.ListenSocketHandle),
                    peerConn.RemoteSteamId,
                    oldPeerState,
                    remoteTerminalState,
                    reason,
                    debugMessage ?? string.Empty));
        }
    }

    private void LeaveLobbyInternal(SteamId64 peer, ulong lobbyId)
    {
        if (!_lobbies.TryGetValue(lobbyId, out var lobby))
        {
            return;
        }

        lobby.Members.Remove(peer);
        if (lobby.Members.Count == 0)
        {
            _lobbies.Remove(lobbyId);
            return;
        }

        if (lobby.Owner == peer)
        {
            lobby.Owner = lobby.Members[0];
        }
    }

    private void EnqueueStatusEventLocked(SteamId64 recipient, SteamConnectionStatusEvent statusEvent)
    {
        if (_peers.TryGetValue(recipient, out var peer))
        {
            peer.StatusEvents.Add(statusEvent);
        }
    }

    private static bool MatchesFilters(
        Dictionary<string, string> metadata,
        IReadOnlyDictionary<string, string> filters)
    {
        foreach (var kvp in filters)
        {
            if (!metadata.TryGetValue(kvp.Key, out var actual) ||
                !string.Equals(actual, kvp.Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static SteamLobbyInfo ToLobbyInfo(LobbyRecord lobby)
    {
        return new SteamLobbyInfo(
            new SteamLobbyId(lobby.LobbyId),
            lobby.Owner,
            lobby.Privacy,
            lobby.MaxMembers,
            lobby.Members.Count,
            new Dictionary<string, string>(lobby.Metadata, StringComparer.Ordinal));
    }

    private sealed class PeerRecord(SteamId64 steamId, string personaName, uint appId)
    {
        public SteamId64 SteamId { get; } = steamId;
        public string PersonaName { get; set; } = personaName;
        public uint AppId { get; set; } = appId;
        public List<SteamConnectionStatusEvent> StatusEvents { get; } = new();
    }

    private sealed class ListenSocketRecord(
        uint handle,
        SteamId64 owner,
        bool isIp,
        int virtualPort,
        string bindIp,
        ushort ipPort)
    {
        public uint Handle { get; } = handle;
        public SteamId64 Owner { get; } = owner;
        public bool IsIp { get; } = isIp;
        public int VirtualPort { get; } = virtualPort;
        public string BindIp { get; } = bindIp;
        public ushort IpPort { get; } = ipPort;
    }

    private sealed class ConnectionRecord(
        uint handle,
        SteamId64 owner,
        SteamId64 remoteSteamId,
        uint listenSocketHandle,
        uint peerConnectionHandle,
        SteamConnectionState state)
    {
        public uint Handle { get; } = handle;
        public SteamId64 Owner { get; } = owner;
        public SteamId64 RemoteSteamId { get; set; } = remoteSteamId;
        public uint ListenSocketHandle { get; } = listenSocketHandle;
        public uint PeerConnectionHandle { get; set; } = peerConnectionHandle;
        public uint PollGroupHandle { get; set; }
        public SteamConnectionState State { get; set; } = state;
        public Queue<QueuedMessage> Inbox { get; } = new();
    }

    private sealed class PollGroupRecord(uint handle, SteamId64 owner)
    {
        public uint Handle { get; } = handle;
        public SteamId64 Owner { get; } = owner;
    }

    private sealed class LobbyRecord(ulong lobbyId, SteamId64 owner, SteamLobbyPrivacy privacy, int maxMembers)
    {
        public ulong LobbyId { get; } = lobbyId;
        public SteamId64 Owner { get; set; } = owner;
        public SteamLobbyPrivacy Privacy { get; } = privacy;
        public int MaxMembers { get; } = maxMembers;
        public bool InviteOpened { get; set; }
        public List<SteamId64> Members { get; } = new();
        public HashSet<SteamId64> InvitedPeers { get; } = new();
        public Dictionary<string, string> Metadata { get; } = new(StringComparer.Ordinal);
    }

    private sealed class AuthTicketRecord(
        uint handle,
        SteamId64 issuer,
        uint appId,
        SteamId64 targetIdentity,
        byte[] bytes)
    {
        public uint Handle { get; } = handle;
        public SteamId64 Issuer { get; } = issuer;
        public uint AppId { get; } = appId;
        public SteamId64 TargetIdentity { get; } = targetIdentity;
        public byte[] Bytes { get; } = bytes;
        public bool Cancelled { get; set; }
    }

    private sealed class GameServerRecord(SteamId64 serverSteamId, SteamGameServerConfig config)
    {
        public SteamId64 ServerSteamId { get; } = serverSteamId;
        public SteamGameServerConfig Config { get; } = config;
        public bool IsActive { get; set; }
        public int CurrentPlayers { get; set; }
        public string MapName { get; set; } = config.MapName;
        public string ServerTags { get; set; } = string.Empty;
        public Dictionary<string, string> KeyValues { get; } = new(StringComparer.Ordinal);
    }

    private readonly record struct QueuedMessage(long Sequence, SteamReceivedMessage Message);
}
