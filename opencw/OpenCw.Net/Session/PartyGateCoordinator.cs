using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum TimeSkipVoteOutcome
{
    Pending,
    Approved,
    Rejected,
    NoActiveProposal,
}

public sealed record TimeSkipProposal(
    PlayerId Proposer,
    int Hours,
    double StartedAtSeconds,
    IReadOnlyCollection<PlayerId> RequiredPlayers,
    IReadOnlyDictionary<PlayerId, bool> Votes)
{
    public bool IsUnanimousYes
    {
        get
        {
            if (RequiredPlayers.Count == 0)
            {
                return false;
            }

            foreach (var playerId in RequiredPlayers)
            {
                if (!Votes.TryGetValue(playerId, out var accepted) || !accepted)
                {
                    return false;
                }
            }

            return true;
        }
    }
}

public sealed class PartyGateCoordinator
{
    private readonly object _sync = new();
    private readonly Dictionary<PlayerId, bool> _timeSkipVotes = new();
    private readonly List<PlayerId> _timeSkipRequired = new();
    private readonly Dictionary<PlayerId, (string DoorRefKey, string TargetCellKey)> _doorWaits = new();
    private readonly Dictionary<PlayerId, double> _bleedoutDeadlines = new();

    private PlayerId _timeSkipProposer = PlayerId.None;
    private int _timeSkipHours;
    private double _timeSkipStartedAt;

    public TimeSkipProposal? ActiveTimeSkipProposal
    {
        get
        {
            lock (_sync)
            {
                return BuildProposalLocked();
            }
        }
    }

    public event Action<TimeSkipProposal>? TimeSkipProposed;

    public event Action<TimeSkipProposal, TimeSkipVoteOutcome>? TimeSkipResolved;

    public event Action<string, int>? DoorWaitChanged;

    public event Action<PlayerId, double>? PlayerDowned;

    public event Action<PlayerId, PlayerId>? PlayerRevived;

    public TimeSkipProposal ProposeTimeSkip(
        PlayerId proposer,
        int hours,
        IReadOnlyCollection<PlayerId> activePlayers,
        double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(activePlayers);
        if (!proposer.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(proposer), "Proposer PlayerId must be valid.");
        }

        if (hours <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hours), "Time skip hours must be positive.");
        }

        TimeSkipProposal proposal;
        bool immediateApprove = false;
        lock (_sync)
        {
            _timeSkipRequired.Clear();
            _timeSkipVotes.Clear();
            var seen = new HashSet<PlayerId>();
            foreach (var playerId in activePlayers)
            {
                if (playerId.IsValid && seen.Add(playerId))
                {
                    _timeSkipRequired.Add(playerId);
                }
            }

            if (seen.Add(proposer))
            {
                _timeSkipRequired.Add(proposer);
            }

            _timeSkipProposer = proposer;
            _timeSkipHours = hours;
            _timeSkipStartedAt = nowSeconds;
            _timeSkipVotes[proposer] = true;

            proposal = BuildProposalLocked()!;
            if (proposal.IsUnanimousYes)
            {
                immediateApprove = true;
                ClearTimeSkipLocked();
            }
        }

        TimeSkipProposed?.Invoke(proposal);
        if (immediateApprove)
        {
            TimeSkipResolved?.Invoke(proposal, TimeSkipVoteOutcome.Approved);
        }

        return proposal;
    }

    public TimeSkipVoteOutcome VoteTimeSkip(PlayerId voter, bool accept, double nowSeconds)
    {
        _ = nowSeconds;
        TimeSkipProposal? snapshot = null;
        var outcome = TimeSkipVoteOutcome.NoActiveProposal;

        lock (_sync)
        {
            if (!_timeSkipProposer.IsValid || _timeSkipRequired.Count == 0)
            {
                return TimeSkipVoteOutcome.NoActiveProposal;
            }

            if (!_timeSkipRequired.Contains(voter))
            {
                return TimeSkipVoteOutcome.Pending;
            }

            _timeSkipVotes[voter] = accept;
            snapshot = BuildProposalLocked()!;

            if (!accept)
            {
                outcome = TimeSkipVoteOutcome.Rejected;
                ClearTimeSkipLocked();
            }
            else if (snapshot.IsUnanimousYes)
            {
                outcome = TimeSkipVoteOutcome.Approved;
                ClearTimeSkipLocked();
            }
            else
            {
                outcome = TimeSkipVoteOutcome.Pending;
            }
        }

        if (snapshot is not null && outcome is TimeSkipVoteOutcome.Approved or TimeSkipVoteOutcome.Rejected)
        {
            TimeSkipResolved?.Invoke(snapshot, outcome);
        }

        return outcome;
    }

    public void CancelTimeSkip()
    {
        TimeSkipProposal? cancelled;
        lock (_sync)
        {
            cancelled = BuildProposalLocked();
            ClearTimeSkipLocked();
        }

        if (cancelled is not null)
        {
            TimeSkipResolved?.Invoke(cancelled, TimeSkipVoteOutcome.Rejected);
        }
    }

    public void EnterDoorWait(PlayerId player, string doorRefKey, string targetCellKey)
    {
        if (!player.IsValid || string.IsNullOrWhiteSpace(doorRefKey))
        {
            return;
        }

        var normalizedDoor = doorRefKey.Trim();
        var normalizedTarget = (targetCellKey ?? string.Empty).Trim();
        int waitingCount;
        lock (_sync)
        {
            _doorWaits[player] = (normalizedDoor, normalizedTarget);
            waitingCount = CountAtDoorLocked(normalizedDoor);
        }

        DoorWaitChanged?.Invoke(normalizedDoor, waitingCount);
    }

    public bool LeaveDoorWait(PlayerId player)
    {
        string? removedDoor = null;
        int remaining = 0;
        lock (_sync)
        {
            if (!_doorWaits.Remove(player, out var entry))
            {
                return false;
            }

            removedDoor = entry.DoorRefKey;
            remaining = CountAtDoorLocked(removedDoor);
        }

        DoorWaitChanged?.Invoke(removedDoor, remaining);
        return true;
    }

    public bool AreAllAtDoor(string doorRefKey, IReadOnlyCollection<PlayerId> activePlayers)
    {
        ArgumentNullException.ThrowIfNull(activePlayers);
        if (string.IsNullOrWhiteSpace(doorRefKey) || activePlayers.Count == 0)
        {
            return false;
        }

        var normalizedDoor = doorRefKey.Trim();
        lock (_sync)
        {
            var validCount = 0;
            foreach (var playerId in activePlayers)
            {
                if (!playerId.IsValid)
                {
                    continue;
                }

                validCount++;
                if (!_doorWaits.TryGetValue(playerId, out var entry)
                    || !string.Equals(entry.DoorRefKey, normalizedDoor, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return validCount > 0;
        }
    }

    public IReadOnlyList<PlayerId> GetWaitingPlayers(string doorRefKey)
    {
        if (string.IsNullOrWhiteSpace(doorRefKey))
        {
            return Array.Empty<PlayerId>();
        }

        var normalizedDoor = doorRefKey.Trim();
        lock (_sync)
        {
            var list = new List<PlayerId>();
            foreach (var (playerId, entry) in _doorWaits)
            {
                if (string.Equals(entry.DoorRefKey, normalizedDoor, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(playerId);
                }
            }

            list.Sort(static (left, right) => left.Value.CompareTo(right.Value));
            return list;
        }
    }

    public void SetDowned(PlayerId player, double nowSeconds, double bleedoutSeconds = 30.0)
    {
        if (!player.IsValid)
        {
            return;
        }

        var duration = double.IsFinite(bleedoutSeconds) && bleedoutSeconds > 0.0 ? bleedoutSeconds : 30.0;
        var deadline = nowSeconds + duration;
        lock (_sync)
        {
            _bleedoutDeadlines[player] = deadline;
        }

        PlayerDowned?.Invoke(player, duration);
    }

    public bool IsDowned(PlayerId player)
    {
        lock (_sync)
        {
            return _bleedoutDeadlines.ContainsKey(player);
        }
    }

    public bool AreAllPlayersDowned(IReadOnlyList<PlayerId> activePlayers)
    {
        ArgumentNullException.ThrowIfNull(activePlayers);
        if (activePlayers.Count == 0)
        {
            return false;
        }

        lock (_sync)
        {
            int validCount = 0;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                var playerId = activePlayers[i];
                if (!playerId.IsValid)
                {
                    continue;
                }

                validCount++;
                if (!_bleedoutDeadlines.ContainsKey(playerId))
                {
                    return false;
                }
            }

            return validCount > 0;
        }
    }

    public IReadOnlyList<PlayerId> ClearAllDowned()
    {
        lock (_sync)
        {
            if (_bleedoutDeadlines.Count == 0)
            {
                return Array.Empty<PlayerId>();
            }

            var cleared = new List<PlayerId>(_bleedoutDeadlines.Keys);
            _bleedoutDeadlines.Clear();
            cleared.Sort(static (left, right) => left.Value.CompareTo(right.Value));
            return cleared;
        }
    }

    public double GetRemainingBleedoutSeconds(PlayerId player, double nowSeconds)
    {
        lock (_sync)
        {
            if (!_bleedoutDeadlines.TryGetValue(player, out var deadline))
            {
                return 0.0;
            }

            return Math.Max(0.0, deadline - nowSeconds);
        }
    }

    public bool TryRevive(PlayerId reviver, PlayerId downedPlayer, bool reviverHasStimpak)
    {
        if (!reviver.IsValid || !downedPlayer.IsValid || reviver == downedPlayer || !reviverHasStimpak)
        {
            return false;
        }

        bool revived;
        lock (_sync)
        {
            revived = _bleedoutDeadlines.Remove(downedPlayer);
        }

        if (revived)
        {
            PlayerRevived?.Invoke(reviver, downedPlayer);
        }

        return revived;
    }

    public IReadOnlyList<PlayerId> TickBleedouts(double nowSeconds)
    {
        lock (_sync)
        {
            if (_bleedoutDeadlines.Count == 0)
            {
                return Array.Empty<PlayerId>();
            }

            List<PlayerId>? expired = null;
            foreach (var (playerId, deadline) in _bleedoutDeadlines)
            {
                if (nowSeconds >= deadline)
                {
                    expired ??= new List<PlayerId>();
                    expired.Add(playerId);
                }
            }

            if (expired is null)
            {
                return Array.Empty<PlayerId>();
            }

            for (var i = 0; i < expired.Count; i++)
            {
                _bleedoutDeadlines.Remove(expired[i]);
            }

            expired.Sort(static (left, right) => left.Value.CompareTo(right.Value));
            return expired;
        }
    }

    public void RemovePlayer(PlayerId player)
    {
        LeaveDoorWait(player);
        lock (_sync)
        {
            _bleedoutDeadlines.Remove(player);
            _timeSkipRequired.Remove(player);
            _timeSkipVotes.Remove(player);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            ClearTimeSkipLocked();
            _doorWaits.Clear();
            _bleedoutDeadlines.Clear();
        }
    }

    private int CountAtDoorLocked(string normalizedDoor)
    {
        var count = 0;
        foreach (var entry in _doorWaits.Values)
        {
            if (string.Equals(entry.DoorRefKey, normalizedDoor, StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }

        return count;
    }

    private TimeSkipProposal? BuildProposalLocked()
    {
        if (!_timeSkipProposer.IsValid || _timeSkipRequired.Count == 0)
        {
            return null;
        }

        return new TimeSkipProposal(
            _timeSkipProposer,
            _timeSkipHours,
            _timeSkipStartedAt,
            _timeSkipRequired.ToArray(),
            new Dictionary<PlayerId, bool>(_timeSkipVotes));
    }

    private void ClearTimeSkipLocked()
    {
        _timeSkipProposer = PlayerId.None;
        _timeSkipHours = 0;
        _timeSkipStartedAt = 0.0;
        _timeSkipRequired.Clear();
        _timeSkipVotes.Clear();
    }
}
