using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.Net.Steam;

public sealed unsafe class SteamFlatNativeApi : ISteamNativeApi
{
    public const uint SpacewarDevAppId = 480u;
    private const int MaxAuthTicketBytes = 1024;
    private const int MaxReceiveBatch = 64;
    private const int CallbackIdValidateAuthTicketResponse = 143;
    private const int CallbackIdLobbyJoinRequested = 333;
    private const int CallbackIdLobbyEnter = 504;
    private const int CallbackIdLobbyMatchList = 510;
    private const int CallbackIdLobbyCreated = 513;
    private const int CallbackIdNetConnectionStatusChanged = 1221;
    private const int LobbyComparisonEqual = 0;
    private const int DefaultApiCallTimeoutMs = 5000;
    private const int ApiCallPollIntervalMs = 5;
    private const string GameServerInterfaceVersions = "SteamGameServer015\0SteamNetworkingSockets012\0";

    private readonly object _gate = new();
    private readonly SteamFlatBindings _api = new();
    private readonly string? _searchDirectory;
    private readonly bool _allowDevAppIdFallback;
    private readonly List<SteamConnectionStatusEvent> _statusEvents = new();
    private readonly List<SteamLobbyJoinRequestedEvent> _lobbyJoinRequests = new();
    private readonly List<SteamAuthTicketValidationEvent> _authValidationEvents = new();
    private readonly Dictionary<uint, SteamConnectionState> _trackedStates = new();
    private readonly Dictionary<uint, SteamId64> _trackedPeers = new();
    private readonly Dictionary<string, string> _gameServerKeyValues = new(StringComparer.Ordinal);

    private bool _disposed;
    private bool _isAvailable;
    private bool _isInitialized;
    private bool _isGameServerInitialized;
    private bool _gameServerLoggedOn;
    private bool _manualDispatchReady;
    private uint _activeAppId;

    private nint _steamUser;
    private nint _steamFriends;
    private nint _steamMatchmaking;
    private nint _steamUtils;
    private nint _steamNetworkingSockets;
    private nint _steamGameServer;
    private nint _steamGameServerSockets;

    public SteamFlatNativeApi(string? searchDirectory = null, bool allowDevAppIdFallback = true)
    {
        _searchDirectory = searchDirectory;
        _allowDevAppIdFallback = allowDevAppIdFallback;
        _isAvailable = _api.TryLoad(_searchDirectory);
    }

    public bool IsAvailable { get { lock (_gate) { return !_disposed && _isAvailable; } } }

    public bool IsInitialized { get { lock (_gate) { return !_disposed && _isInitialized; } } }

    public bool IsOverlayEnabled { get { lock (_gate) { return !_disposed && _isInitialized && _steamUtils != 0 && _api.IsOverlayEnabled != null && _api.IsOverlayEnabled(_steamUtils) != 0; } } }

    public bool IsGameServerInitialized { get { lock (_gate) { return !_disposed && _isGameServerInitialized; } } }

    public uint ActiveAppId { get { lock (_gate) { return _activeAppId; } } }

    public SteamId64 LocalSteamId
    {
        get
        {
            lock (_gate)
            {
                if (_isInitialized && _steamUser != 0 && _api.GetSteamId != null)
                {
                    return new SteamId64(_api.GetSteamId(_steamUser));
                }

                if (_isGameServerInitialized && _steamGameServer != 0 && _api.GameServerGetSteamId != null)
                {
                    return new SteamId64(_api.GameServerGetSteamId(_steamGameServer));
                }

                return SteamId64.Invalid;
            }
        }
    }

    public string PersonaName
    {
        get
        {
            lock (_gate)
            {
                if (!_isInitialized || _steamFriends == 0 || _api.GetPersonaName == null)
                {
                    return string.Empty;
                }

                var ptr = _api.GetPersonaName(_steamFriends);
                return ptr == null ? string.Empty : (Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty);
            }
        }
    }

    public bool Initialize(uint appId = SpacewarDevAppId)
    {
        lock (_gate)
        {
            if (_disposed || !_isAvailable)
            {
                return false;
            }

            if (_isInitialized)
            {
                return true;
            }

            var resolvedAppId = appId == 0u ? SpacewarDevAppId : appId;
            if (_allowDevAppIdFallback)
            {
                EnsureDevAppIdFile(resolvedAppId, _searchDirectory);
            }

            var ok = false;
            if (_api.InitFlat != null)
            {
                var errBuf = stackalloc byte[1024];
                ok = _api.InitFlat(errBuf) == 0;
            }
            else if (_api.InitLegacy != null)
            {
                ok = _api.InitLegacy() != 0;
            }

            if (!ok)
            {
                return false;
            }

            _isInitialized = true;
            _activeAppId = resolvedAppId;
            EnsureManualDispatchInitializedLocked();
            ResolveClientAccessors();
            return true;
        }
    }

    public void Shutdown()
    {
        lock (_gate)
        {
            if (!_isInitialized)
            {
                return;
            }

            if (_api.Shutdown != null)
            {
                _api.Shutdown();
            }

            _isInitialized = false;
            _steamUser = 0;
            _steamFriends = 0;
            _steamMatchmaking = 0;
            _steamUtils = 0;
            _steamNetworkingSockets = 0;
            _trackedStates.Clear();
            _trackedPeers.Clear();
            _statusEvents.Clear();
        }
    }

    public void RunCallbacks()
    {
        lock (_gate)
        {
            if (_disposed || !_isInitialized)
            {
                return;
            }

            PumpCallbacksLocked(isGameServer: false);
        }
    }

    public SteamListenSocket CreateListenSocketP2P(int localVirtualPort)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.CreateListenSocketP2P == null)
            {
                return SteamListenSocket.Invalid;
            }

            return new SteamListenSocket(_api.CreateListenSocketP2P(sockets, localVirtualPort, 0, 0));
        }
    }

    public SteamListenSocket CreateListenSocketIP(string bindIp, ushort port)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.CreateListenSocketIP == null)
            {
                return SteamListenSocket.Invalid;
            }

            var addr = SteamFlatBindings.BuildIpAddr(bindIp, port);
            return new SteamListenSocket(_api.CreateListenSocketIP(sockets, &addr, 0, 0));
        }
    }

    public SteamNetConnection ConnectP2P(SteamId64 remoteSteamId, int remoteVirtualPort)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.ConnectP2P == null || !remoteSteamId.IsValid)
            {
                return SteamNetConnection.Invalid;
            }

            var identity = SteamFlatBindings.BuildSteamIdIdentity(remoteSteamId);
            var handle = _api.ConnectP2P(sockets, &identity, remoteVirtualPort, 0, 0);
            if (handle != 0u)
            {
                _trackedStates[handle] = SteamConnectionState.Connecting;
                _trackedPeers[handle] = remoteSteamId;
            }

            return new SteamNetConnection(handle);
        }
    }

    public SteamNetConnection ConnectByIPAddress(string ipAddress, ushort port)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.ConnectByIPAddress == null)
            {
                return SteamNetConnection.Invalid;
            }

            var addr = SteamFlatBindings.BuildIpAddr(ipAddress, port);
            var handle = _api.ConnectByIPAddress(sockets, &addr, 0, 0);
            if (handle != 0u)
            {
                _trackedStates[handle] = SteamConnectionState.Connecting;
            }

            return new SteamNetConnection(handle);
        }
    }

    public bool AcceptConnection(SteamNetConnection connection)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            return sockets != 0 && _api.AcceptConnection != null && connection.IsValid &&
                   _api.AcceptConnection(sockets, connection.Handle) == 1;
        }
    }

    public bool CloseConnection(SteamNetConnection connection, int reason, string debugMessage, bool enableLinger)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.CloseConnection == null || !connection.IsValid)
            {
                return false;
            }

            var msgPtr = Marshal.StringToCoTaskMemUTF8(debugMessage ?? string.Empty);
            try
            {
                var result = _api.CloseConnection(
                    sockets,
                    connection.Handle,
                    reason,
                    (byte*)msgPtr,
                    enableLinger ? (byte)1 : (byte)0) != 0;
                _trackedStates.Remove(connection.Handle);
                _trackedPeers.Remove(connection.Handle);
                return result;
            }
            finally
            {
                Marshal.FreeCoTaskMem(msgPtr);
            }
        }
    }

    public bool CloseListenSocket(SteamListenSocket socket)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            return sockets != 0 && _api.CloseListenSocket != null && socket.IsValid &&
                   _api.CloseListenSocket(sockets, socket.Handle) != 0;
        }
    }

    public SteamPollGroup CreatePollGroup()
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            return sockets != 0 && _api.CreatePollGroup != null
                ? new SteamPollGroup(_api.CreatePollGroup(sockets))
                : SteamPollGroup.Invalid;
        }
    }

    public bool DestroyPollGroup(SteamPollGroup pollGroup)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            return sockets != 0 && _api.DestroyPollGroup != null && pollGroup.IsValid &&
                   _api.DestroyPollGroup(sockets, pollGroup.Handle) != 0;
        }
    }

    public bool SetConnectionPollGroup(SteamNetConnection connection, SteamPollGroup pollGroup)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            return sockets != 0 && _api.SetConnectionPollGroup != null && connection.IsValid && pollGroup.IsValid &&
                   _api.SetConnectionPollGroup(sockets, connection.Handle, pollGroup.Handle) != 0;
        }
    }

    public bool SendMessageToConnection(
        SteamNetConnection connection,
        ReadOnlySpan<byte> payload,
        SteamSendFlags sendFlags,
        int channel = 0)
    {
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.SendMessageToConnection == null || !connection.IsValid || payload.IsEmpty)
            {
                return false;
            }

            _ = channel;
            fixed (byte* dataPtr = payload)
            {
                long messageNumber = 0;
                return _api.SendMessageToConnection(
                    sockets,
                    connection.Handle,
                    dataPtr,
                    (uint)payload.Length,
                    (int)sendFlags,
                    &messageNumber) == 1;
            }
        }
    }

    public int ReceiveMessagesOnPollGroup(
        SteamPollGroup pollGroup,
        List<SteamReceivedMessage> destination,
        int maxMessages)
    {
        ArgumentNullException.ThrowIfNull(destination);
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.ReceiveMessagesOnPollGroup == null || !pollGroup.IsValid || maxMessages <= 0)
            {
                return 0;
            }

            var batchLimit = Math.Min(maxMessages, MaxReceiveBatch);
            var messagePointers = stackalloc SteamNetworkingMessageNative*[batchLimit];
            var received = _api.ReceiveMessagesOnPollGroup(sockets, pollGroup.Handle, messagePointers, batchLimit);
            if (received <= 0)
            {
                return 0;
            }

            var added = 0;
            for (var i = 0; i < received; i++)
            {
                var msg = messagePointers[i];
                if (msg == null)
                {
                    continue;
                }

                try
                {
                    var length = msg->DataSize;
                    var copy = length > 0 && msg->Data != null ? new byte[length] : Array.Empty<byte>();
                    if (copy.Length > 0)
                    {
                        new ReadOnlySpan<byte>(msg->Data, length).CopyTo(copy);
                    }

                    destination.Add(new SteamReceivedMessage(
                        new SteamNetConnection(msg->Connection),
                        SteamFlatBindings.ExtractSteamId(msg->IdentityPeer),
                        copy,
                        msg->Channel,
                        msg->ReceiveTimeUsec));
                    added++;
                }
                finally
                {
                    if (msg->ReleaseFn != null)
                    {
                        msg->ReleaseFn(msg);
                    }
                }
            }

            return added;
        }
    }

    public bool GetConnectionRealTimeStatus(
        SteamNetConnection connection,
        out SteamConnectionRealTimeStatus status)
    {
        status = default;
        lock (_gate)
        {
            var sockets = ActiveSocketsHandleLocked();
            if (sockets == 0 || _api.GetConnectionRealTimeStatus == null || !connection.IsValid)
            {
                return false;
            }

            SteamNetConnectionRealTimeStatusNative nativeStatus = default;
            if (_api.GetConnectionRealTimeStatus(sockets, connection.Handle, &nativeStatus, 0, 0) != 1)
            {
                return false;
            }

            status = new SteamConnectionRealTimeStatus(
                SteamFlatBindings.MapNativeConnectionState(nativeStatus.State),
                nativeStatus.Ping,
                nativeStatus.ConnectionQualityLocal,
                nativeStatus.ConnectionQualityRemote,
                nativeStatus.OutPacketsPerSec,
                nativeStatus.InPacketsPerSec,
                nativeStatus.PendingUnreliable,
                nativeStatus.PendingReliable);
            return true;
        }
    }

    public void DrainConnectionStatusEvents(List<SteamConnectionStatusEvent> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        lock (_gate)
        {
            if (_statusEvents.Count == 0)
            {
                return;
            }

            destination.AddRange(_statusEvents);
            _statusEvents.Clear();
        }
    }

    public void DrainLobbyJoinRequestedEvents(List<SteamLobbyJoinRequestedEvent> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        lock (_gate)
        {
            if (_lobbyJoinRequests.Count == 0)
            {
                return;
            }

            destination.AddRange(_lobbyJoinRequests);
            _lobbyJoinRequests.Clear();
        }
    }

    public SteamLobbyId CreateLobby(SteamLobbyPrivacy privacy, int maxMembers)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamMatchmaking == 0 || _api.CreateLobby == null || maxMembers <= 0)
            {
                return SteamLobbyId.Invalid;
            }

            var apiCall = _api.CreateLobby(_steamMatchmaking, (int)privacy, maxMembers);
            if (apiCall == 0UL)
            {
                return SteamLobbyId.Invalid;
            }

            if (OperatingSystem.IsWindows())
            {
                return TryAwaitApiCallResultLocked<SteamLobbyCreatedWinNative>(apiCall, CallbackIdLobbyCreated, out var win) &&
                       win.Result == 1 &&
                       win.SteamIdLobby != 0UL
                    ? new SteamLobbyId(win.SteamIdLobby)
                    : SteamLobbyId.Invalid;
            }

            return TryAwaitApiCallResultLocked<SteamLobbyCreatedPosixNative>(apiCall, CallbackIdLobbyCreated, out var posix) &&
                   posix.Result == 1 &&
                   posix.SteamIdLobby != 0UL
                ? new SteamLobbyId(posix.SteamIdLobby)
                : SteamLobbyId.Invalid;
        }
    }

    public bool JoinLobby(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamMatchmaking == 0 || _api.JoinLobby == null || !lobbyId.IsValid)
            {
                return false;
            }

            var apiCall = _api.JoinLobby(_steamMatchmaking, lobbyId.Value);
            if (apiCall == 0UL)
            {
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                return TryAwaitApiCallResultLocked<SteamLobbyEnterWinNative>(apiCall, CallbackIdLobbyEnter, out var win) &&
                       win.ChatRoomEnterResponse == 1u;
            }

            return TryAwaitApiCallResultLocked<SteamLobbyEnterPosixNative>(apiCall, CallbackIdLobbyEnter, out var posix) &&
                   posix.ChatRoomEnterResponse == 1u;
        }
    }

    public void LeaveLobby(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            if (_isInitialized && _steamMatchmaking != 0 && _api.LeaveLobby != null && lobbyId.IsValid)
            {
                _api.LeaveLobby(_steamMatchmaking, lobbyId.Value);
            }
        }
    }

    public bool SetLobbyData(SteamLobbyId lobbyId, string key, string value)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamMatchmaking == 0 || _api.SetLobbyData == null || !lobbyId.IsValid || string.IsNullOrEmpty(key))
            {
                return false;
            }

            var keyPtr = Marshal.StringToCoTaskMemUTF8(key);
            var valPtr = Marshal.StringToCoTaskMemUTF8(value ?? string.Empty);
            try
            {
                return _api.SetLobbyData(_steamMatchmaking, lobbyId.Value, (byte*)keyPtr, (byte*)valPtr) != 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem(keyPtr);
                Marshal.FreeCoTaskMem(valPtr);
            }
        }
    }

    public string GetLobbyData(SteamLobbyId lobbyId, string key)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamMatchmaking == 0 || _api.GetLobbyData == null || !lobbyId.IsValid || string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            var keyPtr = Marshal.StringToCoTaskMemUTF8(key);
            try
            {
                var ptr = _api.GetLobbyData(_steamMatchmaking, lobbyId.Value, (byte*)keyPtr);
                return ptr == null ? string.Empty : (Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty);
            }
            finally
            {
                Marshal.FreeCoTaskMem(keyPtr);
            }
        }
    }

    public IReadOnlyDictionary<string, string> GetAllLobbyData(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            return GetAllLobbyDataLocked(lobbyId);
        }
    }

    public IReadOnlyList<SteamLobbyInfo> RequestLobbyList(IReadOnlyDictionary<string, string>? stringFilters = null)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamMatchmaking == 0 || _api.RequestLobbyList == null || _api.GetLobbyByIndex == null)
            {
                return Array.Empty<SteamLobbyInfo>();
            }

            if (stringFilters != null && _api.AddLobbyListStringFilter != null)
            {
                foreach (var filter in stringFilters)
                {
                    if (string.IsNullOrEmpty(filter.Key))
                    {
                        continue;
                    }

                    var keyPtr = Marshal.StringToCoTaskMemUTF8(filter.Key);
                    var valPtr = Marshal.StringToCoTaskMemUTF8(filter.Value ?? string.Empty);
                    try
                    {
                        _api.AddLobbyListStringFilter(_steamMatchmaking, (byte*)keyPtr, (byte*)valPtr, LobbyComparisonEqual);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(keyPtr);
                        Marshal.FreeCoTaskMem(valPtr);
                    }
                }
            }

            var apiCall = _api.RequestLobbyList(_steamMatchmaking);
            if (apiCall == 0UL ||
                !TryAwaitApiCallResultLocked<SteamLobbyMatchListNative>(apiCall, CallbackIdLobbyMatchList, out var matchList) ||
                matchList.LobbiesMatching == 0u)
            {
                return Array.Empty<SteamLobbyInfo>();
            }

            var count = (int)Math.Min(matchList.LobbiesMatching, 128u);
            var results = new List<SteamLobbyInfo>(count);
            for (var i = 0; i < count; i++)
            {
                var rawLobbyId = _api.GetLobbyByIndex(_steamMatchmaking, i);
                if (rawLobbyId != 0UL && TryGetLobbyInfoLocked(new SteamLobbyId(rawLobbyId), out var info))
                {
                    results.Add(info);
                }
            }

            return results;
        }
    }

    public SteamId64 GetLobbyOwner(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            return GetLobbyOwnerLocked(lobbyId);
        }
    }

    public int GetNumLobbyMembers(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            return GetNumLobbyMembersLocked(lobbyId);
        }
    }

    public bool TryGetLobbyInfo(SteamLobbyId lobbyId, out SteamLobbyInfo info)
    {
        lock (_gate)
        {
            return TryGetLobbyInfoLocked(lobbyId, out info);
        }
    }

    public bool ActivateGameOverlayInviteDialog(SteamLobbyId lobbyId)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamFriends == 0 || _api.ActivateOverlayInvite == null || !lobbyId.IsValid)
            {
                return false;
            }

            if (_steamUtils == 0 || _api.IsOverlayEnabled == null || _api.IsOverlayEnabled(_steamUtils) == 0)
            {
                return false;
            }

            _api.ActivateOverlayInvite(_steamFriends, lobbyId.Value);
            return true;
        }
    }

    public bool SetRichPresence(string key, string value)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamFriends == 0 || _api.SetRichPresence == null || string.IsNullOrEmpty(key))
            {
                return false;
            }

            var keyPtr = Marshal.StringToCoTaskMemUTF8(key);
            var valPtr = Marshal.StringToCoTaskMemUTF8(value ?? string.Empty);
            try
            {
                return _api.SetRichPresence(_steamFriends, (byte*)keyPtr, (byte*)valPtr) != 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem(keyPtr);
                Marshal.FreeCoTaskMem(valPtr);
            }
        }
    }

    public void ClearRichPresence()
    {
        lock (_gate)
        {
            if (_isInitialized && _steamFriends != 0 && _api.ClearRichPresence != null)
            {
                _api.ClearRichPresence(_steamFriends);
            }
        }
    }

    public SteamAuthTicket GetAuthSessionTicket(SteamId64 targetIdentity)
    {
        lock (_gate)
        {
            if (!_isInitialized || _steamUser == 0 || _api.GetAuthSessionTicket == null)
            {
                return SteamAuthTicket.Invalid;
            }

            var buffer = new byte[MaxAuthTicketBytes];
            uint ticketLength = 0;
            var identity = SteamFlatBindings.BuildSteamIdIdentity(targetIdentity);
            fixed (byte* bufPtr = buffer)
            {
                var handle = _api.GetAuthSessionTicket(
                    _steamUser,
                    bufPtr,
                    buffer.Length,
                    &ticketLength,
                    targetIdentity.IsValid ? &identity : null);
                if (handle == 0u || ticketLength == 0u || ticketLength > MaxAuthTicketBytes)
                {
                    return SteamAuthTicket.Invalid;
                }

                var trimmed = new byte[ticketLength];
                Array.Copy(buffer, trimmed, (int)ticketLength);
                return new SteamAuthTicket(new SteamAuthTicketHandle(handle), trimmed);
            }
        }
    }

    public void CancelAuthTicket(SteamAuthTicketHandle handle)
    {
        lock (_gate)
        {
            if (_isInitialized && _steamUser != 0 && _api.CancelAuthTicket != null && handle.IsValid)
            {
                _api.CancelAuthTicket(_steamUser, handle.Value);
            }
        }
    }

    public SteamAuthBeginResult BeginAuthSession(ReadOnlySpan<byte> ticket, SteamId64 claimedSteamId)
    {
        lock (_gate)
        {
            if (ticket.IsEmpty || !claimedSteamId.IsValid)
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            nint targetInstance;
            delegate* unmanaged[Cdecl]<nint, void*, int, ulong, int> beginFn;
            if (_isGameServerInitialized)
            {
                targetInstance = _steamGameServer;
                beginFn = _api.GameServerBeginAuthSession;
            }
            else if (_isInitialized)
            {
                targetInstance = _steamUser;
                beginFn = _api.UserBeginAuthSession;
            }
            else
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            if (targetInstance == 0 || beginFn == null)
            {
                return SteamAuthBeginResult.InvalidTicket;
            }

            fixed (byte* ptr = ticket)
            {
                var result = beginFn(targetInstance, ptr, ticket.Length, claimedSteamId.Value);
                return result switch
                {
                    0 => SteamAuthBeginResult.Ok,
                    1 => SteamAuthBeginResult.InvalidTicket,
                    2 => SteamAuthBeginResult.DuplicateRequest,
                    3 => SteamAuthBeginResult.InvalidVersion,
                    4 => SteamAuthBeginResult.GameMismatch,
                    5 => SteamAuthBeginResult.ExpiredTicket,
                    _ => SteamAuthBeginResult.InvalidTicket,
                };
            }
        }
    }

    public void EndAuthSession(SteamId64 steamId)
    {
        lock (_gate)
        {
            if (!steamId.IsValid)
            {
                return;
            }

            if (_isGameServerInitialized)
            {
                if (_steamGameServer != 0 && _api.GameServerEndAuthSession != null)
                {
                    _api.GameServerEndAuthSession(_steamGameServer, steamId.Value);
                }

                return;
            }

            if (_isInitialized && _steamUser != 0 && _api.UserEndAuthSession != null)
            {
                _api.UserEndAuthSession(_steamUser, steamId.Value);
            }
        }
    }

    public bool InitGameServer(SteamGameServerConfig config)
    {
        lock (_gate)
        {
            if (_disposed || !_isAvailable || (_api.GameServerInitV2 == null && _api.GameServerInitLegacy == null))
            {
                return false;
            }

            if (_isGameServerInitialized)
            {
                return true;
            }

            var resolvedAppId = config.AppId == 0u ? SpacewarDevAppId : config.AppId;
            if (_allowDevAppIdFallback)
            {
                EnsureDevAppIdFile(resolvedAppId, _searchDirectory);
            }

            var ipNumeric = SteamFlatBindings.ParseIpv4HostOrder(config.BindIp);
            var serverMode = config.Secure ? 3 : 2;
            var versionPtr = Marshal.StringToCoTaskMemUTF8(string.IsNullOrWhiteSpace(config.Version) ? "1.0.0.0" : config.Version);
            var ifaceVersionsPtr = Marshal.StringToCoTaskMemUTF8(GameServerInterfaceVersions);
            try
            {
                var ok = false;
                if (_api.GameServerInitV2 != null)
                {
                    var errBuf = stackalloc byte[1024];
                    ok = _api.GameServerInitV2(
                        ipNumeric,
                        config.GamePort,
                        config.QueryPort,
                        serverMode,
                        (byte*)versionPtr,
                        (byte*)ifaceVersionsPtr,
                        errBuf) == 0;
                }
                else if (_api.GameServerInitLegacy != null)
                {
                    ok = _api.GameServerInitLegacy(
                        ipNumeric,
                        config.GamePort,
                        config.QueryPort,
                        serverMode,
                        (byte*)versionPtr,
                        (byte*)ifaceVersionsPtr) != 0;
                }

                if (!ok)
                {
                    return false;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(versionPtr);
                Marshal.FreeCoTaskMem(ifaceVersionsPtr);
            }

            _isGameServerInitialized = true;
            _gameServerLoggedOn = false;
            _activeAppId = resolvedAppId;
            EnsureManualDispatchInitializedLocked();
            ResolveGameServerAccessors();
            ApplyGameServerConfigLocked(config);
            EnsureGameServerLoggedOnLocked();
            return true;
        }
    }

    public void ShutdownGameServer()
    {
        lock (_gate)
        {
            if (!_isGameServerInitialized)
            {
                return;
            }

            if (_api.GameServerShutdown != null)
            {
                _api.GameServerShutdown();
            }

            _isGameServerInitialized = false;
            _gameServerLoggedOn = false;
            _steamGameServer = 0;
            _steamGameServerSockets = 0;
            _gameServerKeyValues.Clear();
        }
    }

    public void RunGameServerCallbacks()
    {
        lock (_gate)
        {
            if (_disposed || !_isGameServerInitialized)
            {
                return;
            }

            PumpCallbacksLocked(isGameServer: true);
        }
    }

    public void AdvertiseGameServer(bool active, int currentPlayers, string mapName, string serverTags)
    {
        lock (_gate)
        {
            if (!_isGameServerInitialized || _steamGameServer == 0)
            {
                return;
            }

            _ = currentPlayers;
            if (active)
            {
                EnsureGameServerLoggedOnLocked();
            }

            if (_api.GameServerSetMapName != null && !string.IsNullOrWhiteSpace(mapName))
            {
                SteamFlatBindings.InvokeUtf8Setter(_steamGameServer, _api.GameServerSetMapName, mapName);
            }

            if (_api.GameServerSetGameTags != null)
            {
                SteamFlatBindings.InvokeUtf8Setter(_steamGameServer, _api.GameServerSetGameTags, serverTags ?? string.Empty);
            }

            if (_api.GameServerSetAdvertise != null)
            {
                _api.GameServerSetAdvertise(_steamGameServer, active ? (byte)1 : (byte)0);
            }
        }
    }

    public void SetGameServerKeyValue(string key, string value)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            _gameServerKeyValues[key] = value ?? string.Empty;
            if (!_isGameServerInitialized || _steamGameServer == 0 || _api.GameServerSetKeyValue == null)
            {
                return;
            }

            var keyPtr = Marshal.StringToCoTaskMemUTF8(key);
            var valPtr = Marshal.StringToCoTaskMemUTF8(value ?? string.Empty);
            try
            {
                _api.GameServerSetKeyValue(_steamGameServer, (byte*)keyPtr, (byte*)valPtr);
            }
            finally
            {
                Marshal.FreeCoTaskMem(keyPtr);
                Marshal.FreeCoTaskMem(valPtr);
            }
        }
    }

    public static bool EnsureDevAppIdFile(uint appId = SpacewarDevAppId, string? directory = null)
    {
        if (appId == 0u)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SteamAppId")))
        {
            return true;
        }

        var targetDir = string.IsNullOrWhiteSpace(directory) ? AppContext.BaseDirectory : directory;
        var path = Path.Combine(targetDir, "steam_appid.txt");
        if (File.Exists(path))
        {
            return true;
        }

        try
        {
            File.WriteAllText(path, appId.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"Failed writing steam_appid.txt: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_isGameServerInitialized)
            {
                ShutdownGameServer();
            }

            if (_isInitialized)
            {
                Shutdown();
            }

            _api.Free();
            _isAvailable = false;
            _disposed = true;
        }
    }

    private void EnsureManualDispatchInitializedLocked()
    {
        if (_manualDispatchReady ||
            _api.ManualDispatchInit == null ||
            _api.ManualDispatchRunFrame == null ||
            _api.ManualDispatchGetNextCallback == null ||
            _api.ManualDispatchFreeLastCallback == null)
        {
            return;
        }

        _api.ManualDispatchInit();
        _manualDispatchReady = true;
    }

    private void ResolveClientAccessors()
    {
        _steamUser = _api.InvokeAccessor("SteamAPI_SteamUser_v023", "SteamAPI_SteamUser_v022", "SteamAPI_SteamUser_v021");
        _steamFriends = _api.InvokeAccessor("SteamAPI_SteamFriends_v017", "SteamAPI_SteamFriends_v016");
        _steamMatchmaking = _api.InvokeAccessor("SteamAPI_SteamMatchmaking_v009");
        _steamUtils = _api.InvokeAccessor("SteamAPI_SteamUtils_v010", "SteamAPI_SteamUtils_v009");
        _steamNetworkingSockets = _api.InvokeAccessor("SteamAPI_SteamNetworkingSockets_SteamAPI_v012", "SteamAPI_SteamNetworkingSockets_v012");
    }

    private void ResolveGameServerAccessors()
    {
        _steamGameServer = _api.InvokeAccessor("SteamAPI_SteamGameServer_v015", "SteamAPI_SteamGameServer_v014");
        _steamGameServerSockets = _api.InvokeAccessor(
            "SteamAPI_SteamGameServerNetworkingSockets_SteamAPI_v012",
            "SteamAPI_SteamGameServerNetworkingSockets_v012");
    }

    private void ApplyGameServerConfigLocked(SteamGameServerConfig config)
    {
        if (_steamGameServer == 0)
        {
            return;
        }

        if (_api.GameServerSetServerName != null)
        {
            SteamFlatBindings.InvokeUtf8Setter(_steamGameServer, _api.GameServerSetServerName, config.ServerName);
        }

        if (_api.GameServerSetMapName != null)
        {
            SteamFlatBindings.InvokeUtf8Setter(_steamGameServer, _api.GameServerSetMapName, config.MapName);
        }

        if (_api.GameServerSetGameDescription != null)
        {
            SteamFlatBindings.InvokeUtf8Setter(_steamGameServer, _api.GameServerSetGameDescription, config.GameDescription);
        }

        if (_api.GameServerSetMaxPlayerCount != null)
        {
            _api.GameServerSetMaxPlayerCount(_steamGameServer, Math.Max(1, config.MaxPlayers));
        }
    }

    private void EnsureGameServerLoggedOnLocked()
    {
        if (!_isGameServerInitialized || _steamGameServer == 0 || _api.GameServerLogOnAnonymous == null)
        {
            return;
        }

        var alreadyLoggedOn = _api.GameServerLoggedOn != null
            ? _api.GameServerLoggedOn(_steamGameServer) != 0
            : _gameServerLoggedOn;
        if (alreadyLoggedOn)
        {
            _gameServerLoggedOn = true;
            return;
        }

        _api.GameServerLogOnAnonymous(_steamGameServer);
        _gameServerLoggedOn = true;
    }

    private void PumpCallbacksLocked(bool isGameServer)
    {
        if (_manualDispatchReady)
        {
            var pipe = isGameServer
                ? (_api.GameServerGetHSteamPipe != null ? _api.GameServerGetHSteamPipe() : 0)
                : (_api.GetHSteamPipe != null ? _api.GetHSteamPipe() : 0);
            if (pipe != 0)
            {
                _api.ManualDispatchRunFrame(pipe);
                SteamCallbackMsgNative callbackMsg = default;
                while (_api.ManualDispatchGetNextCallback(pipe, &callbackMsg) != 0)
                {
                    try
                    {
                        if (callbackMsg.CallbackId == CallbackIdNetConnectionStatusChanged)
                        {
                            DispatchConnectionStatusChangedLocked(callbackMsg.ParamPtr, callbackMsg.ParamSize);
                        }
                        else if (callbackMsg.CallbackId == CallbackIdValidateAuthTicketResponse &&
                                 callbackMsg.ParamPtr != null)
                        {
                            DispatchValidateAuthTicketResponseLocked(callbackMsg.ParamPtr, callbackMsg.ParamSize);
                        }
                        else if (callbackMsg.CallbackId == CallbackIdLobbyJoinRequested &&
                                 callbackMsg.ParamPtr != null &&
                                 callbackMsg.ParamSize >= sizeof(SteamGameLobbyJoinRequestedNative))
                        {
                            var joinReq = *(SteamGameLobbyJoinRequestedNative*)callbackMsg.ParamPtr;
                            if (joinReq.SteamIdLobby != 0UL)
                            {
                                _lobbyJoinRequests.Add(new SteamLobbyJoinRequestedEvent(
                                    new SteamLobbyId(joinReq.SteamIdLobby),
                                    new SteamId64(joinReq.SteamIdFriend)));
                            }
                        }
                    }
                    finally
                    {
                        _api.ManualDispatchFreeLastCallback(pipe);
                    }
                }

                return;
            }
        }

        if (isGameServer)
        {
            if (_api.GameServerRunCallbacks != null)
            {
                _api.GameServerRunCallbacks();
            }
        }
        else if (_api.RunCallbacks != null)
        {
            _api.RunCallbacks();
        }

        PollTrackedConnectionStatesLocked();
    }

    private void DispatchValidateAuthTicketResponseLocked(byte* paramPtr, int paramSize)
    {
        if (SteamFlatCallbackDecoder.TryDecodeValidateAuthTicketResponse(paramPtr, paramSize, out var ev))
        {
            _authValidationEvents.Add(ev);
        }
    }

    public void DrainAuthTicketValidationEvents(List<SteamAuthTicketValidationEvent> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        lock (_gate)
        {
            if (_authValidationEvents.Count == 0)
            {
                return;
            }
            destination.AddRange(_authValidationEvents);
            _authValidationEvents.Clear();
        }
    }

    private void DispatchConnectionStatusChangedLocked(byte* paramPtr, int paramSize)
    {
        if (paramPtr == null)
        {
            return;
        }

        uint connHandle;
        SteamNetConnectionInfoNative info;
        int oldStateRaw;
        if (OperatingSystem.IsWindows())
        {
            if (paramSize < sizeof(SteamNetConnectionStatusChangedWinNative))
            {
                return;
            }

            var win = *(SteamNetConnectionStatusChangedWinNative*)paramPtr;
            connHandle = win.Connection;
            info = win.Info;
            oldStateRaw = win.OldState;
        }
        else
        {
            if (paramSize < sizeof(SteamNetConnectionStatusChangedPosixNative))
            {
                return;
            }

            var posix = *(SteamNetConnectionStatusChangedPosixNative*)paramPtr;
            connHandle = posix.Connection;
            info = posix.Info;
            oldStateRaw = posix.OldState;
        }

        var oldState = SteamFlatBindings.MapNativeConnectionState(oldStateRaw);
        var newState = SteamFlatBindings.MapNativeConnectionState(info.State);
        var remoteSteamId = SteamFlatBindings.ExtractSteamId(info.IdentityRemote);
        var debugMsg = Marshal.PtrToStringUTF8((nint)info.EndDebug) ?? string.Empty;

        if (newState is SteamConnectionState.ClosedByPeer or SteamConnectionState.ProblemDetectedLocally or SteamConnectionState.None)
        {
            _trackedStates.Remove(connHandle);
            _trackedPeers.Remove(connHandle);
        }
        else
        {
            _trackedStates[connHandle] = newState;
            if (remoteSteamId.IsValid)
            {
                _trackedPeers[connHandle] = remoteSteamId;
            }
        }

        _statusEvents.Add(new SteamConnectionStatusEvent(
            new SteamNetConnection(connHandle),
            new SteamListenSocket(info.ListenSocket),
            remoteSteamId,
            oldState,
            newState,
            info.EndReason,
            debugMsg));
    }

    private bool TryAwaitApiCallResultLocked<T>(
        ulong apiCall,
        int expectedCallbackId,
        out T result,
        int timeoutMs = DefaultApiCallTimeoutMs)
        where T : unmanaged
    {
        result = default;
        if (_steamUtils == 0 || _api.IsApiCallCompleted == null || _api.GetApiCallResult == null || apiCall == 0UL)
        {
            return false;
        }

        var watch = Stopwatch.StartNew();
        while (true)
        {
            PumpCallbacksLocked(isGameServer: false);

            byte callFailed = 0;
            if (_api.IsApiCallCompleted(_steamUtils, apiCall, &callFailed) != 0)
            {
                if (callFailed != 0)
                {
                    return false;
                }

                T localResult = default;
                byte resultFailed = 0;
                var fetched = _api.GetApiCallResult(
                    _steamUtils,
                    apiCall,
                    &localResult,
                    sizeof(T),
                    expectedCallbackId,
                    &resultFailed);
                if (fetched == 0 || resultFailed != 0)
                {
                    return false;
                }

                result = localResult;
                return true;
            }

            if (watch.ElapsedMilliseconds >= timeoutMs)
            {
                return false;
            }

            Thread.Sleep(ApiCallPollIntervalMs);
        }
    }

    private IReadOnlyDictionary<string, string> GetAllLobbyDataLocked(SteamLobbyId lobbyId)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!_isInitialized || _steamMatchmaking == 0 || _api.GetLobbyDataCount == null || _api.GetLobbyDataByIndex == null || !lobbyId.IsValid)
        {
            return result;
        }

        var count = _api.GetLobbyDataCount(_steamMatchmaking, lobbyId.Value);
        var keyBuf = stackalloc byte[256];
        var valBuf = stackalloc byte[1024];
        for (var i = 0; i < count; i++)
        {
            if (_api.GetLobbyDataByIndex(_steamMatchmaking, lobbyId.Value, i, keyBuf, 256, valBuf, 1024) == 0)
            {
                continue;
            }

            var key = Marshal.PtrToStringUTF8((nint)keyBuf);
            var val = Marshal.PtrToStringUTF8((nint)valBuf) ?? string.Empty;
            if (!string.IsNullOrEmpty(key))
            {
                result[key] = val;
            }
        }

        return result;
    }

    private SteamId64 GetLobbyOwnerLocked(SteamLobbyId lobbyId)
    {
        return _isInitialized && _steamMatchmaking != 0 && _api.GetLobbyOwner != null && lobbyId.IsValid
            ? new SteamId64(_api.GetLobbyOwner(_steamMatchmaking, lobbyId.Value))
            : SteamId64.Invalid;
    }

    private int GetNumLobbyMembersLocked(SteamLobbyId lobbyId)
    {
        return _isInitialized && _steamMatchmaking != 0 && _api.GetNumLobbyMembers != null && lobbyId.IsValid
            ? _api.GetNumLobbyMembers(_steamMatchmaking, lobbyId.Value)
            : 0;
    }

    private bool TryGetLobbyInfoLocked(SteamLobbyId lobbyId, out SteamLobbyInfo info)
    {
        var owner = GetLobbyOwnerLocked(lobbyId);
        if (!owner.IsValid)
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

        var metadata = GetAllLobbyDataLocked(lobbyId);
        var maxMembers = 8;
        if (metadata.TryGetValue("max_players", out var rawMax) &&
            int.TryParse(rawMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMax) &&
            parsedMax > 0)
        {
            maxMembers = parsedMax;
        }

        info = new SteamLobbyInfo(
            lobbyId,
            owner,
            SteamLobbyPrivacy.FriendsOnly,
            maxMembers,
            GetNumLobbyMembersLocked(lobbyId),
            metadata);
        return true;
    }

    private nint ActiveSocketsHandleLocked()
    {
        if (_isGameServerInitialized && _steamGameServerSockets != 0)
        {
            return _steamGameServerSockets;
        }

        return _isInitialized ? _steamNetworkingSockets : 0;
    }

    private void PollTrackedConnectionStatesLocked()
    {
        if (_trackedStates.Count == 0 || _api.GetConnectionRealTimeStatus == null)
        {
            return;
        }

        var sockets = ActiveSocketsHandleLocked();
        if (sockets == 0)
        {
            return;
        }

        var keys = new List<uint>(_trackedStates.Keys);
        foreach (var connHandle in keys)
        {
            var oldState = _trackedStates[connHandle];
            SteamNetConnectionRealTimeStatusNative nativeStatus = default;
            if (_api.GetConnectionRealTimeStatus(sockets, connHandle, &nativeStatus, 0, 0) != 1)
            {
                continue;
            }

            var newState = SteamFlatBindings.MapNativeConnectionState(nativeStatus.State);
            if (newState == oldState)
            {
                continue;
            }

            _trackedStates[connHandle] = newState;
            _trackedPeers.TryGetValue(connHandle, out var peerId);
            _statusEvents.Add(new SteamConnectionStatusEvent(
                new SteamNetConnection(connHandle),
                SteamListenSocket.Invalid,
                peerId,
                oldState,
                newState,
                0,
                string.Empty));
        }
    }
}
