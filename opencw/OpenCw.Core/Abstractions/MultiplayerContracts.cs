using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace OpenCommonwealth.Core;

public readonly record struct PlayerId(uint Value)
{
    public static PlayerId None => new(0u);

    public static PlayerId Primary => new(1u);

    public bool IsValid => Value != 0u;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

public readonly record struct PeerId(uint Value)
{
    public static PeerId None => new(0u);

    public static PeerId LoopbackHost => new(1u);

    public bool IsValid => Value != 0u;

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

public enum SessionRole
{
    SinglePlayer,
    ListenHost,
    DedicatedServer,
    Client,
}

public enum PlayerControlAuthority
{
    LocalPredicted,
    RemoteReplicated,
    ServerAuthoritative,
}

public enum QuestSyncMode
{
    SharedWorld,
    PerParty,
    Sandbox,
}

public enum VatsMode
{
    SlowMotion,
    RealTime,
    ConsensusSlowMotion,
    Disabled,
}

public enum PvpMode
{
    Off,
    Consent,
    Full,
}

public enum DeliveryChannel
{
    Control,
    WorldEvents,
    Gameplay,
    Snapshots,
}

public enum NetEndpointKind
{
    Loopback,
    UdpIpPort,
    SteamP2p,
    SteamLobby,
    RelayJoinCode,
}

public readonly record struct NetEndpoint(
    NetEndpointKind Kind,
    string Host = "",
    ushort Port = 0,
    ulong SteamId = 0,
    ulong LobbyId = 0,
    string JoinCode = "")
{
    public static NetEndpoint Loopback => new(NetEndpointKind.Loopback);

    public static NetEndpoint ForJoinCode(string joinCode, string relayHost = "", ushort relayPort = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(joinCode);
        return new NetEndpoint(
            NetEndpointKind.RelayJoinCode,
            relayHost ?? string.Empty,
            relayPort,
            0UL,
            0UL,
            joinCode.Trim());
    }
}

public enum AccountPlatform
{
    Local,
    Steam,
    Gog,
}

public readonly record struct CrossPlayAccountId(AccountPlatform Platform, string Id)
{
    public static CrossPlayAccountId Empty => new(AccountPlatform.Local, string.Empty);

    public bool IsValid => !string.IsNullOrWhiteSpace(Id);

    public static CrossPlayAccountId ForSteam(ulong steamId) =>
        new(AccountPlatform.Steam, steamId.ToString(CultureInfo.InvariantCulture));

    public static CrossPlayAccountId ForGog(string id) =>
        new(AccountPlatform.Gog, (id ?? string.Empty).Trim());

    public static CrossPlayAccountId ForLocal(string id) =>
        new(AccountPlatform.Local, (id ?? string.Empty).Trim());

    public string Format()
    {
        var trimmed = (Id ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        return string.Concat(PlatformPrefix(Platform), ":", trimmed);
    }

    public override string ToString() => Format();

    public static bool TryParse(string? value, out CrossPlayAccountId accountId)
    {
        accountId = Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var span = value.AsSpan().Trim();
        var colon = span.IndexOf(':');
        if (colon <= 0 || colon >= span.Length - 1)
        {
            return false;
        }

        var prefix = span[..colon].Trim();
        var idSpan = span[(colon + 1)..].Trim();
        if (idSpan.IsEmpty)
        {
            return false;
        }

        AccountPlatform platform;
        if (prefix.Equals("steam".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            platform = AccountPlatform.Steam;
        }
        else if (prefix.Equals("gog".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            platform = AccountPlatform.Gog;
        }
        else if (prefix.Equals("local".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            platform = AccountPlatform.Local;
        }
        else
        {
            return false;
        }

        accountId = new CrossPlayAccountId(platform, idSpan.ToString());
        return true;
    }

    public string ToSafeFileName()
    {
        var prefix = PlatformPrefix(Platform);
        var trimmed = (Id ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return string.Concat(prefix, "_unknown");
        }

        var builder = new StringBuilder(trimmed.Length);
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('_');
            }
        }

        var sanitized = builder.ToString().Trim('_');
        var changed = !string.Equals(sanitized, trimmed, StringComparison.Ordinal);
        if (sanitized.Length == 0)
        {
            sanitized = "unknown";
            changed = true;
        }

        if (changed)
        {
            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed));
            var suffix = Convert.ToHexString(hashBytes, 0, 4);
            return string.Concat(prefix, "_", sanitized, "_", suffix);
        }

        return string.Concat(prefix, "_", sanitized);
    }

    private static string PlatformPrefix(AccountPlatform platform) => platform switch
    {
        AccountPlatform.Steam => "steam",
        AccountPlatform.Gog => "gog",
        _ => "local",
    };
}

public enum DisconnectReason
{
    Graceful,
    Timeout,
    ModMismatch,
    Kicked,
    Banned,
    ServerFull,
    AuthFailed,
    ProtocolMismatch,
    HostShutdown,
    TransportError,
}

public readonly record struct NetListenConfig(
    ushort Port = 27015,
    int MaxPeers = 8,
    bool UseSteamP2p = false,
    bool EnableLanDiscovery = true,
    string ServerName = "GardenEngine Server",
    bool EnableCrossPlayUdp = true,
    string RelayEndpoint = "",
    bool AllowGuestsAdvanceMainQuest = true,
    bool SyncQuestProgressToGuests = true)
{
    public NetListenConfig()
        : this(27015, 8, false, true, "GardenEngine Server", true, "", true, true)
    {
    }

    public static NetListenConfig Default => new();
}

public interface INetEventSink
{
    void OnPeerConnected(PeerId peer, string accountId);

    void OnPeerDisconnected(PeerId peer, DisconnectReason reason, string detail);

    void OnDataReceived(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel);
}

public interface INetTransport : IDisposable
{
    bool IsRunning { get; }

    bool IsServer { get; }

    bool StartServer(NetListenConfig config);

    bool Connect(NetEndpoint endpoint);

    void Stop();

    void PollEvents(INetEventSink sink);

    bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel);

    void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null);

    void Disconnect(PeerId peer, DisconnectReason reason, string detail = "");

    int GetRoundTripTimeMs(PeerId peer);
}

public interface IPlayerContextScope
{
    PlayerId ActivePlayerId { get; }

    string ActivePlayerRefKey { get; }

    IDisposable Push(PlayerId playerId, string playerRefKey);
}

public sealed class AsyncLocalPlayerContextScope : IPlayerContextScope
{
    public static readonly string DefaultPrimaryPlayerRefKey = new EngineFormKey("Fallout4.esm", 0x14u).ToString();

    public static AsyncLocalPlayerContextScope Current { get; } = new();

    private readonly AsyncLocal<Frame?> _current = new();

    public PlayerId ActivePlayerId => _current.Value?.PlayerId ?? PlayerId.Primary;

    public string ActivePlayerRefKey => _current.Value?.PlayerRefKey ?? DefaultPrimaryPlayerRefKey;

    public IDisposable Push(PlayerId playerId, string playerRefKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerRefKey);
        var token = new object();
        var previous = _current.Value;
        var frame = new Frame(token, playerId, playerRefKey, previous);
        _current.Value = frame;
        return new ScopeToken(this, token);
    }

    private void Pop(object token)
    {
        var head = _current.Value;
        if (head is not null && ReferenceEquals(head.Token, token))
        {
            _current.Value = head.Previous;
            return;
        }

        _current.Value = RemoveFrame(head, token);
    }

    private static Frame? RemoveFrame(Frame? head, object token)
    {
        if (head is null)
        {
            return null;
        }

        if (ReferenceEquals(head.Token, token))
        {
            return head.Previous;
        }

        var nextPrevious = RemoveFrame(head.Previous, token);
        if (ReferenceEquals(nextPrevious, head.Previous))
        {
            return head;
        }

        return new Frame(head.Token, head.PlayerId, head.PlayerRefKey, nextPrevious);
    }

    private sealed class Frame(object token, PlayerId playerId, string playerRefKey, Frame? previous)
    {
        public object Token { get; } = token;

        public PlayerId PlayerId { get; } = playerId;

        public string PlayerRefKey { get; } = playerRefKey;

        public Frame? Previous { get; } = previous;
    }

    private sealed class ScopeToken(AsyncLocalPlayerContextScope owner, object token) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            owner.Pop(token);
        }
    }
}
