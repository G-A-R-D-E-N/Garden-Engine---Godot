namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;

internal static class WorkshopBuildDetails
{
    private static readonly Dictionary<WorkshopBuildPanelKind, Action<List<MenuTextLine>, WorkshopTarget?, IWorkshopCatalog, WorkshopBuildPanelKind>> PanelBuilders = new()
    {
        [WorkshopBuildPanelKind.Store] = AddStorePanel,
        [WorkshopBuildPanelKind.Scrap] = AddScrapPanel,
        [WorkshopBuildPanelKind.Repair] = AddRepairPanel,
        [WorkshopBuildPanelKind.RepairInfo] = AddRepairPanel,
    };

    internal static void AddPanel(List<MenuTextLine> lines, WorkshopBuildPanelKind panel, WorkshopTarget? target, IWorkshopCatalog catalog)
    {
        if (PanelBuilders.TryGetValue(panel, out var handler)) handler(lines, target, catalog, panel);
    }

    internal static void AddNode(List<MenuTextLine> lines, WorkshopNode node, IWorkshopCatalog catalog)
    {
        if (node.Item is not { } item)
        {
            lines.Add(new MenuTextLine(node.Name, LineTone.Heading));
            lines.Add(new MenuTextLine(node.Children.Count(WorkshopBuildText.Valid).ToString(CultureInfo.InvariantCulture) + " entries", LineTone.Muted));
            return;
        }
        lines.Add(new MenuTextLine(item.Name, LineTone.Heading));
        var status = catalog.StatusOf(item.Id);
        if (status != WorkshopItemStatus.Available)
            lines.Add(new MenuTextLine("Status: " + WorkshopBuildText.StatusWord(status), LineTone.Bad));
        if (item.Description.Length > 0) lines.Add(new MenuTextLine(item.Description));
        var power = PowerLine(item);
        if (item.Materials.Count > 0 || power is not null || item.RequiresWorker)
            lines.Add(new MenuTextLine("Needs", LineTone.Heading));
        foreach (var material in item.Materials) lines.Add(MaterialLine(material, catalog));
        if (item.Materials.Count > 0) lines.Add(new MenuTextLine(WorkshopBuildText.PoolText, LineTone.Muted));
        if (power is not null) lines.Add(power);
        if (item.RequiresWorker) lines.Add(new MenuTextLine("Needs a worker"));
        var produced = Produced(item.Produces);
        if (produced.Count > 0)
        {
            lines.Add(new MenuTextLine("Produces", LineTone.Heading));
            lines.AddRange(produced.Select(text => new MenuTextLine(text)));
        }
        if (item.Perks.Count > 0)
        {
            lines.Add(new MenuTextLine("Perks", LineTone.Heading));
            foreach (var perk in item.Perks)
                lines.Add(new MenuTextLine(perk.Name + (perk.Rank > 0 ? ", rank " + perk.Rank.ToString(CultureInfo.InvariantCulture) : "") + " - "
                    + (perk.Met ? "met" : "locked"), perk.Met ? LineTone.Good : LineTone.Bad));
        }
        var stored = catalog.StoredCount(item.Id);
        if (stored > 0)
            lines.Add(new MenuTextLine("Stored: " + stored.ToString(CultureInfo.InvariantCulture)));
    }

    private static MenuTextLine? PowerLine(WorkshopItem item) =>
        item.PowerRequired > 0 ? new MenuTextLine("Power: " + item.PowerRequired.ToString(CultureInfo.InvariantCulture))
        : item.PowerDemandUnknown ? new MenuTextLine("Power: unknown", LineTone.Muted)
        : null;

    internal static MenuTextLine MaterialLine(WorkshopMaterial material, IWorkshopCatalog catalog)
    {
        if (catalog.FreeBuild)
            return new MenuTextLine(material.Name + " Unlimited/" + CountText.Short(material.Needed));
        var have = catalog.AvailableCount(material.Id);
        return new MenuTextLine(CountText.HaveNeed(material.Name, have, material.Needed),
            have < material.Needed ? LineTone.Bad : LineTone.Normal);
    }

    internal static void AddTarget(List<MenuTextLine> lines, WorkshopTarget target)
    {
        lines.Add(new MenuTextLine(target.Name, LineTone.Heading));
        if (target.Selectable) lines.Add(new MenuTextLine("Can be moved"));
        if (target.Storable) lines.Add(new MenuTextLine("Can be stored"));
        if (target.Scrappable)
            lines.Add(target.ScrapBlocked ? new MenuTextLine("Can't be scrapped right now", LineTone.Bad) : new MenuTextLine("Can be scrapped"));
        if (target.Repairable)
            lines.Add(target.RepairBlocked ? new MenuTextLine("Can't be repaired right now", LineTone.Bad) : new MenuTextLine("Can be repaired"));
        if (target.PowerConnectable) lines.Add(new MenuTextLine(target.Powered ? "Powered" : "Can take a wire"));
    }

    internal static void AddSettler(List<MenuTextLine> lines, WorkshopSettlerCard settler)
    {
        lines.Add(new MenuTextLine(settler.Name, LineTone.Heading));
        if (settler.JobText.Length > 0) lines.Add(new MenuTextLine("Job: " + settler.JobText));
        if (settler.HomeName.Length > 0) lines.Add(new MenuTextLine("Home: " + settler.HomeName));
    }

    internal static void AddStrip(List<MenuTextLine> lines, IWorkshopWorld world)
    {
        if (world.Settlement is not { ReadoutVisible: true } strip) return;
        lines.Add(new MenuTextLine("Settlement", LineTone.Heading));
        foreach (var stat in Enum.GetValues<SettlementStat>())
        {
            var shown = strip.Values.TryGetValue(stat, out var value) ? Math.Clamp(value, 0, WorkshopBuildText.MaxStat).ToString(CultureInfo.InvariantCulture) : "--";
            var text = stat + ": " + shown;
            var alert = strip.Alerts.Contains(stat);
            if (alert) text += " alert";
            if (stat == SettlementStat.Happiness && strip.HappinessTrend != 0)
                text += strip.HappinessTrend > 0 ? " rising" : " falling";
            lines.Add(new MenuTextLine(text, alert ? LineTone.Bad : LineTone.Normal));
        }
        if (world.Options?.UnlimitedBuildLimit == true)
        {
            lines.Add(new MenuTextLine("Build size: Unlimited", LineTone.Normal));
            return;
        }
        var size = double.IsFinite(strip.BuildSize) ? Math.Clamp(strip.BuildSize, 0.0, 1.0) : 0.0;
        var meter = "Build size: " + ((int)Math.Round(size * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        if (size >= 1.0) meter += " Full";
        else if (size >= WorkshopBuildText.NearlyFull) meter += " Nearly full";
        lines.Add(new MenuTextLine(meter, size >= WorkshopBuildText.NearlyFull ? LineTone.Bad : LineTone.Normal));
    }

    private static List<string> Produced(WorkshopOutput output)
    {
        var produced = new List<string>();
        void Add(string label, int value) { if (value != 0) produced.Add(label + " " + value.ToString(CultureInfo.InvariantCulture)); }
        Add("Food", output.Food);
        Add("Water", output.Water);
        Add("Power", output.Power);
        if (output.Safety > 0) Add("Defense", output.Safety);
        else if (output.Safety < 0) produced.Add("Reduces defense");
        Add("Happiness", output.Happiness);
        return produced;
    }

    private static void AddStorePanel(List<MenuTextLine> lines, WorkshopTarget? target, IWorkshopCatalog catalog, WorkshopBuildPanelKind panel) =>
        lines.Add(new MenuTextLine("Keep " + (target?.Name ?? string.Empty) + " in storage?", LineTone.Heading));

    private static void AddScrapPanel(List<MenuTextLine> lines, WorkshopTarget? target, IWorkshopCatalog catalog, WorkshopBuildPanelKind panel)
    {
        lines.Add(new MenuTextLine("Break down " + (target?.Name ?? string.Empty) + " for parts?", LineTone.Heading));
        if (target is { Yield.Count: > 0 })
        {
            lines.Add(new MenuTextLine("You receive", LineTone.Heading));
            foreach (var part in target.Yield)
                lines.Add(new MenuTextLine(part.Name + " x " + part.Needed.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private static void AddRepairPanel(List<MenuTextLine> lines, WorkshopTarget? target, IWorkshopCatalog catalog, WorkshopBuildPanelKind panel)
    {
        var name = target?.Name ?? string.Empty;
        lines.Add(new MenuTextLine(
            panel == WorkshopBuildPanelKind.Repair ? "Restore " + name + "? Cost:" : "Restore " + name + "?", LineTone.Heading));
        if (panel == WorkshopBuildPanelKind.RepairInfo)
            lines.Add(new MenuTextLine("You don't have the materials.", LineTone.Bad));
        if (target is not null)
            foreach (var cost in target.RepairCost) lines.Add(MaterialLine(cost, catalog));
    }
}
}
