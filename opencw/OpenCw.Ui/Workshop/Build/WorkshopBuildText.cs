namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal enum WorkshopBuildPanelKind
{
    None,
    Store,
    Scrap,
    Repair,
    RepairInfo,
}

internal static class WorkshopBuildText
{
    internal const double AutoExitSeconds = 5.0;
    internal const double NearlyFull = 0.9;
    internal const int MaxStat = 999;
    internal const string EmptyText = "Nothing to build here.";
    internal const string PoolText = "Counted from workshop stores, linked settlements and what you carry.";
    internal const string LimitText = "Build limit reached.";
    internal const string ScrapFailedText = "That could not be scrapped.";
    internal const string PlaceFailedText = "That could not be built.";

    private static readonly Dictionary<WorkshopItemStatus, string> StatusWords = new()
    {
        [WorkshopItemStatus.LackingMaterials] = "Lacking materials",
        [WorkshopItemStatus.PerkRequired] = "Perk required",
        [WorkshopItemStatus.BudgetFull] = "Budget full",
    };

    private static readonly Dictionary<PlacementStatus, string> PlacementTexts = new()
    {
        [PlacementStatus.OutsideArea] = "This spot is outside your build area.",
        [PlacementStatus.Blocked] = "Something blocks this spot.",
        [PlacementStatus.Unsupported] = "This needs something to rest on.",
        [PlacementStatus.NeedsTerrain] = "This only fits on open ground.",
        [PlacementStatus.NeedsWater] = "This only fits in water.",
        [PlacementStatus.WireTooLong] = "That run is too long.",
        [PlacementStatus.WireDuplicate] = "These two are already linked.",
        [PlacementStatus.BudgetFull] = "Build limit reached.",
    };

    private static readonly Dictionary<WorkshopItemStatus, string> StatusSentences = new()
    {
        [WorkshopItemStatus.LackingMaterials] = "You don't have the materials for that.",
        [WorkshopItemStatus.PerkRequired] = "You need a perk to build that.",
        [WorkshopItemStatus.BudgetFull] = LimitText,
    };

    internal static string StatusWord(WorkshopItemStatus status) => StatusWords.GetValueOrDefault(status, string.Empty);

    internal static string PlacementText(PlacementStatus status) => PlacementTexts.GetValueOrDefault(status, string.Empty);

    internal static string StatusSentence(WorkshopItemStatus status) => StatusSentences.GetValueOrDefault(status, string.Empty);

    internal static string Or(string text, string fallback) => text.Length > 0 ? text : fallback;

    internal static bool Valid(WorkshopNode? node) =>
        node is not null && !string.IsNullOrWhiteSpace(node.Id) && !string.IsNullOrWhiteSpace(node.Name);

    internal static bool IsShort(IWorkshopCatalog catalog, WorkshopItem item) =>
        !catalog.FreeBuild && item.Materials.Any(material => catalog.AvailableCount(material.Id) < material.Needed);

    internal static string TextOf(IWorkshopCatalog catalog, WorkshopNode node)
    {
        if (node.Item is null) return node.Name + " (" + node.Children.Count(Valid).ToString(CultureInfo.InvariantCulture) + ")";
        var text = node.Name;
        if (catalog.FreeBuild) text += " free";
        else
        {
            var count = catalog.BuildableCount(node.Id);
            if (count > 0) text += " x " + count.ToString(CultureInfo.InvariantCulture);
        }
        if (node.Item.IsNew) text += " NEW";
        var word = StatusWord(catalog.StatusOf(node.Id));
        return word.Length > 0 ? text + " - " + word : text;
    }

    internal static bool FindPath(IReadOnlyList<WorkshopNode> nodes, string id, List<WorkshopNode> path)
    {
        foreach (var node in nodes.Where(Valid))
        {
            if (node.Id == id) return true;
            if (node.Item is not null) continue;
            path.Add(node);
            if (FindPath(node.Children, id, path)) return true;
            path.RemoveAt(path.Count - 1);
        }
        return false;
    }

    internal static string BuildSignature(IWorkshopWorld world)
    {
        var strip = world.Settlement;
        var stripText = strip is null
            ? string.Empty
            : string.Join(',', Enum.GetValues<SettlementStat>()
                  .Select(stat => strip.Values.TryGetValue(stat, out var value) ? value.ToString(CultureInfo.InvariantCulture) : "-"))
              + "|" + string.Join(',', strip.Alerts.OrderBy(stat => stat))
              + "|" + strip.HappinessTrend.ToString(CultureInfo.InvariantCulture)
              + "|" + strip.BuildSize.ToString("R", CultureInfo.InvariantCulture)
              + "|" + strip.ReadoutVisible;
        return world.Aim + "|" + world.Placement + "|" + world.Target?.Id + "|" + world.Settler?.Id
            + "|" + world.OutsideBuildArea + "|" + stripText;
    }
}
}
