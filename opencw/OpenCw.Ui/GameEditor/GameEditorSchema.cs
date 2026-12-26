using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Mcm;

namespace OpenCommonwealth.Services.Ui.GameEditor;

public enum GameEditorCategoryId
{
    PlayerCheats = 0,
    SpecialPerks,
    ItemsSpawner,
    WorldWeather,
    CombatPhysics,
    QuestsFactions,
    TeleportLocations,
    GlobalsGmsts,
    ConsoleLog,
}

public sealed record GameEditorCategory(
    GameEditorCategoryId Id,
    string Title,
    string IconKey,
    string Subtitle);

public enum GameEditorControlKind
{
    Toggle = 0,
    Slider,
    Stepper,
    Action,
    SpawnItem,
    Quest,
    Faction,
    Teleport,
    ConsoleCommand,
    LogEntry,
    Header,
    Info,
}

public sealed record GameEditorItem(
    string Id,
    string Label,
    string Subtitle,
    string HelpText,
    GameEditorControlKind Kind,
    string SourceTag,
    string FormKey = "",
    double Min = 0.0,
    double Max = 1.0,
    double Step = 1.0,
    string ValueFormat = "",
    IReadOnlyList<string>? Options = null,
    object? DefaultValue = null,
    object? CurrentValue = null,
    bool IsModified = false,
    string ActionLabel = "",
    string SecondaryActionLabel = "",
    int? StageValue = null)
{
    public IReadOnlyList<string> SafeOptions => Options ?? Array.Empty<string>();

    public bool IsInteractive => Kind != GameEditorControlKind.Header
        && Kind != GameEditorControlKind.Info
        && Kind != GameEditorControlKind.LogEntry;
}

public sealed record GameEditorActionResult(bool Succeeded, string Message);

public interface IGameEditorBridge
{
    IReadOnlyList<GameEditorItem> LoadCategoryItems(GameEditorCategoryId category, string searchQuery);

    bool ApplyToggle(GameEditorItem item, bool value);

    bool ApplyNumber(GameEditorItem item, double value);

    bool ApplyOption(GameEditorItem item, int optionIndex);

    GameEditorActionResult ExecuteAction(GameEditorItem item, string? argument = null);

    bool ResetItem(GameEditorItem item);

    GameEditorActionResult RunConsoleCommand(string command);

    IReadOnlyList<McmChangeLogEntry> GetRecentLogs();
}
