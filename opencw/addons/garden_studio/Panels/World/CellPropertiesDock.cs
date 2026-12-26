#if TOOLS
using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.World3D;

namespace OpenCommonwealth.Studio.World;

/// <summary>
/// Right-side inspector dock for editing CELL and WRLD properties (lighting template,
/// water height, acoustic space, music, encounter zone, image space, climate, weather).
/// </summary>
[Tool]
public partial class CellPropertiesDock : VBoxContainer
{
    public const string PanelId = "garden_studio.cell_properties";

    private readonly CellWorldPropertiesModel _model;
    private EditJournal _journal;
    private readonly Label _headerLabel;
    private readonly Label _dirtyPill;
    private readonly Dictionary<string, LineEdit> _fields = new(StringComparer.Ordinal);
    private readonly Button _saveButton;
    private readonly Button _resetButton;
    private bool _suppressSignals;

    public CellWorldPropertiesModel Model => _model;
    public bool HasDirtyEdits => _model.IsDirty;

    public event Action<CellWorldPropertiesModel>? SaveRequested;

    public CellPropertiesDock() : this(new CellWorldPropertiesModel(), new EditJournal())
    {
    }

    public CellPropertiesDock(CellWorldPropertiesModel model, EditJournal journal)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));

        Name = "CellPropertiesDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _headerLabel = StudioTheme.SectionTitle("Cell Properties", StudioCategory.World3D);
        _headerLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        headerRow.AddChild(_headerLabel);

        _dirtyPill = StudioTheme.StatusPill("Clean", StudioTheme.StatusOk);
        headerRow.AddChild(_dirtyPill);
        AddChild(headerRow);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        var formCard = StudioTheme.CardPanel(10);
        var formList = new VBoxContainer();
        formList.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        AddFieldRow(formList, CellWorldPropertiesModel.FieldEditorId, "EditorID", "InteriorCell01");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldName, "Name", "Display name");
        formList.AddChild(StudioTheme.Divider());
        AddFieldRow(formList, CellWorldPropertiesModel.FieldLightingTemplate, "Lighting Template", "FormKey or EditorID");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldWaterHeight, "Water Height", "0.0");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldAcousticSpace, "Acoustic Space", "FormKey or EditorID");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldMusicType, "Music", "FormKey or EditorID");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldEncounterZone, "Encounter Zone", "FormKey or EditorID");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldImageSpace, "Image Space", "FormKey or EditorID");
        formList.AddChild(StudioTheme.Divider());
        AddFieldRow(formList, CellWorldPropertiesModel.FieldClimate, "Climate", "Worldspace climate");
        AddFieldRow(formList, CellWorldPropertiesModel.FieldWeather, "Weather", "Default weather");

        formCard.AddChild(formList);
        scroll.AddChild(formCard);
        AddChild(scroll);

        var buttonRow = new HBoxContainer();
        buttonRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _resetButton = StudioTheme.SecondaryButton("Reset", 84);
        _resetButton.Pressed += () => _model.Reset();
        buttonRow.AddChild(_resetButton);

        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        buttonRow.AddChild(spacer);

        _saveButton = StudioTheme.PrimaryButton("Save", StudioTheme.CategoryAccent(StudioCategory.World3D), 100);
        _saveButton.Pressed += OnSavePressed;
        buttonRow.AddChild(_saveButton);

        AddChild(buttonRow);

        _model.Changed += OnModelChanged;
        RefreshUi();
    }

    public override void _ExitTree()
    {
        _model.Changed -= OnModelChanged;
    }

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Cell Properties",
        IconName = "world",
        FallbackEditorIcon = "WorldEnvironment",
        Category = StudioCategory.World3D,
        DefaultSlot = EditorDock.DockSlot.RightBl,
        Workspaces = [StudioWorkspaceId.LevelDesign, StudioWorkspaceId.Worldbuilding],
        Factory = () => new CellPropertiesDock(),
        Order = 25,
    };

    private void AddFieldRow(VBoxContainer parent, string fieldKey, string label, string placeholder)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(8));

        var lbl = StudioTheme.FieldLabel(label, 118);
        row.AddChild(lbl);

        var edit = StudioTheme.Field(placeholder);
        edit.TextChanged += text =>
        {
            if (_suppressSignals)
                return;

            if (string.Equals(fieldKey, CellWorldPropertiesModel.FieldWaterHeight, StringComparison.Ordinal) &&
                !float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                return;

            _journal.Execute(_model.CreateEditCommand(fieldKey, text));
        };
        row.AddChild(edit);

        _fields[fieldKey] = edit;
        parent.AddChild(row);
    }

    public void SetEditJournal(EditJournal? journal)
    {
        if (journal is not null)
            _journal = journal;
    }

    public void MarkSaved()
    {
        _model.MarkCommitted();
        RefreshUi();
    }

    private void OnSavePressed()
    {
        SaveRequested?.Invoke(_model);
    }

    private void OnModelChanged(CellWorldPropertiesModel _) => RefreshUi();

    public void RefreshUi()
    {
        _suppressSignals = true;
        try
        {
            _headerLabel.Text = $"{_model.Signature} PROPERTIES — {_model.RecordKey}";
            foreach (var (fieldKey, edit) in _fields)
            {
                string value = _model.GetFieldString(fieldKey);
                if (!string.Equals(edit.Text, value, StringComparison.Ordinal))
                    edit.Text = value;
            }

            bool dirty = _model.IsDirty;
            _dirtyPill.Text = dirty ? $"{_model.DirtyFieldCount} dirty *" : "Clean";
            _dirtyPill.AddThemeColorOverride("font_color", dirty ? StudioTheme.StatusWarning : StudioTheme.StatusOk);
            _resetButton.Disabled = !dirty;
            _saveButton.Disabled = !dirty;
        }
        finally
        {
            _suppressSignals = false;
        }
    }
}
#endif
