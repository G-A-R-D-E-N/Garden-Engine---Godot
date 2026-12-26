#if TOOLS
using System;
using Godot;

namespace OpenCommonwealth.Studio;

public enum StudioCategory
{
    World3D,
    RecordsData,
    ScriptsUi,
    AssetsAudio,
    Diagnostics,
}

public static class StudioTheme
{
    // Neutral charcoal palette
    public static readonly Color Base = Color.FromHtml("151515");
    public static readonly Color Surface = Color.FromHtml("1C1C1C");
    public static readonly Color SurfaceElevated = Color.FromHtml("202020");
    public static readonly Color Card = Color.FromHtml("242424");
    public static readonly Color CardHover = Color.FromHtml("2E2E2E");
    public static readonly Color CardPressed = Color.FromHtml("121212");
    public static readonly Color Border = Color.FromHtml("333333");
    public static readonly Color BorderSoft = Color.FromHtml("282828");
    public static readonly Color BorderStrong = Color.FromHtml("454545");

    // Primary interactive accent
    public static readonly Color Accent = Color.FromHtml("0070E0");
    public static readonly Color AccentHover = Color.FromHtml("1A85F0");
    public static readonly Color AccentPressed = Color.FromHtml("005AB5");

    // 5 semantic category accents
    public static readonly Color CatWorld = Color.FromHtml("3B9EFF");
    public static readonly Color CatRecords = Color.FromHtml("E59F3C");
    public static readonly Color CatScripts = Color.FromHtml("9B7BFF");
    public static readonly Color CatAssets = Color.FromHtml("2ECC8F");
    public static readonly Color CatDiagnostics = Color.FromHtml("F26B5B");

    // Status & conflict colors
    public static readonly Color StatusOk = Color.FromHtml("3ECF8E");
    public static readonly Color StatusWarning = Color.FromHtml("E5A93C");
    public static readonly Color StatusError = Color.FromHtml("F25F5C");
    public static readonly Color StatusInfo = Color.FromHtml("3B9EFF");

    public static readonly Color ConflictIdentical = Color.FromHtml("2B4A3A");
    public static readonly Color ConflictOverride = Color.FromHtml("4A3D21");
    public static readonly Color ConflictActive = Color.FromHtml("542929");

    // Typography colors
    public static readonly Color TextTitle = Color.FromHtml("F0F0F0");
    public static readonly Color TextBody = Color.FromHtml("D6D6D6");
    public static readonly Color TextMeta = Color.FromHtml("A3A3A3");
    public static readonly Color TextMuted = Color.FromHtml("7D7D7D");
    public static readonly Color TextCode = Color.FromHtml("48B8E8");
    public static readonly Color TextDisabled = Color.FromHtml("565656");

    private const string IconBasePath = "res://addons/garden_studio/icons/";

    public static float Scale => EditorInterface.Singleton.GetEditorScale();

    public static int Px(float value) => Mathf.RoundToInt(value * Scale);

    public static Font BoldFont() =>
        EditorInterface.Singleton.GetBaseControl().GetThemeFont("bold", "EditorFonts");

    public static Font MonoFont() =>
        EditorInterface.Singleton.GetBaseControl().GetThemeFont("source", "EditorFonts");

    public static Texture2D? EditorIcon(string name)
    {
        var baseControl = EditorInterface.Singleton.GetBaseControl();
        return baseControl.HasThemeIcon(name, "EditorIcons")
            ? baseControl.GetThemeIcon(name, "EditorIcons")
            : null;
    }

    public static Texture2D? Icon(string name, string? fallbackEditorIcon = null)
    {
        string path = $"{IconBasePath}{name}.svg";
        if (ResourceLoader.Exists(path))
        {
            var tex = ResourceLoader.Load<Texture2D>(path);
            if (tex != null) return tex;
        }
        return fallbackEditorIcon != null ? EditorIcon(fallbackEditorIcon) : null;
    }

    public static Color CategoryAccent(StudioCategory category)
    {
        if (category == StudioCategory.World3D) return CatWorld;
        if (category == StudioCategory.RecordsData) return CatRecords;
        if (category == StudioCategory.ScriptsUi) return CatScripts;
        if (category == StudioCategory.AssetsAudio) return CatAssets;
        if (category == StudioCategory.Diagnostics) return CatDiagnostics;
        return Accent;
    }

    public static string CategoryLabel(StudioCategory category)
    {
        if (category == StudioCategory.World3D) return "World & 3D";
        if (category == StudioCategory.RecordsData) return "Records & Data";
        if (category == StudioCategory.ScriptsUi) return "Scripts & UI";
        if (category == StudioCategory.AssetsAudio) return "Assets & Audio";
        if (category == StudioCategory.Diagnostics) return "Diagnostics";
        return "Studio";
    }

    public static StyleBoxFlat Fill(Color bg, Color border, int borderWidth = 1, int radius = 4)
    {
        var style = new StyleBoxFlat { BgColor = bg, BorderColor = border };
        style.SetBorderWidthAll(Px(borderWidth));
        style.SetCornerRadiusAll(Px(radius));
        return style;
    }

    public static StyleBoxFlat Padded(Color bg, Color border, int borderWidth, int radius, int padX, int padY)
    {
        var style = Fill(bg, border, borderWidth, radius);
        style.ContentMarginLeft = Px(padX);
        style.ContentMarginRight = Px(padX);
        style.ContentMarginTop = Px(padY);
        style.ContentMarginBottom = Px(padY);
        return style;
    }

    public static StyleBoxFlat Padded(Color bg, Color border, int borderWidth, int radius, int padding) =>
        Padded(bg, border, borderWidth, radius, padding, Mathf.Max(2, Mathf.RoundToInt(padding * 0.6f)));

    public static StyleBoxFlat TopBarStyle()
    {
        var style = new StyleBoxFlat
        {
            BgColor = Base,
            BorderColor = Border,
            BorderWidthBottom = Px(1),
            ContentMarginLeft = Px(8),
            ContentMarginRight = Px(8),
            ContentMarginTop = Px(4),
            ContentMarginBottom = Px(4),
        };
        return style;
    }

    public static StyleBoxFlat StatusBarStyle()
    {
        var style = new StyleBoxFlat
        {
            BgColor = Base,
            BorderColor = Border,
            BorderWidthTop = Px(1),
            ContentMarginLeft = Px(10),
            ContentMarginRight = Px(10),
            ContentMarginTop = Px(2),
            ContentMarginBottom = Px(2),
        };
        return style;
    }

    public static StyleBoxFlat TabStyle(bool active, Color accentColor)
    {
        var style = new StyleBoxFlat
        {
            BgColor = active ? Card : Colors.Transparent,
            BorderColor = active ? accentColor : Colors.Transparent,
            BorderWidthBottom = active ? Px(2) : 0,
            ContentMarginLeft = Px(10),
            ContentMarginRight = Px(10),
            ContentMarginTop = Px(4),
            ContentMarginBottom = Px(4),
        };
        style.SetCornerRadiusAll(Px(3));
        return style;
    }

    public static PanelContainer CardPanel(int padding = 10)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", Padded(Card, Border, 1, 4, padding));
        return panel;
    }

    public static Label SectionTitle(string text, StudioCategory? category = null)
    {
        var label = new Label { Text = text.ToUpperInvariant() };
        label.AddThemeColorOverride("font_color", category.HasValue ? CategoryAccent(category.Value) : TextMuted);
        label.AddThemeFontOverride("font", BoldFont());
        label.AddThemeFontSizeOverride("font_size", Px(10));
        return label;
    }

    public static Label FieldLabel(string text, int minWidth = 120)
    {
        var label = new Label { Text = text, CustomMinimumSize = new Vector2(Px(minWidth), 0) };
        label.AddThemeColorOverride("font_color", TextMeta);
        label.AddThemeFontSizeOverride("font_size", Px(12));
        return label;
    }

    public static Label StatusPill(string text = "", Color? accent = null)
    {
        Color tint = accent ?? TextMeta;
        Color bg = accent.HasValue ? accent.Value.Darkened(0.72f) : Surface;
        Color border = accent.HasValue ? accent.Value.Darkened(0.35f) : BorderSoft;
        var pill = new Label
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        pill.AddThemeColorOverride("font_color", tint);
        pill.AddThemeFontSizeOverride("font_size", Px(11));
        pill.AddThemeStyleboxOverride("normal", Padded(bg, border, 1, 10, 8, 2));
        return pill;
    }

    public static Label BadgeTag(string text, Color accent)
    {
        var badge = new Label
        {
            Text = text.ToUpperInvariant(),
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        badge.AddThemeColorOverride("font_color", accent.Lightened(0.25f));
        badge.AddThemeFontOverride("font", BoldFont());
        badge.AddThemeFontSizeOverride("font_size", Px(9));
        badge.AddThemeStyleboxOverride("normal", Padded(accent.Darkened(0.75f), accent.Darkened(0.4f), 1, 3, 5, 1));
        return badge;
    }

    public static Button PrimaryButton(string text, Color? accent = null, int minWidth = 120)
    {
        Color color = accent ?? Accent;
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(Px(minWidth), Px(26)) };
        button.AddThemeColorOverride("font_color", Colors.White);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_disabled_color", TextDisabled);
        button.AddThemeFontOverride("font", BoldFont());
        button.AddThemeFontSizeOverride("font_size", Px(11));
        button.AddThemeStyleboxOverride("normal", Padded(color, color, 1, 4, 10, 3));
        button.AddThemeStyleboxOverride("hover", Padded(color.Lightened(0.12f), color.Lightened(0.12f), 1, 4, 10, 3));
        button.AddThemeStyleboxOverride("pressed", Padded(color.Darkened(0.18f), color.Darkened(0.18f), 1, 4, 10, 3));
        button.AddThemeStyleboxOverride("disabled", Padded(Card, Border, 1, 4, 10, 3));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        return button;
    }

    public static Button SecondaryButton(string text, int minWidth = 0)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(Px(minWidth), Px(26)) };
        button.AddThemeColorOverride("font_color", TextTitle);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_disabled_color", TextDisabled);
        button.AddThemeFontSizeOverride("font_size", Px(11));
        button.AddThemeStyleboxOverride("normal", Padded(Card, Border, 1, 4, 9, 3));
        button.AddThemeStyleboxOverride("hover", Padded(CardHover, BorderStrong, 1, 4, 9, 3));
        button.AddThemeStyleboxOverride("pressed", Padded(CardPressed, Accent, 1, 4, 9, 3));
        button.AddThemeStyleboxOverride("disabled", Padded(Surface, BorderSoft, 1, 4, 9, 3));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        return button;
    }

    public static Button ToolbarIconButton(string tooltip, Texture2D? icon, string? text = null, bool toggleMode = false)
    {
        var button = new Button
        {
            Text = text ?? string.Empty,
            Icon = icon,
            TooltipText = tooltip,
            ToggleMode = toggleMode,
            CustomMinimumSize = new Vector2(Px(text == null ? 26 : 0), Px(26)),
        };
        button.AddThemeColorOverride("font_color", TextBody);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("font_disabled_color", TextDisabled);
        button.AddThemeColorOverride("icon_normal_color", TextMeta);
        button.AddThemeColorOverride("icon_hover_color", Colors.White);
        button.AddThemeColorOverride("icon_pressed_color", AccentHover);
        button.AddThemeFontSizeOverride("font_size", Px(11));
        button.AddThemeStyleboxOverride("normal", Padded(Colors.Transparent, Colors.Transparent, 0, 4, 6, 3));
        button.AddThemeStyleboxOverride("hover", Padded(Card, BorderSoft, 1, 4, 6, 3));
        button.AddThemeStyleboxOverride("pressed", Padded(Accent.Darkened(0.55f), Accent, 1, 4, 6, 3));
        button.AddThemeStyleboxOverride("disabled", Padded(Colors.Transparent, Colors.Transparent, 0, 4, 6, 3));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        return button;
    }

    public static void ApplyWorkspaceTabStyle(Button button, bool active, StudioCategory category)
    {
        Color accent = CategoryAccent(category);
        button.AddThemeColorOverride("font_color", active ? TextTitle : TextMeta);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeColorOverride("font_pressed_color", Colors.White);
        button.AddThemeColorOverride("icon_normal_color", active ? accent : TextMuted);
        button.AddThemeColorOverride("icon_hover_color", accent.Lightened(0.2f));
        button.AddThemeColorOverride("icon_pressed_color", accent);
        button.AddThemeStyleboxOverride("normal", TabStyle(active, accent));
        var hoverStyle = TabStyle(active, accent);
        hoverStyle.BgColor = CardHover;
        button.AddThemeStyleboxOverride("hover", hoverStyle);
        button.AddThemeStyleboxOverride("pressed", TabStyle(true, accent));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
    }

    public static void ApplyPillButtonStyle(Button button, Color? accent = null)
    {
        Color tint = accent ?? TextBody;
        Color bg = accent.HasValue ? accent.Value.Darkened(0.74f) : Surface;
        Color border = accent.HasValue ? accent.Value.Darkened(0.35f) : Border;
        button.AddThemeColorOverride("font_color", tint);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AddThemeFontSizeOverride("font_size", Px(11));
        button.AddThemeStyleboxOverride("normal", Padded(bg, border, 1, 10, 9, 2));
        button.AddThemeStyleboxOverride("hover", Padded(bg.Lightened(0.1f), border.Lightened(0.2f), 1, 10, 9, 2));
        button.AddThemeStyleboxOverride("pressed", Padded(CardPressed, tint, 1, 10, 9, 2));
        button.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
    }

    public static LineEdit Field(string placeholder = "", string? rightEditorIcon = null)
    {
        var field = new LineEdit
        {
            PlaceholderText = placeholder,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, Px(26)),
        };
        if (rightEditorIcon != null) field.RightIcon = EditorIcon(rightEditorIcon);
        field.AddThemeColorOverride("font_color", TextTitle);
        field.AddThemeColorOverride("font_placeholder_color", TextDisabled);
        field.AddThemeFontSizeOverride("font_size", Px(11));
        field.AddThemeStyleboxOverride("normal", Padded(Surface, Border, 1, 4, 8, 3));
        field.AddThemeStyleboxOverride("focus", Padded(Surface, Accent, 1, 4, 8, 3));
        return field;
    }

    public static void StyleGrid(Tree tree)
    {
        tree.AddThemeStyleboxOverride("panel", Fill(Surface, Border, 1, 4));
        tree.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        tree.AddThemeStyleboxOverride("selected", Fill(Accent.Darkened(0.38f), Accent, 1, 0));
        tree.AddThemeStyleboxOverride("selected_focus", Fill(Accent.Darkened(0.22f), Accent, 1, 0));
        tree.AddThemeStyleboxOverride("hovered", Fill(CardHover, CardHover, 0, 0));
        tree.AddThemeStyleboxOverride("title_button_normal", Padded(Card, BorderSoft, 1, 0, 6, 3));
        tree.AddThemeStyleboxOverride("title_button_hover", Padded(CardHover, BorderSoft, 1, 0, 6, 3));
        tree.AddThemeStyleboxOverride("title_button_pressed", Padded(CardPressed, BorderSoft, 1, 0, 6, 3));
        tree.AddThemeColorOverride("title_button_color", TextMuted);
        tree.AddThemeColorOverride("font_color", TextBody);
        tree.AddThemeColorOverride("font_selected_color", Colors.White);
        tree.AddThemeFontSizeOverride("font_size", Px(11));
        tree.AddThemeConstantOverride("v_separation", Px(5));
        tree.AddThemeConstantOverride("inner_item_margin_left", Px(6));
        tree.AddThemeConstantOverride("inner_item_margin_right", Px(6));
    }

    public static HSeparator Divider()
    {
        var separator = new HSeparator();
        var style = new StyleBoxFlat { BgColor = BorderSoft, ContentMarginTop = Px(1) };
        separator.AddThemeStyleboxOverride("separator", style);
        return separator;
    }

    public static VSeparator VDivider()
    {
        var separator = new VSeparator { CustomMinimumSize = new Vector2(Px(1), Px(18)) };
        var style = new StyleBoxFlat { BgColor = Border, ContentMarginLeft = Px(1) };
        separator.AddThemeStyleboxOverride("separator", style);
        return separator;
    }

    public static PanelContainer HelperBanner(string title, string hint, Color accent)
    {
        var panel = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        var style = new StyleBoxFlat
        {
            BgColor = SurfaceElevated,
            BorderColor = accent,
            BorderWidthLeft = Px(3),
            BorderWidthTop = Px(1),
            BorderWidthRight = Px(1),
            BorderWidthBottom = Px(1),
            ContentMarginLeft = Px(10),
            ContentMarginRight = Px(10),
            ContentMarginTop = Px(7),
            ContentMarginBottom = Px(7),
        };
        style.SetCornerRadiusAll(Px(4));
        style.BorderColor = accent;
        panel.AddThemeStyleboxOverride("panel", style);

        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", Px(2));
        panel.AddChild(col);

        var titleLabel = new Label
        {
            Text = title,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        titleLabel.AddThemeFontOverride("font", BoldFont());
        titleLabel.AddThemeFontSizeOverride("font_size", Px(12));
        titleLabel.AddThemeColorOverride("font_color", TextTitle);
        col.AddChild(titleLabel);

        var hintLabel = new Label
        {
            Text = hint,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        hintLabel.AddThemeFontSizeOverride("font_size", Px(11));
        hintLabel.AddThemeColorOverride("font_color", TextMeta);
        col.AddChild(hintLabel);

        return panel;
    }

    public static Button ActionCard(string title, string subtitle, string iconName, Color accent, Action onClick)
    {
        var btn = new Button
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(Px(190), Px(72)),
            TooltipText = subtitle,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        };

        var normal = new StyleBoxFlat
        {
            BgColor = Card,
            BorderColor = accent.Darkened(0.35f),
            BorderWidthLeft = Px(3),
            BorderWidthTop = Px(1),
            BorderWidthRight = Px(1),
            BorderWidthBottom = Px(1),
            ContentMarginLeft = Px(12),
            ContentMarginRight = Px(12),
            ContentMarginTop = Px(10),
            ContentMarginBottom = Px(10),
        };
        normal.SetCornerRadiusAll(Px(5));

        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = CardHover;
        hover.BorderColor = accent;

        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = CardPressed;
        pressed.BorderColor = accent.Lightened(0.15f);

        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", pressed);
        btn.AddThemeStyleboxOverride("focus", hover);

        var row = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        row.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = Px(12);
        row.OffsetRight = -Px(10);
        row.OffsetTop = Px(8);
        row.OffsetBottom = -Px(8);
        row.AddThemeConstantOverride("separation", Px(10));
        btn.AddChild(row);

        var iconTex = Icon(iconName, "PackedScene");
        if (iconTex != null)
        {
            var iconRect = new TextureRect
            {
                Texture = iconTex,
                CustomMinimumSize = new Vector2(Px(22), Px(22)),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                Modulate = accent.Lightened(0.15f),
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            row.AddChild(iconRect);
        }

        var textCol = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        textCol.AddThemeConstantOverride("separation", Px(2));
        row.AddChild(textCol);

        var titleLabel = new Label
        {
            Text = title,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        titleLabel.AddThemeFontOverride("font", BoldFont());
        titleLabel.AddThemeFontSizeOverride("font_size", Px(12));
        titleLabel.AddThemeColorOverride("font_color", TextTitle);
        textCol.AddChild(titleLabel);

        var subLabel = new Label
        {
            Text = subtitle,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        subLabel.AddThemeFontSizeOverride("font_size", Px(10));
        subLabel.AddThemeColorOverride("font_color", TextMeta);
        textCol.AddChild(subLabel);

        btn.Pressed += () => onClick?.Invoke();
        return btn;
    }
}
#endif
