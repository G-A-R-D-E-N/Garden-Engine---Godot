#if TOOLS
using System;
using Godot;
using OpenCommonwealth.Editor.Assets;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Assets;

/// <summary>
/// Tabbed studio for BA2 archive packing (GNRL &amp; DX10), audio pipeline inspection
/// (WAV/xWMA/FUZ/LIP), save orphan scanning, and release preflight/MO2 packaging.
/// </summary>
[Tool]
public partial class ArchiveAudioPackageDock : VBoxContainer
{
    public const string PanelId = "garden_studio.archive_package";

    private readonly MediaPipelineModel _mediaModel = new();
    private SaveInspectReport? _saveReport;
    private readonly ModReleasePlan _releasePlan = new();

    // BA2 controls
    private readonly LineEdit _ba2NameEdit;
    private readonly OptionButton _ba2FormatOption;
    private readonly CheckBox _ba2CompressCheck;
    private readonly Tree _ba2EntryTree;
    private readonly Label _ba2StatusPill;

    // Audio controls
    private readonly Tree _audioTree;

    // Save cleaner controls
    private readonly Label _saveSummaryLabel;
    private readonly Tree _orphanTree;

    // Release packager controls
    private readonly LineEdit _modNameEdit;
    private readonly LineEdit _modVersionEdit;
    private readonly LineEdit _activePluginEdit;
    private readonly Tree _preflightTree;
    private readonly Label _preflightPill;

    public MediaPipelineModel MediaModel => _mediaModel;
    public ModReleasePlan ReleasePlan => _releasePlan;

    public event Action<Ba2PackPlan>? Ba2PackRequested;
    public event Action<AudioAssetItem>? AudioPreviewRequested;
    public event Action? SaveScanRequested;
    public event Action<SaveCleanPlan>? SaveCleanRequested;
    public event Action<ModReleasePlan>? ReleaseBuildRequested;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Archive / Audio / Package",
        IconName = "assets",
        FallbackEditorIcon = "Package",
        Category = StudioCategory.Diagnostics,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces = [StudioWorkspaceId.AssetsAndPackaging],
        Order = 30,
        Factory = () => new ArchiveAudioPackageDock(),
    };

    public ArchiveAudioPackageDock()
    {
        Name = "ArchiveAudioPackageDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var tabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(tabs);

        // --- Tab 1: BA2 Archives ---
        var ba2Tab = new VBoxContainer { Name = "BA2 Archives" };
        ba2Tab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var ba2Form = new GridContainer { Columns = 2 };
        ba2Form.AddThemeConstantOverride("h_separation", StudioTheme.Px(8));
        ba2Form.AddThemeConstantOverride("v_separation", StudioTheme.Px(4));

        ba2Form.AddChild(StudioTheme.FieldLabel("Archive Name"));
        _ba2NameEdit = StudioTheme.Field("MyMod - Main.ba2");
        ba2Form.AddChild(_ba2NameEdit);

        ba2Form.AddChild(StudioTheme.FieldLabel("Format"));
        _ba2FormatOption = new OptionButton();
        _ba2FormatOption.AddItem("General (GNRL)", (int)Ba2ArchiveFormat.General);
        _ba2FormatOption.AddItem("Textures (DX10)", (int)Ba2ArchiveFormat.Textures);
        ba2Form.AddChild(_ba2FormatOption);

        ba2Form.AddChild(StudioTheme.FieldLabel("Compression"));
        _ba2CompressCheck = new CheckBox { Text = "Compress entries", ButtonPressed = true };
        ba2Form.AddChild(_ba2CompressCheck);
        ba2Tab.AddChild(ba2Form);

        var ba2Bar = new HBoxContainer();
        ba2Bar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var validateBa2Btn = StudioTheme.SecondaryButton("Validate");
        validateBa2Btn.Pressed += OnValidateBa2Pressed;
        ba2Bar.AddChild(validateBa2Btn);

        var packBa2Btn = StudioTheme.PrimaryButton("Pack BA2", StudioTheme.CategoryAccent(StudioCategory.AssetsAudio), 100);
        packBa2Btn.Pressed += OnPackBa2Pressed;
        ba2Bar.AddChild(packBa2Btn);

        _ba2StatusPill = StudioTheme.StatusPill("0 entries", StudioTheme.TextMeta);
        ba2Bar.AddChild(_ba2StatusPill);
        ba2Tab.AddChild(ba2Bar);

        _ba2EntryTree = CreateGrid("Virtual Path", "Source", "Size");
        ba2Tab.AddChild(_ba2EntryTree);
        tabs.AddChild(ba2Tab);

        // --- Tab 2: Audio ---
        var audioTab = new VBoxContainer { Name = "Audio (WAV/xWMA/FUZ)" };
        audioTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var previewBtn = StudioTheme.SecondaryButton("Preview Selected");
        previewBtn.Pressed += OnPreviewAudioPressed;
        audioTab.AddChild(previewBtn);

        _audioTree = CreateGrid("Path", "Format", "Duration", "LIP");
        audioTab.AddChild(_audioTree);
        tabs.AddChild(audioTab);

        // --- Tab 3: Save Cleaner ---
        var saveTab = new VBoxContainer { Name = "Save Cleaner" };
        saveTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var saveBar = new HBoxContainer();
        saveBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var scanSaveBtn = StudioTheme.SecondaryButton("Scan .fos Save");
        scanSaveBtn.Pressed += () => SaveScanRequested?.Invoke();
        saveBar.AddChild(scanSaveBtn);

        var cleanSaveBtn = StudioTheme.PrimaryButton("Build Clean Plan", StudioTheme.CategoryAccent(StudioCategory.Diagnostics), 130);
        cleanSaveBtn.Pressed += OnCleanSavePressed;
        saveBar.AddChild(cleanSaveBtn);
        saveTab.AddChild(saveBar);

        _saveSummaryLabel = new Label { Text = "No save report loaded." };
        _saveSummaryLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        saveTab.AddChild(_saveSummaryLabel);

        _orphanTree = CreateGrid("Instance ID", "Script", "Owner", "Reason");
        saveTab.AddChild(_orphanTree);
        tabs.AddChild(saveTab);

        // --- Tab 4: Release Packager ---
        var relTab = new VBoxContainer { Name = "Release Packager" };
        relTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var relForm = new GridContainer { Columns = 2 };
        relForm.AddThemeConstantOverride("h_separation", StudioTheme.Px(8));
        relForm.AddThemeConstantOverride("v_separation", StudioTheme.Px(4));

        relForm.AddChild(StudioTheme.FieldLabel("Mod Name"));
        _modNameEdit = StudioTheme.Field("MyMod");
        relForm.AddChild(_modNameEdit);

        relForm.AddChild(StudioTheme.FieldLabel("Version"));
        _modVersionEdit = StudioTheme.Field("1.0.0");
        relForm.AddChild(_modVersionEdit);

        relForm.AddChild(StudioTheme.FieldLabel("Active Plugin"));
        _activePluginEdit = StudioTheme.Field("MyMod.esp");
        relForm.AddChild(_activePluginEdit);
        relTab.AddChild(relForm);

        var relBar = new HBoxContainer();
        relBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var preflightBtn = StudioTheme.SecondaryButton("Run Preflight");
        preflightBtn.Pressed += OnRunPreflightPressed;
        relBar.AddChild(preflightBtn);

        var buildBtn = StudioTheme.PrimaryButton("Build MO2 Package", StudioTheme.CategoryAccent(StudioCategory.Diagnostics), 145);
        buildBtn.Pressed += OnBuildReleasePressed;
        relBar.AddChild(buildBtn);

        _preflightPill = StudioTheme.StatusPill("Not checked", StudioTheme.TextMeta);
        relBar.AddChild(_preflightPill);
        relTab.AddChild(relBar);

        _preflightTree = CreateGrid("Severity", "Code", "Message");
        relTab.AddChild(_preflightTree);
        tabs.AddChild(relTab);
    }

    public void RefreshBa2Entries()
    {
        _ba2EntryTree.Clear();
        var root = _ba2EntryTree.CreateItem();
        foreach (var entry in _mediaModel.PackPlan.Entries)
        {
            var item = _ba2EntryTree.CreateItem(root);
            item.SetText(0, entry.VirtualPath);
            item.SetText(1, entry.SourcePath);
            item.SetText(2, $"{entry.SizeBytes} B");
        }
        _ba2StatusPill.Text = $"{_mediaModel.PackPlan.Entries.Count} entries";
    }

    public void RefreshAudioItems()
    {
        _audioTree.Clear();
        var root = _audioTree.CreateItem();
        for (int i = 0; i < _mediaModel.AudioItems.Count; i++)
        {
            var audio = _mediaModel.AudioItems[i];
            var item = _audioTree.CreateItem(root);
            item.SetText(0, audio.Path);
            item.SetText(1, audio.Format.ToString().ToUpperInvariant());
            item.SetText(2, $"{audio.DurationSec:0.00}s");
            item.SetText(3, audio.HasLipData ? "Yes" : "No");
            item.SetMetadata(0, i);
        }
    }

    public void LoadSaveReport(SaveInspectReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        _saveReport = report;
        _saveSummaryLabel.Text = $"{report.SaveName} — {report.PlayerName} (Lv {report.Level}) | {report.ScriptInstanceCount} scripts, {report.OrphanedScriptCount} orphaned";

        _orphanTree.Clear();
        var root = _orphanTree.CreateItem();
        foreach (var orphan in report.UnattachedInstances)
        {
            var item = _orphanTree.CreateItem(root);
            item.SetText(0, orphan.InstanceId.ToString());
            item.SetText(1, orphan.ScriptName);
            item.SetText(2, orphan.OwnerFormKey);
            item.SetText(3, orphan.Reason);
        }
    }

    private void SyncBa2Plan()
    {
        _mediaModel.PackPlan.ArchiveName = _ba2NameEdit.Text;
        _mediaModel.PackPlan.Format = (Ba2ArchiveFormat)_ba2FormatOption.GetSelectedId();
        _mediaModel.PackPlan.Compression = _ba2CompressCheck.ButtonPressed;
    }

    private void OnValidateBa2Pressed()
    {
        SyncBa2Plan();
        var result = _mediaModel.PackPlan.Validate();
        _ba2StatusPill.Text = result.IsValid
            ? $"Valid ({result.Warnings.Count} warn)"
            : $"{result.Errors.Count} error(s)";
    }

    private void OnPackBa2Pressed()
    {
        SyncBa2Plan();
        var result = _mediaModel.PackPlan.Validate();
        if (!result.IsValid)
        {
            _ba2StatusPill.Text = $"{result.Errors.Count} error(s)";
            return;
        }
        Ba2PackRequested?.Invoke(_mediaModel.PackPlan);
    }

    private void OnPreviewAudioPressed()
    {
        var selected = _audioTree.GetSelected();
        if (selected == null) return;
        int index = selected.GetMetadata(0).AsInt32();
        if (index >= 0 && index < _mediaModel.AudioItems.Count)
            AudioPreviewRequested?.Invoke(_mediaModel.AudioItems[index]);
    }

    private void OnCleanSavePressed()
    {
        if (_saveReport == null) return;
        var plan = _saveReport.CleanPlan(createBackup: true);
        _saveSummaryLabel.Text = plan.Summary;
        SaveCleanRequested?.Invoke(plan);
    }

    private void OnRunPreflightPressed()
    {
        _releasePlan.ModName = _modNameEdit.Text;
        _releasePlan.Version = _modVersionEdit.Text;
        _releasePlan.ActivePluginPath = _activePluginEdit.Text;
        bool ready = _releasePlan.ValidateReady();

        _preflightTree.Clear();
        var root = _preflightTree.CreateItem();
        foreach (var finding in _releasePlan.Findings)
        {
            var item = _preflightTree.CreateItem(root);
            item.SetText(0, finding.Severity.ToString());
            item.SetText(1, finding.Code);
            item.SetText(2, finding.Message);
        }
        _preflightPill.Text = ready ? "Ready" : "Blocked";
    }

    private void OnBuildReleasePressed()
    {
        OnRunPreflightPressed();
        if (_releasePlan.PreflightPassed)
            ReleaseBuildRequested?.Invoke(_releasePlan);
    }

    private static Tree CreateGrid(params string[] columns)
    {
        var tree = new Tree
        {
            Columns = columns.Length,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        for (int i = 0; i < columns.Length; i++)
            tree.SetColumnTitle(i, columns[i]);
        StudioTheme.StyleGrid(tree);
        return tree;
    }
}
#endif
