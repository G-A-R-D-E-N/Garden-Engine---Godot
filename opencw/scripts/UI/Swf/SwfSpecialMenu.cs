using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Swf;

public sealed partial class SwfSpecialMenu : SwfArtMenu
{
    private readonly StatAllocationModel _model;
    private readonly StatAllocationController _controller;
    private readonly SwfScroll _scroll = new();
    private LineEdit? _nameEdit;
    private bool _syncing;
    private bool _finishQueued;
    private SwfTranslations _words = SwfTranslations.Empty;
    private Node2D? _vaultBoy;
    private AudioStreamPlayer? _perk;
    private int _row = -1;
    private int _spent;

    public event Action<bool>? Finished;

    public SwfSpecialMenu(StatAllocationModel model, StatAllocationController controller)
    {
        _model = model;
        _controller = controller;
        SpecialMenuArt.SelectFirst(controller);
        _spent = model.Spent;
    }

    public override string Id => "special_menu";

    public override bool IsModal => true;

    public override bool CloseOnBack => false;

    protected override string Entry => SpecialMenuArt.Movie;

    protected override bool Tinted => true;

    public override double? HintStageTop => SpecialMenuArt.HintTop;

    protected override string? HintBar => SpecialMenuArt.ButtonHintBar;

    public override IReadOnlyList<MenuHint> Hints => SpecialMenuArt.Hints(_model, _controller, _words);

    protected override void BindHintBar(SwfBindings bindings) =>
        SwfHintBars.AddBar(bindings, SpecialMenuArt.ButtonHintBar, SpecialMenuArt.BarHints(_model, _controller, UsingController, _words));

    public override IReadOnlyList<KeyBinding>? KeyOverrides => SpecialMenuArt.KeyOverrides;

    public override void _Ready()
    {
        _words = SwfMovieSource.Translations();
        base._Ready();
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;
        if (Shell is null)
        {
            GD.PushWarning("[SpecialMenu] SWF scene unavailable; keyboard fallback active.");
        }
        SyncNameEditor();
        SyncSelection();
    }

    public override void _EnterTree()
    {
        _controller.Changed += OnControllerChanged;
        _controller.Finished += OnControllerFinished;
    }

    public override void OnOpened() => QueueFocus();

    public override void OnUncovered() => QueueFocus();

    private void QueueFocus() => Callable.From(FocusIfTop).CallDeferred();

    private void FocusIfTop()
    {
        if (IsInsideTree() && GetParent() is MenuHost host && host.TopView == this && _nameEdit is not { Visible: true })
            GrabFocus();
    }

    public override void _ExitTree()
    {
        HideNameEditor();
        ReleaseFocus();
        StopPerkSound();
        _controller.Changed -= OnControllerChanged;
        _controller.Finished -= OnControllerFinished;
    }

    public override bool HandleAction(MenuInputAction action)
    {
        var editing = _controller.NameModel is { IsEditing: true };
        var spent = _model.Spent;
        var handled = Route(action, editing);
        var effective = _model.Spent != spent || _controller.IsFinished;
        foreach (var cue in SpecialMenuArt.ActionSounds(action, editing, effective))
            MenuSounds.PlayEditorId(this, cue);
        return handled;
    }

    private bool Route(MenuInputAction action, bool editing)
    {
        if (editing)
            return _controller.Handle(action);
        return action switch
        {
            MenuInputAction.Up => _controller.Select(SpecialMenuArt.Neighbor(_controller, -1)),
            MenuInputAction.Down => _controller.Select(SpecialMenuArt.Neighbor(_controller, 1)),
            MenuInputAction.TabPrev or MenuInputAction.TabNext or MenuInputAction.PageUp or MenuInputAction.PageDown or MenuInputAction.Sort => false,
            MenuInputAction.Compare => _controller.Handle(MenuInputAction.Sort),
            MenuInputAction.Favourite => _controller.Confirm(),
            MenuInputAction.Accept when SpecialMenuArt.AcceptDoesNothing(_controller) => true,
            _ => _controller.Handle(action),
        };
    }

    public override void _Process(double delta)
    {
        if (_nameEdit is { Visible: true })
            PositionNameEdit();
    }

    protected override SwfBindings Bindings() => SpecialMenuArt.Build(_model, _controller, _scroll, _words);

    public override void _GuiInput(InputEvent input)
    {
        if (Shell is null)
        {
            if (input is InputEventKey { Pressed: true, Echo: false } key && TryFallbackKey(key))
                AcceptEvent();
            return;
        }
        switch (input)
        {
            case InputEventMouseMotion motion when HitRow(motion.Position, out var hover, out _, out _):
                _controller.Select(hover);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click when HitRow(click.Position, out var row, out var dec, out var inc):
                _controller.Select(row);
                if (dec)
                    _controller.Step(row, -1);
                else if (inc)
                    _controller.Step(row, 1);
                else if (_controller.Kind(row) != ValueRowKind.Stepper)
                    _controller.Activate(row);
                AcceptEvent();
                break;
        }
    }

    private bool TryFallbackKey(InputEventKey key) => key.Keycode switch
    {
        Key.Enter or Key.KpEnter or Key.Space => HandleAction(MenuInputAction.Accept),
        Key.Escape or Key.Tab => HandleAction(MenuInputAction.Back),
        Key.Up or Key.W => HandleAction(MenuInputAction.Up),
        Key.Down or Key.S => HandleAction(MenuInputAction.Down),
        Key.Left or Key.A => HandleAction(MenuInputAction.Left),
        Key.Right or Key.D => HandleAction(MenuInputAction.Right),
        Key.R => HandleAction(MenuInputAction.Favourite),
        Key.T => HandleAction(MenuInputAction.Compare),
        _ => false,
    };

    private void OnControllerChanged()
    {
        Refresh();
        SyncNameEditor();
        SyncSelection();
        RaiseHintsChanged();
    }

    private void SyncSelection()
    {
        var row = _controller.SelectedIndex;
        var spent = _model.Spent;
        foreach (var cue in SpecialMenuArt.ChangeSounds(row != _row, spent != _spent))
            MenuSounds.PlayEditorId(this, cue);
        _spent = spent;
        if (row == _row)
            return;
        _row = row;
        ShowVaultBoy();
    }

    private void ShowVaultBoy()
    {
        StopPerkSound();
        if (_vaultBoy is { } old)
        {
            if (IsInstanceValid(old))
            {
                old.GetParent()?.RemoveChild(old);
                old.QueueFree();
            }
            _vaultBoy = null;
        }
        if (Shell is not { } shell || SpecialMenuArt.ClipFor(_model, _controller) is not { } clip || LoadClip(clip.Entry) is not { } scene)
            return;
        var node = scene.Instantiate<Node2D>();
        if (!shell.Mount(SpecialMenuArt.VaultBoyHolder, node))
        {
            GD.PushWarning($"[SpecialMenu] Vault Boy art {clip.Entry} did not mount into {SpecialMenuArt.VaultBoyHolder}.");
            node.Free();
            return;
        }
        _vaultBoy = node;
        _perk = MenuSounds.PlayEditorId(this, clip.Sound);
    }

    private void StopPerkSound()
    {
        if (_perk is { } player && IsInstanceValid(player))
        {
            player.Stop();
            player.QueueFree();
        }
        _perk = null;
    }

    private static PackedScene? LoadClip(string entry)
    {
        try
        {
            return SwfSceneConverter.LoadOrConvert(entry, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(entry));
        }
        catch (Exception e)
        {
            GD.PushWarning($"[SpecialMenu] Vault Boy art {entry} unavailable: {e.Message}");
            return null;
        }
    }

    private void OnControllerFinished(bool confirmed)
    {
        if (_finishQueued)
            return;
        _finishQueued = true;
        Callable.From(() => Finish(confirmed)).CallDeferred();
    }

    private void Finish(bool confirmed)
    {
        if (!IsInsideTree())
            return;
        HideNameEditor();
        ReleaseFocus();
        Finished?.Invoke(confirmed);
        (GetParent() as MenuHost)?.Stack.Remove(this);
    }

    private Rect2 MapRect(
        (double X, double Y, double W, double H) local,
        (double X, double Y, double W, double H) stage)
    {
        if (Shell is null)
            return default;
        if (Shell.TryNodeToView(SpecialMenuArt.List, out var listMap))
            return listMap * new Rect2((float)local.X, (float)local.Y, (float)local.W, (float)local.H);
        return Shell.StageToView * new Rect2((float)stage.X, (float)stage.Y, (float)stage.W, (float)stage.H);
    }

    private Rect2 RowRectInView(int visibleRow) =>
        MapRect(SpecialMenuArt.LocalRowRect(visibleRow), SpecialMenuArt.RowRect(visibleRow));

    private Rect2 DecrementRectInView(int visibleRow) =>
        MapRect(SpecialMenuArt.LocalDecrementRect(visibleRow), SpecialMenuArt.DecrementRect(visibleRow));

    private Rect2 IncrementRectInView(int visibleRow) =>
        MapRect(SpecialMenuArt.LocalIncrementRect(visibleRow), SpecialMenuArt.IncrementRect(visibleRow));

    private bool HitRow(Vector2 point, out int controllerRow, out bool decrement, out bool increment)
    {
        controllerRow = -1;
        decrement = false;
        increment = false;
        if (Shell is null)
            return false;
        var drawn = SpecialMenuArt.DrawnRows(_controller);
        var window = SpecialMenuArt.Window(_controller, _scroll);
        for (var i = 0; i < window.Rows.Count; i++)
        {
            if (!RowRectInView(i).HasPoint(point))
                continue;
            controllerRow = drawn[window.First + i];
            if (_controller.Kind(controllerRow) == ValueRowKind.Stepper)
            {
                decrement = DecrementRectInView(i).HasPoint(point);
                increment = IncrementRectInView(i).HasPoint(point);
            }
            return true;
        }
        return false;
    }

    private void SyncNameEditor()
    {
        if (_controller.NameModel is not { } name || name.Editor is not { } editor)
        {
            HideNameEditor();
            return;
        }
        var edit = EnsureNameEdit();
        _syncing = true;
        if (edit.Text != editor.Value)
        {
            edit.Text = editor.Value;
            edit.CaretColumn = TextPromptModel.Utf16ToRuneIndex(editor.Value, editor.Caret);
        }
        edit.MaxLength = editor.MaxLength;
        _syncing = false;
        PositionNameEdit();
        if (edit.Visible)
            return;
        edit.Visible = true;
        edit.GrabFocus();
        edit.SelectAll();
    }

    private void HideNameEditor()
    {
        if (_nameEdit is not { Visible: true } hidden)
            return;
        hidden.Visible = false;
        hidden.ReleaseFocus();
        QueueFocus();
    }

    private LineEdit EnsureNameEdit()
    {
        if (_nameEdit is not null)
            return _nameEdit;
        var edit = new LineEdit
        {
            Name = "SwfSpecialNameEdit",
            Visible = false,
            ContextMenuEnabled = true,
            SelectAllOnFocus = false,
        };
        if (SwfStageView.FontFor("", true) is { } font)
            edit.AddThemeFontOverride("font", font);
        edit.TextChanged += OnNameTextChanged;
        edit.TextSubmitted += _ => _controller.Handle(MenuInputAction.Accept);
        edit.GuiInput += OnNameGuiInput;
        AddChild(edit);
        _nameEdit = edit;
        return edit;
    }

    private void PositionNameEdit()
    {
        if (_nameEdit is null)
            return;
        if (Shell is null)
        {
            _nameEdit.Position = new Vector2(40f, 80f);
            _nameEdit.Size = new Vector2(320f, 32f);
            return;
        }
        var rect = RowRectInView(0);
        _nameEdit.Position = rect.Position;
        _nameEdit.Size = rect.Size;
    }

    private void OnNameTextChanged(string text)
    {
        if (_syncing || _nameEdit is null || _controller.NameModel?.Editor is not { } editor)
            return;
        editor.ReplaceAll(text, TextPromptModel.RuneIndexToUtf16(text, _nameEdit.CaretColumn));
    }

    private void OnNameGuiInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key || key.Keycode != Key.Escape)
            return;
        _controller.Handle(MenuInputAction.Back);
        _nameEdit?.AcceptEvent();
    }
}
