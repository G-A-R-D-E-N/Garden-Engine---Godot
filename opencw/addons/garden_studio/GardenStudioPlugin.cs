#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor;
using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.World3D;
using OpenCommonwealth.Studio.Assets;
using OpenCommonwealth.Studio.Forms;
using OpenCommonwealth.Studio.ImportPipeline;
using OpenCommonwealth.Studio.Narrative;
using OpenCommonwealth.Studio.NativeMods;
using OpenCommonwealth.Studio.Scripting;
using OpenCommonwealth.Studio.VanillaBackport;
using OpenCommonwealth.Studio.World;
using OpenCommonwealth.Studio.Worldbuilding;

namespace OpenCommonwealth.Studio;

[Tool]
public partial class GardenStudioPlugin : EditorPlugin
{
    public const string DataFilesPanelId = "studio.data_files";

    private static GardenStudioPlugin? _instance;
    private static readonly Dictionary<string, StudioPanelDescriptor> RegisteredPanels = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, StudioCommandEntry> RegisteredCommands = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (EditorDock Dock, StudioPanelDescriptor Descriptor)> _mountedDocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Control> _panelControls = new(StringComparer.Ordinal);
    private readonly Dictionary<StudioWorkspaceId, Button> _workspaceButtons = new();
    private readonly GardenStudioPanelRegistrar _registrar = new();

    private StudioCenterWorkspace? _centerWorkspace;
    private PanelContainer? _topBar;
    private StudioStatusBar? _statusBar;
    private StudioCommandPalette? _palette;
    private Button? _studioModeBtn;
    private Button? _activePluginPill;
    private Button? _undoBtn;
    private Button? _redoBtn;
    private Button? _saveBtn;

    private StudioWorkspaceId _activeWorkspace = StudioWorkspaceId.LevelDesign;
    private bool _studioModeEnabled = true;

    private ActivePluginSession? _boundSession;
    private EditJournal? _boundJournal;
    private StudioSelectionBus? _boundBus;
    private Func<(int Errors, int Warnings)>? _boundValidationCounts;
    private PluginValidationService _validationService = new();
    private (int Errors, int Warnings) _lastValidationCounts;
    private Radicle.Interop.RadicleEnvironment? _activeEnvironment;

    public static bool IsActive => _instance != null && IsInstanceValid(_instance);
    public static StudioWorkspaceId ActiveWorkspace => _instance?._activeWorkspace ?? StudioWorkspaceId.LevelDesign;
    public static bool StudioModeEnabled => _instance?._studioModeEnabled ?? true;

    public static Func<StudioStatusSnapshot>? StatusProvider { get; set; }
    public static Action? UndoRequested { get; set; }
    public static Action? RedoRequested { get; set; }
    public static Action? SaveRequested { get; set; }
    public static Action? ValidationRequested { get; set; }
    public static event Action<StudioWorkspaceId>? WorkspaceActivated;
    public static event Action? PlayHereRequested;
    public static event Action<bool>? StudioModeChanged;

    public static DataFilesAdapter DataFilesAdapter => _instance?._registrar.DataFilesPanel?.Adapter ?? new DataFilesAdapter();

    public override bool _HasMainScreen() => true;

    public override string _GetPluginName() => "Garden Studio";

    public override Texture2D _GetPluginIcon() => StudioTheme.Icon("studio", "Tools");

    public override void _MakeVisible(bool visible)
    {
        if (_centerWorkspace != null && IsInstanceValid(_centerWorkspace))
            _centerWorkspace.Visible = visible;
    }

    public override void _EnterTree()
    {
        _instance = this;

        _centerWorkspace = new StudioCenterWorkspace { Visible = false };
        EditorInterface.Singleton.GetEditorMainScreen().AddChild(_centerWorkspace);

        RegisterBuiltinCommands();
        _registrar.RegisterAll(
            RegisteredPanels,
            () => _boundBus,
            () => _activeEnvironment,
            () => _activeWorkspace,
            OnRecordSaveRequested,
            OnRecordCopyRequested,
            OnCellSaveRequested,
            RunValidationReport,
            FocusPanel,
            ActivateWorkspace);

        BuildTopBar();
        BuildStatusBar();
        MountShellChrome();

        _palette = new StudioCommandPalette();
        _palette.SetCommandProvider(GetAllCommands);
        EditorInterface.Singleton.GetBaseControl().AddChild(_palette);

        foreach (var descriptor in RegisteredPanels.Values.OrderBy(p => p.Order))
        {
            MountPanel(descriptor);
        }

        // Boot with live default session instances so the Top Bar, Status Bar, Undo/Redo,
        // Data Files, and Forms docks work immediately in the Godot editor.
        var defaultSession = new ActivePluginSession();
        var defaultJournal = new EditJournal();
        var defaultBus = new StudioSelectionBus();
        AttachSession(defaultSession, defaultJournal, defaultBus, () => _lastValidationCounts);

        ApplyWorkspace(_activeWorkspace, switchMainScreen: false);
        RefreshStatusBar();
        Callable.From(BeginAutoLoadEnvironment).CallDeferred();
    }

    private void BeginAutoLoadEnvironment()
    {
        if (!IsInstanceValid(this) || _activeEnvironment != null) return;
        int token = EditorRecordSession.BeginLoad();
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var loader = EditorRecordSession.Prepare(string.Empty, string.Empty, string.Empty, load: token);
                var (records, _) = loader();
                if (!EditorRecordSession.IsCurrent(records)) return;
                var env = records.Records.Environment;
                var index = GardenStudioPanelRegistrar.BuildObjectWindowIndex(env, _boundSession?.ActivePluginName);
                Callable.From(() =>
                {
                    if (!EditorRecordSession.IsCurrent(records)) return;
                    ApplyLoadedEnvironment(env, index);
                }).CallDeferred();
            }
            catch (Exception ex) when (!EditorRecordSession.IsStaleLoad(ex))
            {
                GD.PushWarning($"Garden Studio auto-load skipped: {ex.Message}");
            }
        });
    }

    private void ApplyLoadedEnvironment(
        Radicle.Interop.RadicleEnvironment env,
        OpenCommonwealth.Editor.Forms.ObjectWindowIndex index)
    {
        if (!IsInstanceValid(this) || _boundSession == null) return;
        _activeEnvironment = env;
        _boundSession.LoadFromRadicleEnvironment(
            env,
            dataFolder: EditorRecordSession.DataFolder,
            profileName: "Fallout 4");
        RunValidationReport();
        SyncMastersDock();
        _registrar.ObjectWindowDock?.SetIndex(index);
        _registrar.DataFilesPanel?.RefreshFromAdapter();
        _registrar.PopulateAssetDrawerFromEnvironment(env);
        _registrar.PopulatePrevisAuditFromEnvironment(env);
        _registrar.SyncVanillaBackportContext(
            _boundSession.ActivePluginPath,
            _registrar.GardenModManagerDock?.ActiveModDirectory);

        // Pre-select a real Fallout 4 weapon or overridden record so Record Studio is immediately useful.
        var sample = index.Search(new OpenCommonwealth.Editor.Forms.ObjectWindowFilter(
            Signature: "WEAP", Limit: 50))
            .FirstOrDefault(r => r.IsOverride && !string.IsNullOrWhiteSpace(r.EditorId))
            ?? index.Search(new OpenCommonwealth.Editor.Forms.ObjectWindowFilter(
                Signature: "WEAP", Limit: 20))
            .FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.EditorId));
        if (sample != null)
            _boundBus?.SelectForm(sample.Key.ToString());

        RefreshStatusBar();

        var captureDir = System.Environment.GetEnvironmentVariable("GARDEN_STUDIO_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(captureDir))
            CaptureLiveScreenshotsAsync(captureDir);
    }

    private async void CaptureLiveScreenshotsAsync(string captureDir)
    {
        try
        {
            System.IO.Directory.CreateDirectory(captureDir);
            var tree = GetTree();
            if (tree == null) return;

            // 1. Forms & Data workspace (Object Window + Conflict Matrix + Schema Form Inspector)
            ActivateWorkspace(StudioWorkspaceId.FormsAndData);
            FocusPanel(ObjectWindowDock.PanelId);
            FocusPanel(RecordStudioDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_forms_live.png"));

            // 2. Level Design workspace (3D Viewport + Level Design + Cell Properties + Asset Drawer)
            ActivateWorkspace(StudioWorkspaceId.LevelDesign);
            FocusPanel(LevelDesignDock.PanelId);
            FocusPanel(CellPropertiesDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_level_live.png"));

            // 3. Quest & Narrative workspace
            ActivateWorkspace(StudioWorkspaceId.QuestAndNarrative);
            FocusPanel(QuestStudioDock.PanelId);
            FocusPanel(DialogueStudioDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_narrative_live.png"));

            // 4. Scripting workspace
            ActivateWorkspace(StudioWorkspaceId.Scripting);
            FocusPanel(PapyrusStudioDock.PanelId);
            FocusPanel(BlueprintGraphDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_scripting_live.png"));

            // 5. Worldbuilding workspace
            ActivateWorkspace(StudioWorkspaceId.Worldbuilding);
            FocusPanel(TerrainAndNavmeshDock.PanelId);
            FocusPanel(WeatherPrevisLodDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_worldbuilding_live.png"));

            // 6. Assets & Packaging workspace
            ActivateWorkspace(StudioWorkspaceId.AssetsAndPackaging);
            FocusPanel(AssetContentDrawerDock.PanelId);
            FocusPanel(NifHkxSwfStudioDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_assets_live.png"));

            // 7. Native Garden Mods workspace
            ActivateWorkspace(StudioWorkspaceId.GardenMods);
            FocusPanel(GardenModManagerDock.PanelId);
            FocusPanel(GodotLiveToolsDock.PanelId);
            FocusPanel(StudioWelcomeDock.PanelId);
            await ToSignal(tree.CreateTimer(0.6), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_native_mods_live.png"));

            // 8. Blender / 3D Asset Import Pipeline dock
            FocusPanel(BlenderImportDock.PanelId);
            await ToSignal(tree.CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_blender_import_live.png"));

            // 9. Vanilla Fallout 4 Backport Studio dock
            FocusPanel(VanillaBackportDock.PanelId);
            await ToSignal(tree.CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_vanilla_backport_live.png"));

            // 10. Command Palette over live Studio
            OpenCommandPalette();
            await ToSignal(tree.CreateTimer(0.4), SceneTreeTimer.SignalName.Timeout);
            SaveEditorViewportPng(System.IO.Path.Combine(captureDir, "garden_studio_palette_live.png"));
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Garden Studio screenshot capture failed: {ex.Message}");
        }
    }

    private static void SaveEditorViewportPng(string outputPath)
    {
        var viewport = EditorInterface.Singleton.GetBaseControl().GetViewport();
        var image = viewport?.GetTexture()?.GetImage();
        image?.SavePng(outputPath);
    }

    public override void _ExitTree()
    {
        DetachSessionSubscriptions();
        if (_instance == this) _instance = null;

        foreach (var (_, entry) in _mountedDocks)
        {
            if (IsInstanceValid(entry.Dock))
            {
                RemoveDock(entry.Dock);
                entry.Dock.QueueFree();
            }
        }
        _mountedDocks.Clear();
        _workspaceButtons.Clear();

        if (_palette != null && IsInstanceValid(_palette))
        {
            _palette.QueueFree();
        }
        _palette = null;

        if (_topBar != null && IsInstanceValid(_topBar))
        {
            _topBar.GetParent()?.RemoveChild(_topBar);
            _topBar.QueueFree();
        }
        _topBar = null;

        if (_statusBar != null && IsInstanceValid(_statusBar))
        {
            _statusBar.GetParent()?.RemoveChild(_statusBar);
            _statusBar.QueueFree();
        }
        _statusBar = null;
        _registrar.Clear();
        _activeEnvironment = null;
    }

    public override void _ShortcutInput(InputEvent @event)
    {
        if (@event is InputEventKey key && key.Pressed && !key.Echo
            && key.Keycode == Key.K && (key.CtrlPressed || key.MetaPressed))
        {
            OpenCommandPalette();
            GetViewport()?.SetInputAsHandled();
        }
    }

    public static void RegisterPanel(StudioPanelDescriptor descriptor)
    {
        RegisteredPanels[descriptor.Id] = descriptor;
        if (_instance != null && IsInstanceValid(_instance))
        {
            _instance.MountPanel(descriptor);
            _instance.ApplyWorkspace(_instance._activeWorkspace, switchMainScreen: false);
        }
    }

    public static void UnregisterPanel(string panelId)
    {
        RegisteredPanels.Remove(panelId);
        if (_instance != null && IsInstanceValid(_instance))
        {
            _instance.UnmountPanel(panelId);
        }
    }

    public static void RegisterCommand(StudioCommandEntry command)
    {
        RegisteredCommands[command.Id] = command;
    }

    public static void UnregisterCommand(string commandId)
    {
        RegisteredCommands.Remove(commandId);
    }

    public static void ActivateWorkspace(StudioWorkspaceId workspace)
    {
        if (_instance == null || !IsInstanceValid(_instance)) return;
        _instance.ApplyWorkspace(workspace, switchMainScreen: true);
    }

    public static void OpenCommandPalette()
    {
        if (_instance?._palette == null || !IsInstanceValid(_instance._palette)) return;
        _instance._palette.Open();
    }

    public static void FocusPanel(string panelId)
    {
        if (_instance == null || !IsInstanceValid(_instance)) return;
        if (_instance._centerWorkspace != null && IsInstanceValid(_instance._centerWorkspace) && _instance._centerWorkspace.Visible)
        {
            _instance._centerWorkspace.SelectSubTabByPanelId(panelId);
            return;
        }
        if (!_instance._mountedDocks.TryGetValue(panelId, out var entry)) return;
        if (!IsInstanceValid(entry.Dock)) return;
        entry.Dock.Visible = true;
        entry.Dock.MakeVisible();
    }

    public static void NotifyStatusChanged()
    {
        if (_instance == null || !IsInstanceValid(_instance)) return;
        _instance.RefreshStatusBar();
    }

    public static void BindDataFilesAdapter(DataFilesAdapter adapter)
    {
        if (_instance?._registrar.DataFilesPanel == null) return;
        _instance._registrar.DataFilesPanel.Adapter = adapter;
        _instance._registrar.DataFilesPanel.RefreshFromAdapter();
        _instance.RefreshStatusBar();
    }

    public static void BindSession(
        ActivePluginSession session,
        EditJournal journal,
        StudioSelectionBus selectionBus,
        Func<(int Errors, int Warnings)>? validationCounts = null)
    {
        if (_instance == null || !IsInstanceValid(_instance)) return;
        _instance.AttachSession(session, journal, selectionBus, validationCounts);
    }

    private void AttachSession(
        ActivePluginSession session,
        EditJournal journal,
        StudioSelectionBus selectionBus,
        Func<(int Errors, int Warnings)>? validationCounts)
    {
        DetachSessionSubscriptions();

        _boundSession = session;
        _boundJournal = journal;
        _boundBus = selectionBus;
        _boundValidationCounts = validationCounts;
        _registrar.BindJournal(journal);

        session.Changed += OnSessionOrJournalChanged;
        journal.Changed += OnSessionOrJournalChanged;
        selectionBus.ActivePluginChanged += OnActivePluginChanged;
        selectionBus.FormSelected += OnFormSelected;

        UndoRequested = () => { journal.Undo(); RefreshStatusBar(); };
        RedoRequested = () => { journal.Redo(); RefreshStatusBar(); };
        SaveRequested = () => SavePendingEdits();
        ValidationRequested = RunValidationReport;

        StatusProvider = () =>
        {
            var (errors, warnings) = _boundValidationCounts?.Invoke() ?? (0, 0);
            return new StudioStatusSnapshot(
                ProfileName: session.ProfileName ?? "Default",
                LoadOrderCount: session.Plugins.Count,
                ActivePluginName: session.ActivePluginName ?? string.Empty,
                IsDirty: journal.IsDirty,
                UndoDepth: journal.UndoDepth,
                ValidationErrorCount: errors,
                ValidationWarningCount: warnings,
                StudioModeEnabled: _studioModeEnabled);
        };

        if (_registrar.DataFilesPanel != null)
        {
            _registrar.DataFilesPanel.Adapter = new DataFilesAdapter
            {
                LoadPlugins = (profileOrMo2, dataFolder) =>
                {
                    try
                    {
                        bool isMo2Path = !string.IsNullOrWhiteSpace(profileOrMo2)
                            && (System.IO.Directory.Exists(profileOrMo2) || profileOrMo2.Contains('\\') || profileOrMo2.Contains('/'));
                        string mo2Path = isMo2Path ? profileOrMo2 : string.Empty;
                        string profile = isMo2Path ? string.Empty : profileOrMo2;
                        int token = EditorRecordSession.BeginLoad();
                        var loader = EditorRecordSession.Prepare(mo2Path, profile, dataFolder, load: token);
                        var (records, _) = loader();
                        if (!EditorRecordSession.IsCurrent(records))
                            return MapEntries(session.Plugins);
                        var env = records.Records.Environment;
                        _activeEnvironment = env;
                        session.LoadFromRadicleEnvironment(
                            env,
                            dataFolder: string.IsNullOrWhiteSpace(dataFolder) ? EditorRecordSession.DataFolder : dataFolder,
                            profileName: string.IsNullOrWhiteSpace(profileOrMo2) ? "Vanilla" : profileOrMo2);
                        RunValidationReport();
                        SyncMastersDock();
                        PopulateObjectWindow();
                        _registrar.SyncVanillaBackportContext(
                            session.ActivePluginPath,
                            _registrar.GardenModManagerDock?.ActiveModDirectory);
                        return MapEntries(session.Plugins);
                    }
                    catch (Exception ex)
                    {
                        GD.PushWarning($"Garden Studio load order failed: {ex.Message}");
                        return MapEntries(session.Plugins);
                    }
                },
                GetCurrentPlugins = () => MapEntries(session.Plugins),
                SetActivePlugin = name =>
                {
                    try
                    {
                        session.SetActivePlugin(name);
                        selectionBus.SetActivePlugin(session.ActivePluginName);
                        _registrar.SyncVanillaBackportContext(
                            session.ActivePluginPath,
                            _registrar.GardenModManagerDock?.ActiveModDirectory);
                        return (true, $"Active: {session.ActivePluginName}");
                    }
                    catch (Exception ex)
                    {
                        return (false, ex.Message);
                    }
                },
                CreateNewPlugin = (rawName, isLight) =>
                {
                    string fileName = rawName.Trim();
                    string wantedExt = isLight ? ".esl" : ".esp";
                    if (fileName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
                        || fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
                    {
                        fileName = fileName[..^4] + wantedExt;
                    }
                    else
                    {
                        fileName += wantedExt;
                    }
                    var result = session.CreateNewPlugin(fileName, setActive: true);
                    if (result.Ok)
                    {
                        selectionBus.SetActivePlugin(session.ActivePluginName);
                        _registrar.SyncVanillaBackportContext(
                            session.ActivePluginPath,
                            _registrar.GardenModManagerDock?.ActiveModDirectory);
                    }
                    return (result.Ok, result.Message);
                },
                SaveActivePlugin = () => SavePendingEdits(),
            };
            _registrar.DataFilesPanel.RefreshFromAdapter();
        }

        _registrar.SyncVanillaBackportContext(
            session.ActivePluginPath,
            _registrar.GardenModManagerDock?.ActiveModDirectory);
        RefreshStatusBar();
    }

    private (bool Ok, string Message) SavePendingEdits()
    {
        if (_boundSession == null)
        {
            GD.PushWarning("Garden Studio save skipped: no active session.");
            return (false, "No active session");
        }
        if (!_boundSession.HasActivePlugin)
        {
            GD.PushWarning("Garden Studio save skipped: set an active plugin in Data Files first.");
            return (false, "No active plugin set");
        }

        bool savedAny = false;
        var recordEdits = _registrar.RecordStudioDock?.GetStagedEdits() ?? [];
        if (recordEdits.Count > 0)
        {
            var recordResult = SaveRecordEdits(recordEdits);
            if (!recordResult.Ok)
            {
                RefreshStatusBar();
                return recordResult;
            }
            savedAny = true;
        }

        var cellDock = _registrar.CellPropertiesDock;
        if (cellDock != null && cellDock.HasDirtyEdits)
        {
            var cellResult = SaveCellEdits(cellDock.Model);
            if (!cellResult.Ok)
            {
                RefreshStatusBar();
                return cellResult;
            }
            savedAny = true;
        }

        RefreshStatusBar();
        if (!savedAny)
        {
            GD.Print($"Garden Studio: no pending Record or Cell edits to save for {_boundSession.ActivePluginName}.");
            return (true, $"No pending edits for {_boundSession.ActivePluginName}");
        }
        return (true, $"Saved pending edits to {_boundSession.ActivePluginName}");
    }

    private void DetachSessionSubscriptions()
    {
        if (_boundSession != null) _boundSession.Changed -= OnSessionOrJournalChanged;
        if (_boundJournal != null) _boundJournal.Changed -= OnSessionOrJournalChanged;
        if (_boundBus != null)
        {
            _boundBus.ActivePluginChanged -= OnActivePluginChanged;
            _boundBus.FormSelected -= OnFormSelected;
        }
        _boundSession = null;
        _boundJournal = null;
        _boundBus = null;
        _boundValidationCounts = null;
    }

    private void OnSessionOrJournalChanged()
    {
        _registrar.DataFilesPanel?.RefreshFromAdapter();
        SyncMastersDock();
        RefreshStatusBar();
    }

    private void OnActivePluginChanged(string? pluginName)
    {
        _registrar.RecordStudioDock?.SetActivePlugin(pluginName ?? string.Empty);
        _registrar.SyncVanillaBackportContext(
            _boundSession?.ActivePluginPath,
            _registrar.GardenModManagerDock?.ActiveModDirectory);
        SyncMastersDock();
        RefreshStatusBar();
    }

    private void OnFormSelected(string? formKey) =>
        _registrar.PopulateSelectedForm(_activeEnvironment, formKey, _boundSession?.ActivePluginName);

    private void PopulateObjectWindow()
    {
        if (_registrar.ObjectWindowDock == null || _activeEnvironment == null) return;
        _registrar.ObjectWindowDock.SetIndex(
            GardenStudioPanelRegistrar.BuildObjectWindowIndex(_activeEnvironment, _boundSession?.ActivePluginName));
    }

    private void OnRecordSaveRequested(IReadOnlyList<OpenCommonwealth.Editor.Forms.SchemaFieldEdit> edits) =>
        SaveRecordEdits(edits);

    private (bool Ok, string Message) SaveRecordEdits(IReadOnlyList<OpenCommonwealth.Editor.Forms.SchemaFieldEdit> edits)
    {
        if (edits.Count == 0 || _boundSession == null) return (true, "No record edits");
        var result = _boundSession.SaveActivePlugin(plugin =>
        {
            foreach (var edit in edits)
                plugin.SetField(edit.RecordKey, edit.Path, edit.NewValue);
        }, createIfMissing: true);

        if (result.Ok)
        {
            _registrar.RecordStudioDock?.MarkSaved();
            if (!(_registrar.CellPropertiesDock?.HasDirtyEdits ?? false) &&
                !(_registrar.TerrainAndNavmeshDock?.HasUnpersistedStrokes ?? false))
                _boundJournal?.MarkSaved();
            RefreshStatusBar();
            GD.Print($"Garden Studio saved {edits.Count} record edit(s) to {_boundSession.ActivePluginName}.");
            return (true, result.Message);
        }
        else
        {
            GD.PushWarning($"Garden Studio record save refused: {result.Message}");
            return (false, result.Message);
        }
    }

    private void OnCellSaveRequested(CellWorldPropertiesModel model) =>
        SaveCellEdits(model);

    private (bool Ok, string Message) SaveCellEdits(CellWorldPropertiesModel model)
    {
        if (_boundSession == null) return (false, "No active session");
        var result = _boundSession.SaveActivePlugin(plugin =>
        {
            model.ApplyTo(plugin);
        }, createIfMissing: true);

        if (result.Ok)
        {
            _registrar.CellPropertiesDock?.MarkSaved();
            if (!(_registrar.RecordStudioDock?.HasDirtyEdits ?? false) &&
                !(_registrar.TerrainAndNavmeshDock?.HasUnpersistedStrokes ?? false))
                _boundJournal?.MarkSaved();
            RefreshStatusBar();
            GD.Print($"Garden Studio saved {model.Signature} properties to {_boundSession.ActivePluginName}.");
            return (true, result.Message);
        }
        else
        {
            GD.PushWarning($"Garden Studio cell save refused: {result.Message}");
            return (false, result.Message);
        }
    }

    private void OnRecordCopyRequested(OpenCommonwealth.Editor.Forms.RecordCopyPlan plan)
    {
        if (_boundSession == null || _activeEnvironment == null) return;
        var sourcePluginInfo = _activeEnvironment.Plugins.FirstOrDefault(
            p => string.Equals(p.Filename, plan.SourcePlugin, StringComparison.OrdinalIgnoreCase));
        if (sourcePluginInfo == null || string.IsNullOrWhiteSpace(sourcePluginInfo.Path)) return;

        var result = _boundSession.SaveActivePlugin(plugin =>
        {
            using var source = Radicle.Interop.PluginFile.Read(sourcePluginInfo.Path);
            if (plan.IsNew)
                plugin.CopyRecordAsNew(source, plan.SourceKey, plan.SuggestedEditorId);
            else
                plugin.CopyRecordOverride(source, plan.SourceKey, overwrite: true);
        }, createIfMissing: true);

        if (!result.Ok)
            GD.PushWarning($"Garden Studio record copy refused: {result.Message}");
    }

    private void RunValidationReport()
    {
        if (_activeEnvironment == null)
        {
            _lastValidationCounts = (0, 0);
            _registrar.MastersDock?.ShowReport("No load order loaded", ["Load a game or MO2 profile in Data Files first."]);
            RefreshStatusBar();
            return;
        }

        var summary = _validationService.ValidateLoadOrder(_activeEnvironment.Plugins);
        _lastValidationCounts = (summary.ErrorCount, summary.WarningCount);
        var lines = summary.Findings.Count == 0
            ? (IReadOnlyList<string>)["All checks passed with 0 errors and 0 warnings."]
            : summary.Findings.Select(f => $"[{f.Severity}] {f.Code}: {f.Message}").ToList();
        _registrar.MastersDock?.ShowReport(
            $"{summary.ErrorCount} err / {summary.WarningCount} warn",
            lines,
            hasErrors: summary.ErrorCount > 0);
        RefreshStatusBar();
    }

    private void SyncMastersDock() => _registrar.SyncMastersDock(_activeEnvironment, _boundSession);

    private static IReadOnlyList<DataFilePluginEntry> MapEntries(IReadOnlyList<StudioPluginEntry> source) =>
        source.Select(p => new DataFilePluginEntry(
            LoadIndex: p.LoadOrderIndex,
            FileName: p.FileName,
            IsMaster: p.IsMasterFlag,
            IsLight: p.IsLight,
            IsProtected: p.IsProtected,
            IsActive: p.IsActive,
            FullPath: p.FullPath ?? string.Empty)).ToList();

    private void RegisterBuiltinCommands()
    {
        foreach (var spec in StudioWorkspacePresets.All)
        {
            var ws = spec.Id;
            RegisteredCommands[$"workspace.{ws}"] = new StudioCommandEntry
            {
                Id = $"workspace.{ws}",
                Label = $"Workspace: {spec.Label}",
                Category = spec.Category,
                Description = spec.Description,
                Keywords = ["workspace", "preset", spec.ShortLabel],
                Execute = () => ActivateWorkspace(ws),
            };
        }

        RegisteredCommands["studio.data_files"] = new StudioCommandEntry
        {
            Id = "studio.data_files",
            Label = "Open Data Files & Active Plugin",
            Category = StudioCategory.RecordsData,
            Description = "Manage load order profile, set active plugin, create .esp/.esl",
            Keywords = ["plugin", "esp", "esl", "esm", "active", "load order"],
            Execute = () => FocusPanel(DataFilesPanelId),
        };

        RegisteredCommands["studio.toggle_mode"] = new StudioCommandEntry
        {
            Id = "studio.toggle_mode",
            Label = "Toggle Studio Mode",
            Category = StudioCategory.Diagnostics,
            Description = "Switch between clean Garden Studio layout and raw Godot layout",
            Keywords = ["layout", "zen", "clutter", "godot"],
            Execute = ToggleStudioMode,
        };

        RegisteredCommands["studio.play_here"] = new StudioCommandEntry
        {
            Id = "studio.play_here",
            Label = "Play Here (PIE)",
            Category = StudioCategory.World3D,
            Description = "Launch the current scene in live Play-in-Editor mode",
            Shortcut = "F6",
            Keywords = ["play", "pie", "run", "test"],
            Execute = TriggerPlayHere,
        };

        RegisteredCommands["studio.save_active"] = new StudioCommandEntry
        {
            Id = "studio.save_active",
            Label = "Save Active Plugin",
            Category = StudioCategory.RecordsData,
            Description = "Persist pending edits to the active plugin safely",
            Shortcut = "Ctrl+S",
            Keywords = ["save", "write", "commit", "plugin"],
            Execute = () => SaveRequested?.Invoke(),
        };
    }

    private void BuildTopBar()
    {
        _topBar = new PanelContainer
        {
            Name = "GardenStudioTopBar",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _topBar.AddThemeStyleboxOverride("panel", StudioTheme.TopBarStyle());

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _topBar.AddChild(row);

        _studioModeBtn = StudioTheme.ToolbarIconButton(
            "Switch between the clean Garden Studio layout and the full raw Godot editor layout.",
            StudioTheme.Icon("studio", "Panels2"),
            "Studio",
            toggleMode: true);
        _studioModeBtn.ButtonPressed = _studioModeEnabled;
        _studioModeBtn.Toggled += pressed =>
        {
            _studioModeEnabled = pressed;
            ApplyStudioMode();
        };
        row.AddChild(_studioModeBtn);

        row.AddChild(StudioTheme.VDivider());

        foreach (var spec in StudioWorkspacePresets.All)
        {
            var ws = spec.Id;
            var btn = new Button
            {
                Text = spec.Label,
                Icon = StudioTheme.Icon(spec.IconName, spec.FallbackEditorIcon),
                TooltipText = $"{spec.Label}: {spec.Description}",
                CustomMinimumSize = new Vector2(0, StudioTheme.Px(26)),
            };
            btn.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
            btn.Pressed += () => ApplyWorkspace(ws, switchMainScreen: true);
            _workspaceButtons[ws] = btn;
            row.AddChild(btn);
        }

        row.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        _activePluginPill = new Button
        {
            Text = "Active: None",
            TooltipText = "Click to open Data Files, pick a load order, and choose which plugin (.esp/.esl) receives edits.",
        };
        StudioTheme.ApplyPillButtonStyle(_activePluginPill, StudioTheme.TextMuted);
        _activePluginPill.Pressed += () => FocusPanel(DataFilesPanelId);
        row.AddChild(_activePluginPill);

        row.AddChild(StudioTheme.VDivider());

        _undoBtn = StudioTheme.ToolbarIconButton("Undo the last Studio record edit.", StudioTheme.EditorIcon("UndoRedo"));
        _undoBtn.Pressed += () => UndoRequested?.Invoke();
        row.AddChild(_undoBtn);

        _redoBtn = StudioTheme.ToolbarIconButton("Redo the previously undone Studio record edit.", StudioTheme.EditorIcon("Reload"));
        _redoBtn.Pressed += () => RedoRequested?.Invoke();
        row.AddChild(_redoBtn);

        _saveBtn = StudioTheme.ToolbarIconButton("Save pending edits to the active plugin safely (Ctrl+S).", StudioTheme.EditorIcon("Save"), "Save");
        _saveBtn.Pressed += () => SaveRequested?.Invoke();
        row.AddChild(_saveBtn);

        var paletteBtn = StudioTheme.ToolbarIconButton(
            "Search workspaces, docks, and Studio commands (Ctrl+K).",
            StudioTheme.Icon("search", "Search"),
            "Ctrl+K");
        paletteBtn.Pressed += OpenCommandPalette;
        row.AddChild(paletteBtn);

        var playBtn = StudioTheme.PrimaryButton("Play Here", StudioTheme.StatusOk, 92);
        playBtn.Icon = StudioTheme.Icon("play", "PlayScene");
        playBtn.TooltipText = "Test the current scene immediately with live Play-in-Editor (F6).";
        playBtn.Pressed += TriggerPlayHere;
        row.AddChild(playBtn);
    }

    private void BuildStatusBar()
    {
        _statusBar = new StudioStatusBar();
        _statusBar.PluginPillPressed += () => FocusPanel(DataFilesPanelId);
        _statusBar.ValidationBadgePressed += () => ValidationRequested?.Invoke();
    }

    private void MountShellChrome()
    {
        var baseControl = EditorInterface.Singleton.GetBaseControl();
        VBoxContainer? rootVBox = null;
        foreach (var child in baseControl.GetChildren())
        {
            if (child is VBoxContainer vbox)
            {
                rootVBox = vbox;
                break;
            }
        }

        if (rootVBox != null && _topBar != null && _statusBar != null)
        {
            rootVBox.AddChild(_topBar);
            rootVBox.MoveChild(_topBar, Math.Min(1, rootVBox.GetChildCount() - 1));
            rootVBox.AddChild(_statusBar);
            rootVBox.MoveChild(_statusBar, rootVBox.GetChildCount() - 1);
        }
    }

    private void MountPanel(StudioPanelDescriptor descriptor)
    {
        UnmountPanel(descriptor.Id);

        Control content;
        try
        {
            content = descriptor.Factory();
        }
        catch (Exception ex)
        {
            GD.PushError($"Garden Studio failed to create panel '{descriptor.Id}': {ex.Message}");
            return;
        }

        var dock = new EditorDock
        {
            Title = descriptor.Title,
            DockIcon = StudioTheme.Icon(descriptor.IconName, descriptor.FallbackEditorIcon),
            DefaultSlot = descriptor.DefaultSlot,
        };
        dock.AddChild(content);
        AddDock(dock);
        _mountedDocks[descriptor.Id] = (dock, descriptor);
        _panelControls[descriptor.Id] = content;

        RegisteredCommands[$"panel.{descriptor.Id}"] = new StudioCommandEntry
        {
            Id = $"panel.{descriptor.Id}",
            Label = $"Panel: {descriptor.Title}",
            Category = descriptor.Category,
            Description = $"Focus the {descriptor.Title} dock",
            Keywords = ["panel", "dock", descriptor.Title],
            Execute = () => FocusPanel(descriptor.Id),
        };
    }

    private void UnmountPanel(string panelId)
    {
        if (!_mountedDocks.TryGetValue(panelId, out var entry)) return;
        if (_panelControls.TryGetValue(panelId, out var ctrl) && IsInstanceValid(ctrl) && ctrl.GetParent() != entry.Dock)
        {
            ctrl.GetParent()?.RemoveChild(ctrl);
            entry.Dock.AddChild(ctrl);
        }
        _panelControls.Remove(panelId);
        if (IsInstanceValid(entry.Dock))
        {
            RemoveDock(entry.Dock);
            entry.Dock.QueueFree();
        }
        _mountedDocks.Remove(panelId);
        RegisteredCommands.Remove($"panel.{panelId}");
    }

    private void ApplyWorkspace(StudioWorkspaceId workspace, bool switchMainScreen)
    {
        _activeWorkspace = workspace;

        foreach (var spec in StudioWorkspacePresets.All)
        {
            if (_workspaceButtons.TryGetValue(spec.Id, out var btn))
            {
                StudioTheme.ApplyWorkspaceTabStyle(btn, spec.Id == workspace, spec.Category);
            }
        }

        bool useCenter = _studioModeEnabled && StudioCenterWorkspace.UsesFullScreenCenter(workspace);
        if (useCenter && _centerWorkspace != null && IsInstanceValid(_centerWorkspace))
        {
            _centerWorkspace.ShowWorkspace(workspace, _mountedDocks, _panelControls);
            _centerWorkspace.Visible = true;
            foreach (var (_, entry) in _mountedDocks)
            {
                if (IsInstanceValid(entry.Dock))
                    entry.Dock.Visible = false;
            }
            EditorInterface.Singleton.DistractionFreeMode = true;
            EditorInterface.Singleton.SetMainScreenEditor("Garden Studio");
        }
        else
        {
            _centerWorkspace?.ReturnAllPanelsToDocks(_mountedDocks, _panelControls);
            if (_centerWorkspace != null && IsInstanceValid(_centerWorkspace))
                _centerWorkspace.Visible = false;
            EditorInterface.Singleton.DistractionFreeMode = false;

            foreach (var (_, entry) in _mountedDocks)
            {
                if (!IsInstanceValid(entry.Dock)) continue;
                bool show = !_studioModeEnabled || StudioWorkspacePresets.IsPanelVisibleInWorkspace(entry.Descriptor, workspace);
                entry.Dock.Visible = show;
            }

            if (switchMainScreen)
            {
                var spec = StudioWorkspacePresets.Get(workspace);
                EditorInterface.Singleton.SetMainScreenEditor(spec.PreferredMainScreen);
            }
        }

        _registrar.WelcomeDock?.SetWorkspaceTip(workspace);
        _boundBus?.SetWorkspace(workspace.ToString());
        WorkspaceActivated?.Invoke(workspace);
        RefreshStatusBar();
    }

    private void ToggleStudioMode()
    {
        _studioModeEnabled = !_studioModeEnabled;
        if (_studioModeBtn != null) _studioModeBtn.ButtonPressed = _studioModeEnabled;
        ApplyStudioMode();
    }

    private void ApplyStudioMode()
    {
        ApplyWorkspace(_activeWorkspace, switchMainScreen: false);
        StudioModeChanged?.Invoke(_studioModeEnabled);
        RefreshStatusBar();
    }

    private void TriggerPlayHere()
    {
        if (PlayHereRequested != null)
        {
            PlayHereRequested.Invoke();
            return;
        }

        Radicle.Interop.FormKey? cellKey = _registrar.CellPropertiesDock?.Model.RecordKey;
        string? activePlugin = _boundSession?.ActivePluginName;
        var result = PlayInEditorController.Launch(
            cellFormKey: cellKey,
            worldspaceFormKey: null,
            cameraPosition: Vector3.Zero,
            cameraRotationRad: Vector3.Zero,
            activePluginPath: activePlugin,
            hasUnsavedEdits: _boundJournal?.IsDirty ?? false);
        if (!result.Launched)
            GD.PushWarning(result.StatusMessage);
    }

    private void RefreshStatusBar()
    {
        var snapshot = StatusProvider?.Invoke() ?? new StudioStatusSnapshot(
            ProfileName: "Default",
            LoadOrderCount: 0,
            ActivePluginName: string.Empty,
            IsDirty: false,
            UndoDepth: 0,
            ValidationErrorCount: 0,
            ValidationWarningCount: 0,
            StudioModeEnabled: _studioModeEnabled);

        snapshot = snapshot with { StudioModeEnabled = _studioModeEnabled };
        _statusBar?.ApplySnapshot(snapshot);

        if (_activePluginPill != null)
        {
            bool hasPlugin = !string.IsNullOrWhiteSpace(snapshot.ActivePluginName);
            string dirtyMark = snapshot.IsDirty ? " *" : string.Empty;
            _activePluginPill.Text = hasPlugin ? $"{snapshot.ActivePluginName}{dirtyMark}" : "No Active Plugin";
            Color tint = !hasPlugin
                ? StudioTheme.TextMuted
                : snapshot.IsDirty ? StudioTheme.StatusWarning : StudioTheme.StatusOk;
            StudioTheme.ApplyPillButtonStyle(_activePluginPill, tint);
        }
    }

    private IReadOnlyList<StudioCommandEntry> GetAllCommands() =>
        RegisteredCommands.Values.OrderBy(c => c.Category).ThenBy(c => c.Label).ToList();
}
#endif