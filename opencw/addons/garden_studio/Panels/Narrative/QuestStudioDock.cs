#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor.Narrative;
using Radicle.Interop;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Narrative;

/// <summary>
/// Tabbed Quest Studio dock providing Quest Data & Flags, Stages & Logs with fragment editing,
/// Objectives & Targets, Aliases, a Visual Stage Flowchart (GraphEdit), and an inline New Quest Wizard.
/// </summary>
[Tool]
public partial class QuestStudioDock : VBoxContainer
{
    public const string PanelId = "garden_studio.quest_studio";

    private QuestStudioModel _model = new();
    private bool _suppressUiEvents;

    private readonly Label _headerTitle;
    private readonly Label _dirtyPill;
    private readonly Button _saveButton;
    private readonly Button _resetButton;
    private readonly TabContainer _tabs;

    // Tab 1: Data & Flags
    private readonly LineEdit _editorIdEdit;
    private readonly LineEdit _questNameEdit;
    private readonly SpinBox _prioritySpin;
    private readonly CheckBox _startEnabledCheck;
    private readonly CheckBox _runOnceCheck;
    private readonly CheckBox _allowRepeatedCheck;
    private readonly Label _validationLabel;

    // Tab 2: Stages & Logs
    private readonly Tree _stageTree;
    private readonly SpinBox _newStageSpin;
    private readonly CheckBox _stageStartUpCheck;
    private readonly CheckBox _stageShutDownCheck;
    private readonly SpinBox _stageNextSpin;
    private readonly CodeEdit _fragmentEdit;
    private readonly Tree _stageLogsTree;
    private readonly LineEdit _newLogEdit;
    private int? _selectedStageIndex;

    // Tab 3: Objectives
    private readonly Tree _objectiveTree;
    private readonly SpinBox _newObjectiveSpin;
    private readonly LineEdit _newObjectiveTextEdit;
    private readonly LineEdit _newObjectiveAliasesEdit;

    // Tab 4: Aliases
    private readonly Tree _aliasTree;
    private readonly SpinBox _newAliasIdSpin;
    private readonly LineEdit _newAliasNameEdit;
    private readonly OptionButton _newAliasFillOption;
    private readonly CheckBox _newAliasOptionalCheck;
    private readonly CheckBox _newAliasQuestObjCheck;

    // Tab 5: Visual Stage Flowchart
    private readonly GraphEdit _flowchart;

    // Tab 6: New Quest Wizard
    private readonly LineEdit _wizEditorIdEdit;
    private readonly LineEdit _wizNameEdit;
    private readonly SpinBox _wizPrioritySpin;
    private readonly CheckBox _wizStartEnabledCheck;
    private readonly LineEdit _wizStagesEdit;
    private readonly LineEdit _wizObjectivesEdit;
    private readonly LineEdit _wizAliasesEdit;
    private readonly Label _wizStatusLabel;

    public event Action<QuestStudioModel>? SaveRequested;
    public event Action<QuestStudioModel>? QuestCreated;

    public QuestStudioModel Model => _model;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Quest Studio",
        IconName = "narrative",
        FallbackEditorIcon = "Comments",
        Category = StudioCategory.ScriptsUi,
        DefaultSlot = EditorDock.DockSlot.LeftUl,
        Workspaces = [StudioWorkspaceId.QuestAndNarrative],
        Order = 10,
        Factory = static () => new QuestStudioDock(),
    };

    public QuestStudioDock()
    {
        Name = "QuestStudioDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        AddChild(StudioTheme.HelperBanner(
            "Quest Studio",
            "Build quests step by step: set flags, add stages and log entries, wire objectives, aliases, and preview the visual stage flowchart.",
            StudioTheme.CatScripts));

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        _headerTitle = StudioTheme.SectionTitle("Quest Studio", StudioCategory.ScriptsUi);
        _headerTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_headerTitle);

        _dirtyPill = StudioTheme.StatusPill("Clean", StudioTheme.StatusOk);
        header.AddChild(_dirtyPill);

        _resetButton = StudioTheme.SecondaryButton("Reset");
        _resetButton.Pressed += OnResetPressed;
        header.AddChild(_resetButton);

        _saveButton = StudioTheme.PrimaryButton("Save Quest", StudioTheme.CategoryAccent(StudioCategory.ScriptsUi), 96);
        _saveButton.Pressed += OnSavePressed;
        header.AddChild(_saveButton);

        AddChild(header);
        AddChild(StudioTheme.Divider());

        _tabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(_tabs);

        // --- Tab 1: Data & Flags ---
        var dataTab = new VBoxContainer { Name = "Data & Flags" };
        dataTab.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        _editorIdEdit = StudioTheme.Field("e.g. MQ_IntroQuest");
        _editorIdEdit.TextChanged += _ => ApplyHeaderEdits();
        _questNameEdit = StudioTheme.Field("Display name shown in Pip-Boy");
        _questNameEdit.TextChanged += _ => ApplyHeaderEdits();
        _prioritySpin = new SpinBox { MinValue = 0, MaxValue = 255, Step = 1, Value = 50 };
        _prioritySpin.ValueChanged += _ => ApplyHeaderEdits();

        dataTab.AddChild(FormRow("Editor ID", _editorIdEdit));
        dataTab.AddChild(FormRow("Quest Name", _questNameEdit));
        dataTab.AddChild(FormRow("Priority", _prioritySpin));

        _startEnabledCheck = new CheckBox { Text = "Start Game Enabled" };
        _startEnabledCheck.Toggled += _ => ApplyHeaderEdits();
        _runOnceCheck = new CheckBox { Text = "Run Once" };
        _runOnceCheck.Toggled += _ => ApplyHeaderEdits();
        _allowRepeatedCheck = new CheckBox { Text = "Allow Repeated Stages" };
        _allowRepeatedCheck.Toggled += _ => ApplyHeaderEdits();

        var flagsRow = new HFlowContainer();
        flagsRow.AddChild(_startEnabledCheck);
        flagsRow.AddChild(_runOnceCheck);
        flagsRow.AddChild(_allowRepeatedCheck);
        dataTab.AddChild(flagsRow);

        _validationLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _validationLabel.AddThemeColorOverride("font_color", StudioTheme.StatusWarning);
        _validationLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        dataTab.AddChild(_validationLabel);
        _tabs.AddChild(dataTab);

        // --- Tab 2: Stages & Logs ---
        var stagesTab = new VSplitContainer { Name = "Stages & Logs" };
        stagesTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var stageTop = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        var stageBar = new HBoxContainer();
        stageBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _newStageSpin = new SpinBox { MinValue = 0, MaxValue = 9999, Step = 10, Value = 10 };
        var addStageBtn = StudioTheme.SecondaryButton("+ Stage");
        addStageBtn.Pressed += OnAddStagePressed;
        var removeStageBtn = StudioTheme.SecondaryButton("Remove");
        removeStageBtn.Pressed += OnRemoveStagePressed;
        stageBar.AddChild(StudioTheme.FieldLabel("Stage", 46));
        stageBar.AddChild(_newStageSpin);
        stageBar.AddChild(addStageBtn);
        stageBar.AddChild(removeStageBtn);
        stageTop.AddChild(stageBar);

        _stageTree = new Tree
        {
            Columns = 3,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(110)),
        };
        _stageTree.SetColumnTitle(0, "Index");
        _stageTree.SetColumnTitle(1, "Flags");
        _stageTree.SetColumnTitle(2, "Next");
        _stageTree.ItemSelected += OnStageSelected;
        StudioTheme.StyleGrid(_stageTree);
        stageTop.AddChild(_stageTree);
        stagesTab.AddChild(stageTop);

        var stageBottom = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        stageBottom.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        var stageFlagsRow = new HBoxContainer();
        stageFlagsRow.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        _stageStartUpCheck = new CheckBox { Text = "StartUp" };
        _stageStartUpCheck.Toggled += _ => ApplySelectedStageEdits();
        _stageShutDownCheck = new CheckBox { Text = "ShutDown" };
        _stageShutDownCheck.Toggled += _ => ApplySelectedStageEdits();
        _stageNextSpin = new SpinBox { MinValue = -1, MaxValue = 9999, Step = 10, Value = -1, TooltipText = "-1 for none" };
        _stageNextSpin.ValueChanged += _ => ApplySelectedStageEdits();
        stageFlagsRow.AddChild(_stageStartUpCheck);
        stageFlagsRow.AddChild(_stageShutDownCheck);
        stageFlagsRow.AddChild(StudioTheme.FieldLabel("Next Stage", 72));
        stageFlagsRow.AddChild(_stageNextSpin);
        stageBottom.AddChild(stageFlagsRow);

        stageBottom.AddChild(StudioTheme.SectionTitle("Stage Fragment Script", StudioCategory.ScriptsUi));
        _fragmentEdit = new CodeEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(72)),
            PlaceholderText = "SetStage(20)",
        };
        _fragmentEdit.AddThemeFontOverride("font", StudioTheme.MonoFont());
        _fragmentEdit.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _fragmentEdit.TextChanged += ApplySelectedStageEdits;
        stageBottom.AddChild(_fragmentEdit);

        var logRow = new HBoxContainer();
        _newLogEdit = StudioTheme.Field("New log entry text...");
        var addLogBtn = StudioTheme.SecondaryButton("+ Log");
        addLogBtn.Pressed += OnAddLogPressed;
        logRow.AddChild(_newLogEdit);
        logRow.AddChild(addLogBtn);
        stageBottom.AddChild(logRow);

        _stageLogsTree = new Tree
        {
            Columns = 2,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(68)),
        };
        _stageLogsTree.SetColumnTitle(0, "Log Entry");
        _stageLogsTree.SetColumnTitle(1, "Condition");
        StudioTheme.StyleGrid(_stageLogsTree);
        stageBottom.AddChild(_stageLogsTree);

        stagesTab.AddChild(stageBottom);
        _tabs.AddChild(stagesTab);

        // --- Tab 3: Objectives ---
        var objectivesTab = new VBoxContainer { Name = "Objectives" };
        objectivesTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var objBar = new HBoxContainer();
        objBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _newObjectiveSpin = new SpinBox { MinValue = 0, MaxValue = 9999, Step = 10, Value = 10 };
        _newObjectiveTextEdit = StudioTheme.Field("Objective display text");
        _newObjectiveAliasesEdit = StudioTheme.Field("Aliases (e.g. 0,1)");
        _newObjectiveAliasesEdit.CustomMinimumSize = new Vector2(StudioTheme.Px(100), 0);
        var addObjBtn = StudioTheme.SecondaryButton("+ Objective");
        addObjBtn.Pressed += OnAddObjectivePressed;
        var remObjBtn = StudioTheme.SecondaryButton("Remove");
        remObjBtn.Pressed += OnRemoveObjectivePressed;
        objBar.AddChild(_newObjectiveSpin);
        objBar.AddChild(_newObjectiveTextEdit);
        objBar.AddChild(_newObjectiveAliasesEdit);
        objBar.AddChild(addObjBtn);
        objBar.AddChild(remObjBtn);
        objectivesTab.AddChild(objBar);

        _objectiveTree = new Tree
        {
            Columns = 3,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _objectiveTree.SetColumnTitle(0, "Index");
        _objectiveTree.SetColumnTitle(1, "Display Text");
        _objectiveTree.SetColumnTitle(2, "Target Aliases");
        StudioTheme.StyleGrid(_objectiveTree);
        objectivesTab.AddChild(_objectiveTree);
        _tabs.AddChild(objectivesTab);

        // --- Tab 4: Aliases ---
        var aliasesTab = new VBoxContainer { Name = "Aliases" };
        aliasesTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var aliasBar = new HFlowContainer();
        _newAliasIdSpin = new SpinBox { MinValue = 0, MaxValue = 999, Step = 1, Value = 0 };
        _newAliasNameEdit = StudioTheme.Field("Alias Name");
        _newAliasNameEdit.CustomMinimumSize = new Vector2(StudioTheme.Px(110), 0);
        _newAliasFillOption = new OptionButton();
        foreach (QuestAliasFillType ft in Enum.GetValues(typeof(QuestAliasFillType)))
            _newAliasFillOption.AddItem(ft.ToString(), (int)ft);
        _newAliasOptionalCheck = new CheckBox { Text = "Optional" };
        _newAliasQuestObjCheck = new CheckBox { Text = "Quest Obj" };
        var addAliasBtn = StudioTheme.SecondaryButton("+ Alias");
        addAliasBtn.Pressed += OnAddAliasPressed;
        var remAliasBtn = StudioTheme.SecondaryButton("Remove");
        remAliasBtn.Pressed += OnRemoveAliasPressed;
        aliasBar.AddChild(_newAliasIdSpin);
        aliasBar.AddChild(_newAliasNameEdit);
        aliasBar.AddChild(_newAliasFillOption);
        aliasBar.AddChild(_newAliasOptionalCheck);
        aliasBar.AddChild(_newAliasQuestObjCheck);
        aliasBar.AddChild(addAliasBtn);
        aliasBar.AddChild(remAliasBtn);
        aliasesTab.AddChild(aliasBar);

        _aliasTree = new Tree
        {
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _aliasTree.SetColumnTitle(0, "ID");
        _aliasTree.SetColumnTitle(1, "Name");
        _aliasTree.SetColumnTitle(2, "Fill Type");
        _aliasTree.SetColumnTitle(3, "Flags");
        StudioTheme.StyleGrid(_aliasTree);
        aliasesTab.AddChild(_aliasTree);
        _tabs.AddChild(aliasesTab);

        // --- Tab 5: Flowchart ---
        var flowTab = new VBoxContainer { Name = "Flowchart" };
        var flowBar = new HBoxContainer();
        var refreshFlowBtn = StudioTheme.SecondaryButton("Refresh Graph");
        refreshFlowBtn.Pressed += RebuildFlowchart;
        flowBar.AddChild(StudioTheme.SectionTitle("Stage Flowchart", StudioCategory.ScriptsUi));
        flowBar.AddChild(refreshFlowBtn);
        flowTab.AddChild(flowBar);

        _flowchart = new GraphEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            RightDisconnects = false,
            ShowGrid = true,
        };
        flowTab.AddChild(_flowchart);
        _tabs.AddChild(flowTab);

        // --- Tab 6: New Quest Wizard ---
        var wizTab = new VBoxContainer { Name = "New Quest Wizard" };
        wizTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        wizTab.AddChild(StudioTheme.SectionTitle("Create New Quest", StudioCategory.ScriptsUi));
        _wizEditorIdEdit = StudioTheme.Field("e.g. SQ_SupplyRun");
        _wizNameEdit = StudioTheme.Field("Supply Run");
        _wizPrioritySpin = new SpinBox { MinValue = 0, MaxValue = 255, Value = 50 };
        _wizStartEnabledCheck = new CheckBox { Text = "Start Game Enabled", ButtonPressed = true };
        _wizStagesEdit = StudioTheme.Field("0,10,20,100");
        _wizStagesEdit.Text = "0,10,20,100";
        _wizObjectivesEdit = StudioTheme.Field("10:Speak to contact;20:Deliver crate");
        _wizAliasesEdit = StudioTheme.Field("0:Contact;1:Crate");

        wizTab.AddChild(FormRow("Editor ID", _wizEditorIdEdit));
        wizTab.AddChild(FormRow("Quest Name", _wizNameEdit));
        wizTab.AddChild(FormRow("Priority", _wizPrioritySpin));
        wizTab.AddChild(_wizStartEnabledCheck);
        wizTab.AddChild(FormRow("Stages (csv)", _wizStagesEdit));
        wizTab.AddChild(FormRow("Objectives", _wizObjectivesEdit));
        wizTab.AddChild(FormRow("Aliases", _wizAliasesEdit));

        var buildWizBtn = StudioTheme.PrimaryButton("Create Quest", StudioTheme.CategoryAccent(StudioCategory.ScriptsUi), 120);
        buildWizBtn.Pressed += OnWizardCreatePressed;
        wizTab.AddChild(buildWizBtn);

        _wizStatusLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _wizStatusLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        wizTab.AddChild(_wizStatusLabel);
        _tabs.AddChild(wizTab);

        BindModel(_model);
    }

    public void BindModel(QuestStudioModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model.Changed -= RefreshAll;
        _model = model;
        _model.Changed += RefreshAll;
        RefreshAll();
    }

    private void RefreshAll()
    {
        _suppressUiEvents = true;
        try
        {
            _headerTitle.Text = string.IsNullOrWhiteSpace(_model.Header.EditorId)
                ? "QUEST STUDIO"
                : $"QUEST · {_model.Header.EditorId.ToUpperInvariant()}";

            _dirtyPill.Text = _model.IsDirty ? "Modified" : "Clean";
            Color pillColor = _model.IsDirty ? StudioTheme.StatusWarning : StudioTheme.StatusOk;
            _dirtyPill.AddThemeColorOverride("font_color", pillColor);

            _editorIdEdit.Text = _model.Header.EditorId;
            _questNameEdit.Text = _model.Header.Name;
            _prioritySpin.Value = _model.Header.Priority;
            _startEnabledCheck.ButtonPressed = _model.Header.StartGameEnabled;
            _runOnceCheck.ButtonPressed = _model.Header.RunOnce;
            _allowRepeatedCheck.ButtonPressed = _model.Header.AllowRepeatedStages;

            var issues = _model.Validate();
            _validationLabel.Text = issues.Count == 0
                ? "Validation OK."
                : string.Join("\n", issues);
            _validationLabel.AddThemeColorOverride(
                "font_color",
                issues.Count == 0 ? StudioTheme.StatusOk : StudioTheme.StatusWarning);

            RebuildStagesTree();
            RebuildObjectivesTree();
            RebuildAliasesTree();
            RebuildFlowchart();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RebuildStagesTree()
    {
        _stageTree.Clear();
        var root = _stageTree.CreateItem();
        foreach (var stage in _model.Stages)
        {
            var item = _stageTree.CreateItem(root);
            item.SetText(0, stage.Index.ToString());
            item.SetText(1, stage.Flags == QuestStageFlags.None ? "-" : stage.Flags.ToString());
            item.SetText(2, stage.NextStageIndex?.ToString() ?? "-");
            item.SetMetadata(0, stage.Index);
            if (_selectedStageIndex == stage.Index)
                item.Select(0);
        }

        LoadSelectedStageDetails();
    }

    private void LoadSelectedStageDetails()
    {
        var stage = _selectedStageIndex.HasValue
            ? _model.Stages.FirstOrDefault(s => s.Index == _selectedStageIndex.Value)
            : null;

        _stageStartUpCheck.Disabled = stage is null;
        _stageShutDownCheck.Disabled = stage is null;
        _stageNextSpin.Editable = stage is not null;
        _fragmentEdit.Editable = stage is not null;

        _stageLogsTree.Clear();
        if (stage is null)
        {
            _stageStartUpCheck.ButtonPressed = false;
            _stageShutDownCheck.ButtonPressed = false;
            _stageNextSpin.Value = -1;
            _fragmentEdit.Text = string.Empty;
            return;
        }

        _stageStartUpCheck.ButtonPressed = stage.Flags.HasFlag(QuestStageFlags.StartUpStage);
        _stageShutDownCheck.ButtonPressed = stage.Flags.HasFlag(QuestStageFlags.ShutDownStage);
        _stageNextSpin.Value = stage.NextStageIndex ?? -1;
        _fragmentEdit.Text = stage.FragmentSource;

        var logRoot = _stageLogsTree.CreateItem();
        foreach (var log in stage.Logs)
        {
            var item = _stageLogsTree.CreateItem(logRoot);
            item.SetText(0, log.Text);
            item.SetText(1, string.IsNullOrEmpty(log.ConditionSummary) ? "Always" : log.ConditionSummary);
        }
    }

    private void RebuildObjectivesTree()
    {
        _objectiveTree.Clear();
        var root = _objectiveTree.CreateItem();
        foreach (var obj in _model.Objectives)
        {
            var item = _objectiveTree.CreateItem(root);
            item.SetText(0, obj.Index.ToString());
            item.SetText(1, obj.DisplayText);
            item.SetText(2, obj.TargetAliasIds.Count == 0 ? "-" : string.Join(", ", obj.TargetAliasIds));
            item.SetMetadata(0, obj.Index);
        }
    }

    private void RebuildAliasesTree()
    {
        _aliasTree.Clear();
        var root = _aliasTree.CreateItem();
        foreach (var alias in _model.Aliases)
        {
            var item = _aliasTree.CreateItem(root);
            item.SetText(0, alias.Id.ToString());
            item.SetText(1, alias.Name);
            item.SetText(2, alias.FillType.ToString());
            item.SetText(3, alias.Flags == QuestAliasFlags.None ? "-" : alias.Flags.ToString());
            item.SetMetadata(0, alias.Id);
        }
    }

    private void RebuildFlowchart()
    {
        _flowchart.ClearConnections();
        foreach (var child in _flowchart.GetChildren())
        {
            if (child is GraphNode)
                child.QueueFree();
        }

        var nodesByIndex = new Dictionary<int, string>();
        int col = 0;
        foreach (var stage in _model.Stages)
        {
            var node = new GraphNode
            {
                Name = $"StageNode_{stage.Index}",
                Title = $"Stage {stage.Index}",
                PositionOffset = new Vector2(col * StudioTheme.Px(210), StudioTheme.Px(40) + (col % 2) * StudioTheme.Px(80)),
                CustomMinimumSize = new Vector2(StudioTheme.Px(165), StudioTheme.Px(64)),
            };
            var summary = new Label
            {
                Text = stage.Logs.Count > 0 ? stage.Logs[0].Text : stage.Flags.ToString(),
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            summary.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
            node.AddChild(summary);
            node.SetSlot(0, true, 0, StudioTheme.CatScripts, true, 0, StudioTheme.CatScripts);
            _flowchart.AddChild(node);
            nodesByIndex[stage.Index] = node.Name;
            col++;
        }

        foreach (var edge in _model.FlowchartEdges)
        {
            if (nodesByIndex.TryGetValue(edge.FromStageIndex, out string? fromName) &&
                nodesByIndex.TryGetValue(edge.ToStageIndex, out string? toName))
            {
                _flowchart.ConnectNode(fromName, 0, toName, 0);
            }
        }
    }

    private void ApplyHeaderEdits()
    {
        if (_suppressUiEvents) return;
        _model.UpdateHeader(
            editorId: _editorIdEdit.Text,
            name: _questNameEdit.Text,
            priority: (byte)Math.Clamp((int)_prioritySpin.Value, 0, 255),
            startGameEnabled: _startEnabledCheck.ButtonPressed,
            runOnce: _runOnceCheck.ButtonPressed,
            allowRepeatedStages: _allowRepeatedCheck.ButtonPressed);
    }

    private void OnStageSelected()
    {
        var item = _stageTree.GetSelected();
        _selectedStageIndex = item is null ? null : (int)item.GetMetadata(0);
        _suppressUiEvents = true;
        try { LoadSelectedStageDetails(); }
        finally { _suppressUiEvents = false; }
    }

    private void ApplySelectedStageEdits()
    {
        if (_suppressUiEvents || !_selectedStageIndex.HasValue) return;
        var flags = QuestStageFlags.None;
        if (_stageStartUpCheck.ButtonPressed) flags |= QuestStageFlags.StartUpStage;
        if (_stageShutDownCheck.ButtonPressed) flags |= QuestStageFlags.ShutDownStage;

        int next = (int)_stageNextSpin.Value;
        _model.UpdateStage(
            _selectedStageIndex.Value,
            flags: flags,
            fragmentSource: _fragmentEdit.Text,
            nextStageIndex: next >= 0 ? next : null,
            clearNextStage: next < 0);
    }

    private void OnAddStagePressed()
    {
        int idx = (int)_newStageSpin.Value;
        if (_model.Stages.Any(s => s.Index == idx))
        {
            idx = _model.Stages.Count == 0 ? 0 : _model.Stages.Max(s => s.Index) + 10;
            _newStageSpin.Value = idx;
        }
        _selectedStageIndex = idx;
        _model.AddStage(idx, _model.Stages.Count == 0 ? QuestStageFlags.StartUpStage : QuestStageFlags.None);
    }

    private void OnRemoveStagePressed()
    {
        if (!_selectedStageIndex.HasValue) return;
        int idx = _selectedStageIndex.Value;
        _selectedStageIndex = null;
        _model.RemoveStage(idx);
    }

    private void OnAddLogPressed()
    {
        if (!_selectedStageIndex.HasValue || string.IsNullOrWhiteSpace(_newLogEdit.Text)) return;
        string text = _newLogEdit.Text.Trim();
        _newLogEdit.Text = string.Empty;
        _model.AddStageLog(_selectedStageIndex.Value, text);
    }

    private void OnAddObjectivePressed()
    {
        int idx = (int)_newObjectiveSpin.Value;
        if (_model.Objectives.Any(o => o.Index == idx))
            idx = _model.Objectives.Count == 0 ? 10 : _model.Objectives.Max(o => o.Index) + 10;

        var aliasIds = ParseIntCsv(_newObjectiveAliasesEdit.Text);
        _model.AddObjective(idx, _newObjectiveTextEdit.Text.Trim(), aliasIds);
        _newObjectiveTextEdit.Text = string.Empty;
        _newObjectiveAliasesEdit.Text = string.Empty;
    }

    private void OnRemoveObjectivePressed()
    {
        var item = _objectiveTree.GetSelected();
        if (item is null) return;
        _model.RemoveObjective((int)item.GetMetadata(0));
    }

    private void OnAddAliasPressed()
    {
        int id = (int)_newAliasIdSpin.Value;
        if (_model.Aliases.Any(a => a.Id == id))
            id = _model.Aliases.Count == 0 ? 0 : _model.Aliases.Max(a => a.Id) + 1;

        var fill = (QuestAliasFillType)_newAliasFillOption.GetSelectedId();
        var flags = QuestAliasFlags.None;
        if (_newAliasOptionalCheck.ButtonPressed) flags |= QuestAliasFlags.Optional;
        if (_newAliasQuestObjCheck.ButtonPressed) flags |= QuestAliasFlags.QuestObject;

        _model.AddAlias(id, string.IsNullOrWhiteSpace(_newAliasNameEdit.Text) ? $"Alias_{id}" : _newAliasNameEdit.Text.Trim(), fill, flags);
        _newAliasNameEdit.Text = string.Empty;
    }

    private void OnRemoveAliasPressed()
    {
        var item = _aliasTree.GetSelected();
        if (item is null) return;
        _model.RemoveAlias((int)item.GetMetadata(0));
    }

    private void OnWizardCreatePressed()
    {
        var wizard = new NewQuestWizardModel
        {
            EditorId = _wizEditorIdEdit.Text.Trim(),
            QuestName = _wizNameEdit.Text.Trim(),
            Priority = (byte)Math.Clamp((int)_wizPrioritySpin.Value, 0, 255),
            StartGameEnabled = _wizStartEnabledCheck.ButtonPressed,
        };

        foreach (int idx in ParseIntCsv(_wizStagesEdit.Text))
            wizard.InitialStages.Add(new WizardStageInput(idx, $"Stage {idx} entry"));

        foreach (string pair in _wizAliasesEdit.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split(':', 2);
            if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out int id))
                wizard.Aliases.Add(new WizardAliasInput(id, parts[1].Trim()));
        }

        foreach (string pair in _wizObjectivesEdit.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split(':', 2);
            if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out int idx))
                wizard.InitialObjectives.Add(new WizardObjectiveInput(idx, parts[1].Trim()));
        }

        var errors = wizard.Validate();
        if (errors.Count > 0)
        {
            _wizStatusLabel.Text = string.Join("\n", errors);
            _wizStatusLabel.AddThemeColorOverride("font_color", StudioTheme.StatusError);
            return;
        }

        var created = wizard.Build();
        BindModel(created);
        QuestCreated?.Invoke(created);
        _wizStatusLabel.Text = $"Created quest '{created.Header.EditorId}' with {created.Stages.Count} stages.";
        _wizStatusLabel.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        _tabs.CurrentTab = 0;
    }

    private void OnSavePressed() => SaveRequested?.Invoke(_model);
    private void OnResetPressed() => _model.Reset();

    private static HBoxContainer FormRow(string label, Control control)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        row.AddChild(StudioTheme.FieldLabel(label, 96));
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(control);
        return row;
    }

    private static List<int> ParseIntCsv(string raw)
    {
        var list = new List<int>();
        if (string.IsNullOrWhiteSpace(raw)) return list;
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, out int val))
                list.Add(val);
        }
        return list;
    }
}
#endif
