using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum TradeSessionState
{
    PendingInvite,
    Open,
    BothReady,
    Completed,
    Cancelled,
}

public sealed record TradeOfferSnapshot(
    PlayerId Owner,
    IReadOnlyDictionary<string, int> Items,
    int Caps,
    bool IsReady,
    bool IsConfirmed);

public sealed record TradeSessionSnapshot(
    uint TradeId,
    PlayerId Initiator,
    PlayerId Target,
    TradeSessionState State,
    TradeOfferSnapshot InitiatorOffer,
    TradeOfferSnapshot TargetOffer,
    string StatusNote);

public sealed record TradeCommitResult(
    bool Succeeded,
    uint TradeId,
    string Reason,
    IReadOnlyDictionary<string, int> InitiatorGained,
    IReadOnlyDictionary<string, int> TargetGained,
    int InitiatorCapsDelta,
    int TargetCapsDelta);

public sealed class PlayerTradeEscrow
{
    public const double MaxTradeDistanceMeters = 6.0;
    public const int MaxDistinctOfferItems = 64;

    private static readonly IReadOnlyDictionary<string, int> EmptyItems =
        new Dictionary<string, int>(0, StringComparer.OrdinalIgnoreCase);

    private sealed class MutableOffer(PlayerId owner)
    {
        public PlayerId Owner { get; } = owner;

        public Dictionary<string, int> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Caps { get; set; }

        public bool IsReady { get; set; }

        public bool IsConfirmed { get; set; }

        public TradeOfferSnapshot ToSnapshot() =>
            new(
                Owner,
                new Dictionary<string, int>(Items, StringComparer.OrdinalIgnoreCase),
                Caps,
                IsReady,
                IsConfirmed);
    }

    private sealed class MutableTrade(
        uint tradeId,
        PlayerId initiator,
        PlayerId target,
        double createdAtSeconds)
    {
        public uint TradeId { get; } = tradeId;

        public PlayerId Initiator { get; } = initiator;

        public PlayerId Target { get; } = target;

        public double CreatedAtSeconds { get; } = createdAtSeconds;

        public TradeSessionState State { get; set; } = TradeSessionState.PendingInvite;

        public MutableOffer InitiatorOffer { get; } = new(initiator);

        public MutableOffer TargetOffer { get; } = new(target);

        public string StatusNote { get; set; } = "Trade invite sent.";

        public bool Contains(PlayerId player) => player == Initiator || player == Target;

        public MutableOffer OfferOf(PlayerId player) =>
            player == Initiator ? InitiatorOffer : TargetOffer;

        public void ResetReadyAndConfirm()
        {
            InitiatorOffer.IsReady = false;
            InitiatorOffer.IsConfirmed = false;
            TargetOffer.IsReady = false;
            TargetOffer.IsConfirmed = false;
            if (State == TradeSessionState.BothReady)
            {
                State = TradeSessionState.Open;
            }
        }

        public TradeSessionSnapshot ToSnapshot() =>
            new(
                TradeId,
                Initiator,
                Target,
                State,
                InitiatorOffer.ToSnapshot(),
                TargetOffer.ToSnapshot(),
                StatusNote);
    }

    private readonly object _sync = new();
    private readonly Dictionary<uint, MutableTrade> _tradesById = new();
    private readonly Dictionary<PlayerId, uint> _activeTradeByPlayer = new();
    private uint _nextTradeId = 1u;

    public event Action<TradeSessionSnapshot>? TradeUpdated;

    public event Action<TradeCommitResult>? TradeCompleted;

    public bool RequestTrade(
        PlayerId initiator,
        PlayerId target,
        double distanceMeters,
        double nowSeconds,
        out uint tradeId,
        out string reason)
    {
        tradeId = 0u;
        if (!initiator.IsValid || !target.IsValid)
        {
            reason = "Both players must be valid.";
            return false;
        }

        if (initiator == target)
        {
            reason = "Cannot trade with yourself.";
            return false;
        }

        if (!double.IsFinite(distanceMeters) || distanceMeters < 0.0 || distanceMeters > MaxTradeDistanceMeters)
        {
            reason = "Target player is too far away to trade.";
            return false;
        }

        TradeSessionSnapshot snapshot;
        lock (_sync)
        {
            if (_activeTradeByPlayer.ContainsKey(initiator))
            {
                reason = "You are already in a trade.";
                return false;
            }

            if (_activeTradeByPlayer.ContainsKey(target))
            {
                reason = "Target player is already in a trade.";
                return false;
            }

            tradeId = AllocateTradeIdLocked();
            var trade = new MutableTrade(tradeId, initiator, target, nowSeconds);
            _tradesById[tradeId] = trade;
            _activeTradeByPlayer[initiator] = tradeId;
            _activeTradeByPlayer[target] = tradeId;
            snapshot = trade.ToSnapshot();
        }

        reason = string.Empty;
        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public bool AcceptInvite(uint tradeId, PlayerId target, double nowSeconds, out string reason)
    {
        _ = nowSeconds;
        TradeSessionSnapshot snapshot;
        lock (_sync)
        {
            if (!_tradesById.TryGetValue(tradeId, out var trade))
            {
                reason = "Trade session not found.";
                return false;
            }

            if (trade.Target != target)
            {
                reason = "Only the invited player can accept.";
                return false;
            }

            if (trade.State != TradeSessionState.PendingInvite)
            {
                reason = "Trade invite is no longer pending.";
                return false;
            }

            trade.State = TradeSessionState.Open;
            trade.StatusNote = "Trade opened.";
            snapshot = trade.ToSnapshot();
        }

        reason = string.Empty;
        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public bool DeclineOrCancel(uint tradeId, PlayerId actor, string reason = "Cancelled")
    {
        TradeSessionSnapshot? snapshot = null;
        lock (_sync)
        {
            if (!_tradesById.TryGetValue(tradeId, out var trade) || !trade.Contains(actor))
            {
                return false;
            }

            trade.State = TradeSessionState.Cancelled;
            trade.StatusNote = string.IsNullOrWhiteSpace(reason) ? "Cancelled" : reason.Trim();
            snapshot = trade.ToSnapshot();
            CloseTradeLocked(trade);
        }

        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public bool SetOfferItem(
        uint tradeId,
        PlayerId actor,
        string itemKey,
        int count,
        int actorAvailableCount,
        out string reason)
    {
        if (string.IsNullOrWhiteSpace(itemKey))
        {
            reason = "Item key is required.";
            return false;
        }

        if (count < 0)
        {
            reason = "Item count cannot be negative.";
            return false;
        }

        if (count > actorAvailableCount)
        {
            reason = "Not enough items available.";
            return false;
        }

        var normalizedKey = itemKey.Trim();
        TradeSessionSnapshot snapshot;
        lock (_sync)
        {
            if (!TryGetEditableTradeLocked(tradeId, actor, out var trade, out reason))
            {
                return false;
            }

            var offer = trade!.OfferOf(actor);
            if (count == 0)
            {
                offer.Items.Remove(normalizedKey);
            }
            else
            {
                if (!offer.Items.ContainsKey(normalizedKey) && offer.Items.Count >= MaxDistinctOfferItems)
                {
                    reason = "Maximum offer item limit reached.";
                    return false;
                }

                offer.Items[normalizedKey] = count;
            }

            trade.ResetReadyAndConfirm();
            trade.StatusNote = "Offer updated; ready state reset.";
            snapshot = trade.ToSnapshot();
        }

        reason = string.Empty;
        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public bool SetOfferCaps(
        uint tradeId,
        PlayerId actor,
        int caps,
        int actorAvailableCaps,
        out string reason)
    {
        if (caps < 0)
        {
            reason = "Caps cannot be negative.";
            return false;
        }

        if (caps > actorAvailableCaps)
        {
            reason = "Not enough Caps available.";
            return false;
        }

        TradeSessionSnapshot snapshot;
        lock (_sync)
        {
            if (!TryGetEditableTradeLocked(tradeId, actor, out var trade, out reason))
            {
                return false;
            }

            var offer = trade!.OfferOf(actor);
            offer.Caps = caps;
            trade.ResetReadyAndConfirm();
            trade.StatusNote = "Caps updated; ready state reset.";
            snapshot = trade.ToSnapshot();
        }

        reason = string.Empty;
        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public bool SetReady(uint tradeId, PlayerId actor, bool ready, out string reason)
    {
        TradeSessionSnapshot snapshot;
        lock (_sync)
        {
            if (!TryGetEditableTradeLocked(tradeId, actor, out var trade, out reason))
            {
                return false;
            }

            var offer = trade!.OfferOf(actor);
            offer.IsReady = ready;
            if (!ready)
            {
                trade.InitiatorOffer.IsConfirmed = false;
                trade.TargetOffer.IsConfirmed = false;
                trade.State = TradeSessionState.Open;
                trade.StatusNote = "Player un-readied.";
            }
            else if (trade.InitiatorOffer.IsReady && trade.TargetOffer.IsReady)
            {
                trade.State = TradeSessionState.BothReady;
                trade.StatusNote = "Both players ready. Confirm to swap.";
            }
            else
            {
                trade.State = TradeSessionState.Open;
                trade.StatusNote = "Waiting for partner to ready up.";
            }

            snapshot = trade.ToSnapshot();
        }

        reason = string.Empty;
        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public bool ConfirmAndTryCommit(
        uint tradeId,
        PlayerId actor,
        Func<PlayerId, string, int> getItemCount,
        Func<PlayerId, int> getCaps,
        Func<PlayerId, PlayerId, string, int, bool> transferItem,
        Func<PlayerId, PlayerId, int, bool> transferCaps,
        out TradeCommitResult result)
    {
        ArgumentNullException.ThrowIfNull(getItemCount);
        ArgumentNullException.ThrowIfNull(getCaps);
        ArgumentNullException.ThrowIfNull(transferItem);
        ArgumentNullException.ThrowIfNull(transferCaps);

        TradeSessionSnapshot? updateSnapshot = null;
        TradeCommitResult? commitResult = null;
        var waitingForPartner = false;
        var completed = false;

        lock (_sync)
        {
            if (!_tradesById.TryGetValue(tradeId, out var trade) || !trade.Contains(actor))
            {
                result = FailedResult(tradeId, "Trade session not found.");
                return false;
            }

            if (trade.State != TradeSessionState.BothReady)
            {
                result = FailedResult(tradeId, "Both players must be ready before confirming.");
                return false;
            }

            trade.OfferOf(actor).IsConfirmed = true;
            if (!trade.InitiatorOffer.IsConfirmed || !trade.TargetOffer.IsConfirmed)
            {
                trade.StatusNote = "Waiting for partner confirmation.";
                updateSnapshot = trade.ToSnapshot();
                commitResult = FailedResult(tradeId, "Waiting for partner confirmation.");
                waitingForPartner = true;
            }
            else if (!ValidateAllBalances(trade, getItemCount, getCaps, out var shortageReason))
            {
                trade.State = TradeSessionState.Cancelled;
                trade.StatusNote = shortageReason;
                updateSnapshot = trade.ToSnapshot();
                commitResult = FailedResult(tradeId, shortageReason);
                CloseTradeLocked(trade);
            }
            else
            {
                var appliedItems = new List<(PlayerId From, PlayerId To, string Key, int Count)>();
                var appliedCaps = new List<(PlayerId From, PlayerId To, int Amount)>();

                var ok = ExecuteTransfers(trade, transferItem, transferCaps, appliedItems, appliedCaps);
                if (!ok)
                {
                    RollbackTransfers(appliedItems, appliedCaps, transferItem, transferCaps);
                    trade.State = TradeSessionState.Cancelled;
                    trade.StatusNote = "Transfer failed; trade rolled back.";
                    updateSnapshot = trade.ToSnapshot();
                    commitResult = FailedResult(tradeId, "Transfer failed; trade rolled back.");
                    CloseTradeLocked(trade);
                }
                else
                {
                    var initiatorGained = new Dictionary<string, int>(trade.TargetOffer.Items, StringComparer.OrdinalIgnoreCase);
                    var targetGained = new Dictionary<string, int>(trade.InitiatorOffer.Items, StringComparer.OrdinalIgnoreCase);
                    var initiatorCapsDelta = trade.TargetOffer.Caps - trade.InitiatorOffer.Caps;
                    var targetCapsDelta = trade.InitiatorOffer.Caps - trade.TargetOffer.Caps;

                    trade.State = TradeSessionState.Completed;
                    trade.StatusNote = "Trade completed.";
                    updateSnapshot = trade.ToSnapshot();
                    commitResult = new TradeCommitResult(
                        true,
                        tradeId,
                        string.Empty,
                        initiatorGained,
                        targetGained,
                        initiatorCapsDelta,
                        targetCapsDelta);
                    completed = true;
                    CloseTradeLocked(trade);
                }
            }
        }

        if (updateSnapshot is not null)
        {
            TradeUpdated?.Invoke(updateSnapshot);
        }

        result = commitResult!;
        if (completed)
        {
            TradeCompleted?.Invoke(result);
        }

        return completed || waitingForPartner;
    }

    public bool HandlePlayerDisconnected(PlayerId player)
    {
        TradeSessionSnapshot? snapshot = null;
        lock (_sync)
        {
            if (!_activeTradeByPlayer.TryGetValue(player, out var tradeId)
                || !_tradesById.TryGetValue(tradeId, out var trade))
            {
                return false;
            }

            trade.State = TradeSessionState.Cancelled;
            trade.StatusNote = "Partner disconnected.";
            snapshot = trade.ToSnapshot();
            CloseTradeLocked(trade);
        }

        TradeUpdated?.Invoke(snapshot);
        return true;
    }

    public int TickTimeouts(double nowSeconds, double inviteTimeoutSeconds = 30.0)
    {
        var timeout = double.IsFinite(inviteTimeoutSeconds) && inviteTimeoutSeconds > 0.0
            ? inviteTimeoutSeconds
            : 30.0;

        List<TradeSessionSnapshot>? expiredSnapshots = null;
        lock (_sync)
        {
            if (_tradesById.Count == 0)
            {
                return 0;
            }

            List<MutableTrade>? expired = null;
            foreach (var trade in _tradesById.Values)
            {
                if (trade.State == TradeSessionState.PendingInvite
                    && (nowSeconds - trade.CreatedAtSeconds) >= timeout)
                {
                    expired ??= new List<MutableTrade>();
                    expired.Add(trade);
                }
            }

            if (expired is null)
            {
                return 0;
            }

            expiredSnapshots = new List<TradeSessionSnapshot>(expired.Count);
            for (var i = 0; i < expired.Count; i++)
            {
                var trade = expired[i];
                trade.State = TradeSessionState.Cancelled;
                trade.StatusNote = "Trade invite expired.";
                expiredSnapshots.Add(trade.ToSnapshot());
                CloseTradeLocked(trade);
            }
        }

        for (var i = 0; i < expiredSnapshots.Count; i++)
        {
            TradeUpdated?.Invoke(expiredSnapshots[i]);
        }

        return expiredSnapshots.Count;
    }

    public bool TryGetSnapshotForPlayer(PlayerId player, out TradeSessionSnapshot? snapshot)
    {
        lock (_sync)
        {
            if (_activeTradeByPlayer.TryGetValue(player, out var tradeId)
                && _tradesById.TryGetValue(tradeId, out var trade))
            {
                snapshot = trade.ToSnapshot();
                return true;
            }
        }

        snapshot = null;
        return false;
    }

    private uint AllocateTradeIdLocked()
    {
        while (true)
        {
            var id = _nextTradeId++;
            if (id != 0u && !_tradesById.ContainsKey(id))
            {
                return id;
            }
        }
    }

    private bool TryGetEditableTradeLocked(uint tradeId, PlayerId actor, out MutableTrade? trade, out string reason)
    {
        if (!_tradesById.TryGetValue(tradeId, out trade) || !trade.Contains(actor))
        {
            reason = "Trade session not found.";
            return false;
        }

        if (trade.State is not (TradeSessionState.Open or TradeSessionState.BothReady))
        {
            reason = "Trade is not open for edits.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private void CloseTradeLocked(MutableTrade trade)
    {
        _tradesById.Remove(trade.TradeId);
        _activeTradeByPlayer.Remove(trade.Initiator);
        _activeTradeByPlayer.Remove(trade.Target);
    }

    private static bool ValidateAllBalances(
        MutableTrade trade,
        Func<PlayerId, string, int> getItemCount,
        Func<PlayerId, int> getCaps,
        out string reason)
    {
        if (trade.InitiatorOffer.Caps > getCaps(trade.Initiator))
        {
            reason = "Initiator no longer has enough Caps.";
            return false;
        }

        if (trade.TargetOffer.Caps > getCaps(trade.Target))
        {
            reason = "Target no longer has enough Caps.";
            return false;
        }

        foreach (var (itemKey, count) in trade.InitiatorOffer.Items)
        {
            if (count > getItemCount(trade.Initiator, itemKey))
            {
                reason = string.Concat("Initiator missing item: ", itemKey);
                return false;
            }
        }

        foreach (var (itemKey, count) in trade.TargetOffer.Items)
        {
            if (count > getItemCount(trade.Target, itemKey))
            {
                reason = string.Concat("Target missing item: ", itemKey);
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    private static bool ExecuteTransfers(
        MutableTrade trade,
        Func<PlayerId, PlayerId, string, int, bool> transferItem,
        Func<PlayerId, PlayerId, int, bool> transferCaps,
        List<(PlayerId From, PlayerId To, string Key, int Count)> appliedItems,
        List<(PlayerId From, PlayerId To, int Amount)> appliedCaps)
    {
        foreach (var (itemKey, count) in trade.InitiatorOffer.Items)
        {
            if (count <= 0)
            {
                continue;
            }

            if (!transferItem(trade.Initiator, trade.Target, itemKey, count))
            {
                return false;
            }

            appliedItems.Add((trade.Initiator, trade.Target, itemKey, count));
        }

        foreach (var (itemKey, count) in trade.TargetOffer.Items)
        {
            if (count <= 0)
            {
                continue;
            }

            if (!transferItem(trade.Target, trade.Initiator, itemKey, count))
            {
                return false;
            }

            appliedItems.Add((trade.Target, trade.Initiator, itemKey, count));
        }

        if (trade.InitiatorOffer.Caps > 0)
        {
            if (!transferCaps(trade.Initiator, trade.Target, trade.InitiatorOffer.Caps))
            {
                return false;
            }

            appliedCaps.Add((trade.Initiator, trade.Target, trade.InitiatorOffer.Caps));
        }

        if (trade.TargetOffer.Caps > 0)
        {
            if (!transferCaps(trade.Target, trade.Initiator, trade.TargetOffer.Caps))
            {
                return false;
            }

            appliedCaps.Add((trade.Target, trade.Initiator, trade.TargetOffer.Caps));
        }

        return true;
    }

    private static void RollbackTransfers(
        List<(PlayerId From, PlayerId To, string Key, int Count)> appliedItems,
        List<(PlayerId From, PlayerId To, int Amount)> appliedCaps,
        Func<PlayerId, PlayerId, string, int, bool> transferItem,
        Func<PlayerId, PlayerId, int, bool> transferCaps)
    {
        for (var i = appliedCaps.Count - 1; i >= 0; i--)
        {
            var entry = appliedCaps[i];
            transferCaps(entry.To, entry.From, entry.Amount);
        }

        for (var i = appliedItems.Count - 1; i >= 0; i--)
        {
            var entry = appliedItems[i];
            transferItem(entry.To, entry.From, entry.Key, entry.Count);
        }
    }

    private static TradeCommitResult FailedResult(uint tradeId, string reason) =>
        new(false, tradeId, reason, EmptyItems, EmptyItems, 0, 0);
}
