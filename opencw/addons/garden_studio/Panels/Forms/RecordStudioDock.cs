#if TOOLS
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Editor.Forms;
using OpenCommonwealth.Editor.Studio;

namespace OpenCommonwealth.Studio.Forms;

/// <summary>
/// Split dock combining a multi-plugin Conflict Matrix tree (color-coded Identical,
/// Override, and Conflict columns) with a Schema Form Inspector (grouped editable
/// scalar, string, enum/flag, and FormLink rows with Save/Reset and Copy-as-Override).
/// </summary>
[Tool]
public partial class RecordStudioDock : VBoxContainer
{
    public const string PanelId = "garden_studio.record_studio";

    private readonly Label _titleLabel;
    private readonly Label _statusPill;
    private readonly Button _copyOverrideButton;
    private readonly Button _copyNewButton;
    private readonly Tree _conflictTree;
    private readonly VBoxContainer _formContainer;
    private readonly Label _dirtyPill;
    private readonly Button _saveButton;
    private readonly Button _resetButton;

    private ConflictMatrixModel? _matrix;
    private SchemaFormModel? _form;
    private EditJournal? _journal;
    private string _activePluginName = string.Empty;
    private bool _suppressFormEvents;

    public bool HasDirtyEdits => _form?.IsDirty ?? false;

    public event Action<RecordCopyPlan>? CopyRequested;
    public event Action<IReadOnlyList<SchemaFieldEdit>>? SaveRequested;
    public event Action<SchemaFieldEdit>? FieldEdited;

    public RecordStudioDock()
    {
        Name = "RecordStudioDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Header bar
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", StudioTheme.Px(8));

        _titleLabel = StudioTheme.SectionTitle("No record selected");
        _titleLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(_titleLabel);

        _statusPill = StudioTheme.StatusPill("Ready");
        header.AddChild(_statusPill);

        _copyOverrideButton = StudioTheme.SecondaryButton("Copy as Override");
        _copyOverrideButton.Disabled = true;
        _copyOverrideButton.Pressed += OnCopyAsOverridePressed;
        header.AddChild(_copyOverrideButton);

        _copyNewButton = StudioTheme.SecondaryButton("Copy as New");
        _copyNewButton.Disabled = true;
        _copyNewButton.Pressed += OnCopyAsNewPressed;
        header.AddChild(_copyNewButton);

        AddChild(header);
        AddChild(StudioTheme.Divider());

        // Split view: Conflict Matrix | Schema Form Inspector
        var split = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(380)],
        };

        var matrixPane = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        matrixPane.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        matrixPane.AddChild(StudioTheme.SectionTitle("Conflict Matrix"));

        _conflictTree = new Tree
        {
            HideRoot = true,
            ColumnTitlesVisible = true,
            Columns = 2,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _conflictTree.SetColumnTitle(0, "Field");
        _conflictTree.SetColumnTitle(1, "Status");
        StudioTheme.StyleGrid(_conflictTree);
        matrixPane.AddChild(_conflictTree);
        split.AddChild(matrixPane);

        var formPane = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        formPane.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        formPane.AddChild(StudioTheme.SectionTitle("Schema Form Inspector"));

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _formContainer = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _formContainer.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        scroll.AddChild(_formContainer);
        formPane.AddChild(scroll);

        formPane.AddChild(StudioTheme.Divider());

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _dirtyPill = StudioTheme.StatusPill("Clean");
        _dirtyPill.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footer.AddChild(_dirtyPill);

        _resetButton = StudioTheme.SecondaryButton("Reset");
        _resetButton.Disabled = true;
        _resetButton.Pressed += OnResetPressed;
        footer.AddChild(_resetButton);

        _saveButton = StudioTheme.PrimaryButton("Save Changes");
        _saveButton.CustomMinimumSize = new Vector2(StudioTheme.Px(120), StudioTheme.Px(28));
        _saveButton.Disabled = true;
        _saveButton.Pressed += OnSavePressed;
        footer.AddChild(_saveButton);

        formPane.AddChild(footer);
        split.AddChild(formPane);

        AddChild(split);
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Record Studio",
        IconName = "records",
        Category = StudioCategory.RecordsData,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces = [StudioWorkspaceId.FormsAndData],
        Factory = () => new RecordStudioDock(),
        Order = 20,
    };

    public void SetEditJournal(EditJournal? journal)
    {
        _journal = journal;
    }

    public IReadOnlyList<SchemaFieldEdit> GetStagedEdits() => _form?.GetStagedEdits() ?? [];

    public void MarkSaved()
    {
        _form?.MarkCommitted();
        UpdateDirtyState();
    }

    public void SetActivePlugin(string pluginName)
    {
        _activePluginName = pluginName ?? string.Empty;
        UpdateActionButtons();
    }

    public void SetConflictMatrix(ConflictMatrixModel? model)
    {
        _matrix = model;
        RebuildConflictMatrix();
        UpdateHeader();
        UpdateActionButtons();
    }

    public void SetFormModel(SchemaFormModel? model)
    {
        if (_form is not null)
            _form.Changed -= OnFormModelChanged;

        _form = model;
        if (_form is not null)
            _form.Changed += OnFormModelChanged;

        RebuildFormInspector();
        UpdateHeader();
        UpdateDirtyState();
    }

    private void RebuildConflictMatrix()
    {
        _conflictTree.Clear();

        if (_matrix is null)
        {
            _conflictTree.Columns = 2;
            _conflictTree.SetColumnTitle(0, "Field");
            _conflictTree.SetColumnTitle(1, "Status");
            return;
        }

        var pluginCount = _matrix.Plugins.Count;
        _conflictTree.Columns = 2 + pluginCount;
        _conflictTree.SetColumnTitle(0, "Field");
        _conflictTree.SetColumnTitle(1, "Status");
        _conflictTree.SetColumnExpand(0, true);
        _conflictTree.SetColumnExpand(1, false);
        _conflictTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(74));

        for (var i = 0; i < pluginCount; i++)
        {
            var plugin = _matrix.Plugins[i];
            var col = 2 + i;
            var title = plugin.IsWinner ? $"{plugin.PluginName} ★" : plugin.PluginName;
            _conflictTree.SetColumnTitle(col, title);
            _conflictTree.SetColumnExpand(col, true);
        }

        var root = _conflictTree.CreateItem();
        foreach (var row in _matrix.Rows)
        {
            var item = _conflictTree.CreateItem(root);
            item.SetText(0, row.FieldPath);
            item.SetText(1, row.Status.ToString());

            Color statusColor;
            if (row.Status == FieldConflictStatus.Conflict)
                statusColor = StudioTheme.ConflictActive;
            else if (row.Status == FieldConflictStatus.Override)
                statusColor = StudioTheme.ConflictOverride;
            else
                statusColor = StudioTheme.ConflictIdentical;
            item.SetCustomColor(1, statusColor);

            for (var i = 0; i < row.ValuesByPlugin.Count; i++)
            {
                var col = 2 + i;
                item.SetText(col, row.ValuesByPlugin[i] ?? string.Empty);
                if (row.Status != FieldConflictStatus.Identical && i == row.ValuesByPlugin.Count - 1)
                    item.SetCustomColor(col, statusColor);
            }
        }
    }

    private void RebuildFormInspector()
    {
        foreach (var child in _formContainer.GetChildren())
        {
            _formContainer.RemoveChild(child);
            child.QueueFree();
        }

        if (_form is null)
        {
            var empty = new Label { Text = "Select a record to inspect and edit schema fields." };
            empty.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
            _formContainer.AddChild(empty);
            return;
        }

        foreach (var section in _form.Sections)
        {
            _formContainer.AddChild(StudioTheme.SectionTitle(section.Name));
            var card = StudioTheme.CardPanel(8);
            var grid = new VBoxContainer();
            grid.AddThemeConstantOverride("separation", StudioTheme.Px(4));

            foreach (var field in section.Fields)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", StudioTheme.Px(6));

                var labelText = field.IsDirty ? $"{field.Label} *" : field.Label;
                var label = StudioTheme.FieldLabel(labelText);
                label.TooltipText = $"{field.Path} ({field.Kind})";
                if (field.IsDirty)
                    label.AddThemeColorOverride("font_color", StudioTheme.StatusWarning);
                row.AddChild(label);

                if (field.EnumNames.Count > 0)
                {
                    var dropdown = new OptionButton
                    {
                        SizeFlagsHorizontal = SizeFlags.ExpandFill,
                        CustomMinimumSize = new Vector2(0, StudioTheme.Px(26)),
                    };
                    var selectedIdx = 0;
                    for (var i = 0; i < field.EnumNames.Count; i++)
                    {
                        dropdown.AddItem(field.EnumNames[i]);
                        if (string.Equals(field.EnumNames[i], field.CurrentValue, StringComparison.OrdinalIgnoreCase))
                            selectedIdx = i;
                    }
                    dropdown.Select(selectedIdx);
                    var path = field.Path;
                    dropdown.ItemSelected += idx =>
                    {
                        if (_suppressFormEvents || _form is null)
                            return;
                        var next = dropdown.GetItemText((int)idx);
                        ApplyFieldEdit(path, next);
                    };
                    row.AddChild(dropdown);
                }
                else
                {
                    var editControl = StudioTheme.Field(field.Kind.ToString());
                    editControl.Text = field.CurrentValue;
                    editControl.CustomMinimumSize = new Vector2(0, StudioTheme.Px(26));
                    var path = field.Path;
                    editControl.TextSubmitted += text =>
                    {
                        if (_suppressFormEvents || _form is null)
                            return;
                        ApplyFieldEdit(path, text);
                    };
                    editControl.FocusExited += () =>
                    {
                        if (_suppressFormEvents || _form is null)
                            return;
                        ApplyFieldEdit(path, editControl.Text);
                    };
                    row.AddChild(editControl);
                }

                grid.AddChild(row);
            }

            card.AddChild(grid);
            _formContainer.AddChild(card);
        }
    }

    private void ApplyFieldEdit(string path, string next)
    {
        if (_form is null)
            return;
        var field = _form.GetField(path);
        if (field is null || string.Equals(field.CurrentValue, next ?? string.Empty, StringComparison.Ordinal))
            return;

        string previous = field.CurrentValue;
        string normalized = next ?? string.Empty;
        if (_journal is not null)
        {
            _journal.Execute(_form.CreateEditCommand(path, normalized));
            FieldEdited?.Invoke(new SchemaFieldEdit(_form.RecordKey, path, previous, normalized));
        }
        else if (_form.StageEdit(path, normalized, out var edit) && edit is not null)
        {
            FieldEdited?.Invoke(edit);
        }
    }

    private void OnFormModelChanged(SchemaFormModel _)
    {
        UpdateDirtyState();
        _suppressFormEvents = true;
        try
        {
            RebuildFormInspector();
        }
        finally
        {
            _suppressFormEvents = false;
        }
    }

    private void UpdateHeader()
    {
        if (_form is not null)
            _titleLabel.Text = $"{_form.Signature}  {_form.RecordKey}";
        else if (_matrix is not null)
            _titleLabel.Text = $"{_matrix.Signature}  {_matrix.Key}";
        else
            _titleLabel.Text = "NO RECORD SELECTED";

        if (_matrix is not null)
            _statusPill.Text = $"{_matrix.ConflictCount} conflict · {_matrix.OverrideCount} override · {_matrix.IdenticalCount} same";
        else
            _statusPill.Text = "Ready";
    }

    private void UpdateDirtyState()
    {
        var count = _form?.DirtyFieldCount ?? 0;
        _dirtyPill.Text = count == 0 ? "Clean" : $"{count} staged edit(s)";
        _saveButton.Disabled = count == 0;
        _resetButton.Disabled = count == 0;
    }

    private void UpdateActionButtons()
    {
        var canCopy = _matrix is not null && !string.IsNullOrWhiteSpace(_activePluginName);
        _copyOverrideButton.Disabled = !canCopy;
        _copyNewButton.Disabled = !canCopy;
    }

    private void OnCopyAsOverridePressed()
    {
        if (_matrix is null || string.IsNullOrWhiteSpace(_activePluginName))
            return;
        CopyRequested?.Invoke(_matrix.CreateCopyAsOverridePlan(_activePluginName));
    }

    private void OnCopyAsNewPressed()
    {
        if (_matrix is null || string.IsNullOrWhiteSpace(_activePluginName))
            return;
        CopyRequested?.Invoke(_matrix.CreateCopyAsNewPlan(_activePluginName));
    }

    private void OnResetPressed()
    {
        if (_form is null || !_form.IsDirty)
            return;

        if (_journal is null)
        {
            _form.ResetAll();
            return;
        }

        var staged = _form.GetStagedEdits();
        if (staged.Count == 0)
            return;

        var snapshots = new List<(string Path, string Before, string Original)>(staged.Count);
        foreach (var edit in staged)
        {
            snapshots.Add((edit.Path, edit.NewValue, edit.PreviousValue));
        }

        _journal.Execute(new RecordResetCommand(_form, snapshots));
    }

    private sealed class RecordResetCommand : IStudioEditCommand
    {
        private readonly SchemaFormModel _form;
        private readonly IReadOnlyList<(string Path, string Before, string Original)> _snapshots;

        public string Description { get; }

        public RecordResetCommand(
            SchemaFormModel form,
            IReadOnlyList<(string Path, string Before, string Original)> snapshots)
        {
            _form = form;
            _snapshots = snapshots;
            Description = $"Reset {form.Signature} {form.RecordKey}";
        }

        public void Apply()
        {
            _form.ResetAll();
        }

        public void Undo()
        {
            foreach (var s in _snapshots)
                _form.StageEdit(s.Path, s.Before, out _);
        }
    }

    private void OnSavePressed()
    {
        if (_form is null || !_form.IsDirty)
            return;
        SaveRequested?.Invoke(_form.GetStagedEdits());
    }
}
#endif
