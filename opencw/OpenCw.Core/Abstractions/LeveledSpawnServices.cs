namespace OpenCommonwealth.Core;

public readonly record struct LeveledSpawnEntry(
    string FormKey,
    int Count,
    string? Owner = null,
    int Rank = 0,
    double Condition = 1.0,
    string? FilterKeyword = null,
    IReadOnlyList<string>? FilterKeywords = null,
    string? OverrideName = null);

public interface IEncounterZoneLookup
{
    string? ZoneOfPlaced(string? placedRefKey);
    string? ZoneOfCell(string? cellKey);
    string? ZoneOfWorldspace(string? worldKey);
}

public interface ILeveledSpawnService
{
    IReadOnlyList<LeveledSpawnEntry> ResolveItems(
        string listKey,
        int count,
        ulong seed,
        int playerLevel,
        string? placedRefKey,
        double gameHours);

    string? ResolveActor(
        string listKey,
        int playerLevel,
        ulong seed,
        string? placedRefKey,
        double gameHours);

    string? ResolveActor(
        string listKey,
        int playerLevel,
        ulong seed,
        string? placedRefKey,
        double gameHours,
        int difficultyModifier) =>
        ResolveActor(listKey, playerLevel, seed, placedRefKey, gameHours);

    int LevelForPlaced(
        string? placedRefKey,
        int playerLevel,
        double gameHours);

    bool ZoneNeverResets(string? placedRefKey) => false;

    bool CellAttached(
        string cellKey,
        int playerLevel,
        double gameHours);

    bool CellDetached(
        string cellKey,
        double gameHours,
        bool cleared);
}
