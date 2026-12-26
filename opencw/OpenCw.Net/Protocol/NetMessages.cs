using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;

namespace OpenCommonwealth.Net.Protocol;

public static class NetProtocol
{
    public const ushort ProtocolVersion = 1;
    public const int MaxPacketBytes = 65536;
    public const int RecommendedMtuPayloadBytes = 1200;
    public const int MaxListElements = 2048;
}

public enum NetMessageKind : byte
{
    Hello = 1,
    ServerManifest = 2,
    JoinRequest = 3,
    JoinAccepted = 4,
    JoinRejected = 5,
    FormKeyTableDelta = 6,
    InitialWorldSnapshot = 7,
    EnterCell = 8,
    CellReady = 9,
    WorldClockWeatherSync = 10,
    PlayerInputCmd = 11,
    WorldSnapshotDelta = 12,
    EntitySpawn = 13,
    EntityDespawn = 14,
    WeaponFireReq = 15,
    VatsShotReq = 16,
    DamageConfirmEvent = 17,
    ActorDeathEvent = 18,
    ActivateReq = 19,
    DoorStateDelta = 20,
    ContainerTxReq = 21,
    ContainerDelta = 22,
    PlayerInventoryDelta = 23,
    QuestStateDelta = 24,
    SceneDirective = 25,
    DialogueStartReq = 26,
    DialogueChoiceReq = 27,
    DialogueStateEvent = 28,
    UiNotificationEvent = 29,
    AudioDirective = 30,
    WorkshopTxReq = 31,
    WorkshopDelta = 32,
    ChatMessage = 33,
    AdminCommand = 34,
    VoiceFrame = 35,
}

public interface INetMessage
{
    NetMessageKind Kind { get; }
}

public readonly record struct NetEntityState(
    uint NetEntityId,
    byte EntityKind,
    EngineVector3 Position,
    double YawRad,
    double PitchRad,
    byte LocomotionFlags,
    float SpeedMps,
    float HealthNormalized,
    uint ActiveWeaponFormId);

public readonly record struct NetContainerItemDelta(
    string ItemKey,
    int CountDelta,
    int NewTotalCount,
    bool IsEquipped);

public readonly record struct DialogueOptionEntry(
    int Index,
    string PromptText,
    bool IsEnabled);

public sealed record HelloMessage(
    ushort ProtocolVersion,
    string ClientVersion,
    string AccountId,
    string DisplayName,
    ulong ClientNonce) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.Hello;
}

public sealed record ServerManifestMessage(
    ServerModManifest Manifest,
    string ServerName,
    int CurrentPlayers,
    int MaxPlayers,
    QuestSyncMode QuestSyncMode,
    VatsMode VatsMode,
    PvpMode PvpMode) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.ServerManifest;
}

public sealed record JoinRequestMessage(
    string AccountId,
    string DisplayName,
    ServerModManifest LocalManifest,
    byte[] AuthTicket) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.JoinRequest;
}

public sealed record JoinAcceptedMessage(
    PlayerId AssignedPlayerId,
    uint PlayerEntityId,
    ulong ServerTick,
    int TickRateHz,
    QuestSyncMode QuestSyncMode,
    VatsMode VatsMode,
    PvpMode PvpMode,
    string InitialWorldspaceKey,
    string? InitialInteriorCellKey,
    EngineVector3 SpawnPosition,
    double SpawnYawRad) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.JoinAccepted;
}

public sealed record JoinRejectedMessage(
    DisconnectReason Reason,
    string Detail) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.JoinRejected;
}

public sealed record FormKeyTableDeltaMessage(
    IReadOnlyList<FormKeyEntry> Entries) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.FormKeyTableDelta;
}

public sealed record InitialWorldSnapshotMessage(
    ulong ServerTick,
    double GameHour,
    string WeatherFormKey,
    IReadOnlyList<NetEntityState> Entities,
    IReadOnlyList<QuestStateDeltaMessage> Quests) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.InitialWorldSnapshot;
}

public sealed record EnterCellMessage(
    string WorldspaceKey,
    string? InteriorCellKey,
    int ExteriorGridX,
    int ExteriorGridY,
    EngineVector3 Position,
    double YawRad) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.EnterCell;
}

public sealed record CellReadyMessage(
    string WorldspaceKey,
    string? InteriorCellKey,
    int ExteriorGridX,
    int ExteriorGridY) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.CellReady;
}

public sealed record WorldClockWeatherSyncMessage(
    ulong ServerTick,
    double GameHour,
    double TimeScale,
    string WeatherFormKey,
    double CloudCoverage,
    double FogNear,
    double FogFar) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.WorldClockWeatherSync;
}

public sealed record PlayerInputCmdMessage(
    uint Sequence,
    ulong ClientTick,
    float MoveX,
    float MoveY,
    double YawRad,
    double PitchRad,
    uint ButtonsMask,
    float DeltaSeconds) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.PlayerInputCmd;
}

public sealed record WorldSnapshotDeltaMessage(
    ulong ServerTick,
    uint LastAckInputSequence,
    EngineVector3 CellOrigin,
    IReadOnlyList<NetEntityState> Entities) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.WorldSnapshotDelta;
}

public sealed record EntitySpawnMessage(
    NetEntityState State,
    string RefKey,
    string BaseFormKey,
    string DisplayName) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.EntitySpawn;
}

public sealed record EntityDespawnMessage(
    uint NetEntityId,
    byte ReasonCode) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.EntityDespawn;
}

public sealed record WeaponFireReqMessage(
    uint RequestId,
    ulong ClientTick,
    uint WeaponFormId,
    EngineVector3 MuzzleOrigin,
    EngineVector3 AimDirection,
    uint TargetEntityId) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.WeaponFireReq;
}

public sealed record VatsShotReqMessage(
    uint RequestId,
    ulong ClientTick,
    uint TargetEntityId,
    byte BodyPartIndex,
    uint WeaponFormId,
    bool UseCritical) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.VatsShotReq;
}

public sealed record DamageConfirmEventMessage(
    ulong ServerTick,
    uint AttackerEntityId,
    uint TargetEntityId,
    float DamageAmount,
    byte BodyPartIndex,
    bool IsCritical,
    float TargetRemainingHealth) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.DamageConfirmEvent;
}

public sealed record ActorDeathEventMessage(
    ulong ServerTick,
    uint VictimEntityId,
    uint KillerEntityId,
    EngineVector3 DeathPosition) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.ActorDeathEvent;
}

public sealed record ActivateReqMessage(
    uint RequestId,
    string TargetRefKey,
    bool DefaultProcessingOnly) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.ActivateReq;
}

public sealed record DoorStateDeltaMessage(
    string DoorRefKey,
    bool IsOpen,
    bool IsLocked,
    int LockLevel) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.DoorStateDelta;
}

public sealed record ContainerTxReqMessage(
    uint RequestId,
    string SourceContainerKey,
    string TargetContainerKey,
    string ItemKey,
    int Count,
    ulong ExpectedSourceRevision) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.ContainerTxReq;
}

public sealed record ContainerDeltaMessage(
    string ContainerKey,
    ulong NewRevision,
    uint ResolvedRequestId,
    byte OutcomeCode,
    IReadOnlyList<NetContainerItemDelta> Items) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.ContainerDelta;
}

public sealed record PlayerInventoryDeltaMessage(
    PlayerId TargetPlayerId,
    ulong Revision,
    IReadOnlyList<NetContainerItemDelta> Items) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.PlayerInventoryDelta;
}

public sealed record QuestStateDeltaMessage(
    string QuestKey,
    int CurrentStage,
    bool IsRunning,
    bool IsCompleted,
    bool IsFailed,
    int ObjectiveIndex,
    bool ObjectiveDisplayed,
    bool ObjectiveCompleted) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.QuestStateDelta;
}

public sealed record SceneDirectiveMessage(
    string SceneKey,
    byte ActionCode,
    int PhaseIndex,
    string? SpeakerRefKey,
    string? TopicKey) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.SceneDirective;
}

public sealed record DialogueStartReqMessage(
    uint RequestId,
    string TargetActorRefKey) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.DialogueStartReq;
}

public sealed record DialogueChoiceReqMessage(
    uint RequestId,
    string TargetActorRefKey,
    int ChoiceIndex) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.DialogueChoiceReq;
}

public sealed record DialogueStateEventMessage(
    string SpeakerRefKey,
    string SubtitleText,
    bool IsEnded,
    IReadOnlyList<DialogueOptionEntry> Options) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.DialogueStateEvent;
}

public sealed record UiNotificationEventMessage(
    string Text,
    byte Severity) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.UiNotificationEvent;
}

public sealed record AudioDirectiveMessage(
    string SoundKey,
    string? SourceRefKey,
    EngineVector3 Position,
    float Volume,
    bool IsStop) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.AudioDirective;
}

public sealed record WorkshopTxReqMessage(
    uint RequestId,
    string WorkshopKey,
    byte ActionCode,
    string FormKey,
    string? TargetRefKey,
    EngineTransform Transform) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.WorkshopTxReq;
}

public sealed record WorkshopDeltaMessage(
    string WorkshopKey,
    ulong Revision,
    uint ResolvedRequestId,
    bool Succeeded,
    byte ActionCode,
    string PlacedRefKey,
    string FormKey,
    EngineTransform Transform) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.WorkshopDelta;
}

public sealed record ChatMessage(
    PlayerId SenderPlayerId,
    string SenderName,
    string Text,
    byte ChannelCode) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.ChatMessage;
}

public sealed record AdminCommandMessage(
    string Command,
    string Arguments) : INetMessage
{
    public NetMessageKind Kind => NetMessageKind.AdminCommand;
}

public sealed record VoiceFrameMessage(
    PlayerId SenderId,
    uint Sequence,
    byte ChannelMode,
    ushort SampleRateHz,
    byte CodecId,
    byte[] AudioPayload) : INetMessage
{
    public const int MaxVoicePayloadBytes = 1024;

    public NetMessageKind Kind => NetMessageKind.VoiceFrame;
}
