using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Session;

public sealed class SessionWorldContext
{
    private static SessionWorldContext _active = CreateDefaultSinglePlayer();

    private readonly object _rosterLock = new();
    private readonly Dictionary<PlayerId, PlayerProfileState> _players = new();
    private readonly Dictionary<Type, object> _worldStores = new();
    private uint _nextPlayerId = 2u;

    public SessionWorldContext(
        SessionRole role = SessionRole.SinglePlayer,
        ActorFactions? actorFactions = null,
        GlobalVariables? globalVariables = null,
        ContainerLedger? containerLedger = null,
        CrimeLedger? crimeLedger = null,
        DroppedItemStates? droppedItemStates = null,
        ObjectModRules? objectModRules = null,
        object? builtObjectLedger = null,
        object? settlerAssignments = null,
        IPlayerContextScope? playerContext = null,
        bool registerPrimaryPlayer = true)
    {
        Role = role;
        ActorFactions = actorFactions ?? new ActorFactions();
        GlobalVariables = globalVariables ?? new GlobalVariables();
        ContainerLedger = containerLedger ?? new ContainerLedger();
        CrimeLedger = crimeLedger ?? new CrimeLedger();
        DroppedItemStates = droppedItemStates ?? new DroppedItemStates();
        ObjectModRules = objectModRules ?? new ObjectModRules();
        BuiltObjectLedger = builtObjectLedger;
        SettlerAssignments = settlerAssignments;
        PlayerContext = playerContext ?? new AsyncLocalPlayerContextScope();

        if (registerPrimaryPlayer)
        {
            _players[PlayerId.Primary] = new PlayerProfileState(PlayerId.Primary);
        }
    }

    private SessionWorldContext(
        SessionRole role,
        ActorFactions actorFactions,
        GlobalVariables globalVariables,
        ContainerLedger containerLedger,
        CrimeLedger crimeLedger,
        DroppedItemStates droppedItemStates,
        ObjectModRules objectModRules,
        IPlayerContextScope playerContext,
        PlayerProfileState primaryPlayer)
    {
        Role = role;
        ActorFactions = actorFactions;
        GlobalVariables = globalVariables;
        ContainerLedger = containerLedger;
        CrimeLedger = crimeLedger;
        DroppedItemStates = droppedItemStates;
        ObjectModRules = objectModRules;
        PlayerContext = playerContext;
        _players[primaryPlayer.PlayerId] = primaryPlayer;
    }

    public static SessionWorldContext Active
    {
        get => Volatile.Read(ref _active);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Volatile.Write(ref _active, value);
        }
    }

    public SessionRole Role { get; set; }

    public QuestSyncMode QuestSyncMode { get; set; } = QuestSyncMode.SharedWorld;

    public VatsMode VatsMode { get; set; } = VatsMode.SlowMotion;

    public PvpMode PvpMode { get; set; } = PvpMode.Off;

    public bool AllowGuestsAdvanceMainQuest { get; set; } = true;

    public bool SyncQuestProgressToGuests { get; set; } = true;

    public IPlayerContextScope PlayerContext { get; }

    public ActorFactions ActorFactions { get; }

    public GlobalVariables GlobalVariables { get; }

    public ContainerLedger ContainerLedger { get; }

    public CrimeLedger CrimeLedger { get; }

    public DroppedItemStates DroppedItemStates { get; }

    public ObjectModRules ObjectModRules { get; set; }

    public object? BuiltObjectLedger { get; set; }

    public object? SettlerAssignments { get; set; }

    public int PlayerCount
    {
        get
        {
            lock (_rosterLock)
            {
                return _players.Count;
            }
        }
    }

    public PlayerProfileState PrimaryPlayer => GetOrAddPlayer(PlayerId.Primary);

    public PlayerProfileState ActivePlayer =>
        TryGetPlayer(PlayerContext.ActivePlayerId, out var profile) ? profile : PrimaryPlayer;

    public static SessionWorldContext CreateDefaultSinglePlayer() =>
        new(
            SessionRole.SinglePlayer,
            ActorFactions.Current,
            GlobalVariables.Current,
            ContainerLedger.Current,
            CrimeLedger.Current,
            DroppedItemStates.Current,
            ObjectModRules.Current,
            AsyncLocalPlayerContextScope.Current,
            PlayerProfileState.CreatePrimarySinglePlayer());

    public static SessionWorldContext CreateIsolated(SessionRole role = SessionRole.DedicatedServer) =>
        new(
            role: role,
            registerPrimaryPlayer: role is SessionRole.SinglePlayer or SessionRole.ListenHost);

    public static void ResetActiveToDefaultSinglePlayer() => Active = CreateDefaultSinglePlayer();

    public PlayerId AllocatePlayerId()
    {
        lock (_rosterLock)
        {
            while (true)
            {
                var candidate = new PlayerId(_nextPlayerId++);
                if (candidate.IsValid && !_players.ContainsKey(candidate))
                {
                    return candidate;
                }
            }
        }
    }

    public PlayerProfileState GetOrAddPlayer(
        PlayerId playerId,
        string? accountId = null,
        string? displayName = null,
        double? endurance = null,
        double? agility = null,
        int level = PlayerProfileState.DefaultLevel)
    {
        if (!playerId.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(playerId), "PlayerId must be valid.");
        }

        lock (_rosterLock)
        {
            if (_players.TryGetValue(playerId, out var existing))
            {
                return existing;
            }

            var created = new PlayerProfileState(
                playerId,
                accountId,
                displayName,
                endurance: endurance,
                agility: agility,
                level: level);
            _players.Add(playerId, created);
            if (playerId.Value >= _nextPlayerId && playerId.Value < uint.MaxValue)
            {
                _nextPlayerId = playerId.Value + 1u;
            }

            return created;
        }
    }

    public bool TryGetPlayer(PlayerId playerId, [NotNullWhen(true)] out PlayerProfileState? profile)
    {
        if (!playerId.IsValid)
        {
            profile = null;
            return false;
        }

        lock (_rosterLock)
        {
            return _players.TryGetValue(playerId, out profile);
        }
    }

    public bool TryGetPlayerByRefKey(string? refKey, [NotNullWhen(true)] out PlayerProfileState? profile)
    {
        if (!PlayerIdentity.TryParsePlayerId(refKey, out var playerId))
        {
            profile = null;
            return false;
        }

        return TryGetPlayer(playerId, out profile);
    }

    public bool TryGetPlayerByAccountId(string? accountId, [NotNullWhen(true)] out PlayerProfileState? profile)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            profile = null;
            return false;
        }

        lock (_rosterLock)
        {
            foreach (var candidate in _players.Values)
            {
                if (string.Equals(candidate.AccountId, accountId, StringComparison.OrdinalIgnoreCase))
                {
                    profile = candidate;
                    return true;
                }
            }
        }

        profile = null;
        return false;
    }

    public bool RemovePlayer(PlayerId playerId)
    {
        if (!playerId.IsValid)
        {
            return false;
        }

        lock (_rosterLock)
        {
            return _players.Remove(playerId);
        }
    }

    public IReadOnlyList<PlayerProfileState> AllPlayers()
    {
        lock (_rosterLock)
        {
            if (_players.Count == 0)
            {
                return Array.Empty<PlayerProfileState>();
            }

            var list = new PlayerProfileState[_players.Count];
            _players.Values.CopyTo(list, 0);
            Array.Sort(list, static (left, right) => left.PlayerId.Value.CompareTo(right.PlayerId.Value));
            return list;
        }
    }

    public int RecordSharedQuestProgress(string questKey, int stage, int? completedObjective = null)
    {
        if (string.IsNullOrWhiteSpace(questKey))
        {
            return 0;
        }

        var players = AllPlayers();
        var updated = 0;
        for (var i = 0; i < players.Count; i++)
        {
            var profile = players[i];
            if (!SyncQuestProgressToGuests && profile.PlayerId != PlayerId.Primary)
            {
                continue;
            }

            var changed = false;
            if (stage >= 0 && profile.CoOpQuestProgress.RecordStage(questKey, stage))
            {
                changed = true;
            }

            if (completedObjective is { } objectiveIndex
                && objectiveIndex >= 0
                && profile.CoOpQuestProgress.RecordObjective(questKey, objectiveIndex, true))
            {
                changed = true;
            }

            if (changed)
            {
                updated++;
            }
        }

        return updated;
    }

    public void SetWorldStore<TStore>(TStore store)
        where TStore : class
    {
        ArgumentNullException.ThrowIfNull(store);
        lock (_rosterLock)
        {
            _worldStores[typeof(TStore)] = store;
        }
    }

    public TStore? GetWorldStore<TStore>()
        where TStore : class =>
        TryGetWorldStore<TStore>(out var store) ? store : null;

    public bool TryGetWorldStore<TStore>([NotNullWhen(true)] out TStore? store)
        where TStore : class
    {
        lock (_rosterLock)
        {
            if (_worldStores.TryGetValue(typeof(TStore), out var raw) && raw is TStore typed)
            {
                store = typed;
                return true;
            }
        }

        store = null;
        return false;
    }
}
