#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor.Forms;
using Radicle.Interop;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Forms;

/// <summary>
/// Creation Kit-style categorized Object Window dock with instant fuzzy search,
/// plugin and ModifiedOnly filtering, record list table, and drag-and-drop
/// FormKey payload emission for 3D viewport placement.
/// </summary>
[Tool]
public partial class ObjectWindowDock : VBoxContainer
{
    public const string PanelId = "garden_studio.object_window";
    public const string DragPayloadType = "garden_studio_record";

    private readonly LineEdit _searchEdit;
    private readonly OptionButton _pluginFilter;
    private readonly CheckBox _modifiedOnlyCheck;
    private readonly Label _countPill;
    private readonly Tree _categoryTree;
    private readonly Tree _recordTree;

    private ObjectWindowIndex _index = new();
    private string? _selectedCategory;
    private string? _selectedSignature;
    private string? _selectedPlugin;
    private bool _suppressTreeSignals;

    public ObjectWindowRecord? SelectedRecord { get; private set; }

    public event Action<ObjectWindowRecord>? RecordSelected;
    public event Action<ObjectWindowRecord>? RecordActivated;

    public ObjectWindowDock()
    {
        Name = "ObjectWindowDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Top filter bar
        var filterBar = new HBoxContainer();
        filterBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _searchEdit = StudioTheme.Field("Filter EditorID, Name, or FormKey...", "Search");
        _searchEdit.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _searchEdit.TextChanged += _ => RefreshRecords();
        filterBar.AddChild(_searchEdit);

        _pluginFilter = new OptionButton
        {
            CustomMinimumSize = new Vector2(StudioTheme.Px(140), StudioTheme.Px(28)),
        };
        _pluginFilter.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _pluginFilter.ItemSelected += OnPluginFilterSelected;
        filterBar.AddChild(_pluginFilter);

        _modifiedOnlyCheck = new CheckBox { Text = "Modified *" };
        _modifiedOnlyCheck.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _modifiedOnlyCheck.Toggled += _ => RefreshAll();
        filterBar.AddChild(_modifiedOnlyCheck);

        var clearButton = StudioTheme.SecondaryButton("Clear");
        clearButton.Pressed += ClearFilters;
        filterBar.AddChild(clearButton);

        _countPill = StudioTheme.StatusPill("0 records");
        filterBar.AddChild(_countPill);

        AddChild(filterBar);

        // Main split: Category Tree (top) / Record List (bottom)
        var split = new VSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(220)],
        };

        _categoryTree = new Tree
        {
            HideRoot = false,
            Columns = 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(140)),
        };
        _categoryTree.SetColumnTitle(0, "Category");
        _categoryTree.SetColumnTitle(1, "Count");
        _categoryTree.SetColumnExpand(0, true);
        _categoryTree.SetColumnExpand(1, false);
        _categoryTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(48));
        _categoryTree.ColumnTitlesVisible = true;
        StudioTheme.StyleGrid(_categoryTree);
        _categoryTree.ItemSelected += OnCategorySelected;
        split.AddChild(_categoryTree);

        _recordTree = new Tree
        {
            HideRoot = true,
            Columns = 6,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row,
        };
        _recordTree.SetColumnTitle(0, "EditorID");
        _recordTree.SetColumnTitle(1, "FormKey");
        _recordTree.SetColumnTitle(2, "Type");
        _recordTree.SetColumnTitle(3, "Name");
        _recordTree.SetColumnTitle(4, "Plugin");
        _recordTree.SetColumnTitle(5, "*");
        _recordTree.SetColumnExpand(0, true);
        _recordTree.SetColumnExpand(1, false);
        _recordTree.SetColumnExpand(2, false);
        _recordTree.SetColumnExpand(3, true);
        _recordTree.SetColumnExpand(4, false);
        _recordTree.SetColumnExpand(5, false);
        _recordTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(120));
        _recordTree.SetColumnCustomMinimumWidth(2, StudioTheme.Px(52));
        _recordTree.SetColumnCustomMinimumWidth(4, StudioTheme.Px(130));
        _recordTree.SetColumnCustomMinimumWidth(5, StudioTheme.Px(24));
        StudioTheme.StyleGrid(_recordTree);
        _recordTree.ItemSelected += OnRecordSelected;
        _recordTree.ItemActivated += OnRecordActivated;
        split.AddChild(_recordTree);

        AddChild(split);

        RefreshAll();
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Object Window",
        IconName = "records",
        Category = StudioCategory.RecordsData,
        DefaultSlot = EditorDock.DockSlot.LeftUl,
        Workspaces = [StudioWorkspaceId.FormsAndData, StudioWorkspaceId.LevelDesign, StudioWorkspaceId.Worldbuilding],
        Factory = () => new ObjectWindowDock(),
        Order = 10,
    };

    public void SetIndex(ObjectWindowIndex index)
    {
        _index = index ?? new ObjectWindowIndex();
        RefreshPluginOptions();
        RefreshAll();
    }

    public void ClearFilters()
    {
        _searchEdit.Text = string.Empty;
        _selectedCategory = null;
        _selectedSignature = null;
        _selectedPlugin = null;
        _modifiedOnlyCheck.ButtonPressed = false;
        if (_pluginFilter.ItemCount > 0)
            _pluginFilter.Select(0);
        RefreshAll();
    }

    public void RefreshAll()
    {
        RefreshCategories();
        RefreshRecords();
    }

    private void RefreshPluginOptions()
    {
        var previous = _selectedPlugin;
        _pluginFilter.Clear();
        _pluginFilter.AddItem("All Plugins");
        _pluginFilter.SetItemMetadata(0, string.Empty);

        var plugins = _index.DistinctPlugins();
        var selectedIdx = 0;
        for (var i = 0; i < plugins.Count; i++)
        {
            var idx = i + 1;
            _pluginFilter.AddItem(plugins[i]);
            _pluginFilter.SetItemMetadata(idx, plugins[i]);
            if (previous is not null && string.Equals(plugins[i], previous, StringComparison.OrdinalIgnoreCase))
                selectedIdx = idx;
        }

        _pluginFilter.Select(selectedIdx);
        _selectedPlugin = selectedIdx == 0 ? null : plugins[selectedIdx - 1];
    }

    private void RefreshCategories()
    {
        _suppressTreeSignals = true;
        try
        {
            _categoryTree.Clear();
            var root = _categoryTree.CreateItem();
            var treeNodes = _index.BuildTree(_selectedPlugin, _modifiedOnlyCheck.ButtonPressed);
            var total = treeNodes.Sum(n => n.TotalCount);

            root.SetText(0, "All Records");
            root.SetText(1, total.ToString());
            root.SetMetadata(0, string.Empty);
            root.SetMetadata(1, string.Empty);

            var accent = StudioTheme.CategoryAccent(StudioCategory.RecordsData);
            foreach (var category in treeNodes)
            {
                var catItem = _categoryTree.CreateItem(root);
                catItem.SetText(0, category.Category);
                catItem.SetText(1, category.TotalCount.ToString());
                catItem.SetMetadata(0, category.Category);
                catItem.SetMetadata(1, string.Empty);
                catItem.Collapsed = category.TotalCount == 0;
                if (category.TotalCount > 0)
                    catItem.SetCustomColor(0, accent.Lightened(0.35f));

                foreach (var sig in category.Signatures)
                {
                    var sigItem = _categoryTree.CreateItem(catItem);
                    sigItem.SetText(0, sig.Signature);
                    sigItem.SetText(1, sig.Count.ToString());
                    sigItem.SetMetadata(0, category.Category);
                    sigItem.SetMetadata(1, sig.Signature);
                }
            }
        }
        finally
        {
            _suppressTreeSignals = false;
        }
    }

    private void RefreshRecords()
    {
        var filter = new ObjectWindowFilter(
            Query: _searchEdit.Text,
            Category: _selectedCategory,
            Signature: _selectedSignature,
            PluginName: _selectedPlugin,
            ModifiedOnly: _modifiedOnlyCheck.ButtonPressed,
            Limit: 500);

        var results = _index.Search(filter);
        _recordTree.Clear();
        var root = _recordTree.CreateItem();

        foreach (var record in results)
        {
            var item = _recordTree.CreateItem(root);
            item.SetText(0, record.EditorId);
            item.SetText(1, record.Key.ToString());
            item.SetText(2, record.Signature);
            item.SetText(3, record.DisplayName);
            item.SetText(4, record.PluginName);
            item.SetText(5, record.IsModified ? "*" : string.Empty);

            if (record.IsModified)
                item.SetCustomColor(5, StudioTheme.StatusWarning);
            else if (record.IsOverride)
                item.SetCustomColor(4, StudioTheme.ConflictOverride);

            var meta = new Godot.Collections.Dictionary
            {
                ["type"] = DragPayloadType,
                ["form_key"] = record.Key.ToString(),
                ["plugin"] = record.Key.Plugin,
                ["local_id"] = (long)record.Key.LocalId,
                ["signature"] = record.Signature,
                ["editor_id"] = record.EditorId,
                ["display_name"] = record.DisplayName,
                ["source_plugin"] = record.PluginName,
                ["is_modified"] = record.IsModified,
                ["is_override"] = record.IsOverride,
            };
            item.SetMetadata(0, meta);
        }

        _countPill.Text = results.Count == 500 ? "500+ records" : $"{results.Count} records";
    }

    private void OnPluginFilterSelected(long index)
    {
        var meta = _pluginFilter.GetItemMetadata((int)index).AsString();
        _selectedPlugin = string.IsNullOrEmpty(meta) ? null : meta;
        RefreshAll();
    }

    private void OnCategorySelected()
    {
        if (_suppressTreeSignals)
            return;

        var item = _categoryTree.GetSelected();
        if (item is null)
            return;

        var category = item.GetMetadata(0).AsString();
        var signature = item.GetMetadata(1).AsString();
        _selectedCategory = string.IsNullOrEmpty(category) ? null : category;
        _selectedSignature = string.IsNullOrEmpty(signature) ? null : signature;
        RefreshRecords();
    }

    private void OnRecordSelected()
    {
        var record = ReadSelectedRecord();
        if (record is null)
            return;
        SelectedRecord = record;
        RecordSelected?.Invoke(record);
    }

    private void OnRecordActivated()
    {
        var record = ReadSelectedRecord();
        if (record is null)
            return;
        SelectedRecord = record;
        RecordActivated?.Invoke(record);
    }

    private ObjectWindowRecord? ReadSelectedRecord()
    {
        var item = _recordTree.GetSelected();
        if (item is null)
            return null;
        var dict = item.GetMetadata(0).AsGodotDictionary();
        if (dict is null || !dict.ContainsKey("plugin"))
            return null;

        var key = new FormKey(dict["plugin"].AsString(), (uint)dict["local_id"].AsInt64());
        return new ObjectWindowRecord(
            Key: key,
            Signature: dict["signature"].AsString(),
            EditorId: dict["editor_id"].AsString(),
            DisplayName: dict["display_name"].AsString(),
            PluginName: dict["source_plugin"].AsString(),
            IsModified: dict["is_modified"].AsBool(),
            IsOverride: dict["is_override"].AsBool());
    }

    public override Variant _GetDragData(Vector2 atPosition)
    {
        var record = ReadSelectedRecord();
        if (record is null)
            return default;

        var preview = new PanelContainer();
        preview.AddThemeStyleboxOverride("panel", StudioTheme.Padded(StudioTheme.Card, StudioTheme.CategoryAccent(StudioCategory.RecordsData), 1, 4, 8));
        var label = new Label { Text = $"{record.Signature}  {record.EditorId} ({record.Key})" };
        label.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        preview.AddChild(label);
        SetDragPreview(preview);

        return new Godot.Collections.Dictionary
        {
            ["type"] = DragPayloadType,
            ["form_key"] = record.Key.ToString(),
            ["plugin"] = record.Key.Plugin,
            ["local_id"] = (long)record.Key.LocalId,
            ["signature"] = record.Signature,
            ["editor_id"] = record.EditorId,
            ["display_name"] = record.DisplayName,
        };
    }
}
#endif
