#if TOOLS
using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor.Narrative;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Narrative;

/// <summary>
/// Bottom dock presenting a multi-actor horizontal SCEN phase/action timeline grid,
/// Add Phase / Add Actor / Add Action toolbar, overlap warning indicator, and Action inspector.
/// </summary>
[Tool]
public partial class SceneTimelineDock : VBoxContainer
{
    public const string PanelId = "garden_studio.scene_timeline";

    private SceneTimelineModel _model = new();
    private string? _selectedActionId;
    private bool _suppressInspectorEvents;

    private readonly Label _titleLabel;
    private readonly Label _overlapPill;
    private readonly LineEdit _phaseNameEdit;
    private readonly LineEdit _actorNameEdit;
    private readonly OptionButton _actionTypeOption;
    private readonly LineEdit _actionLabelEdit;
    private readonly ScrollContainer _gridScroll;
    private readonly VBoxContainer _gridHost;

    // Inspector
    private readonly SpinBox _inspStartSpin;
    private readonly SpinBox _inspEndSpin;
    private readonly OptionButton _inspTypeOption;
    private readonly LineEdit _inspLabelEdit;
    private readonly Button _inspDeleteBtn;

    public event Action<SceneTimelineModel>? SceneChanged;

    public SceneTimelineModel Model => _model;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Scene Timeline",
        IconName = "narrative",
        FallbackEditorIcon = "AnimationPlayer",
        Category = StudioCategory.ScriptsUi,
        DefaultSlot = EditorDock.DockSlot.Bottom,
        Workspaces = [StudioWorkspaceId.QuestAndNarrative],
        Order = 30,
        Factory = static () => new SceneTimelineDock(),
    };

    public SceneTimelineDock()
    {
        Name = "SceneTimelineDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        _titleLabel = StudioTheme.SectionTitle("Scene Timeline", StudioCategory.ScriptsUi);
        _titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_titleLabel);

        _overlapPill = StudioTheme.StatusPill("No overlaps", StudioTheme.StatusOk);
        header.AddChild(_overlapPill);
        AddChild(header);

        // Toolbar
        var toolbar = new HFlowContainer();
        _phaseNameEdit = StudioTheme.Field("Phase name");
        _phaseNameEdit.CustomMinimumSize = new Vector2(StudioTheme.Px(110), 0);
        var addPhaseBtn = StudioTheme.SecondaryButton("+ Phase");
        addPhaseBtn.Pressed += OnAddPhasePressed;

        _actorNameEdit = StudioTheme.Field("Actor alias");
        _actorNameEdit.CustomMinimumSize = new Vector2(StudioTheme.Px(110), 0);
        var addActorBtn = StudioTheme.SecondaryButton("+ Actor");
        addActorBtn.Pressed += OnAddActorPressed;

        _actionTypeOption = new OptionButton();
        foreach (SceneTimelineActionType t in Enum.GetValues(typeof(SceneTimelineActionType)))
            _actionTypeOption.AddItem(t.ToString(), (int)t);

        _actionLabelEdit = StudioTheme.Field("Action label");
        _actionLabelEdit.CustomMinimumSize = new Vector2(StudioTheme.Px(120), 0);
        var addActionBtn = StudioTheme.PrimaryButton("+ Action", StudioTheme.CategoryAccent(StudioCategory.ScriptsUi), 84);
        addActionBtn.Pressed += OnAddActionPressed;

        toolbar.AddChild(_phaseNameEdit);
        toolbar.AddChild(addPhaseBtn);
        toolbar.AddChild(StudioTheme.VDivider());
        toolbar.AddChild(_actorNameEdit);
        toolbar.AddChild(addActorBtn);
        toolbar.AddChild(StudioTheme.VDivider());
        toolbar.AddChild(_actionTypeOption);
        toolbar.AddChild(_actionLabelEdit);
        toolbar.AddChild(addActionBtn);
        AddChild(toolbar);

        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(640)],
        };

        _gridScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(StudioTheme.Px(300), StudioTheme.Px(120)),
        };
        _gridHost = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _gridHost.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        _gridScroll.AddChild(_gridHost);
        split.AddChild(_gridScroll);

        // Action inspector
        var inspector = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(StudioTheme.Px(220), 0),
        };
        inspector.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        inspector.AddChild(StudioTheme.SectionTitle("Action Inspector", StudioCategory.ScriptsUi));
        _inspStartSpin = new SpinBox { MinValue = 0, MaxValue = 999, Step = 1 };
        _inspStartSpin.ValueChanged += _ => ApplyInspectorEdits();
        _inspEndSpin = new SpinBox { MinValue = 0, MaxValue = 999, Step = 1 };
        _inspEndSpin.ValueChanged += _ => ApplyInspectorEdits();
        _inspTypeOption = new OptionButton();
        foreach (SceneTimelineActionType t in Enum.GetValues(typeof(SceneTimelineActionType)))
            _inspTypeOption.AddItem(t.ToString(), (int)t);
        _inspTypeOption.ItemSelected += _ => ApplyInspectorEdits();
        _inspLabelEdit = StudioTheme.Field("Label");
        _inspLabelEdit.TextChanged += _ => ApplyInspectorEdits();
        _inspDeleteBtn = StudioTheme.SecondaryButton("Delete Action");
        _inspDeleteBtn.Pressed += OnDeleteActionPressed;

        inspector.AddChild(FormRow("Start", _inspStartSpin));
        inspector.AddChild(FormRow("End", _inspEndSpin));
        inspector.AddChild(FormRow("Type", _inspTypeOption));
        inspector.AddChild(FormRow("Label", _inspLabelEdit));
        inspector.AddChild(_inspDeleteBtn);

        split.AddChild(inspector);
        AddChild(split);

        BindModel(_model);
    }

    public void BindModel(SceneTimelineModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model.Changed -= RefreshAll;
        _model = model;
        _model.Changed += RefreshAll;
        RefreshAll();
    }

    private void RefreshAll()
    {
        _titleLabel.Text = $"SCENE TIMELINE · {_model.EditorId.ToUpperInvariant()}";

        var overlaps = _model.ValidateOverlaps();
        if (overlaps.Count == 0)
        {
            _overlapPill.Text = "No overlaps";
            _overlapPill.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        }
        else
        {
            _overlapPill.Text = $"{overlaps.Count} overlap{(overlaps.Count == 1 ? "" : "s")}";
            _overlapPill.AddThemeColorOverride("font_color", StudioTheme.StatusError);
            _overlapPill.TooltipText = string.Join("\n", overlaps.Select(o => o.Message));
        }

        RebuildTimelineGrid();
        LoadInspector();
        SceneChanged?.Invoke(_model);
    }

    private void RebuildTimelineGrid()
    {
        foreach (var child in _gridHost.GetChildren())
            child.QueueFree();

        // Phase header row
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        var corner = StudioTheme.FieldLabel("Actor \\ Phase", 120);
        headerRow.AddChild(corner);

        if (_model.Phases.Count == 0)
        {
            headerRow.AddChild(StudioTheme.FieldLabel("(Add a phase to begin)", 180));
        }
        else
        {
            foreach (var phase in _model.Phases)
            {
                var cell = StudioTheme.BadgeTag($"P{phase.Index}: {phase.Name}", StudioTheme.CatScripts);
                cell.CustomMinimumSize = new Vector2(StudioTheme.Px(120), StudioTheme.Px(24));
                cell.HorizontalAlignment = HorizontalAlignment.Center;
                headerRow.AddChild(cell);
            }
        }
        _gridHost.AddChild(headerRow);
        _gridHost.AddChild(StudioTheme.Divider());

        // Actor swimlanes
        foreach (var actor in _model.Actors)
        {
            var lane = new HBoxContainer();
            lane.AddThemeConstantOverride("separation", StudioTheme.Px(4));
            var actorLabel = StudioTheme.FieldLabel($"{actor.DisplayName} (#{actor.AliasId})", 120);
            lane.AddChild(actorLabel);

            foreach (var phase in _model.Phases)
            {
                var cellBox = new VBoxContainer
                {
                    CustomMinimumSize = new Vector2(StudioTheme.Px(120), StudioTheme.Px(34)),
                };
                var covering = _model.Actions
                    .Where(a => a.ActorAliasId == actor.AliasId && phase.Index >= a.StartPhase && phase.Index <= a.EndPhase)
                    .ToList();

                if (covering.Count == 0)
                {
                    var empty = new PanelContainer { CustomMinimumSize = new Vector2(StudioTheme.Px(120), StudioTheme.Px(28)) };
                    empty.AddThemeStyleboxOverride("panel", StudioTheme.Fill(StudioTheme.Surface, StudioTheme.BorderSoft, 1, 3));
                    cellBox.AddChild(empty);
                }
                else
                {
                    foreach (var action in covering)
                    {
                        bool overlaps = _model.HasOverlapForAction(action.Id);
                        string caption = action.StartPhase == phase.Index
                            ? $"[{action.ActionType}] {action.Label}"
                            : $"↳ {action.Label}";
                        var btn = StudioTheme.SecondaryButton(caption, 116);
                        if (overlaps)
                            btn.AddThemeColorOverride("font_color", StudioTheme.StatusError);
                        else if (_selectedActionId == action.Id)
                            btn.AddThemeColorOverride("font_color", StudioTheme.CatScripts);

                        string actionId = action.Id;
                        btn.Pressed += () =>
                        {
                            _selectedActionId = actionId;
                            LoadInspector();
                            RebuildTimelineGrid();
                        };
                        cellBox.AddChild(btn);
                    }
                }
                lane.AddChild(cellBox);
            }
            _gridHost.AddChild(lane);
        }
    }

    private void LoadInspector()
    {
        var action = _selectedActionId is null
            ? null
            : _model.Actions.FirstOrDefault(a => string.Equals(a.Id, _selectedActionId, StringComparison.Ordinal));

        _suppressInspectorEvents = true;
        try
        {
            bool hasAction = action is not null;
            _inspStartSpin.Editable = hasAction;
            _inspEndSpin.Editable = hasAction;
            _inspTypeOption.Disabled = !hasAction;
            _inspLabelEdit.Editable = hasAction;
            _inspDeleteBtn.Disabled = !hasAction;

            int maxPhase = Math.Max(0, _model.Phases.Count - 1);
            _inspStartSpin.MaxValue = maxPhase;
            _inspEndSpin.MaxValue = maxPhase;

            if (action is null)
            {
                _inspLabelEdit.Text = string.Empty;
                return;
            }

            _inspStartSpin.Value = action.StartPhase;
            _inspEndSpin.Value = action.EndPhase;
            _inspTypeOption.Selected = (int)action.ActionType;
            _inspLabelEdit.Text = action.Label;
        }
        finally
        {
            _suppressInspectorEvents = false;
        }
    }

    private void ApplyInspectorEdits()
    {
        if (_suppressInspectorEvents || _selectedActionId is null) return;
        int start = (int)_inspStartSpin.Value;
        int end = Math.Max(start, (int)_inspEndSpin.Value);
        _model.UpdateAction(
            _selectedActionId,
            startPhase: start,
            endPhase: end,
            actionType: (SceneTimelineActionType)_inspTypeOption.GetSelectedId(),
            label: _inspLabelEdit.Text);
    }

    private void OnAddPhasePressed()
    {
        string name = string.IsNullOrWhiteSpace(_phaseNameEdit.Text)
            ? $"Phase {_model.Phases.Count}"
            : _phaseNameEdit.Text.Trim();
        _phaseNameEdit.Text = string.Empty;
        _model.AddPhase(name);
    }

    private void OnAddActorPressed()
    {
        int nextAlias = _model.Actors.Count == 0 ? 0 : _model.Actors.Max(a => a.AliasId) + 1;
        string name = string.IsNullOrWhiteSpace(_actorNameEdit.Text)
            ? $"Actor_{nextAlias}"
            : _actorNameEdit.Text.Trim();
        _actorNameEdit.Text = string.Empty;
        _model.AddActor(nextAlias, name);
    }

    private void OnAddActionPressed()
    {
        if (_model.Actors.Count == 0 || _model.Phases.Count == 0) return;
        var type = (SceneTimelineActionType)_actionTypeOption.GetSelectedId();
        string label = string.IsNullOrWhiteSpace(_actionLabelEdit.Text) ? type.ToString() : _actionLabelEdit.Text.Trim();
        _actionLabelEdit.Text = string.Empty;
        var created = _model.AddAction(_model.Actors[0].AliasId, 0, 0, type, label);
        _selectedActionId = created.Id;
    }

    private void OnDeleteActionPressed()
    {
        if (_selectedActionId is null) return;
        string id = _selectedActionId;
        _selectedActionId = null;
        _model.RemoveAction(id);
    }

    private static HBoxContainer FormRow(string label, Control control)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        row.AddChild(StudioTheme.FieldLabel(label, 48));
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(control);
        return row;
    }
}
#endif
