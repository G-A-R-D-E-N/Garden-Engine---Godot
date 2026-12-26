#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.Studio;

public sealed record DataFilePluginEntry(
    int LoadIndex,
    string FileName,
    bool IsMaster,
    bool IsLight,
    bool IsProtected,
    bool IsActive,
    string FullPath = "");

public sealed class DataFilesAdapter
{
    public Func<string, string, IReadOnlyList<DataFilePluginEntry>>? LoadPlugins { get; set; }
    public Func<string, (bool Ok, string Message)>? SetActivePlugin { get; set; }
    public Func<string, bool, (bool Ok, string Message)>? CreateNewPlugin { get; set; }
    public Func<(bool Ok, string Message)>? SaveActivePlugin { get; set; }
    public Func<IReadOnlyList<DataFilePluginEntry>>? GetCurrentPlugins { get; set; }
}

[Tool]
public partial class DataFilesPanel : VBoxContainer
{
    private LineEdit? _profileField;
    private LineEdit? _dataPathField;
    private Tree? _pluginTree;
    private Button? _setActiveButton;
    private Button? _saveButton;
    private LineEdit? _newPluginName;
    private CheckBox? _newPluginLight;
    private Label? _statusPill;

    private readonly List<DataFilePluginEntry> _entries = [];
    public DataFilesAdapter Adapter { get; set; } = new();

    public event Action<string>? ActivePluginSelected;

    public DataFilesPanel()
    {
        Name = "DataFilesPanel";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(8));
        BuildUi();
    }

    private void BuildUi()
    {
        AddChild(StudioTheme.SectionTitle("Load Order Profile", StudioCategory.RecordsData));

        var profileCard = StudioTheme.CardPanel(8);
        var profileBox = new VBoxContainer();
        profileBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        profileCard.AddChild(profileBox);

        var row1 = new HBoxContainer();
        row1.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        row1.AddChild(StudioTheme.FieldLabel("Profile / MO2", 95));
        _profileField = StudioTheme.Field("Default or MO2 profile path");
        row1.AddChild(_profileField);
        profileBox.AddChild(row1);

        var row2 = new HBoxContainer();
        row2.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        row2.AddChild(StudioTheme.FieldLabel("Data Folder", 95));
        _dataPathField = StudioTheme.Field("Game Data directory path");
        row2.AddChild(_dataPathField);
        var loadBtn = StudioTheme.SecondaryButton("Load", 60);
        loadBtn.Pressed += OnLoadPressed;
        row2.AddChild(loadBtn);
        profileBox.AddChild(row2);

        AddChild(profileCard);

        var listHeader = new HBoxContainer();
        listHeader.AddChild(StudioTheme.SectionTitle("Plugins", StudioCategory.RecordsData));
        listHeader.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _statusPill = StudioTheme.StatusPill("No load order loaded", StudioTheme.TextMuted);
        listHeader.AddChild(_statusPill);
        AddChild(listHeader);

        _pluginTree = new Tree
        {
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _pluginTree.SetColumnTitle(0, "Idx");
        _pluginTree.SetColumnTitle(1, "Plugin");
        _pluginTree.SetColumnTitle(2, "Flags");
        _pluginTree.SetColumnTitle(3, "State");
        _pluginTree.SetColumnExpand(0, false);
        _pluginTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(46));
        _pluginTree.SetColumnExpand(1, true);
        _pluginTree.SetColumnExpand(2, false);
        _pluginTree.SetColumnCustomMinimumWidth(2, StudioTheme.Px(88));
        _pluginTree.SetColumnExpand(3, false);
        _pluginTree.SetColumnCustomMinimumWidth(3, StudioTheme.Px(76));
        StudioTheme.StyleGrid(_pluginTree);
        _pluginTree.ItemSelected += OnSelectionChanged;
        _pluginTree.ItemActivated += OnSetActivePressed;
        AddChild(_pluginTree);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _setActiveButton = StudioTheme.PrimaryButton("Set Active File", StudioTheme.CatRecords, 120);
        _setActiveButton.Disabled = true;
        _setActiveButton.Pressed += OnSetActivePressed;
        actions.AddChild(_setActiveButton);

        actions.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _saveButton = StudioTheme.SecondaryButton("Save Active Plugin");
        _saveButton.Pressed += OnSavePressed;
        actions.AddChild(_saveButton);
        AddChild(actions);

        AddChild(StudioTheme.Divider());
        AddChild(StudioTheme.SectionTitle("New Plugin", StudioCategory.RecordsData));

        var newCard = StudioTheme.CardPanel(8);
        var newRow = new HBoxContainer();
        newRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _newPluginName = StudioTheme.Field("MyMod.esp");
        newRow.AddChild(_newPluginName);

        _newPluginLight = new CheckBox { Text = "ESL (Light)" };
        _newPluginLight.AddThemeColorOverride("font_color", StudioTheme.TextBody);
        _newPluginLight.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        newRow.AddChild(_newPluginLight);

        var createBtn = StudioTheme.SecondaryButton("Create", 72);
        createBtn.Pressed += OnCreatePressed;
        newRow.AddChild(createBtn);
        newCard.AddChild(newRow);
        AddChild(newCard);
    }

    public void RefreshEntries(IReadOnlyList<DataFilePluginEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries);
        if (_pluginTree == null) return;

        _pluginTree.Clear();
        var root = _pluginTree.CreateItem();
        foreach (var entry in _entries)
        {
            var item = _pluginTree.CreateItem(root);
            item.SetText(0, entry.LoadIndex.ToString("X2"));
            item.SetCustomColor(0, StudioTheme.TextMuted);

            item.SetText(1, entry.FileName);
            item.SetCustomColor(1, entry.IsActive ? StudioTheme.StatusOk : StudioTheme.TextTitle);

            string flags = entry.IsMaster ? "ESM" : entry.IsLight ? "ESL" : "ESP";
            item.SetText(2, flags);
            item.SetCustomColor(2, entry.IsLight ? StudioTheme.CatWorld : entry.IsMaster ? StudioTheme.CatRecords : StudioTheme.TextMeta);

            string state = entry.IsActive ? "ACTIVE" : entry.IsProtected ? "PROTECTED" : "Editable";
            Color stateColor = entry.IsActive
                ? StudioTheme.StatusOk
                : entry.IsProtected ? StudioTheme.StatusWarning : StudioTheme.TextMuted;
            item.SetText(3, state);
            item.SetCustomColor(3, stateColor);
        }

        SetStatus($"{_entries.Count} plugins", StudioTheme.TextMeta);
        OnSelectionChanged();
    }

    public void RefreshFromAdapter()
    {
        if (Adapter.GetCurrentPlugins != null)
        {
            RefreshEntries(Adapter.GetCurrentPlugins());
        }
    }

    private void OnSelectionChanged()
    {
        if (_setActiveButton == null || _pluginTree == null) return;
        var selected = _pluginTree.GetSelected();
        if (selected == null)
        {
            _setActiveButton.Disabled = true;
            return;
        }
        int idx = selected.GetIndex();
        bool valid = idx >= 0 && idx < _entries.Count && !_entries[idx].IsProtected;
        _setActiveButton.Disabled = !valid;
    }

    private void OnLoadPressed()
    {
        string profile = _profileField?.Text ?? string.Empty;
        string dataPath = _dataPathField?.Text ?? string.Empty;
        if (Adapter.LoadPlugins == null)
        {
            SetStatus("Editor session not bound yet", StudioTheme.StatusWarning);
            return;
        }

        var loaded = Adapter.LoadPlugins(profile, dataPath);
        RefreshEntries(loaded);
        GardenStudioPlugin.NotifyStatusChanged();
    }

    private void OnSetActivePressed()
    {
        if (_pluginTree == null) return;
        var selected = _pluginTree.GetSelected();
        if (selected == null) return;
        int idx = selected.GetIndex();
        if (idx < 0 || idx >= _entries.Count) return;

        var entry = _entries[idx];
        if (entry.IsProtected)
        {
            SetStatus($"{entry.FileName} is protected (read-only)", StudioTheme.StatusWarning);
            return;
        }

        if (Adapter.SetActivePlugin == null)
        {
            SetStatus("Active plugin handler not bound", StudioTheme.StatusWarning);
            return;
        }

        var (ok, message) = Adapter.SetActivePlugin(entry.FileName);
        SetStatus(message, ok ? StudioTheme.StatusOk : StudioTheme.StatusError);
        if (ok)
        {
            RefreshFromAdapter();
            ActivePluginSelected?.Invoke(entry.FileName);
            GardenStudioPlugin.NotifyStatusChanged();
        }
    }

    private void OnCreatePressed()
    {
        string rawName = (_newPluginName?.Text ?? string.Empty).Trim();
        bool isLight = _newPluginLight?.ButtonPressed ?? false;
        if (rawName.Length == 0)
        {
            SetStatus("Enter a plugin name first", StudioTheme.StatusWarning);
            return;
        }

        if (Adapter.CreateNewPlugin == null)
        {
            SetStatus("Create plugin handler not bound", StudioTheme.StatusWarning);
            return;
        }

        var (ok, message) = Adapter.CreateNewPlugin(rawName, isLight);
        SetStatus(message, ok ? StudioTheme.StatusOk : StudioTheme.StatusError);
        if (ok)
        {
            if (_newPluginName != null) _newPluginName.Text = string.Empty;
            RefreshFromAdapter();
            GardenStudioPlugin.NotifyStatusChanged();
        }
    }

    private void OnSavePressed()
    {
        if (Adapter.SaveActivePlugin == null)
        {
            SetStatus("Save handler not bound", StudioTheme.StatusWarning);
            return;
        }

        var (ok, message) = Adapter.SaveActivePlugin();
        SetStatus(message, ok ? StudioTheme.StatusOk : StudioTheme.StatusError);
        GardenStudioPlugin.NotifyStatusChanged();
    }

    private void SetStatus(string text, Color accent)
    {
        if (_statusPill == null) return;
        _statusPill.Text = text;
        _statusPill.AddThemeColorOverride("font_color", accent);
        _statusPill.AddThemeStyleboxOverride("normal",
            StudioTheme.Padded(accent.Darkened(0.76f), accent.Darkened(0.4f), 1, 10, 8, 2));
    }
}
#endif
