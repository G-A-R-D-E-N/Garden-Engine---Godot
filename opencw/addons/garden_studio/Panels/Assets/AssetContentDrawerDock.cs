#if TOOLS
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Editor.Assets;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Assets;

/// <summary>
/// Unified BA2 archive and loose-file content drawer with fuzzy search,
/// category filter pills, and drag-and-drop payload export.
/// </summary>
[Tool]
public partial class AssetContentDrawerDock : VBoxContainer
{
    public const string PanelId = "garden_studio.asset_drawer";

    private readonly AssetDrawerModel _model = new();
    private readonly LineEdit _searchEdit;
    private readonly DraggableAssetTree _assetTree;
    private readonly Label _statusPill;
    private readonly List<(AssetKind? Kind, Button Button)> _categoryButtons = new();
    private AssetKind? _activeKind;
    private bool _looseOnly;

    public AssetDrawerModel Model => _model;

    public event Action<AssetEntry>? AssetActivated;
    public event Action<AssetEntry>? AssetSelected;
    public event Action<AssetDragPayload>? AssetDragged;
    public event Action? RefreshRequested;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Asset Content Drawer",
        IconName = "assets",
        FallbackEditorIcon = "AssetLib",
        Category = StudioCategory.AssetsAudio,
        DefaultSlot = EditorDock.DockSlot.Bottom,
        Workspaces = [StudioWorkspaceId.AssetsAndPackaging, StudioWorkspaceId.LevelDesign],
        Order = 10,
        Factory = () => new AssetContentDrawerDock(),
    };

    public AssetContentDrawerDock()
    {
        Name = "AssetContentDrawerDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Top toolbar: search + loose toggle + refresh + status pill
        var toolbar = new HBoxContainer();
        toolbar.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _searchEdit = StudioTheme.Field("Search BA2 & loose assets (fuzzy)...", "Search");
        _searchEdit.CustomMinimumSize = new Vector2(StudioTheme.Px(220), StudioTheme.Px(26));
        _searchEdit.TextChanged += _ => RefreshList();
        toolbar.AddChild(_searchEdit);

        var looseToggle = StudioTheme.ToolbarIconButton("Show loose files only", StudioTheme.EditorIcon("Folder"), "Loose Only", toggleMode: true);
        looseToggle.Toggled += pressed =>
        {
            _looseOnly = pressed;
            RefreshList();
        };
        toolbar.AddChild(looseToggle);

        var refreshBtn = StudioTheme.SecondaryButton("Refresh");
        refreshBtn.Pressed += () => RefreshRequested?.Invoke();
        toolbar.AddChild(refreshBtn);

        _statusPill = StudioTheme.StatusPill("0 assets", StudioTheme.CategoryAccent(StudioCategory.AssetsAudio));
        toolbar.AddChild(_statusPill);
        AddChild(toolbar);

        // Category pills
        var pillRow = new HBoxContainer();
        pillRow.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        AddCategoryPill(pillRow, null, "All");
        AddCategoryPill(pillRow, AssetKind.Mesh, "Meshes");
        AddCategoryPill(pillRow, AssetKind.Material, "Materials");
        AddCategoryPill(pillRow, AssetKind.Texture, "Textures");
        AddCategoryPill(pillRow, AssetKind.Audio, "Audio");
        AddCategoryPill(pillRow, AssetKind.Animation, "Animations");
        AddCategoryPill(pillRow, AssetKind.Interface, "UI");
        AddChild(pillRow);

        // Asset grid
        _assetTree = new DraggableAssetTree(this)
        {
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _assetTree.SetColumnTitle(0, "Virtual Path");
        _assetTree.SetColumnTitle(1, "Category");
        _assetTree.SetColumnTitle(2, "Source");
        _assetTree.SetColumnTitle(3, "Size");
        _assetTree.SetColumnExpandRatio(0, 4);
        _assetTree.SetColumnExpandRatio(1, 1);
        _assetTree.SetColumnExpandRatio(2, 2);
        _assetTree.SetColumnExpandRatio(3, 1);
        StudioTheme.StyleGrid(_assetTree);
        _assetTree.ItemSelected += OnItemSelected;
        _assetTree.ItemActivated += OnItemActivated;
        AddChild(_assetTree);

        UpdateCategoryPillStyles();
        RefreshList();
    }

    public void SetAssets(IEnumerable<AssetEntry> entries)
    {
        _model.SetEntries(entries);
        RefreshList();
    }

    public void RefreshList()
    {
        _assetTree.Clear();
        var root = _assetTree.CreateItem();
        var filtered = _model.Filter(_searchEdit.Text, _activeKind, looseOnly: _looseOnly);

        foreach (var entry in filtered)
        {
            var item = _assetTree.CreateItem(root);
            item.SetText(0, entry.VirtualPath);
            item.SetText(1, entry.Category);
            item.SetText(2, entry.IsLoose ? "Loose" : entry.SourceArchive);
            item.SetText(3, FormatBytes(entry.SizeBytes));
            item.SetMetadata(0, entry.VirtualPath);
            item.SetMetadata(1, entry.SourceArchive);
            item.SetMetadata(2, (int)entry.Kind);
        }

        _statusPill.Text = $"{filtered.Count} / {_model.Entries.Count} assets";
    }

    private void AddCategoryPill(HBoxContainer row, AssetKind? kind, string label)
    {
        var btn = new Button { Text = label, ToggleMode = true };
        btn.Pressed += () =>
        {
            _activeKind = kind;
            UpdateCategoryPillStyles();
            RefreshList();
        };
        _categoryButtons.Add((kind, btn));
        row.AddChild(btn);
    }

    private void UpdateCategoryPillStyles()
    {
        Color accent = StudioTheme.CategoryAccent(StudioCategory.AssetsAudio);
        foreach (var (kind, btn) in _categoryButtons)
        {
            bool active = kind == _activeKind;
            btn.ButtonPressed = active;
            StudioTheme.ApplyPillButtonStyle(btn, active ? accent : null);
        }
    }

    private AssetEntry? SelectedEntry()
    {
        var item = _assetTree.GetSelected();
        if (item == null) return null;
        string vpath = item.GetMetadata(0).AsString();
        string source = item.GetMetadata(1).AsString();
        foreach (var entry in _model.Entries)
        {
            if (string.Equals(entry.VirtualPath, vpath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.SourceArchive, source, StringComparison.OrdinalIgnoreCase))
                return entry;
        }
        return null;
    }

    private void OnItemSelected()
    {
        var entry = SelectedEntry();
        if (entry != null) AssetSelected?.Invoke(entry);
    }

    private void OnItemActivated()
    {
        var entry = SelectedEntry();
        if (entry != null) AssetActivated?.Invoke(entry);
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }

    private partial class DraggableAssetTree : Tree
    {
        private readonly AssetContentDrawerDock _owner;

        public DraggableAssetTree(AssetContentDrawerDock owner)
        {
            _owner = owner;
        }

        public override Variant _GetDragData(Vector2 atPosition)
        {
            var entry = _owner.SelectedEntry();
            if (entry == null) return default;

            var payload = AssetDrawerModel.BuildDragPayload(entry);
            _owner.AssetDragged?.Invoke(payload);

            var preview = new Label { Text = $"{entry.FileName} ({entry.Category})" };
            preview.AddThemeColorOverride("font_color", StudioTheme.TextTitle);
            SetDragPreview(preview);

            var data = new Godot.Collections.Dictionary
            {
                ["type"] = payload.MimeType,
                ["virtual_path"] = payload.VirtualPath,
                ["source_archive"] = payload.SourceArchive,
                ["kind"] = payload.Kind.ToString(),
            };
            return data;
        }
    }
}
#endif
