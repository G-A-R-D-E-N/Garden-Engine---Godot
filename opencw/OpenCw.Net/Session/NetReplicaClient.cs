using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Replication;

namespace OpenCommonwealth.Net.Session;

public enum NetClientState : byte
{
    Disconnected = 0,
    Connecting = 1,
    Handshaking = 2,
    Connected = 3,
    Rejected = 4,
}

public sealed record NetClientConfig(
    ServerModManifest LocalManifest,
    string AccountId = "player",
    string DisplayName = "Sole Survivor",
    string ClientVersion = "0.1.0",
    byte[]? AuthTicket = null,
    bool CheckPluginTimestamps = false,
    double InterpolationDelaySeconds = EntityInterpolationBuffer.DefaultRenderDelaySeconds);

public sealed class NetReplicaClient : INetEventSink, IDisposable
{
    private readonly INetTransport _transport;
    private readonly PacketWriter _sharedWriter = new(1024);
    private readonly Dictionary<uint, EntityInterpolationBuffer> _interpolators = new();
    private readonly Dictionary<uint, NetEntityState> _lastStates = new();
    private uint _nextInputSequence = 1u;
    private double _lastPollTimeSeconds;
    private ulong _lastAppliedSnapshotTick;
    private bool _hasAppliedSnapshot;
    private bool _disposed;

    public NetReplicaClient(INetTransport transport, NetClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(config);
        _transport = transport;
        Config = config;
        FormKeys = new FormKeyTable();
        InputHistory = new ClientInputHistoryBuffer();
    }

    public INetTransport Transport => _transport;

    public NetClientConfig Config { get; }

    public NetClientState State { get; private set; } = NetClientState.Disconnected;

    public PeerId ServerPeer { get; private set; } = PeerId.None;

    public PlayerId LocalPlayerId { get; private set; } = PlayerId.None;

    public uint LocalEntityId { get; private set; }

    public ulong LastServerTick { get; private set; }

    public int ServerTickRateHz { get; private set; } = 20;

    public QuestSyncMode ActiveQuestSyncMode { get; private set; } = QuestSyncMode.SharedWorld;

    public VatsMode ActiveVatsMode { get; private set; } = VatsMode.RealTime;

    public PvpMode ActivePvpMode { get; private set; } = PvpMode.Off;

    public ServerModManifest? LastServerManifest { get; private set; }

    public DisconnectReason? LastRejectionReason { get; private set; }

    public string LastRejectionDetail { get; private set; } = string.Empty;

    public FormKeyTable FormKeys { get; }

    public ClientInputHistoryBuffer InputHistory { get; }

    public Func<EngineVector3, PredictedInputSample, EngineVector3>? LocalReplayStep { get; set; }

    public event Action<JoinAcceptedMessage>? Joined;

    public event Action<DisconnectReason, string>? Rejected;

    public event Action<DisconnectReason, string>? Disconnected;

    public event Action<INetMessage, DeliveryChannel>? MessageReceived;

    public event Action<EntitySpawnMessage>? EntitySpawned;

    public event Action<EntityDespawnMessage>? EntityDespawned;

    public event Action<ReconciliationResult>? LocalPlayerReconciled;

    public bool Connect(NetEndpoint endpoint)
    {
        if (_disposed)
        {
            return false;
        }
        ResetState();
        State = NetClientState.Connecting;
        if (!_transport.Connect(endpoint))
        {
            State = NetClientState.Disconnected;
            return false;
        }
        return true;
    }

    public void Disconnect(string detail = "Client leaving.")
    {
        if (ServerPeer.IsValid)
        {
            _transport.Disconnect(ServerPeer, DisconnectReason.Graceful, detail ?? string.Empty);
        }
        _transport.Stop();
        ResetState();
    }

    public void Poll(double currentTimeSeconds)
    {
        _lastPollTimeSeconds = currentTimeSeconds;
        if (!_transport.IsRunning)
        {
            return;
        }
        _transport.PollEvents(this);
    }

    public bool SendMessage(INetMessage message, DeliveryChannel? channel = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_transport.IsRunning || !ServerPeer.IsValid)
        {
            return false;
        }
        _sharedWriter.Reset();
        NetMessageCodec.Write(_sharedWriter, message);
        var resolvedChannel = channel ?? NetMessageCodec.DefaultChannelFor(message.Kind);
        return _transport.Send(ServerPeer, _sharedWriter.WrittenSpan, resolvedChannel);
    }

    public uint SendPlayerInput(
        float moveX,
        float moveY,
        double yawRad,
        double pitchRad,
        uint buttonsMask,
        float deltaSeconds,
        EngineVector3 predictedPosition,
        EngineVector3 predictedVelocity)
    {
        var sequence = _nextInputSequence++;
        var sample = new PredictedInputSample(
            sequence,
            LastServerTick,
            moveX,
            moveY,
            yawRad,
            pitchRad,
            buttonsMask,
            deltaSeconds,
            predictedPosition,
            predictedVelocity);
        InputHistory.Record(sample);
        SendMessage(
            new PlayerInputCmdMessage(sequence, LastServerTick, moveX, moveY, yawRad, pitchRad, buttonsMask, deltaSeconds),
            DeliveryChannel.Snapshots);
        return sequence;
    }

    public bool TryGetInterpolatedPose(uint netEntityId, double currentTimeSeconds, out InterpolatedEntityPose pose)
    {
        if (_interpolators.TryGetValue(netEntityId, out var buffer))
        {
            return buffer.TrySample(currentTimeSeconds, out pose);
        }
        pose = default;
        return false;
    }

    public bool TryGetLastEntityState(uint netEntityId, out NetEntityState state) => _lastStates.TryGetValue(netEntityId, out state);

    public int GetRoundTripTimeMs() => ServerPeer.IsValid ? _transport.GetRoundTripTimeMs(ServerPeer) : 0;

    public void OnPeerConnected(PeerId peer, string accountId)
    {
        ServerPeer = peer;
        State = NetClientState.Handshaking;
        var nonce = unchecked((ulong)Environment.TickCount64 ^ (ulong)Guid.NewGuid().GetHashCode());
        SendMessage(new HelloMessage(
            Config.LocalManifest.ProtocolVersion,
            Config.ClientVersion,
            Config.AccountId,
            Config.DisplayName,
            nonce), DeliveryChannel.Control);
    }

    public void OnPeerDisconnected(PeerId peer, DisconnectReason reason, string detail)
    {
        if (State != NetClientState.Rejected)
        {
            State = NetClientState.Disconnected;
        }
        ServerPeer = PeerId.None;
        Disconnected?.Invoke(reason, detail ?? string.Empty);
    }

    public void OnDataReceived(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (!NetMessageCodec.TryDecode(payload, out var message) || message is null)
        {
            return;
        }

        if (message is ServerManifestMessage manifestMsg)
        {
            HandleServerManifest(manifestMsg);
        }
        else if (message is JoinAcceptedMessage accepted)
        {
            LocalPlayerId = accepted.AssignedPlayerId;
            LocalEntityId = accepted.PlayerEntityId;
            LastServerTick = accepted.ServerTick;
            ServerTickRateHz = Math.Max(1, accepted.TickRateHz);
            ActiveQuestSyncMode = accepted.QuestSyncMode;
            ActiveVatsMode = accepted.VatsMode;
            ActivePvpMode = accepted.PvpMode;
            State = NetClientState.Connected;
            Joined?.Invoke(accepted);
        }
        else if (message is JoinRejectedMessage rejected)
        {
            State = NetClientState.Rejected;
            LastRejectionReason = rejected.Reason;
            LastRejectionDetail = rejected.Detail;
            Rejected?.Invoke(rejected.Reason, rejected.Detail);
        }
        else if (message is FormKeyTableDeltaMessage fkDelta)
        {
            FormKeys.ApplyDelta(fkDelta.Entries);
        }
        else if (message is EntitySpawnMessage spawn)
        {
            RecordEntitySample(spawn.State, _lastPollTimeSeconds);
            EntitySpawned?.Invoke(spawn);
        }
        else if (message is EntityDespawnMessage despawn)
        {
            _interpolators.Remove(despawn.NetEntityId);
            _lastStates.Remove(despawn.NetEntityId);
            EntityDespawned?.Invoke(despawn);
        }
        else if (message is WorldSnapshotDeltaMessage snapshot)
        {
            HandleWorldSnapshot(snapshot);
        }

        MessageReceived?.Invoke(message, channel);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Disconnect("Client disposed.");
    }

    private void HandleServerManifest(ServerManifestMessage manifestMsg)
    {
        LastServerManifest = manifestMsg.Manifest;
        var parity = ModParityVerifier.Verify(Config.LocalManifest, manifestMsg.Manifest, Config.CheckPluginTimestamps);
        if (!parity.IsMatch)
        {
            var reason = DisconnectReason.ModMismatch;
            for (var i = 0; i < parity.Mismatches.Count; i++)
            {
                if (parity.Mismatches[i].Kind == ModParityMismatchKind.ProtocolVersionMismatch)
                {
                    reason = DisconnectReason.ProtocolMismatch;
                    break;
                }
            }
            var summary = parity.FormatSummary();
            State = NetClientState.Rejected;
            LastRejectionReason = reason;
            LastRejectionDetail = summary;
            Rejected?.Invoke(reason, summary);
            if (ServerPeer.IsValid)
            {
                _transport.Disconnect(ServerPeer, reason, summary);
            }
            return;
        }

        SendMessage(new JoinRequestMessage(
            Config.AccountId,
            Config.DisplayName,
            Config.LocalManifest,
            Config.AuthTicket ?? Array.Empty<byte>()), DeliveryChannel.Control);
    }

    private void HandleWorldSnapshot(WorldSnapshotDeltaMessage snapshot)
    {
        if (_hasAppliedSnapshot && snapshot.ServerTick <= _lastAppliedSnapshotTick)
        {
            return;
        }
        _hasAppliedSnapshot = true;
        _lastAppliedSnapshotTick = snapshot.ServerTick;
        if (snapshot.ServerTick > LastServerTick)
        {
            LastServerTick = snapshot.ServerTick;
        }

        var entities = snapshot.Entities;
        for (var i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];
            RecordEntitySample(entity, _lastPollTimeSeconds);
            if (entity.NetEntityId == LocalEntityId && snapshot.LastAckInputSequence > 0u)
            {
                var reconciliation = InputHistory.Reconcile(snapshot.LastAckInputSequence, entity.Position, LocalReplayStep);
                LocalPlayerReconciled?.Invoke(reconciliation);
            }
        }
    }

    private void RecordEntitySample(NetEntityState state, double timestampSeconds)
    {
        _lastStates[state.NetEntityId] = state;
        if (!_interpolators.TryGetValue(state.NetEntityId, out var buffer))
        {
            buffer = new EntityInterpolationBuffer(Config.InterpolationDelaySeconds);
            _interpolators[state.NetEntityId] = buffer;
        }
        buffer.PushSample(new EntityTransformSample(
            timestampSeconds,
            state.Position,
            state.YawRad,
            state.PitchRad,
            state.LocomotionFlags,
            state.SpeedMps));
    }

    private void ResetState()
    {
        State = NetClientState.Disconnected;
        ServerPeer = PeerId.None;
        LocalPlayerId = PlayerId.None;
        LocalEntityId = 0u;
        LastServerTick = 0UL;
        _lastAppliedSnapshotTick = 0UL;
        _hasAppliedSnapshot = false;
        LastRejectionReason = null;
        LastRejectionDetail = string.Empty;
        _interpolators.Clear();
        _lastStates.Clear();
        FormKeys.Clear();
        InputHistory.Clear();
    }
}
