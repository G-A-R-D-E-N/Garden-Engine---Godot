using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum CoOpLobbyPhase
{
    WaitingForHost,
    Launching,
    PostCryoCharGen,
    InWorld,
}

public enum CoOpStartMode
{
    NewGamePostCryoPod,
    LoadSaveSlot,
}

public sealed record CoOpPostCryoStartConfig(
    string CellKey = "Vault111Cryo",
    string MainQuestKey = "0001CC2A:Fallout4.esm",
    int PostCryoStage = 10,
    EngineVector3 SpawnOrigin = default,
    double SpawnYawRad = 0.0)
{
    public static CoOpPostCryoStartConfig Default { get; } = new();
}

public sealed record LobbyMemberState(
    PlayerId PlayerId,
    string AccountId,
    string DisplayName,
    AccountPlatform Platform,
    bool IsHost,
    bool IsReady,
    bool IsCharGenComplete);

public sealed record CoOpLaunchDirective(
    CoOpStartMode StartMode,
    string SaveSlot,
    CoOpPostCryoStartConfig PostCryoConfig);

public sealed class CoOpLobbyState
{
    private readonly object _sync = new();
    private readonly Dictionary<PlayerId, LobbyMemberState> _members = new();

    public CoOpLobbyState(CoOpPostCryoStartConfig? postCryoConfig = null)
    {
        PostCryoConfig = postCryoConfig ?? CoOpPostCryoStartConfig.Default;
    }

    public CoOpLobbyPhase Phase { get; private set; } = CoOpLobbyPhase.WaitingForHost;

    public CoOpStartMode StartMode { get; private set; } = CoOpStartMode.NewGamePostCryoPod;

    public string SelectedSaveSlot { get; private set; } = string.Empty;

    public CoOpPostCryoStartConfig PostCryoConfig { get; set; }

    public event Action<CoOpLobbyPhase>? PhaseChanged;

    public event Action<CoOpLaunchDirective>? LaunchStarted;

    public event Action? MembersChanged;

    public IReadOnlyList<LobbyMemberState> Members
    {
        get
        {
            lock (_sync)
            {
                if (_members.Count == 0)
                {
                    return Array.Empty<LobbyMemberState>();
                }

                var list = new LobbyMemberState[_members.Count];
                _members.Values.CopyTo(list, 0);
                Array.Sort(list, static (left, right) => left.PlayerId.Value.CompareTo(right.PlayerId.Value));
                return list;
            }
        }
    }

    public bool AllGuestsReady
    {
        get
        {
            lock (_sync)
            {
                foreach (var member in _members.Values)
                {
                    if (!member.IsHost && !member.IsReady)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    public bool AllCharGenComplete
    {
        get
        {
            lock (_sync)
            {
                if (_members.Count == 0)
                {
                    return false;
                }

                foreach (var member in _members.Values)
                {
                    if (!member.IsCharGenComplete)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    public (int Complete, int Total) CharGenProgress
    {
        get
        {
            lock (_sync)
            {
                var complete = 0;
                foreach (var member in _members.Values)
                {
                    if (member.IsCharGenComplete)
                    {
                        complete++;
                    }
                }

                return (complete, _members.Count);
            }
        }
    }

    public void UpsertMember(LobbyMemberState member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (!member.PlayerId.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(member), "PlayerId must be valid.");
        }

        lock (_sync)
        {
            _members[member.PlayerId] = member;
        }

        MembersChanged?.Invoke();
    }

    public bool TryGetMember(PlayerId playerId, out LobbyMemberState? member)
    {
        lock (_sync)
        {
            return _members.TryGetValue(playerId, out member);
        }
    }

    public bool RemoveMember(PlayerId playerId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _members.Remove(playerId);
        }

        if (removed)
        {
            MembersChanged?.Invoke();
        }

        return removed;
    }

    public bool SetMemberReady(PlayerId playerId, bool isReady)
    {
        lock (_sync)
        {
            if (!_members.TryGetValue(playerId, out var existing))
            {
                return false;
            }

            if (existing.IsReady == isReady)
            {
                return true;
            }

            _members[playerId] = existing with { IsReady = isReady };
        }

        MembersChanged?.Invoke();
        return true;
    }

    public bool SetMemberCharGenComplete(PlayerId playerId, bool isComplete)
    {
        lock (_sync)
        {
            if (!_members.TryGetValue(playerId, out var existing))
            {
                return false;
            }

            if (existing.IsCharGenComplete == isComplete)
            {
                return true;
            }

            _members[playerId] = existing with { IsCharGenComplete = isComplete };
        }

        MembersChanged?.Invoke();
        return true;
    }

    public CoOpLaunchDirective BeginLaunch(CoOpStartMode startMode, string saveSlot = "")
    {
        CoOpLaunchDirective directive;
        bool phaseUpdated = false;
        lock (_sync)
        {
            StartMode = startMode;
            SelectedSaveSlot = startMode == CoOpStartMode.LoadSaveSlot
                ? (saveSlot ?? string.Empty).Trim()
                : string.Empty;
            if (Phase != CoOpLobbyPhase.Launching)
            {
                Phase = CoOpLobbyPhase.Launching;
                phaseUpdated = true;
            }

            directive = new CoOpLaunchDirective(StartMode, SelectedSaveSlot, PostCryoConfig);
        }

        if (phaseUpdated)
        {
            PhaseChanged?.Invoke(CoOpLobbyPhase.Launching);
        }

        LaunchStarted?.Invoke(directive);
        return directive;
    }

    public void EnterPostCryoCharGen()
    {
        bool changed;
        lock (_sync)
        {
            changed = Phase != CoOpLobbyPhase.PostCryoCharGen;
            Phase = CoOpLobbyPhase.PostCryoCharGen;
        }

        if (changed)
        {
            PhaseChanged?.Invoke(CoOpLobbyPhase.PostCryoCharGen);
        }
    }

    public bool EnterWorldIfAllCharGenDone()
    {
        bool transitioned = false;
        lock (_sync)
        {
            if (_members.Count == 0)
            {
                return false;
            }

            foreach (var member in _members.Values)
            {
                if (!member.IsCharGenComplete)
                {
                    return false;
                }
            }

            if (Phase != CoOpLobbyPhase.InWorld)
            {
                Phase = CoOpLobbyPhase.InWorld;
                transitioned = true;
            }
        }

        if (transitioned)
        {
            PhaseChanged?.Invoke(CoOpLobbyPhase.InWorld);
        }

        return true;
    }

    public void EnterInWorld()
    {
        bool changed;
        lock (_sync)
        {
            changed = Phase != CoOpLobbyPhase.InWorld;
            Phase = CoOpLobbyPhase.InWorld;
        }

        if (changed)
        {
            PhaseChanged?.Invoke(CoOpLobbyPhase.InWorld);
        }
    }

    public bool ShouldLateJoinerRunCharGen(PlayerId playerId, bool hasExistingProfile)
    {
        if (hasExistingProfile)
        {
            return false;
        }

        lock (_sync)
        {
            if (_members.TryGetValue(playerId, out var member) && member.IsCharGenComplete)
            {
                return false;
            }

            return Phase is CoOpLobbyPhase.PostCryoCharGen or CoOpLobbyPhase.InWorld;
        }
    }

    public void Reset()
    {
        bool changed;
        lock (_sync)
        {
            _members.Clear();
            StartMode = CoOpStartMode.NewGamePostCryoPod;
            SelectedSaveSlot = string.Empty;
            changed = Phase != CoOpLobbyPhase.WaitingForHost;
            Phase = CoOpLobbyPhase.WaitingForHost;
        }

        MembersChanged?.Invoke();
        if (changed)
        {
            PhaseChanged?.Invoke(CoOpLobbyPhase.WaitingForHost);
        }
    }
}
