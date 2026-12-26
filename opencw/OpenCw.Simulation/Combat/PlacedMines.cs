using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Combat;

public sealed record PlacedMine(ProjectileInfo Projectile, string? ItemKey, string? Name)
{
    public double DetonationDelaySeconds { get; init; } = PlacedMines.DefaultDetonationDelaySeconds;
}

public static class PlacedMines
{
    public const double DefaultDetonationDelaySeconds = 1.5;

    public static PlacedMine? Read(IRecordReader reader, string baseKey)
    {
        if (ProjectileRecords.ReadThrowable(reader, baseKey) is not { IsMine: true, TriggerRadius: > 0 } info
            || string.IsNullOrEmpty(info.ExplosionKey)) return null;
        var item = RecordRows.Link(reader, baseKey, "PROJ\\DefaultWeaponSource") is { } weapon && reader.Signature(weapon) == "WEAP" ? weapon : null;
        return new PlacedMine(info, item, reader.Name(baseKey) ?? (item is null ? null : reader.Name(item)));
    }

    public static bool ShouldTrigger(bool targetIgnoresTraps, bool isAlly) => !targetIgnoresTraps && !isAlly;

    public static bool Trip(PlacedMine mine, string refKey, ContainerLedger ledger, double playerDistance)
    {
        if (ledger.IsTaken(refKey)
            || !new ProximityMineState(new ProximityMineConfig(0, mine.Projectile.TriggerRadius)).Advance(0, playerDistance)) return false;
        ledger.MarkTaken(refKey);
        return true;
    }

    public static bool Trip(PlacedMine mine, string refKey, ContainerLedger ledger, double targetDistance, double deltaSeconds,
        ProximityMineState state, bool targetIgnoresTraps, bool isAlly)
    {
        if (ledger.IsTaken(refKey) || state.Disarmed || state.Detonated) return false;
        var effectiveDistance = ShouldTrigger(targetIgnoresTraps, isAlly) ? targetDistance : double.PositiveInfinity;
        if (!state.Advance(deltaSeconds, effectiveDistance)) return false;
        ledger.MarkTaken(refKey);
        return true;
    }

    public static bool TryDisarmInPlace(string refKey, ContainerLedger ledger, ProximityMineState state, bool isOwnedByOther, out bool stole, System.Action<int>? awardXp = null, int xpReward = 15)
    {
        stole = false;
        if (ledger.IsTaken(refKey) || !state.Disarm()) return false;
        stole = isOwnedByOther;
        if (xpReward > 0) awardXp?.Invoke(xpReward);
        return true;
    }

    public static bool TryPickupDisarmed(PlacedMine mine, string refKey, ContainerLedger ledger, PlayerItems items, ProximityMineState state, bool isOwnedByOther, out bool stole)
    {
        stole = false;
        if (!state.Disarmed || ledger.IsTaken(refKey)) return false;
        ledger.MarkTaken(refKey);
        stole = isOwnedByOther;
        if (mine.ItemKey is { } item)
        {
            items.Add(item, 1);
            items.Report(item, 1);
        }
        return true;
    }

    public static bool Disarm(PlacedMine mine, string refKey, ContainerLedger ledger, PlayerItems items)
    {
        if (ledger.IsTaken(refKey)) return false;
        ledger.MarkTaken(refKey);
        if (mine.ItemKey is { } item)
        {
            items.Add(item, 1);
            items.Report(item, 1);
        }
        return true;
    }
}
