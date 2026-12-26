using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Interest;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Session;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class TradingChatAndSplitCellTests
{
    private static readonly PlayerId Alice = new(101u);
    private static readonly PlayerId Bob = new(102u);
    private static readonly PlayerId Carol = new(103u);

    [Fact]
    public void PlayerTradeEscrowProximityRejectsOverSixMeters()
    {
        var escrow = new PlayerTradeEscrow();
        Assert.False(escrow.RequestTrade(Alice, Bob, distanceMeters: 6.1, nowSeconds: 1.0, out var rejectedId, out var rejectReason));
        Assert.Equal(0u, rejectedId);
        Assert.NotEmpty(rejectReason);
        Assert.False(escrow.TryGetSnapshotForPlayer(Alice, out _));

        Assert.False(escrow.RequestTrade(Alice, Alice, distanceMeters: 1.0, nowSeconds: 1.0, out _, out _));
        Assert.True(escrow.RequestTrade(Alice, Bob, distanceMeters: 6.0, nowSeconds: 1.0, out var tradeId, out _));
        Assert.True(tradeId > 0u);
        Assert.True(escrow.TryGetSnapshotForPlayer(Alice, out var snap));
        Assert.Equal(TradeSessionState.PendingInvite, snap!.State);
    }

    [Fact]
    public void PlayerTradeEscrowAntiScamResetAndAtomicSwapSucceeds()
    {
        var escrow = new PlayerTradeEscrow();
        var inventories = new Dictionary<PlayerId, Dictionary<string, int>>
        {
            [Alice] = new(StringComparer.OrdinalIgnoreCase) { ["stimpak"] = 5, ["10mm_ammo"] = 20 },
            [Bob] = new(StringComparer.OrdinalIgnoreCase) { ["fusion_core"] = 2 },
        };
        var caps = new Dictionary<PlayerId, int>
        {
            [Alice] = 300,
            [Bob] = 50,
        };

        Assert.True(escrow.RequestTrade(Alice, Bob, distanceMeters: 2.5, nowSeconds: 10.0, out var tradeId, out _));
        Assert.True(escrow.AcceptInvite(tradeId, Bob, nowSeconds: 11.0, out _));

        Assert.True(escrow.SetOfferItem(tradeId, Alice, "stimpak", 2, inventories[Alice]["stimpak"], out _));
        Assert.True(escrow.SetOfferCaps(tradeId, Alice, 100, caps[Alice], out _));
        Assert.True(escrow.SetOfferItem(tradeId, Bob, "fusion_core", 1, inventories[Bob]["fusion_core"], out _));

        Assert.True(escrow.SetReady(tradeId, Alice, true, out _));
        Assert.True(escrow.SetReady(tradeId, Bob, true, out _));
        Assert.True(escrow.TryGetSnapshotForPlayer(Alice, out var bothReady));
        Assert.Equal(TradeSessionState.BothReady, bothReady!.State);
        Assert.True(bothReady.InitiatorOffer.IsReady);
        Assert.True(bothReady.TargetOffer.IsReady);

        Assert.True(escrow.SetOfferCaps(tradeId, Alice, 10, caps[Alice], out _));
        Assert.True(escrow.TryGetSnapshotForPlayer(Bob, out var resetSnap));
        Assert.Equal(TradeSessionState.Open, resetSnap!.State);
        Assert.False(resetSnap.InitiatorOffer.IsReady);
        Assert.False(resetSnap.TargetOffer.IsReady);
        Assert.False(resetSnap.InitiatorOffer.IsConfirmed);
        Assert.False(resetSnap.TargetOffer.IsConfirmed);

        Assert.True(escrow.SetReady(tradeId, Alice, true, out _));
        Assert.True(escrow.SetReady(tradeId, Bob, true, out _));

        int GetItem(PlayerId p, string k) => inventories[p].TryGetValue(k, out var c) ? c : 0;
        int GetCaps(PlayerId p) => caps[p];
        bool TransferItem(PlayerId from, PlayerId to, string k, int c)
        {
            if (GetItem(from, k) < c) return false;
            inventories[from][k] = GetItem(from, k) - c;
            inventories[to][k] = GetItem(to, k) + c;
            return true;
        }
        bool TransferCaps(PlayerId from, PlayerId to, int c)
        {
            if (caps[from] < c) return false;
            caps[from] -= c;
            caps[to] += c;
            return true;
        }

        Assert.True(escrow.ConfirmAndTryCommit(tradeId, Alice, GetItem, GetCaps, TransferItem, TransferCaps, out var first));
        Assert.False(first.Succeeded);
        Assert.Equal(5, GetItem(Alice, "stimpak"));
        Assert.Equal(2, GetItem(Bob, "fusion_core"));

        Assert.True(escrow.ConfirmAndTryCommit(tradeId, Bob, GetItem, GetCaps, TransferItem, TransferCaps, out var finalResult));
        Assert.True(finalResult.Succeeded);
        Assert.Equal(3, GetItem(Alice, "stimpak"));
        Assert.Equal(2, GetItem(Bob, "stimpak"));
        Assert.Equal(1, GetItem(Alice, "fusion_core"));
        Assert.Equal(1, GetItem(Bob, "fusion_core"));
        Assert.Equal(290, GetCaps(Alice));
        Assert.Equal(60, GetCaps(Bob));
        Assert.Equal(-10, finalResult.InitiatorCapsDelta);
        Assert.Equal(10, finalResult.TargetCapsDelta);
    }

    [Fact]
    public void PlayerTradeEscrowShortageRollbackLeavesZeroPartialTransfer()
    {
        var escrow = new PlayerTradeEscrow();
        var inventories = new Dictionary<PlayerId, Dictionary<string, int>>
        {
            [Alice] = new(StringComparer.OrdinalIgnoreCase) { ["stimpak"] = 4 },
            [Bob] = new(StringComparer.OrdinalIgnoreCase) { ["fusion_core"] = 1 },
        };
        var caps = new Dictionary<PlayerId, int> { [Alice] = 100, [Bob] = 100 };

        Assert.True(escrow.RequestTrade(Alice, Bob, 2.0, 1.0, out var tradeId, out _));
        Assert.True(escrow.AcceptInvite(tradeId, Bob, 2.0, out _));
        Assert.True(escrow.SetOfferItem(tradeId, Alice, "stimpak", 2, 4, out _));
        Assert.True(escrow.SetOfferItem(tradeId, Bob, "fusion_core", 1, 1, out _));
        Assert.True(escrow.SetReady(tradeId, Alice, true, out _));
        Assert.True(escrow.SetReady(tradeId, Bob, true, out _));

        inventories[Bob]["fusion_core"] = 0;

        int GetItem(PlayerId p, string k) => inventories[p].TryGetValue(k, out var c) ? c : 0;
        int GetCaps(PlayerId p) => caps[p];
        bool TransferItem(PlayerId from, PlayerId to, string k, int c)
        {
            if (GetItem(from, k) < c) return false;
            inventories[from][k] = GetItem(from, k) - c;
            inventories[to][k] = GetItem(to, k) + c;
            return true;
        }
        bool TransferCaps(PlayerId from, PlayerId to, int c)
        {
            if (caps[from] < c) return false;
            caps[from] -= c;
            caps[to] += c;
            return true;
        }

        Assert.True(escrow.ConfirmAndTryCommit(tradeId, Alice, GetItem, GetCaps, TransferItem, TransferCaps, out _));
        Assert.False(escrow.ConfirmAndTryCommit(tradeId, Bob, GetItem, GetCaps, TransferItem, TransferCaps, out var failed));
        Assert.False(failed.Succeeded);
        Assert.Equal(4, GetItem(Alice, "stimpak"));
        Assert.Equal(0, GetItem(Bob, "stimpak"));
        Assert.Equal(0, GetItem(Alice, "fusion_core"));
        Assert.Equal(0, GetItem(Bob, "fusion_core"));
    }

    [Fact]
    public void PlayerTradeEscrowDisconnectAndInviteTimeoutCancelCleanly()
    {
        var escrow = new PlayerTradeEscrow();
        Assert.True(escrow.RequestTrade(Alice, Bob, 2.0, 10.0, out var timedOutId, out _));
        escrow.TickTimeouts(45.0, inviteTimeoutSeconds: 30.0);
        Assert.False(escrow.TryGetSnapshotForPlayer(Alice, out _));
        Assert.False(escrow.AcceptInvite(timedOutId, Bob, 46.0, out _));

        Assert.True(escrow.RequestTrade(Alice, Carol, 1.5, 50.0, out var dcId, out _));
        Assert.True(escrow.AcceptInvite(dcId, Carol, 51.0, out _));
        escrow.HandlePlayerDisconnected(Carol);
        Assert.False(escrow.TryGetSnapshotForPlayer(Alice, out _));
        Assert.False(escrow.TryGetSnapshotForPlayer(Carol, out _));
    }

    [Fact]
    public void MultiplayerChatServiceSlashCommandsProximityWhisperRateLimitAndHistory()
    {
        var chat = new MultiplayerChatService();
        var players = new List<(PlayerId Id, string Name, string? CellKey, EngineVector3 Position)>
        {
            (Alice, "Alice", "Commonwealth", new EngineVector3(0, 0, 0)),
            (Bob, "Bob", "Commonwealth", new EngineVector3(20, 0, 0)),
            (Carol, "Carol", "Vault111", new EngineVector3(1, 0, 0)),
        };

        var tradeCmd = MultiplayerChatService.ParseInput("/trade Bob");
        Assert.Equal(ChatSlashCommandKind.Trade, tradeCmd.Command);
        Assert.Equal("Bob", tradeCmd.TargetName);

        var helpCmd = MultiplayerChatService.ParseInput("/help");
        Assert.Equal(ChatSlashCommandKind.Help, helpCmd.Command);

        Assert.True(chat.ProcessPlayerMessage(Alice, "Alice", "/g hello\u0007\u0000world", ChatChannelKind.Party, 1.0, players, out var globalMsg, out var globalParsed, out _));
        Assert.Equal(ChatChannelKind.Global, globalParsed.Channel);
        Assert.Equal("helloworld", globalMsg!.Body);
        Assert.Equal(3, globalMsg.Recipients.Count);

        Assert.True(chat.ProcessPlayerMessage(Alice, "Alice", "/p party check", ChatChannelKind.Global, 1.1, players, out var partyMsg, out _, out _));
        Assert.Equal(ChatChannelKind.Party, partyMsg!.Channel);
        Assert.Equal(3, partyMsg.Recipients.Count);

        Assert.True(chat.ProcessPlayerMessage(Alice, "Alice", "/l nearby", ChatChannelKind.Global, 1.2, players, out var proxMsg, out _, out _));
        Assert.Contains(Alice, proxMsg!.Recipients);
        Assert.Contains(Bob, proxMsg.Recipients);
        Assert.DoesNotContain(Carol, proxMsg.Recipients);

        var farPlayers = new List<(PlayerId Id, string Name, string? CellKey, EngineVector3 Position)>
        {
            (Alice, "Alice", "Commonwealth", new EngineVector3(0, 0, 0)),
            (Bob, "Bob", "Commonwealth", new EngineVector3(40, 0, 0)),
        };
        Assert.True(chat.ProcessPlayerMessage(Alice, "Alice", "/local too far", ChatChannelKind.Global, 1.3, farPlayers, out var farMsg, out _, out _));
        Assert.Single(farMsg!.Recipients);
        Assert.Contains(Alice, farMsg.Recipients);

        Assert.True(chat.ProcessPlayerMessage(Alice, "Alice", "/w Carol secret note", ChatChannelKind.Global, 1.4, players, out var whisperMsg, out _, out _));
        Assert.Equal(ChatChannelKind.Whisper, whisperMsg!.Channel);
        Assert.Equal(2, whisperMsg.Recipients.Count);
        Assert.Contains(Alice, whisperMsg.Recipients);
        Assert.Contains(Carol, whisperMsg.Recipients);
        Assert.DoesNotContain(Bob, whisperMsg.Recipients);

        Assert.False(chat.ProcessPlayerMessage(Alice, "Alice", "msg 6 blocked", ChatChannelKind.Global, 1.5, players, out _, out _, out var rateErr));
        Assert.NotNull(rateErr);

        for (int i = 0; i < 120; i++)
        {
            var sys = chat.CreateSystemMessage($"sys-{i}", 100.0 + i, new[] { Alice });
            Assert.NotNull(sys);
        }
        var history = chat.GetRecentHistory(200);
        Assert.Equal(MultiplayerChatService.MaxHistory, history.Count);
    }

    [Fact]
    public void MultiCellSimulationPolicyTetherTiersInteriorCapAndBubbles()
    {
        var untethered = new MultiCellSimulationPolicy(new MultiCellPolicyConfig(SplitCellMode.Untethered));
        var untetheredEval = untethered.EvaluateTether(EngineVector3.Zero, null, new EngineVector3(5000, 0, 0), "Vault111");
        Assert.False(untetheredEval.OutOfRange);
        Assert.False(untetheredEval.RequiresTeleportToHost);

        var soft = new MultiCellSimulationPolicy(new MultiCellPolicyConfig(SplitCellMode.SoftTetherWarn, TetherRadiusMeters: 100.0));
        var softEval = soft.EvaluateTether(EngineVector3.Zero, null, new EngineVector3(150, 0, 0), null);
        Assert.True(softEval.OutOfRange);
        Assert.False(softEval.RequiresTeleportToHost);

        var hard = new MultiCellSimulationPolicy(new MultiCellPolicyConfig(SplitCellMode.HardTether, TetherRadiusMeters: 100.0));
        var hardEval = hard.EvaluateTether(EngineVector3.Zero, null, new EngineVector3(150, 0, 0), null);
        Assert.True(hardEval.OutOfRange);
        Assert.True(hardEval.RequiresTeleportToHost);

        var grids = new[] { (0, 0), (10, 10) };
        Assert.Equal(FarCellSimulationTier.ActiveFull, untethered.ClassifyExteriorCell(1, 0, 1, grids, false));
        Assert.Equal(FarCellSimulationTier.BackgroundLowRate, untethered.ClassifyExteriorCell(4, 0, 1, grids, true));
        Assert.Equal(FarCellSimulationTier.DormantSaved, untethered.ClassifyExteriorCell(50, 50, 1, grids, false));

        Assert.Equal(FarCellSimulationTier.ActiveFull, untethered.ClassifyInteriorCell("Vault111", 1, 0.0));
        Assert.Equal(FarCellSimulationTier.BackgroundLowRate, untethered.ClassifyInteriorCell("Vault111", 0, 5.0));
        Assert.Equal(FarCellSimulationTier.DormantSaved, untethered.ClassifyInteriorCell("Vault111", 0, 31.0));

        Assert.True(untethered.CanLoadAdditionalInterior(7));
        Assert.False(untethered.CanLoadAdditionalInterior(8));

        var focus = new List<EngineVector3>();
        for (int i = 0; i < 12; i++)
        {
            focus.Add(new EngineVector3(i * 100.0, 0, 0));
        }
        var capped = untethered.SelectPrioritizedExteriorBubbles(focus);
        Assert.Equal(8, capped.Count);
        Assert.Equal(focus[0], capped[0]);
    }

    [Fact]
    public void PartyStatusTrackerAndCodecRoundTripAcrossSplitCellsAndTruncations()
    {
        var tracker = new PartyStatusTracker();
        var statuses = new[]
        {
            new PartyMemberStatus(Alice, "HostNate", AccountPlatform.Steam, 1.0f, false, "Commonwealth", "Sanctuary Hills", new EngineVector3(10, 2, 3), 0.0),
            new PartyMemberStatus(Bob, "FriendBob", AccountPlatform.Gog, 0.45f, false, "Commonwealth", "Diamond City", new EngineVector3(1400, 5, -900), 1658.2),
            new PartyMemberStatus(Carol, "VaultCarol", AccountPlatform.Steam, 0.0f, true, "Vault111", "Vault 111", new EngineVector3(-3, -12, 8), 42.5),
        };

        foreach (var status in statuses)
        {
            tracker.UpdateMember(status);
        }
        Assert.Equal(3, tracker.MemberCount);
        Assert.True(tracker.TryGetMember(Carol, out var carol));
        Assert.True(carol!.IsDowned);

        var bytes = PartyStatusCodec.Encode(tracker.GetAllMembers());
        Assert.True(PartyStatusCodec.TryDecode(bytes, out var decoded));
        Assert.Equal(3, decoded.Count);
        Assert.Equal("Sanctuary Hills", decoded[0].CellDisplayName);
        Assert.Equal("Diamond City", decoded[1].CellDisplayName);
        Assert.Equal(AccountPlatform.Gog, decoded[1].Platform);
        Assert.Equal("Vault 111", decoded[2].CellDisplayName);
        Assert.True(decoded[2].IsDowned);

        for (int len = 0; len < bytes.Length; len++)
        {
            Assert.False(PartyStatusCodec.TryDecode(bytes.AsSpan(0, len), out _));
        }

        tracker.RemoveMember(Bob);
        Assert.Equal(2, tracker.MemberCount);
        tracker.Clear();
        Assert.Equal(0, tracker.MemberCount);
    }

    [Fact]
    public void VoiceAudioCodecImaAdpcmCompressesAndRoundTripsAndVadGatesSilence()
    {
        var pcm = new short[VoiceAudioCodec.DefaultFrameSamples];
        for (int i = 0; i < pcm.Length; i++)
        {
            double angle = 2.0 * Math.PI * 440.0 * i / VoiceAudioCodec.DefaultSampleRateHz;
            pcm[i] = (short)(Math.Sin(angle) * 12000.0);
        }

        byte[] encoded = VoiceAudioCodec.EncodeImaAdpcm(pcm);
        Assert.InRange(encoded.Length, 160, 168);

        short[] decoded = VoiceAudioCodec.DecodeImaAdpcm(encoded, pcm.Length);
        Assert.Equal(pcm.Length, decoded.Length);

        double sumSqError = 0.0;
        double sumSqRef = 0.0;
        double dot = 0.0;
        double sumSqDec = 0.0;
        for (int i = 0; i < pcm.Length; i++)
        {
            double refVal = pcm[i];
            double decVal = decoded[i];
            double err = refVal - decVal;
            sumSqError += err * err;
            sumSqRef += refVal * refVal;
            sumSqDec += decVal * decVal;
            dot += refVal * decVal;
        }

        double correlation = dot / Math.Sqrt(sumSqRef * sumSqDec);
        double relRmsError = Math.Sqrt(sumSqError / sumSqRef);
        Assert.True(correlation > 0.90, $"Expected high waveform correlation, got {correlation}");
        Assert.True(relRmsError < 0.45, $"Expected low relative RMS error, got {relRmsError}");

        var gate = new VoiceActivityGate();
        var silence = new short[VoiceAudioCodec.DefaultFrameSamples];
        Assert.False(gate.ShouldTransmit(silence));
        Assert.True(gate.ShouldTransmit(pcm));
    }

    [Fact]
    public void VoiceJitterBufferReordersOutOfOrderFramesAndSkipsDropped()
    {
        var buffer = new VoiceJitterBuffer();
        var frame1 = new short[] { 101, 102 };
        var frame2 = new short[] { 201, 202 };
        var frame3 = new short[] { 301, 302 };

        buffer.Push(2u, frame2);
        buffer.Push(1u, frame1);
        buffer.Push(3u, frame3);

        Assert.True(buffer.TryPopNext(out var pop1));
        Assert.Equal(frame1[0], pop1[0]);
        Assert.True(buffer.TryPopNext(out var pop2));
        Assert.Equal(frame2[0], pop2[0]);
        Assert.True(buffer.TryPopNext(out var pop3));
        Assert.Equal(frame3[0], pop3[0]);
        Assert.False(buffer.TryPopNext(out _));
    }

    [Fact]
    public void VoiceFrameMessageRoundTripsThroughNetMessageCodec()
    {
        var payload = new byte[] { 0x10, 0x20, 0x30, 0x40, 0x55, 0xAA };
        var message = new VoiceFrameMessage(
            Alice,
            Sequence: 42u,
            ChannelMode: (byte)VoiceChannelMode.Proximity,
            SampleRateHz: VoiceAudioCodec.DefaultSampleRateHz,
            CodecId: VoiceAudioCodec.CodecIdImaAdpcm,
            AudioPayload: payload);

        Assert.Equal(DeliveryChannel.Snapshots, NetMessageCodec.DefaultChannelFor(NetMessageKind.VoiceFrame));
        byte[] encoded = NetMessageCodec.Encode(message);
        Assert.True(NetMessageCodec.TryDecode(encoded, out var decoded));
        var voice = Assert.IsType<VoiceFrameMessage>(decoded);
        Assert.Equal(Alice, voice.SenderId);
        Assert.Equal(42u, voice.Sequence);
        Assert.Equal((byte)VoiceChannelMode.Proximity, voice.ChannelMode);
        Assert.Equal(VoiceAudioCodec.DefaultSampleRateHz, voice.SampleRateHz);
        Assert.Equal(VoiceAudioCodec.CodecIdImaAdpcm, voice.CodecId);
        Assert.Equal(payload, voice.AudioPayload);
    }

    [Fact]
    public void VoiceChatRouterEnforcesProximityCellRangePartyModeMuteAndFloodLimit()
    {
        var router = new VoiceChatRouter();
        var nearSameCell = new PlayerId(2u);
        var farSameCell = new PlayerId(3u);
        var nearDiffInterior = new PlayerId(4u);
        var activePlayers = new List<(PlayerId Id, string WorldspaceKey, string? InteriorCellKey, EngineVector3 Position)>
        {
            (Alice, "Commonwealth", null, EngineVector3.Zero),
            (nearSameCell, "Commonwealth", null, new EngineVector3(15.0, 0.0, 0.0)),
            (farSameCell, "Commonwealth", null, new EngineVector3(50.0, 0.0, 0.0)),
            (nearDiffInterior, "Commonwealth", "Vault111", new EngineVector3(5.0, 0.0, 0.0)),
        };

        var proxFrame = new VoiceFrameMessage(
            Alice,
            1u,
            (byte)VoiceChannelMode.Proximity,
            VoiceAudioCodec.DefaultSampleRateHz,
            VoiceAudioCodec.CodecIdImaAdpcm,
            new byte[] { 1, 2, 3, 4 });

        var recipients = new List<PlayerId>();
        Assert.True(router.RouteVoiceFrame(Alice, proxFrame, 10.0, activePlayers, recipients));
        Assert.Single(recipients);
        Assert.Contains(nearSameCell, recipients);
        Assert.True(router.IsSpeaking(Alice, 10.2));
        Assert.False(router.IsSpeaking(Alice, 10.5));

        var partyFrame = proxFrame with { Sequence = 2u, ChannelMode = (byte)VoiceChannelMode.Party };
        recipients.Clear();
        Assert.True(router.RouteVoiceFrame(Alice, partyFrame, 11.0, activePlayers, recipients));
        Assert.Equal(3, recipients.Count);
        Assert.Contains(nearSameCell, recipients);
        Assert.Contains(farSameCell, recipients);
        Assert.Contains(nearDiffInterior, recipients);

        router.SetPeerMuted(nearSameCell, Alice, true);
        recipients.Clear();
        Assert.True(router.RouteVoiceFrame(Alice, partyFrame with { Sequence = 3u }, 11.1, activePlayers, recipients));
        Assert.DoesNotContain(nearSameCell, recipients);
        Assert.Equal(2, recipients.Count);

        router.SetServerMuted(Alice, true);
        recipients.Clear();
        Assert.False(router.RouteVoiceFrame(Alice, partyFrame with { Sequence = 4u }, 11.2, activePlayers, recipients));
        Assert.Empty(recipients);
        router.SetServerMuted(Alice, false);

        int accepted = 0;
        for (int i = 0; i < 80; i++)
        {
            recipients.Clear();
            if (router.RouteVoiceFrame(Alice, partyFrame with { Sequence = (uint)(100 + i) }, 20.0, activePlayers, recipients))
            {
                accepted++;
            }
        }
        Assert.True(accepted <= VoiceChatRouter.MaxFramesPerSecond, $"Expected flood cap <= {VoiceChatRouter.MaxFramesPerSecond}, got {accepted}");
    }
}
