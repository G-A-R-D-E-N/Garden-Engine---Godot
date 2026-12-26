using Godot;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Hud;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.DevConsole;

public partial class ConsoleMenu : MenuView
{
    public const string MoreBelowText = "More below";

    private const float PanelFraction = 0.4f;
    private const int FontSize = 22;
    private const int LineHeight = FontSize + 4;
    private const int WheelLines = 3;
    private const double DiagRefreshIntervalSeconds = 0.25;

    private static readonly Color Fill = new(0f, 0f, 0f, 0.85f);
    private static readonly Color DiagFill = new(0f, 0f, 0f, 0.78f);
    private static readonly Color InfoColor = new(0.9f, 0.95f, 0.9f, 1f);
    private static readonly Color DiagColor = new(0.7f, 1f, 0.7f, 1f);
    private static readonly Color WarningColor = new(1f, 0.9f, 0.4f, 1f);
    private static readonly Color ErrorColor = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Color EchoColor = new(0.55f, 0.6f, 0.55f, 1f);
    private static readonly MenuHint[] FallbackHints =
    {
        new MenuHint(MenuInputAction.Accept, "Run"),
        new MenuHint(MenuInputAction.Back, "Close"),
    };

    private readonly ConsoleModel _model;
    private readonly List<string> _artLines = new();
    private readonly Panel _panel;
    private readonly Label _target;
    private readonly RichTextLabel _output;
    private readonly Label _more;
    private readonly LineEdit _edit;
    private readonly PanelContainer _diagPanel;
    private readonly Label _diagLabel;
    private bool _syncing;
    private SwfStageView? _art;
    private string _artSignature = "";
    private double _diagElapsed;

    public ConsoleMenu(ConsoleModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        ProcessMode = ProcessModeEnum.Always;
        _model = model;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        Theme = new Theme
        {
            DefaultFont = new SystemFont { FontNames = new[] { "Consolas", "Courier New", "monospace" } },
            DefaultFontSize = FontSize,
        };

        _panel = new Panel { Name = "Panel", MouseFilter = MouseFilterEnum.Stop };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = Fill });
        AddChild(_panel);
        _panel.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        _panel.AnchorBottom = PanelFraction;
        _panel.OffsetBottom = 0f;

        var column = new VBoxContainer { Name = "Column", MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 4);
        _panel.AddChild(column);
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 8);

        _target = new Label { Name = "Target", ClipText = true, MouseFilter = MouseFilterEnum.Ignore };
        _target.AddThemeColorOverride("font_color", EchoColor);
        _output = new RichTextLabel
        {
            Name = "Output",
            BbcodeEnabled = false,
            ScrollActive = true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _more = new Label { Name = "More", Text = MoreBelowText, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        _more.AddThemeColorOverride("font_color", WarningColor);
        _edit = new LineEdit { Name = "Input", MaxLength = ConsoleModel.MaxInput, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddChild(_target);
        column.AddChild(_output);
        column.AddChild(_more);
        column.AddChild(_edit);

        _edit.TextChanged += OnTextChanged;
        _edit.GuiInput += OnEditInput;
        _output.Resized += UpdateViewLines;

        _diagPanel = new PanelContainer
        {
            Name = "DiagnosticsPanel",
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true,
        };
        var diagStyle = new StyleBoxFlat
        {
            BgColor = DiagFill,
            ContentMarginLeft = 10f,
            ContentMarginRight = 10f,
            ContentMarginTop = 8f,
            ContentMarginBottom = 8f,
        };
        _diagPanel.AddThemeStyleboxOverride("panel", diagStyle);
        _diagPanel.AnchorLeft = 0.56f;
        _diagPanel.AnchorRight = 0.99f;
        _diagPanel.AnchorTop = 0.02f;
        _diagPanel.AnchorBottom = 0.46f;
        _diagPanel.OffsetLeft = 0f;
        _diagPanel.OffsetRight = 0f;
        _diagPanel.OffsetTop = 0f;
        _diagPanel.OffsetBottom = 0f;

        _diagLabel = new Label
        {
            Name = "LiveDiagnostics",
            MouseFilter = MouseFilterEnum.Ignore,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _diagLabel.AddThemeFontSizeOverride("font_size", 15);
        _diagLabel.AddThemeColorOverride("font_color", DiagColor);
        _diagLabel.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 1f));
        _diagLabel.AddThemeConstantOverride("shadow_offset_x", 1);
        _diagLabel.AddThemeConstantOverride("shadow_offset_y", 1);
        _diagPanel.AddChild(_diagLabel);
        _diagPanel.Visible = false;
        AddChild(_diagPanel);
    }

    public override string Id => "console_menu";

    public override bool IsModal => true;
    public override bool RouteMouseToGui => true;

    public ConsoleModel Model => _model;

    public override IReadOnlyList<MenuHint> Hints => _art is not null ? Array.Empty<MenuHint>() : FallbackHints;

    public override bool HandleAction(MenuInputAction action) => _model.Handle(action);

    public override void _Ready()
    {
        _art = SwfArtLayer.TryCreate(this, ConsoleArt.Movie, "ConsoleArt", false, ConsoleArt.Required);
        if (_art is null)
        {
            _panel.AnchorRight = 0.55f;
            return;
        }
        _art.StretchFullWidth(ConsoleArt.Root + "Background");
        _edit.GetParent().RemoveChild(_edit);
        AddChild(_edit);
        var empty = new StyleBoxEmpty();
        foreach (var box in new[] { "normal", "focus", "read_only" })
            _edit.AddThemeStyleboxOverride(box, empty);
        foreach (var color in new[] { "font_color", "font_selected_color", "font_uneditable_color" })
            _edit.AddThemeColorOverride(color, Colors.Transparent);
        _edit.AddThemeColorOverride("caret_color", Colors.White);
        _edit.AddThemeColorOverride("selection_color", Colors.Transparent);
        _edit.ContextMenuEnabled = false;
        _edit.AddThemeFontSizeOverride("font_size", SwfTextScale.Px(ConsoleArt.EntryFontSize));
        if (SwfStageView.FontFor(ConsoleArt.FontClass, false) is { } font)
            _edit.AddThemeFontOverride("font", font);
        _panel.Visible = false;
    }

    private void PlaceEdit()
    {
        var rect = _art!.TextRect(ConsoleArt.EntryField);
        _edit.Position = rect.Position;
        var font = _edit.GetThemeFont("font");
        var line = font is null ? rect.Size.Y : (float)font.GetHeight(_edit.GetThemeFontSize("font_size"));
        _edit.Size = new Vector2(rect.Size.X, Math.Min(rect.Size.Y, line));
    }

    private void SyncArt()
    {
        if (_art is null)
            return;
        _artLines.Clear();
        var visible = _model.VisibleLines;
        for (var i = 0; i < visible.Count; i++)
            _artLines.Add(visible[i].Text);
        var targetHeader = _model.Target is { } selected ? selected.Name : string.Empty;
        var bindings = ConsoleArt.Build(targetHeader, _artLines, _model.Input.Value);
        var signature = bindings.Signature();
        if (signature == _artSignature)
            return;
        _artSignature = signature;
        _art.Apply(bindings);
    }

    private int ViewLines()
    {
        if (_art is null)
            return (int)(_output.Size.Y / LineHeight);
        var size = SwfTextScale.Px(ConsoleArt.HistoryFontSize);
        var font = SwfStageView.FontFor(ConsoleArt.FontClass, false);
        return ConsoleArt.ViewLines(font?.GetHeight(size) ?? size * 1.2);
    }

    public override void _EnterTree()
    {
        SetProcess(true);
        SetProcessInput(true);
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        SetProcessInput(false);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _model.Changed -= Sync;
            _model.Finished -= OnFinished;
        }
    }

    public override void OnOpened()
    {
        _model.Open();
        _model.Changed -= Sync;
        _model.Changed += Sync;
        _model.Finished -= OnFinished;
        _model.Finished += OnFinished;
        SetProcess(true);
        UpdateViewLines();
        _diagElapsed = 0;
        RefreshDiagnostics();
        Sync();
    }

    public override void OnClosed()
    {
        SetProcess(false);
        _model.Changed -= Sync;
        _model.Finished -= OnFinished;
        base.OnClosed();
    }

    public override void _Process(double delta)
    {
        _model.Tick(delta);
        if (IsVisibleInTree() && _diagPanel.Visible)
        {
            _diagElapsed += delta;
            if (_diagElapsed >= DiagRefreshIntervalSeconds)
            {
                _diagElapsed = 0;
                RefreshDiagnostics();
            }
        }
        if (_art is not null && IsVisibleInTree())
            PlaceEdit();
        if (IsVisibleInTree() && IsInstanceValid(_edit) && !_edit.HasFocus())
            _edit.GrabFocus();
    }

    private void RefreshDiagnostics()
    {
        if (IsInstanceValid(_diagLabel))
        {
            var inspector = ConsoleTargetInspector.Format(_model.Target);
            _diagLabel.Text = inspector + "\n\n" + HudLiveDiagnostics.Read(this);
        }
    }

    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree() || input is not InputEventMouseButton { Pressed: true } button)
            return;
        if (button.ButtonIndex is MouseButton.Left)
        {
            _model.PickAt(button.GlobalPosition.X, button.GlobalPosition.Y);
            GetViewport()?.SetInputAsHandled();
            return;
        }
        if (button.ButtonIndex is not (MouseButton.WheelUp or MouseButton.WheelDown))
            return;
        _model.Scroll(button.ButtonIndex == MouseButton.WheelUp ? WheelLines : -WheelLines);
        GetViewport()?.SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
        {
            _model.PickAt(click.GlobalPosition.X, click.GlobalPosition.Y);
            AcceptEvent();
        }
    }

    private void OnFinished()
    {
        var host = GetParent() as MenuHost;
        if (host is not null && IsInstanceValid(host) && host.Stack.Contains(this))
            host.Stack.Remove(this);
    }

    private void OnTextChanged(string text)
    {
        if (!_syncing)
            _model.EditText(text, TextPromptModel.RuneIndexToUtf16(text, _edit.CaretColumn));
    }

    private void OnEditInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true } key)
            return;
        if (!IsConsoleKey(key))
            return;
        GetViewport()?.SetInputAsHandled();
        _edit.AcceptEvent();
        switch (key.Keycode)
        {
            case Key.Up:
                _model.Handle(MenuInputAction.Up);
                break;
            case Key.Down:
                _model.Handle(MenuInputAction.Down);
                break;
            case Key.Tab:
                _model.EditText(_edit.Text, TextPromptModel.RuneIndexToUtf16(_edit.Text, _edit.CaretColumn));
                _model.Handle(MenuInputAction.TabNext);
                break;
            case Key.Pageup:
                _model.Handle(MenuInputAction.PageUp);
                break;
            case Key.Pagedown:
                _model.Handle(MenuInputAction.PageDown);
                break;
            case Key.Home when key.CtrlPressed:
                _model.ScrollToStart();
                break;
            case Key.End when key.CtrlPressed:
                _model.ScrollToEnd();
                break;
            case Key.Enter or Key.KpEnter:
                _model.Handle(MenuInputAction.Accept);
                break;
            case Key.Escape:
            case Key.Quoteleft:
                _model.Handle(MenuInputAction.Back);
                break;
        }
    }

    private static bool IsConsoleKey(InputEventKey key) => key.Keycode switch
    {
        Key.Up or Key.Down or Key.Tab or Key.Pageup or Key.Pagedown or Key.Enter or Key.KpEnter or Key.Escape => true,
        Key.Quoteleft => !key.Echo,
        Key.Home or Key.End => key.CtrlPressed,
        _ => false,
    };

    private void UpdateViewLines() => _model.SetViewLines(ViewLines());

    private void Sync()
    {
        if (!IsInstanceValid(this))
            return;
        _target.Text = _model.TargetText;
        _more.Visible = _model.HasMoreBelow;
        _output.Clear();
        foreach (var line in _model.VisibleLines)
        {
            _output.PushColor(ColorOf(line.Severity));
            _output.AddText(line.Text);
            _output.Pop();
            _output.Newline();
        }
        Callable.From(ScrollOutputToEnd).CallDeferred();
        var value = _model.Input.Value;
        if (_edit.Text != value)
        {
            _syncing = true;
            _edit.Text = value;
            _edit.CaretColumn = TextPromptModel.Utf16ToRuneIndex(value, _model.Input.Caret);
            _syncing = false;
        }
        SyncArt();
    }

    private void ScrollOutputToEnd()
    {
        if (IsInstanceValid(this) && IsInstanceValid(_output))
            _output.ScrollToLine(Math.Max(0, _output.GetLineCount() - 1));
    }

    private static Color ColorOf(ConsoleSeverity severity) => severity switch
    {
        ConsoleSeverity.Warning => WarningColor,
        ConsoleSeverity.Error => ErrorColor,
        ConsoleSeverity.Echo => EchoColor,
        _ => InfoColor,
    };
}
