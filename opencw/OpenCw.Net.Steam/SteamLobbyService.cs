using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;

namespace OpenCommonwealth.Net.Steam;

public sealed record SteamLobbyJoinResult(
    bool Succeeded,
    SteamLobbyId LobbyId,
    SteamId64 HostSteamId,
    DisconnectReason FailureReason,
    string Detail,
    ModParityResult? ParityResult,
    SteamLobbyInfo? LobbyInfo,
    NetEndpoint ConnectEndpoint);

public sealed class SteamLobbyService
{
    public const string KeyPluginHash = "plugin_hash";
    public const string KeyRadiclePin = "radicle_pin";
    public const string KeyQuestMode = "quest_mode";
    public const string KeyProtocolVersion = "protocol_ver";
    public const string KeyMaxPlayers = "max_players";
    public const string KeyServerName = "server_name";
    public const string KeyHostSteamId = "host_steam_id";
    public const string KeyConnect = "connect";
    public const string KeyStatus = "status";
    public const string KeyPlayerGroup = "steam_player_group";
    public const string KeyPlayerGroupSize = "steam_player_group_size";

    private readonly ISteamNativeApi _steam;
    private readonly uint _appId;
    private readonly List<SteamLobbyJoinRequestedEvent> _inviteScratch = new();

    public SteamLobbyService(ISteamNativeApi steam, uint appId = SteamFlatNativeApi.SpacewarDevAppId)
    {
        ArgumentNullException.ThrowIfNull(steam);
        _steam = steam;
        _appId = appId == 0u ? SteamFlatNativeApi.SpacewarDevAppId : appId;
    }

    public SteamLobbyId CurrentLobbyId { get; private set; } = SteamLobbyId.Invalid;

    public bool IsInLobby => CurrentLobbyId.IsValid;

    public bool IsLobbyOwner => IsInLobby && _steam.GetLobbyOwner(CurrentLobbyId) == _steam.LocalSteamId;

    public bool IsOverlayEnabled => _steam.IsOverlayEnabled;

    public SteamLobbyJoinResult? LastJoinResult { get; private set; }

    public event Action<SteamLobbyJoinRequestedEvent>? LobbyJoinRequested;

    public int PollIncomingInvites()
    {
        if (!_steam.IsInitialized)
        {
            return 0;
        }

        _inviteScratch.Clear();
        _steam.DrainLobbyJoinRequestedEvents(_inviteScratch);
        if (_inviteScratch.Count == 0)
        {
            return 0;
        }

        for (var i = 0; i < _inviteScratch.Count; i++)
        {
            LobbyJoinRequested?.Invoke(_inviteScratch[i]);
        }

        return _inviteScratch.Count;
    }

    public SteamLobbyInfo? CreateCoOpLobby(
        SteamLobbyPrivacy privacy,
        int maxPlayers,
        ServerModManifest localManifest,
        QuestSyncMode questMode = QuestSyncMode.SharedWorld,
        string serverName = "GardenEngine Co-Op")
    {
        ArgumentNullException.ThrowIfNull(localManifest);
        if (maxPlayers <= 0)
        {
            return null;
        }

        if (!_steam.IsInitialized && !_steam.Initialize(_appId))
        {
            return null;
        }

        if (IsInLobby)
        {
            LeaveLobby();
        }

        var lobbyId = _steam.CreateLobby(privacy, maxPlayers);
        if (!lobbyId.IsValid)
        {
            return null;
        }

        CurrentLobbyId = lobbyId;
        var resolvedName = string.IsNullOrWhiteSpace(serverName) ? "GardenEngine Co-Op" : serverName;
        var resolvedHash = string.IsNullOrEmpty(localManifest.PluginsHash)
            ? ServerModManifest.ComputePluginsHash(localManifest.Plugins)
            : localManifest.PluginsHash;

        _steam.SetLobbyData(lobbyId, KeyPluginHash, resolvedHash);
        _steam.SetLobbyData(lobbyId, KeyRadiclePin, localManifest.RadicleCommit ?? string.Empty);
        _steam.SetLobbyData(lobbyId, KeyQuestMode, questMode.ToString());
        _steam.SetLobbyData(lobbyId, KeyProtocolVersion, localManifest.ProtocolVersion.ToString(CultureInfo.InvariantCulture));
        _steam.SetLobbyData(lobbyId, KeyMaxPlayers, maxPlayers.ToString(CultureInfo.InvariantCulture));
        _steam.SetLobbyData(lobbyId, KeyServerName, resolvedName);
        _steam.SetLobbyData(lobbyId, KeyHostSteamId, _steam.LocalSteamId.ToString());

        UpdateRichPresence(
            string.Create(CultureInfo.InvariantCulture, $"Hosting Co-Op (1/{maxPlayers})"),
            currentPlayers: 1,
            maxPlayers: maxPlayers);

        if (_steam.TryGetLobbyInfo(lobbyId, out var info))
        {
            return info;
        }

        var fallbackMeta = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [KeyPluginHash] = resolvedHash,
            [KeyRadiclePin] = localManifest.RadicleCommit ?? string.Empty,
            [KeyQuestMode] = questMode.ToString(),
            [KeyProtocolVersion] = localManifest.ProtocolVersion.ToString(CultureInfo.InvariantCulture),
            [KeyMaxPlayers] = maxPlayers.ToString(CultureInfo.InvariantCulture),
            [KeyServerName] = resolvedName,
            [KeyHostSteamId] = _steam.LocalSteamId.ToString(),
        };
        return new SteamLobbyInfo(lobbyId, _steam.LocalSteamId, privacy, maxPlayers, 1, fallbackMeta);
    }

    public SteamLobbyJoinResult JoinLobbyWithParityCheck(SteamLobbyId lobbyId, ServerModManifest localManifest)
    {
        ArgumentNullException.ThrowIfNull(localManifest);

        if (!lobbyId.IsValid)
        {
            return RecordJoinResult(Failure(
                lobbyId,
                DisconnectReason.TransportError,
                "Invalid Steam lobby ID.",
                parity: null,
                lobbyInfo: null));
        }

        if (!_steam.IsInitialized && !_steam.Initialize(_appId))
        {
            return RecordJoinResult(Failure(
                lobbyId,
                DisconnectReason.TransportError,
                "Steam API is unavailable or not initialized.",
                parity: null,
                lobbyInfo: null));
        }

        if (_steam.TryGetLobbyInfo(lobbyId, out var preJoinInfo) && preJoinInfo.Metadata.Count > 0)
        {
            var preParity = VerifyLobbyMetadataParity(localManifest, preJoinInfo.Metadata);
            if (!preParity.IsMatch)
            {
                var reason = HasProtocolMismatch(preParity)
                    ? DisconnectReason.ProtocolMismatch
                    : DisconnectReason.ModMismatch;
                return RecordJoinResult(Failure(
                    lobbyId,
                    reason,
                    preParity.FormatSummary(),
                    preParity,
                    preJoinInfo));
            }
        }

        if (IsInLobby && CurrentLobbyId != lobbyId)
        {
            LeaveLobby();
        }

        if (!_steam.JoinLobby(lobbyId))
        {
            var isFull = _steam.TryGetLobbyInfo(lobbyId, out var failedInfo) &&
                         failedInfo.MaxMembers > 0 &&
                         failedInfo.MemberCount >= failedInfo.MaxMembers;
            return RecordJoinResult(Failure(
                lobbyId,
                isFull ? DisconnectReason.ServerFull : DisconnectReason.TransportError,
                isFull ? "Steam lobby is full." : "Failed to join Steam lobby.",
                parity: null,
                lobbyInfo: failedInfo.LobbyId.IsValid ? failedInfo : null));
        }

        var metadata = _steam.GetAllLobbyData(lobbyId);
        var parity = VerifyLobbyMetadataParity(localManifest, metadata);
        if (!parity.IsMatch)
        {
            _steam.LeaveLobby(lobbyId);
            var reason = HasProtocolMismatch(parity)
                ? DisconnectReason.ProtocolMismatch
                : DisconnectReason.ModMismatch;
            _steam.TryGetLobbyInfo(lobbyId, out var mismatchInfo);
            return RecordJoinResult(Failure(
                lobbyId,
                reason,
                parity.FormatSummary(),
                parity,
                mismatchInfo.LobbyId.IsValid ? mismatchInfo : null));
        }

        CurrentLobbyId = lobbyId;
        var hostSteamId = ResolveLobbyHostSteamId(lobbyId, metadata);
        _steam.TryGetLobbyInfo(lobbyId, out var joinedInfo);

        UpdateRichPresence(
            "In Co-Op",
            currentPlayers: joinedInfo.LobbyId.IsValid ? joinedInfo.MemberCount : null,
            maxPlayers: joinedInfo.LobbyId.IsValid ? joinedInfo.MaxMembers : null);

        var endpoint = new NetEndpoint(
            NetEndpointKind.SteamP2p,
            Host: string.Empty,
            Port: 0,
            SteamId: hostSteamId.Value,
            LobbyId: lobbyId.Value);

        return RecordJoinResult(new SteamLobbyJoinResult(
            Succeeded: true,
            LobbyId: lobbyId,
            HostSteamId: hostSteamId,
            FailureReason: DisconnectReason.Graceful,
            Detail: "Joined Steam Co-Op lobby.",
            ParityResult: parity,
            LobbyInfo: joinedInfo.LobbyId.IsValid ? joinedInfo : null,
            ConnectEndpoint: endpoint));
    }

    public void LeaveLobby()
    {
        if (CurrentLobbyId.IsValid)
        {
            _steam.LeaveLobby(CurrentLobbyId);
            CurrentLobbyId = SteamLobbyId.Invalid;
        }

        _steam.ClearRichPresence();
    }

    public bool InviteFriendViaOverlay() => InviteFriendViaOverlay(out _);

    public bool InviteFriendViaOverlay(out string statusMessage)
    {
        if (!IsInLobby)
        {
            statusMessage = "No active Steam lobby.";
            return false;
        }

        if (!_steam.IsOverlayEnabled)
        {
            statusMessage = "Steam Overlay is disabled. Enable the Steam Overlay in Steam Settings or share your Join Code.";
            return false;
        }

        if (_steam.ActivateGameOverlayInviteDialog(CurrentLobbyId))
        {
            statusMessage = "Opened Steam Invite Overlay.";
            return true;
        }

        statusMessage = "Steam Overlay is disabled. Enable the Steam Overlay in Steam Settings or share your Join Code.";
        return false;
    }

    public IReadOnlyList<SteamLobbyInfo> FindCompatibleLobbies(
        ServerModManifest localManifest,
        QuestSyncMode? questModeFilter = null)
    {
        ArgumentNullException.ThrowIfNull(localManifest);
        if (!_steam.IsInitialized && !_steam.Initialize(_appId))
        {
            return Array.Empty<SteamLobbyInfo>();
        }

        var resolvedHash = string.IsNullOrEmpty(localManifest.PluginsHash)
            ? ServerModManifest.ComputePluginsHash(localManifest.Plugins)
            : localManifest.PluginsHash;

        var filters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [KeyProtocolVersion] = localManifest.ProtocolVersion.ToString(CultureInfo.InvariantCulture),
            [KeyRadiclePin] = localManifest.RadicleCommit ?? string.Empty,
            [KeyPluginHash] = resolvedHash,
        };

        if (questModeFilter.HasValue)
        {
            filters[KeyQuestMode] = questModeFilter.Value.ToString();
        }

        return _steam.RequestLobbyList(filters);
    }

    public bool UpdateRichPresence(string status, int? currentPlayers = null, int? maxPlayers = null)
    {
        if (!_steam.IsInitialized)
        {
            return false;
        }

        var ok = _steam.SetRichPresence(KeyStatus, status ?? string.Empty);
        if (CurrentLobbyId.IsValid)
        {
            var lobbyText = CurrentLobbyId.ToString();
            ok &= _steam.SetRichPresence(KeyConnect, $"+connect_lobby {lobbyText}");
            ok &= _steam.SetRichPresence(KeyPlayerGroup, lobbyText);
            if (currentPlayers.HasValue && currentPlayers.Value > 0)
            {
                ok &= _steam.SetRichPresence(
                    KeyPlayerGroupSize,
                    currentPlayers.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        _ = maxPlayers;
        return ok;
    }

    public static ModParityResult VerifyLobbyMetadataParity(
        ServerModManifest localManifest,
        IReadOnlyDictionary<string, string> lobbyMetadata)
    {
        ArgumentNullException.ThrowIfNull(localManifest);
        ArgumentNullException.ThrowIfNull(lobbyMetadata);

        var mismatches = new List<ModParityMismatch>();

        if (!lobbyMetadata.TryGetValue(KeyProtocolVersion, out var remoteProtocolRaw) ||
            !ushort.TryParse(remoteProtocolRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var remoteProtocol))
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.ProtocolVersionMismatch,
                string.Empty,
                $"lobby missing or invalid {KeyProtocolVersion} metadata"));
        }
        else if (remoteProtocol != localManifest.ProtocolVersion)
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.ProtocolVersionMismatch,
                string.Empty,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"local protocol {localManifest.ProtocolVersion} does not match lobby protocol {remoteProtocol}")));
        }

        lobbyMetadata.TryGetValue(KeyRadiclePin, out var remoteRadiclePin);
        var localPin = localManifest.RadicleCommit ?? string.Empty;
        var expectedPin = remoteRadiclePin ?? string.Empty;
        if (!string.Equals(localPin, expectedPin, StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.RadicleCommitMismatch,
                string.Empty,
                $"local Radicle pin '{localPin}' does not match lobby '{expectedPin}'"));
        }

        lobbyMetadata.TryGetValue(KeyPluginHash, out var remotePluginHash);
        var localHash = string.IsNullOrEmpty(localManifest.PluginsHash)
            ? ServerModManifest.ComputePluginsHash(localManifest.Plugins)
            : localManifest.PluginsHash;
        var expectedHash = remotePluginHash ?? string.Empty;
        if (!string.Equals(localHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add(new ModParityMismatch(
                ModParityMismatchKind.PluginsHashMismatch,
                string.Empty,
                $"local plugins hash '{localHash}' does not match lobby '{expectedHash}'"));
        }

        return new ModParityResult(mismatches.Count == 0, mismatches);
    }

    public static SteamLobbyId ParseConnectLobbyArg(IEnumerable<string>? args)
    {
        return TryParseConnectLobbyArg(args, out var lobbyId) ? lobbyId : SteamLobbyId.Invalid;
    }

    public static bool TryParseConnectLobbyArg(IEnumerable<string>? args, out SteamLobbyId lobbyId)
    {
        lobbyId = SteamLobbyId.Invalid;
        if (args == null)
        {
            return false;
        }

        var expectNext = false;
        foreach (var rawArg in args)
        {
            if (string.IsNullOrWhiteSpace(rawArg))
            {
                continue;
            }

            var arg = rawArg.Trim();
            if (expectNext)
            {
                if (SteamLobbyId.TryParse(arg, out lobbyId))
                {
                    return true;
                }

                expectNext = false;
            }

            if (string.Equals(arg, "+connect_lobby", StringComparison.OrdinalIgnoreCase))
            {
                expectNext = true;
                continue;
            }

            if (arg.StartsWith("+connect_lobby=", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg["+connect_lobby=".Length..].Trim();
                if (SteamLobbyId.TryParse(value, out lobbyId))
                {
                    return true;
                }
            }
            else if (arg.StartsWith("+connect_lobby ", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg["+connect_lobby ".Length..].Trim();
                if (SteamLobbyId.TryParse(value, out lobbyId))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private SteamId64 ResolveLobbyHostSteamId(SteamLobbyId lobbyId, IReadOnlyDictionary<string, string> metadata)
    {
        var owner = _steam.GetLobbyOwner(lobbyId);
        if (owner.IsValid)
        {
            return owner;
        }

        if (metadata.TryGetValue(KeyHostSteamId, out var rawHost) &&
            SteamId64.TryParse(rawHost, out var parsedHost))
        {
            return parsedHost;
        }

        return SteamId64.Invalid;
    }

    private SteamLobbyJoinResult RecordJoinResult(SteamLobbyJoinResult result)
    {
        LastJoinResult = result;
        return result;
    }

    private static bool HasProtocolMismatch(ModParityResult parity)
    {
        for (var i = 0; i < parity.Mismatches.Count; i++)
        {
            if (parity.Mismatches[i].Kind == ModParityMismatchKind.ProtocolVersionMismatch)
            {
                return true;
            }
        }

        return false;
    }

    private static SteamLobbyJoinResult Failure(
        SteamLobbyId lobbyId,
        DisconnectReason reason,
        string detail,
        ModParityResult? parity,
        SteamLobbyInfo? lobbyInfo)
    {
        return new SteamLobbyJoinResult(
            Succeeded: false,
            LobbyId: lobbyId,
            HostSteamId: SteamId64.Invalid,
            FailureReason: reason,
            Detail: detail,
            ParityResult: parity,
            LobbyInfo: lobbyInfo,
            ConnectEndpoint: NetEndpoint.Loopback);
    }
}
