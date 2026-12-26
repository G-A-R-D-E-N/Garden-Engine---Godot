namespace OpenCommonwealth.Net.Steam;

public sealed class FakeSteamNativeApi : ISteamNativeApi
{
    private readonly FakeSteamNetworkFabric _fabric;
    private readonly Dictionary<string, string> _richPresence = new(StringComparer.Ordinal);
    private readonly List<SteamLobbyId> _overlayInvites = new();
    private readonly List<SteamLobbyJoinRequestedEvent> _lobbyJoinRequests = new();
    private readonly List<SteamAuthTicketValidationEvent> _authValidationEvents = new();
    private bool _disposed;
    private bool _isInitialized;
    private bool _isGameServerInitialized;
    private uint _activeAppId;

    public FakeSteamNativeApi(
        FakeSteamNetworkFabric fabric,
        SteamId64 localSteamId,
        string personaName = "VaultDweller",
        uint defaultAppId = 480u)
    {
        ArgumentNullException.ThrowIfNull(fabric);
        if (!localSteamId.IsValid)
        {
            throw new ArgumentException("Local SteamId64 must be non-zero.", nameof(localSteamId));
        }

        _fabric = fabric;
        LocalSteamId = localSteamId;
        PersonaName = string.IsNullOrWhiteSpace(personaName) ? "VaultDweller" : personaName;
        _activeAppId = defaultAppId == 0u ? 480u : defaultAppId;
        IsAvailable = true;
    }

    public bool IsAvailable { get; set; }

    public bool IsInitialized => !_disposed && _isInitialized;

    public bool OverlayEnabled { get; set; } = true;

    public bool IsOverlayEnabled => IsInitialized && OverlayEnabled;

    public bool IsGameServerInitialized => !_disposed && _isGameServerInitialized;

    public uint ActiveAppId => _activeAppId;

    public SteamId64 LocalSteamId { get; }

    public string PersonaName { get; }

    public IReadOnlyDictionary<string, string> RichPresence => _richPresence;

    public IReadOnlyList<SteamLobbyId> OverlayInviteHistory => _overlayInvites;

    public void SimulateLobbyJoinRequested(SteamLobbyId lobbyId, SteamId64 friendSteamId)
    {
        if (lobbyId.IsValid)
        {
            _lobbyJoinRequests.Add(new SteamLobbyJoinRequestedEvent(lobbyId, friendSteamId));
        }
    }

    public void DrainLobbyJoinRequestedEvents(List<SteamLobbyJoinRequestedEvent> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_lobbyJoinRequests.Count == 0)
        {
            return;
        }

        destination.AddRange(_lobbyJoinRequests);
        _lobbyJoinRequests.Clear();
    }

    public void SimulateAuthTicketValidation(
        SteamId64 steamId,
        SteamAuthSessionResponse response,
        SteamId64? ownerSteamId = null)
    {
        if (steamId.IsValid)
        {
            _authValidationEvents.Add(new SteamAuthTicketValidationEvent(
                steamId,
                response,
                ownerSteamId ?? steamId));
        }
    }

    public void DrainAuthTicketValidationEvents(List<SteamAuthTicketValidationEvent> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (_authValidationEvents.Count == 0)
        {
            return;
        }

        destination.AddRange(_authValidationEvents);
        _authValidationEvents.Clear();
    }

    public bool Initialize(uint appId = 480u)
    {
        if (_disposed || !IsAvailable)
        {
            return false;
        }

        _activeAppId = appId == 0u ? 480u : appId;
        _isInitialized = true;
        _fabric.RegisterPeer(LocalSteamId, PersonaName, _activeAppId);
        return true;
    }

    public void Shutdown()
    {
        if (!_isInitialized)
        {
            return;
        }

        _isInitialized = false;
        _richPresence.Clear();
        _fabric.UnregisterPeer(LocalSteamId);
    }

    public void RunCallbacks()
    {
    }

    public SteamListenSocket CreateListenSocketP2P(int localVirtualPort)
    {
        if (!IsActiveTransportPeer())
        {
            return SteamListenSocket.Invalid;
        }

        return _fabric.CreateListenSocketP2P(LocalSteamId, localVirtualPort);
    }

    public SteamListenSocket CreateListenSocketIP(string bindIp, ushort port)
    {
        if (!IsActiveTransportPeer())
        {
            return SteamListenSocket.Invalid;
        }

        return _fabric.CreateListenSocketIP(LocalSteamId, bindIp, port);
    }

    public SteamNetConnection ConnectP2P(SteamId64 remoteSteamId, int remoteVirtualPort)
    {
        if (!IsActiveTransportPeer() || !remoteSteamId.IsValid)
        {
            return SteamNetConnection.Invalid;
        }

        return _fabric.ConnectP2P(LocalSteamId, remoteSteamId, remoteVirtualPort);
    }

    public SteamNetConnection ConnectByIPAddress(string ipAddress, ushort port)
    {
        if (!IsActiveTransportPeer())
        {
            return SteamNetConnection.Invalid;
        }

        return _fabric.ConnectByIPAddress(LocalSteamId, ipAddress, port);
    }

    public bool AcceptConnection(SteamNetConnection connection)
    {
        return IsActiveTransportPeer() && _fabric.AcceptConnection(LocalSteamId, connection);
    }

    public bool CloseConnection(SteamNetConnection connection, int reason, string debugMessage, bool enableLinger)
    {
        _ = enableLinger;
        return IsActiveTransportPeer() && _fabric.CloseConnection(LocalSteamId, connection, reason, debugMessage);
    }

    public bool CloseListenSocket(SteamListenSocket socket)
    {
        return IsActiveTransportPeer() && _fabric.CloseListenSocket(LocalSteamId, socket);
    }

    public SteamPollGroup CreatePollGroup()
    {
        return IsActiveTransportPeer() ? _fabric.CreatePollGroup(LocalSteamId) : SteamPollGroup.Invalid;
    }

    public bool DestroyPollGroup(SteamPollGroup pollGroup)
    {
        return IsActiveTransportPeer() && _fabric.DestroyPollGroup(LocalSteamId, pollGroup);
    }

    public bool SetConnectionPollGroup(SteamNetConnection connection, SteamPollGroup pollGroup)
    {
        return IsActiveTransportPeer() && _fabric.SetConnectionPollGroup(LocalSteamId, connection, pollGroup);
    }

    public bool SendMessageToConnection(
        SteamNetConnection connection,
        ReadOnlySpan<byte> payload,
        SteamSendFlags sendFlags,
        int channel = 0)
    {
        return IsActiveTransportPeer() &&
               _fabric.SendMessageToConnection(LocalSteamId, connection, payload, sendFlags, channel);
    }

    public int ReceiveMessagesOnPollGroup(
        SteamPollGroup pollGroup,
        List<SteamReceivedMessage> destination,
        int maxMessages)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!IsActiveTransportPeer())
        {
            return 0;
        }

        return _fabric.ReceiveMessagesOnPollGroup(LocalSteamId, pollGroup, destination, maxMessages);
    }

    public bool GetConnectionRealTimeStatus(
        SteamNetConnection connection,
        out SteamConnectionRealTimeStatus status)
    {
        if (!IsActiveTransportPeer())
        {
            status = default;
            return false;
        }

        return _fabric.GetConnectionRealTimeStatus(LocalSteamId, connection, out status);
    }

    public void DrainConnectionStatusEvents(List<SteamConnectionStatusEvent> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!IsActiveTransportPeer())
        {
            return;
        }

        _fabric.DrainConnectionStatusEvents(LocalSteamId, destination);
    }

    public SteamLobbyId CreateLobby(SteamLobbyPrivacy privacy, int maxMembers)
    {
        return IsInitialized ? _fabric.CreateLobby(LocalSteamId, privacy, maxMembers) : SteamLobbyId.Invalid;
    }

    public bool JoinLobby(SteamLobbyId lobbyId)
    {
        return IsInitialized && _fabric.JoinLobby(LocalSteamId, lobbyId);
    }

    public void LeaveLobby(SteamLobbyId lobbyId)
    {
        if (IsInitialized)
        {
            _fabric.LeaveLobby(LocalSteamId, lobbyId);
        }
    }

    public bool SetLobbyData(SteamLobbyId lobbyId, string key, string value)
    {
        return IsInitialized && _fabric.SetLobbyData(LocalSteamId, lobbyId, key, value);
    }

    public string GetLobbyData(SteamLobbyId lobbyId, string key)
    {
        return IsInitialized ? _fabric.GetLobbyData(lobbyId, key) : string.Empty;
    }

    public IReadOnlyDictionary<string, string> GetAllLobbyData(SteamLobbyId lobbyId)
    {
        return IsInitialized
            ? _fabric.GetAllLobbyData(lobbyId)
            : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public IReadOnlyList<SteamLobbyInfo> RequestLobbyList(IReadOnlyDictionary<string, string>? stringFilters = null)
    {
        return IsInitialized ? _fabric.RequestLobbyList(stringFilters) : Array.Empty<SteamLobbyInfo>();
    }

    public SteamId64 GetLobbyOwner(SteamLobbyId lobbyId)
    {
        return IsInitialized ? _fabric.GetLobbyOwner(lobbyId) : SteamId64.Invalid;
    }

    public int GetNumLobbyMembers(SteamLobbyId lobbyId)
    {
        return IsInitialized ? _fabric.GetNumLobbyMembers(lobbyId) : 0;
    }

    public bool TryGetLobbyInfo(SteamLobbyId lobbyId, out SteamLobbyInfo info)
    {
        if (!IsInitialized)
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

        return _fabric.TryGetLobbyInfo(lobbyId, out info);
    }

    public bool ActivateGameOverlayInviteDialog(SteamLobbyId lobbyId)
    {
        if (!IsInitialized || !IsOverlayEnabled || !lobbyId.IsValid)
        {
            return false;
        }

        _overlayInvites.Add(lobbyId);
        _fabric.RecordLobbyInvite(LocalSteamId, lobbyId);
        return true;
    }

    public bool SetRichPresence(string key, string value)
    {
        if (!IsInitialized || string.IsNullOrEmpty(key))
        {
            return false;
        }

        _richPresence[key] = value ?? string.Empty;
        return true;
    }

    public void ClearRichPresence()
    {
        _richPresence.Clear();
    }

    public SteamAuthTicket GetAuthSessionTicket(SteamId64 targetIdentity)
    {
        if (!IsInitialized)
        {
            return SteamAuthTicket.Invalid;
        }

        return _fabric.IssueAuthTicket(LocalSteamId, _activeAppId, targetIdentity);
    }

    public void CancelAuthTicket(SteamAuthTicketHandle handle)
    {
        if (IsInitialized && handle.IsValid)
        {
            _fabric.CancelAuthTicket(LocalSteamId, handle);
        }
    }

    public SteamAuthBeginResult BeginAuthSession(ReadOnlySpan<byte> ticket, SteamId64 claimedSteamId)
    {
        if (!IsActiveTransportPeer())
        {
            return SteamAuthBeginResult.InvalidTicket;
        }

        return _fabric.BeginAuthSession(LocalSteamId, _activeAppId, ticket, claimedSteamId);
    }

    public void EndAuthSession(SteamId64 steamId)
    {
        if (IsActiveTransportPeer() && steamId.IsValid)
        {
            _fabric.EndAuthSession(LocalSteamId, steamId);
        }
    }

    public bool InitGameServer(SteamGameServerConfig config)
    {
        if (_disposed || !IsAvailable)
        {
            return false;
        }

        _activeAppId = config.AppId == 0u ? 480u : config.AppId;
        _isGameServerInitialized = true;
        _fabric.RegisterPeer(LocalSteamId, config.ServerName, _activeAppId);
        _fabric.RegisterGameServer(LocalSteamId, config);
        return true;
    }

    public void ShutdownGameServer()
    {
        if (!_isGameServerInitialized)
        {
            return;
        }

        _isGameServerInitialized = false;
        _fabric.UnregisterGameServer(LocalSteamId);
        _fabric.UnregisterPeer(LocalSteamId);
    }

    public void RunGameServerCallbacks()
    {
    }

    public void AdvertiseGameServer(bool active, int currentPlayers, string mapName, string serverTags)
    {
        if (_isGameServerInitialized)
        {
            _fabric.AdvertiseGameServer(LocalSteamId, active, currentPlayers, mapName, serverTags);
        }
    }

    public void SetGameServerKeyValue(string key, string value)
    {
        if (_isGameServerInitialized)
        {
            _fabric.SetGameServerKeyValue(LocalSteamId, key, value);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        ShutdownGameServer();
        Shutdown();
        _disposed = true;
    }

    private bool IsActiveTransportPeer() => !_disposed && (_isInitialized || _isGameServerInitialized);
}
