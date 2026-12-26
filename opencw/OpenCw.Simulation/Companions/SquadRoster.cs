using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Thread-safe multi-companion squad roster extending <see cref="CompanionRoster"/> without
/// breaking vanilla single-companion quest aliases. Each owner has at most one quest-safe
/// <see cref="SquadRole.Leader"/>, configurable extra <see cref="SquadRole.Ally"/> members,
/// and an optional free-slot <see cref="SquadRole.Dogmeat"/> slot.
/// </summary>
public sealed class SquadRoster
{
    public const int CurrentSnapshotVersion = 1;

    private readonly object _gate = new();
    private readonly List<SquadMemberEntry> _members = new();
    private readonly HashSet<string> _disallowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hasBeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly CompanionRoster? _legacyRoster;
    private readonly SquadOwner _localOwner;
    private SquadConfig _config = SquadConfig.Default;
    private SquadFormation _formation = SquadFormation.Wedge;
    private bool _syncingLegacy;

    public static SquadRoster Current { get; } = new(legacyRoster: null, SquadOwner.Local);

    public SquadRoster(CompanionRoster? legacyRoster = null, SquadOwner? localOwner = null)
    {
        _legacyRoster = legacyRoster;
        _localOwner = localOwner is { IsValid: true } owner ? owner : SquadOwner.Local;
    }

    public event Action? Changed;
    public event Action<SquadMemberEntry>? MemberAdded;
    public event Action<SquadMemberEntry>? MemberRemoved;
    public event Action<SquadOwner, string?, string>? LeaderChanged;

    public SquadConfig Config
    {
        get { lock (_gate) return _config; }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_gate) _config = value;
            Changed?.Invoke();
        }
    }

    public SquadFormation Formation
    {
        get { lock (_gate) return _formation; }
    }

    public SquadOwner LocalOwner => _localOwner;

    public int Count
    {
        get { lock (_gate) return _members.Count; }
    }

    public IReadOnlyList<SquadMemberEntry> Members
    {
        get { lock (_gate) return _members.ToArray(); }
    }

    public IReadOnlyList<SquadMemberEntry> MembersFor(SquadOwner owner)
    {
        lock (_gate)
            return _members.Where(m => m.Owner.Matches(owner)).ToArray();
    }

    public SquadMemberEntry? LeaderOf(SquadOwner owner)
    {
        lock (_gate)
            return _members.FirstOrDefault(m => m.Owner.Matches(owner) && m.Role == SquadRole.Leader);
    }

    public SquadMemberEntry? DogmeatOf(SquadOwner owner)
    {
        lock (_gate)
            return _members.FirstOrDefault(m => m.Owner.Matches(owner) && m.IsDogmeat);
    }

    public SquadMemberEntry? Find(string? refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return null;
        lock (_gate)
            return _members.FirstOrDefault(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsInSquad(string? refKey) => Find(refKey) is not null;

    public bool IsInSquadOf(string? refKey, SquadOwner owner) =>
        Find(refKey) is { } entry && entry.Owner.Matches(owner);

    public bool IsLeader(string? refKey) => Find(refKey)?.Role == SquadRole.Leader;

    public bool IsDisallowed(string? refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        lock (_gate) return _disallowed.Contains(refKey);
    }

    public void SetDisallowed(string refKey, bool disallowed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refKey);
        lock (_gate)
        {
            if (disallowed) _disallowed.Add(refKey);
            else _disallowed.Remove(refKey);
        }
        _legacyRoster?.SetDisallowed(refKey, disallowed);
    }

    public int ExtraSlotCount(SquadOwner owner)
    {
        lock (_gate)
        {
            var freeDog = _config.DogmeatFreeSlot;
            var count = 0;
            for (var i = 0; i < _members.Count; i++)
            {
                var member = _members[i];
                if (member.Owner.Matches(owner) && member.ConsumesExtraSlot(freeDog))
                    count++;
            }
            return count;
        }
    }

    public SquadRecruitOutcome Recruit(SquadRecruitRequest request, bool callerIsHostAuthority = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.RefKey) || string.IsNullOrWhiteSpace(request.BaseKey))
            return SquadRecruitOutcome.Disallowed;

        SquadMemberEntry? added = null;
        string? prevLeaderKey = null;
        string? newLeaderKey = null;
        SquadRecruitOutcome outcome;
        SquadMemberEntry? localLeaderToSync = null;

        lock (_gate)
        {
            if (!_config.Enabled) return SquadRecruitOutcome.Disabled;
            if (!request.Owner.IsValid && !callerIsHostAuthority) return SquadRecruitOutcome.UnauthorizedOwner;
            var owner = request.Owner.IsValid ? request.Owner : _localOwner;
            if (_disallowed.Contains(request.RefKey)) return SquadRecruitOutcome.Disallowed;

            var existing = _members.FirstOrDefault(m => string.Equals(m.RefKey, request.RefKey, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                return existing.Owner.Matches(owner) ? SquadRecruitOutcome.AlreadyInSquad : SquadRecruitOutcome.UnauthorizedOwner;

            var currentLeader = _members.FirstOrDefault(m => m.Owner.Matches(owner) && m.Role == SquadRole.Leader);
            var extraUsed = _members.Count(m => m.Owner.Matches(owner) && m.ConsumesExtraSlot(_config.DogmeatFreeSlot));

            SquadRole assignedRole;
            if (request.PromoteToLeader || currentLeader is null)
            {
                assignedRole = SquadRole.Leader;
                outcome = SquadRecruitOutcome.RecruitedAsLeader;
            }
            else if (request.IsDogmeat && _config.DogmeatFreeSlot)
            {
                assignedRole = SquadRole.Dogmeat;
                outcome = SquadRecruitOutcome.RecruitedAsFreeDogmeat;
            }
            else
            {
                if (!_config.HasCapacityForExtra(extraUsed))
                    return SquadRecruitOutcome.CapacityFull;
                assignedRole = SquadRole.Ally;
                outcome = SquadRecruitOutcome.RecruitedAsAlly;
            }

            if (assignedRole == SquadRole.Leader && currentLeader is not null)
            {
                var demotedRole = currentLeader.IsDogmeat && _config.DogmeatFreeSlot ? SquadRole.Dogmeat : SquadRole.Ally;
                var extraIfDemoted = demotedRole == SquadRole.Ally ? extraUsed + 1 : extraUsed;
                if (!_config.HasCapacityForExtra(extraIfDemoted - 1) && demotedRole == SquadRole.Ally && !_config.HasCapacityForExtra(extraUsed))
                    return SquadRecruitOutcome.CapacityFull;
                var leaderIndex = _members.IndexOf(currentLeader);
                _members[leaderIndex] = currentLeader with { Role = demotedRole };
                prevLeaderKey = currentLeader.RefKey;
                newLeaderKey = request.RefKey;
            }
            else if (assignedRole == SquadRole.Leader)
            {
                newLeaderKey = request.RefKey;
            }

            added = new SquadMemberEntry(
                RefKey: request.RefKey,
                BaseKey: request.BaseKey,
                DisplayName: string.IsNullOrWhiteSpace(request.DisplayName) ? request.RefKey : request.DisplayName,
                Role: assignedRole,
                Owner: owner,
                IsDogmeat: request.IsDogmeat,
                Portrait: request.IsDogmeat ? SquadPortraitKind.Dog : request.Portrait,
                Affinity: request.InitialAffinity,
                HomeSettlementId: request.HomeSettlementId,
                SharedPerkId: request.SharedPerkId);
            _members.Add(added);
            _hasBeen.Add(request.RefKey);

            if (owner.Matches(_localOwner))
                localLeaderToSync = _members.FirstOrDefault(m => m.Owner.Matches(_localOwner) && m.Role == SquadRole.Leader);
        }

        SyncLegacyLeader(localLeaderToSync);
        if (added is not null) MemberAdded?.Invoke(added);
        if (newLeaderKey is not null) LeaderChanged?.Invoke(added!.Owner, prevLeaderKey, newLeaderKey);
        Changed?.Invoke();
        return outcome;
    }

    public bool PromoteLeader(
        string refKey,
        SquadOwner caller,
        bool callerIsHostAuthority = true,
        SquadCommandAuthorityMode mode = SquadCommandAuthorityMode.OwnerOrHost)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        SquadOwner owner;
        string? prevLeaderKey = null;
        SquadMemberEntry? localLeaderToSync = null;

        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            var target = _members[idx];
            if (!SquadOwnershipPolicy.CanMutateMember(target, caller, callerIsHostAuthority, mode)) return false;
            if (target.Role == SquadRole.Leader) return true;

            owner = target.Owner;
            var prevIdx = _members.FindIndex(m => m.Owner.Matches(owner) && m.Role == SquadRole.Leader);
            if (prevIdx >= 0)
            {
                var prev = _members[prevIdx];
                prevLeaderKey = prev.RefKey;
                var demotedRole = prev.IsDogmeat && _config.DogmeatFreeSlot ? SquadRole.Dogmeat : SquadRole.Ally;
                _members[prevIdx] = prev with { Role = demotedRole };
            }
            _members[idx] = target with { Role = SquadRole.Leader };

            if (owner.Matches(_localOwner))
                localLeaderToSync = _members[idx];
        }

        SyncLegacyLeader(localLeaderToSync);
        LeaderChanged?.Invoke(owner, prevLeaderKey, refKey);
        Changed?.Invoke();
        return true;
    }

    public bool Dismiss(
        string refKey,
        SquadOwner caller,
        bool callerIsHostAuthority = true,
        SquadCommandAuthorityMode mode = SquadCommandAuthorityMode.OwnerOrHost)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        SquadMemberEntry? removed = null;
        string? newLeaderKey = null;
        SquadOwner owner = default;
        SquadMemberEntry? localLeaderToSync = null;
        bool leaderChanged = false;

        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            var target = _members[idx];
            if (!SquadOwnershipPolicy.CanMutateMember(target, caller, callerIsHostAuthority, mode)) return false;

            _members.RemoveAt(idx);
            removed = target;
            owner = target.Owner;

            if (target.Role == SquadRole.Leader)
            {
                leaderChanged = true;
                var nextIdx = _members.FindIndex(m => m.Owner.Matches(owner) && !m.IsDogmeat);
                if (nextIdx < 0) nextIdx = _members.FindIndex(m => m.Owner.Matches(owner));
                if (nextIdx >= 0)
                {
                    var promoted = _members[nextIdx] with { Role = SquadRole.Leader };
                    _members[nextIdx] = promoted;
                    newLeaderKey = promoted.RefKey;
                }
            }

            if (owner.Matches(_localOwner))
                localLeaderToSync = _members.FirstOrDefault(m => m.Owner.Matches(_localOwner) && m.Role == SquadRole.Leader);
        }

        SyncLegacyLeader(localLeaderToSync);
        if (removed is not null) MemberRemoved?.Invoke(removed);
        if (leaderChanged && newLeaderKey is not null) LeaderChanged?.Invoke(owner, removed!.RefKey, newLeaderKey);
        Changed?.Invoke();
        return true;
    }

    public int ReleaseAllForOwner(SquadOwner owner)
    {
        if (!owner.IsValid) return 0;
        var removed = new List<SquadMemberEntry>();
        SquadMemberEntry? localLeaderToSync = null;
        var touchLocal = owner.Matches(_localOwner);
        lock (_gate)
        {
            for (var i = _members.Count - 1; i >= 0; i--)
            {
                if (!_members[i].Owner.Matches(owner)) continue;
                removed.Add(_members[i]);
                _members.RemoveAt(i);
            }
            if (touchLocal)
                localLeaderToSync = _members.FirstOrDefault(m => m.Owner.Matches(_localOwner) && m.Role == SquadRole.Leader);
        }
        if (removed.Count == 0) return 0;
        if (touchLocal) SyncLegacyLeader(localLeaderToSync);
        for (var i = 0; i < removed.Count; i++)
            MemberRemoved?.Invoke(removed[i]);
        Changed?.Invoke();
        return removed.Count;
    }

    public bool ApplyCommand(SquadCommandRequest command, SquadCommandAuthorityMode mode = SquadCommandAuthorityMode.OwnerOrHost)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!command.Caller.IsValid) return false;

        var touched = false;
        lock (_gate)
        {
            if (command.Formation is { } formation)
            {
                _formation = formation;
                touched = true;
            }
            for (var i = 0; i < _members.Count; i++)
            {
                var member = _members[i];
                var matchesTarget = string.IsNullOrWhiteSpace(command.MemberRefKey)
                    ? member.Owner.Matches(command.Caller) || (command.CallerIsHostAuthority && mode == SquadCommandAuthorityMode.SharedParty)
                    : string.Equals(member.RefKey, command.MemberRefKey, StringComparison.OrdinalIgnoreCase);
                if (!matchesTarget) continue;
                if (!SquadOwnershipPolicy.CanMutateMember(member, command.Caller, command.CallerIsHostAuthority, mode))
                    continue;

                _members[i] = member with
                {
                    Order = command.Order,
                    Engagement = command.Engagement ?? member.Engagement,
                    TargetRefKey = command.Order == SquadTacticalOrder.FocusTarget ? command.TargetRefKey : null,
                    OrderPoint = command.Order is SquadTacticalOrder.Move or SquadTacticalOrder.Flank ? command.Destination : null,
                    WaitSpot = command.Order == SquadTacticalOrder.Hold ? member.WaitSpot : null,
                };
                touched = true;
            }
        }
        if (touched) Changed?.Invoke();
        return touched;
    }

    public bool UpdateMember(string refKey, SquadMemberEntry updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            _members[idx] = updated;
        }
        Changed?.Invoke();
        return true;
    }

    public bool UpdateTelemetry(string refKey, SquadMemberTelemetry telemetry)
    {
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            var current = _members[idx];
            if (current.Telemetry == telemetry) return false;
            _members[idx] = current with { Telemetry = telemetry };
        }
        return true;
    }

    public bool SetAffinity(string refKey, double? affinity)
    {
        if (affinity is { } value && !double.IsFinite(value)) return false;
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            if (_members[idx].Affinity == affinity) return false;
            _members[idx] = _members[idx] with { Affinity = affinity };
        }
        Changed?.Invoke();
        return true;
    }

    public bool SetVehicleSeat(string refKey, string? mountKey, int seatIndex, SquadVehicleSeatRole role = SquadVehicleSeatRole.Passenger)
    {
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            var entry = _members[idx];
            var nextTelemetry = (entry.Telemetry ?? SquadMemberTelemetry.Empty) with { InVehicle = !string.IsNullOrEmpty(mountKey) };
            _members[idx] = entry with
            {
                VehicleMountKey = string.IsNullOrWhiteSpace(mountKey) ? null : mountKey,
                VehicleSeatIndex = string.IsNullOrWhiteSpace(mountKey) ? -1 : seatIndex,
                SeatRole = role,
                Telemetry = nextTelemetry,
            };
        }
        Changed?.Invoke();
        return true;
    }

    public bool SetSpecialty(string refKey, SquadSpecialty specialty)
    {
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            if (_members[idx].Specialty == specialty) return false;
            _members[idx] = _members[idx] with { Specialty = specialty };
        }
        Changed?.Invoke();
        return true;
    }

    public bool SetHomeSettlement(string refKey, string? settlementId)
    {
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            _members[idx] = _members[idx] with { HomeSettlementId = settlementId };
        }
        Changed?.Invoke();
        return true;
    }

    public bool SetWaitSpot(string refKey, CompanionSpot? spot)
    {
        lock (_gate)
        {
            var idx = _members.FindIndex(m => string.Equals(m.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            _members[idx] = _members[idx] with { WaitSpot = spot };
        }
        Changed?.Invoke();
        return true;
    }

    public void SyncFromLegacyLeader(CompanionRoster legacyRoster, Func<string, string>? nameLookup = null, Func<string, bool>? isDogmeatLookup = null)
    {
        ArgumentNullException.ThrowIfNull(legacyRoster);
        if (_syncingLegacy) return;
        var legacy = legacyRoster.Current;
        if (legacy is null) return;
        if (IsInSquad(legacy.RefKey))
        {
            if (legacy.Affinity is { } aff) SetAffinity(legacy.RefKey, aff);
            return;
        }
        var isDogmeat = isDogmeatLookup?.Invoke(legacy.RefKey) == true;
        var name = nameLookup?.Invoke(legacy.RefKey) ?? legacy.RefKey;
        Recruit(new SquadRecruitRequest(
            RefKey: legacy.RefKey,
            BaseKey: legacy.BaseKey,
            DisplayName: name,
            Owner: _localOwner,
            IsDogmeat: isDogmeat,
            Portrait: isDogmeat ? SquadPortraitKind.Dog : SquadPortraitKind.Human,
            PromoteToLeader: true,
            InitialAffinity: legacy.Affinity));
    }

    public SquadSnapshot Capture()
    {
        lock (_gate)
        {
            return new SquadSnapshot(
                Version: CurrentSnapshotVersion,
                Formation: _formation,
                Members: _members.ToArray(),
                DisallowedRefKeys: _disallowed.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
                HasBeenCompanionRefKeys: _hasBeen.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray());
        }
    }

    public void Restore(SquadSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SquadMemberEntry? localLeader;
        lock (_gate)
        {
            _members.Clear();
            _disallowed.Clear();
            _hasBeen.Clear();
            _formation = snapshot.Formation;
            foreach (var key in snapshot.DisallowedRefKeys)
                if (!string.IsNullOrWhiteSpace(key)) _disallowed.Add(key);
            foreach (var key in snapshot.HasBeenCompanionRefKeys)
                if (!string.IsNullOrWhiteSpace(key)) _hasBeen.Add(key);
            foreach (var member in snapshot.Members)
            {
                if (member is null || string.IsNullOrWhiteSpace(member.RefKey)) continue;
                _members.Add(member);
                _hasBeen.Add(member.RefKey);
            }
            localLeader = _members.FirstOrDefault(m => m.Owner.Matches(_localOwner) && m.Role == SquadRole.Leader);
        }
        SyncLegacyLeader(localLeader);
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_gate)
        {
            _members.Clear();
            _disallowed.Clear();
            _hasBeen.Clear();
            _formation = _config.DefaultFormation;
        }
        SyncLegacyLeader(null);
        Changed?.Invoke();
    }

    private void SyncLegacyLeader(SquadMemberEntry? leader)
    {
        if (_legacyRoster is null) return;
        _syncingLegacy = true;
        try
        {
            if (leader is null)
            {
                if (_legacyRoster.Current is { } current)
                    _legacyRoster.Dismiss(current.RefKey);
                return;
            }
            var entry = new CompanionEntry(
                leader.RefKey,
                leader.BaseKey,
                leader.LegacyState,
                leader.Distance,
                leader.LegacyStance,
                leader.Affinity,
                leader.WaitSpot);
            _legacyRoster.Restore(entry);
        }
        finally
        {
            _syncingLegacy = false;
        }
    }
}
