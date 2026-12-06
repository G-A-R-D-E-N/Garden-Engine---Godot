namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

public sealed class WorkshopSession(
    IWorkshopCatalog catalog, ComponentPool pool, Func<string, PlacementStatus> check, Func<string, bool> place,
    Func<WorkshopTarget?>? aimed = null, Func<string, bool>? scrap = null, Action<string>? undo = null,
    Func<WorkshopSettlerCard?>? aimedSettler = null) : IWorkshopWorld
{
    private static readonly IReadOnlyDictionary<Type, Action<WorkshopSession, WorkshopIntent>> IntentHandlers =
        new Dictionary<Type, Action<WorkshopSession, WorkshopIntent>>
        {
            [typeof(GhostRequested)] = (session, intent) => session._ghost = ((GhostRequested)intent).ItemId,
            [typeof(GhostCleared)] = (session, _) => session._ghost = null,
            [typeof(CancelRequested)] = (session, _) => session._ghost = null,
            [typeof(PlaceRequested)] = (session, _) => session.PlaceGhost(),
            [typeof(ScrapRequested)] = (session, intent) => session.TryScrap(((ScrapRequested)intent).ObjectId),
        };

    private const string WorkbenchPrefix = "WorkshopWorkbench";

    private readonly Dictionary<string, WorkshopItem> _items = Flatten(catalog.Roots).ToDictionary(item => item.Id, StringComparer.Ordinal);
    private string? _ghost;

    public int PlacedCount { get; private set; }

    public int ScrappedCount { get; private set; }

    public event Action<string>? Placed;

    public event Action<string>? Scrapped;

    public WorkshopAim Aim => _ghost is not null ? WorkshopAim.Ghost : Target is not null ? WorkshopAim.TargetObject
        : Settler is not null ? WorkshopAim.TargetSettler : WorkshopAim.Browsing;

    public PlacementStatus Placement => _ghost is { } id ? check(id) : PlacementStatus.Valid;

    public WorkshopTarget? Target => aimed?.Invoke();

    public WorkshopSettlerCard? Settler => aimedSettler?.Invoke();

    public bool OutsideBuildArea => false;

    public WorkshopSettlement? Settlement => null;

    public static bool IsWorkshopBench(IRecordReader reader, string baseKey) =>
        reader.Signature(baseKey) == "CONT" && reader.EditorId(baseKey)?.StartsWith(WorkbenchPrefix, StringComparison.Ordinal) == true;

    public void Follow(WorkshopIntent intent)
    {
        if (intent is not null && IntentHandlers.TryGetValue(intent.GetType(), out var handler)) handler(this, intent);
    }

    private void PlaceGhost()
    {
        if (_ghost is { } id && Placement == PlacementStatus.Valid) TryPlace(id);
    }

    private void TryPlace(string id)
    {
        if (catalog.StatusOf(id) != WorkshopItemStatus.Available || !_items.TryGetValue(id, out var item)) return;
        var restore = pool.Checkpoint();
        var placed = false;
        try
        {
            if (!catalog.FreeBuild && !pool.Consume(item.Materials)) return;
            if (!place(id))
            {
                restore();
                return;
            }
            placed = true;
            PlacedCount++;
            Placed?.Invoke(id);
        }
        catch
        {
            restore();
            if (placed)
            {
                PlacedCount--;
                try { undo?.Invoke(id); }
                catch (Exception undoError) { Trace.WriteLine($"Workshop undo failed for {id}: {undoError.Message}"); }
            }
            throw;
        }
    }

    private void TryScrap(string targetId)
    {
        if (scrap is null || Target is not { Scrappable: true, ScrapBlocked: false } target || target.Id != targetId) return;
        if (pool.PlanCredit(target.Yield) is not { } rewards) return;
        var restore = pool.Checkpoint();
        bool removed;
        try
        {
            pool.Pay(rewards);
            removed = scrap(targetId);
        }
        catch
        {
            restore();
            throw;
        }
        if (!removed)
        {
            restore();
            return;
        }
        ScrappedCount++;
        Scrapped?.Invoke(targetId);
    }

    private static IEnumerable<WorkshopItem> Flatten(IEnumerable<WorkshopNode> nodes) =>
        nodes.SelectMany(node => node.Item is { } item ? new[] { item } : Flatten(node.Children));
}
}
