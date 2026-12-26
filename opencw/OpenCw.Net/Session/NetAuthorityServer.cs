using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;
using OpenCommonwealth.Net.Interest;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Replication;

namespace OpenCommonwealth.Net.Session;

public sealed record NetServerConfig(
    NetListenConfig Listen,
    ServerModManifest Manifest,
    QuestSyncMode QuestSyncMode = QuestSyncMode.SharedWorld,
    VatsMode VatsMode = VatsMode.RealTime,
    PvpMode PvpMode = PvpMode.Off,
    int TickRateHz = 20,
    int MaxMessagesPerPeerPerSecond = 240,
    int MaxBytesPerPeerPerSecond = 131072,
    bool CheckPluginTimestamps = false,
    string DefaultWorldspaceKey = "Commonwealth",
    string? DefaultInteriorCellKey = null,
    EngineVector3 DefaultSpawnPosition = default,
    InterestConfig? Interest = null);

public sealed class ConnectedPeerSession
{
    internal ConnectedPeerSession(PeerId peer, string verifiedAccountId)
    {
        Peer = peer;
        VerifiedAccountId = (verifiedAccountId ?? string.Empty).Trim();
        HasVerifiedIdentity = !string.IsNullOrWhiteSpace(VerifiedAccountId) &&
            !VerifiedAccountId.StartsWith("udp:", StringComparison.OrdinalIgnoreCase) &&
            !VerifiedAccountId.StartsWith("relay:", StringComparison.OrdinalIgnoreCase);
        AccountId = VerifiedAccountId;
        DisplayName = VerifiedAccountId;
        WorldspaceKey = "Commonwealth";
        HealthNormalized = 1.0f;
    }

    public PeerId Peer { get; }

    public PlayerId Player { get; internal set; } = PlayerId.None;

    public uint EntityId { get; internal set; }

    public string VerifiedAccountId { get; }

    public bool HasVerifiedIdentity { get; internal set; }

    public string AccountId { get; internal set; }

    public string DisplayName { get; internal set; }

    public bool HandshakeComplete { get; internal set; }

    public uint LastSyncedFormKeyId { get; internal set; }

    public uint LastAckInputSequence { get; internal set; }

    public string WorldspaceKey { get; set; }

    public string? InteriorCellKey { get; set; }

    public int ExteriorGridX { get; set; }

    public int ExteriorGridY { get; set; }

    public EngineVector3 Position { get; set; }

    public double YawRad { get; set; }

    public double PitchRad { get; set; }

    public byte LocomotionFlags { get; set; }

    public float SpeedMps { get; set; }

    public float HealthNormalized { get; set; }

    public uint ActiveWeaponFormId { get; set; }

    internal double RateWindowStartSeconds { get; set; }

    internal int MessagesInWindow { get; set; }

    internal int BytesInWindow { get; set; }
}

public sealed class NetAuthorityServer : INetEventSink, IDisposable
{
    private sealed record EntityMetadata(
        NetEntityState State,
        string RefKey,
        string BaseFormKey,
        string DisplayName,
        string WorldspaceKey,
        string? InteriorCellKey,
        int ExteriorGridX,
        int ExteriorGridY,
        float Priority);

    private readonly INetTransport _transport;
    private readonly IPlayerContextScope _playerContextScope;
    private readonly Dictionary<PeerId, ConnectedPeerSession> _sessions = new();
    private readonly Dictionary<uint, EntityMetadata> _entities = new();
    private readonly Dictionary<string, QuestStateDeltaMessage> _questStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly PacketWriter _sharedWriter = new(2048);
    private uint _nextPlayerIdValue = 1u;
    private uint _nextEntityIdValue = 1u;
    private ulong _currentTick;
    private double _elapsedSeconds;
    private bool _disposed;

    public NetAuthorityServer(
        INetTransport transport,
        NetServerConfig config,
        IPlayerContextScope? playerContextScope = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(config);
        _transport = transport;
        Config = config;
        _playerContextScope = playerContextScope ?? AsyncLocalPlayerContextScope.Current;
        FormKeys = new FormKeyTable();
        Interest = new InterestManager(config.Interest);
        Journal = new ReplicationJournal();
        ContainerTxGuard = new AtomicContainerTxGuard();
        DialogueLocks = new DialogueLockManager();
        LagCompensator = new CombatLagCompensator();
    }

    public INetTransport Transport => _transport;

    public NetServerConfig Config { get; }

    public FormKeyTable FormKeys { get; }

    public InterestManager Interest { get; }

    public ReplicationJournal Journal { get; }

    public AtomicContainerTxGuard ContainerTxGuard { get; }

    public DialogueLockManager DialogueLocks { get; }

    public CombatLagCompensator LagCompensator { get; }

    public ulong CurrentTick => _currentTick;

    public bool IsRunning => _transport.IsRunning;

    public int ConnectedPeerCount => _sessions.Count;

    public double GameHour { get; set; } = 8.0;

    public string WeatherFormKey { get; set; } = string.Empty;

    public Func<string, bool>? IsAccountBanned { get; set; }

    public Func<string, byte[], bool>? VerifyAuthTicket { get; set; }

    public Func<ConnectedPeerSession, WeaponFireReqMessage, DamageConfirmEventMessage?>? WeaponFireAuthorityHandler { get; set; }

    public Func<ConnectedPeerSession, EnterCellMessage, bool>? ValidateEnterCell { get; set; }

    public event Action<ConnectedPeerSession>? PeerJoined;

    public event Action<ConnectedPeerSession, DisconnectReason, string>? PeerLeft;

    public event Action<ConnectedPeerSession, INetMessage, DeliveryChannel>? MessageReceived;

    public event Action<ConnectedPeerSession, PlayerInputCmdMessage>? PlayerInputReceived;

    public event Action<ConnectedPeerSession, AdminCommandMessage>? AdminCommandReceived;

    public event Action<ReplicationBatch>? ReplicationBatchFlushed;

    public bool Start()
    {
        if (_disposed)
        {
            return false;
        }
        return _transport.StartServer(Config.Listen);
    }

    public void Stop()
    {
        _transport.Stop();
        _sessions.Clear();
        _entities.Clear();
        _questStates.Clear();
        Interest.Clear();
        Journal.Clear();
        DialogueLocks.Clear();
        LagCompensator.Clear();
    }

    public void UpsertQuestState(QuestStateDeltaMessage questState)
    {
        ArgumentNullException.ThrowIfNull(questState);
        if (!string.IsNullOrWhiteSpace(questState.QuestKey))
        {
            _questStates[questState.QuestKey.Trim()] = questState;
        }
    }

    public IReadOnlyList<QuestStateDeltaMessage> CaptureQuestStates()
    {
        if (_questStates.Count == 0)
        {
            return Array.Empty<QuestStateDeltaMessage>();
        }
        var list = new List<QuestStateDeltaMessage>(_questStates.Count);
        foreach (var state in _questStates.Values)
        {
            list.Add(state);
        }
        return list;
    }

    public void Tick(double deltaSeconds)
    {
        if (!_transport.IsRunning)
        {
            return;
        }
        if (deltaSeconds > 0.0 && double.IsFinite(deltaSeconds))
        {
            _elapsedSeconds += deltaSeconds;
        }
        _currentTick++;
        Journal.AdvanceTick(_currentTick);

        _transport.PollEvents(this);

        DialogueLocks.ExpireStaleLocks(_elapsedSeconds);
        SyncFormKeysToJoinedPeers();
        SyncSnapshotsAndAoi();

        var batch = Journal.FlushBatch();
        if (batch.Entries.Count > 0)
        {
            DeliverReplicationBatch(batch);
            ReplicationBatchFlushed?.Invoke(batch);
        }
    }

    public void UpsertWorldEntity(
        NetEntityState state,
        string refKey,
        string baseFormKey,
        string displayName,
        string worldspaceKey,
        string? interiorCellKey,
        int gridX,
        int gridY,
        float priority = 1.0f)
    {
        var metadata = new EntityMetadata(
            state,
            refKey ?? string.Empty,
            baseFormKey ?? string.Empty,
            displayName ?? string.Empty,
            worldspaceKey ?? string.Empty,
            interiorCellKey,
            gridX,
            gridY,
            priority);
        _entities[state.NetEntityId] = metadata;
        Interest.UpsertEntity(new TrackedNetEntity(
            state.NetEntityId,
            metadata.RefKey,
            metadata.WorldspaceKey,
            metadata.InteriorCellKey,
            gridX,
            gridY,
            state.Position,
            state.EntityKind,
            priority));
        if (!string.IsNullOrWhiteSpace(metadata.RefKey))
        {
            LagCompensator.RecordPose(metadata.RefKey, _elapsedSeconds * 1000.0, state.Position, state.YawRad, 0.35, 1.8);
        }
    }

    public void RemoveWorldEntity(uint netEntityId)
    {
        if (_entities.Remove(netEntityId, out var removed) && !string.IsNullOrWhiteSpace(removed.RefKey))
        {
            LagCompensator.RemoveActor(removed.RefKey);
        }
        Interest.RemoveEntity(netEntityId);
    }

    public bool TryGetSession(PeerId peer, out ConnectedPeerSession? session) => _sessions.TryGetValue(peer, out session);

    public IReadOnlyList<ConnectedPeerSession> GetConnectedSessions()
    {
        if (_sessions.Count == 0)
        {
            return Array.Empty<ConnectedPeerSession>();
        }
        var list = new List<ConnectedPeerSession>(_sessions.Count);
        foreach (var session in _sessions.Values)
        {
            list.Add(session);
        }
        return list;
    }

    public bool SendToPeer(PeerId peer, INetMessage message, DeliveryChannel? channel = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_transport.IsRunning)
        {
            return false;
        }
        _sharedWriter.Reset();
        NetMessageCodec.Write(_sharedWriter, message);
        var resolvedChannel = channel ?? NetMessageCodec.DefaultChannelFor(message.Kind);
        return _transport.Send(peer, _sharedWriter.WrittenSpan, resolvedChannel);
    }

    public void BroadcastMessage(INetMessage message, DeliveryChannel? channel = null, PeerId? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_transport.IsRunning)
        {
            return;
        }
        _sharedWriter.Reset();
        NetMessageCodec.Write(_sharedWriter, message);
        var resolvedChannel = channel ?? NetMessageCodec.DefaultChannelFor(message.Kind);
        foreach (var pair in _sessions)
        {
            if (!pair.Value.HandshakeComplete)
            {
                continue;
            }
            if (exclude.HasValue && exclude.Value == pair.Key)
            {
                continue;
            }
            _transport.Send(pair.Key, _sharedWriter.WrittenSpan, resolvedChannel);
        }
    }

    public void KickPeer(PeerId peer, DisconnectReason reason, string detail = "")
    {
        if (_sessions.TryGetValue(peer, out var session))
        {
            if (!session.HandshakeComplete)
            {
                SendToPeer(peer, new JoinRejectedMessage(reason, detail ?? string.Empty), DeliveryChannel.Control);
            }
            _transport.Disconnect(peer, reason, detail ?? string.Empty);
            RemoveSessionInternal(peer, reason, detail ?? string.Empty);
        }
        else
        {
            _transport.Disconnect(peer, reason, detail ?? string.Empty);
        }
    }

    public void OnPeerConnected(PeerId peer, string accountId)
    {
        var session = new ConnectedPeerSession(peer, accountId ?? string.Empty)
        {
            WorldspaceKey = Config.DefaultWorldspaceKey,
            InteriorCellKey = Config.DefaultInteriorCellKey,
            Position = Config.DefaultSpawnPosition,
            RateWindowStartSeconds = _elapsedSeconds,
        };
        _sessions[peer] = session;

        SendToPeer(peer, new ServerManifestMessage(
            Config.Manifest,
            Config.Listen.ServerName,
            CountJoinedPeers(),
            Config.Listen.MaxPeers,
            Config.QuestSyncMode,
            Config.VatsMode,
            Config.PvpMode), DeliveryChannel.Control);
    }

    public void OnPeerDisconnected(PeerId peer, DisconnectReason reason, string detail)
    {
        RemoveSessionInternal(peer, reason, detail ?? string.Empty);
    }

    public void OnDataReceived(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (!_sessions.TryGetValue(peer, out var session))
        {
            return;
        }

        if (!CheckRateLimit(session, payload.Length))
        {
            KickPeer(peer, DisconnectReason.Kicked, "Rate limit exceeded.");
            return;
        }

        if (!NetMessageCodec.TryDecode(payload, out var message) || message is null)
        {
            return;
        }

        if (!session.HandshakeComplete)
        {
            HandlePreJoinMessage(session, message);
            return;
        }

        var playerRefKey = session.Player == PlayerId.Primary
            ? AsyncLocalPlayerContextScope.DefaultPrimaryPlayerRefKey
            : string.Create(CultureInfo.InvariantCulture, $"player:{session.Player.Value}");

        using var scope = _playerContextScope.Push(session.Player, playerRefKey);

        if (message is PlayerInputCmdMessage input)
        {
            if (input.Sequence <= session.LastAckInputSequence)
            {
                return;
            }
            session.LastAckInputSequence = input.Sequence;
            session.YawRad = input.YawRad;
            session.PitchRad = input.PitchRad;
            PlayerInputReceived?.Invoke(session, input);
        }
        else if (message is EnterCellMessage enterCell)
        {
            if (!double.IsFinite(enterCell.Position.X) ||
                !double.IsFinite(enterCell.Position.Y) ||
                !double.IsFinite(enterCell.Position.Z) ||
                !double.IsFinite(enterCell.YawRad))
            {
                return;
            }
            if (ValidateEnterCell is not null && !ValidateEnterCell(session, enterCell))
            {
                return;
            }
            session.WorldspaceKey = enterCell.WorldspaceKey;
            session.InteriorCellKey = enterCell.InteriorCellKey;
            session.ExteriorGridX = enterCell.ExteriorGridX;
            session.ExteriorGridY = enterCell.ExteriorGridY;
            session.Position = enterCell.Position;
            session.YawRad = enterCell.YawRad;
            UpdateSessionInterestAndEntity(session);
        }
        else if (message is WeaponFireReqMessage fireReq)
        {
            if (WeaponFireAuthorityHandler is not null)
            {
                var confirm = WeaponFireAuthorityHandler(session, fireReq);
                if (confirm is not null)
                {
                    BroadcastMessage(confirm, DeliveryChannel.Gameplay);
                    if (confirm.TargetRemainingHealth <= 0f && _entities.TryGetValue(confirm.TargetEntityId, out var targetMeta))
                    {
                        BroadcastMessage(
                            new ActorDeathEventMessage(_currentTick, confirm.TargetEntityId, confirm.AttackerEntityId, targetMeta.State.Position),
                            DeliveryChannel.Gameplay);
                    }
                }
            }
        }
        else if (message is DialogueStartReqMessage dlgStart)
        {
            if (!DialogueLocks.TryAcquire(dlgStart.TargetActorRefKey, session.Player, _elapsedSeconds, out _))
            {
                SendToPeer(session.Peer, new UiNotificationEventMessage("Target is already in conversation with another player.", 1), DeliveryChannel.WorldEvents);
                return;
            }
        }
        else if (message is DialogueChoiceReqMessage dlgChoice)
        {
            if (!DialogueLocks.TryGetDriver(dlgChoice.TargetActorRefKey, out var driver) || driver != session.Player)
            {
                return;
            }
            DialogueLocks.Touch(dlgChoice.TargetActorRefKey, session.Player, _elapsedSeconds);
        }
        else if (message is AdminCommandMessage adminCmd)
        {
            if (!session.HasVerifiedIdentity)
            {
                SendToPeer(session.Peer, new UiNotificationEventMessage("Remote admin commands require a verified account identity.", 1), DeliveryChannel.Control);
                return;
            }
            AdminCommandReceived?.Invoke(session, adminCmd);
        }

        MessageReceived?.Invoke(session, message, channel);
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

    private void HandlePreJoinMessage(ConnectedPeerSession session, INetMessage message)
    {
        if (message is HelloMessage hello)
        {
            if (hello.ProtocolVersion != Config.Manifest.ProtocolVersion)
            {
                KickPeer(
                    session.Peer,
                    DisconnectReason.ProtocolMismatch,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Client protocol {hello.ProtocolVersion} does not match server protocol {Config.Manifest.ProtocolVersion}."));
                return;
            }
            if (!string.IsNullOrWhiteSpace(hello.DisplayName))
            {
                session.DisplayName = hello.DisplayName.Trim();
            }
            return;
        }

        if (message is JoinRequestMessage join)
        {
            ProcessJoinRequest(session, join);
        }
    }

    private void ProcessJoinRequest(ConnectedPeerSession session, JoinRequestMessage join)
    {
        var claimedAccount = (join.AccountId ?? string.Empty).Trim();
        var transportAccount = session.VerifiedAccountId;
        var hasTransportAccount = !string.IsNullOrWhiteSpace(transportAccount);
        var effectiveAccount = hasTransportAccount ? transportAccount : claimedAccount;

        if (VerifyAuthTicket is not null)
        {
            var authTarget = !string.IsNullOrWhiteSpace(claimedAccount) ? claimedAccount : effectiveAccount;
            if (!VerifyAuthTicket(authTarget, join.AuthTicket ?? Array.Empty<byte>()))
            {
                KickPeer(session.Peer, DisconnectReason.AuthFailed, "Authentication ticket verification failed.");
                return;
            }
            effectiveAccount = authTarget;
            session.HasVerifiedIdentity = true;
        }
        else if (hasTransportAccount &&
                 !string.IsNullOrWhiteSpace(claimedAccount) &&
                 !string.Equals(transportAccount, claimedAccount, StringComparison.OrdinalIgnoreCase) &&
                 !transportAccount.StartsWith("udp:", StringComparison.OrdinalIgnoreCase))
        {
            KickPeer(session.Peer, DisconnectReason.AuthFailed, "Claimed account ID does not match transport-verified identity.");
            return;
        }

        if (IsAccountBanned is not null && (IsAccountBanned(effectiveAccount) || (hasTransportAccount && IsAccountBanned(transportAccount))))
        {
            KickPeer(session.Peer, DisconnectReason.Banned, "Account is banned from this server.");
            return;
        }

        var parity = ModParityVerifier.Verify(join.LocalManifest, Config.Manifest, Config.CheckPluginTimestamps);
        if (!parity.IsMatch)
        {
            var reason = HasProtocolMismatch(parity) ? DisconnectReason.ProtocolMismatch : DisconnectReason.ModMismatch;
            KickPeer(session.Peer, reason, parity.FormatSummary());
            return;
        }

        if (CountJoinedPeers() >= Math.Max(1, Config.Listen.MaxPeers))
        {
            KickPeer(session.Peer, DisconnectReason.ServerFull, "Server is full.");
            return;
        }

        var displayName = !string.IsNullOrWhiteSpace(join.DisplayName) ? join.DisplayName.Trim() : effectiveAccount;
        session.AccountId = effectiveAccount;
        session.DisplayName = displayName;
        session.Player = new PlayerId(_nextPlayerIdValue++);
        session.EntityId = _nextEntityIdValue++;
        session.HandshakeComplete = true;

        UpdateSessionInterestAndEntity(session);

        SendToPeer(session.Peer, new JoinAcceptedMessage(
            session.Player,
            session.EntityId,
            _currentTick,
            Math.Max(1, Config.TickRateHz),
            Config.QuestSyncMode,
            Config.VatsMode,
            Config.PvpMode,
            session.WorldspaceKey,
            session.InteriorCellKey,
            session.Position,
            session.YawRad), DeliveryChannel.Control);

        var allKeys = FormKeys.CaptureAll();
        if (allKeys.Count > 0)
        {
            SendToPeer(session.Peer, new FormKeyTableDeltaMessage(allKeys), DeliveryChannel.Control);
            session.LastSyncedFormKeyId = FormKeys.HighestAssignedId;
        }

        SendToPeer(session.Peer, new InitialWorldSnapshotMessage(
            _currentTick,
            GameHour,
            WeatherFormKey,
            CaptureRelevantEntitiesForPeer(session.Peer),
            CaptureQuestStates()), DeliveryChannel.WorldEvents);

        PeerJoined?.Invoke(session);
    }

    private IReadOnlyList<NetEntityState> CaptureRelevantEntitiesForPeer(PeerId peer)
    {
        if (!Interest.TryGetPlayer(peer, out var playerState) || _entities.Count == 0)
        {
            return Array.Empty<NetEntityState>();
        }
        var relevant = new List<NetEntityState>();
        foreach (var meta in _entities.Values)
        {
            var tracked = new TrackedNetEntity(
                meta.State.NetEntityId,
                meta.RefKey,
                meta.WorldspaceKey,
                meta.InteriorCellKey,
                meta.ExteriorGridX,
                meta.ExteriorGridY,
                meta.State.Position,
                meta.State.EntityKind,
                meta.Priority);
            if (Interest.IsEntityRelevantToPlayer(playerState, tracked))
            {
                relevant.Add(meta.State);
            }
        }
        return relevant;
    }

    private void DeliverReplicationBatch(ReplicationBatch batch)
    {
        var entries = batch.Entries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Kind == ReplicationDeltaKind.DoorOpenState)
            {
                BroadcastMessage(new DoorStateDeltaMessage(entry.TargetKey, entry.BoolValue, false, 0), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind == ReplicationDeltaKind.DoorLock)
            {
                BroadcastMessage(new DoorStateDeltaMessage(entry.TargetKey, false, entry.BoolValue, 0), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind == ReplicationDeltaKind.DoorLockLevel)
            {
                BroadcastMessage(new DoorStateDeltaMessage(entry.TargetKey, false, true, (int)Math.Round(entry.NumericValue)), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind is ReplicationDeltaKind.QuestStage or ReplicationDeltaKind.QuestState or ReplicationDeltaKind.QuestObjective)
            {
                var questMsg = MergeQuestJournalEntry(entry);
                if (questMsg is not null)
                {
                    BroadcastMessage(questMsg, DeliveryChannel.WorldEvents);
                }
            }
            else if (entry.Kind == ReplicationDeltaKind.SceneState)
            {
                byte actionCode = string.Equals(entry.SecondaryKey, "start", StringComparison.OrdinalIgnoreCase) ? (byte)1
                    : string.Equals(entry.SecondaryKey, "stop", StringComparison.OrdinalIgnoreCase) ? (byte)2
                    : (byte)3;
                BroadcastMessage(new SceneDirectiveMessage(entry.TargetKey, actionCode, 0, entry.SecondaryKey, entry.StringValue), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind == ReplicationDeltaKind.AudioPlay)
            {
                BroadcastMessage(new AudioDirectiveMessage(entry.TargetKey, string.IsNullOrEmpty(entry.SecondaryKey) ? null : entry.SecondaryKey, EngineVector3.Zero, 1.0f, false), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind == ReplicationDeltaKind.AudioStop)
            {
                BroadcastMessage(new AudioDirectiveMessage(entry.TargetKey, null, EngineVector3.Zero, 0.0f, true), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind == ReplicationDeltaKind.UiNotification && !string.IsNullOrEmpty(entry.StringValue))
            {
                BroadcastMessage(new UiNotificationEventMessage(entry.StringValue, 0), DeliveryChannel.WorldEvents);
            }
            else if (entry.Kind is ReplicationDeltaKind.InventoryAdd or ReplicationDeltaKind.InventoryRemove)
            {
                var delta = entry.Kind == ReplicationDeltaKind.InventoryAdd
                    ? (int)Math.Round(entry.NumericValue)
                    : -(int)Math.Round(entry.NumericValue);
                var rev = ContainerTxGuard.GetRevision(entry.TargetKey);
                BroadcastMessage(
                    new ContainerDeltaMessage(entry.TargetKey, rev, 0u, 0, new[] { new NetContainerItemDelta(entry.SecondaryKey, delta, 0, false) }),
                    DeliveryChannel.WorldEvents);
            }
        }
    }

    private QuestStateDeltaMessage? MergeQuestJournalEntry(ReplicationDeltaEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.TargetKey))
        {
            return null;
        }
        var key = entry.TargetKey.Trim();
        var prev = _questStates.TryGetValue(key, out var existing)
            ? existing
            : new QuestStateDeltaMessage(key, 0, true, false, false, -1, false, false);

        QuestStateDeltaMessage next;
        if (entry.Kind == ReplicationDeltaKind.QuestStage)
        {
            next = prev with { CurrentStage = (int)Math.Round(entry.NumericValue), IsRunning = true };
        }
        else if (entry.Kind == ReplicationDeltaKind.QuestState)
        {
            if (string.Equals(entry.SecondaryKey, "complete", StringComparison.OrdinalIgnoreCase))
            {
                next = prev with { IsCompleted = true, IsRunning = false };
            }
            else if (string.Equals(entry.SecondaryKey, "stop", StringComparison.OrdinalIgnoreCase) || string.Equals(entry.SecondaryKey, "reset", StringComparison.OrdinalIgnoreCase))
            {
                next = prev with { IsRunning = false };
            }
            else
            {
                next = prev with { IsRunning = entry.BoolValue };
            }
        }
        else
        {
            var objIndex = (int)Math.Round(entry.NumericValue);
            var displayed = string.Equals(entry.SecondaryKey, "displayed", StringComparison.OrdinalIgnoreCase) ? entry.BoolValue : prev.ObjectiveDisplayed;
            var completed = string.Equals(entry.SecondaryKey, "completed", StringComparison.OrdinalIgnoreCase) ? entry.BoolValue : prev.ObjectiveCompleted;
            next = prev with { ObjectiveIndex = objIndex, ObjectiveDisplayed = displayed, ObjectiveCompleted = completed };
        }

        _questStates[key] = next;
        return next;
    }

    private void UpdateSessionInterestAndEntity(ConnectedPeerSession session)
    {
        Interest.UpdatePlayer(new PlayerInterestState(
            session.Peer,
            session.WorldspaceKey,
            session.InteriorCellKey,
            session.ExteriorGridX,
            session.ExteriorGridY,
            session.Position));

        if (session.EntityId != 0u)
        {
            var refKey = session.Player == PlayerId.Primary
                ? AsyncLocalPlayerContextScope.DefaultPrimaryPlayerRefKey
                : string.Create(CultureInfo.InvariantCulture, $"player:{session.Player.Value}");
            var state = new NetEntityState(
                session.EntityId,
                1,
                session.Position,
                session.YawRad,
                session.PitchRad,
                session.LocomotionFlags,
                session.SpeedMps,
                session.HealthNormalized,
                session.ActiveWeaponFormId);
            UpsertWorldEntity(
                state,
                refKey,
                "000007:Fallout4.esm",
                session.DisplayName,
                session.WorldspaceKey,
                session.InteriorCellKey,
                session.ExteriorGridX,
                session.ExteriorGridY,
                priority: 2.0f);
        }
    }

    private void SyncFormKeysToJoinedPeers()
    {
        var highest = FormKeys.HighestAssignedId;
        if (highest == 0u)
        {
            return;
        }
        foreach (var session in _sessions.Values)
        {
            if (!session.HandshakeComplete || session.LastSyncedFormKeyId >= highest)
            {
                continue;
            }
            var delta = FormKeys.CaptureDeltaSince(session.LastSyncedFormKeyId);
            if (delta.Count > 0)
            {
                SendToPeer(session.Peer, new FormKeyTableDeltaMessage(delta), DeliveryChannel.Control);
                session.LastSyncedFormKeyId = highest;
            }
        }
    }

    private void SyncSnapshotsAndAoi()
    {
        foreach (var session in _sessions.Values)
        {
            if (!session.HandshakeComplete)
            {
                continue;
            }
            UpdateSessionInterestAndEntity(session);
            var diff = Interest.ComputeAoiDiff(session.Peer);

            for (var i = 0; i < diff.ExitedEntityIds.Count; i++)
            {
                SendToPeer(session.Peer, new EntityDespawnMessage(diff.ExitedEntityIds[i], 0), DeliveryChannel.WorldEvents);
            }

            for (var i = 0; i < diff.EnteredEntityIds.Count; i++)
            {
                var entityId = diff.EnteredEntityIds[i];
                if (_entities.TryGetValue(entityId, out var meta))
                {
                    SendToPeer(session.Peer, new EntitySpawnMessage(meta.State, meta.RefKey, meta.BaseFormKey, meta.DisplayName), DeliveryChannel.WorldEvents);
                }
            }

            var selection = Interest.SelectEntitiesForSnapshot(session.Peer, _currentTick);
            if (selection.SelectedEntityIds.Count > 0)
            {
                var states = new List<NetEntityState>(selection.SelectedEntityIds.Count);
                for (var i = 0; i < selection.SelectedEntityIds.Count; i++)
                {
                    if (_entities.TryGetValue(selection.SelectedEntityIds[i], out var meta))
                    {
                        states.Add(meta.State);
                    }
                }
                if (states.Count > 0)
                {
                    SendToPeer(
                        session.Peer,
                        new WorldSnapshotDeltaMessage(_currentTick, session.LastAckInputSequence, session.Position, states),
                        DeliveryChannel.Snapshots);
                }
            }
        }
    }

    private bool CheckRateLimit(ConnectedPeerSession session, int payloadBytes)
    {
        if (_elapsedSeconds - session.RateWindowStartSeconds >= 1.0)
        {
            session.RateWindowStartSeconds = _elapsedSeconds;
            session.MessagesInWindow = 0;
            session.BytesInWindow = 0;
        }
        session.MessagesInWindow++;
        session.BytesInWindow += payloadBytes;
        return session.MessagesInWindow <= Math.Max(1, Config.MaxMessagesPerPeerPerSecond) &&
               session.BytesInWindow <= Math.Max(256, Config.MaxBytesPerPeerPerSecond);
    }

    private void RemoveSessionInternal(PeerId peer, DisconnectReason reason, string detail)
    {
        if (!_sessions.Remove(peer, out var session))
        {
            return;
        }
        Interest.RemovePlayer(peer);
        if (session.Player.IsValid)
        {
            DialogueLocks.ReleaseAllForPlayer(session.Player);
        }
        if (session.EntityId != 0u)
        {
            RemoveWorldEntity(session.EntityId);
        }
        PeerLeft?.Invoke(session, reason, detail);
    }

    private int CountJoinedPeers()
    {
        var count = 0;
        foreach (var session in _sessions.Values)
        {
            if (session.HandshakeComplete)
            {
                count++;
            }
        }
        return count;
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
}
