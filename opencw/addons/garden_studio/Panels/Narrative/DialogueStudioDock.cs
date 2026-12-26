#if TOOLS
using System;
using Godot;
using OpenCommonwealth.Editor.Narrative;
using Radicle.Interop;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Narrative;

/// <summary>
/// Split Dialogue Studio dock with a Branch/Topic/Response tree, Response &amp; Emotion editor,
/// CTDA condition table, and Voice/FUZ path preview.
/// </summary>
[Tool]
public partial class DialogueStudioDock : VBoxContainer
{
    public const string PanelId = "garden_studio.dialogue_studio";

    private DialogueStudioModel _model = new();
    private bool _suppressUiEvents;

    private string? _selectedBranchId;
    private string? _selectedTopicId;
    private string? _selectedInfoId;

    private readonly Label _dirtyPill;
    private readonly Tree _hierarchyTree;
    private readonly LineEdit _promptEdit;
    private readonly TextEdit _responseEdit;
    private readonly OptionButton _emotionOption;
    private readonly SpinBox _cameraAliasSpin;
    private readonly LineEdit _voiceFileEdit;
    private readonly LineEdit _pluginNameEdit;
    private readonly LineEdit _voiceTypeEdit;
    private readonly Label _fuzPreviewLabel;
    private readonly Tree _conditionTree;
    private readonly SpinBox _condFuncSpin;
    private readonly OptionButton _condOpOption;
    private readonly SpinBox _condValueSpin;

    public event Action<DialogueStudioModel>? ExportRequested;

    public DialogueStudioModel Model => _model;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Dialogue Studio",
        IconName = "narrative",
        FallbackEditorIcon = "Comments",
        Category = StudioCategory.ScriptsUi,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces = [StudioWorkspaceId.QuestAndNarrative],
        Order = 20,
        Factory = static () => new DialogueStudioDock(),
    };

    public DialogueStudioDock()
    {
        Name = "DialogueStudioDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        AddChild(StudioTheme.HelperBanner(
            "Dialogue Studio",
            "Organize branches, topics, and spoken responses with emotions, CTDA conditions, and live voice/FUZ path previews.",
            StudioTheme.CatScripts));

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        var title = StudioTheme.SectionTitle("Dialogue Studio", StudioCategory.ScriptsUi);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);

        _dirtyPill = StudioTheme.StatusPill("Clean", StudioTheme.StatusOk);
        header.AddChild(_dirtyPill);

        var exportBtn = StudioTheme.PrimaryButton("Export Drafts", StudioTheme.CategoryAccent(StudioCategory.ScriptsUi), 104);
        exportBtn.Pressed += () => ExportRequested?.Invoke(_model);
        header.AddChild(exportBtn);
        AddChild(header);
        AddChild(StudioTheme.Divider());

        var toolbar = new HFlowContainer();
        var addBranchBtn = StudioTheme.SecondaryButton("+ Branch");
        addBranchBtn.Pressed += OnAddBranchPressed;
        var addTopicBtn = StudioTheme.SecondaryButton("+ Topic");
        addTopicBtn.Pressed += OnAddTopicPressed;
        var addRespBtn = StudioTheme.SecondaryButton("+ Response");
        addRespBtn.Pressed += OnAddResponsePressed;
        var remNodeBtn = StudioTheme.SecondaryButton("Remove");
        remNodeBtn.Pressed += OnRemoveSelectedPressed;
        toolbar.AddChild(addBranchBtn);
        toolbar.AddChild(addTopicBtn);
        toolbar.AddChild(addRespBtn);
        toolbar.AddChild(remNodeBtn);
        AddChild(toolbar);

        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(220)],
        };

        _hierarchyTree = new Tree
        {
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(StudioTheme.Px(180), 0),
        };
        _hierarchyTree.ItemSelected += OnTreeItemSelected;
        StudioTheme.StyleGrid(_hierarchyTree);
        split.AddChild(_hierarchyTree);

        var editorPane = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        editorPane.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        editorPane.AddChild(StudioTheme.SectionTitle("Response & Emotion", StudioCategory.ScriptsUi));
        _promptEdit = StudioTheme.Field("Player prompt / topic line");
        _promptEdit.TextChanged += _ => ApplyResponseEdits();
        editorPane.AddChild(FormRow("Prompt", _promptEdit));

        _responseEdit = new TextEdit
        {
            PlaceholderText = "NPC response text...",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(70)),
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        };
        _responseEdit.TextChanged += ApplyResponseEdits;
        editorPane.AddChild(_responseEdit);

        _emotionOption = new OptionButton();
        foreach (SceneEmotionType emo in Enum.GetValues(typeof(SceneEmotionType)))
            _emotionOption.AddItem(emo.ToString(), (int)emo);
        _emotionOption.ItemSelected += _ => ApplyResponseEdits();
        editorPane.AddChild(FormRow("Emotion", _emotionOption));

        _cameraAliasSpin = new SpinBox { MinValue = -1, MaxValue = 999, Step = 1, Value = -1 };
        _cameraAliasSpin.ValueChanged += _ => ApplyResponseEdits();
        editorPane.AddChild(FormRow("Camera Alias", _cameraAliasSpin));

        _voiceFileEdit = StudioTheme.Field("Optional override .fuz path");
        _voiceFileEdit.TextChanged += _ => ApplyResponseEdits();
        editorPane.AddChild(FormRow("Voice File", _voiceFileEdit));

        // Voice / FUZ preview
        var fuzRow = new HBoxContainer();
        fuzRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _pluginNameEdit = StudioTheme.Field("MyMod.esp");
        _pluginNameEdit.Text = "MyMod.esp";
        _pluginNameEdit.TextChanged += _ => UpdateFuzPreview();
        _voiceTypeEdit = StudioTheme.Field("MaleDefault");
        _voiceTypeEdit.Text = "MaleDefault";
        _voiceTypeEdit.TextChanged += _ => UpdateFuzPreview();
        fuzRow.AddChild(_pluginNameEdit);
        fuzRow.AddChild(_voiceTypeEdit);
        editorPane.AddChild(fuzRow);

        _fuzPreviewLabel = new Label { AutowrapMode = TextServer.AutowrapMode.Arbitrary };
        _fuzPreviewLabel.AddThemeColorOverride("font_color", StudioTheme.TextCode);
        _fuzPreviewLabel.AddThemeFontOverride("font", StudioTheme.MonoFont());
        _fuzPreviewLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        editorPane.AddChild(_fuzPreviewLabel);

        // CTDA Conditions
        editorPane.AddChild(StudioTheme.Divider());
        editorPane.AddChild(StudioTheme.SectionTitle("CTDA Conditions", StudioCategory.ScriptsUi));
        var condBar = new HFlowContainer();
        _condFuncSpin = new SpinBox { MinValue = 0, MaxValue = 2000, Step = 1, Value = 58, TooltipText = "CTDA function index" };
        _condOpOption = new OptionButton();
        foreach (CtdaComparisonOperator op in Enum.GetValues(typeof(CtdaComparisonOperator)))
            _condOpOption.AddItem(op.ToString(), (int)op);
        _condValueSpin = new SpinBox { MinValue = -9999, MaxValue = 9999, Step = 1, Value = 1 };
        var addCondBtn = StudioTheme.SecondaryButton("+ Cond");
        addCondBtn.Pressed += OnAddConditionPressed;
        var remCondBtn = StudioTheme.SecondaryButton("Remove");
        remCondBtn.Pressed += OnRemoveConditionPressed;
        condBar.AddChild(_condFuncSpin);
        condBar.AddChild(_condOpOption);
        condBar.AddChild(_condValueSpin);
        condBar.AddChild(addCondBtn);
        condBar.AddChild(remCondBtn);
        editorPane.AddChild(condBar);

        _conditionTree = new Tree
        {
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(90)),
        };
        _conditionTree.SetColumnTitle(0, "Function");
        _conditionTree.SetColumnTitle(1, "Op");
        _conditionTree.SetColumnTitle(2, "Value");
        _conditionTree.SetColumnTitle(3, "Mode");
        StudioTheme.StyleGrid(_conditionTree);
        editorPane.AddChild(_conditionTree);

        split.AddChild(editorPane);
        AddChild(split);

        BindModel(_model);
    }

    public void BindModel(DialogueStudioModel model)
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
            _dirtyPill.Text = _model.IsDirty ? "Modified" : "Clean";
            _dirtyPill.AddThemeColorOverride("font_color", _model.IsDirty ? StudioTheme.StatusWarning : StudioTheme.StatusOk);

            RebuildTree();
            LoadSelectedResponse();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RebuildTree()
    {
        _hierarchyTree.Clear();
        var root = _hierarchyTree.CreateItem();

        foreach (var branch in _model.Branches)
        {
            var bItem = _hierarchyTree.CreateItem(root);
            bItem.SetText(0, $"[DLBR] {branch.EditorId}");
            bItem.SetMetadata(0, $"B|{branch.Id}");
            if (_selectedBranchId == branch.Id && _selectedTopicId is null)
                bItem.Select(0);

            foreach (var topic in branch.Topics)
            {
                var tItem = _hierarchyTree.CreateItem(bItem);
                tItem.SetText(0, $"[DIAL] {topic.EditorId}");
                tItem.SetMetadata(0, $"T|{branch.Id}|{topic.Id}");
                if (_selectedTopicId == topic.Id && _selectedInfoId is null)
                    tItem.Select(0);

                foreach (var info in topic.Responses)
                {
                    var iItem = _hierarchyTree.CreateItem(tItem);
                    string snippet = string.IsNullOrWhiteSpace(info.ResponseText) ? "(empty)" : info.ResponseText;
                    if (snippet.Length > 28) snippet = snippet[..28] + "...";
                    iItem.SetText(0, $"[INFO] {snippet}");
                    iItem.SetMetadata(0, $"I|{branch.Id}|{topic.Id}|{info.Id}");
                    if (_selectedInfoId == info.Id)
                        iItem.Select(0);
                }
            }
        }
    }

    private void LoadSelectedResponse()
    {
        var info = _selectedBranchId is not null && _selectedTopicId is not null && _selectedInfoId is not null
            ? _model.FindResponse(_selectedBranchId, _selectedTopicId, _selectedInfoId)
            : null;

        bool hasInfo = info is not null;
        _promptEdit.Editable = hasInfo;
        _responseEdit.Editable = hasInfo;
        _emotionOption.Disabled = !hasInfo;
        _cameraAliasSpin.Editable = hasInfo;
        _voiceFileEdit.Editable = hasInfo;

        _conditionTree.Clear();
        if (info is null)
        {
            _promptEdit.Text = string.Empty;
            _responseEdit.Text = string.Empty;
            _voiceFileEdit.Text = string.Empty;
            _fuzPreviewLabel.Text = "Select an INFO response to preview its .fuz path.";
            return;
        }

        _promptEdit.Text = info.Prompt;
        _responseEdit.Text = info.ResponseText;
        _emotionOption.Selected = (int)info.Emotion;
        _cameraAliasSpin.Value = info.CameraTargetAlias;
        _voiceFileEdit.Text = info.VoiceFile;
        UpdateFuzPreview();

        var root = _conditionTree.CreateItem();
        for (int i = 0; i < info.Conditions.Count; i++)
        {
            var cond = info.Conditions[i];
            var row = _conditionTree.CreateItem(root);
            row.SetText(0, string.IsNullOrEmpty(cond.FunctionName) ? $"Func_{cond.Function}" : cond.FunctionName);
            row.SetText(1, cond.Operator.ToString());
            row.SetText(2, cond.Value.ToString("0.###"));
            row.SetText(3, cond.UseOr ? "OR" : "AND");
            row.SetMetadata(0, i);
        }
    }

    private void UpdateFuzPreview()
    {
        var info = _selectedBranchId is not null && _selectedTopicId is not null && _selectedInfoId is not null
            ? _model.FindResponse(_selectedBranchId, _selectedTopicId, _selectedInfoId)
            : null;
        if (info is null) return;

        string path = !string.IsNullOrWhiteSpace(info.VoiceFile)
            ? info.VoiceFile
            : DialogueStudioModel.BuildFuzPreviewPath(_pluginNameEdit.Text, _voiceTypeEdit.Text, info.FormKey, 1);
        _fuzPreviewLabel.Text = $"FUZ: {path}";
    }

    private void OnTreeItemSelected()
    {
        var item = _hierarchyTree.GetSelected();
        if (item is null) return;
        string meta = (string)item.GetMetadata(0);
        var parts = meta.Split('|');
        _selectedBranchId = parts.Length > 1 ? parts[1] : null;
        _selectedTopicId = parts.Length > 2 ? parts[2] : null;
        _selectedInfoId = parts.Length > 3 ? parts[3] : null;

        _suppressUiEvents = true;
        try { LoadSelectedResponse(); }
        finally { _suppressUiEvents = false; }
    }

    private void ApplyResponseEdits()
    {
        if (_suppressUiEvents || _selectedBranchId is null || _selectedTopicId is null || _selectedInfoId is null)
            return;

        _model.UpdateResponse(
            _selectedBranchId,
            _selectedTopicId,
            _selectedInfoId,
            prompt: _promptEdit.Text,
            responseText: _responseEdit.Text,
            emotion: (SceneEmotionType)_emotionOption.GetSelectedId(),
            cameraTargetAlias: (int)_cameraAliasSpin.Value,
            voiceFile: _voiceFileEdit.Text);
    }

    private void OnAddBranchPressed()
    {
        var branch = _model.AddBranch($"Branch_{_model.Branches.Count + 1}");
        _selectedBranchId = branch.Id;
        _selectedTopicId = null;
        _selectedInfoId = null;
    }

    private void OnAddTopicPressed()
    {
        if (_selectedBranchId is null)
        {
            var created = _model.AddBranch($"Branch_{_model.Branches.Count + 1}");
            _selectedBranchId = created.Id;
        }
        var topic = _model.AddTopic(_selectedBranchId, $"Topic_{Guid.NewGuid().ToString("N")[..6]}", "New Topic");
        _selectedTopicId = topic.Id;
        _selectedInfoId = null;
    }

    private void OnAddResponsePressed()
    {
        if (_selectedBranchId is null || _selectedTopicId is null) return;
        var info = _model.AddResponse(_selectedBranchId, _selectedTopicId, "Prompt...", "New dialogue line.");
        _selectedInfoId = info.Id;
    }

    private void OnRemoveSelectedPressed()
    {
        if (_selectedInfoId is not null && _selectedTopicId is not null && _selectedBranchId is not null)
        {
            _model.RemoveResponse(_selectedBranchId, _selectedTopicId, _selectedInfoId);
            _selectedInfoId = null;
        }
        else if (_selectedTopicId is not null && _selectedBranchId is not null)
        {
            _model.RemoveTopic(_selectedBranchId, _selectedTopicId);
            _selectedTopicId = null;
        }
        else if (_selectedBranchId is not null)
        {
            _model.RemoveBranch(_selectedBranchId);
            _selectedBranchId = null;
        }
    }

    private void OnAddConditionPressed()
    {
        if (_selectedBranchId is null || _selectedTopicId is null || _selectedInfoId is null) return;
        var row = new CtdaConditionRow
        {
            Function = (ushort)_condFuncSpin.Value,
            FunctionName = $"Func_{(ushort)_condFuncSpin.Value}",
            Operator = (CtdaComparisonOperator)_condOpOption.GetSelectedId(),
            Value = (float)_condValueSpin.Value,
        };
        _model.AddCondition(_selectedBranchId, _selectedTopicId, _selectedInfoId, row);
    }

    private void OnRemoveConditionPressed()
    {
        if (_selectedBranchId is null || _selectedTopicId is null || _selectedInfoId is null) return;
        var item = _conditionTree.GetSelected();
        if (item is null) return;
        _model.RemoveCondition(_selectedBranchId, _selectedTopicId, _selectedInfoId, (int)item.GetMetadata(0));
    }

    private static HBoxContainer FormRow(string label, Control control)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        row.AddChild(StudioTheme.FieldLabel(label, 88));
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(control);
        return row;
    }
}
#endif
