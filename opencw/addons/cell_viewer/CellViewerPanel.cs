#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace OpenCommonwealth;

[Tool]
public partial class CellViewerPanel : VBoxContainer
{
    private LineEdit _mo2Field = null!;
    private LineEdit _profileField = null!;
    private LineEdit _dataFolderField = null!;
    private Label _statusLabel = null!;
    private LineEdit _searchField = null!;
    private Tree _cellTree = null!;
    private Label _cellInfo = null!;
    private Button _compileButton = null!;
    private Button _loadButton = null!;

    private EditorRecordHandle? _env;
    private string? _selectedCellId;
    private int _pluginCount;
    private const int DisplayCap = 3000;

    private const int ColName = 0;
    private const int ColEditorId = 1;
    private const int ColFormKey = 2;
    private const int ColPlugin = 3;
    private const int ColLocation = 4;
    private const int ColumnCount = 5;
    private CheckBox _namedOnlyCheck = null!;
    private CheckBox _autoCompileCheck = null!;
    private readonly DropdownGroup _dropdowns = new();
    private DropdownGroup.Entry _kindDrop = null!;
    private DropdownGroup.Entry _worldspaceDrop = null!;
    private string _worldspaceFilter = "";
    private bool _exterior;
    private bool _loadedExterior;
    private List<EditorCellPipeline.EditorCellListing> _allCells = new();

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

        root.AddChild(BuildEnvironmentCard());

        var searchRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        searchRow.AddThemeConstantOverride("separation", EditorUx.Px(8));
        root.AddChild(searchRow);

        var dropdownBodies = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };

        _kindDrop = _dropdowns.Make(searchRow, dropdownBodies, "Interior cells, or exterior worldspace cells.", 0);
        _kindDrop.Header.CustomMinimumSize = new Vector2(EditorUx.Px(110), EditorUx.Px(28));
        _dropdowns.SetItems(_kindDrop, new[] { ("Interior", "interior"), ("Exterior", "exterior") }, key =>
        {
            _exterior = key == "exterior";
            LoadCellList(false);
        });

        _worldspaceDrop = _dropdowns.Make(searchRow, dropdownBodies, "Limit the list to one worldspace.", 220);
        _worldspaceDrop.Header.Visible = false;
        _worldspaceDrop.Header.CustomMinimumSize = new Vector2(EditorUx.Px(220), EditorUx.Px(28));

        _searchField = EditorUx.Field("Search by name, Editor ID, FormKey or grid \"4, 6\"", "Search");
        _searchField.TextChanged += _ => { _dropdowns.CloseAll(); RefreshList(); };
        searchRow.AddChild(_searchField);

        _namedOnlyCheck = new CheckBox
        {
            Text = "Named only",
            ButtonPressed = true,
            TooltipText = "Hide cells the game never names: pack-in dummy storage cells, test cells, and the tens of thousands "
                        + "of blank exterior grid squares. Exterior cells have no in-game name at all, so there this keeps "
                        + "only the ones an author gave an EditorID.",
        };
        _namedOnlyCheck.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        _namedOnlyCheck.AddThemeFontSizeOverride("font_size", EditorUx.Px(12));
        _namedOnlyCheck.Toggled += _ =>
        {
            if (Exterior) PopulateWorldspaces();
            RefreshList();
        };
        searchRow.AddChild(_namedOnlyCheck);

        root.AddChild(dropdownBodies);

        _cellTree = BuildCellTree();
        root.AddChild(_cellTree);

        _cellInfo = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        _cellInfo.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        _cellInfo.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        root.AddChild(_cellInfo);

        root.AddChild(EditorUx.Divider());

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", EditorUx.Px(8));
        root.AddChild(actionRow);
        actionRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _compileButton = EditorUx.PrimaryButton("Compile Selected && Open");
        _compileButton.Disabled = true;
        _compileButton.Pressed += OnCompilePressed;
        actionRow.AddChild(_compileButton);
    }

    private Control BuildEnvironmentCard()
    {
        var card = EditorUx.CardPanel();
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", EditorUx.Px(8));
        card.AddChild(column);

        var titleRow = new HBoxContainer();
        titleRow.AddChild(EditorUx.SectionTitle("Environment"));
        titleRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _statusLabel = EditorUx.StatusPill("No environment loaded.");
        titleRow.AddChild(_statusLabel);
        column.AddChild(titleRow);

        var hint = new Label
        {
            Text = "Leave blank to load the vanilla Fallout 4 install. Fill the MO2 fields to browse a modlist.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(560), 0),
        };
        hint.AddThemeColorOverride("font_color", EditorUx.TextMuted);
        hint.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        column.AddChild(hint);

        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", EditorUx.Px(8));
        grid.AddThemeConstantOverride("v_separation", EditorUx.Px(6));
        column.AddChild(grid);
        CellViewerSettings.Load();
        _mo2Field = AddPathRow(grid, "MO2 Instance Path", CellViewerSettings.Mo2Path);
        _profileField = AddTextRow(grid, "MO2 Profile", CellViewerSettings.Profile);
        _dataFolderField = AddPathRow(grid, "Data Folder Override", CellViewerSettings.DataFolder);

        var loadRow = new HBoxContainer();
        column.AddChild(loadRow);
        _autoCompileCheck = new CheckBox
        {
            Text = "Rebuild out-of-date cells on startup",
            ButtonPressed = CellViewerSettings.AutoCompileOnStartup,
            TooltipText = "When the editor opens, any cell in the asset cache (user://garden/cache/cells) that was compiled by an older version "
                        + "of the compiler is rebuilt before you touch it, behind a progress dialog.",
        };
        _autoCompileCheck.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        _autoCompileCheck.AddThemeFontSizeOverride("font_size", EditorUx.Px(12));
        _autoCompileCheck.Toggled += on => { CellViewerSettings.AutoCompileOnStartup = on; CellViewerSettings.Save(); };
        loadRow.AddChild(_autoCompileCheck);
        loadRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _loadButton = EditorUx.SecondaryButton("Load Environment");
        _loadButton.CustomMinimumSize = new Vector2(EditorUx.Px(150), EditorUx.Px(28));
        _loadButton.Pressed += OnLoadPressed;
        loadRow.AddChild(_loadButton);

        return card;
    }

    private Tree BuildCellTree()
    {
        var tree = new Tree
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Columns = ColumnCount,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            AllowReselect = true,
        };
        EditorUx.StyleGrid(tree);

        tree.SetColumnTitle(ColName, "Cell Name");
        tree.SetColumnTitle(ColEditorId, "Editor ID");
        tree.SetColumnTitle(ColFormKey, "FormKey");
        tree.SetColumnTitle(ColPlugin, "Source Plugin");
        tree.SetColumnTitle(ColLocation, "Location");

        tree.SetColumnExpandRatio(ColName, 4);
        tree.SetColumnExpandRatio(ColEditorId, 3);
        tree.SetColumnExpandRatio(ColFormKey, 2);
        tree.SetColumnExpandRatio(ColPlugin, 3);
        tree.SetColumnExpandRatio(ColLocation, 3);

        tree.ItemSelected += () =>
        {
            _dropdowns.CloseAll();
            var item = tree.GetSelected();
            _selectedCellId = item?.GetMetadata(ColName).AsString();
            _compileButton.Disabled = string.IsNullOrEmpty(_selectedCellId);
            ShowCellInfo(_selectedCellId);
        };
        tree.ItemActivated += OnCompilePressed;
        return tree;
    }

    private void ShowCellInfo(string? cellId)
    {
        _cellInfo.Visible = false;
        if (string.IsNullOrEmpty(cellId)) return;

        var env = _env;
        Task.Run(() =>
        {
            CellDetails? details = null;
            try
            {
                details = EditorCellPipeline.ReadCellDetails(cellId, env);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"Cell details: {ex.Message}");
            }
            if (details == null) return;

            var text = string.Join("\n", ReferenceDetailRows.CellSummary(details).Select(r => $"{r.Label}: {r.Value}"));
            Callable.From(() =>
            {
                if (!IsInstanceValid(this) || _selectedCellId != cellId) return;
                _cellInfo.Text = text;
                _cellInfo.Visible = text.Length > 0;
            }).CallDeferred();
        });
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
            fileDialog.CloseRequested += fileDialog.QueueFree;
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
        ClearTree();
        _allCells.Clear();
        _compileButton.Disabled = true;
        _worldspaceDrop.Header.Visible = false;
        _dropdowns.CloseAll();
        _env = null;

        try
        {
            var (records, plugins) = await CellEnvironment.LoadAsync(_mo2Field.Text, _profileField.Text, _dataFolderField.Text);
            if (!IsInstanceValid(this)) return;

            CellViewerSettings.Mo2Path = _mo2Field.Text;
            CellViewerSettings.Profile = _profileField.Text;
            CellViewerSettings.DataFolder = _dataFolderField.Text;
            CellViewerSettings.Save();

            _env = records;
            _pluginCount = plugins.Count;
            LoadCellList();
        }
        catch (Exception ex) when (EditorRecordSession.IsStaleLoad(ex))
        {
            if (IsInstanceValid(this)) _statusLabel.Text = ex.Message;
        }
        catch (Exception ex)
        {
            if (!IsInstanceValid(this)) return;
            _statusLabel.Text = $"FAILED: {ex.Message}";
            GD.PrintErr($"Cell Viewer: {ex}");
        }
        finally
        {
            if (IsInstanceValid(this)) _loadButton.Disabled = false;
        }
    }

    private bool Exterior => _exterior;

    private void PopulateWorldspaces()
    {
        var pool = _allCells.Where(c => !_namedOnlyCheck.ButtonPressed || HasRealName(c)).ToList();

        var worlds = pool
            .Where(c => c.Worldspace != null)
            .GroupBy(c => c.Worldspace!.FormKey)
            .Select(g => (World: g.First().Worldspace!, Count: g.Count()))
            .OrderByDescending(w => w.Count)
            .ToList();

        var ambiguous = worlds
            .GroupBy(w => w.World.Label, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = new List<(string, string)> { ($"All worldspaces ({pool.Count})", "") };
        foreach (var (world, count) in worlds)
        {
            var suffix = ambiguous.Contains(world.Label) && world.EditorId != null && world.EditorId != world.Label
                ? $" [{world.EditorId}]"
                : "";
            items.Add(($"{world.Label}{suffix} ({count})", world.FormKey));
        }

        var keep = items.Any(i => i.Item2 == _worldspaceFilter) ? _worldspaceFilter : "";
        _dropdowns.SetItems(_worldspaceDrop, items, key => { _worldspaceFilter = key; RefreshList(); }, keep);
        _worldspaceFilter = keep;
    }

    private void LoadCellList(bool force = true)
    {
        if (CellEnvironment.NotReady(_env) is { } notReady) { _statusLabel.Text = notReady; return; }
        if (!force && _loadedExterior == Exterior && _allCells.Count > 0) return;
        _loadedExterior = Exterior;
        ClearTree();
        _allCells.Clear();
        _worldspaceDrop.Header.Visible = false;
        _dropdowns.CloseAll();
        _compileButton.Disabled = true;
        _statusLabel.Text = Exterior ? "Scanning exterior cells..." : "Scanning interior cells...";

        try
        {
            _allCells = EditorCellPipeline.ListCells(Exterior);
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"FAILED: {ex.Message}";
            GD.PrintErr($"Cell Viewer: {ex}");
            return;
        }

        _worldspaceFilter = "";
        _worldspaceDrop.Header.Visible = Exterior;
        if (Exterior) PopulateWorldspaces();

        RefreshList();
    }

    private static string? Label(EditorCellPipeline.EditorCellListing c)
        => !string.IsNullOrEmpty(c.Name) ? c.Name
         : !EditorCellPipeline.IsAutoGeneratedEditorId(c.EditorId) && !string.IsNullOrEmpty(c.EditorId) ? c.EditorId
         : null;

    private bool HasRealName(EditorCellPipeline.EditorCellListing c) => Exterior ? Label(c) != null : !string.IsNullOrEmpty(c.Name);

    private static string Grid(EditorCellPipeline.EditorCellListing c)
        => c.GridX != null && c.GridY != null ? $"{c.GridX}, {c.GridY}" : "";

    private static string NoSpaces(string s) => s.Replace(" ", "");

    private void RefreshList()
    {
        ClearTree();
        _selectedCellId = null;
        _compileButton.Disabled = true;
        _cellInfo.Visible = false;

        var world = Exterior ? _worldspaceFilter : "";
        var query = _searchField.Text.Trim();
        var filtered = _allCells
            .Where(c => world.Length == 0 || c.Worldspace?.FormKey == world)
            .Where(c => !_namedOnlyCheck.ButtonPressed || HasRealName(c))
            .Where(c => query.Length == 0
                || (c.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (c.EditorId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (c.Worldspace?.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (c.Worldspace?.EditorId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || NoSpaces(Grid(c)).Contains(NoSpaces(query), StringComparison.OrdinalIgnoreCase)
                || c.FormKey.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Worldspace?.Label ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => Label(c) == null)
            .ThenBy(c => Label(c) ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.GridY ?? 0)
            .ThenBy(c => c.GridX ?? 0)
            .ToList();

        _cellTree.SetColumnExpandRatio(ColLocation, Exterior ? 3 : 0);

        var root = _cellTree.CreateItem();
        foreach (var cell in filtered.Take(DisplayCap))
            AddCellRow(root, cell);

        var kind = Exterior ? "exterior" : "interior";
        var capped = filtered.Count > DisplayCap ? $" (first {DisplayCap} listed - filter to narrow it down)" : "";
        int scope = world.Length == 0 ? _allCells.Count : _allCells.Count(c => c.Worldspace?.FormKey == world);
        var hidden = _namedOnlyCheck.ButtonPressed && filtered.Count < scope
            ? $" {scope - filtered.Count} unnamed hidden."
            : "";
        _statusLabel.Text = $"{_pluginCount} plugin(s), {filtered.Count} of {scope} {kind} cell(s) shown{capped}.{hidden}";
    }


    private void ClearTree()
    {
        _cellTree.Clear();
        _selectedCellId = null;
        if (_compileButton != null) _compileButton.Disabled = true;
    }

    private static string PluginOf(string formKey)
    {
        var colon = formKey.IndexOf(':');
        return colon >= 0 ? formKey[(colon + 1)..] : "";
    }

    private void AddCellRow(TreeItem root, EditorCellPipeline.EditorCellListing cell)
    {
        var grid = Grid(cell);
        var place = cell.Worldspace == null ? ""
            : grid.Length > 0 ? $"{cell.Worldspace.Label} ({grid})"
            : cell.Worldspace.Label;

        var name = string.IsNullOrEmpty(cell.Name) ? null : cell.Name;
        var editorId = string.IsNullOrEmpty(cell.EditorId) ? null : cell.EditorId;

        var item = _cellTree.CreateItem(root);
        item.SetText(ColName, name ?? editorId ?? (place.Length > 0 ? place : cell.FormKey));
        item.SetText(ColEditorId, editorId ?? "");
        item.SetText(ColFormKey, cell.FormKey);
        item.SetText(ColPlugin, PluginOf(cell.FormKey));
        item.SetText(ColLocation, place);

        item.SetCustomColor(ColName, name != null || editorId != null ? EditorUx.TextTitle : EditorUx.TextMuted);
        item.SetCustomColor(ColEditorId, EditorUx.TextMuted);
        item.SetCustomColor(ColFormKey, EditorUx.TextCode);
        item.SetCustomColor(ColPlugin, EditorUx.TextMeta);
        item.SetCustomColor(ColLocation, EditorUx.TextMuted);

        item.SetTooltipText(ColName, $"{cell.FormKey}\n{PluginOf(cell.FormKey)}");
        item.SetMetadata(ColName, cell.FormKey);
    }

    private void OnCompilePressed()
    {
        if (CellEnvironment.NotReady(_env) is { } notReady) { _statusLabel.Text = notReady; return; }
        var cellId = _cellTree.GetSelected()?.GetMetadata(ColName).AsString() ?? _selectedCellId;
        if (string.IsNullOrEmpty(cellId)) { _statusLabel.Text = "Select a cell first."; return; }

        _compileButton.Disabled = true;
        _statusLabel.Text = $"Compiling {cellId}...";
        try
        {
            string outDir = EditorAssetCache.Resolve("cells");
            var outDirAbs = ProjectSettings.GlobalizePath(outDir);
            Directory.CreateDirectory(outDirAbs);

            var compiler = new EditorCellPipeline.CompileSession(_env, outDir, outDirAbs, OpenCommonwealth.Visibility.RoomLeakBaker.TryStamp);
            var savedAbsPath = compiler.Compile(cellId, outDir, outDirAbs, GD.Print);

            if (savedAbsPath == null)
            {
                _statusLabel.Text = $"{cellId}: nothing to compile (empty, or every reference failed - see Output).";
                return;
            }

            var relPath = EditorAssetCache.Localize(savedAbsPath);
            EditorAssetCache.OpenSceneInEditor(relPath);
            _statusLabel.Text = $"Compiled and opened {cellId} (staged copy - edits are not written back to the cache).";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"FAILED: {ex.Message}";
            GD.PrintErr($"Cell Viewer: {ex}");
        }
        finally
        {
            _compileButton.Disabled = false;
        }
    }
}
#endif
