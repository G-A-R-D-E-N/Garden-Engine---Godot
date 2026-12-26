using System.Globalization;

namespace OpenCommonwealth.Net.Steam;

public readonly record struct SteamId64(ulong Value)
{
    public static SteamId64 Invalid => new(0UL);

    public bool IsValid => Value != 0UL;

    public string ToAccountId() =>
        IsValid ? string.Create(CultureInfo.InvariantCulture, $"steam:{Value}") : string.Empty;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out SteamId64 steamId)
    {
        steamId = Invalid;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.AsSpan().Trim();
        if (trimmed.StartsWith("steam:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[6..];
        }

        if (!ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0UL)
        {
            return false;
        }

        steamId = new SteamId64(parsed);
        return true;
    }
}

public readonly record struct SteamLobbyId(ulong Value)
{
    public static SteamLobbyId Invalid => new(0UL);

    public bool IsValid => Value != 0UL;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out SteamLobbyId lobbyId)
    {
        lobbyId = Invalid;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.AsSpan().Trim();
        if (!ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0UL)
        {
            return false;
        }

        lobbyId = new SteamLobbyId(parsed);
        return true;
    }
}

public readonly record struct SteamListenSocket(uint Handle)
{
    public static SteamListenSocket Invalid => new(0u);

    public bool IsValid => Handle != 0u;
}

public readonly record struct SteamNetConnection(uint Handle)
{
    public static SteamNetConnection Invalid => new(0u);

    public bool IsValid => Handle != 0u;
}

public readonly record struct SteamPollGroup(uint Handle)
{
    public static SteamPollGroup Invalid => new(0u);

    public bool IsValid => Handle != 0u;
}

public readonly record struct SteamAuthTicketHandle(uint Value)
{
    public static SteamAuthTicketHandle Invalid => new(0u);

    public bool IsValid => Value != 0u;
}

public readonly record struct SteamAuthTicket(SteamAuthTicketHandle Handle, byte[] Data)
{
    public static SteamAuthTicket Invalid => new(SteamAuthTicketHandle.Invalid, Array.Empty<byte>());

    public bool IsValid => Handle.IsValid && Data is { Length: > 0 };
}

public enum SteamLobbyPrivacy
{
    Private = 0,
    FriendsOnly = 1,
    Public = 2,
}

[Flags]
public enum SteamSendFlags
{
    Unreliable = 0,
    NoNagle = 1,
    NoDelay = 4,
    UnreliableNoDelay = Unreliable | NoDelay | NoNagle,
    Reliable = 8,
    ReliableNoNagle = Reliable | NoNagle,
}

public enum SteamConnectionState
{
    None = 0,
    Connecting = 1,
    FindingRoute = 2,
    Connected = 3,
    ClosedByPeer = 4,
    ProblemDetectedLocally = 5,
}

public enum SteamAuthBeginResult
{
    Ok = 0,
    InvalidTicket = 1,
    DuplicateRequest = 2,
    InvalidVersion = 3,
    GameMismatch = 4,
    ExpiredTicket = 5,
}

public readonly record struct SteamReceivedMessage(
    SteamNetConnection Connection,
    SteamId64 RemoteSteamId,
    byte[] Payload,
    int Channel,
    long ReceiveTimestampUs);

public readonly record struct SteamConnectionStatusEvent(
    SteamNetConnection Connection,
    SteamListenSocket ListenSocket,
    SteamId64 RemoteSteamId,
    SteamConnectionState OldState,
    SteamConnectionState NewState,
    int EndReason,
    string DebugMessage);

public readonly record struct SteamConnectionRealTimeStatus(
    SteamConnectionState State,
    int PingMs,
    float ConnectionQualityLocal,
    float ConnectionQualityRemote,
    float OutPacketsPerSec,
    float InPacketsPerSec,
    int PendingUnreliableBytes,
    int PendingReliableBytes);

public sealed record SteamLobbyInfo(
    SteamLobbyId LobbyId,
    SteamId64 OwnerSteamId,
    SteamLobbyPrivacy Privacy,
    int MaxMembers,
    int MemberCount,
    IReadOnlyDictionary<string, string> Metadata);

public readonly record struct SteamGameServerConfig(
    uint AppId,
    string BindIp,
    ushort GamePort,
    ushort QueryPort,
    string ServerName,
    string MapName,
    string GameDescription,
    string Version,
    int MaxPlayers,
    bool Secure,
    bool PasswordProtected)
{
    public static SteamGameServerConfig Default => new(
        AppId: 480u,
        BindIp: "0.0.0.0",
        GamePort: 27015,
        QueryPort: 27016,
        ServerName: "GardenEngine Dedicated Server",
        MapName: "Commonwealth",
        GameDescription: "OpenCommonwealth Dedicated",
        Version: "1.0.0.0",
        MaxPlayers: 8,
        Secure: true,
        PasswordProtected: false);
}

public readonly record struct SteamLobbyJoinRequestedEvent(
    SteamLobbyId LobbyId,
    SteamId64 FriendSteamId);

public enum SteamAuthSessionResponse
{
    Ok = 0,
    UserNotConnectedToSteam = 1,
    NoLicenseOrExpired = 2,
    VacBanned = 3,
    LoggedInElseWhere = 4,
    VacCheckTimedOut = 5,
    AuthTicketCanceled = 6,
    AuthTicketInvalidAlreadyUsed = 7,
    AuthTicketInvalid = 8,
    PublisherIssuedBan = 9,
}

public readonly record struct SteamAuthTicketValidationEvent(
    SteamId64 SteamId,
    SteamAuthSessionResponse Response,
    SteamId64 OwnerSteamId);

public sealed record SteamGameServerAdvertisement(
    SteamId64 ServerSteamId,
    SteamGameServerConfig Config,
    bool IsActive,
    int CurrentPlayers,
    string MapName,
    string ServerTags,
    IReadOnlyDictionary<string, string> KeyValues);
