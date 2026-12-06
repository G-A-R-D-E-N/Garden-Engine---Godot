#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Quest;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth;

public partial class QuestEditorWindow : Window
{
    private const int PickerLimit = 300;
    private static QuestEditorWindow? _instance;
    private readonly Dictionary<string, QuestEditModel> _models = new();
    private List<QuestDefinition> _quests = new();
    private List<QuestDefinition> _listed = new();
    private RadicleEnvironment? _env;
    private QuestEditModel? _model;
    private LineEdit _filter = null!;
    private OptionButton _picker = null!;
    private Tree _tree = null!;
    private Label _refusals = null!;
    private Label _status = null!;
    private Button _save = null!;
    private Button _reset = null!;

    public static void ShowWindow()
    {
        if (_instance == null || !GodotObject.IsInstanceValid(_instance))
        {
            _instance = new QuestEditorWindow();
            EditorInterface.Singleton.GetBaseControl().AddChild(_instance);
        }
        _instance.PopupCentered();
        _instance.LoadQuests();
    }

    public override void _Ready()
    {
        Visible = false;
        Title = "Quest Editor";
        Size = new Vector2I(EditorUx.Px(900), EditorUx.Px(680));
        CloseRequested += Hide;
        var column = new VBoxContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(column);

        var top = new HBoxContainer();
        column.AddChild(top);
        _filter = EditorUx.Field("Filter quests by form key");
        _filter.TextChanged += _ => ApplyFilter();
        top.AddChild(_filter);
        _picker = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _picker.ItemSelected += index => Open((int)index);
        top.AddChild(_picker);
        top.AddChild(ActionButton("Reload", LoadQuests));

        _tree = new Tree
        {
            Columns = 2,
            HideRoot = true,
            ColumnTitlesVisible = true,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        _tree.SetColumnTitle(0, "Item");
        _tree.SetColumnTitle(1, "Text");
        _tree.SetColumnExpand(1, true);
        _tree.SetColumnCustomMinimumWidth(0, EditorUx.Px(170));
        EditorUx.StyleGrid(_tree);
        _tree.ItemEdited += OnEdited;
        column.AddChild(_tree);

        var tools = new HBoxContainer();
        column.AddChild(tools);
        tools.AddChild(ActionButton("Add stage", () => Change(_ => _model!.AddStage(Next(_model.Stages.Select(s => s.Index))))));
        tools.AddChild(ActionButton("Add log", () => Change(parts => parts[0] is "stage" or "log" && _model!.AddLog(ushort.Parse(parts[1]), "New log"))));
        tools.AddChild(ActionButton("Add objective", () => Change(_ => _model!.AddObjective(Next(_model.Objectives.Select(o => o.Index)), "New objective"))));
        tools.AddChild(ActionButton("Add target", () => Change(parts => parts[0] is "objective" or "target" && _model!.AddTarget(ushort.Parse(parts[1]), -1))));
        tools.AddChild(ActionButton("Remove", () => Change(Remove)));
        tools.AddChild(ActionButton("Up", () => Change(parts => Shift(parts, -1))));
        tools.AddChild(ActionButton("Down", () => Change(parts => Shift(parts, 1))));

        _refusals = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddChild(_refusals);

        var bottom = new HBoxContainer();
        column.AddChild(bottom);
        _status = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        bottom.AddChild(_status);
        _reset = ActionButton("Reset", () =>
        {
            _model?.Reset();
            Rebuild(null);
            Refresh();
        });
        bottom.AddChild(_reset);
        _save = EditorUx.PrimaryButton("Save");
        _save.Pressed += Save;
        bottom.AddChild(_save);
        Refresh("Load an environment in the Cell Viewer first.");
    }

    private static Button ActionButton(string text, System.Action pressed)
    {
        var button = EditorUx.SecondaryButton(text);
        button.Pressed += pressed;
        return button;
    }

    private void LoadQuests()
    {
        if (_quests.Count > 0 && _env != null && ReferenceEquals(_env, EditorRecordSession.RecordsEnvironment) && CellEnvironment.NotReady(_env) is null)
        {
            ApplyFilter();
            Refresh($"{_quests.Count} quests read (picker shows the first {PickerLimit} matches). Edits are saved to {ReferenceWriteback.OutputPluginName}.");
            return;
        }

        _models.Clear();
        _model = null;
        _env = null;
        _quests = new List<QuestDefinition>();
        Rebuild(null);
        if (!EditorRecordSession.HasQuestData)
        {
            ApplyFilter();
            Refresh("Load an environment in the Cell Viewer first.");
            return;
        }

        try
        {
            _env = EditorRecordSession.RecordsEnvironment;
            _quests = QuestDefinition.ReadAll(_env).OrderBy(quest => quest.Key.ToString(), StringComparer.Ordinal).ToList();
        }
        catch (Exception ex)
        {
            ApplyFilter();
            Refresh($"Could not read the quests: {ex.Message}");
            return;
        }

        ApplyFilter();
        Refresh($"{_quests.Count} quests read (picker shows the first {PickerLimit} matches). Edits are saved to {ReferenceWriteback.OutputPluginName}.");
    }

    private void ApplyFilter()
    {
        var needle = _filter.Text.Trim();
        _listed = _quests
            .Where(quest => needle.Length == 0 || quest.Key.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase))
            .Take(PickerLimit)
            .ToList();
        _picker.Clear();
        foreach (var quest in _listed) _picker.AddItem(quest.Key.ToString());
        _picker.Selected = -1;
    }

    private void Open(int index)
    {
        if (_env == null || index < 0 || index >= _listed.Count) return;
        if (CellEnvironment.NotReady(_env) is { } notReady)
        {
            Refresh($"{notReady} Press Reload.");
            return;
        }
        var quest = _listed[index];
        var id = quest.Key.ToString();
        if (!_models.TryGetValue(id, out var model))
        {
            _models[id] = model = EditorRecordSession.EditQuest(_env, quest);
        }
        _model = model;
        Rebuild(null);
        Refresh();
    }

    private void Rebuild(string? keep)
    {
        _tree.Clear();
        if (_model == null) return;
        var root = _tree.CreateItem();
        var stages = Row(root, "Stages", "", "", keep);
        foreach (var stage in _model.Stages)
        {
            var item = Row(stages, $"Stage {stage.Index}", "", $"stage:{stage.Index}", keep);
            for (var i = 0; i < stage.Logs.Count; i++)
                Row(item, $"Log {i}", _model.LogText(stage.Index, i), $"log:{stage.Index}:{i}", keep, true);
        }

        var objectives = Row(root, "Objectives", "", "", keep);
        foreach (var objective in _model.Objectives)
        {
            var item = Row(objectives, $"Objective {objective.Index}", _model.ObjectiveText(objective.Index), $"objective:{objective.Index}", keep, true);
            for (var i = 0; i < objective.Targets.Count; i++)
                Row(item, $"Target {i} alias", objective.Targets[i].Alias.ToString(), $"target:{objective.Index}:{i}", keep, true);
        }

        var aliases = Row(root, "Aliases", "", "", keep);
        foreach (var alias in _model.Aliases)
            Row(aliases, $"Alias {alias.Id?.ToString() ?? "(collection)"}", alias.Id is { } id ? _model.AliasName(id) : "", alias.Id is { } key ? $"alias:{key}" : "", keep, alias.Id != null);
    }

    private TreeItem Row(TreeItem parent, string label, string text, string meta, string? keep, bool editable = false)
    {
        var item = _tree.CreateItem(parent);
        item.SetText(0, label);
        item.SetText(1, text);
        item.SetEditable(1, editable);
        item.SetMetadata(0, meta);
        if (meta.Length > 0 && meta == keep) item.Select(0);
        return item;
    }

    private void OnEdited()
    {
        if (_model == null || _tree.GetEdited() is not { } item) return;
        var meta = item.GetMetadata(0).AsString();
        var parts = meta.Split(':');
        var text = item.GetText(1);
        var ok = parts[0] switch
        {
            "log" => _model.SetLogText(ushort.Parse(parts[1]), int.Parse(parts[2]), text),
            "objective" => _model.SetObjectiveText(ushort.Parse(parts[1]), text),
            "alias" => _model.RenameAlias(uint.Parse(parts[1]), text),
            "target" => int.TryParse(text, out var alias) && _model.SetTargetAlias(ushort.Parse(parts[1]), int.Parse(parts[2]), alias),
            _ => true,
        };
        if (ok) Refresh();
        else
        {
            Refresh(parts[0] == "target" ? "A target alias must be a whole number." : "That text cannot be stored in the plugin encoding.");
            Callable.From(() => Rebuild(meta)).CallDeferred();
        }
    }

    private void Change(Func<string[], bool> apply)
    {
        if (_model == null) return;
        var meta = _tree.GetSelected()?.GetMetadata(0).AsString() ?? "";
        if (!apply(meta.Split(':')))
        {
            Refresh("That action does not apply to the selected row.");
            return;
        }

        Rebuild(meta);
        Refresh();
    }

    private bool Remove(string[] parts) => parts[0] switch
    {
        "stage" => _model!.RemoveStage(ushort.Parse(parts[1])),
        "objective" => _model!.RemoveObjective(ushort.Parse(parts[1])),
        "target" => _model!.RemoveTarget(ushort.Parse(parts[1]), int.Parse(parts[2])),
        _ => false,
    };

    private bool Shift(string[] parts, int delta)
    {
        if (parts[0] == "stage")
        {
            var index = ushort.Parse(parts[1]);
            return _model!.MoveStage(index, _model.Stages.ToList().FindIndex(stage => stage.Index == index) + delta);
        }

        if (parts[0] != "objective") return false;
        var objective = ushort.Parse(parts[1]);
        return _model!.MoveObjective(objective, _model.Objectives.ToList().FindIndex(row => row.Index == objective) + delta);
    }

    private static ushort Next(IEnumerable<ushort> used) => (ushort)Math.Min(used.DefaultIfEmpty((ushort)0).Max() + 10, ushort.MaxValue);

    private void Save()
    {
        if (_model == null) return;
        if (CellEnvironment.NotReady(_env) is { } stale)
        {
            Refresh(stale);
            return;
        }

        var result = EditorRecordSession.SaveQuest(_model, _env);
        GD.Print($"Quest: {result.Message}");
        Refresh(result.Message);
    }

    private void Refresh(string? message = null)
    {
        var plan = _model?.Preview();
        _refusals.Text = plan is { Refused.Count: > 0 } ? $"Cannot save yet: {string.Join("; ", plan.Refused)}." : "";
        var dirty = _model?.Dirty ?? false;
        _save.Disabled = !dirty;
        _reset.Disabled = !dirty;
        _status.Text = message ?? (plan is { Edits.Count: > 0 } ? $"{plan.Edits.Count} planned edits, not saved yet." : "No unsaved edits.");
    }
}
#endif
