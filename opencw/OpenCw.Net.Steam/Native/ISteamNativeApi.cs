namespace OpenCommonwealth.Net.Steam;

public interface ISteamNativeApi : IDisposable
{
    bool IsAvailable { get; }

    bool IsInitialized { get; }

    bool IsOverlayEnabled { get; }

    bool IsGameServerInitialized { get; }

    uint ActiveAppId { get; }

    SteamId64 LocalSteamId { get; }

    string PersonaName { get; }

    bool Initialize(uint appId = 480u);

    void Shutdown();

    void RunCallbacks();

    SteamListenSocket CreateListenSocketP2P(int localVirtualPort);

    SteamListenSocket CreateListenSocketIP(string bindIp, ushort port);

    SteamNetConnection ConnectP2P(SteamId64 remoteSteamId, int remoteVirtualPort);

    SteamNetConnection ConnectByIPAddress(string ipAddress, ushort port);

    bool AcceptConnection(SteamNetConnection connection);

    bool CloseConnection(SteamNetConnection connection, int reason, string debugMessage, bool enableLinger);

    bool CloseListenSocket(SteamListenSocket socket);

    SteamPollGroup CreatePollGroup();

    bool DestroyPollGroup(SteamPollGroup pollGroup);

    bool SetConnectionPollGroup(SteamNetConnection connection, SteamPollGroup pollGroup);

    bool SendMessageToConnection(
        SteamNetConnection connection,
        ReadOnlySpan<byte> payload,
        SteamSendFlags sendFlags,
        int channel = 0);

    int ReceiveMessagesOnPollGroup(
        SteamPollGroup pollGroup,
        List<SteamReceivedMessage> destination,
        int maxMessages);

    bool GetConnectionRealTimeStatus(
        SteamNetConnection connection,
        out SteamConnectionRealTimeStatus status);

    void DrainConnectionStatusEvents(List<SteamConnectionStatusEvent> destination);

    void DrainLobbyJoinRequestedEvents(List<SteamLobbyJoinRequestedEvent> destination);

    void DrainAuthTicketValidationEvents(List<SteamAuthTicketValidationEvent> destination);

    SteamLobbyId CreateLobby(SteamLobbyPrivacy privacy, int maxMembers);

    bool JoinLobby(SteamLobbyId lobbyId);

    void LeaveLobby(SteamLobbyId lobbyId);

    bool SetLobbyData(SteamLobbyId lobbyId, string key, string value);

    string GetLobbyData(SteamLobbyId lobbyId, string key);

    IReadOnlyDictionary<string, string> GetAllLobbyData(SteamLobbyId lobbyId);

    IReadOnlyList<SteamLobbyInfo> RequestLobbyList(IReadOnlyDictionary<string, string>? stringFilters = null);

    SteamId64 GetLobbyOwner(SteamLobbyId lobbyId);

    int GetNumLobbyMembers(SteamLobbyId lobbyId);

    bool TryGetLobbyInfo(SteamLobbyId lobbyId, out SteamLobbyInfo info);

    bool ActivateGameOverlayInviteDialog(SteamLobbyId lobbyId);

    bool SetRichPresence(string key, string value);

    void ClearRichPresence();

    SteamAuthTicket GetAuthSessionTicket(SteamId64 targetIdentity);

    void CancelAuthTicket(SteamAuthTicketHandle handle);

    SteamAuthBeginResult BeginAuthSession(ReadOnlySpan<byte> ticket, SteamId64 claimedSteamId);

    void EndAuthSession(SteamId64 steamId);

    bool InitGameServer(SteamGameServerConfig config);

    void ShutdownGameServer();

    void RunGameServerCallbacks();

    void AdvertiseGameServer(bool active, int currentPlayers, string mapName, string serverTags);

    void SetGameServerKeyValue(string key, string value);
}
