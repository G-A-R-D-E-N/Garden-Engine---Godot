using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.Bootstrap;

namespace OpenCommonwealth;

internal static class AutosaveCellResetHost
{
    private static AutosaveCellResetService? _service;
    private static object? _serviceSource;
    private static double _timerSeconds;

    internal static IAutosaveCellResetService Service
    {
        get
        {
            AlignService();
            return _service ??= new AutosaveCellResetService(null);
        }
    }

    internal static AutosavePreferences Preferences
    {
        get
        {
            var snapshot = UiBootstrap.Instance?.Effects?.Snapshot ?? new SettingsSnapshot();
            return new AutosavePreferences(
                snapshot.Autosave,
                snapshot.AutosaveIntervalMinutes,
                snapshot.SaveOnRest,
                snapshot.SaveOnWait,
                snapshot.SaveOnTravel,
                snapshot.SaveOnPipBoy,
                snapshot.SaveOnCellTransition);
        }
    }

    internal static double NowGameHours => EnvironmentController.Active?.Clock.TotalHours ?? double.NaN;

    internal static bool PlayerDead => PlayerHealth.Current is { Health: <= 0 };

    internal static IDisposable BeginCellTransition() => Service.BeginCellTransition();

    internal static bool RequestAutosave(AutosaveTrigger trigger, Node? cellRoot, string directory)
    {
        if (SurvivalGate.AutosaveRefusal() is not null || Saver(cellRoot, directory) is not { } save) return false;
        return Service.TryExecuteAutosave(
            trigger,
            Preferences,
            CombatThreat.PlayerTargeted(),
            PlayerDead,
            save).ShouldSave;
    }

    internal static void TickTimerAutosave(double delta) =>
        _timerSeconds = Service.AdvanceTimer(_timerSeconds, delta, Preferences,
            () => CombatThreat.PlayerTargeted() || PlayerDead,
            () => RequestAutosave(AutosaveTrigger.Timer, null, GameSaveService.DefaultDirectory));

    private static Func<string, bool>? Saver(Node? cellRoot, string directory)
    {
        if (cellRoot is null && SaveRoute.Current.Saver is { } route) return route;
        var root = cellRoot ?? FindActiveCellRoot();
        return root is null ? null : slot => GameSaveService.Save(slot, root, directory);
    }

    internal static bool RequestScriptAutosave(string directory, Action? fallbackAutosave = null)
    {
        var root = FindActiveCellRoot();
        return Service.TryExecuteScriptAutosave(
            Preferences,
            CombatThreat.PlayerTargeted(),
            PlayerDead,
            root is not null,
            slot => GameSaveService.Save(slot, root!, directory),
            fallbackAutosave).ShouldSave;
    }

    internal static bool RequestCellTransitionAutosave(Func<string, bool> saveSlot)
    {
        ArgumentNullException.ThrowIfNull(saveSlot);
        return Service.TryExecuteAutosave(
            AutosaveTrigger.CellTransition,
            Preferences,
            CombatThreat.PlayerTargeted(),
            PlayerDead,
            saveSlot).ShouldSave;
    }

    internal static bool RequestAutosaveForSlot(AutosaveTrigger trigger, string slot, Node? cellRoot, string directory)
    {
        var decision = Service.EvaluateAutosave(trigger, Preferences, CombatThreat.PlayerTargeted(), PlayerDead);
        if (!decision.ShouldSave) return false;
        var root = cellRoot ?? FindActiveCellRoot();
        return root is not null && GameSaveService.Save(slot, root, directory);
    }

    internal static bool RecordCellDeparted(Node? cellRoot)
    {
        var key = CellKeyOf(cellRoot);
        if (key is null) return false;
        return Service.RecordCellDeparted(key, NowGameHours, Service.EncounterZoneOf(key),
            NpcSpawnCellSession.IsCellCleared(cellRoot!.GetNodeOrNull(NpcPuppetSpawner.PuppetsName)));
    }

    internal static bool RecordCellEntered(Node? cellRoot)
    {
        var key = CellKeyOf(cellRoot);
        if (key is null) return false;
        var reset = Service.RecordCellEntered(key, NowGameHours);
        return reset;
    }

    internal static string? CellKeyOf(Node? cellRoot)
    {
        if (cellRoot is null || !GodotObject.IsInstanceValid(cellRoot)) return null;
        if (!cellRoot.HasMeta(CellCompiler.CellFormKeyMetadata)) return null;
        using var meta = cellRoot.GetMeta(CellCompiler.CellFormKeyMetadata);
        var key = meta.AsString();
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }

    internal static Node? FindActiveCellRoot()
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.CurrentScene is not { } scene || !GodotObject.IsInstanceValid(scene)) return null;
        if (CellKeyOf(scene) is not null) return scene;
        foreach (var child in scene.GetChildren())
            if (CellKeyOf(child) is not null) return child;
        return null;
    }

    private static void AlignService()
    {
        var records = GameLoader.ActiveRecords;
        if (records is null)
        {
            if (_serviceSource is not null)
            {
                _service = null;
                _serviceSource = null;
            }
            return;
        }
        if (ReferenceEquals(_serviceSource, records) && _service is not null) return;
        _serviceSource = records;
        _service = new AutosaveCellResetService(new RadicleRecordReader(records));
    }
}
