#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth;

[Tool]
public partial class WorldspacePanel : VBoxContainer
{
    private LineEdit _mo2Field = null!;
    private LineEdit _profileField = null!;
    private LineEdit _dataFolderField = null!;
    private Label _statusLabel = null!;
    private readonly DropdownGroup _dropdowns = new();
    private DropdownGroup.Entry _worldspaceDrop = null!;
    private string _selectedWorldspaceKey = "";
    private SpinBox _centerXSpin = null!;
    private SpinBox _centerYSpin = null!;
    private SpinBox _radiusSpin = null!;
    private Button _compileButton = null!;
    private Button _loadButton = null!;
    private Button _openButton = null!;
    private PanelContainer _progressCard = null!;
    private ProgressBar _progressBar = null!;
    private Label _progressDetail = null!;
    private Button _cancelButton = null!;

    private CompileJob? _job;
    private readonly EditorWorldspacePipeline _worldspacePipeline = new();
    private HeadlessJob? _headless;

    private RadicleEnvironment? _env;
    private readonly List<(string FormKey, string? EditorId)> _worldspaces = new();

    public override void _Ready()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        var background = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        background.AddThemeStyleboxOverride("panel", EditorUx.Fill(EditorUx.Base, EditorUx.Base, 0, 0));
        AddChild(background);

        var margin = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (var side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            margin.AddThemeConstantOverride(side, EditorUx.Px(12));
        background.AddChild(margin);

        var root = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", EditorUx.Px(10));
        margin.AddChild(root);

        var card = EditorUx.CardPanel();
        root.AddChild(card);
        var cardColumn = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        cardColumn.AddThemeConstantOverride("separation", EditorUx.Px(8));
        card.AddChild(cardColumn);

        var titleRow = new HBoxContainer();
        titleRow.AddChild(EditorUx.SectionTitle("Environment"));
        titleRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _statusLabel = EditorUx.StatusPill("No environment loaded.");
        titleRow.AddChild(_statusLabel);
        cardColumn.AddChild(titleRow);

        var hint = new Label
        {
            Text = "Leave blank to load the vanilla Fallout 4 install. Fill the MO2 fields to browse a modlist.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(560), 0),
        };
        hint.AddThemeColorOverride("font_color", EditorUx.TextMuted);
        hint.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        cardColumn.AddChild(hint);

        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", EditorUx.Px(8));
        grid.AddThemeConstantOverride("v_separation", EditorUx.Px(6));
        cardColumn.AddChild(grid);
        _mo2Field = AddPathRow(grid, "MO2 Instance Path", "");
        _profileField = AddTextRow(grid, "MO2 Profile", "");
        _dataFolderField = AddPathRow(grid, "Data Folder Override", "");

        var loadRow = new HBoxContainer();
        cardColumn.AddChild(loadRow);
        loadRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _loadButton = EditorUx.SecondaryButton("Load Environment");
        _loadButton.CustomMinimumSize = new Vector2(EditorUx.Px(150), EditorUx.Px(28));
        _loadButton.Pressed += OnLoadPressed;
        loadRow.AddChild(_loadButton);

        var areaCard = EditorUx.CardPanel();
        root.AddChild(areaCard);
        var areaColumn = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        areaColumn.AddThemeConstantOverride("separation", EditorUx.Px(8));
        areaCard.AddChild(areaColumn);
        areaColumn.AddChild(EditorUx.SectionTitle("Area"));

        var wsRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        areaColumn.AddChild(wsRow);
        wsRow.AddChild(EditorUx.FieldLabel("Worldspace"));
        var dropdownBodies = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _worldspaceDrop = _dropdowns.Make(wsRow, dropdownBodies, "Pick the worldspace to compile from.", 260);
        _worldspaceDrop.Header.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _worldspaceDrop.Header.CustomMinimumSize = new Vector2(0, EditorUx.Px(28));
        areaColumn.AddChild(dropdownBodies);

        var areaRow = new HBoxContainer();
        areaColumn.AddChild(areaRow);
        areaRow.AddChild(EditorUx.FieldLabel("Center grid  X"));
        _centerXSpin = new SpinBox { MinValue = -128, MaxValue = 128, Step = 1, Value = 0 };
        areaRow.AddChild(_centerXSpin);
        areaRow.AddChild(new Label { Text = "Y" });
        _centerYSpin = new SpinBox { MinValue = -128, MaxValue = 128, Step = 1, Value = 0 };
        areaRow.AddChild(_centerYSpin);
        areaRow.AddChild(new Label { Text = "  Radius" });
        _radiusSpin = new SpinBox { MinValue = 0, MaxValue = 32, Step = 1, Value = 1 };
        _radiusSpin.TooltipText = "Chebyshev ring radius. <= 1 compiles synchronously here; larger spawns a headless job.";
        areaRow.AddChild(_radiusSpin);

        var hintOpen = new Label
        {
            Text = "Open builds a preview.tscn (streamer + sun + sky) next to the manifest and opens it; " +
                   "fly the editor camera and cells stream in around it.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(560), 0),
        };
        hintOpen.AddThemeColorOverride("font_color", EditorUx.TextMuted);
        hintOpen.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        areaColumn.AddChild(hintOpen);
        root.AddChild(LayerCard());

        _progressCard = EditorUx.CardPanel();
        _progressCard.Visible = false;
        root.AddChild(_progressCard);
        var progressColumn = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        progressColumn.AddThemeConstantOverride("separation", EditorUx.Px(6));
        _progressCard.AddChild(progressColumn);

        var progressHeader = new HBoxContainer();
        progressColumn.AddChild(progressHeader);
        progressHeader.AddChild(EditorUx.SectionTitle("Progress"));
        progressHeader.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _cancelButton = EditorUx.SecondaryButton("Cancel");
        _cancelButton.CustomMinimumSize = new Vector2(EditorUx.Px(90), EditorUx.Px(26));
        _cancelButton.Pressed += OnCancelPressed;
        progressHeader.AddChild(_cancelButton);

        _progressBar = new ProgressBar { MinValue = 0, MaxValue = 100, Value = 0, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _progressBar.CustomMinimumSize = new Vector2(0, EditorUx.Px(18));
        _progressBar.AddThemeStyleboxOverride("background", EditorUx.Fill(EditorUx.CardPressed, EditorUx.Border, 1, 3));
        _progressBar.AddThemeStyleboxOverride("fill", EditorUx.Fill(EditorUx.Accent, EditorUx.Accent, 0, 3));
        _progressBar.AddThemeColorOverride("font_color", EditorUx.TextTitle);
        _progressBar.AddThemeFontSizeOverride("font_size", EditorUx.Px(10));
        progressColumn.AddChild(_progressBar);

        _progressDetail = new Label
        {
            Text = "",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(560), 0),
        };
        _progressDetail.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        _progressDetail.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        progressColumn.AddChild(_progressDetail);

        SetProcess(false);

        root.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });
        root.AddChild(EditorUx.Divider());

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", EditorUx.Px(8));
        root.AddChild(actionRow);
        actionRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _compileButton = EditorUx.SecondaryButton("Compile Area");
        _compileButton.CustomMinimumSize = new Vector2(EditorUx.Px(130), EditorUx.Px(30));
        _compileButton.Disabled = true;
        _compileButton.Pressed += OnCompileAreaPressed;
        actionRow.AddChild(_compileButton);
        _openButton = EditorUx.PrimaryButton("Open Worldspace (streaming preview)");
        _openButton.CustomMinimumSize = new Vector2(EditorUx.Px(240), EditorUx.Px(30));
        _openButton.Disabled = true;
        _openButton.Pressed += OnOpenPressed;
        actionRow.AddChild(_openButton);
    }

    private static LineEdit AddPathRow(GridContainer grid, string label, string initialValue)
    {
        grid.AddChild(EditorUx.FieldLabel(label));
        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var field = EditorUx.Field("", "Folder");
        field.Text = initialValue;
        row.AddChild(field);
        var browseButton = EditorUx.SecondaryButton("...");
        browseButton.CustomMinimumSize = new Vector2(EditorUx.Px(30), EditorUx.Px(28));
        browseButton.TooltipText = "Browse...";
        browseButton.Pressed += () =>
        {
            var fileDialog = new EditorFileDialog
            {
                FileMode = EditorFileDialog.FileModeEnum.OpenDir,
                Access = EditorFileDialog.AccessEnum.Filesystem,
                CurrentDir = string.IsNullOrWhiteSpace(field.Text) ? "" : field.Text,
            };
            fileDialog.DirSelected += dir => { field.Text = dir; fileDialog.QueueFree(); };
            fileDialog.Canceled += fileDialog.QueueFree;
            EditorInterface.Singleton.GetBaseControl().AddChild(fileDialog);
            fileDialog.PopupCentered(new Vector2I(800, 600));
        };
        row.AddChild(browseButton);
        grid.AddChild(row);
        return field;
    }

    private static LineEdit AddTextRow(GridContainer grid, string label, string initialValue)
    {
        grid.AddChild(EditorUx.FieldLabel(label));
        var field = EditorUx.Field();
        field.Text = initialValue;
        grid.AddChild(field);
        return field;
    }

    private async void OnLoadPressed()
    {
        _loadButton.Disabled = true;
        _statusLabel.Text = "Loading...";
        _dropdowns.SetItems(_worldspaceDrop, System.Array.Empty<(string, string)>(), _ => { });
        _selectedWorldspaceKey = "";
        _worldspaces.Clear();
        _compileButton.Disabled = true;
        _openButton.Disabled = true;
        _env = null;
        _worldspacePipeline.ResetHeightCache();

        try
        {
            var (env, plugins) = await CellEnvironment.LoadAsync(_mo2Field.Text, _profileField.Text, _dataFolderField.Text);
            if (!IsInstanceValid(this)) return;

            _env = env;
            foreach (var ws in EditorWorldspacePipeline.ListWorldspaces())
                _worldspaces.Add(ws);
            _worldspaces.Sort((a, b) =>
                string.Compare(a.EditorId ?? a.FormKey, b.EditorId ?? b.FormKey, StringComparison.OrdinalIgnoreCase));

            var items = new List<(string, string)>();
            foreach (var (fk, eid) in _worldspaces)
                items.Add((string.IsNullOrEmpty(eid) ? fk : $"{eid}  ({fk})", fk));
            _dropdowns.SetItems(_worldspaceDrop, items, key =>
            {
                _selectedWorldspaceKey = key;
                UpdateActionState();
            });
            _selectedWorldspaceKey = _worldspaceDrop.Key;

            _statusLabel.Text = $"{plugins.Count} plugin(s), {_worldspaces.Count} worldspace(s).";
            UpdateActionState();
        }
        catch (Exception ex) when (EditorRecordSession.IsStaleLoad(ex))
        {
            if (IsInstanceValid(this)) _statusLabel.Text = ex.Message;
        }
        catch (Exception ex)
        {
            if (!IsInstanceValid(this)) return;
            _statusLabel.Text = $"FAILED: {ex.Message}";
            GD.PrintErr($"Worldspace Panel: {ex}");
        }
        finally
        {
            if (IsInstanceValid(this)) _loadButton.Disabled = false;
        }
    }

    private void UpdateActionState()
    {
        bool busy = _job != null || _headless != null;
        bool haveWs = EditorRecordSession.IsCurrent(_env) && _worldspaces.Count > 0 && !string.IsNullOrEmpty(_selectedWorldspaceKey);
        _compileButton.Disabled = busy || !haveWs;
        _openButton.Disabled = busy || !haveWs;
    }

    private (string FormKey, string? EditorId)? SelectedWorldspace()
    {
        foreach (var ws in _worldspaces)
        {
            if (ws.FormKey == _selectedWorldspaceKey) return ws;
        }
        return null;
    }


    private void OnOpenPressed()
    {
        if (CellEnvironment.NotReady(_env) is { } notReady) { _statusLabel.Text = notReady; return; }
        var sel = SelectedWorldspace();
        if (sel == null) { _statusLabel.Text = "Select a worldspace first."; return; }

        try
        {
            if (EditorWorldspacePipeline.DirectoryName(sel.Value.FormKey) is not { } wsDirName)
            { _statusLabel.Text = $"Could not resolve worldspace '{sel.Value.FormKey}'."; return; }

            var previewRel = EditorWorldspacePipeline.PreparePreview(wsDirName);
            if (previewRel == null)
            {
                _statusLabel.Text = $"No manifest for '{wsDirName}' yet. Compile an area first.";
                return;
            }

            EditorAssetCache.OpenSceneInEditor(previewRel);
            _statusLabel.Text = $"Opened streaming preview for '{wsDirName}' (staged copy - edits are not written back to the cache). Fly the editor camera to stream cells.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"FAILED: {ex.Message}";
            GD.PrintErr($"Worldspace Panel: {ex}");
        }
    }
}
#endif
