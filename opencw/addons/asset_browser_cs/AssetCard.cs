#if TOOLS
using System;
using Godot;

namespace OpenCommonwealth.AssetBrowser;

[Tool]
public partial class AssetCard : PanelContainer
{
	public string ScenePath { get; }
	public bool IsFolder { get; }
	public TextureRect? Thumbnail { get; set; }
	public string TypeKey { get; private set; } = "folder";

	public event Action<KeyModifierMask>? Clicked;
	public event Action? DoubleClicked;
	public event Action<Vector2>? RightClicked;

	private Panel? _accent;
	private Panel? _nameBar;
	private Label? _nameLabel;
	private Label? _typeLabel;
	private Panel? _bottomAccent;
	private bool _selected;

	public AssetCard() : this(string.Empty, false) { }

	public AssetCard(string scenePath, bool isFolder)
	{
		ScenePath = scenePath;
		IsFolder = isFolder;
		MouseFilter = MouseFilterEnum.Stop;
	}

	private bool _rowMode;

	// Build the UE5-style vertical card: square preview, name banner, type footer, bottom status bar.
	public void ConfigureTile(string name, string typeKey, string typeText, Texture2D thumb, float tileSize)
	{
		TypeKey = typeKey;
		_rowMode = false;
		foreach (Node child in GetChildren())
		{
			child.QueueFree();
		}

		AddThemeStyleboxOverride("panel", AssetBrowserTheme.CardNormal());
		CustomMinimumSize = new Vector2(tileSize, tileSize + AssetBrowserTheme.TileChromeHeight);

		var col = new VBoxContainer();
		col.AddThemeConstantOverride("separation", 0);
		AddChild(col);

		// Preview box: strict 1:1 square, dark inner panel with a 1px border.
		var thumbHolder = new PanelContainer
		{
			CustomMinimumSize = new Vector2(tileSize, tileSize),
			SizeFlagsVertical = SizeFlags.ShrinkBegin,
		};
		thumbHolder.AddThemeStyleboxOverride("panel", AssetBrowserTheme.ThumbArea());
		col.AddChild(thumbHolder);

		Thumbnail = new TextureRect
		{
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			Texture = thumb,
		};
		if (IsFolder)
		{
			// Custom folder glyphs carry emblems — keep them large and full colour so they read.
			Thumbnail.SizeFlagsVertical = SizeFlags.ShrinkCenter;
			Thumbnail.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
			Thumbnail.CustomMinimumSize = new Vector2(tileSize * 0.72f, tileSize * 0.72f);
			Thumbnail.Modulate = Colors.White;
		}
		else
		{
			Thumbnail.SizeFlagsVertical = SizeFlags.ExpandFill;
			Thumbnail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			Thumbnail.Modulate = Colors.White;
		}
		thumbHolder.AddChild(Thumbnail);

		// Name banner: PanelContainer so stylebox margins pad descenders (g/y/j).
		_nameBar = new Panel
		{
			CustomMinimumSize = new Vector2(0, AssetBrowserTheme.NameBarHeight),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			ClipContents = false,
		};
		_nameBar.AddThemeStyleboxOverride("panel", AssetBrowserTheme.NameBarBox(false));
		col.AddChild(_nameBar);

		_nameLabel = new Label
		{
			Text = name,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			ClipText = true,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		_nameLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_nameLabel.OffsetLeft = AssetBrowserTheme.S(4);
		_nameLabel.OffsetRight = -AssetBrowserTheme.S(4);
		_nameLabel.OffsetTop = AssetBrowserTheme.S(2);
		_nameLabel.OffsetBottom = -AssetBrowserTheme.S(2);
		_nameLabel.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		_nameLabel.AddThemeColorOverride("font_color", IsFolder ? AssetBrowserTheme.TextMuted : AssetBrowserTheme.Text);
		_nameBar.AddChild(_nameLabel);

		// Type footer: fixed row, uppercase muted.
		var footer = new PanelContainer { CustomMinimumSize = new Vector2(0, AssetBrowserTheme.TypeFooterHeight) };
		footer.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(AssetBrowserTheme.Card));
		col.AddChild(footer);
		_typeLabel = new Label
		{
			Text = typeText.ToUpper(),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			ClipText = true,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		_typeLabel.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.TypeFontSize);
		_typeLabel.AddThemeColorOverride("font_color", AssetBrowserTheme.TypeText);
		footer.AddChild(_typeLabel);

		// Bottom status bar: coloured by asset family.
		_bottomAccent = new Panel { CustomMinimumSize = new Vector2(0, AssetBrowserTheme.BottomAccentHeight) };
		_bottomAccent.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(
			IsFolder ? AssetBrowserTheme.AccentOther : AssetBrowserTheme.AccentForType(typeKey)));
		col.AddChild(_bottomAccent);

		ApplySelectionVisual();
		IgnoreChildMouse(this);
	}

	// Child controls default to MouseFilter.Stop and would eat the click before the card's
	// _GuiInput sees it; make them all transparent to mouse so the card handles selection.
	private void IgnoreChildMouse(Node node)
	{
		foreach (Node child in node.GetChildren())
		{
			if (child is Control ctl)
			{
				ctl.MouseFilter = MouseFilterEnum.Ignore;
			}
			IgnoreChildMouse(child);
		}
	}

	// Build a compact horizontal row for List / Columns views.
	public void ConfigureRow(string name, string typeKey, string typeText, Texture2D thumb, bool showType)
	{
		TypeKey = typeKey;
		_rowMode = true;
		foreach (Node child in GetChildren())
		{
			child.QueueFree();
		}

		AddThemeStyleboxOverride("panel", AssetBrowserTheme.CardNormal());
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
		CustomMinimumSize = new Vector2(0, 26);

		var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		row.AddThemeConstantOverride("separation", 6);
		AddChild(row);

		_accent = new Panel { CustomMinimumSize = new Vector2(2, 0), Visible = false };
		_accent.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(AssetBrowserTheme.SelectAccent));
		row.AddChild(_accent);

		Thumbnail = new TextureRect
		{
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			CustomMinimumSize = new Vector2(20, 20),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			Texture = thumb,
			Modulate = IsFolder ? AssetBrowserTheme.TextMuted : Colors.White,
		};
		row.AddChild(Thumbnail);

		_nameLabel = new Label
		{
			Text = name,
			VerticalAlignment = VerticalAlignment.Center,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			ClipText = true,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		_nameLabel.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		_nameLabel.AddThemeColorOverride("font_color", IsFolder ? AssetBrowserTheme.TextMuted : AssetBrowserTheme.Text);
		row.AddChild(_nameLabel);

		_typeLabel = new Label
		{
			Text = typeText,
			VerticalAlignment = VerticalAlignment.Center,
			HorizontalAlignment = HorizontalAlignment.Right,
			CustomMinimumSize = new Vector2(90, 0),
			Visible = showType,
		};
		_typeLabel.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.TypeFontSize);
		_typeLabel.AddThemeColorOverride("font_color", AssetBrowserTheme.TypeText);
		row.AddChild(_typeLabel);

		var pad = new Control { CustomMinimumSize = new Vector2(6, 0) };
		row.AddChild(pad);

		ApplySelectionVisual();
		IgnoreChildMouse(this);
	}

	public void SetTileSize(float tileSize)
	{
		if (_rowMode)
		{
			return;
		}
		CustomMinimumSize = new Vector2(tileSize, tileSize + AssetBrowserTheme.TileChromeHeight);
		if (Thumbnail?.GetParent() is Control holder)
		{
			holder.CustomMinimumSize = new Vector2(tileSize, tileSize);
		}
	}

	public void SetTypeLabelVisible(bool visible)
	{
		if (_typeLabel != null)
		{
			_typeLabel.Visible = visible;
		}
	}

	public bool Selected => _selected;

	public void SetSelected(bool selected)
	{
		_selected = selected;
		ApplySelectionVisual();
	}

	private void ApplySelectionVisual()
	{
		if (_nameLabel == null)
		{
			return; // Not configured yet.
		}
		AddThemeStyleboxOverride("panel", _selected ? AssetBrowserTheme.CardSelected() : AssetBrowserTheme.CardNormal());

		if (_accent != null)
		{
			// Row view: the left edge bar marks selection.
			_accent.Visible = _selected;
		}
		if (_nameBar != null)
		{
			// Tile view: the name banner turns solid blue when selected.
			_nameBar.AddThemeStyleboxOverride("panel", AssetBrowserTheme.NameBarBox(_selected));
		}

		bool onBlue = _selected && _nameBar != null;
		_nameLabel.AddThemeColorOverride("font_color",
			onBlue ? Colors.White : (IsFolder ? AssetBrowserTheme.TextMuted : AssetBrowserTheme.Text));
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (@event is not InputEventMouseButton mb || !mb.Pressed)
		{
			return;
		}

		if (mb.ButtonIndex == MouseButton.Left)
		{
			if (mb.DoubleClick)
			{
				DoubleClicked?.Invoke();
			}
			else
			{
				Clicked?.Invoke(mb.GetModifiersMask());
			}
			AcceptEvent();
		}
		else if (mb.ButtonIndex == MouseButton.Right)
		{
			RightClicked?.Invoke(mb.GlobalPosition);
			AcceptEvent();
		}
	}

	public override Variant _GetDragData(Vector2 atPosition)
	{
		if (IsFolder)
		{
			return default;
		}

		var preview = new Label { Text = ScenePath.GetFile() };
		SetDragPreview(preview);

		var data = new Godot.Collections.Dictionary
		{
			{ "type", "files" },
			{ "files", new string[] { ScenePath } },
		};
		return data;
	}
}
#endif
