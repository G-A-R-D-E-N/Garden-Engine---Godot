using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Editor.NativeMods;

public sealed record StudioQuickAction(
    string Id,
    string Title,
    string Subtitle,
    string Category,
    string TargetWorkspaceId,
    string TargetPanelId);

public sealed record WorkspaceTip(
    string WorkspaceId,
    string Headline,
    string FriendlyHint);

public static class StudioWelcomeModel
{
    public static IReadOnlyList<StudioQuickAction> DefaultQuickActions() =>
    [
        new(
            Id: "quick.create_native_mod",
            Title: "Create Native Garden Mod",
            Subtitle: "Scaffold a new gardenmod.json project with scenes, materials, patches, or C# code.",
            Category: "AssetsAudio",
            TargetWorkspaceId: "GardenMods",
            TargetPanelId: "garden_studio.garden_mod_manager"),
        new(
            Id: "quick.live_godot_tools",
            Title: "Live Godot 3D Tools",
            Subtitle: "Drop lights, meshes, and markers straight into the active scene and tweak OpenPBR materials.",
            Category: "World3D",
            TargetWorkspaceId: "GardenMods",
            TargetPanelId: "garden_studio.godot_live_tools"),
        new(
            Id: "quick.browse_records",
            Title: "Browse & Edit FO4 Records",
            Subtitle: "Inspect the Object Window, resolve load-order conflicts, and edit plugin records safely.",
            Category: "RecordsData",
            TargetWorkspaceId: "FormsAndData",
            TargetPanelId: "garden_studio.object_window"),
        new(
            Id: "quick.quest_dialogue",
            Title: "Build a Quest or Dialogue",
            Subtitle: "Author quest stages, branching dialogue lines, and scene timelines in one place.",
            Category: "ScriptsUi",
            TargetWorkspaceId: "QuestAndNarrative",
            TargetPanelId: "garden_studio.quest_studio"),
        new(
            Id: "quick.blueprint_scripting",
            Title: "Visual Blueprint Scripting",
            Subtitle: "Wire gameplay events and logic visually or edit Papyrus scripts side by side.",
            Category: "ScriptsUi",
            TargetWorkspaceId: "Scripting",
            TargetPanelId: "garden_studio.blueprint_graph"),
        new(
            Id: "quick.pack_release",
            Title: "Pack & Validate Release",
            Subtitle: "Browse archives, run preflight checks, and bundle your mod for sharing.",
            Category: "AssetsAudio",
            TargetWorkspaceId: "AssetsAndPackaging",
            TargetPanelId: "garden_studio.archive_audio_package"),
    ];

    public static IReadOnlyList<WorkspaceTip> DefaultWorkspaceTips() =>
    [
        new(
            WorkspaceId: "GardenMods",
            Headline: "Start here for native Garden & Godot mods",
            FriendlyHint: "Create or pick a mod on the left, then use Live Godot Tools on the right to add nodes and save .tres/.tscn files straight into it."),
        new(
            WorkspaceId: "LevelDesign",
            Headline: "Shape interiors and place 3D references",
            FriendlyHint: "Select any cell to load its layout, place or snap objects in the 3D viewport, and hit Play Here to test immediately."),
        new(
            WorkspaceId: "FormsAndData",
            Headline: "Inspect and override game records safely",
            FriendlyHint: "Official masters are read-only. Create or set an active .esp/.esl plugin before editing records or cleaning conflicts."),
        new(
            WorkspaceId: "QuestAndNarrative",
            Headline: "Connect quests, dialogue, and scenes",
            FriendlyHint: "Pick a quest to view its stages, branch dialogue responses, and line up scene actors on the timeline."),
        new(
            WorkspaceId: "Scripting",
            Headline: "Mix Papyrus scripts and visual blueprints",
            FriendlyHint: "Author scripts cleanly alongside visual graphs and behavior states with quick validation feedback."),
        new(
            WorkspaceId: "Worldbuilding",
            Headline: "Tune terrain, navmesh, weather, and LOD",
            FriendlyHint: "Review cell previs/LOD status and preview lighting or weather moods without leaving the viewport."),
        new(
            WorkspaceId: "AssetsAndPackaging",
            Headline: "Audit assets and build clean releases",
            FriendlyHint: "Browse loaded models, inspect audio/archive entries, and run preflight validation before exporting."),
    ];

    public static WorkspaceTip GetTipForWorkspace(string workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return DefaultWorkspaceTips()[0];

        return DefaultWorkspaceTips().FirstOrDefault(t =>
                   t.WorkspaceId.Equals(workspaceId.Trim(), StringComparison.OrdinalIgnoreCase))
               ?? new WorkspaceTip(
                   WorkspaceId: workspaceId,
                   Headline: "Garden Studio Workspace",
                   FriendlyHint: "Use the top bar to switch workspaces or press Ctrl+K to jump straight to any tool.");
    }
}
