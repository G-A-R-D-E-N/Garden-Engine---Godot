using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Character;

public abstract class CharacterMenuController
{
    private static readonly IReadOnlyDictionary<MenuInputAction, Func<CharacterMenuController, bool>> InputCommands =
        new Dictionary<MenuInputAction, Func<CharacterMenuController, bool>>
        {
            [MenuInputAction.Up] = controller => { controller.Move(-1); return true; },
            [MenuInputAction.Down] = controller => { controller.Move(1); return true; },
            [MenuInputAction.Left] = controller => { controller.Step(controller.SelectedIndex, -1); return true; },
            [MenuInputAction.Right] = controller => { controller.Step(controller.SelectedIndex, 1); return true; },
            [MenuInputAction.Accept] = controller => { controller.Activate(controller.SelectedIndex); return true; },
            [MenuInputAction.Back] = controller => { controller.Cancel(); return true; },
            [MenuInputAction.PageUp] = controller => { controller.RunGlobal(controller.UndoCore); return true; },
            [MenuInputAction.PageDown] = controller => { controller.RunGlobal(controller.RedoCore); return true; },
            [MenuInputAction.TabPrev] = controller => controller.Tab(-1),
            [MenuInputAction.TabNext] = controller => controller.Tab(1),
        };

    private int _selected;

    public event Action? Changed;

    public event Action<bool>? Finished;

    public abstract string Title { get; }

    public abstract string Header { get; }

    public abstract IReadOnlyList<MenuHint> Hints { get; }

    public abstract int RowCount { get; }

    public virtual string Footer => "PgUp or LT: undo    PgDn or RT: redo";

    public virtual IReadOnlyList<MenuTextLine> SideLines => Array.Empty<MenuTextLine>();

    public virtual IReadOnlyList<string> Tabs => Array.Empty<string>();

    public virtual int TabIndex => 0;

    public string Message { get; protected set; } = string.Empty;

    public bool IsFinished { get; private set; }

    public int SelectedIndex => RowCount == 0 ? -1 : Math.Clamp(_selected, 0, RowCount - 1);

    public abstract ValueRowKind Kind(int row);

    public abstract string Label(int row);

    public abstract string ValueText(int row);

    public abstract double Fraction(int row);

    public abstract bool Enabled(int row);

    public abstract bool CanStep(int row, int direction);

    public virtual bool HoldsOnPress(int row) => false;

    public bool Select(int row)
    {
        if (IsFinished || !InRange(row)) return false;
        if (row != SelectedIndex)
        {
            _selected = row;
            Raise();
        }
        return true;
    }

    public bool Step(int row, int direction) => Run(row, () => StepCore(row, direction));

    public bool SetFraction(int row, double fraction, bool coalesce) =>
        Run(row, () => SetFractionCore(row, Math.Clamp(fraction, 0, 1), coalesce));

    public bool Activate(int row) => Run(row, () => ActivateCore(row));

    public bool Hold(int row, bool down) => Run(row, () => HoldCore(row, down));

    public virtual void EndDrag()
    {
    }

    public virtual bool SelectTab(int index) => false;

    public virtual bool Handle(MenuInputAction action)
    {
        if (IsFinished) return false;
        return InputCommands.TryGetValue(action, out var command) ? command(this) : HandleExtra(action);
    }

    public void Cancel()
    {
        if (IsFinished) return;
        OnCancel();
        Finish(false);
    }

    protected abstract bool UndoCore();

    protected abstract bool RedoCore();

    protected abstract bool StepCore(int row, int direction);

    protected abstract bool SetFractionCore(int row, double fraction, bool coalesce);

    protected abstract bool ActivateCore(int row);

    protected virtual bool HoldCore(int row, bool down) => false;

    protected virtual bool HandleExtra(MenuInputAction action) => false;

    protected virtual void OnCancel()
    {
    }

    protected bool InRange(int row) => row >= 0 && row < RowCount;

    protected void Raise() => Changed?.Invoke();

    protected void Finish(bool confirmed)
    {
        if (IsFinished) return;
        IsFinished = true;
        Finished?.Invoke(confirmed);
        Raise();
    }

    protected virtual bool OnTab(int delta)
    {
        var count = Tabs.Count;
        if (count < 2) return false;
        SelectTab(((TabIndex + delta) % count + count) % count);
        return true;
    }

    protected void RunGlobal(Func<bool> action)
    {
        Message = string.Empty;
        action();
        Raise();
    }

    private bool Run(int row, Func<bool> action)
    {
        if (IsFinished || !InRange(row)) return false;
        Message = string.Empty;
        var result = action();
        Raise();
        return result;
    }

    private bool Tab(int delta)
    {
        Message = string.Empty;
        var handled = OnTab(delta);
        if (handled) Raise();
        return handled;
    }

    private void Move(int delta)
    {
        if (RowCount == 0) return;
        _selected = ((SelectedIndex + delta) % RowCount + RowCount) % RowCount;
        Raise();
    }
}

public sealed class StatAllocationController : CharacterMenuController
{
    private enum Command { Undo, Redo, Reset, Preset, Rename, Confirm }

    private static readonly IReadOnlyDictionary<Command, Func<StatAllocationController, bool>> Commands =
        new Dictionary<Command, Func<StatAllocationController, bool>>
        {
            [Command.Undo] = c => c._model.Undo(),
            [Command.Redo] = c => c._model.Redo(),
            [Command.Reset] = c => c._model.Reset(),
            [Command.Preset] = c => c.ApplyPreset(1),
            [Command.Rename] = c => c._name is { } n && (n.IsEditing ? n.EndEdit() : n.BeginEdit()),
            [Command.Confirm] = c => c.TryConfirm(),
        };

    private static readonly IReadOnlyDictionary<MenuInputAction, Action<CharacterNameModel>> NameCommands =
        new Dictionary<MenuInputAction, Action<CharacterNameModel>>
        {
            [MenuInputAction.Accept] = n => n.EndEdit(),
            [MenuInputAction.Back] = n => n.CancelEdit(),
            [MenuInputAction.Left] = n => n.Editor!.MoveCaret(-1),
            [MenuInputAction.Right] = n => n.Editor!.MoveCaret(1),
        };

    private readonly StatAllocationModel _model;
    private readonly CharacterSheetModel? _sheet;
    private readonly StatDef[] _defs;
    private readonly CharacterNameModel? _name;
    private readonly string _introduction;
    private readonly List<Command> _commands = new();
    private int _presetIndex = -1;

    public StatAllocationController(StatAllocationModel model, CharacterSheetModel? sheet = null, string title = "Allocate points",
                                    string introduction = "", CharacterNameModel? name = null)
    {
        _model = model;
        _sheet = sheet;
        _name = name;
        _introduction = introduction;
        Title = title;
        _defs = model.Stats.Visible.ToArray();
        _commands.Add(Command.Undo);
        _commands.Add(Command.Redo);
        _commands.Add(Command.Reset);
        if (model.Presets.Count > 0) _commands.Add(Command.Preset);
        if (name is not null) _commands.Add(Command.Rename);
        _commands.Add(Command.Confirm);
        _model.Changed += SyncSheet;
        if (name is not null) name.Changed += Raise;
        SyncSheet();
    }

    public override string Title { get; }

    public CharacterNameModel? NameModel => _name;

    public int NameRow => _name is null ? -1 : _defs.Length + _commands.IndexOf(Command.Rename);

    public override string Header => FormattableString.Invariant($"Points left: {_model.Remaining} of {_model.Pool}");

    public override int RowCount => _defs.Length + _commands.Count;

    public override IReadOnlyList<MenuTextLine> SideLines
    {
        get
        {
            var lines = new List<MenuTextLine>();
            lines.AddRange(NameLines());
            lines.AddRange(DescriptionLines());
            if (_sheet is null) return lines;
            lines.Add(new MenuTextLine("Effect of changes", LineTone.Heading));
            foreach (var row in _sheet.Rows)
            {
                if (!row.Changed)
                {
                    lines.Add(new MenuTextLine(FormattableString.Invariant($"{row.Label}: {row.Current:0.##}"), LineTone.Muted));
                    continue;
                }
                var tone = row.Change == SheetChange.Better ? LineTone.Good : LineTone.Bad;
                lines.Add(new MenuTextLine(FormattableString.Invariant($"{row.Label}: {row.Current:0.##}  >  {row.After:0.##}   ({row.Delta:+0.##;-0.##;0})"), tone));
            }
            return lines;
        }
    }

    public override IReadOnlyList<MenuHint> Hints
    {
        get
        {
            if (_name is { IsEditing: true })
                return new[] { new MenuHint(MenuInputAction.Accept, "Done"), new MenuHint(MenuInputAction.Back, "Cancel edit") };
            var hints = new List<MenuHint>
            {
                new(MenuInputAction.Accept, IsStat(SelectedIndex) ? "Confirm" : Label(SelectedIndex)),
                new(MenuInputAction.Back, "Cancel"),
                new(MenuInputAction.Sort, "Reset"),
            };
            if (_model.Presets.Count > 0)
            {
                hints.Add(new MenuHint(MenuInputAction.TabPrev, "Preset: " + PresetAt(Peek(-1)).Name));
                hints.Add(new MenuHint(MenuInputAction.TabNext, "Preset: " + PresetAt(Peek(1)).Name));
            }
            return hints;
        }
    }

    public override ValueRowKind Kind(int row) => IsStat(row) ? ValueRowKind.Stepper : ValueRowKind.Command;

    private static readonly Dictionary<Command, string> CommandLabels = new()
    {
        [Command.Undo] = "Undo",
        [Command.Redo] = "Redo",
        [Command.Reset] = "Reset",
        [Command.Rename] = "Rename",
    };

    public override string Label(int row)
    {
        if (row < 0 || row >= RowCount) return string.Empty;
        if (IsStat(row)) return _defs[row].Label;
        var command = CommandAt(row);
        if (command == Command.Preset) return "Preset: " + PresetAt(Peek(1)).Name;
        return CommandLabels.TryGetValue(command, out var label) ? label : "Confirm";
    }

    public override string ValueText(int row) =>
        IsStat(row) ? _model.Value(_defs[row].Id).ToString(CultureInfo.InvariantCulture) : string.Empty;

    public override double Fraction(int row)
    {
        if (!IsStat(row)) return -1;
        var def = _defs[row];
        return def.Max == def.Min ? 0 : (double)(_model.Value(def.Id) - def.Min) / (def.Max - def.Min);
    }

    private static readonly Dictionary<Command, Func<StatAllocationController, bool>> CommandChecks = new()
    {
        [Command.Undo] = static controller => controller._model.CanUndo,
        [Command.Redo] = static controller => controller._model.CanRedo,
        [Command.Reset] = static controller => controller._model.Spent > 0,
        [Command.Confirm] = static controller => controller._model.Validate().IsValid && (controller._name?.CurrentCheck.IsValid ?? true),
    };

    public override bool Enabled(int row)
    {
        if (row < 0 || row >= RowCount) return false;
        if (IsStat(row)) return true;
        return !CommandChecks.TryGetValue(CommandAt(row), out var check) || check(this);
    }

    public override bool CanStep(int row, int direction)
    {
        if (row < 0 || row >= RowCount) return false;
        if (IsStat(row)) return direction > 0 ? _model.CanIncrement(_defs[row].Id) : _model.CanDecrement(_defs[row].Id);
        return CommandAt(row) == Command.Preset;
    }

    protected override bool UndoCore() => _model.Undo();

    protected override bool RedoCore() => _model.Redo();

    protected override bool SetFractionCore(int row, double fraction, bool coalesce) => false;

    protected override bool StepCore(int row, int direction)
    {
        if (!IsStat(row)) return CommandAt(row) == Command.Preset && ApplyPreset(direction);
        var id = _defs[row].Id;
        if (direction > 0) return _model.Increment(id);
        return _model.Decrement(id);
    }

    protected override bool ActivateCore(int row)
    {
        if (IsStat(row)) return TryConfirm();
        return Commands[CommandAt(row)](this);
    }

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished || _name is not { IsEditing: true } name) return base.Handle(action);
        Message = string.Empty;
        if (NameCommands.TryGetValue(action, out var command)) command(name);
        return true;
    }

    public bool Confirm()
    {
        if (IsFinished || !CommandChecks[Command.Confirm](this)) return false;
        Message = string.Empty;
        var confirmed = TryConfirm();
        Raise();
        return confirmed;
    }

    protected override bool HandleExtra(MenuInputAction action)
    {
        if (action != MenuInputAction.Sort) return false;
        RunGlobal(() => _model.Reset());
        return true;
    }

    protected override bool OnTab(int delta)
    {
        if (_model.Presets.Count == 0) return false;
        ApplyPreset(delta);
        return true;
    }

    protected override void OnCancel()
    {
        _name?.CancelEdit();
        _model.Cancel();
    }

    private bool IsStat(int row) => row >= 0 && row < _defs.Length;

    private Command CommandAt(int row) => _commands[row - _defs.Length];

    private StatPreset PresetAt(int index) => _model.Presets[index];

    private int Peek(int delta)
    {
        var count = _model.Presets.Count;
        if (_presetIndex < 0) return delta > 0 ? 0 : count - 1;
        return ((_presetIndex + delta) % count + count) % count;
    }

    private bool ApplyPreset(int delta)
    {
        if (_model.Presets.Count == 0) return false;
        var index = Peek(delta);
        var name = PresetAt(index).Name;
        _presetIndex = index;
        return _model.ApplyPreset(name);
    }

    private IEnumerable<MenuTextLine> NameLines()
    {
        if (_name is null) yield break;
        yield return new MenuTextLine("Name", LineTone.Heading);
        var shown = _name.IsEditing ? _name.EditText : _name.Name;
        yield return new MenuTextLine(shown.Length == 0 ? "(no name)" : shown, shown.Length == 0 ? LineTone.Muted : LineTone.Normal);
        if (_name.CurrentCheck.Message is { } problem) yield return new MenuTextLine(problem, LineTone.Bad);
    }

    private IEnumerable<MenuTextLine> DescriptionLines()
    {
        if (IsStat(SelectedIndex))
        {
            var def = _defs[SelectedIndex];
            if (def.Description.Length == 0) yield break;
            yield return new MenuTextLine(def.Label, LineTone.Heading);
            yield return new MenuTextLine(def.Description);
        }
        else if (_introduction.Length > 0)
        {
            yield return new MenuTextLine(_introduction);
        }
    }

    private bool TryConfirm()
    {
        _name?.EndEdit();
        if (_name is { } name && name.CurrentCheck is { IsValid: false, Message: { } problem })
        {
            Message = problem;
            return false;
        }
        var result = _model.TryConfirm();
        if (result == AllocationConfirm.Confirmed)
        {
            Finish(true);
            return true;
        }
        if (result == AllocationConfirm.UnspentPoints)
            Message = FormattableString.Invariant($"Spend every point before confirming ({_model.Remaining} left).");
        else if (result == AllocationConfirm.Invalid)
            Message = "The allocation is not valid.";
        return false;
    }

    private void SyncSheet() => _sheet?.SetPending(_model.Values);
}
