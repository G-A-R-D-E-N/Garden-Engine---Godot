#if TOOLS
using Godot;

namespace OpenCommonwealth.AssetBrowser;

public static class AssetBrowserTheme
{
	public static readonly Color Bg = new Color("#141417");
	public static readonly Color SurfaceLow = new Color("#1A1A1E");
	public static readonly Color Card = new Color("#1E1E24");
	public static readonly Color CardHover = new Color("#232329");
	public static readonly Color Border = new Color("#2A2A32");
	public static readonly Color Accent = new Color("#3FC7FF");
	public static readonly Color Text = new Color("#E8E8EC");
	public static readonly Color TextMuted = new Color("#9A9AA3");
	public static readonly Color TextFaint = new Color("#65656D");

	// UE5 content-browser tokens.
	public static readonly Color ThumbBg = new Color("#121215");
	public static readonly Color NameBar = new Color("#1A1A20");
	public static readonly Color NameBarSelected = new Color("#0070F3");
	public static readonly Color TypeText = new Color("#80808A");
	public static readonly Color PillBg = new Color("#25252D");
	public static readonly Color PillHover = new Color("#2E2E38");
	public static readonly Color PillActive = new Color("#0070F3");
	public static readonly Color BadgeBg = new Color("#1D3A63");
	public static readonly Color BadgeText = new Color("#9CC4FF");
	public static readonly Color SelectAccent = new Color("#0070F3");

	public static float Scale => EditorInterface.Singleton.GetEditorScale();

	public static int S(int px) => Mathf.RoundToInt(px * Scale);

	public static float Sf(float px) => px * Scale;

	public static int LabelFontSize => S(11);
	public static int TypeFontSize => S(10);
	public static int BreadcrumbFontSize => S(12);
	public static int RowHeight => S(20);
	public static int ToolbarButtonSize => S(24);
	public static int SmallIconButton => S(16);
	public static int SidebarWidth => S(180);
	public static int SplitOffset => S(190);
	public static int NameBarHeight => S(24);
	public static int TypeFooterHeight => S(16);
	public static int BottomAccentHeight => S(2);
	public static int TileChromeHeight => NameBarHeight + TypeFooterHeight + BottomAccentHeight;
	public static int FolderTreeMinHeight => S(150);
	public static int PanelMinHeight => S(220);

	public static StyleBoxFlat Flat(Color bg, int border = 0, Color? borderColor = null, int radius = 0)
	{
		var sb = new StyleBoxFlat { BgColor = bg };
		sb.SetCornerRadiusAll(S(radius));
		sb.SetBorderWidthAll(border > 0 ? S(border) : 0);
		if (borderColor.HasValue)
		{
			sb.BorderColor = borderColor.Value;
		}
		sb.SetContentMarginAll(0);
		return sb;
	}

	public static StyleBoxFlat CardNormal()
	{
		var sb = Flat(Card, 1, Border, 4);
		return sb;
	}

	public static StyleBoxFlat CardSelected()
	{
		var sb = Flat(Card, 1, SelectAccent, 4);
		return sb;
	}

	public static StyleBoxFlat ThumbArea()
	{
		return Flat(ThumbBg, 1, Border, 0);
	}

	// Bottom status-bar colour keyed to the asset family (UE5-style).
	public static readonly Color AccentScene = new Color("#E0A020");   // gold
	public static readonly Color AccentMesh = new Color("#3FC7FF");    // cyan
	public static readonly Color AccentTexture = new Color("#4CC38A"); // green
	public static readonly Color AccentMaterial = new Color("#B57BE0"); // purple
	public static readonly Color AccentOther = new Color("#3A3A42");   // neutral

	public static Color AccentForType(string type)
	{
		if (string.IsNullOrEmpty(type))
		{
			return AccentOther;
		}
		if (type.Contains("Scene"))
		{
			return AccentScene;
		}
		if (type.Contains("Mesh"))
		{
			return AccentMesh;
		}
		if (type.Contains("Texture") || type.Contains("Image"))
		{
			return AccentTexture;
		}
		if (type.Contains("Material") || type.Contains("Shader"))
		{
			return AccentMaterial;
		}
		return AccentOther;
	}

	public static StyleBoxFlat NameBarBox(bool selected)
	{
		var sb = Flat(selected ? NameBarSelected : NameBar, 0, null, 0);
		sb.ContentMarginLeft = S(4);
		sb.ContentMarginRight = S(4);
		sb.ContentMarginTop = S(3);
		sb.ContentMarginBottom = S(3);
		return sb;
	}

	public static StyleBoxFlat Pill(bool active, bool hover = false)
	{
		Color bg = active ? PillActive : (hover ? PillHover : PillBg);
		var sb = Flat(bg, 0, null, 9);
		sb.ContentMarginLeft = 10;
		sb.ContentMarginRight = 10;
		sb.ContentMarginTop = 2;
		sb.ContentMarginBottom = 2;
		return sb;
	}

	public static StyleBoxFlat Badge()
	{
		var sb = Flat(BadgeBg, 0, null, 8);
		sb.ContentMarginLeft = 6;
		sb.ContentMarginRight = 6;
		sb.ContentMarginTop = 0;
		sb.ContentMarginBottom = 0;
		return sb;
	}

	public static void StylePrimaryButton(Button button)
	{
		button.Flat = true;
		var normal = Flat(SurfaceLow, 1, Border, 3);
		normal.SetContentMarginAll(4);
		normal.ContentMarginLeft = 8;
		normal.ContentMarginRight = 8;
		var hover = Flat(CardHover, 1, Border, 3);
		hover.SetContentMarginAll(4);
		hover.ContentMarginLeft = 8;
		hover.ContentMarginRight = 8;
		var pressed = Flat(Border, 1, Border, 3);
		pressed.SetContentMarginAll(4);
		pressed.ContentMarginLeft = 8;
		pressed.ContentMarginRight = 8;
		button.AddThemeStyleboxOverride("normal", normal);
		button.AddThemeStyleboxOverride("hover", hover);
		button.AddThemeStyleboxOverride("pressed", pressed);
		button.AddThemeFontSizeOverride("font_size", LabelFontSize);
		button.AddThemeColorOverride("font_color", Text);
		button.AddThemeColorOverride("font_hover_color", Text);
		button.AddThemeColorOverride("icon_normal_color", TextMuted);
		button.AddThemeColorOverride("icon_hover_color", Text);
	}

	public static void StylePillButton(Button button)
	{
		button.Flat = true;
		button.ToggleMode = true;
		button.AddThemeFontSizeOverride("font_size", TypeFontSize);
		button.AddThemeColorOverride("font_color", TextMuted);
		button.AddThemeColorOverride("font_hover_color", Text);
		button.AddThemeColorOverride("font_pressed_color", Colors.White);
		button.AddThemeColorOverride("font_hover_pressed_color", Colors.White);
		button.AddThemeStyleboxOverride("normal", Pill(false));
		button.AddThemeStyleboxOverride("hover", Pill(false, true));
		button.AddThemeStyleboxOverride("pressed", Pill(true));
		button.AddThemeStyleboxOverride("hover_pressed", Pill(true));
	}

	public static StyleBoxEmpty Empty()
	{
		return new StyleBoxEmpty();
	}

	public static StyleBoxFlat HoverFill(Color color)
	{
		var sb = Flat(color, 0, null, 3);
		return sb;
	}

	public static void StyleIconButton(Button button)
	{
		button.CustomMinimumSize = new Vector2(ToolbarButtonSize, ToolbarButtonSize);
		button.Flat = true;
		button.AddThemeStyleboxOverride("normal", Empty());
		button.AddThemeStyleboxOverride("hover", HoverFill(CardHover));
		button.AddThemeStyleboxOverride("pressed", HoverFill(Border));
		button.AddThemeColorOverride("icon_normal_color", TextMuted);
		button.AddThemeColorOverride("icon_hover_color", Text);
		button.AddThemeColorOverride("icon_pressed_color", Accent);
	}

	public static void StyleBreadcrumbPill(Button button, bool isLast)
	{
		button.Flat = true;
		button.AddThemeFontSizeOverride("font_size", BreadcrumbFontSize);
		button.AddThemeStyleboxOverride("normal", Empty());
		button.AddThemeStyleboxOverride("hover", HoverFill(CardHover));
		button.AddThemeStyleboxOverride("pressed", HoverFill(Border));
		button.AddThemeColorOverride("font_color", isLast ? Text : TextMuted);
		button.AddThemeColorOverride("font_hover_color", Accent);
	}

	public static void StyleSectionHeader(Button header)
	{
		header.Flat = true;
		header.Alignment = HorizontalAlignment.Left;
		header.AddThemeFontSizeOverride("font_size", LabelFontSize);
		header.AddThemeColorOverride("font_color", TextMuted);
		header.AddThemeColorOverride("font_hover_color", Text);

		var underline = Flat(new Color(0, 0, 0, 0));
		underline.SetBorderWidth(Side.Bottom, S(1));
		underline.BorderColor = Border;
		underline.ContentMarginLeft = S(2);
		underline.ContentMarginRight = S(2);
		underline.ContentMarginTop = S(4);
		underline.ContentMarginBottom = S(4);
		header.AddThemeStyleboxOverride("normal", underline);
		header.AddThemeStyleboxOverride("hover", underline);
		header.AddThemeStyleboxOverride("pressed", underline);
	}

	// Modern dark popup menu (rounded panel, hover fill, muted separators).
	public static void StylePopupMenu(PopupMenu menu)
	{
		var panel = Flat(new Color("#1A1A1E"), 1, Border, 4);
		panel.SetContentMarginAll(4);
		menu.AddThemeStyleboxOverride("panel", panel);
		menu.AddThemeStyleboxOverride("hover", Flat(CardHover, 0, null, 3));
		menu.AddThemeColorOverride("font_color", Text);
		menu.AddThemeColorOverride("font_hover_color", Colors.White);
		menu.AddThemeColorOverride("font_accelerator_color", TextFaint);
		menu.AddThemeColorOverride("font_separator_color", TextFaint);
		menu.AddThemeFontSizeOverride("font_size", LabelFontSize);
		menu.AddThemeFontSizeOverride("font_separator_size", TypeFontSize);
		menu.AddThemeConstantOverride("v_separation", 5);
		menu.AddThemeConstantOverride("item_start_padding", 6);
		menu.AddThemeConstantOverride("item_end_padding", 6);
	}

	public static void StyleTree(Tree tree)
	{
		tree.AddThemeConstantOverride("icon_max_width", S(16));
		tree.AddThemeConstantOverride("v_separation", S(2));
		tree.AddThemeFontSizeOverride("font_size", LabelFontSize);
		tree.AddThemeColorOverride("font_color", Text);
		tree.AddThemeColorOverride("font_selected_color", Text);
		tree.AddThemeStyleboxOverride("panel", Flat(SurfaceLow));
		var selected = Flat(new Color(Accent, 0.16f), 0, null, 2);
		tree.AddThemeStyleboxOverride("selected", selected);
		tree.AddThemeStyleboxOverride("selected_focus", selected);
		tree.AddThemeStyleboxOverride("cursor", Flat(new Color(0, 0, 0, 0)));
		tree.AddThemeStyleboxOverride("cursor_unfocused", Flat(new Color(0, 0, 0, 0)));
	}

	public static void StyleSidebarList(ItemList list)
	{
		list.AddThemeFontSizeOverride("font_size", LabelFontSize);
		list.AddThemeColorOverride("font_color", Text);
		list.AddThemeConstantOverride("v_separation", S(3));
		list.AddThemeStyleboxOverride("panel", Flat(SurfaceLow));
		var selected = Flat(new Color(Accent, 0.16f), 0, null, 2);
		list.AddThemeStyleboxOverride("selected", selected);
		list.AddThemeStyleboxOverride("selected_focus", selected);
		list.AddThemeStyleboxOverride("cursor", Flat(new Color(0, 0, 0, 0)));
		list.AddThemeStyleboxOverride("cursor_unfocused", Flat(new Color(0, 0, 0, 0)));
	}

	public static void StyleSearch(LineEdit line)
	{
		var normal = Flat(new Color("#141418"), 1, Border, 0);
		normal.ContentMarginLeft = S(6);
		normal.ContentMarginRight = S(6);
		normal.ContentMarginTop = S(3);
		normal.ContentMarginBottom = S(3);
		var focus = Flat(new Color("#141418"), 1, Border, 0);
		focus.ContentMarginLeft = S(6);
		focus.ContentMarginRight = S(6);
		focus.ContentMarginTop = S(3);
		focus.ContentMarginBottom = S(3);
		focus.SetBorderWidth(Side.Bottom, S(1));
		focus.BorderColor = Accent;
		line.AddThemeStyleboxOverride("normal", normal);
		line.AddThemeStyleboxOverride("focus", focus);
		line.AddThemeFontSizeOverride("font_size", LabelFontSize);
		line.AddThemeColorOverride("font_color", Text);
		line.AddThemeColorOverride("font_placeholder_color", TextFaint);
	}

	// Active-filter chip: low-profile slate pill with a hairline border.
	public static StyleBoxFlat ChipBox()
	{
		var sb = Flat(new Color("#25252F"), 1, new Color("#3A3A48"), 3);
		sb.ContentMarginLeft = 6;
		sb.ContentMarginRight = 4;
		sb.ContentMarginTop = 1;
		sb.ContentMarginBottom = 1;
		return sb;
	}

	public static Color CategoryColor(string category)
	{
		switch (category)
		{
			case "Scene": return AccentScene;
			case "Mesh": return AccentMesh;
			case "Texture": return AccentTexture;
			case "Material": return AccentMaterial;
			case "Animation": return new Color("#E06AA8"); // pink
			case "Script": return new Color("#5A8CFF");    // blue
			default: return AccentOther;
		}
	}
}
#endif
