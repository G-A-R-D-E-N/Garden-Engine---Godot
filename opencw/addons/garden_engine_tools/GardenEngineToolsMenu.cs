#if TOOLS
using System;
using Godot;

namespace OpenCommonwealth;

[Tool]
public partial class GardenEngineToolsMenu : Window
{
    private static readonly Color Base = Color.FromHtml("1E1E1E");
    private static readonly Color HeaderBg = Color.FromHtml("151515");
    private static readonly Color FooterBg = Color.FromHtml("1A1A1A");
    private static readonly Color CardBg = Color.FromHtml("222222");
    private static readonly Color CardBgHover = Color.FromHtml("2A2A2A");
    private static readonly Color CardBgPressed = Color.FromHtml("111111");
    private static readonly Color BorderDim = Color.FromHtml("333333");
    private static readonly Color BorderSoft = Color.FromHtml("2B2B2B");
    private static readonly Color Accent = Color.FromHtml("0070E0");
    private static readonly Color CloseHover = Color.FromHtml("C42B1C");
    private static readonly Color TextHeader = Color.FromHtml("C2C2C2");
    private static readonly Color TextTitle = Color.FromHtml("EEEEEE");
    private static readonly Color TextMuted = Color.FromHtml("A0A0A0");
    private static readonly Color IconDim = Color.FromHtml("888888");

    private float _scale = 1.0f;
    private VBoxContainer _cards = null!;
    private ScrollContainer _scroll = null!;
    private bool _dragging;
    private Vector2 _grabOffset;
    private Viewport? _embedder;

    public override void _Ready()
    {
        _scale = EditorInterface.Singleton.GetEditorScale();

        // Window defaults to visible (only Popup subclasses start hidden), so without this the menu
        // counts as already-open and the first click on Garden Engine Tools just "closes" it.
        Visible = false;

        Title = "OpenCommonwealth Tools";
        Borderless = true;
        Unresizable = true;
        Transient = true;
        Exclusive = false;
        WrapControls = true;

        var root = new PanelContainer();
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddThemeStyleboxOverride("panel", Panel(Base, BorderDim, 1));
        AddChild(root);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 0);
        root.AddChild(column);

        column.AddChild(BuildHeader());
        column.AddChild(BuildBody());
        column.AddChild(BuildFooter());

        Rebuild();
        GardenEngineToolRegistry.Changed += Rebuild;
    }

    public override void _ExitTree()
    {
        GardenEngineToolRegistry.Changed -= Rebuild;
    }

    public void Rebuild()
    {
        foreach (var child in _cards.GetChildren())
        {
            _cards.RemoveChild(child);
            child.QueueFree();
        }

        var lastCategory = (string?)null;
        foreach (var tool in GardenEngineToolRegistry.All())
        {
            if (tool.Category != lastCategory && !string.IsNullOrWhiteSpace(tool.Category))
                _cards.AddChild(BuildSectionLabel(tool.Category, first: lastCategory == null));
            lastCategory = tool.Category;

            var captured = tool;
            _cards.AddChild(BuildCard(tool.Title, tool.Description, tool.Icon,
                () => RunTool(captured)));
        }

        // A long tool list would otherwise push the window past the screen, the same way the asset
        // conversion tabs did; the scroll area caps how tall the card list can make it.
        _scroll.CustomMinimumSize = new Vector2(0,
            Mathf.Min(_cards.GetCombinedMinimumSize().Y, 440 * _scale));
    }

    private static void RunTool(IGardenEngineTool tool)
    {
        try
        {
            tool.Run();
        }
        catch (Exception ex)
        {
            GD.PushError($"Garden Engine Tools: {tool.Title} failed: {ex}");
        }
    }

    public void Open()
    {
        Rebuild();
        var minH = (int)Mathf.Clamp(_cards.GetCombinedMinimumSize().Y + (110 * _scale), 280 * _scale, 560 * _scale);
        PopupCentered(new Vector2I((int)(460 * _scale), minH));
        GrabFocus();
    }

    private Control BuildSectionLabel(string text, bool first)
    {
        var label = new Label { Text = text.ToUpperInvariant() };
        label.AddThemeColorOverride("font_color", TextMuted);
        label.AddThemeFontOverride("font", Font("bold"));
        label.AddThemeFontSizeOverride("font_size", (int)(10 * _scale));
        label.AddThemeConstantOverride("line_spacing", 0);

        var pad = new MarginContainer();
        Margins(pad, left: 2, right: 0, top: first ? 0 : 8, bottom: 2);
        pad.AddChild(label);
        return pad;
    }

    private Control BuildHeader()
    {
        var header = new PanelContainer();
        header.AddThemeStyleboxOverride("panel", Panel(HeaderBg, BorderSoft, 0, bottom: 1));
        header.GuiInput += OnHeaderInput;

        var pad = new MarginContainer();
        Margins(pad, left: 10, right: 0, top: 0, bottom: 0);
        header.AddChild(pad);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", (int)(8 * _scale));
        pad.AddChild(row);

        row.AddChild(new TextureRect
        {
            Texture = Icon("tools"),
            CustomMinimumSize = new Vector2(16 * _scale, 16 * _scale),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            SelfModulate = IconDim,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        });

        var label = new Label
        {
            Text = "OpenCommonwealth Tools",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeColorOverride("font_color", TextHeader);
        label.AddThemeFontOverride("font", Font("bold"));
        label.AddThemeFontSizeOverride("font_size", (int)(13 * _scale));
        row.AddChild(label);

        row.AddChild(BuildCloseGlyph());
        return header;
    }

    private Button BuildCloseGlyph()
    {
        var close = new Button
        {
            Text = "✕",
            Flat = true,
            CustomMinimumSize = new Vector2(34 * _scale, 30 * _scale),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        close.AddThemeColorOverride("font_color", TextMuted);
        close.AddThemeColorOverride("font_hover_color", Colors.White);
        close.AddThemeColorOverride("font_pressed_color", Colors.White);
        close.AddThemeFontSizeOverride("font_size", (int)(12 * _scale));
        close.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        close.AddThemeStyleboxOverride("hover", Panel(CloseHover, CloseHover, 0));
        close.AddThemeStyleboxOverride("pressed", Panel(CloseHover.Darkened(0.2f), CloseHover, 0));
        close.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        close.Pressed += Hide;
        return close;
    }

    private Control BuildBody()
    {
        var body = new MarginContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        Margins(body, left: 12, right: 12, top: 12, bottom: 12);

        _scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        body.AddChild(_scroll);

        _cards = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        _cards.AddThemeConstantOverride("separation", (int)(8 * _scale));
        _scroll.AddChild(_cards);
        return body;
    }

    private Control BuildFooter()
    {
        var footer = new PanelContainer();
        footer.AddThemeStyleboxOverride("panel", Panel(FooterBg, BorderSoft, 0, top: 1));

        var pad = new MarginContainer();
        Margins(pad, left: 10, right: 10, top: 8, bottom: 8);
        footer.AddChild(pad);

        var row = new HBoxContainer();
        pad.AddChild(row);
        row.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        var close = new Button
        {
            Text = "Close",
            CustomMinimumSize = new Vector2(84 * _scale, 26 * _scale),
        };
        close.AddThemeColorOverride("font_color", TextTitle);
        close.AddThemeColorOverride("font_hover_color", Colors.White);
        close.AddThemeFontSizeOverride("font_size", (int)(12 * _scale));
        close.AddThemeStyleboxOverride("normal", Panel(BorderDim, BorderDim, 0, radius: 4));
        close.AddThemeStyleboxOverride("hover", Panel(Color.FromHtml("444444"), Color.FromHtml("444444"), 0, radius: 4));
        close.AddThemeStyleboxOverride("pressed", Panel(CardBgPressed, BorderDim, 1, radius: 4));
        close.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        close.Pressed += Hide;
        row.AddChild(close);
        return footer;
    }

    private Control BuildCard(string title, string description, string iconName, Action action)
    {
        var card = new Button { Flat = false, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        card.AddThemeStyleboxOverride("normal", Panel(CardBg, BorderDim, 1, radius: 3));
        card.AddThemeStyleboxOverride("hover", CardHoverStyle());
        card.AddThemeStyleboxOverride("pressed", Panel(CardBgPressed, Accent, 1, radius: 3, accentLeft: true));
        card.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        card.Pressed += () => { Hide(); action(); };

        var pad = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        pad.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        Margins(pad, left: 12, right: 12, top: 12, bottom: 12);
        card.AddChild(pad);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", (int)(12 * _scale));
        pad.AddChild(row);

        var icon = new TextureRect
        {
            Texture = Icon(iconName),
            CustomMinimumSize = new Vector2(20 * _scale, 20 * _scale),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            SelfModulate = IconDim,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        row.AddChild(icon);

        var text = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        text.AddThemeConstantOverride("separation", (int)(2 * _scale));
        row.AddChild(text);

        var titleLabel = new Label { Text = title, MouseFilter = Control.MouseFilterEnum.Ignore };
        titleLabel.AddThemeColorOverride("font_color", TextTitle);
        titleLabel.AddThemeFontOverride("font", Font("bold"));
        titleLabel.AddThemeFontSizeOverride("font_size", (int)(13 * _scale));
        text.AddChild(titleLabel);

        var descriptionLabel = new Label
        {
            Text = description,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        descriptionLabel.AddThemeColorOverride("font_color", TextMuted);
        descriptionLabel.AddThemeFontSizeOverride("font_size", (int)(11 * _scale));
        text.AddChild(descriptionLabel);

        card.MouseEntered += () => icon.SelfModulate = Colors.White;
        card.MouseExited += () => icon.SelfModulate = IconDim;

        // A Button positions children by anchor and never grows to fit them, so the height has to be
        // taken from the row's measured minimum or the text overflows into the card below.
        card.CustomMinimumSize = new Vector2(0, row.GetCombinedMinimumSize().Y + (18 * _scale));
        return card;
    }

    private StyleBoxFlat CardHoverStyle()
    {
        var style = Panel(CardBgHover, Color.FromHtml("383838"), 1, radius: 3, accentLeft: true);
        return style;
    }

    private StyleBoxFlat Panel(Color bg, Color border, int width, int top = -1, int bottom = -1,
        int radius = 0, bool accentLeft = false)
    {
        var style = new StyleBoxFlat { BgColor = bg, BorderColor = border };
        style.SetBorderWidthAll(width);
        if (top >= 0) style.BorderWidthTop = top;
        if (bottom >= 0) style.BorderWidthBottom = bottom;
        if (radius > 0) style.SetCornerRadiusAll((int)(radius * _scale));
        if (accentLeft)
        {
            style.BorderWidthLeft = (int)(3 * _scale);
            style.BorderColor = Accent;
        }
        return style;
    }

    // Dragging tracks where inside the header the window was grabbed and keeps that point under the
    // cursor. Accumulating motion.Relative instead feeds the window's own movement back into the next
    // event's delta, which makes it skitter away from the pointer.
    private void OnHeaderInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left)
        {
            _dragging = button.Pressed;
            if (button.Pressed)
            {
                _grabOffset = GetMousePosition();
                _embedder = IsEmbedded() ? GetParent()?.GetViewport() : null;
            }
            return;
        }

        if (!_dragging || @event is not InputEventMouseMotion) return;

        var target = _embedder != null
            ? (Vector2I)(_embedder.GetMousePosition() - _grabOffset)
            : DisplayServer.MouseGetPosition() - (Vector2I)_grabOffset;

        if (target != Position) Position = target;
    }

    private static void Margins(MarginContainer container, int left, int right, int top, int bottom)
    {
        var scale = EditorInterface.Singleton.GetEditorScale();
        container.AddThemeConstantOverride("margin_left", (int)(left * scale));
        container.AddThemeConstantOverride("margin_right", (int)(right * scale));
        container.AddThemeConstantOverride("margin_top", (int)(top * scale));
        container.AddThemeConstantOverride("margin_bottom", (int)(bottom * scale));
    }

    // Line-art icons ship as white strokes so SelfModulate tints them cleanly; Godot's own editor
    // icons are multi-coloured and go muddy rather than grey when tinted.
    private static Texture2D Icon(string name)
    {
        var path = $"res://addons/garden_engine_tools/icons/{name}.svg";
        if (ResourceLoader.Exists(path) && ResourceLoader.Load<Texture2D>(path) is { } texture)
            return texture;
        return EditorInterface.Singleton.GetBaseControl().GetThemeIcon("Tools", "EditorIcons");
    }

    private static Font Font(string name) =>
        EditorInterface.Singleton.GetBaseControl().GetThemeFont(name, "EditorFonts");
}
#endif
