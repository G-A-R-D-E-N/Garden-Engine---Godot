#if TOOLS
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Editor;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

[Tool]
public partial class ReferenceInspector : PanelContainer
{
    [Signal] public delegate void TransformEditedEventHandler();
    public event Action<ReferenceProperties>? Committed;

    private Label _title = null!;
    private Label _formKey = null!;
    private Label _dirty = null!;
    private TabContainer _tabs = null!;
    private Label _materials = null!;
    private Button _okButton = null!;
    private Button _applyButton = null!;
    private Button _cancelButton = null!;
    private Label _warning = null!;

    private const string DetailsMissing = "Reference details were not read.";

    private ReferenceEdit? _edit;
    private int _selectionToken;
    private VBoxContainer? _usedByBody;
    private bool _usedByRead;
    private UsedByInfo? _usedBy;
    private string? _usedByDoneKey;

    public ReferenceEdit? Edit => _edit;
    public CellDetails? Cell { get; set; }
    public UsedByInfo? UsedBy { get => _usedBy; set { _usedBy = value; _usedByDoneKey = null; } }

    public override void _Ready()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        CustomMinimumSize = new Vector2(EditorUx.Px(320), 0);
        AddThemeStyleboxOverride("panel", EditorUx.Padded(EditorUx.Card, EditorUx.Border, 1, 4, 10));

        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", EditorUx.Px(8));
        AddChild(column);

        var header = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", EditorUx.Px(8));
        column.AddChild(header);

        _title = new Label { Text = "No reference selected", ClipText = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _title.AddThemeColorOverride("font_color", EditorUx.TextTitle);
        _title.AddThemeFontOverride("font", EditorUx.BoldFont());
        _title.AddThemeFontSizeOverride("font_size", EditorUx.Px(13));
        header.AddChild(_title);

        _dirty = new Label { Text = "" };
        _dirty.AddThemeColorOverride("font_color", EditorUx.Accent);
        _dirty.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        header.AddChild(_dirty);

        _formKey = EditorUx.StatusPill("");
        header.AddChild(_formKey);

        _tabs = new TabContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _tabs.AddThemeStyleboxOverride("panel", EditorUx.Fill(EditorUx.Surface, EditorUx.Border, 1, 4));
        _tabs.AddThemeStyleboxOverride("tab_selected", EditorUx.Padded(EditorUx.Card, EditorUx.Accent, 1, 4, 8));
        _tabs.AddThemeStyleboxOverride("tab_unselected", EditorUx.Padded(EditorUx.Base, EditorUx.BorderSoft, 1, 4, 8));
        _tabs.AddThemeStyleboxOverride("tab_hovered", EditorUx.Padded(EditorUx.CardHover, EditorUx.BorderSoft, 1, 4, 8));
        _tabs.AddThemeColorOverride("font_selected_color", EditorUx.TextTitle);
        _tabs.AddThemeColorOverride("font_unselected_color", EditorUx.TextMuted);
        _tabs.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        column.AddChild(_tabs);

        column.AddChild(EditorUx.Divider());

        _warning = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(240), 0),
            Visible = false,
            Text = "Apply writes the record to OpenCommonwealth.esp and moves the object here only "
                 + "for this session. Closing the cell without saving the scene reverts what you see, "
                 + "not what was saved. Recompile the cell to make the change real, and enable "
                 + "OpenCommonwealth.esp in your load order or the recompile will not see it.",
        };
        _warning.AddThemeColorOverride("font_color", EditorUx.Accent);
        _warning.AddThemeFontSizeOverride("font_size", EditorUx.Px(10));
        column.AddChild(_warning);

        var footer = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        footer.AddThemeConstantOverride("separation", EditorUx.Px(6));
        column.AddChild(footer);
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _cancelButton = EditorUx.SecondaryButton("Cancel");
        _cancelButton.CustomMinimumSize = new Vector2(EditorUx.Px(72), EditorUx.Px(28));
        _cancelButton.Pressed += OnCancel;
        footer.AddChild(_cancelButton);

        _applyButton = EditorUx.SecondaryButton("Apply");
        _applyButton.CustomMinimumSize = new Vector2(EditorUx.Px(72), EditorUx.Px(28));
        _applyButton.Pressed += () => Commit(false);
        footer.AddChild(_applyButton);

        _okButton = EditorUx.PrimaryButton("OK");
        _okButton.CustomMinimumSize = new Vector2(EditorUx.Px(72), EditorUx.Px(28));
        _okButton.Pressed += () => Commit(true);
        footer.AddChild(_okButton);

        Clear();
    }

    public void Clear()
    {
        _selectionToken++;
        _edit = null;
        UsedBy = null;
        _usedByBody = null;
        _title.Text = "No reference selected";
        _formKey.Text = "";
        _dirty.Text = "";
        ClearTabs();
        _materials = null!;
        UpdateFooter();
    }

    public void ShowMessage(string message)
    {
        Clear();
        _title.Text = message;
    }

    private void ClearTabs()
    {
        foreach (var child in _tabs.GetChildren())
        {
            _tabs.RemoveChild(child);
            child.QueueFree();
        }
    }

    public void Show(ReferenceProperties reference)
    {
        var token = ++_selectionToken;
        _edit = new ReferenceEdit(reference);

        _title.Text = reference.DisplayName;
        _formKey.Text = reference.FormKey;
        ClearTabs();

        BuildMainTab(reference);
        BuildOwnershipTab();
        BuildLinkedRefTab();
        BuildEnableParentTab();
        BuildActivateParentsTab(reference);
        BuildTeleportTab();
        BuildPatrolTab(reference);
        BuildScriptsTab(reference);
        BuildPrimitiveTab();
        BuildLocationTab(reference);
        BuildRoomPortalTab(reference);
        BuildLockTab(reference);
        BuildExtraDataTab(reference);
        BuildLightDataTab(reference);
        BuildMarkerTab(reference);
        BuildCellTab();
        BuildUsedByTab();

        MarkDirty();
        if (reference.ModelPath != null) FetchMaterialCount(reference.ModelPath, token);
    }

    private VBoxContainer Tab(string name)
    {
        var scroll = new ScrollContainer
        {
            Name = name,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _tabs.AddChild(scroll);

        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", EditorUx.Px(8));
        scroll.AddChild(body);
        return body;
    }

    private void BuildMainTab(ReferenceProperties r)
    {
        var body = Tab("Main");

        body.AddChild(EditorUx.SectionTitle("General"));
        var grid = Grid(body);

        AddLabel(grid, "Editor ID");
        grid.AddChild(TextField(r.EditorId, v => { _edit!.EditorId = v; MarkDirty(); }));

        AddLabel(grid, "Base Object");
        grid.AddChild(ReadOnlyField(r.BaseEditorId ?? r.BaseName ?? r.BaseFormKey));
        AddLabel(grid, "Base FormKey");
        grid.AddChild(ReadOnlyField(r.BaseFormKey, code: true));
        AddLabel(grid, "Base Type");
        grid.AddChild(ReadOnlyField(r.BaseType));
        AddLabel(grid, "Record Type");
        grid.AddChild(ReadOnlyField(r.RecordType));
        AddLabel(grid, "Layer");
        grid.AddChild(ReadOnlyField(r.LayerEditorId ?? r.Layer));
        AddLabel(grid, "Encounter Zone");
        grid.AddChild(ReadOnlyField(r.EncounterZoneEditorId ?? r.EncounterZone));
        AddLabel(grid, "Attach Ref");
        grid.AddChild(ReadOnlyField(r.AttachRef, code: true));
        AddLabel(grid, "Model");
        grid.AddChild(ReadOnlyField(r.ModelPath));
        AddLabel(grid, "Materials Used");
        _materials = ReadOnlyField(r.ModelPath == null ? "-" : "checking...");
        grid.AddChild(_materials);

        body.AddChild(EditorUx.SectionTitle("3D Data"));
        var transform = Grid(body);
        AddLabel(transform, "Position");
        transform.AddChild(VectorRow(_edit!.Position, v => { _edit.Position = v; MarkDirty(); EmitSignal(SignalName.TransformEdited); }, 0.01f));
        AddLabel(transform, "Rotation (deg)");
        transform.AddChild(VectorRow(_edit.RotationDegrees, v => { _edit.RotationDegrees = v; MarkDirty(); EmitSignal(SignalName.TransformEdited); }, 0.1f));
        AddLabel(transform, "Scale");
        transform.AddChild(FloatField(_edit.Scale, v => { _edit.Scale = (float)v; MarkDirty(); EmitSignal(SignalName.TransformEdited); }, 0.01f, 0.01, 100));

        body.AddChild(EditorUx.SectionTitle($"Header Flags  (0x{r.Flags:X8})"));
        var flags = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddChild(flags);

        if (_edit.SupportsRespawn)
            flags.AddChild(CheckRow("Respawns", _edit.Respawns, on => { _edit.Respawns = on; MarkDirty(); }));
        foreach (var flag in r.FlagTable)
        {
            if (flag.Name == EditorCellPipeline.NoRespawnFlagName) continue;
            var name = flag.Name;
            flags.AddChild(CheckRow(name, _edit.HasFlag(name), on => { _edit.SetFlag(name, on); MarkDirty(); }));
        }
    }

    private void BuildOwnershipTab()
    {
        var body = Tab("Owner");
        body.AddChild(EditorUx.SectionTitle("Ownership (XOWN / XRNK)"));
        var grid = Grid(body);

        var rank = IntField(_edit!.FactionRank ?? -1, v => { _edit.FactionRank = v < 0 ? null : v; MarkDirty(); }, -1, 100);

        AddLabel(grid, "Owner");
        grid.AddChild(TextField(_edit.Owner, v =>
        {
            _edit.Owner = v;
            // The model drops the rank with the owner; the spin box has to follow or the panel
            // shows a rank that was never saved.
            if (_edit.FactionRank == null) rank.Value = -1;
            MarkDirty();
        }, "FormKey, e.g. 0001CDE0:Fallout4.esm"));
        AddLabel(grid, "Owner Name");
        grid.AddChild(ReadOnlyField(_edit.Original.Ownership?.OwnerEditorId));
        AddLabel(grid, "Faction Rank");
        grid.AddChild(rank);
        body.AddChild(CheckRow("No Crime", _edit.NoCrime, on => { _edit.NoCrime = on; MarkDirty(); }));
        body.AddChild(Hint("Clearing the Owner field removes ownership and its rank together. "
                         + "Rank -1 means unset."));
    }

    private void BuildLinkedRefTab()
    {
        var body = Tab("Linked");
        body.AddChild(EditorUx.SectionTitle($"Linked Refs (XLKR)  -  {_edit!.LinkedReferences.Count}"));

        if (_edit.LinkedReferences.Count == 0) body.AddChild(Hint("This reference has no linked references."));

        for (var i = 0; i < _edit.LinkedReferences.Count; i++)
        {
            var index = i;
            var link = _edit.LinkedReferences[i];
            var grid = Grid(body);

            AddLabel(grid, "Keyword");
            grid.AddChild(TextField(link.Keyword, v =>
            {
                _edit.LinkedReferences[index] = _edit.LinkedReferences[index] with { Keyword = v };
                MarkDirty();
            }));
            AddLabel(grid, "Target");
            grid.AddChild(TextField(link.Reference, v =>
            {
                _edit.LinkedReferences[index] = _edit.LinkedReferences[index] with { Reference = v };
                MarkDirty();
            }));
            AddLabel(grid, "Target Name");
            grid.AddChild(ReadOnlyField(link.ReferenceEditorId));
        }
    }

    private void BuildEnableParentTab()
    {
        var body = Tab("Enable");
        body.AddChild(EditorUx.SectionTitle("Enable Parent (XESP)"));
        var grid = Grid(body);
        AddLabel(grid, "Parent");
        grid.AddChild(TextField(_edit!.EnableParentReference, v => { _edit.EnableParentReference = v; MarkDirty(); }, "FormKey"));
        body.AddChild(CheckRow("Set enable state to opposite of parent", _edit.EnableParentOpposite,
            on => { _edit.EnableParentOpposite = on; MarkDirty(); }));
        body.AddChild(Hint("Clear the Parent field to remove the enable parent."));
    }

    private void BuildActivateParentsTab(ReferenceProperties r)
    {
        var body = Tab("Activate");
        body.AddChild(EditorUx.SectionTitle("Activate Parents (XACT / XAPR)"));

        if (_edit!.ActivateParents.Count == 0)
        {
            body.AddChild(Hint("This reference has no activate parents."));
            return;
        }

        var grid = Grid(body);
        AddLabel(grid, "Flags");
        grid.AddChild(ReadOnlyField(r.ActivateParents?.Flags));

        for (var i = 0; i < _edit.ActivateParents.Count; i++)
        {
            var index = i;
            var parent = _edit.ActivateParents[i];
            AddLabel(grid, parent.ReferenceEditorId ?? parent.Reference ?? $"Parent {i + 1}");
            grid.AddChild(FloatField(parent.Delay, v =>
            {
                _edit.ActivateParents[index] = _edit.ActivateParents[index] with { Delay = (float)v };
                MarkDirty();
            }, 0.05f, 0, 3600));
        }
        body.AddChild(Hint("Delay is editable. Adding or removing parents is not supported yet."));
    }

    private void BuildTeleportTab()
    {
        var body = Tab("Teleport");
        body.AddChild(EditorUx.SectionTitle("Teleport (XTEL)"));

        if (_edit!.Original.Teleport == null)
        {
            body.AddChild(Hint("This reference is not a teleport door."));
            return;
        }

        var grid = Grid(body);
        AddLabel(grid, "Destination Door");
        grid.AddChild(TextField(_edit.TeleportDoor, v => { _edit.TeleportDoor = v; MarkDirty(); }, "FormKey"));
        AddLabel(grid, "Position");
        grid.AddChild(VectorRow(_edit.TeleportPosition, v => { _edit.TeleportPosition = v; MarkDirty(); }, 0.01f));
        AddLabel(grid, "Rotation (deg)");
        grid.AddChild(VectorRow(_edit.TeleportRotationDegrees, v => { _edit.TeleportRotationDegrees = v; MarkDirty(); }, 0.1f));
    }

    private void BuildPatrolTab(ReferenceProperties r)
    {
        var body = Tab("Patrol");
        body.AddChild(EditorUx.SectionTitle("Patrol (XPRD / XPPA)"));

        if (r.Patrol == null)
        {
            body.AddChild(Hint("This reference has no patrol data."));
            return;
        }

        var grid = Grid(body);
        AddLabel(grid, "Idle Time");
        grid.AddChild(ReadOnlyField(r.Patrol.IdleTime.ToString("0.###")));
        AddLabel(grid, "Idle");
        grid.AddChild(ReadOnlyField(r.Patrol.Idle));
        AddLabel(grid, "Topic");
        grid.AddChild(ReadOnlyField(r.Patrol.Topic));
        body.AddChild(Hint("Read-only: patrol data carries linked idle and topic records that a "
                         + "naive write would corrupt."));
    }

    private void BuildScriptsTab(ReferenceProperties r)
    {
        var body = Tab("Scripts");
        body.AddChild(EditorUx.SectionTitle($"Scripts (VMAD)  -  {r.Scripts.Count}"));

        if (r.Scripts.Count == 0) body.AddChild(Hint("No scripts attached."));

        foreach (var script in r.Scripts)
        {
            var name = new Label { Text = script.Name };
            name.AddThemeColorOverride("font_color", EditorUx.TextTitle);
            name.AddThemeFontSizeOverride("font_size", EditorUx.Px(12));
            body.AddChild(name);

            foreach (var property in script.Properties)
            {
                var line = new Label { Text = $"    {property.Name}  ({property.Type})" };
                line.AddThemeColorOverride("font_color", EditorUx.TextMuted);
                line.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
                body.AddChild(line);
            }
        }

        body.AddChild(EditorUx.SectionTitle("Comments (MNAM)"));
        var comments = new TextEdit
        {
            Text = _edit!.Comments ?? "",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, EditorUx.Px(70)),
            WrapMode = TextEdit.LineWrappingMode.Boundary,
        };
        comments.AddThemeColorOverride("font_color", EditorUx.TextTitle);
        comments.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        comments.AddThemeStyleboxOverride("normal", EditorUx.Padded(EditorUx.Surface, EditorUx.Border, 1, 4, 6));
        comments.AddThemeStyleboxOverride("focus", EditorUx.Padded(EditorUx.Surface, EditorUx.Accent, 1, 4, 6));
        comments.TextChanged += () => { _edit.Comments = comments.Text; MarkDirty(); };
        body.AddChild(comments);

        if (r.Scripts.Count > 0)
            body.AddChild(Hint("Script attachments and property overrides are read-only."));
    }

    private void BuildPrimitiveTab()
    {
        var body = Tab("Primitive");
        body.AddChild(EditorUx.SectionTitle("Primitive (XPRM)"));

        if (_edit!.Original.Primitive == null)
        {
            body.AddChild(Hint("This reference has no primitive bounds."));
            return;
        }

        var grid = Grid(body);
        AddLabel(grid, "Type");
        grid.AddChild(TextField(_edit.PrimitiveType, v => { _edit.PrimitiveType = v; MarkDirty(); }, "Box, Sphere, Plane, Line, Ellipsoid"));
        AddLabel(grid, "Bounds");
        grid.AddChild(VectorRow(_edit.PrimitiveBounds, v => { _edit.PrimitiveBounds = v; MarkDirty(); }, 0.5f));
    }

    private void BuildLocationTab(ReferenceProperties r)
    {
        var body = Tab("Location");
        body.AddChild(EditorUx.SectionTitle("Location (XLRL / XLRT)"));
        var grid = Grid(body);
        AddLabel(grid, "Location Ref");
        grid.AddChild(TextField(_edit!.LocationReference, v => { _edit.LocationReference = v; MarkDirty(); }, "FormKey or EditorID"));
        AddLabel(grid, "Ref Types");
        grid.AddChild(ReadOnlyField(r.LocationRefTypes.Count > 0 ? string.Join(", ", r.LocationRefTypes) : null));
        body.AddChild(Hint("Location reference types are read-only."));
    }

    private void BuildRoomPortalTab(ReferenceProperties r)
    {
        var body = Tab("Room");
        body.AddChild(EditorUx.SectionTitle("Room / Portal (XRMR / XPOD)"));

        if (r.RoomPortal == null)
        {
            body.AddChild(Hint("This reference is not a room marker or portal."));
            return;
        }

        var grid = Grid(body);
        AddLabel(grid, "Linked Rooms");
        grid.AddChild(ReadOnlyField(r.RoomPortal.LinkedRooms.Count > 0 ? string.Join(", ", r.RoomPortal.LinkedRooms) : null));
        AddLabel(grid, "Portals");
        grid.AddChild(ReadOnlyField(r.RoomPortal.PortalCount.ToString()));
        AddLabel(grid, "Room Portal");
        grid.AddChild(ReadOnlyField(r.RoomPortal.HasRoomPortal ? "yes" : "no"));
        AddLabel(grid, "Lighting Template");
        grid.AddChild(ReadOnlyField(r.RoomPortal.LightingTemplate));
        AddLabel(grid, "Image Space");
        grid.AddChild(ReadOnlyField(r.RoomPortal.ImageSpace));
        body.AddChild(Hint("Read-only: occlusion links are resolved against other references in the cell."));
    }

    private void BuildLockTab(ReferenceProperties r)
    {
        var body = Tab("Lock");
        body.AddChild(EditorUx.SectionTitle("Lock (XLOC)"));

        if (r.Details == null)
        {
            body.AddChild(Hint(DetailsMissing));
            return;
        }

        if (r.Details.Lock == null)
        {
            body.AddChild(Hint("This reference is not locked."));
            return;
        }

        AddRows(body, ReferenceDetailRows.Lock(r.Details.Lock));
        body.AddChild(Hint("Read-only: the lock payload also carries the key link and a flag word that a blind write would corrupt."));
    }

    private void BuildExtraDataTab(ReferenceProperties r)
    {
        var body = Tab("Extra");
        body.AddChild(EditorUx.SectionTitle("Extra Data (XCNT / XHLT / XHTW / XACT)"));

        if (r.Details == null)
        {
            body.AddChild(Hint(DetailsMissing));
            return;
        }

        AddRows(body, ReferenceDetailRows.Extra(r.Details.Extra, r.Details.LevelModifier, r.OpenByDefault, r.IgnoredBySandbox));
        body.AddChild(Hint("Read-only. A dash means the reference does not carry that subrecord."));
    }

    private void BuildLightDataTab(ReferenceProperties r)
    {
        var body = Tab("Light");
        body.AddChild(EditorUx.SectionTitle("Light Data (XLIG / XALP / XRDS)"));

        if (r.Details == null)
        {
            body.AddChild(Hint(DetailsMissing));
            return;
        }

        AddRows(body, ReferenceDetailRows.Light(r.Details.LightData));
        body.AddChild(EditorUx.SectionTitle("Emittance (XEMI)"));
        AddRows(body, [new DetailRow("Emittance", r.Details.Emittance)]);
        body.AddChild(Hint("Read-only. A dash means the reference does not carry that subrecord."));
    }

    private void BuildMarkerTab(ReferenceProperties r)
    {
        var body = Tab("Marker");
        body.AddChild(EditorUx.SectionTitle("Map Marker"));

        if (r.MapMarker == null)
        {
            body.AddChild(Hint("This reference is not a map marker."));
            return;
        }

        AddRows(body, ReferenceDetailRows.Marker(r.MapMarker));
        body.AddChild(Hint("Read-only."));
    }

    private void BuildCellTab()
    {
        var body = Tab("Cell");
        body.AddChild(EditorUx.SectionTitle("Cell Ownership"));

        if (Cell == null)
        {
            body.AddChild(Hint("Cell details were not read."));
            return;
        }

        AddRows(body, ReferenceDetailRows.CellOwnership(Cell));
        body.AddChild(EditorUx.SectionTitle(Cell.Interior ? "Interior Data" : "Exterior Data"));
        AddRows(body, ReferenceDetailRows.CellArea(Cell));
        body.AddChild(Hint("Read-only: the owning cell record is not rewritten from this panel."));
    }

    private void BuildUsedByTab()
    {
        _usedByBody = Tab("Used By");
        _usedByRead = UsedBy != null || (_edit != null && _usedByDoneKey == _edit.Original.FormKey);
        FillUsedBy();
    }

    public void SetUsedBy(string formKey, UsedByInfo? info)
    {
        if (_edit?.Original.FormKey != formKey || _usedByBody == null || !IsInstanceValid(_usedByBody)) return;
        UsedBy = info;
        _usedByDoneKey = formKey;
        _usedByRead = true;
        FillUsedBy();
    }

    private void FillUsedBy()
    {
        var body = _usedByBody!;
        foreach (var child in body.GetChildren())
        {
            body.RemoveChild(child);
            child.QueueFree();
        }

        body.AddChild(EditorUx.SectionTitle("Records That Link Here"));
        if (!_usedByRead) { body.AddChild(Hint("Reading links...")); return; }
        if (UsedBy == null) { body.AddChild(Hint("Links could not be read.")); return; }

        body.AddChild(Hint(ReferenceDetailRows.UsedBySummary(UsedBy)));
        AddRows(body, ReferenceDetailRows.UsedBy(UsedBy));
    }

    private static void AddRows(Control body, IEnumerable<DetailRow> rows)
    {
        var grid = Grid(body);
        foreach (var row in rows)
        {
            AddLabel(grid, row.Label);
            grid.AddChild(ReadOnlyField(row.Value));
        }
    }

    private void MarkDirty()
    {
        var changed = _edit?.ChangedFields() ?? [];
        _dirty.Text = changed.Count == 0 ? "" : $"{changed.Count} edited";
        UpdateFooter();
    }

    private void UpdateFooter()
    {
        var dirty = _edit?.IsDirty ?? false;
        _okButton.Disabled = !dirty;
        _applyButton.Disabled = !dirty;
        _cancelButton.Disabled = !dirty;
        _warning.Visible = dirty;
    }

    private void OnCancel()
    {
        if (_edit == null) return;
        _edit.Reset();
        Show(_edit.Original);
        EmitSignal(SignalName.TransformEdited);
    }

    private void Commit(bool close)
    {
        if (_edit == null) return;
        var result = ReferenceWriteback.Commit(_edit);
        GD.Print($"Reference: {result.Message}");
        if (!result.Ok) { _title.Text = result.Message; return; }
        var saved = Saved(_edit);
        Committed?.Invoke(saved);
        if (close) { Clear(); return; }
        Show(saved);
    }

    // After Apply the panel stays open, so the new baseline has to carry EVERY committed field.
    // Miss one and its tab reports itself dirty again the moment the panel rebuilds.
    private static ReferenceProperties Saved(ReferenceEdit edit)
    {
        var before = edit.Original;
        var ownerUnchanged = edit.Owner == before.Ownership?.Owner;

        return before with
        {
            EditorId = edit.EditorId,
            Flags = edit.Flags,
            Position = edit.Position,
            Rotation = edit.RotationRadians,
            Scale = edit.Scale,
            Comments = edit.Comments,
            LocationReference = edit.LocationReference,
            Ownership = string.IsNullOrWhiteSpace(edit.Owner) ? null : new OwnershipInfo(
                edit.Owner,
                ownerUnchanged ? before.Ownership?.OwnerEditorId : null,
                edit.NoCrime,
                edit.FactionRank),
            EnableParent = string.IsNullOrWhiteSpace(edit.EnableParentReference) ? null
                : new EnableParentInfo(edit.EnableParentReference, edit.EnableParentOpposite),
            Teleport = before.Teleport == null ? null
                : new TeleportInfo(edit.TeleportDoor, edit.TeleportPosition, edit.TeleportRotationRadians),
            Primitive = before.Primitive == null ? null
                : new PrimitiveInfo(edit.PrimitiveType, edit.PrimitiveBounds),
            LinkedReferences = edit.LinkedReferences.ToList(),
            ActivateParents = before.ActivateParents == null ? null
                : before.ActivateParents with { Parents = edit.ActivateParents.ToList() },
        };
    }

    private static GridContainer Grid(Control parent)
    {
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", EditorUx.Px(8));
        grid.AddThemeConstantOverride("v_separation", EditorUx.Px(4));
        parent.AddChild(grid);
        return grid;
    }

    private static void AddLabel(GridContainer grid, string text)
    {
        var label = new Label { Text = text, CustomMinimumSize = new Vector2(EditorUx.Px(104), 0) };
        label.AddThemeColorOverride("font_color", EditorUx.TextMuted);
        label.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        grid.AddChild(label);
    }

    private static Label ReadOnlyField(string? text, bool code = false)
    {
        var label = new Label
        {
            Text = string.IsNullOrWhiteSpace(text) ? "-" : text,
            ClipText = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = text ?? "",
        };
        label.AddThemeColorOverride("font_color", string.IsNullOrWhiteSpace(text) ? EditorUx.TextDisabled
            : code ? EditorUx.TextCode : EditorUx.TextTitle);
        label.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        return label;
    }

    private static LineEdit TextField(string? value, Action<string?> onChanged, string placeholder = "")
    {
        var field = EditorUx.Field(placeholder);
        field.Text = value ?? "";
        field.CustomMinimumSize = new Vector2(0, EditorUx.Px(24));
        field.TextChanged += text => onChanged(string.IsNullOrWhiteSpace(text) ? null : text);
        return field;
    }

    private static SpinBox MakeSpin(double value, double step, double min, double max)
    {
        var spin = new SpinBox
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            Value = value,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(EditorUx.Px(56), EditorUx.Px(24)),
        };
        spin.GetLineEdit().AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        spin.GetLineEdit().AddThemeColorOverride("font_color", EditorUx.TextTitle);
        spin.GetLineEdit().AddThemeStyleboxOverride("normal", EditorUx.Padded(EditorUx.Surface, EditorUx.Border, 1, 3, 4));
        spin.GetLineEdit().AddThemeStyleboxOverride("focus", EditorUx.Padded(EditorUx.Surface, EditorUx.Accent, 1, 3, 4));
        return spin;
    }

    private static SpinBox FloatField(double value, Action<double> onChanged, double step, double min, double max)
    {
        var spin = MakeSpin(value, step, min, max);
        spin.ValueChanged += v => onChanged(v);
        return spin;
    }

    private static SpinBox IntField(int value, Action<int> onChanged, int min, int max)
    {
        var spin = MakeSpin(value, 1, min, max);
        spin.ValueChanged += v => onChanged((int)v);
        return spin;
    }

    // Position values run to five digits in game units, so three separate SpinBoxes in a row is the
    // only layout that stays readable in a dock this narrow.
    private static Control VectorRow(Vec3 value, Action<Vec3> onChanged, float step)
    {
        var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("separation", EditorUx.Px(3));

        var current = value;
        var x = MakeSpin(value.X, step, -1_000_000, 1_000_000);
        var y = MakeSpin(value.Y, step, -1_000_000, 1_000_000);
        var z = MakeSpin(value.Z, step, -1_000_000, 1_000_000);

        x.ValueChanged += v => { current = current with { X = (float)v }; onChanged(current); };
        y.ValueChanged += v => { current = current with { Y = (float)v }; onChanged(current); };
        z.ValueChanged += v => { current = current with { Z = (float)v }; onChanged(current); };

        row.AddChild(x);
        row.AddChild(y);
        row.AddChild(z);
        return row;
    }

    private static Control CheckRow(string name, bool on, Action<bool> onToggled)
    {
        var check = new CheckBox { Text = name, ButtonPressed = on };
        check.AddThemeColorOverride("font_color", on ? EditorUx.TextTitle : EditorUx.TextMuted);
        check.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        check.Toggled += pressed =>
        {
            check.AddThemeColorOverride("font_color", pressed ? EditorUx.TextTitle : EditorUx.TextMuted);
            onToggled(pressed);
        };
        return check;
    }

    private static Label Hint(string text)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(240), 0),
        };
        label.AddThemeColorOverride("font_color", EditorUx.TextDisabled);
        label.AddThemeFontSizeOverride("font_size", EditorUx.Px(10));
        return label;
    }

    // Constraint: runs off the editor thread because Radicle has to read the mesh; the token check drops a stale answer.
    private void FetchMaterialCount(string modelPath, int token)
    {
        Task.Run(() =>
        {
            var text = EditorCellPipeline.MaterialCountFor(modelPath);
            Callable.From(() =>
            {
                if (token != _selectionToken || _materials == null || !IsInstanceValid(_materials)) return;
                _materials.Text = text;
            }).CallDeferred();
        });
    }
}
#endif
