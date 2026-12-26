using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

/// <summary>Reads the rank supplied by actor and faction records, before runtime overrides.</summary>
public interface IFactionRankSource
{
    int? GetBaseRank(string actorRefKey, string factionKey);
}

public interface ILiveFactionOwner
{
    int? Rank(string actor, string faction);
    bool WriteRank(string actor, string faction, int rank);
    bool TryCrimeFaction(string actor, out string? faction);
    bool SetCrimeFaction(string actor, string? faction);
    int CrimeGold(string faction, bool violent);
    bool ModifyCrimeGold(string faction, int delta, bool violent);
    bool CanPayCrimeGold(string faction) => throw Refused("CanPayCrimeGold");
    int PayCrimeGold(string faction) => throw Refused("PayCrimeGold");
    int PayCrimeGold(string faction, bool removeStolenItems, bool goToJail) => PayCrimeGold(faction);
    bool SendPlayerToJail(string faction, bool removeInventory = true, bool realJail = false) => throw Refused("SendPlayerToJail");
    int StolenItemValue(string faction, bool witnessed) => throw Refused("GetStolenItemValue");
    bool SendAssaultAlarm(string key, bool isActor) => throw Refused("SendAssaultAlarm");
    bool? AreAllied(string factionA, string factionB) => null;
    bool? AreEnemies(string factionA, string factionB) => null;
    bool SetRelation(string from, string to, bool allied, bool oneWay = false) => false;
    bool ClearRelation(string from, string to) => false;

    private static UnimplementedNativeException Refused(string operation) => StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "ILiveFactionOwner." + operation, "the live owner does not carry the crime ledger", RefusalReason.MissingService);
}

public sealed class FactionService(IFactionRankSource? baseRanks = null, ILiveFactionOwner? live = null) : IFactionService
{
    private readonly Dictionary<(string Actor, string Faction), int> _ranks = new();
    private readonly Dictionary<(string From, string To), bool> _allied = new();
    private readonly Dictionary<(string Faction, bool Violent), int> _crimeGold = new();
    private readonly Dictionary<string, string?> _crimeFactions = new(StringComparer.OrdinalIgnoreCase);

    public bool IsInFaction(string actorRefKey, string factionKey) => GetFactionRank(actorRefKey, factionKey) >= 0;

    public int GetFactionRank(string actorRefKey, string factionKey)
    {
        if (!ValidPair(actorRefKey, factionKey)) return -1;
        if (live is not null) return live.Rank(actorRefKey, factionKey) ?? -1;
        return _ranks.TryGetValue(Key(actorRefKey, factionKey), out var rank)
            ? rank
            : baseRanks?.GetBaseRank(actorRefKey, factionKey) ?? -1;
    }

    public bool TryGetFactionRank(string actorRefKey, string factionKey, out int rank)
    {
        rank = -1;
        if (!ValidPair(actorRefKey, factionKey)) return false;
        if (live is not null)
        {
            var value = live.Rank(actorRefKey, factionKey);
            rank = value ?? -1;
            return value.HasValue;
        }
        if (_ranks.TryGetValue(Key(actorRefKey, factionKey), out rank)) return true;
        var baseRank = baseRanks?.GetBaseRank(actorRefKey, factionKey);
        rank = baseRank ?? -1;
        return baseRank.HasValue;
    }

    public bool TryGetCrimeFaction(string actorRefKey, out string? factionKey)
    {
        factionKey = null;
        return !string.IsNullOrWhiteSpace(actorRefKey) && (live is not null ? live.TryCrimeFaction(actorRefKey, out factionKey) : _crimeFactions.TryGetValue(actorRefKey, out factionKey));
    }

    public bool SetCrimeFaction(string actorRefKey, string? factionKey)
    {
        if (string.IsNullOrWhiteSpace(actorRefKey) || (factionKey is not null && string.IsNullOrWhiteSpace(factionKey))) return false;
        if (live is not null) return live.SetCrimeFaction(actorRefKey, factionKey);
        _crimeFactions[actorRefKey] = factionKey;
        return true;
    }

    public bool SetFactionRank(string actorRefKey, string factionKey, int rank) =>
        rank >= 0 && WriteRank(actorRefKey, factionKey, rank);

    public bool AddToFaction(string actorRefKey, string factionKey) =>
        ValidPair(actorRefKey, factionKey) &&
        (live is null ? IsInFaction(actorRefKey, factionKey) || WriteRank(actorRefKey, factionKey, 0) :
            TryGetFactionRank(actorRefKey, factionKey, out var rank) && (rank >= 0 || WriteRank(actorRefKey, factionKey, 0)));

    public bool RemoveFromFaction(string actorRefKey, string factionKey) => WriteRank(actorRefKey, factionKey, -1);

    public bool AreFactionsAllies(string factionAKey, string factionBKey) => HasRelation(factionAKey, factionBKey, true);

    public bool AreFactionsEnemies(string factionAKey, string factionBKey) => HasRelation(factionAKey, factionBKey, false);

    public bool SetFactionAlly(string factionAKey, string factionBKey, bool oneWay = false) =>
        SetRelation(factionAKey, factionBKey, true, oneWay);

    public bool SetFactionEnemy(string factionAKey, string factionBKey, bool oneWay = false) =>
        SetRelation(factionAKey, factionBKey, false, oneWay);

    public bool ClearFactionRelation(string fromKey, string toKey)
    {
        if (!ValidPair(fromKey, toKey)) return false;
        if (live is not null) return live.ClearRelation(fromKey, toKey);
        _allied.Remove(Key(fromKey, toKey));
        return true;
    }

    public int GetCrimeGold(string factionKey, bool violent = false) =>
        string.IsNullOrWhiteSpace(factionKey) ? 0 : live is not null ? live.CrimeGold(factionKey, violent) : _crimeGold.GetValueOrDefault((factionKey.ToUpperInvariant(), violent));

    public bool ModifyCrimeGold(string factionKey, int delta, bool violent = false)
    {
        if (string.IsNullOrWhiteSpace(factionKey)) return false;
        if (live is not null) return live.ModifyCrimeGold(factionKey, delta, violent);
        var key = (factionKey.ToUpperInvariant(), violent);
        var amount = (int)Math.Clamp((long)_crimeGold.GetValueOrDefault(key) + delta, 0, int.MaxValue);
        if (amount == 0) _crimeGold.Remove(key);
        else _crimeGold[key] = amount;
        return true;
    }

    public bool CanPayCrimeGold(string factionKey) => Owner("CanPayCrimeGold").CanPayCrimeGold(Named(factionKey));

    public int PayCrimeGold(string factionKey) => Owner("PayCrimeGold").PayCrimeGold(Named(factionKey));

    public int PayCrimeGold(string factionKey, bool removeStolenItems, bool goToJail) =>
        Owner("PayCrimeGold").PayCrimeGold(Named(factionKey), removeStolenItems, goToJail);

    public bool SendPlayerToJail(string factionKey, bool removeInventory = true, bool realJail = false) =>
        Owner("SendPlayerToJail").SendPlayerToJail(Named(factionKey), removeInventory, realJail);

    public int GetStolenItemValue(string factionKey, bool witnessed) => Owner("GetStolenItemValue").StolenItemValue(Named(factionKey), witnessed);

    public bool SendAssaultAlarm(string key, bool isActor) => Owner("SendAssaultAlarm").SendAssaultAlarm(Named(key), isActor);

    private ILiveFactionOwner Owner(string operation) => live ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IFactionService." + operation, "no live crime owner is connected", RefusalReason.MissingService);

    private static string Named(string key) => string.IsNullOrWhiteSpace(key) ? throw new ArgumentException("a key is required", nameof(key)) : key;

    private bool WriteRank(string actor, string faction, int rank)
    {
        if (!ValidPair(actor, faction)) return false;
        if (live is not null) return live.WriteRank(actor, faction, rank);
        _ranks[Key(actor, faction)] = rank;
        return true;
    }

    private bool HasRelation(string from, string to, bool allied)
    {
        if (!ValidPair(from, to)) return false;
        if (live is not null)
        {
            var result = allied ? live.AreAllied(from, to) : live.AreEnemies(from, to);
            if (result.HasValue) return result.Value;
        }
        return _allied.TryGetValue(Key(from, to), out var current) && current == allied;
    }

    private bool SetRelation(string from, string to, bool allied, bool oneWay)
    {
        if (!ValidPair(from, to)) return false;
        if (live is not null) return live.SetRelation(from, to, allied, oneWay);
        _allied[Key(from, to)] = allied;
        if (!oneWay) _allied[Key(to, from)] = allied;
        return true;
    }

    private static bool ValidPair(string left, string right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right);

    private static (string, string) Key(string left, string right) => (left.ToUpperInvariant(), right.ToUpperInvariant());
}
