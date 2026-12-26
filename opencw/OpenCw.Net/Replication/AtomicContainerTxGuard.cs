using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Replication;

public enum ContainerTxOutcome : byte
{
    Succeeded = 0,
    RevisionConflict = 1,
    InsufficientQuantity = 2,
    InvalidRequest = 3,
    BackingTransferFailed = 4,
}

public readonly record struct ContainerTxRequest(
    uint RequestId,
    PeerId Peer,
    PlayerId Player,
    string SourceContainerKey,
    string TargetContainerKey,
    string ItemKey,
    int Count,
    ulong ExpectedSourceRevision);

public sealed record ContainerTxResult(
    uint RequestId,
    ContainerTxOutcome Outcome,
    ulong NewSourceRevision,
    ulong NewTargetRevision,
    int TransferredCount,
    string Detail);

public sealed class AtomicContainerTxGuard
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ulong> _revisions = new(StringComparer.OrdinalIgnoreCase);

    public ulong GetRevision(string containerKey)
    {
        if (string.IsNullOrWhiteSpace(containerKey))
        {
            return 0UL;
        }
        lock (_gate)
        {
            return _revisions.TryGetValue(containerKey.Trim(), out var revision) ? revision : 1UL;
        }
    }

    public ulong BumpRevision(string containerKey)
    {
        if (string.IsNullOrWhiteSpace(containerKey))
        {
            return 0UL;
        }
        var key = containerKey.Trim();
        lock (_gate)
        {
            var next = (_revisions.TryGetValue(key, out var current) ? current : 1UL) + 1UL;
            _revisions[key] = next;
            return next;
        }
    }

    public ContainerTxResult ExecuteTransfer(ContainerTxRequest request, IInventoryService inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return ExecuteTransfer(
            request,
            inventory.GetItemCount,
            (src, dst, item, count) => inventory.RemoveItem(src, item, count, silent: false, targetContainerRefKey: dst));
    }

    public ContainerTxResult ExecuteTransfer(
        ContainerTxRequest request,
        Func<string, string, int> getItemCount,
        Func<string, string, string, int, bool> transferItems)
    {
        ArgumentNullException.ThrowIfNull(getItemCount);
        ArgumentNullException.ThrowIfNull(transferItems);

        if (request.Count <= 0 ||
            string.IsNullOrWhiteSpace(request.SourceContainerKey) ||
            string.IsNullOrWhiteSpace(request.TargetContainerKey) ||
            string.IsNullOrWhiteSpace(request.ItemKey))
        {
            return new ContainerTxResult(
                request.RequestId,
                ContainerTxOutcome.InvalidRequest,
                0UL,
                0UL,
                0,
                "Container transfer request has invalid keys or non-positive count.");
        }

        var sourceKey = request.SourceContainerKey.Trim();
        var targetKey = request.TargetContainerKey.Trim();
        var itemKey = request.ItemKey.Trim();

        if (string.Equals(sourceKey, targetKey, StringComparison.OrdinalIgnoreCase))
        {
            return new ContainerTxResult(
                request.RequestId,
                ContainerTxOutcome.InvalidRequest,
                GetRevision(sourceKey),
                GetRevision(targetKey),
                0,
                "Source and target containers are identical.");
        }

        lock (_gate)
        {
            var currentSourceRev = _revisions.TryGetValue(sourceKey, out var sr) ? sr : 1UL;
            var currentTargetRev = _revisions.TryGetValue(targetKey, out var tr) ? tr : 1UL;

            if (request.ExpectedSourceRevision != 0UL && request.ExpectedSourceRevision != currentSourceRev)
            {
                return new ContainerTxResult(
                    request.RequestId,
                    ContainerTxOutcome.RevisionConflict,
                    currentSourceRev,
                    currentTargetRev,
                    0,
                    "Source container revision mismatch.");
            }

            var available = getItemCount(sourceKey, itemKey);
            if (available < request.Count)
            {
                return new ContainerTxResult(
                    request.RequestId,
                    ContainerTxOutcome.InsufficientQuantity,
                    currentSourceRev,
                    currentTargetRev,
                    0,
                    "Source container does not hold enough items.");
            }

            if (!transferItems(sourceKey, targetKey, itemKey, request.Count))
            {
                return new ContainerTxResult(
                    request.RequestId,
                    ContainerTxOutcome.BackingTransferFailed,
                    currentSourceRev,
                    currentTargetRev,
                    0,
                    "Backing inventory declined the transfer.");
            }

            var newSourceRev = currentSourceRev + 1UL;
            var newTargetRev = currentTargetRev + 1UL;
            _revisions[sourceKey] = newSourceRev;
            _revisions[targetKey] = newTargetRev;

            return new ContainerTxResult(
                request.RequestId,
                ContainerTxOutcome.Succeeded,
                newSourceRev,
                newTargetRev,
                request.Count,
                "Transfer succeeded.");
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _revisions.Clear();
        }
    }
}
