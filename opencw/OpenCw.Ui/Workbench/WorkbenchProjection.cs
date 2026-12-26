using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

internal sealed record WorkbenchProjectionState(
    IWorkbenchRecipes Recipes,
    WorkbenchView View,
    string Verb)
{
    public string TargetId { get; init; } = string.Empty;

    public string SlotId { get; init; } = string.Empty;

    public string OptionId { get; init; } = string.Empty;

    public int RowCount { get; init; }

    public string? SelectedKey { get; init; }

    public int SelectedIndex { get; init; }

    public int ScrollTop { get; init; }

    public bool CanRenameSelected { get; init; }

    public bool CanScrapSelected { get; init; }

    public bool CanTagMissingSelected { get; init; }

    public ScrapPreview? Scrap { get; init; }
}

internal static class WorkbenchProjection
{
    private static readonly Dictionary<WorkbenchOptionState, string> StateWords = new()
    {
        [WorkbenchOptionState.Installed] = "Installed",
        [WorkbenchOptionState.LackingMaterials] = "Lacking materials",
        [WorkbenchOptionState.PerkRequired] = "Perk required",
        [WorkbenchOptionState.Unavailable] = "Unavailable",
    };

    private static readonly Dictionary<WorkbenchView, Func<WorkbenchProjectionState, IReadOnlyList<MenuHint>>> HintBuilders = new()
    {
        [WorkbenchView.Confirm] = s => new[] { new MenuHint(MenuInputAction.Accept, s.Verb), new MenuHint(MenuInputAction.Back, "Cancel") },
        [WorkbenchView.Targets] = TargetHints,
        [WorkbenchView.Options] = OptionHints,
    };

    private static readonly Dictionary<WorkbenchView, Action<WorkbenchProjectionState, List<MenuTextLine>>> DetailBuilders = new()
    {
        [WorkbenchView.Targets] = AddTargetDetail,
        [WorkbenchView.Slots] = AddSlotDetail,
        [WorkbenchView.Options] = (s, lines) => AddOption(s, lines, s.SelectedKey ?? string.Empty),
    };

    private static readonly Dictionary<WorkbenchView, Func<WorkbenchProjectionState, IEnumerable<BenchRow>>> RowBuilders = new()
    {
        [WorkbenchView.Targets] = s => s.Recipes.Targets.Select(t => new BenchRow(t.Id, t.Name)),
        [WorkbenchView.Slots] = s => s.Recipes.SlotsOf(s.TargetId).Select(slot => new BenchRow(slot.Id, slot.Name)),
    };

    internal static string StateWord(WorkbenchOptionState state) =>
        StateWords.GetValueOrDefault(state, string.Empty);

    internal static string BuildHeader(WorkbenchProjectionState state)
    {
        if (state.Scrap is not null) return Find(state.Recipes.Targets.Select(t => (t.Id, t.Name)), state.TargetId);
        var parts = new List<string>();
        if (state.View >= WorkbenchView.Slots)
            parts.Add(Find(state.Recipes.Targets.Select(t => (t.Id, t.Name)), state.TargetId));
        if (state.View >= WorkbenchView.Options)
            parts.Add(Find(state.Recipes.SlotsOf(state.TargetId).Select(s => (s.Id, s.Name)), state.SlotId));
        if (state.View >= WorkbenchView.Confirm)
            parts.Add(Find(state.Recipes.OptionsOf(state.TargetId, state.SlotId).Select(o => (o.Id, o.Name)), state.OptionId));
        return string.Join(" > ", parts);
    }

    internal static IReadOnlyList<MenuHint> BuildHints(WorkbenchProjectionState state) =>
        HintBuilders.TryGetValue(state.View, out var build)
            ? build(state)
            : new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Back, "Back") };

    internal static List<BenchRow> BuildRows(WorkbenchProjectionState state)
    {
        var rows = RowBuilders.TryGetValue(state.View, out var build)
            ? build(state)
            : state.Recipes.OptionsOf(state.TargetId, state.SlotId).Select(o => new BenchRow(o.Id, TextOf(state, o)));
        return rows.ToList();
    }

    internal static List<MenuTextLine> BuildDetailLines(WorkbenchProjectionState state, string emptyText)
    {
        var lines = new List<MenuTextLine>();
        if (state.RowCount == 0 && state.View != WorkbenchView.Confirm)
        {
            lines.Add(new MenuTextLine(emptyText, LineTone.Muted));
            return lines;
        }
        if (state.Scrap is { } scrap)
        {
            lines.Add(new MenuTextLine(scrap.Question, LineTone.Heading));
            lines.AddRange(scrap.Yield.Select(part => new MenuTextLine(part.Name + " " + part.Needed)));
        }
        else if (DetailBuilders.TryGetValue(state.View, out var build))
            build(state, lines);
        else
        {
            lines.Add(new MenuTextLine(
                state.Verb + " " + Find(state.Recipes.OptionsOf(state.TargetId, state.SlotId).Select(o => (o.Id, o.Name)), state.OptionId) + "?",
                LineTone.Heading));
            AddRequirements(state, lines, state.OptionId);
        }
        return lines;
    }

    internal static BenchArtState BuildArtState(WorkbenchProjectionState state)
    {
        if (state.Scrap is { } scrap) return ScrapArtState(state, scrap);
        var targetId = state.View == WorkbenchView.Targets ? state.SelectedKey ?? string.Empty : state.TargetId;
        var target = state.Recipes.Targets.FirstOrDefault(t => t.Id == targetId);
        var slots = target is not null ? state.Recipes.SlotsOf(targetId) : Array.Empty<WorkbenchSlot>();
        var item = target?.Name ?? string.Empty;
        var legendary = target?.LegendaryDescription ?? string.Empty;
        var optionId = state.View == WorkbenchView.Options ? state.SelectedKey ?? string.Empty : state.OptionId;
        if (state.View == WorkbenchView.Targets)
        {
            return new BenchArtState(state.View, item,
                new BenchArtColumn(state.Recipes.Targets.Select(t => new BenchArtRow(t.Name)).ToList(), state.SelectedIndex, state.ScrollTop),
                new BenchArtColumn(slots.Where(s => s.Current.Length > 0).Select(s => new BenchArtRow(s.Current)).ToList()),
                Array.Empty<BenchNeed>())
            {
                CardEntries = state.Recipes.CardEntriesOf(targetId),
                Legendary = legendary,
            };
        }
        if (state.View == WorkbenchView.Slots)
        {
            return new BenchArtState(state.View, item,
                new BenchArtColumn(slots.Select(s => new BenchArtRow(s.Name)).ToList(), state.SelectedIndex, state.ScrollTop),
                new BenchArtColumn(OptionRows(state.Recipes, targetId, state.SelectedKey ?? string.Empty)),
                Array.Empty<BenchNeed>())
            {
                CardEntries = state.Recipes.CardEntriesOf(targetId, state.SelectedKey ?? string.Empty),
                Legendary = legendary,
            };
        }
        var perks = OptionPerks(state, optionId);
        return new BenchArtState(state.View, item,
            new BenchArtColumn(OptionRows(state.Recipes, state.TargetId, state.SlotId),
                state.View == WorkbenchView.Options ? state.SelectedIndex : OptionIndex(state),
                state.View == WorkbenchView.Options ? state.ScrollTop : 0),
            new BenchArtColumn(Array.Empty<BenchArtRow>()),
            Needs(state, optionId))
        {
            CardEntries = state.Recipes.CardEntriesOf(state.TargetId, state.SlotId, optionId),
            Perks = perks,
            Legendary = legendary,
        };
    }

    private static IReadOnlyList<WorkshopPerk> OptionPerks(WorkbenchProjectionState state, string optionId) =>
        optionId.Length == 0
            ? Array.Empty<WorkshopPerk>()
            : state.Recipes.OptionsOf(state.TargetId, state.SlotId).FirstOrDefault(o => o.Id == optionId)?.Perks ?? Array.Empty<WorkshopPerk>();

    private static BenchArtState ScrapArtState(WorkbenchProjectionState state, ScrapPreview scrap)
    {
        var targets = state.Recipes.Targets.ToList();
        var index = targets.FindIndex(t => t.Id == state.TargetId);
        return new BenchArtState(state.View, index < 0 ? string.Empty : targets[index].Name,
            new BenchArtColumn(targets.Select(t => new BenchArtRow(t.Name)).ToList(), index, 0),
            new BenchArtColumn(Array.Empty<BenchArtRow>()),
            scrap.Yield.Select(part => new BenchNeed(part.Name, part.Needed, part.Needed)).ToList())
        {
            Question = scrap.Question,
            CardEntries = state.Recipes.CardEntriesOf(state.TargetId),
        };
    }

    private static List<MenuHint> TargetHints(WorkbenchProjectionState state)
    {
        var hints = new List<MenuHint> { new(MenuInputAction.Accept, "Select") };
        if (state.CanRenameSelected) hints.Add(new MenuHint(MenuInputAction.Favourite, "Rename"));
        if (state.CanScrapSelected) hints.Add(new MenuHint(MenuInputAction.Compare, WorkbenchController.ScrapVerb));
        hints.Add(new MenuHint(MenuInputAction.Back, "Close"));
        return hints;
    }

    private static List<MenuHint> OptionHints(WorkbenchProjectionState state)
    {
        var hints = new List<MenuHint> { new(MenuInputAction.Accept, "Select") };
        if (state.CanTagMissingSelected) hints.Add(new MenuHint(MenuInputAction.Compare, "Tag for search"));
        hints.Add(new MenuHint(MenuInputAction.Back, "Back"));
        return hints;
    }

    private static List<BenchArtRow> OptionRows(IWorkbenchRecipes recipes, string targetId, string slotId) =>
        slotId.Length == 0
            ? new List<BenchArtRow>()
            : recipes.OptionsOf(targetId, slotId)
                .Select(o => new BenchArtRow(o.Name, recipes.StateOf(targetId, slotId, o.Id) is not (WorkbenchOptionState.Available or WorkbenchOptionState.Installed)))
                .ToList();

    private static int OptionIndex(WorkbenchProjectionState state) =>
        state.Recipes.OptionsOf(state.TargetId, state.SlotId).ToList().FindIndex(o => o.Id == state.OptionId);

    private static List<BenchNeed> Needs(WorkbenchProjectionState state, string optionId) =>
        optionId.Length == 0
            ? new List<BenchNeed>()
            : state.Recipes.Requirements(state.TargetId, state.SlotId, optionId)
                .Select(n => new BenchNeed(n.Name, state.Recipes.AvailableCount(n.Id), n.Needed, PipBoy.ComponentSearchTags.Current.IsTagged(n.Id), n.Id)).ToList();

    private static string Find(IEnumerable<(string Id, string Name)> items, string id)
    {
        foreach (var item in items)
            if (item.Id == id) return item.Name;
        return id;
    }

    private static string TextOf(WorkbenchProjectionState state, WorkbenchOption option)
    {
        var word = StateWord(state.Recipes.StateOf(state.TargetId, state.SlotId, option.Id));
        return word.Length > 0 ? option.Name + " - " + word : option.Name;
    }

    private static void AddTargetDetail(WorkbenchProjectionState state, List<MenuTextLine> lines)
    {
        if (state.Recipes.Targets.FirstOrDefault(t => t.Id == state.SelectedKey) is { Description.Length: > 0 } target)
            lines.Add(new MenuTextLine(target.Description));
    }

    private static void AddSlotDetail(WorkbenchProjectionState state, List<MenuTextLine> lines)
    {
        if (state.Recipes.SlotsOf(state.TargetId).FirstOrDefault(s => s.Id == state.SelectedKey) is { Current.Length: > 0 } slot)
            lines.Add(new MenuTextLine("Now: " + slot.Current));
    }

    private static void AddOption(WorkbenchProjectionState state, List<MenuTextLine> lines, string optionId)
    {
        var option = state.Recipes.OptionsOf(state.TargetId, state.SlotId).FirstOrDefault(o => o.Id == optionId);
        if (option is null) return;
        lines.Add(new MenuTextLine(option.Name, LineTone.Heading));
        var optionState = state.Recipes.StateOf(state.TargetId, state.SlotId, optionId);
        if (optionState != WorkbenchOptionState.Available) lines.Add(new MenuTextLine(StateWord(optionState), LineTone.Bad));
        if (option.Description.Length > 0) lines.Add(new MenuTextLine(option.Description));
        AddRequirements(state, lines, optionId);
    }

    private static void AddRequirements(WorkbenchProjectionState state, List<MenuTextLine> lines, string optionId)
    {
        var needs = state.Recipes.Requirements(state.TargetId, state.SlotId, optionId);
        if (needs.Count == 0) return;
        lines.Add(new MenuTextLine("Needs", LineTone.Heading));
        foreach (var need in needs)
        {
            var have = state.Recipes.AvailableCount(need.Id);
            var label = PipBoy.ComponentSearchTags.Current.IsTagged(need.Id) ? need.Name + PipBoy.ComponentSearchTags.TagGlyph : need.Name;
            lines.Add(new MenuTextLine(CountText.HaveNeed(label, have, need.Needed), have < need.Needed ? LineTone.Bad : LineTone.Normal));
        }
    }
}
