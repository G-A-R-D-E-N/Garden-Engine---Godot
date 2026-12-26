using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Handshake;
using OpenCommonwealth.Net.Protocol;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class ProtocolCodecTests
{
    [Fact]
    public void All34MessageTypesRoundTripCleanly()
    {
        var manifest = ServerModManifest.Create(
            NetProtocol.ProtocolVersion,
            "abc123def456",
            new[]
            {
                new PluginManifestEntry("Fallout4.esm", 385_000_000L, 638_000_000_000_000_000L),
                new PluginManifestEntry("DLCRobot.esm", 42_000_000L, 638_000_000_000_000_100L),
            });

        var entity = new NetEntityState(
            NetEntityId: 42u,
            EntityKind: 2,
            Position: new EngineVector3(1234.567, -89.25, 456.125),
            YawRad: 1.5,
            PitchRad: -0.35,
            LocomotionFlags: 0x05,
            SpeedMps: 4.25f,
            HealthNormalized: 0.75f,
            ActiveWeaponFormId: 77u);

        var transform = new EngineTransform(
            new EngineVector3(10.5, 20.25, -30.75),
            new EngineVector3(1.0, 0.0, 0.0),
            new EngineVector3(0.0, 1.0, 0.0),
            new EngineVector3(0.0, 0.0, 1.0));

        var questDelta = new QuestStateDeltaMessage(
            "0001CC2A:Fallout4.esm",
            CurrentStage: 20,
            IsRunning: true,
            IsCompleted: false,
            IsFailed: false,
            ObjectiveIndex: 10,
            ObjectiveDisplayed: true,
            ObjectiveCompleted: false);

        var itemDelta = new NetContainerItemDelta("00023736:Fallout4.esm", -2, 3, true);

        var allMessages = new INetMessage[]
        {
            new HelloMessage(NetProtocol.ProtocolVersion, "0.2.0", "steam:76561198000000001", "Nate", 0xCAFEBABE12345678UL),
            new ServerManifestMessage(manifest, "Sanctuary Co-Op", 2, 8, QuestSyncMode.SharedWorld, VatsMode.RealTime, PvpMode.Consent),
            new JoinRequestMessage("gog:987654", "Nora", manifest, new byte[] { 1, 2, 3, 4, 5 }),
            new JoinAcceptedMessage(new PlayerId(2u), 1002u, 450UL, 20, QuestSyncMode.PerParty, VatsMode.ConsensusSlowMotion, PvpMode.Full, "Commonwealth", null, new EngineVector3(100.25, 12.5, -200.75), 2.1),
            new JoinRejectedMessage(DisconnectReason.ModMismatch, "Missing DLCRobot.esm"),
            new FormKeyTableDeltaMessage(new[] { new FormKeyEntry(1u, "000014:Fallout4.esm"), new FormKeyEntry(2u, "0001CC2A:Fallout4.esm") }),
            new InitialWorldSnapshotMessage(120UL, 14.5, "0002B52A:Fallout4.esm", new[] { entity }, new[] { questDelta }),
            new EnterCellMessage("Commonwealth", "0000E2E2:Fallout4.esm", -22, 18, new EngineVector3(5.0, 1.0, 2.0), 0.75),
            new CellReadyMessage("Commonwealth", null, -22, 18),
            new WorldClockWeatherSyncMessage(500UL, 18.25, 20.0, "0002B52A:Fallout4.esm", 0.4, 50.0, 1200.0),
            new PlayerInputCmdMessage(99u, 501UL, 0.5f, -1.0f, 1.25, -0.25, 0x00FFu, 0.05f),
            new WorldSnapshotDeltaMessage(502UL, 99u, new EngineVector3(1200.0, -100.0, 450.0), new[] { entity }),
            new EntitySpawnMessage(entity, "player:2", "000007:Fallout4.esm", "Nora"),
            new EntityDespawnMessage(42u, 1),
            new WeaponFireReqMessage(7u, 503UL, 77u, new EngineVector3(1.0, 2.0, 3.0), new EngineVector3(0.0, 0.0, -1.0), 88u),
            new VatsShotReqMessage(8u, 504UL, 88u, 2, 77u, true),
            new DamageConfirmEventMessage(505UL, 42u, 88u, 37.5f, 2, true, 62.5f),
            new ActorDeathEventMessage(506UL, 88u, 42u, new EngineVector3(12.0, 0.5, -4.0)),
            new ActivateReqMessage(9u, "0001A2B3:Fallout4.esm", false),
            new DoorStateDeltaMessage("0001A2B3:Fallout4.esm", true, false, 25),
            new ContainerTxReqMessage(10u, "00020001:Fallout4.esm", "player:2", "00023736:Fallout4.esm", 1, 5UL),
            new ContainerDeltaMessage("00020001:Fallout4.esm", 6UL, 10u, 0, new[] { itemDelta }),
            new PlayerInventoryDeltaMessage(new PlayerId(2u), 11UL, new[] { itemDelta }),
            questDelta,
            new SceneDirectiveMessage("0001F000:Fallout4.esm", 1, 2, "0001A4D8:Fallout4.esm", "0001F010:Fallout4.esm"),
            new DialogueStartReqMessage(11u, "0001A4D8:Fallout4.esm"),
            new DialogueChoiceReqMessage(12u, "0001A4D8:Fallout4.esm", 2),
            new DialogueStateEventMessage("0001A4D8:Fallout4.esm", "Welcome back to Sanctuary.", false, new[] { new DialogueOptionEntry(0, "Yes", true), new DialogueOptionEntry(1, "Sarcastic", false) }),
            new UiNotificationEventMessage("Codsworth liked that.", 1),
            new AudioDirectiveMessage("0003B2A1:Fallout4.esm", "0001A4D8:Fallout4.esm", new EngineVector3(3.0, 1.5, -2.0), 0.85f, false),
            new WorkshopTxReqMessage(13u, "000250FE:Fallout4.esm", 1, "0001B2C3:Fallout4.esm", null, transform),
            new WorkshopDeltaMessage("000250FE:Fallout4.esm", 4UL, 13u, true, 1, "placed:99", "0001B2C3:Fallout4.esm", transform),
            new ChatMessage(new PlayerId(2u), "Nora", "Found a fusion core!", 1),
            new AdminCommandMessage("kick", "player:3 grieving"),
            new VoiceFrameMessage(new PlayerId(2u), 14u, 0, 16000, 1, new byte[] { 0x11, 0x22, 0x33, 0x44 }),
        };

        var allKinds = Enum.GetValues<NetMessageKind>();
        Assert.Equal(allKinds.Length, allMessages.Length);
        Assert.Equal(allKinds.Length, allMessages.Select(static m => m.Kind).Distinct().Count());

        foreach (var original in allMessages)
        {
            var channel = NetMessageCodec.DefaultChannelFor(original.Kind);
            Assert.True(Enum.IsDefined(channel));

            var bytes = NetMessageCodec.Encode(original);
            Assert.True(bytes.Length > 0);

            var ok = NetMessageCodec.TryDecode(bytes, out var decoded);
            Assert.True(ok, $"Failed to decode {original.Kind}");
            Assert.NotNull(decoded);
            Assert.Equal(original.Kind, decoded!.Kind);

            AssertMessageEquivalent(original, decoded);

            for (var cut = 0; cut < bytes.Length; cut++)
            {
                var truncated = bytes.AsSpan(0, cut);
                var truncatedOk = NetMessageCodec.TryDecode(truncated, out _);
                Assert.False(truncatedOk, $"Truncated {original.Kind} at {cut}/{bytes.Length} unexpectedly succeeded.");
            }
        }
    }

    [Fact]
    public void VarIntAndQuantizationRoundTripWithinTolerance()
    {
        var writer = new PacketWriter(64);
        int[] signed32 = { 0, 1, -1, 63, -64, 127, -128, 16384, -16385, int.MinValue, int.MaxValue };
        uint[] unsigned32 = { 0u, 1u, 127u, 128u, 16383u, 16384u, uint.MaxValue };
        long[] signed64 = { 0L, 1L, -1L, 1_000_000_000L, -1_000_000_000L, long.MinValue, long.MaxValue };
        ulong[] unsigned64 = { 0UL, 1UL, 127UL, 128UL, 1UL << 35, ulong.MaxValue };

        foreach (var v in signed32) writer.WriteVarInt32(v);
        foreach (var v in unsigned32) writer.WriteVarUInt32(v);
        foreach (var v in signed64) writer.WriteVarInt64(v);
        foreach (var v in unsigned64) writer.WriteVarUInt64(v);

        var origin = new EngineVector3(4096.0, 128.0, -8192.0);
        var exactPosition = new EngineVector3(4123.456789123, 130.987654321, -8175.123456789);
        writer.WriteVector3(exactPosition);
        writer.WriteCellRelativeVector3(exactPosition, origin, 1000.0);

        double[] yaws = { 0.0, 0.5, Math.PI, (Math.PI * 2.0) - 0.001, -0.75 };
        foreach (var yaw in yaws) writer.WriteQuantizedYaw(yaw);

        double[] pitches = { -Math.PI * 0.5, -0.4, 0.0, 0.65, Math.PI * 0.5, 9.0, -9.0 };
        foreach (var pitch in pitches) writer.WriteQuantizedPitch(pitch);

        float[] unitFloats = { 0.0f, 0.25f, 0.5f, 0.75f, 1.0f, -2.0f, 3.0f, float.NaN };
        foreach (var u in unitFloats) writer.WriteQuantizedUnitFloat(u);

        var reader = new PacketReader(writer.WrittenSpan);

        foreach (var expected in signed32)
        {
            Assert.True(reader.TryReadVarInt32(out var actual));
            Assert.Equal(expected, actual);
        }
        foreach (var expected in unsigned32)
        {
            Assert.True(reader.TryReadVarUInt32(out var actual));
            Assert.Equal(expected, actual);
        }
        foreach (var expected in signed64)
        {
            Assert.True(reader.TryReadVarInt64(out var actual));
            Assert.Equal(expected, actual);
        }
        foreach (var expected in unsigned64)
        {
            Assert.True(reader.TryReadVarUInt64(out var actual));
            Assert.Equal(expected, actual);
        }

        Assert.True(reader.TryReadVector3(out var readExact));
        Assert.Equal(exactPosition, readExact);

        Assert.True(reader.TryReadCellRelativeVector3(origin, out var readQuantized, 1000.0));
        Assert.True(exactPosition.DistanceTo(readQuantized) < 0.002);

        foreach (var yaw in yaws)
        {
            Assert.True(reader.TryReadQuantizedYaw(out var decodedYaw));
            var expectedWrapped = yaw % (Math.PI * 2.0);
            if (expectedWrapped < 0.0) expectedWrapped += Math.PI * 2.0;
            Assert.True(Math.Abs(decodedYaw - expectedWrapped) < 0.001);
        }

        foreach (var pitch in pitches)
        {
            Assert.True(reader.TryReadQuantizedPitch(out var decodedPitch));
            var clamped = Math.Clamp(pitch, -Math.PI * 0.5, Math.PI * 0.5);
            Assert.True(Math.Abs(decodedPitch - clamped) < 0.001);
        }

        foreach (var u in unitFloats)
        {
            Assert.True(reader.TryReadQuantizedUnitFloat(out var decodedUnit));
            var expected = float.IsFinite(u) ? Math.Clamp(u, 0.0f, 1.0f) : 0.0f;
            Assert.True(Math.Abs(decodedUnit - expected) < 0.001f);
        }

        Assert.True(reader.IsEnd);
    }

    [Fact]
    public void FormKeyTableIncrementalSyncAndConflictRejection()
    {
        var serverTable = new FormKeyTable();
        var clientTable = new FormKeyTable();

        var id1 = serverTable.Intern("000014:Fallout4.esm");
        var id1Dup = serverTable.Intern("  000014:fallout4.esm  ");
        var id2 = serverTable.Intern("0001CC2A:Fallout4.esm");

        Assert.Equal(1u, id1);
        Assert.Equal(id1, id1Dup);
        Assert.Equal(2u, id2);
        Assert.Equal(0u, serverTable.Intern("   "));
        Assert.Equal(2, serverTable.Count);
        Assert.Equal(2u, serverTable.HighestAssignedId);

        var firstDelta = serverTable.FlushPendingDeltas();
        Assert.Equal(2, firstDelta.Count);
        Assert.Empty(serverTable.FlushPendingDeltas());

        Assert.True(clientTable.ApplyDelta(firstDelta));
        Assert.True(clientTable.TryGetFormKey(id1, out var resolved1));
        Assert.Equal("000014:Fallout4.esm", resolved1);
        Assert.True(clientTable.TryGetId("0001CC2A:Fallout4.esm", out var resolvedId2));
        Assert.Equal(id2, resolvedId2);

        var id3 = serverTable.Intern("00023736:Fallout4.esm");
        var incremental = serverTable.CaptureDeltaSince(id2);
        Assert.Single(incremental);
        Assert.Equal(id3, incremental[0].NetFormId);
        Assert.True(clientTable.ApplyDelta(incremental));
        Assert.Equal(3, clientTable.Count);

        Assert.True(clientTable.ApplyDelta(new[] { new FormKeyEntry(id3, "00023736:FALLOUT4.ESM") }));
        Assert.False(clientTable.ApplyDelta(new[] { new FormKeyEntry(id3, "00099999:Fallout4.esm") }));
        Assert.False(clientTable.ApplyDelta(new[] { new FormKeyEntry(99u, "00023736:Fallout4.esm") }));
        Assert.False(clientTable.ApplyDelta(new[] { new FormKeyEntry(0u, "00099999:Fallout4.esm") }));
    }

    [Fact]
    public void MalformedAndRandomFuzzPayloadsNeverThrow()
    {
        Assert.False(NetMessageCodec.TryDecode(ReadOnlySpan<byte>.Empty, out _));
        Assert.False(NetMessageCodec.TryDecode(new byte[] { 0 }, out _));
        Assert.False(NetMessageCodec.TryDecode(new byte[] { 255, 1, 2, 3 }, out _));

        var badBool = new byte[] { 2 };
        var boolReader = new PacketReader(badBool);
        Assert.False(boolReader.TryReadBool(out _));

        var overlongVarInt = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 };
        var varReader = new PacketReader(overlongVarInt);
        Assert.False(varReader.TryReadVarUInt32(out _));

        var giantStringWriter = new PacketWriter();
        giantStringWriter.WriteVarUInt32(999_999u);
        var giantReader = new PacketReader(giantStringWriter.WrittenSpan);
        Assert.False(giantReader.TryReadString(out _, maxBytes: 128));

        var rng = new Random(20261225);
        for (var i = 0; i < 512; i++)
        {
            var len = rng.Next(0, 96);
            var noise = new byte[len];
            rng.NextBytes(noise);
            _ = NetMessageCodec.TryDecode(noise, out _);
        }
    }

    private static void AssertMessageEquivalent(INetMessage expected, INetMessage actual)
    {
        switch (expected)
        {
            case HelloMessage e when actual is HelloMessage a:
                Assert.Equal(e, a);
                break;
            case ServerManifestMessage e when actual is ServerManifestMessage a:
                Assert.Equal(e.ServerName, a.ServerName);
                Assert.Equal(e.CurrentPlayers, a.CurrentPlayers);
                Assert.Equal(e.MaxPlayers, a.MaxPlayers);
                Assert.Equal(e.QuestSyncMode, a.QuestSyncMode);
                Assert.Equal(e.VatsMode, a.VatsMode);
                Assert.Equal(e.PvpMode, a.PvpMode);
                Assert.Equal(e.Manifest.ProtocolVersion, a.Manifest.ProtocolVersion);
                Assert.Equal(e.Manifest.RadicleCommit, a.Manifest.RadicleCommit);
                Assert.Equal(e.Manifest.PluginsHash, a.Manifest.PluginsHash);
                Assert.Equal(e.Manifest.Plugins, a.Manifest.Plugins);
                break;
            case JoinRequestMessage e when actual is JoinRequestMessage a:
                Assert.Equal(e.AccountId, a.AccountId);
                Assert.Equal(e.DisplayName, a.DisplayName);
                Assert.Equal(e.AuthTicket, a.AuthTicket);
                Assert.Equal(e.LocalManifest.PluginsHash, a.LocalManifest.PluginsHash);
                break;
            case JoinAcceptedMessage e when actual is JoinAcceptedMessage a:
                Assert.Equal(e.AssignedPlayerId, a.AssignedPlayerId);
                Assert.Equal(e.PlayerEntityId, a.PlayerEntityId);
                Assert.Equal(e.ServerTick, a.ServerTick);
                Assert.Equal(e.TickRateHz, a.TickRateHz);
                Assert.Equal(e.InitialWorldspaceKey, a.InitialWorldspaceKey);
                Assert.Equal(e.InitialInteriorCellKey, a.InitialInteriorCellKey);
                Assert.Equal(e.SpawnPosition, a.SpawnPosition);
                Assert.True(Math.Abs(e.SpawnYawRad - a.SpawnYawRad) < 0.001);
                break;
            case FormKeyTableDeltaMessage e when actual is FormKeyTableDeltaMessage a:
                Assert.Equal(e.Entries, a.Entries);
                break;
            case InitialWorldSnapshotMessage e when actual is InitialWorldSnapshotMessage a:
                Assert.Equal(e.ServerTick, a.ServerTick);
                Assert.Equal(e.GameHour, a.GameHour);
                Assert.Equal(e.WeatherFormKey, a.WeatherFormKey);
                Assert.Equal(e.Entities.Count, a.Entities.Count);
                Assert.Equal(e.Quests, a.Quests);
                break;
            case EnterCellMessage e when actual is EnterCellMessage a:
                Assert.Equal(e.WorldspaceKey, a.WorldspaceKey);
                Assert.Equal(e.InteriorCellKey, a.InteriorCellKey);
                Assert.Equal(e.ExteriorGridX, a.ExteriorGridX);
                Assert.Equal(e.ExteriorGridY, a.ExteriorGridY);
                Assert.Equal(e.Position, a.Position);
                Assert.True(Math.Abs(e.YawRad - a.YawRad) < 0.001);
                break;
            case PlayerInputCmdMessage e when actual is PlayerInputCmdMessage a:
                Assert.Equal(e.Sequence, a.Sequence);
                Assert.Equal(e.ClientTick, a.ClientTick);
                Assert.Equal(e.MoveX, a.MoveX);
                Assert.Equal(e.MoveY, a.MoveY);
                Assert.Equal(e.ButtonsMask, a.ButtonsMask);
                Assert.True(Math.Abs(e.YawRad - a.YawRad) < 0.001);
                Assert.True(Math.Abs(e.PitchRad - a.PitchRad) < 0.001);
                break;
            case WorldSnapshotDeltaMessage e when actual is WorldSnapshotDeltaMessage a:
                Assert.Equal(e.ServerTick, a.ServerTick);
                Assert.Equal(e.LastAckInputSequence, a.LastAckInputSequence);
                Assert.Equal(e.CellOrigin, a.CellOrigin);
                Assert.Single(a.Entities);
                Assert.Equal(e.Entities[0].NetEntityId, a.Entities[0].NetEntityId);
                Assert.True(e.Entities[0].Position.DistanceTo(a.Entities[0].Position) < 0.002);
                Assert.True(Math.Abs(e.Entities[0].HealthNormalized - a.Entities[0].HealthNormalized) < 0.001f);
                break;
            case EntitySpawnMessage e when actual is EntitySpawnMessage a:
                Assert.Equal(e.RefKey, a.RefKey);
                Assert.Equal(e.BaseFormKey, a.BaseFormKey);
                Assert.Equal(e.DisplayName, a.DisplayName);
                Assert.Equal(e.State.NetEntityId, a.State.NetEntityId);
                Assert.Equal(e.State.Position, a.State.Position);
                break;
            case ContainerDeltaMessage e when actual is ContainerDeltaMessage a:
                Assert.Equal(e.ContainerKey, a.ContainerKey);
                Assert.Equal(e.NewRevision, a.NewRevision);
                Assert.Equal(e.ResolvedRequestId, a.ResolvedRequestId);
                Assert.Equal(e.OutcomeCode, a.OutcomeCode);
                Assert.Equal(e.Items, a.Items);
                break;
            case PlayerInventoryDeltaMessage e when actual is PlayerInventoryDeltaMessage a:
                Assert.Equal(e.TargetPlayerId, a.TargetPlayerId);
                Assert.Equal(e.Revision, a.Revision);
                Assert.Equal(e.Items, a.Items);
                break;
            case DialogueStateEventMessage e when actual is DialogueStateEventMessage a:
                Assert.Equal(e.SpeakerRefKey, a.SpeakerRefKey);
                Assert.Equal(e.SubtitleText, a.SubtitleText);
                Assert.Equal(e.IsEnded, a.IsEnded);
                Assert.Equal(e.Options, a.Options);
                break;
            default:
                if (expected is VoiceFrameMessage ve && actual is VoiceFrameMessage va)
                {
                    Assert.Equal(ve.SenderId, va.SenderId);
                    Assert.Equal(ve.Sequence, va.Sequence);
                    Assert.Equal(ve.ChannelMode, va.ChannelMode);
                    Assert.Equal(ve.SampleRateHz, va.SampleRateHz);
                    Assert.Equal(ve.CodecId, va.CodecId);
                    Assert.Equal(ve.AudioPayload, va.AudioPayload);
                    break;
                }
                Assert.Equal(expected, actual);
                break;
        }
    }
}
