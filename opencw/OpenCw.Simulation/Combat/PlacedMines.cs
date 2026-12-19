using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Combat;

public sealed record PlacedMine(ProjectileInfo Projectile, string? ItemKey, string? Name);

public static class PlacedMines
{
    public static PlacedMine? Read(IRecordReader reader, string baseKey)
    {
        if (ProjectileRecords.ReadThrowable(reader, baseKey) is not { IsMine: true, TriggerRadius: > 0 } info
            || string.IsNullOrEmpty(info.ExplosionKey)) return null;
        var item = RecordRows.Link(reader, baseKey, "PROJ\\DefaultWeaponSource") is { } weapon && reader.Signature(weapon) == "WEAP" ? weapon : null;
        return new PlacedMine(info, item, reader.Name(baseKey) ?? (item is null ? null : reader.Name(item)));
    }

    public static bool Trip(PlacedMine mine, string refKey, ContainerLedger ledger, double playerDistance)
    {
        if (ledger.IsTaken(refKey)
            || !new ProximityMineState(new ProximityMineConfig(0, mine.Projectile.TriggerRadius)).Advance(0, playerDistance)) return false;
        ledger.MarkTaken(refKey);
        return true;
    }

    public static bool Disarm(PlacedMine mine, string refKey, ContainerLedger ledger, PlayerItems items)
    {
        if (ledger.IsTaken(refKey)) return false;
        ledger.MarkTaken(refKey);
        if (mine.ItemKey is { } item) items.Add(item, 1);
        return true;
    }
}
