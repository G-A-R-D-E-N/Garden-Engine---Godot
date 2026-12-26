#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenCommonwealth.Studio;

public enum StudioWorkspaceId
{
    LevelDesign,
    GardenMods,
    FormsAndData,
    QuestAndNarrative,
    Scripting,
    Worldbuilding,
    AssetsAndPackaging,
}

public sealed record StudioWorkspaceSpec(
    StudioWorkspaceId Id,
    string Label,
    string ShortLabel,
    string IconName,
    string FallbackEditorIcon,
    StudioCategory Category,
    string Description,
    string PreferredMainScreen);

public sealed class StudioPanelDescriptor
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string IconName { get; init; } = "studio";
    public string FallbackEditorIcon { get; init; } = "Panels2";
    public StudioCategory Category { get; init; } = StudioCategory.RecordsData;
    public EditorDock.DockSlot DefaultSlot { get; init; } = EditorDock.DockSlot.LeftUl;
    public StudioWorkspaceId[] Workspaces { get; init; } = [];
    public required Func<Control> Factory { get; init; }
    public bool ShowInAllWorkspaces { get; init; }
    public int Order { get; init; } = 100;
}

public sealed class StudioCommandEntry
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public StudioCategory Category { get; init; } = StudioCategory.RecordsData;
    public string Description { get; init; } = string.Empty;
    public string Shortcut { get; init; } = string.Empty;
    public string[] Keywords { get; init; } = [];
    public required Action Execute { get; init; }
}

public static class StudioWorkspacePresets
{
    public static readonly StudioWorkspaceSpec[] All =
    [
        new(
            StudioWorkspaceId.LevelDesign,
            "Level Design",
            "Level",
            "world",
            "Node3D",
            StudioCategory.World3D,
            "Place references, inspect interior cells, and edit 3D layouts.",
            "3D"),
        new(
            StudioWorkspaceId.GardenMods,
            "Garden Mods",
            "Mods",
            "assets",
            "PackedScene",
            StudioCategory.AssetsAudio,
            "Create native Garden mods, import Blender 3D assets, and export vanilla Fallout 4 .zip packages.",
            "Garden Studio"),
        new(
            StudioWorkspaceId.FormsAndData,
            "Forms & Data",
            "Forms",
            "records",
            "ResourcePreloader",
            StudioCategory.RecordsData,
            "Browse the Object Window, resolve conflicts, edit records, and manage plugins.",
            "Garden Studio"),
        new(
            StudioWorkspaceId.QuestAndNarrative,
            "Quest & Narrative",
            "Quest",
            "narrative",
            "Comments",
            StudioCategory.ScriptsUi,
            "Author quests, branching dialogue topics, and scene timelines.",
            "Garden Studio"),
        new(
            StudioWorkspaceId.Scripting,
            "Scripting",
            "Script",
            "script",
            "Script",
            StudioCategory.ScriptsUi,
            "Write and compile Papyrus scripts, visual graphs, and UI logic.",
            "Garden Studio"),
        new(
            StudioWorkspaceId.Worldbuilding,
            "Worldbuilding",
            "World",
            "world",
            "WorldEnvironment",
            StudioCategory.World3D,
            "Inspect worldspaces, terrain LOD plans, navmesh, and precombine status.",
            "3D"),
        new(
            StudioWorkspaceId.AssetsAndPackaging,
            "Assets & Packaging",
            "Assets",
            "assets",
            "AssetLib",
            StudioCategory.AssetsAudio,
            "Browse archives, preview 3D NIF meshes & materials, validate masters, and package mods.",
            "Garden Studio"),
    ];

    public static StudioWorkspaceSpec Get(StudioWorkspaceId id)
    {
        foreach (var spec in All)
        {
            if (spec.Id == id) return spec;
        }
        return All[0];
    }

    public static bool IsPanelVisibleInWorkspace(StudioPanelDescriptor panel, StudioWorkspaceId workspace)
    {
        if (panel.ShowInAllWorkspaces) return true;
        if (panel.Workspaces.Length == 0) return true;
        return Array.IndexOf(panel.Workspaces, workspace) >= 0;
    }

    public static int ScoreCommand(StudioCommandEntry command, string query)
    {
        string needle = query.Trim().ToLowerInvariant();
        if (needle.Length == 0) return 0;

        string label = command.Label.ToLowerInvariant();
        if (label == needle) return 0;
        if (label.StartsWith(needle, StringComparison.Ordinal)) return 1;
        if (label.Contains(needle, StringComparison.Ordinal)) return 2;

        if (command.Keywords.Any(k => k.ToLowerInvariant().Contains(needle, StringComparison.Ordinal)))
            return 3;

        if (command.Description.ToLowerInvariant().Contains(needle, StringComparison.Ordinal))
            return 4;

        // Simple ordered subsequence match for fast keyboard navigation
        int qi = 0;
        for (int i = 0; i < label.Length && qi < needle.Length; i++)
        {
            if (label[i] == needle[qi]) qi++;
        }
        return qi == needle.Length ? 5 : -1;
    }

    public static List<StudioCommandEntry> FilterCommands(IEnumerable<StudioCommandEntry> commands, string query)
    {
        return commands
            .Select((cmd, index) => (cmd, index, score: ScoreCommand(cmd, query)))
            .Where(x => x.score >= 0)
            .OrderBy(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.cmd)
            .ToList();
    }
}
#endif
