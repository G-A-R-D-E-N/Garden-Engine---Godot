#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

[Tool]
public partial class HkxImportPanel : Node
{
    private const string AnimationsArchiveName = "Fallout4 - Animations.ba2";

    // ── BA2 Archive Importer ──
    private LineEdit    _ba2PathEdit        = null!;
    private LineEdit    _searchFilterEdit   = null!;
    private ItemList    _ba2HkxList         = null!;
    private CheckBox    _autoSkeletonBox    = null!;
    private CheckBox    _ba2PreserveDirsBox = null!;
    private CheckBox    _ba2ExportAnimLibBox= null!;
    private LineEdit    _ba2TargetResDir    = null!;
    private Button      _loadBa2Btn         = null!;
    private Button      _importBa2AnimBtn   = null!;
    private RichTextLabel _ba2LogConsole    = null!;

    // ── Character Rig Pipeline ──
    private Button        _rigBuildBtn        = null!;
    private RichTextLabel _rigLogConsole      = null!;
    private List<string>  _availableActors    = new();
    private readonly HashSet<string> _selectedActors = new(StringComparer.OrdinalIgnoreCase);
    private ItemList      _actorList          = null!;

    // ── 1-Click Player Rig Tester ──
    private Button        _testBuildBtn       = null!;
    private RichTextLabel _testLogConsole     = null!;

    private FileDialog  _filePicker         = null!;
    private string      _currentPickTarget  = "";
    private List<EditorHkxEntry> _currentBa2Entries = new();
    private readonly HashSet<string> _selectedEntries = new(StringComparer.OrdinalIgnoreCase);
    private bool        _updatingList       = false;
    private Ba2ScanIdentity? _scannedBa2;
    private bool        _buildRunning;
    private int         _scanGeneration;

    // ── Progress UI ──
    private AcceptDialog? _progressDialog;
    private Label?        _progressLabel;
    private ProgressBar?  _progressSubBar;

    public void AddTabsTo(TabContainer tabContainer)
    {
        tabContainer.AddChild(ScrollTab("BA2 Archive Importer", BuildBa2Tab));
        tabContainer.AddChild(ScrollTab("Character Rig Pipeline", BuildRigTab));
        tabContainer.AddChild(ScrollTab("1-Click Player Rig Tester", BuildTestTab));

        _filePicker = new FileDialog();
        _filePicker.FileSelected  += OnFileSelected;
        _filePicker.FilesSelected += OnFilesSelected;
        _filePicker.DirSelected   += OnDirSelected;
        AddChild(_filePicker);

        ScanBa2(_ba2PathEdit.Text.Trim(), false);
    }

    internal static ScrollContainer ScrollTab(string name, Action<VBoxContainer> build)
    {
        var scroll = new ScrollContainer
        {
            Name = name,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical   = Control.SizeFlags.ExpandFill,
        };

        var content = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical   = Control.SizeFlags.ExpandFill,
        };
        scroll.AddChild(content);
        build(content);
        return scroll;
    }

    // ═══════════════════════════════════════════════════════════════
    // File Picker
    // ═══════════════════════════════════════════════════════════════

    private void OpenPicker(string key)
    {
        _currentPickTarget = key;
        _filePicker.ClearFilters();

        switch (key)
        {
            case "PickBa2OutDir":
                _filePicker.FileMode = FileDialog.FileModeEnum.OpenDir;
                _filePicker.Access   = FileDialog.AccessEnum.Resources;
                break;
            case "PickBa2File":
                _filePicker.FileMode = FileDialog.FileModeEnum.OpenFile;
                _filePicker.Access   = FileDialog.AccessEnum.Filesystem;
                _filePicker.AddFilter("*.ba2", "Bethesda Archive 2");
                break;
        }
        _filePicker.PopupCenteredRatio(0.72f);
    }

    private void OnFileSelected(string path)
    {
        switch (_currentPickTarget)
        {
            case "PickBa2File":
                _ba2PathEdit.Text = path;
                OnBa2PathChanged(path);
                break;
        }
    }

    private void OnFilesSelected(string[] paths)
    {
    }

    private void OnDirSelected(string path)
    {
        switch (_currentPickTarget)
        {
            case "PickBa2OutDir": _ba2TargetResDir.Text = path; break;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Utility helpers
    // ═══════════════════════════════════════════════════════════════

    private LineEdit CreateFileRow(VBoxContainer p, string label, string key, string hint)
    {
        var row = new HBoxContainer();
        row.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(130, 0) });
        var edit = new LineEdit { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, PlaceholderText = hint };
        var btn  = new Button  { Text = "Browse..." };
        btn.Pressed += () => OpenPicker(key);
        row.AddChild(edit);
        row.AddChild(btn);
        p.AddChild(row);
        return edit;
    }

    private static void AddTitle(VBoxContainer p, string text) =>
        p.AddChild(new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center });

    private static CheckBox MakeCheckBox(string text, bool on) =>
        new CheckBox { Text = text, ButtonPressed = on };

    private bool TryBeginBuild()
    {
        if (_buildRunning) return false;
        _buildRunning = true;
        SetBuildButtonsDisabled(true);
        return true;
    }

    private void EndBuild()
    {
        _buildRunning = false;
        SetBuildButtonsDisabled(false);
    }

    private void SetBuildButtonsDisabled(bool disabled)
    {
        foreach (Button? button in new[] { _rigBuildBtn, _testBuildBtn })
        {
            if (button != null && GodotObject.IsInstanceValid(button)) button.Disabled = disabled;
        }
    }

    private void CompleteBuild(string? stagingDir, RigBuildReport report, string? fatal, string title, Action<string> log)
    {
        if (stagingDir != null)
        {
            string? cleanupError = StagingDirectory.TryDelete(stagingDir);
            if (cleanupError != null)
            {
                GD.PrintErr($"{title}: could not remove temporary files in {stagingDir}: {cleanupError}");
                log($"[color=#ffcc66]Warning: could not remove temporary files in {stagingDir}: {cleanupError}[/color]");
            }
        }
        if (!GodotObject.IsInstanceValid(this)) return;

        try
        {
            HideProgress();
            if (fatal != null) log($"[color=#ff7777]{title} failed: {fatal}[/color]");
            else if (report.Succeeded) log($"[color=#a8e6a3]\n{title} completed successfully: {report.Summary()}[/color]");
            else log($"[color=#ff7777]\n{title} finished with problems: {report.Summary()}[/color]");
            EditorInterface.Singleton.GetResourceFilesystem().Scan();
        }
        finally
        {
            EndBuild();
        }
    }

    private void Log(RichTextLabel rt, string msg)    => rt.AppendText(msg + "\n");
    private void LogBa2(string msg)                   => _ba2LogConsole.AppendText(msg + "\n");

    private void LogBa2Deferred(string msg) => LogDeferred(() => _ba2LogConsole, LogBa2, msg);

    private void LogRigDeferred(string msg) => LogDeferred(() => _rigLogConsole, LogRig, msg);

    private void LogTestDeferred(string msg) => LogDeferred(() => _testLogConsole, LogTest, msg);

    private static void LogDeferred(Func<RichTextLabel> console, Action<string> write, string msg)
    {
        Callable.From(() =>
        {
            RichTextLabel label = console();
            if (label != null && GodotObject.IsInstanceValid(label)) write(msg);
        }).CallDeferred();
    }

    private static string OrDefault(string? s, string def) =>
        string.IsNullOrWhiteSpace(s) ? def : s.Trim();

    private static string FindDefaultBa2Path()
    {
        var root = EditorHkxPipeline.Fo4InstallRoot();
        if (!string.IsNullOrWhiteSpace(root))
        {
            var p = Path.Combine(root, "Data", AnimationsArchiveName);
            if (File.Exists(p)) return p;
        }
        return "";
    }

    private RigBuildProgress DeferredProgress() => new(
        (title, maxValue) => CallDeferred("ShowProgress", title, maxValue),
        (value, statusText) => CallDeferred("UpdateProgress", value, statusText));

    private void ShowProgress(string title, int maxValue)
    {
        if (_progressDialog != null && GodotObject.IsInstanceValid(_progressDialog))
        {
            _progressDialog.QueueFree();
        }

        _progressDialog = new AcceptDialog
        {
            Title = title,
            OkButtonText = "Run in Background",
            Exclusive = true
        };

        var vb = new VBoxContainer { CustomMinimumSize = new Vector2(400, 80) };
        _progressDialog.AddChild(vb);

        _progressLabel = new Label
        {
            Text = "Preparing extraction...",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        vb.AddChild(_progressLabel);

        _progressSubBar = new ProgressBar
        {
            MinValue = 0,
            MaxValue = maxValue > 0 ? maxValue : 100,
            Value = 0,
            CustomMinimumSize = new Vector2(0, 24)
        };
        vb.AddChild(_progressSubBar);

        _progressDialog.Confirmed += () => {
            _progressDialog = null;
        };

        EditorInterface.Singleton.GetBaseControl().AddChild(_progressDialog);
        _progressDialog.PopupCentered();
    }

    private void UpdateProgress(int value, string statusText)
    {
        if (_progressDialog == null || !GodotObject.IsInstanceValid(_progressDialog)) return;

        if (_progressSubBar != null && GodotObject.IsInstanceValid(_progressSubBar))
        {
            _progressSubBar.Value = value;
        }

        if (_progressLabel != null && GodotObject.IsInstanceValid(_progressLabel))
        {
            _progressLabel.Text = statusText;
        }
    }

    private void HideProgress()
    {
        if (_progressDialog != null && GodotObject.IsInstanceValid(_progressDialog))
        {
            _progressDialog.QueueFree();
            _progressDialog = null;
        }
        _progressLabel = null;
        _progressSubBar = null;
    }
}
#endif
