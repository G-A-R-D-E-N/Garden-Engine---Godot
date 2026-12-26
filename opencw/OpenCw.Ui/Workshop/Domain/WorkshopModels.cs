namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

public sealed record WorkshopMaterial(string Id, string Name, int Needed);

public sealed record WorkshopPerk(string Name, int Rank, bool Met);

public sealed record WorkshopOutput(int Food = 0, int Water = 0, int Power = 0, int Safety = 0, int Happiness = 0);

public readonly record struct Fo4BoundsConversion(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);

public static class WorkshopObnd
{
    public static Fo4BoundsConversion ToGodot(RecordBounds? bounds, double scale)
    {
        if (bounds is not { } box || !double.IsFinite(scale) || scale <= 0) return default;
        if (!double.IsFinite(box.MinX) || !double.IsFinite(box.MaxX)
            || !double.IsFinite(box.MinY) || !double.IsFinite(box.MaxY)
            || !double.IsFinite(box.MinZ) || !double.IsFinite(box.MaxZ))
            return default;
        var minX = Math.Min(box.MinX, box.MaxX);
        var maxX = Math.Max(box.MinX, box.MaxX);
        var minFo4Y = Math.Min(box.MinY, box.MaxY);
        var maxFo4Y = Math.Max(box.MinY, box.MaxY);
        var minZ = Math.Min(box.MinZ, box.MaxZ);
        var maxZ = Math.Max(box.MinZ, box.MaxZ);
        return new Fo4BoundsConversion(minX * scale, minZ * scale, -maxFo4Y * scale, maxX * scale, maxZ * scale, -minFo4Y * scale);
    }

    public static bool InRange(double value, double distance) =>
        double.IsFinite(value) && double.IsFinite(distance) && distance > 0 && Math.Abs(value) <= distance;
}

public sealed record WorkshopItem(string Id, string Name)
{
    public string Description { get; init; } = string.Empty;

    public IReadOnlyList<WorkshopMaterial> Materials { get; init; } = Array.Empty<WorkshopMaterial>();

    public IReadOnlyList<WorkshopPerk> Perks { get; init; } = Array.Empty<WorkshopPerk>();

    public bool RequiresWorker { get; init; }

    public int PowerRequired { get; init; }

    public bool PowerDemandUnknown { get; init; }

    public WorkshopOutput Produces { get; init; } = new();

    public bool IsNew { get; init; }

    public RecordBounds? Bounds { get; init; }
}

public sealed record WorkshopNode(string Id, string Name)
{
    public IReadOnlyList<WorkshopNode> Children { get; init; } = Array.Empty<WorkshopNode>();

    public WorkshopItem? Item { get; init; }

    public bool IsCategory => Item is null;

    public static WorkshopNode Category(string id, string name, params WorkshopNode[] children) =>
        new(id, name) { Children = children };

    public static WorkshopNode Leaf(WorkshopItem item) => new(item.Id, item.Name) { Item = item };
}

public enum WorkshopItemStatus
{
    Available,
    LackingMaterials,
    PerkRequired,
    BudgetFull,
}

public enum WorkshopAim
{
    Browsing,
    Ghost,
    Holding,
    TargetObject,
    TargetSettler,
    WireHeld,
}

public enum PlacementStatus
{
    Valid,
    OutsideArea,
    Blocked,
    Unsupported,
    NeedsTerrain,
    NeedsWater,
    WireTooLong,
    WireDuplicate,
    BudgetFull,
}

public enum SettlementStat
{
    People,
    Food,
    Water,
    Power,
    Defense,
    Beds,
    Happiness,
}

public sealed record WorkshopSettlement
{
    public IReadOnlyDictionary<SettlementStat, int> Values { get; init; } = new Dictionary<SettlementStat, int>();

    public IReadOnlySet<SettlementStat> Alerts { get; init; } = new HashSet<SettlementStat>();

    public int HappinessTrend { get; init; }

    public double BuildSize { get; init; }

    public bool ReadoutVisible { get; init; } = true;
}

public sealed record WorkshopTarget(string Id, string Name)
{
    public bool Selectable { get; init; }

    public bool Storable { get; init; }

    public bool Scrappable { get; init; }

    public bool ScrapBlocked { get; init; }

    public bool Repairable { get; init; }

    public bool RepairBlocked { get; init; }

    public bool PowerConnectable { get; init; }

    public bool Powered { get; init; }

    public bool RepairAffordable { get; init; }

    public IReadOnlyList<WorkshopMaterial> Yield { get; init; } = Array.Empty<WorkshopMaterial>();

    public IReadOnlyList<WorkshopMaterial> RepairCost { get; init; } = Array.Empty<WorkshopMaterial>();
}

public sealed record WorkshopSettlerCard(string Id, string Name)
{
    public string JobText { get; init; } = string.Empty;

    public string HomeId { get; init; } = string.Empty;

    public string HomeName { get; init; } = string.Empty;

    public bool CanCommand { get; init; }

    public bool CanMove { get; init; }

    public bool CanCaravan { get; init; }

    public string CommandReason { get; init; } = string.Empty;

    public string MoveReason { get; init; } = string.Empty;

    public string CaravanReason { get; init; } = string.Empty;
}

public abstract record WorkshopIntent;

public sealed record GhostRequested(string ItemId) : WorkshopIntent;

public sealed record GhostCleared : WorkshopIntent;

public sealed record PlaceRequested : WorkshopIntent;

public sealed record CancelRequested : WorkshopIntent;

public sealed record MoveRequested(string ObjectId) : WorkshopIntent;

public sealed record StoreRequested(string ObjectId) : WorkshopIntent;

public sealed record ScrapRequested(string ObjectId) : WorkshopIntent;

public sealed record RepairRequested(string ObjectId) : WorkshopIntent;

public sealed record WireRequested(string ObjectId) : WorkshopIntent;

public sealed record WireTargetRequested(string ObjectId) : WorkshopIntent;

public sealed record SwitchToggled(string ObjectId) : WorkshopIntent;

public sealed record SwitchSet(string ObjectId, bool On) : WorkshopIntent;

public sealed record PowerPulse(string ObjectId) : WorkshopIntent;

public sealed record TrackRequested(string ItemId, bool Tracked) : WorkshopIntent;

public sealed record SettlerCommandRequested(string SettlerId) : WorkshopIntent;
}
