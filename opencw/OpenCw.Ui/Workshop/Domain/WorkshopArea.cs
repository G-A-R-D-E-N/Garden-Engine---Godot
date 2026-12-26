namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

public interface IWorkshopCatalog
{
    IReadOnlyList<WorkshopNode> Roots { get; }

    bool FreeBuild { get; }

    int AvailableCount(string materialId);

    int BuildableCount(string itemId);

    WorkshopItemStatus StatusOf(string itemId);

    double AmountSpent => 0.0;

    double AmountLimit => 0.0;

    double AmountOf(string itemId) => 0.0;

    double UsedAmount => 0.0;

    double DrawFill(string? itemId) => 0.0;

    IReadOnlyList<WorkshopMaterial>? RepairCost(string baseKey, double? multiplier) => null;

    int StoredCount(string itemId) => 0;

    bool IsTagged(string materialId) => false;

    void SetTagged(string materialId, bool tagged) { }

    bool Places(string baseKey, bool built) => true;

    Action? TakeStored(string itemId) => null;
}

public interface ISettlementProvider
{
    event Action? Changed;

    IReadOnlyList<SettlementInfo> Settlements { get; }

    IReadOnlyList<SettlementInfo> Destinations { get; }

    IReadOnlyList<SettlerInfo> Settlers { get; }

    IReadOnlyList<RouteInfo> Routes { get; }

    SettlementSurplus SurplusFor(string settlementId);

    IReadOnlyList<JobTarget> ListJobTargets(string settlerId);

    ActionResult MoveHome(string settlerId, string settlementId);

    ActionResult AssignCaravan(string settlerId, string settlementId);

    ActionResult AssignJob(string settlerId, string objectId);

    ActionResult Unassign(string settlerId);

    ActionResult UnassignBed(string settlerId);

    ActionResult RemoveRoute(string routeId);
}

public enum AreaShape
{
    Box,
    Sphere,
    Ellipsoid,
}

public static class WorkshopArea
{
    public const double FallbackRadiusFo4Units = 5000.0;

    private delegate bool VolumeTest(double halfX, double halfY, double halfZ, double x, double y, double z);

    private static readonly Dictionary<AreaShape, VolumeTest> Tests = new()
    {
        [AreaShape.Box] = InBox,
        [AreaShape.Sphere] = InSphere,
        [AreaShape.Ellipsoid] = InEllipsoid,
    };

    public static bool InVolume(AreaShape shape, double halfX, double halfY, double halfZ, double x, double y, double z) =>
        Tests.GetValueOrDefault(shape, InBox)(halfX, halfY, halfZ, x, y, z);

    private static bool InBox(double halfX, double halfY, double halfZ, double x, double y, double z) =>
        Math.Abs(x) <= halfX && Math.Abs(y) <= halfY && Math.Abs(z) <= halfZ;

    private static bool InSphere(double halfX, double halfY, double halfZ, double x, double y, double z) =>
        halfX >= 0 && double.IsFinite(halfX) && x * x + y * y + z * z <= halfX * halfX;

    private static bool InEllipsoid(double halfX, double halfY, double halfZ, double x, double y, double z) =>
        halfX > 0 && halfY > 0 && halfZ > 0
        && x * x / (halfX * halfX) + y * y / (halfY * halfY) + z * z / (halfZ * halfZ) <= 1.0;
}
}
