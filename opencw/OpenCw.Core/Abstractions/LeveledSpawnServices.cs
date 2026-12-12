namespace OpenCommonwealth.Core;

public readonly record struct LeveledSpawnEntry(string FormKey, int Count);

public interface IEncounterZoneLookup
{
    string? ZoneOfPlaced(string? placedRefKey);
    string? ZoneOfCell(string? cellKey);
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

    int LevelForPlaced(
        string? placedRefKey,
        int playerLevel,
        double gameHours);

    bool CellAttached(
        string cellKey,
        int playerLevel,
        double gameHours);

    bool CellDetached(
        string cellKey,
        double gameHours,
        bool cleared);
}
