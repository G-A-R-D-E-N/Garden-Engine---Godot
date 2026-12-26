using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;

namespace OpenCommonwealth.Net.Protocol;

public static class NetMessageCodec
{
    private delegate bool MessageReaderDelegate(ref PacketReader reader, out INetMessage? message);

    private static readonly Dictionary<NetMessageKind, Action<PacketWriter, INetMessage>> Writers = BuildWriters();
    private static readonly Dictionary<NetMessageKind, MessageReaderDelegate> Readers = BuildReaders();

    public static DeliveryChannel DefaultChannelFor(NetMessageKind kind) => kind switch
    {
        NetMessageKind.Hello
        or NetMessageKind.ServerManifest
        or NetMessageKind.JoinRequest
        or NetMessageKind.JoinAccepted
        or NetMessageKind.JoinRejected
        or NetMessageKind.FormKeyTableDelta
        or NetMessageKind.EnterCell
        or NetMessageKind.CellReady
        or NetMessageKind.ChatMessage
        or NetMessageKind.AdminCommand => DeliveryChannel.Control,

        NetMessageKind.InitialWorldSnapshot
        or NetMessageKind.WorldClockWeatherSync
        or NetMessageKind.EntitySpawn
        or NetMessageKind.EntityDespawn
        or NetMessageKind.DoorStateDelta
        or NetMessageKind.ContainerDelta
        or NetMessageKind.PlayerInventoryDelta
        or NetMessageKind.QuestStateDelta
        or NetMessageKind.SceneDirective
        or NetMessageKind.DialogueStateEvent
        or NetMessageKind.UiNotificationEvent
        or NetMessageKind.AudioDirective
        or NetMessageKind.WorkshopDelta => DeliveryChannel.WorldEvents,

        NetMessageKind.WeaponFireReq
        or NetMessageKind.VatsShotReq
        or NetMessageKind.DamageConfirmEvent
        or NetMessageKind.ActorDeathEvent
        or NetMessageKind.ActivateReq
        or NetMessageKind.ContainerTxReq
        or NetMessageKind.DialogueStartReq
        or NetMessageKind.DialogueChoiceReq
        or NetMessageKind.WorkshopTxReq => DeliveryChannel.Gameplay,

        NetMessageKind.PlayerInputCmd
        or NetMessageKind.WorldSnapshotDelta
        or NetMessageKind.VoiceFrame => DeliveryChannel.Snapshots,

        _ => DeliveryChannel.Control,
    };

    public static byte[] Encode(INetMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var writer = new PacketWriter(128);
        Write(writer, message);
        return writer.ToArray();
    }

    public static void Write(PacketWriter writer, INetMessage message)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(message);
        if (!Writers.TryGetValue(message.Kind, out var handler))
        {
            throw new NotSupportedException($"Unsupported network message type: {message.GetType().Name}");
        }
        writer.WriteByte((byte)message.Kind);
        handler(writer, message);
    }

    public static bool TryDecode(ReadOnlySpan<byte> payload, out INetMessage? message)
    {
        var reader = new PacketReader(payload);
        return TryRead(ref reader, out message);
    }

    public static bool TryRead(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadByte(out var rawKind))
        {
            return false;
        }
        if (!Readers.TryGetValue((NetMessageKind)rawKind, out var handler))
        {
            return false;
        }
        return handler(ref reader, out message);
    }

    private static Dictionary<NetMessageKind, Action<PacketWriter, INetMessage>> BuildWriters() => new()
    {
        [NetMessageKind.Hello] = static (w, m) => WriteHello(w, (HelloMessage)m),
        [NetMessageKind.ServerManifest] = static (w, m) => WriteServerManifest(w, (ServerManifestMessage)m),
        [NetMessageKind.JoinRequest] = static (w, m) => WriteJoinRequest(w, (JoinRequestMessage)m),
        [NetMessageKind.JoinAccepted] = static (w, m) => WriteJoinAccepted(w, (JoinAcceptedMessage)m),
        [NetMessageKind.JoinRejected] = static (w, m) => WriteJoinRejected(w, (JoinRejectedMessage)m),
        [NetMessageKind.FormKeyTableDelta] = static (w, m) => WriteFormKeyTableDelta(w, (FormKeyTableDeltaMessage)m),
        [NetMessageKind.InitialWorldSnapshot] = static (w, m) => WriteInitialWorldSnapshot(w, (InitialWorldSnapshotMessage)m),
        [NetMessageKind.EnterCell] = static (w, m) => WriteEnterCell(w, (EnterCellMessage)m),
        [NetMessageKind.CellReady] = static (w, m) => WriteCellReady(w, (CellReadyMessage)m),
        [NetMessageKind.WorldClockWeatherSync] = static (w, m) => WriteWorldClockWeatherSync(w, (WorldClockWeatherSyncMessage)m),
        [NetMessageKind.PlayerInputCmd] = static (w, m) => WritePlayerInputCmd(w, (PlayerInputCmdMessage)m),
        [NetMessageKind.WorldSnapshotDelta] = static (w, m) => WriteWorldSnapshotDelta(w, (WorldSnapshotDeltaMessage)m),
        [NetMessageKind.EntitySpawn] = static (w, m) => WriteEntitySpawn(w, (EntitySpawnMessage)m),
        [NetMessageKind.EntityDespawn] = static (w, m) => WriteEntityDespawn(w, (EntityDespawnMessage)m),
        [NetMessageKind.WeaponFireReq] = static (w, m) => WriteWeaponFireReq(w, (WeaponFireReqMessage)m),
        [NetMessageKind.VatsShotReq] = static (w, m) => WriteVatsShotReq(w, (VatsShotReqMessage)m),
        [NetMessageKind.DamageConfirmEvent] = static (w, m) => WriteDamageConfirmEvent(w, (DamageConfirmEventMessage)m),
        [NetMessageKind.ActorDeathEvent] = static (w, m) => WriteActorDeathEvent(w, (ActorDeathEventMessage)m),
        [NetMessageKind.ActivateReq] = static (w, m) => WriteActivateReq(w, (ActivateReqMessage)m),
        [NetMessageKind.DoorStateDelta] = static (w, m) => WriteDoorStateDelta(w, (DoorStateDeltaMessage)m),
        [NetMessageKind.ContainerTxReq] = static (w, m) => WriteContainerTxReq(w, (ContainerTxReqMessage)m),
        [NetMessageKind.ContainerDelta] = static (w, m) => WriteContainerDelta(w, (ContainerDeltaMessage)m),
        [NetMessageKind.PlayerInventoryDelta] = static (w, m) => WritePlayerInventoryDelta(w, (PlayerInventoryDeltaMessage)m),
        [NetMessageKind.QuestStateDelta] = static (w, m) => WriteQuestStateFields(w, (QuestStateDeltaMessage)m),
        [NetMessageKind.SceneDirective] = static (w, m) => WriteSceneDirective(w, (SceneDirectiveMessage)m),
        [NetMessageKind.DialogueStartReq] = static (w, m) => WriteDialogueStartReq(w, (DialogueStartReqMessage)m),
        [NetMessageKind.DialogueChoiceReq] = static (w, m) => WriteDialogueChoiceReq(w, (DialogueChoiceReqMessage)m),
        [NetMessageKind.DialogueStateEvent] = static (w, m) => WriteDialogueStateEvent(w, (DialogueStateEventMessage)m),
        [NetMessageKind.UiNotificationEvent] = static (w, m) => WriteUiNotificationEvent(w, (UiNotificationEventMessage)m),
        [NetMessageKind.AudioDirective] = static (w, m) => WriteAudioDirective(w, (AudioDirectiveMessage)m),
        [NetMessageKind.WorkshopTxReq] = static (w, m) => WriteWorkshopTxReq(w, (WorkshopTxReqMessage)m),
        [NetMessageKind.WorkshopDelta] = static (w, m) => WriteWorkshopDelta(w, (WorkshopDeltaMessage)m),
        [NetMessageKind.ChatMessage] = static (w, m) => WriteChatMessage(w, (ChatMessage)m),
        [NetMessageKind.AdminCommand] = static (w, m) => WriteAdminCommand(w, (AdminCommandMessage)m),
        [NetMessageKind.VoiceFrame] = static (w, m) => WriteVoiceFrame(w, (VoiceFrameMessage)m),
    };

    private static Dictionary<NetMessageKind, MessageReaderDelegate> BuildReaders() => new()
    {
        [NetMessageKind.Hello] = TryReadHello,
        [NetMessageKind.ServerManifest] = TryReadServerManifest,
        [NetMessageKind.JoinRequest] = TryReadJoinRequest,
        [NetMessageKind.JoinAccepted] = TryReadJoinAccepted,
        [NetMessageKind.JoinRejected] = TryReadJoinRejected,
        [NetMessageKind.FormKeyTableDelta] = TryReadFormKeyTableDelta,
        [NetMessageKind.InitialWorldSnapshot] = TryReadInitialWorldSnapshot,
        [NetMessageKind.EnterCell] = TryReadEnterCell,
        [NetMessageKind.CellReady] = TryReadCellReady,
        [NetMessageKind.WorldClockWeatherSync] = TryReadWorldClockWeatherSync,
        [NetMessageKind.PlayerInputCmd] = TryReadPlayerInputCmd,
        [NetMessageKind.WorldSnapshotDelta] = TryReadWorldSnapshotDelta,
        [NetMessageKind.EntitySpawn] = TryReadEntitySpawn,
        [NetMessageKind.EntityDespawn] = TryReadEntityDespawn,
        [NetMessageKind.WeaponFireReq] = TryReadWeaponFireReq,
        [NetMessageKind.VatsShotReq] = TryReadVatsShotReq,
        [NetMessageKind.DamageConfirmEvent] = TryReadDamageConfirmEvent,
        [NetMessageKind.ActorDeathEvent] = TryReadActorDeathEvent,
        [NetMessageKind.ActivateReq] = TryReadActivateReq,
        [NetMessageKind.DoorStateDelta] = TryReadDoorStateDelta,
        [NetMessageKind.ContainerTxReq] = TryReadContainerTxReq,
        [NetMessageKind.ContainerDelta] = TryReadContainerDelta,
        [NetMessageKind.PlayerInventoryDelta] = TryReadPlayerInventoryDelta,
        [NetMessageKind.QuestStateDelta] = TryReadQuestStateDelta,
        [NetMessageKind.SceneDirective] = TryReadSceneDirective,
        [NetMessageKind.DialogueStartReq] = TryReadDialogueStartReq,
        [NetMessageKind.DialogueChoiceReq] = TryReadDialogueChoiceReq,
        [NetMessageKind.DialogueStateEvent] = TryReadDialogueStateEvent,
        [NetMessageKind.UiNotificationEvent] = TryReadUiNotificationEvent,
        [NetMessageKind.AudioDirective] = TryReadAudioDirective,
        [NetMessageKind.WorkshopTxReq] = TryReadWorkshopTxReq,
        [NetMessageKind.WorkshopDelta] = TryReadWorkshopDelta,
        [NetMessageKind.ChatMessage] = TryReadChatMessage,
        [NetMessageKind.AdminCommand] = TryReadAdminCommand,
        [NetMessageKind.VoiceFrame] = TryReadVoiceFrame,
    };

    private static void WriteHello(PacketWriter writer, HelloMessage msg)
    {
        writer.WriteUInt16(msg.ProtocolVersion);
        writer.WriteString(msg.ClientVersion);
        writer.WriteString(msg.AccountId);
        writer.WriteString(msg.DisplayName);
        writer.WriteUInt64(msg.ClientNonce);
    }

    private static bool TryReadHello(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadUInt16(out var protocolVer) ||
            !reader.TryReadString(out var clientVer) ||
            !reader.TryReadString(out var accountId) ||
            !reader.TryReadString(out var displayName) ||
            !reader.TryReadUInt64(out var nonce))
        {
            return false;
        }
        message = new HelloMessage(protocolVer, clientVer, accountId, displayName, nonce);
        return true;
    }

    private static void WriteServerManifest(PacketWriter writer, ServerManifestMessage msg)
    {
        WriteManifest(writer, msg.Manifest);
        writer.WriteString(msg.ServerName);
        writer.WriteVarInt32(msg.CurrentPlayers);
        writer.WriteVarInt32(msg.MaxPlayers);
        writer.WriteByte((byte)msg.QuestSyncMode);
        writer.WriteByte((byte)msg.VatsMode);
        writer.WriteByte((byte)msg.PvpMode);
    }

    private static bool TryReadServerManifest(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!TryReadManifest(ref reader, out var serverManifest) ||
            !reader.TryReadString(out var serverName) ||
            !reader.TryReadVarInt32(out var currentPlayers) ||
            !reader.TryReadVarInt32(out var maxPlayers) ||
            !reader.TryReadByte(out var questSyncRaw) ||
            !reader.TryReadByte(out var vatsModeRaw) ||
            !reader.TryReadByte(out var pvpModeRaw) ||
            !Enum.IsDefined((QuestSyncMode)questSyncRaw) ||
            !Enum.IsDefined((VatsMode)vatsModeRaw) ||
            !Enum.IsDefined((PvpMode)pvpModeRaw))
        {
            return false;
        }
        message = new ServerManifestMessage(
            serverManifest!,
            serverName,
            currentPlayers,
            maxPlayers,
            (QuestSyncMode)questSyncRaw,
            (VatsMode)vatsModeRaw,
            (PvpMode)pvpModeRaw);
        return true;
    }

    private static void WriteJoinRequest(PacketWriter writer, JoinRequestMessage msg)
    {
        writer.WriteString(msg.AccountId);
        writer.WriteString(msg.DisplayName);
        WriteManifest(writer, msg.LocalManifest);
        writer.WriteBytes(msg.AuthTicket ?? Array.Empty<byte>());
    }

    private static bool TryReadJoinRequest(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var joinAccount) ||
            !reader.TryReadString(out var joinDisplay) ||
            !TryReadManifest(ref reader, out var localManifest) ||
            !reader.TryReadBytes(out var ticket, 8192))
        {
            return false;
        }
        message = new JoinRequestMessage(joinAccount, joinDisplay, localManifest!, ticket);
        return true;
    }

    private static void WriteJoinAccepted(PacketWriter writer, JoinAcceptedMessage msg)
    {
        writer.WriteVarUInt32(msg.AssignedPlayerId.Value);
        writer.WriteVarUInt32(msg.PlayerEntityId);
        writer.WriteVarUInt64(msg.ServerTick);
        writer.WriteVarInt32(msg.TickRateHz);
        writer.WriteByte((byte)msg.QuestSyncMode);
        writer.WriteByte((byte)msg.VatsMode);
        writer.WriteByte((byte)msg.PvpMode);
        writer.WriteString(msg.InitialWorldspaceKey);
        writer.WriteOptionalString(msg.InitialInteriorCellKey);
        writer.WriteVector3(msg.SpawnPosition);
        writer.WriteQuantizedYaw(msg.SpawnYawRad);
    }

    private static bool TryReadJoinAccepted(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var assignedPlayerRaw) ||
            !reader.TryReadVarUInt32(out var playerEntityId) ||
            !reader.TryReadVarUInt64(out var acceptTick) ||
            !reader.TryReadVarInt32(out var tickRateHz) ||
            !reader.TryReadByte(out var acceptQuestSync) ||
            !reader.TryReadByte(out var acceptVats) ||
            !reader.TryReadByte(out var acceptPvp) ||
            !Enum.IsDefined((QuestSyncMode)acceptQuestSync) ||
            !Enum.IsDefined((VatsMode)acceptVats) ||
            !Enum.IsDefined((PvpMode)acceptPvp) ||
            !reader.TryReadString(out var initWorld) ||
            !reader.TryReadOptionalString(out var initInterior) ||
            !reader.TryReadVector3(out var spawnPos) ||
            !reader.TryReadQuantizedYaw(out var spawnYaw))
        {
            return false;
        }
        message = new JoinAcceptedMessage(
            new PlayerId(assignedPlayerRaw),
            playerEntityId,
            acceptTick,
            tickRateHz,
            (QuestSyncMode)acceptQuestSync,
            (VatsMode)acceptVats,
            (PvpMode)acceptPvp,
            initWorld,
            initInterior,
            spawnPos,
            spawnYaw);
        return true;
    }

    private static void WriteJoinRejected(PacketWriter writer, JoinRejectedMessage msg)
    {
        writer.WriteByte((byte)msg.Reason);
        writer.WriteString(msg.Detail);
    }

    private static bool TryReadJoinRejected(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadByte(out var rejectReasonRaw) ||
            !Enum.IsDefined((DisconnectReason)rejectReasonRaw) ||
            !reader.TryReadString(out var rejectDetail))
        {
            return false;
        }
        message = new JoinRejectedMessage((DisconnectReason)rejectReasonRaw, rejectDetail);
        return true;
    }

    private static void WriteFormKeyTableDelta(PacketWriter writer, FormKeyTableDeltaMessage msg)
    {
        var entries = msg.Entries ?? Array.Empty<FormKeyEntry>();
        writer.WriteVarUInt32((uint)entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            writer.WriteVarUInt32(entries[i].NetFormId);
            writer.WriteString(entries[i].FormKey);
        }
    }

    private static bool TryReadFormKeyTableDelta(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var entryCount) || entryCount > NetProtocol.MaxListElements)
        {
            return false;
        }
        var entries = new FormKeyEntry[entryCount];
        for (var i = 0; i < entries.Length; i++)
        {
            if (!reader.TryReadVarUInt32(out var formId) || !reader.TryReadString(out var formKey))
            {
                return false;
            }
            entries[i] = new FormKeyEntry(formId, formKey);
        }
        message = new FormKeyTableDeltaMessage(entries);
        return true;
    }

    private static void WriteInitialWorldSnapshot(PacketWriter writer, InitialWorldSnapshotMessage msg)
    {
        writer.WriteVarUInt64(msg.ServerTick);
        writer.WriteDouble(msg.GameHour);
        writer.WriteString(msg.WeatherFormKey);
        var initEntities = msg.Entities ?? Array.Empty<NetEntityState>();
        writer.WriteVarUInt32((uint)initEntities.Count);
        for (var i = 0; i < initEntities.Count; i++)
        {
            WriteEntityState(writer, initEntities[i], false, EngineVector3.Zero);
        }
        var quests = msg.Quests ?? Array.Empty<QuestStateDeltaMessage>();
        writer.WriteVarUInt32((uint)quests.Count);
        for (var i = 0; i < quests.Count; i++)
        {
            WriteQuestStateFields(writer, quests[i]);
        }
    }

    private static bool TryReadInitialWorldSnapshot(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt64(out var initTick) ||
            !reader.TryReadDouble(out var initGameHour) ||
            !reader.TryReadString(out var initWeather) ||
            !reader.TryReadVarUInt32(out var initEntityCount) ||
            initEntityCount > NetProtocol.MaxListElements)
        {
            return false;
        }
        var initEntities = new NetEntityState[initEntityCount];
        for (var i = 0; i < initEntities.Length; i++)
        {
            if (!TryReadEntityState(ref reader, false, EngineVector3.Zero, out initEntities[i]))
            {
                return false;
            }
        }
        if (!reader.TryReadVarUInt32(out var questCount) || questCount > NetProtocol.MaxListElements)
        {
            return false;
        }
        var quests = new QuestStateDeltaMessage[questCount];
        for (var i = 0; i < quests.Length; i++)
        {
            if (!TryReadQuestStateFields(ref reader, out var q))
            {
                return false;
            }
            quests[i] = q!;
        }
        message = new InitialWorldSnapshotMessage(initTick, initGameHour, initWeather, initEntities, quests);
        return true;
    }

    private static void WriteEnterCell(PacketWriter writer, EnterCellMessage msg)
    {
        writer.WriteString(msg.WorldspaceKey);
        writer.WriteOptionalString(msg.InteriorCellKey);
        writer.WriteVarInt32(msg.ExteriorGridX);
        writer.WriteVarInt32(msg.ExteriorGridY);
        writer.WriteVector3(msg.Position);
        writer.WriteQuantizedYaw(msg.YawRad);
    }

    private static bool TryReadEnterCell(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var enterWorld) ||
            !reader.TryReadOptionalString(out var enterInterior) ||
            !reader.TryReadVarInt32(out var enterGx) ||
            !reader.TryReadVarInt32(out var enterGy) ||
            !reader.TryReadVector3(out var enterPos) ||
            !reader.TryReadQuantizedYaw(out var enterYaw))
        {
            return false;
        }
        message = new EnterCellMessage(enterWorld, enterInterior, enterGx, enterGy, enterPos, enterYaw);
        return true;
    }

    private static void WriteCellReady(PacketWriter writer, CellReadyMessage msg)
    {
        writer.WriteString(msg.WorldspaceKey);
        writer.WriteOptionalString(msg.InteriorCellKey);
        writer.WriteVarInt32(msg.ExteriorGridX);
        writer.WriteVarInt32(msg.ExteriorGridY);
    }

    private static bool TryReadCellReady(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var readyWorld) ||
            !reader.TryReadOptionalString(out var readyInterior) ||
            !reader.TryReadVarInt32(out var readyGx) ||
            !reader.TryReadVarInt32(out var readyGy))
        {
            return false;
        }
        message = new CellReadyMessage(readyWorld, readyInterior, readyGx, readyGy);
        return true;
    }

    private static void WriteWorldClockWeatherSync(PacketWriter writer, WorldClockWeatherSyncMessage msg)
    {
        writer.WriteVarUInt64(msg.ServerTick);
        writer.WriteDouble(msg.GameHour);
        writer.WriteDouble(msg.TimeScale);
        writer.WriteString(msg.WeatherFormKey);
        writer.WriteDouble(msg.CloudCoverage);
        writer.WriteDouble(msg.FogNear);
        writer.WriteDouble(msg.FogFar);
    }

    private static bool TryReadWorldClockWeatherSync(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt64(out var clockTick) ||
            !reader.TryReadDouble(out var gameHour) ||
            !reader.TryReadDouble(out var timeScale) ||
            !reader.TryReadString(out var weatherKey) ||
            !reader.TryReadDouble(out var cloudCoverage) ||
            !reader.TryReadDouble(out var fogNear) ||
            !reader.TryReadDouble(out var fogFar))
        {
            return false;
        }
        message = new WorldClockWeatherSyncMessage(clockTick, gameHour, timeScale, weatherKey, cloudCoverage, fogNear, fogFar);
        return true;
    }

    private static void WritePlayerInputCmd(PacketWriter writer, PlayerInputCmdMessage msg)
    {
        writer.WriteVarUInt32(msg.Sequence);
        writer.WriteVarUInt64(msg.ClientTick);
        writer.WriteSingle(msg.MoveX);
        writer.WriteSingle(msg.MoveY);
        writer.WriteQuantizedYaw(msg.YawRad);
        writer.WriteQuantizedPitch(msg.PitchRad);
        writer.WriteVarUInt32(msg.ButtonsMask);
        writer.WriteSingle(msg.DeltaSeconds);
    }

    private static bool TryReadPlayerInputCmd(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var inputSeq) ||
            !reader.TryReadVarUInt64(out var clientTick) ||
            !reader.TryReadSingle(out var moveX) ||
            !reader.TryReadSingle(out var moveY) ||
            !reader.TryReadQuantizedYaw(out var inputYaw) ||
            !reader.TryReadQuantizedPitch(out var inputPitch) ||
            !reader.TryReadVarUInt32(out var buttons) ||
            !reader.TryReadSingle(out var deltaSec))
        {
            return false;
        }
        message = new PlayerInputCmdMessage(inputSeq, clientTick, moveX, moveY, inputYaw, inputPitch, buttons, deltaSec);
        return true;
    }

    private static void WriteWorldSnapshotDelta(PacketWriter writer, WorldSnapshotDeltaMessage msg)
    {
        writer.WriteVarUInt64(msg.ServerTick);
        writer.WriteVarUInt32(msg.LastAckInputSequence);
        writer.WriteVector3(msg.CellOrigin);
        var snapEntities = msg.Entities ?? Array.Empty<NetEntityState>();
        writer.WriteVarUInt32((uint)snapEntities.Count);
        for (var i = 0; i < snapEntities.Count; i++)
        {
            WriteEntityState(writer, snapEntities[i], true, msg.CellOrigin);
        }
    }

    private static bool TryReadWorldSnapshotDelta(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt64(out var snapTick) ||
            !reader.TryReadVarUInt32(out var ackInputSeq) ||
            !reader.TryReadVector3(out var cellOrigin) ||
            !reader.TryReadVarUInt32(out var snapCount) ||
            snapCount > NetProtocol.MaxListElements)
        {
            return false;
        }
        var snapEntities = new NetEntityState[snapCount];
        for (var i = 0; i < snapEntities.Length; i++)
        {
            if (!TryReadEntityState(ref reader, true, cellOrigin, out snapEntities[i]))
            {
                return false;
            }
        }
        message = new WorldSnapshotDeltaMessage(snapTick, ackInputSeq, cellOrigin, snapEntities);
        return true;
    }

    private static void WriteEntitySpawn(PacketWriter writer, EntitySpawnMessage msg)
    {
        WriteEntityState(writer, msg.State, false, EngineVector3.Zero);
        writer.WriteString(msg.RefKey);
        writer.WriteString(msg.BaseFormKey);
        writer.WriteString(msg.DisplayName);
    }

    private static bool TryReadEntitySpawn(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!TryReadEntityState(ref reader, false, EngineVector3.Zero, out var spawnState) ||
            !reader.TryReadString(out var refKey) ||
            !reader.TryReadString(out var baseFormKey) ||
            !reader.TryReadString(out var entityDisplay))
        {
            return false;
        }
        message = new EntitySpawnMessage(spawnState, refKey, baseFormKey, entityDisplay);
        return true;
    }

    private static void WriteEntityDespawn(PacketWriter writer, EntityDespawnMessage msg)
    {
        writer.WriteVarUInt32(msg.NetEntityId);
        writer.WriteByte(msg.ReasonCode);
    }

    private static bool TryReadEntityDespawn(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var despawnId) ||
            !reader.TryReadByte(out var despawnReason))
        {
            return false;
        }
        message = new EntityDespawnMessage(despawnId, despawnReason);
        return true;
    }

    private static void WriteWeaponFireReq(PacketWriter writer, WeaponFireReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteVarUInt64(msg.ClientTick);
        writer.WriteVarUInt32(msg.WeaponFormId);
        writer.WriteVector3(msg.MuzzleOrigin);
        writer.WriteVector3(msg.AimDirection);
        writer.WriteVarUInt32(msg.TargetEntityId);
    }

    private static bool TryReadWeaponFireReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var fireReqId) ||
            !reader.TryReadVarUInt64(out var fireTick) ||
            !reader.TryReadVarUInt32(out var fireWeapon) ||
            !reader.TryReadVector3(out var muzzle) ||
            !reader.TryReadVector3(out var aimDir) ||
            !reader.TryReadVarUInt32(out var fireTarget))
        {
            return false;
        }
        message = new WeaponFireReqMessage(fireReqId, fireTick, fireWeapon, muzzle, aimDir, fireTarget);
        return true;
    }

    private static void WriteVatsShotReq(PacketWriter writer, VatsShotReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteVarUInt64(msg.ClientTick);
        writer.WriteVarUInt32(msg.TargetEntityId);
        writer.WriteByte(msg.BodyPartIndex);
        writer.WriteVarUInt32(msg.WeaponFormId);
        writer.WriteBool(msg.UseCritical);
    }

    private static bool TryReadVatsShotReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var vatsReqId) ||
            !reader.TryReadVarUInt64(out var vatsTick) ||
            !reader.TryReadVarUInt32(out var vatsTarget) ||
            !reader.TryReadByte(out var bodyPart) ||
            !reader.TryReadVarUInt32(out var vatsWeapon) ||
            !reader.TryReadBool(out var useCrit))
        {
            return false;
        }
        message = new VatsShotReqMessage(vatsReqId, vatsTick, vatsTarget, bodyPart, vatsWeapon, useCrit);
        return true;
    }

    private static void WriteDamageConfirmEvent(PacketWriter writer, DamageConfirmEventMessage msg)
    {
        writer.WriteVarUInt64(msg.ServerTick);
        writer.WriteVarUInt32(msg.AttackerEntityId);
        writer.WriteVarUInt32(msg.TargetEntityId);
        writer.WriteSingle(msg.DamageAmount);
        writer.WriteByte(msg.BodyPartIndex);
        writer.WriteBool(msg.IsCritical);
        writer.WriteSingle(msg.TargetRemainingHealth);
    }

    private static bool TryReadDamageConfirmEvent(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt64(out var dmgTick) ||
            !reader.TryReadVarUInt32(out var attackerId) ||
            !reader.TryReadVarUInt32(out var targetId) ||
            !reader.TryReadSingle(out var dmgAmount) ||
            !reader.TryReadByte(out var dmgPart) ||
            !reader.TryReadBool(out var isCrit) ||
            !reader.TryReadSingle(out var remHealth))
        {
            return false;
        }
        message = new DamageConfirmEventMessage(dmgTick, attackerId, targetId, dmgAmount, dmgPart, isCrit, remHealth);
        return true;
    }

    private static void WriteActorDeathEvent(PacketWriter writer, ActorDeathEventMessage msg)
    {
        writer.WriteVarUInt64(msg.ServerTick);
        writer.WriteVarUInt32(msg.VictimEntityId);
        writer.WriteVarUInt32(msg.KillerEntityId);
        writer.WriteVector3(msg.DeathPosition);
    }

    private static bool TryReadActorDeathEvent(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt64(out var deathTick) ||
            !reader.TryReadVarUInt32(out var victimId) ||
            !reader.TryReadVarUInt32(out var killerId) ||
            !reader.TryReadVector3(out var deathPos))
        {
            return false;
        }
        message = new ActorDeathEventMessage(deathTick, victimId, killerId, deathPos);
        return true;
    }

    private static void WriteActivateReq(PacketWriter writer, ActivateReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteString(msg.TargetRefKey);
        writer.WriteBool(msg.DefaultProcessingOnly);
    }

    private static bool TryReadActivateReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var actReqId) ||
            !reader.TryReadString(out var actTarget) ||
            !reader.TryReadBool(out var defaultOnly))
        {
            return false;
        }
        message = new ActivateReqMessage(actReqId, actTarget, defaultOnly);
        return true;
    }

    private static void WriteDoorStateDelta(PacketWriter writer, DoorStateDeltaMessage msg)
    {
        writer.WriteString(msg.DoorRefKey);
        writer.WriteBool(msg.IsOpen);
        writer.WriteBool(msg.IsLocked);
        writer.WriteVarInt32(msg.LockLevel);
    }

    private static bool TryReadDoorStateDelta(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var doorRef) ||
            !reader.TryReadBool(out var doorOpen) ||
            !reader.TryReadBool(out var doorLocked) ||
            !reader.TryReadVarInt32(out var lockLevel))
        {
            return false;
        }
        message = new DoorStateDeltaMessage(doorRef, doorOpen, doorLocked, lockLevel);
        return true;
    }

    private static void WriteContainerTxReq(PacketWriter writer, ContainerTxReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteString(msg.SourceContainerKey);
        writer.WriteString(msg.TargetContainerKey);
        writer.WriteString(msg.ItemKey);
        writer.WriteVarInt32(msg.Count);
        writer.WriteVarUInt64(msg.ExpectedSourceRevision);
    }

    private static bool TryReadContainerTxReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var txReqId) ||
            !reader.TryReadString(out var srcContainer) ||
            !reader.TryReadString(out var dstContainer) ||
            !reader.TryReadString(out var txItem) ||
            !reader.TryReadVarInt32(out var txCount) ||
            !reader.TryReadVarUInt64(out var expectedRev))
        {
            return false;
        }
        message = new ContainerTxReqMessage(txReqId, srcContainer, dstContainer, txItem, txCount, expectedRev);
        return true;
    }

    private static void WriteContainerDelta(PacketWriter writer, ContainerDeltaMessage msg)
    {
        writer.WriteString(msg.ContainerKey);
        writer.WriteVarUInt64(msg.NewRevision);
        writer.WriteVarUInt32(msg.ResolvedRequestId);
        writer.WriteByte(msg.OutcomeCode);
        WriteContainerItems(writer, msg.Items);
    }

    private static bool TryReadContainerDelta(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var containerKey) ||
            !reader.TryReadVarUInt64(out var newRev) ||
            !reader.TryReadVarUInt32(out var resolvedReq) ||
            !reader.TryReadByte(out var outcomeCode) ||
            !TryReadContainerItems(ref reader, out var containerItems))
        {
            return false;
        }
        message = new ContainerDeltaMessage(containerKey, newRev, resolvedReq, outcomeCode, containerItems!);
        return true;
    }

    private static void WritePlayerInventoryDelta(PacketWriter writer, PlayerInventoryDeltaMessage msg)
    {
        writer.WriteVarUInt32(msg.TargetPlayerId.Value);
        writer.WriteVarUInt64(msg.Revision);
        WriteContainerItems(writer, msg.Items);
    }

    private static bool TryReadPlayerInventoryDelta(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var invPlayerRaw) ||
            !reader.TryReadVarUInt64(out var invRev) ||
            !TryReadContainerItems(ref reader, out var invItems))
        {
            return false;
        }
        message = new PlayerInventoryDeltaMessage(new PlayerId(invPlayerRaw), invRev, invItems!);
        return true;
    }

    private static bool TryReadQuestStateDelta(ref PacketReader reader, out INetMessage? message)
    {
        if (!TryReadQuestStateFields(ref reader, out var questDelta))
        {
            message = null;
            return false;
        }
        message = questDelta;
        return true;
    }

    private static void WriteSceneDirective(PacketWriter writer, SceneDirectiveMessage msg)
    {
        writer.WriteString(msg.SceneKey);
        writer.WriteByte(msg.ActionCode);
        writer.WriteVarInt32(msg.PhaseIndex);
        writer.WriteOptionalString(msg.SpeakerRefKey);
        writer.WriteOptionalString(msg.TopicKey);
    }

    private static bool TryReadSceneDirective(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var sceneKey) ||
            !reader.TryReadByte(out var sceneAction) ||
            !reader.TryReadVarInt32(out var phaseIndex) ||
            !reader.TryReadOptionalString(out var speakerRef) ||
            !reader.TryReadOptionalString(out var topicKey))
        {
            return false;
        }
        message = new SceneDirectiveMessage(sceneKey, sceneAction, phaseIndex, speakerRef, topicKey);
        return true;
    }

    private static void WriteDialogueStartReq(PacketWriter writer, DialogueStartReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteString(msg.TargetActorRefKey);
    }

    private static bool TryReadDialogueStartReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var dlgStartId) ||
            !reader.TryReadString(out var dlgStartTarget))
        {
            return false;
        }
        message = new DialogueStartReqMessage(dlgStartId, dlgStartTarget);
        return true;
    }

    private static void WriteDialogueChoiceReq(PacketWriter writer, DialogueChoiceReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteString(msg.TargetActorRefKey);
        writer.WriteVarInt32(msg.ChoiceIndex);
    }

    private static bool TryReadDialogueChoiceReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var dlgChoiceId) ||
            !reader.TryReadString(out var dlgChoiceTarget) ||
            !reader.TryReadVarInt32(out var choiceIndex))
        {
            return false;
        }
        message = new DialogueChoiceReqMessage(dlgChoiceId, dlgChoiceTarget, choiceIndex);
        return true;
    }

    private static void WriteDialogueStateEvent(PacketWriter writer, DialogueStateEventMessage msg)
    {
        writer.WriteString(msg.SpeakerRefKey);
        writer.WriteString(msg.SubtitleText);
        writer.WriteBool(msg.IsEnded);
        var options = msg.Options ?? Array.Empty<DialogueOptionEntry>();
        writer.WriteVarUInt32((uint)options.Count);
        for (var i = 0; i < options.Count; i++)
        {
            writer.WriteVarInt32(options[i].Index);
            writer.WriteString(options[i].PromptText);
            writer.WriteBool(options[i].IsEnabled);
        }
    }

    private static bool TryReadDialogueStateEvent(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var dlgSpeaker) ||
            !reader.TryReadString(out var subtitle) ||
            !reader.TryReadBool(out var isEnded) ||
            !reader.TryReadVarUInt32(out var optCount) ||
            optCount > NetProtocol.MaxListElements)
        {
            return false;
        }
        var options = new DialogueOptionEntry[optCount];
        for (var i = 0; i < options.Length; i++)
        {
            if (!reader.TryReadVarInt32(out var optIdx) ||
                !reader.TryReadString(out var promptText) ||
                !reader.TryReadBool(out var optEnabled))
            {
                return false;
            }
            options[i] = new DialogueOptionEntry(optIdx, promptText, optEnabled);
        }
        message = new DialogueStateEventMessage(dlgSpeaker, subtitle, isEnded, options);
        return true;
    }

    private static void WriteUiNotificationEvent(PacketWriter writer, UiNotificationEventMessage msg)
    {
        writer.WriteString(msg.Text);
        writer.WriteByte(msg.Severity);
    }

    private static bool TryReadUiNotificationEvent(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var notifText) ||
            !reader.TryReadByte(out var severity))
        {
            return false;
        }
        message = new UiNotificationEventMessage(notifText, severity);
        return true;
    }

    private static void WriteAudioDirective(PacketWriter writer, AudioDirectiveMessage msg)
    {
        writer.WriteString(msg.SoundKey);
        writer.WriteOptionalString(msg.SourceRefKey);
        writer.WriteVector3(msg.Position);
        writer.WriteSingle(msg.Volume);
        writer.WriteBool(msg.IsStop);
    }

    private static bool TryReadAudioDirective(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var soundKey) ||
            !reader.TryReadOptionalString(out var soundSource) ||
            !reader.TryReadVector3(out var soundPos) ||
            !reader.TryReadSingle(out var soundVol) ||
            !reader.TryReadBool(out var soundStop))
        {
            return false;
        }
        message = new AudioDirectiveMessage(soundKey, soundSource, soundPos, soundVol, soundStop);
        return true;
    }

    private static void WriteWorkshopTxReq(PacketWriter writer, WorkshopTxReqMessage msg)
    {
        writer.WriteVarUInt32(msg.RequestId);
        writer.WriteString(msg.WorkshopKey);
        writer.WriteByte(msg.ActionCode);
        writer.WriteString(msg.FormKey);
        writer.WriteOptionalString(msg.TargetRefKey);
        writer.WriteTransform(msg.Transform);
    }

    private static bool TryReadWorkshopTxReq(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var wsReqId) ||
            !reader.TryReadString(out var wsKey) ||
            !reader.TryReadByte(out var wsAction) ||
            !reader.TryReadString(out var wsFormKey) ||
            !reader.TryReadOptionalString(out var wsTargetRef) ||
            !reader.TryReadTransform(out var wsTransform))
        {
            return false;
        }
        message = new WorkshopTxReqMessage(wsReqId, wsKey, wsAction, wsFormKey, wsTargetRef, wsTransform);
        return true;
    }

    private static void WriteWorkshopDelta(PacketWriter writer, WorkshopDeltaMessage msg)
    {
        writer.WriteString(msg.WorkshopKey);
        writer.WriteVarUInt64(msg.Revision);
        writer.WriteVarUInt32(msg.ResolvedRequestId);
        writer.WriteBool(msg.Succeeded);
        writer.WriteByte(msg.ActionCode);
        writer.WriteString(msg.PlacedRefKey);
        writer.WriteString(msg.FormKey);
        writer.WriteTransform(msg.Transform);
    }

    private static bool TryReadWorkshopDelta(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var wsdKey) ||
            !reader.TryReadVarUInt64(out var wsdRev) ||
            !reader.TryReadVarUInt32(out var wsdReq) ||
            !reader.TryReadBool(out var wsdSucceeded) ||
            !reader.TryReadByte(out var wsdAction) ||
            !reader.TryReadString(out var wsdPlaced) ||
            !reader.TryReadString(out var wsdForm) ||
            !reader.TryReadTransform(out var wsdTransform))
        {
            return false;
        }
        message = new WorkshopDeltaMessage(wsdKey, wsdRev, wsdReq, wsdSucceeded, wsdAction, wsdPlaced, wsdForm, wsdTransform);
        return true;
    }

    private static void WriteChatMessage(PacketWriter writer, ChatMessage msg)
    {
        writer.WriteVarUInt32(msg.SenderPlayerId.Value);
        writer.WriteString(msg.SenderName);
        writer.WriteString(msg.Text);
        writer.WriteByte(msg.ChannelCode);
    }

    private static bool TryReadChatMessage(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var senderRaw) ||
            !reader.TryReadString(out var senderName) ||
            !reader.TryReadString(out var chatText) ||
            !reader.TryReadByte(out var chatChannel))
        {
            return false;
        }
        message = new ChatMessage(new PlayerId(senderRaw), senderName, chatText, chatChannel);
        return true;
    }

    private static void WriteAdminCommand(PacketWriter writer, AdminCommandMessage msg)
    {
        writer.WriteString(msg.Command);
        writer.WriteString(msg.Arguments);
    }

    private static bool TryReadAdminCommand(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadString(out var cmdName) ||
            !reader.TryReadString(out var cmdArgs))
        {
            return false;
        }
        message = new AdminCommandMessage(cmdName, cmdArgs);
        return true;
    }

    private static void WriteManifest(PacketWriter writer, ServerModManifest manifest)
    {
        writer.WriteUInt16(manifest.ProtocolVersion);
        writer.WriteString(manifest.RadicleCommit);
        writer.WriteString(manifest.PluginsHash);
        var plugins = manifest.Plugins ?? Array.Empty<PluginManifestEntry>();
        writer.WriteVarUInt32((uint)plugins.Count);
        for (var i = 0; i < plugins.Count; i++)
        {
            writer.WriteString(plugins[i].Name);
            writer.WriteVarInt64(plugins[i].Size);
            writer.WriteInt64(plugins[i].LastWriteUtcTicks);
        }
    }

    private static bool TryReadManifest(ref PacketReader reader, out ServerModManifest? manifest)
    {
        manifest = null;
        if (!reader.TryReadUInt16(out var protocolVer) ||
            !reader.TryReadString(out var radicleCommit) ||
            !reader.TryReadString(out var pluginsHash) ||
            !reader.TryReadVarUInt32(out var pluginCount) ||
            pluginCount > NetProtocol.MaxListElements)
        {
            return false;
        }
        var plugins = new PluginManifestEntry[pluginCount];
        for (var i = 0; i < plugins.Length; i++)
        {
            if (!reader.TryReadString(out var name) ||
                !reader.TryReadVarInt64(out var size) ||
                !reader.TryReadInt64(out var ticks))
            {
                return false;
            }
            plugins[i] = new PluginManifestEntry(name, size, ticks);
        }
        manifest = new ServerModManifest(protocolVer, radicleCommit, pluginsHash, plugins);
        return true;
    }

    private static void WriteEntityState(PacketWriter writer, NetEntityState state, bool cellRelative, EngineVector3 cellOrigin)
    {
        writer.WriteVarUInt32(state.NetEntityId);
        writer.WriteByte(state.EntityKind);
        if (cellRelative)
        {
            writer.WriteCellRelativeVector3(state.Position, cellOrigin);
        }
        else
        {
            writer.WriteVector3(state.Position);
        }
        writer.WriteQuantizedYaw(state.YawRad);
        writer.WriteQuantizedPitch(state.PitchRad);
        writer.WriteByte(state.LocomotionFlags);
        writer.WriteSingle(state.SpeedMps);
        writer.WriteQuantizedUnitFloat(state.HealthNormalized);
        writer.WriteVarUInt32(state.ActiveWeaponFormId);
    }

    private static bool TryReadEntityState(ref PacketReader reader, bool cellRelative, EngineVector3 cellOrigin, out NetEntityState state)
    {
        state = default;
        if (!reader.TryReadVarUInt32(out var id) ||
            !reader.TryReadByte(out var kind))
        {
            return false;
        }
        EngineVector3 pos;
        if (cellRelative)
        {
            if (!reader.TryReadCellRelativeVector3(cellOrigin, out pos))
            {
                return false;
            }
        }
        else
        {
            if (!reader.TryReadVector3(out pos))
            {
                return false;
            }
        }
        if (!reader.TryReadQuantizedYaw(out var yaw) ||
            !reader.TryReadQuantizedPitch(out var pitch) ||
            !reader.TryReadByte(out var locoFlags) ||
            !reader.TryReadSingle(out var speed) ||
            !reader.TryReadQuantizedUnitFloat(out var healthNorm) ||
            !reader.TryReadVarUInt32(out var weaponId))
        {
            return false;
        }
        state = new NetEntityState(id, kind, pos, yaw, pitch, locoFlags, speed, healthNorm, weaponId);
        return true;
    }

    private static void WriteContainerItems(PacketWriter writer, IReadOnlyList<NetContainerItemDelta>? items)
    {
        var list = items ?? Array.Empty<NetContainerItemDelta>();
        writer.WriteVarUInt32((uint)list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            writer.WriteString(list[i].ItemKey);
            writer.WriteVarInt32(list[i].CountDelta);
            writer.WriteVarInt32(list[i].NewTotalCount);
            writer.WriteBool(list[i].IsEquipped);
        }
    }

    private static bool TryReadContainerItems(ref PacketReader reader, out NetContainerItemDelta[]? items)
    {
        items = null;
        if (!reader.TryReadVarUInt32(out var count) || count > NetProtocol.MaxListElements)
        {
            return false;
        }
        var result = new NetContainerItemDelta[count];
        for (var i = 0; i < result.Length; i++)
        {
            if (!reader.TryReadString(out var itemKey) ||
                !reader.TryReadVarInt32(out var delta) ||
                !reader.TryReadVarInt32(out var total) ||
                !reader.TryReadBool(out var equipped))
            {
                return false;
            }
            result[i] = new NetContainerItemDelta(itemKey, delta, total, equipped);
        }
        items = result;
        return true;
    }

    private static void WriteQuestStateFields(PacketWriter writer, QuestStateDeltaMessage msg)
    {
        writer.WriteString(msg.QuestKey);
        writer.WriteVarInt32(msg.CurrentStage);
        writer.WriteBool(msg.IsRunning);
        writer.WriteBool(msg.IsCompleted);
        writer.WriteBool(msg.IsFailed);
        writer.WriteVarInt32(msg.ObjectiveIndex);
        writer.WriteBool(msg.ObjectiveDisplayed);
        writer.WriteBool(msg.ObjectiveCompleted);
    }

    private static bool TryReadQuestStateFields(ref PacketReader reader, out QuestStateDeltaMessage? msg)
    {
        msg = null;
        if (!reader.TryReadString(out var questKey) ||
            !reader.TryReadVarInt32(out var stage) ||
            !reader.TryReadBool(out var running) ||
            !reader.TryReadBool(out var completed) ||
            !reader.TryReadBool(out var failed) ||
            !reader.TryReadVarInt32(out var objIdx) ||
            !reader.TryReadBool(out var objDisp) ||
            !reader.TryReadBool(out var objComp))
        {
            return false;
        }
        msg = new QuestStateDeltaMessage(questKey, stage, running, completed, failed, objIdx, objDisp, objComp);
        return true;
    }

    private static void WriteVoiceFrame(PacketWriter writer, VoiceFrameMessage msg)
    {
        var payload = msg.AudioPayload ?? Array.Empty<byte>();
        if (payload.Length > VoiceFrameMessage.MaxVoicePayloadBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(msg),
                $"VoiceFrameMessage payload exceeds {VoiceFrameMessage.MaxVoicePayloadBytes} bytes.");
        }

        writer.WriteVarUInt32(msg.SenderId.Value);
        writer.WriteUInt32(msg.Sequence);
        writer.WriteByte(msg.ChannelMode);
        writer.WriteUInt16(msg.SampleRateHz);
        writer.WriteByte(msg.CodecId);
        writer.WriteBytes(payload);
    }

    private static bool TryReadVoiceFrame(ref PacketReader reader, out INetMessage? message)
    {
        message = null;
        if (!reader.TryReadVarUInt32(out var senderRaw)
            || !reader.TryReadUInt32(out var sequence)
            || !reader.TryReadByte(out var channelMode)
            || !reader.TryReadUInt16(out var sampleRateHz)
            || !reader.TryReadByte(out var codecId)
            || !reader.TryReadBytes(out var audioPayload, VoiceFrameMessage.MaxVoicePayloadBytes))
        {
            return false;
        }

        message = new VoiceFrameMessage(
            new PlayerId(senderRaw),
            sequence,
            channelMode,
            sampleRateHz,
            codecId,
            audioPayload);
        return true;
    }
}
