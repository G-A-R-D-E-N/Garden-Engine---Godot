namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public enum PipBoyTab
{
    Stats,
    Inventory,
    Data,
    Map,
    Radio,
}

public enum PipBoyPhase
{
    Closed,
    Opening,
    Open,
    Closing,
}

public abstract record PipBoyEvent;

public sealed record PipBoyPhaseChanged(PipBoyPhase Phase) : PipBoyEvent;

public sealed record PipBoyTabChanged(PipBoyTab From, PipBoyTab To) : PipBoyEvent;

public sealed record PipBoySearchHit(PipBoyTab Tab, string Key, string Title, string Detail);

public sealed record PipBoySearchGroup(PipBoyTab Tab, IReadOnlyList<PipBoySearchHit> Hits);

public sealed record PipBoySavedState(PipBoyTab Tab, IReadOnlyDictionary<PipBoyTab, string> Cursors);

public interface IPipBoyTabSource
{
    PipBoyTab Tab { get; }

    string? CurrentKey { get; }

    bool Select(string key);

    IReadOnlyList<PipBoySearchHit> Search(IReadOnlyList<string> tokens);
}

public interface IPipBoyJumpSource : IPipBoyTabSource
{
    bool Jump(string key);
}

public static class PipBoyTabNames
{
    public static string Label(PipBoyTab tab) => tab switch
    {
        PipBoyTab.Stats => "Stats",
        PipBoyTab.Inventory => "Items",
        PipBoyTab.Data => "Data",
        PipBoyTab.Map => "Map",
        PipBoyTab.Radio => "Radio",
        _ => tab.ToString(),
    };
}

public static class PipBoyTabPlan
{
    private static readonly PipBoyTab[] Samples =
        { PipBoyTab.Stats, PipBoyTab.Inventory, PipBoyTab.Data, PipBoyTab.Map, PipBoyTab.Radio };

    public static bool UseSamples(bool samplesEnabled, bool hasLiveStatus) => samplesEnabled && !hasLiveStatus;

    public static IReadOnlyList<PipBoyTab> Tabs(bool samples, bool hasInventory, bool hasQuestLog, bool hasRadio = false, bool hasMap = false, bool hasStats = false)
    {
        if (samples) return Samples;
        var tabs = new List<PipBoyTab>(5);
        if (hasStats) tabs.Add(PipBoyTab.Stats);
        if (hasInventory) tabs.Add(PipBoyTab.Inventory);
        if (hasQuestLog) tabs.Add(PipBoyTab.Data);
        if (hasMap || hasStats || hasInventory || hasQuestLog || hasRadio) tabs.Add(PipBoyTab.Map);
        if (hasRadio) tabs.Add(PipBoyTab.Radio);
        return tabs;
    }

    public static IReadOnlyList<PipBoyTab> Header(IEnumerable<PipBoyTab> built) =>
        Enum.GetValues<PipBoyTab>().Where(built.ToHashSet().Contains).ToArray();

    public static PipBoyTab? Start(IReadOnlyList<PipBoyTab> tabs) => tabs.Count > 0 ? tabs[0] : null;
}

public sealed record QuestObjective(string Id, string Text, bool Completed = false, bool Optional = false);

public sealed record Quest(string Id, string Name, string Group, string Description,
                           IReadOnlyList<QuestObjective> Objectives, bool Completed = false, int Recent = 0,
                           string? MapTarget = null)
{
    public string SearchText => string.Join(' ', new[] { Name, Group, Description }.Concat(Objectives.Select(o => o.Text)));
}

public sealed record Note(string Id, string Title, string Text, int Recent = 0);

public enum QuestStatusFilter
{
    Active,
    Completed,
    All,
}

public enum QuestSort
{
    Recent,
    Name,
    Group,
}

public enum DataPage
{
    Quests,
    Notes,
    Workshops,
    Statistics,
}

public enum QuestEventKind
{
    Track,
    Untrack,
}

public sealed record QuestEvent(QuestEventKind Kind, string QuestId);

public sealed record ShowOnMapResult(string TargetId, QuestEvent? Tracked);
}
