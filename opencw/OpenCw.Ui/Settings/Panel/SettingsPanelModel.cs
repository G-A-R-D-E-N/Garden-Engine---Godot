namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public enum PanelLevel
{
    Categories,
    Options,
    Controls,
}

public sealed class SettingsPanelModel
{
    public const int VisibleRows = 8;
    public const double ScrollStep = 0.05;

    private readonly SettingsModel _settings;
    private readonly bool _pause;
    private readonly KeyBindingModel? _keys;
    private IReadOnlyList<PanelRow> _rows = Array.Empty<PanelRow>();

    public SettingsPanelModel(SettingsModel settings, bool pause, KeyBindingModel? keys = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _pause = pause;
        _keys = keys;
    }

    public InputDevice Device { get; set; }

    public bool Remapping => _keys is { State: not CaptureState.Idle };

    public ControlRow? SelectedControl => Level == PanelLevel.Controls && Row >= 0 && Row < ControlRows.All.Count ? ControlRows.All[Row] : null;

    public string? Code(ControlRow row) => _keys?.Get(row.ActionId, Device, BindingSlot.Primary);

    public CaptureOutcome Capture(string code)
    {
        var outcome = _keys?.Capture(code) ?? CaptureOutcome.Ignored;
        if (outcome != CaptureOutcome.Conflict)
            return outcome;
        _keys!.Resolve(_keys!.Conflicts[0].Slot == BindingSlot.Primary ? ConflictResolution.Swap : ConflictResolution.Unbind);
        return CaptureOutcome.Bound;
    }

    public bool Tick(double seconds)
    {
        var reverted = _settings.Tick(seconds);
        if (reverted)
            Rebuild();
        var keysChanged = _keys?.Tick(seconds) ?? false;
        return reverted || keysChanged;
    }

    public PanelLevel Level { get; private set; }

    public int Category { get; private set; }

    public int Row { get; private set; }

    public int First { get; private set; }

    public bool Pause => _pause;

    public IReadOnlyList<PanelRow> Rows => _rows;

    public PanelRow? Selected => Level == PanelLevel.Options && Row >= 0 && Row < _rows.Count ? _rows[Row] : null;

    public bool Up() => Select((Level == PanelLevel.Categories ? Category : Row) - 1);

    public bool Down() => Select((Level == PanelLevel.Categories ? Category : Row) + 1);

    public bool Accept()
    {
        if (Level == PanelLevel.Categories)
            return Enter();
        if (Level == PanelLevel.Controls)
            return !Remapping && SelectedControl is { } control && _keys!.BeginCapture(control.ActionId, Device, BindingSlot.Primary);
        return Selected is { } row && row.Control switch
        {
            PanelControl.Checkbox => Write(row, SettingValue.Toggle(!Flag(row))),
            PanelControl.Stepper => StepTo(row, (IndexOf(row) + 1) % row.Options.Count),
            _ => false,
        };
    }

    public bool Left() => Adjust(-1);

    public bool Right() => Adjust(1);

    public bool Back()
    {
        if (Level == PanelLevel.Categories)
            return false;
        if (Remapping)
            _keys!.CancelCapture();
        else
            Level = PanelLevel.Categories;
        return true;
    }

    public bool Flag(PanelRow row) => _settings.Value(row.DefId).Flag;

    public int IndexOf(PanelRow row)
    {
        var id = _settings.Value(row.DefId).Text;
        return Math.Max(0, row.Options.ToList().FindIndex(o => o.Id == id));
    }

    public double Fraction(PanelRow row)
    {
        var def = Def(row);
        return Math.Clamp((_settings.Value(row.DefId).Number - def.Min) / (def.Max - def.Min), 0, 1);
    }

    public bool Select(int index)
    {
        var count = Level switch
        {
            PanelLevel.Categories => SettingsPanelRows.Categories.Count,
            PanelLevel.Controls => ControlRows.All.Count,
            _ => _rows.Count,
        };
        var current = Level == PanelLevel.Categories ? Category : Row;
        if (Remapping || index < 0 || index >= count || index == current)
            return false;
        if (Level == PanelLevel.Categories)
            Category = index;
        else
        {
            Row = index;
            First = Math.Clamp(First, Math.Max(0, Row - VisibleRows + 1), Row);
        }
        return true;
    }

    public bool Defaults()
    {
        if (Level == PanelLevel.Controls && !Remapping)
        {
            var before = DeviceCodes();
            _keys!.ResetDevice(Device);
            return !before.SequenceEqual(DeviceCodes());
        }
        if (Level != PanelLevel.Options)
            return false;
        var changed = false;
        foreach (var row in SettingsPanelRows.Rows(Category, _pause, string.Empty))
        {
            var before = _settings.Value(row.DefId);
            _settings.Set(row.DefId, Def(row).Default);
            changed |= _settings.Value(row.DefId) != before;
        }
        _settings.Apply();
        Rebuild();
        return changed;
    }

    private List<string?> DeviceCodes()
    {
        var keys = _keys!;
        var device = Device;
        return keys.Actions.SelectMany(a => new[] { BindingSlot.Primary, BindingSlot.Secondary }.Select(slot => keys.Get(a.Id, device, slot))).ToList();
    }

    private void Rebuild()
    {
        _rows = SettingsPanelRows.Rows(Category, _pause, _settings.Value("gameplay.difficulty").Text);
        var count = Level == PanelLevel.Controls ? ControlRows.All.Count : _rows.Count;
        Row = Math.Clamp(Row, 0, Math.Max(0, count - 1));
        First = Math.Clamp(First, Math.Max(0, Row - VisibleRows + 1), Math.Max(0, Math.Min(Row, count - VisibleRows)));
    }

    private bool Enter()
    {
        var controls = Category == SettingsPanelRows.ControlsCategory;
        if (!SettingsPanelRows.HasRows(Category) || controls && _keys is null)
            return false;
        Row = 0;
        First = 0;
        Rebuild();
        Level = controls ? PanelLevel.Controls : PanelLevel.Options;
        return true;
    }

    private bool Adjust(int direction)
    {
        if (Selected is not { } row)
            return false;
        if (row.Control == PanelControl.Stepper)
        {
            var next = IndexOf(row) + direction;
            return next >= 0 && next < row.Options.Count && StepTo(row, next);
        }
        if (row.Control != PanelControl.Scrollbar)
            return false;
        var def = Def(row);
        var fraction = Math.Clamp(Fraction(row) + direction * ScrollStep, 0, 1);
        return Write(row, SettingValue.Slider(def.Min + fraction * (def.Max - def.Min)));
    }

    private bool StepTo(PanelRow row, int index) => Write(row, SettingValue.Choice(row.Options[index].Id));

    private bool Write(PanelRow row, SettingValue value)
    {
        var before = _settings.Value(row.DefId);
        if (!_settings.Set(row.DefId, value) || _settings.Value(row.DefId) == before)
            return false;
        _settings.Apply();
        Rebuild();
        return true;
    }

    private SettingDef Def(PanelRow row) => _settings.Definitions.First(d => d.Id == row.DefId);
}
}
