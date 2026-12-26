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
                           IReadOnlyList<QuestObjective> Objectives, bool Completed = false, int Recent = 0)
{
    public string? MapTarget { get; init; }

    public bool Tracked { get; init; }

    public string SearchText => string.Join(' ', new[] { Name, Group, Description }.Concat(Objectives.Select(o => o.Text)));
}

public sealed record Note(string Id, string Title, string Text, int Recent = 0, PipBoyHolotape? Holotape = null)
{
    public bool IsHolotape => Holotape is not null;
}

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

public enum StatusSubTab
{
    Status,
    Special,
    Perks,
}

public enum AidKind
{
    Stimpak,
    RadAway,
}

public sealed record DamageTotal(string Kind, double Value);

public sealed record AidSupply(string Name, int Count);

public sealed record SpecialEntry(string Id, string Name, double Value, double Modifier = 0, string Description = "");

public sealed record OwnedPerk(string Id, string Name, int Rank, IReadOnlyList<string> RankDescriptions);

public sealed record EffectLine(string Name, double Value, bool Percent = false, double Duration = 0,
                                bool CustomDescription = false);

public sealed record EffectSource(int Group, string Name, IReadOnlyList<EffectLine> Lines);

public sealed record StatusRow(string Key, string Label, string Value);

public sealed record ConditionRow(string Key, string Label, double Fraction, double PendingFraction, string Text, bool Crippled);

public sealed record AidAction(AidKind Kind, string Label, bool Enabled);

public sealed record EffectEntryView(string Source, IReadOnlyList<string> Lines);

public sealed record EffectGroupView(int Group, IReadOnlyList<EffectEntryView> Entries);

public sealed record StatEntry(string Key, string Label, string Value, string Category = "");
}
