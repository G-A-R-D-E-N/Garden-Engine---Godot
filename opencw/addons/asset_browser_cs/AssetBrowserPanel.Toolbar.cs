#if TOOLS
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.AssetLibrary;

namespace OpenCommonwealth.AssetBrowser;

public partial class AssetBrowserPanel
{
	private Control BuildToolbar()
	{
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", AssetBrowserTheme.S(4));
		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", AssetBrowserTheme.S(6));
		margin.AddThemeConstantOverride("margin_right", AssetBrowserTheme.S(6));
		margin.AddThemeConstantOverride("margin_top", AssetBrowserTheme.S(3));
		margin.AddThemeConstantOverride("margin_bottom", AssetBrowserTheme.S(3));
		margin.AddChild(bar);

		Button importBtn = PrimaryButton("Import", "Import", "Import assets into the project", null);
		importBtn.Pressed += () => ShowImportMenu(importBtn);
		bar.AddChild(importBtn);
		bar.AddChild(PrimaryButton("Save", "Save All", "Save all open scenes", () => EditorInterface.Singleton.SaveAllScenes()));

		bar.AddChild(new VSeparator());

		_breadcrumbs = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_breadcrumbs.AddThemeConstantOverride("separation", 0);
		bar.AddChild(_breadcrumbs);
		UpdateBreadcrumbs();

		return margin;
	}

	// Search + view options row that sits directly above the asset grid (UE5 layout).
	private Control BuildSearchRow()
	{
		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 6);
		margin.AddThemeConstantOverride("margin_right", 6);
		margin.AddThemeConstantOverride("margin_top", 4);
		margin.AddThemeConstantOverride("margin_bottom", 0);

		var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		row.AddThemeConstantOverride("separation", 4);
		margin.AddChild(row);

		_search = new LineEdit
		{
			PlaceholderText = "Search Content",
			ClearButtonEnabled = true,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		AssetBrowserTheme.StyleSearch(_search);
		_search.RightIcon = Icon("Search");
		_search.TextChanged += _ => OnSearchChanged();
		row.AddChild(_search);

		var filters = new Button { Text = "Filters", TooltipText = "Filter by asset type" };
		AssetBrowserTheme.StylePrimaryButton(filters);
		Texture2D funnel = Icon("AnimationFilter");
		if (funnel != null)
		{
			filters.Icon = funnel;
		}
		filters.Pressed += () => ShowFiltersPopup(filters);
		row.AddChild(filters);

		var settings = new Button { TooltipText = "View options" };
		AssetBrowserTheme.StyleIconButton(settings);
		Texture2D gearIcon = Icon("Tools") ?? Icon("GuiTabMenuHl");
		if (gearIcon != null)
		{
			settings.Icon = gearIcon;
		}
		else
		{
			settings.Text = "Settings";
		}
		settings.Pressed += () => ShowSettingsPopup(settings);
		row.AddChild(settings);

		return margin;
	}

	private Control BuildStatusStrip()
	{
		var strip = new PanelContainer { CustomMinimumSize = new Vector2(0, 18) };
		strip.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(AssetBrowserTheme.SurfaceLow));
		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 8);
		margin.AddThemeConstantOverride("margin_right", 8);
		strip.AddChild(margin);
		_statusStrip = new Label
		{
			Text = "0 items",
			VerticalAlignment = VerticalAlignment.Center,
		};
		_statusStrip.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		_statusStrip.AddThemeColorOverride("font_color", AssetBrowserTheme.TextMuted);
		margin.AddChild(_statusStrip);
		return strip;
	}

	private void UpdateStatus()
	{
		if (_statusStrip == null)
		{
			return;
		}
		int visible = _cards.Count(c => !c.IsFolder && c.Visible);
		int selected = _selected.Count;
		string text = selected > 0 ? $"{visible} items ({selected} selected)" : $"{visible} items";
		_statusStrip.Text = _libraryMissing > 0 ? $"{text}, {_libraryMissing} missing" : text;
	}

	private Button PrimaryButton(string iconName, string text, string tooltip, System.Action? onPressed)
	{
		var btn = new Button { Text = text, TooltipText = tooltip };
		AssetBrowserTheme.StylePrimaryButton(btn);
		Texture2D tex = Icon(iconName);
		if (tex != null)
		{
			btn.Icon = tex;
		}
		if (onPressed != null)
		{
			btn.Pressed += () => onPressed();
		}
		return btn;
	}

	private Control BuildPillBar()
	{
		var margin = new MarginContainer();
		margin.AddThemeConstantOverride("margin_left", 6);
		margin.AddThemeConstantOverride("margin_right", 6);
		margin.AddThemeConstantOverride("margin_top", 4);
		margin.AddThemeConstantOverride("margin_bottom", 2);
		_pillBar = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_pillBar.AddThemeConstantOverride("h_separation", 4);
		_pillBar.AddThemeConstantOverride("v_separation", 4);
		margin.AddChild(_pillBar);
		return margin;
	}

	private void ShowFiltersPopup(Control anchor)
	{
		var menu = new PopupMenu { HideOnCheckableItemSelection = false };
		AssetBrowserTheme.StylePopupMenu(menu);
		var idToKey = new Dictionary<long, string>();
		string? lastGroup = null;
		int id = 0;
		foreach ((string key, string label, string group) in FilterDefs)
		{
			if (group != lastGroup)
			{
				menu.AddSeparator(group);
				lastGroup = group;
			}
			menu.AddCheckItem(label, id);
			int index = menu.GetItemIndex(id);
			menu.SetItemChecked(index, _activeFilters.Contains(key));
			idToKey[id] = key;
			id++;
		}
		AddChild(menu);
		menu.IdPressed += pressedId =>
		{
			if (!idToKey.TryGetValue(pressedId, out var key))
			{
				return;
			}
			if (_activeFilters.Contains(key))
			{
				_activeFilters.Remove(key);
			}
			else
			{
				_activeFilters.Add(key);
			}
			int index = menu.GetItemIndex((int)pressedId);
			menu.SetItemChecked(index, _activeFilters.Contains(key));
			RefreshView();
		};
		menu.PopupHide += menu.QueueFree;
		PopupUnder(menu, anchor);
	}

	private void RebuildChips()
	{
		if (_pillBar == null)
		{
			return;
		}
		foreach (Node child in _pillBar.GetChildren())
		{
			child.QueueFree();
		}

		foreach ((string key, string label, string _) in FilterDefs)
		{
			if (!_activeFilters.Contains(key))
			{
				continue;
			}
			_pillBar.AddChild(BuildChip(key, label));
		}

		_pillBar.Visible = _activeFilters.Count > 0;
	}

	private Control BuildChip(string key, string label)
	{
		var chip = new PanelContainer();
		chip.AddThemeStyleboxOverride("panel", AssetBrowserTheme.ChipBox());

		var hb = new HBoxContainer();
		hb.AddThemeConstantOverride("separation", 4);
		chip.AddChild(hb);

		var dot = new ColorRect
		{
			Color = AssetBrowserTheme.CategoryColor(key),
			CustomMinimumSize = new Vector2(6, 6),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
		};
		hb.AddChild(dot);

		var text = new Label { Text = label, VerticalAlignment = VerticalAlignment.Center };
		text.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		text.AddThemeColorOverride("font_color", AssetBrowserTheme.Text);
		hb.AddChild(text);

		var close = new Button { Text = "x", Flat = true };
		close.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		close.AddThemeColorOverride("font_color", AssetBrowserTheme.TextMuted);
		close.AddThemeColorOverride("font_hover_color", AssetBrowserTheme.Text);
		close.AddThemeStyleboxOverride("normal", AssetBrowserTheme.Empty());
		close.AddThemeStyleboxOverride("hover", AssetBrowserTheme.HoverFill(AssetBrowserTheme.CardHover));
		close.AddThemeStyleboxOverride("pressed", AssetBrowserTheme.HoverFill(AssetBrowserTheme.Border));
		string chipKey = key;
		close.Pressed += () =>
		{
			_activeFilters.Remove(chipKey);
			RefreshView();
		};
		hb.AddChild(close);

		return chip;
	}

	private static string CategoryForCard(AssetCard card)
	{
		return AssetKinds.CategoryFor(card.TypeKey ?? "", card.ScenePath.GetExtension().ToLower());
	}

	private void ShowSettingsPopup(Control anchor)
	{
		_settingsPopup?.QueueFree();
		_settingsPopup = new PopupPanel();
		_settingsPopup.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(AssetBrowserTheme.SurfaceLow, 1, AssetBrowserTheme.Border, 4));
		AddChild(_settingsPopup);

		var box = new VBoxContainer { CustomMinimumSize = new Vector2(220, 0) };
		box.AddThemeConstantOverride("separation", 6);
		var pad = new MarginContainer();
		pad.AddThemeConstantOverride("margin_left", 10);
		pad.AddThemeConstantOverride("margin_right", 10);
		pad.AddThemeConstantOverride("margin_top", 8);
		pad.AddThemeConstantOverride("margin_bottom", 8);
		pad.AddChild(box);
		_settingsPopup.AddChild(pad);

		box.AddChild(SettingsHeading("View Type"));
		var viewRow = new HBoxContainer();
		viewRow.AddThemeConstantOverride("separation", 4);
		box.AddChild(viewRow);
		viewRow.AddChild(ViewTypeButton("Tiles", ViewMode.Tiles));
		viewRow.AddChild(ViewTypeButton("List", ViewMode.List));
		viewRow.AddChild(ViewTypeButton("Columns", ViewMode.Columns));

		box.AddChild(SettingsHeading("Content"));
		box.AddChild(SettingsCheck("Show Folders", _showFolders, on =>
		{
			_showFolders = on;
			ApplyFilter();
			SaveSettings();
		}));
		box.AddChild(SettingsCheck("Show Type Labels", _showTypeLabels, on =>
		{
			_showTypeLabels = on;
			foreach (AssetCard c in _cards)
			{
				c.SetTypeLabelVisible(on);
			}
			SaveSettings();
		}));

		box.AddChild(SettingsHeading("Thumbnail Size"));
		var slider = new HSlider
		{
			MinValue = TileMin,
			MaxValue = TileMax,
			Value = _tileSize,
			CustomMinimumSize = new Vector2(0, 16),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		slider.ValueChanged += OnSizeChanged;
		box.AddChild(slider);

		var presets = new HBoxContainer();
		presets.AddThemeConstantOverride("separation", 4);
		box.AddChild(presets);
		presets.AddChild(SizePresetButton("S", 96.0f, slider));
		presets.AddChild(SizePresetButton("M", 150.0f, slider));
		presets.AddChild(SizePresetButton("L", 220.0f, slider));

		PopupUnder(_settingsPopup, anchor);
	}

	private Label SettingsHeading(string text)
	{
		var label = new Label { Text = text.ToUpper() };
		label.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.TypeFontSize);
		label.AddThemeColorOverride("font_color", AssetBrowserTheme.TextFaint);
		return label;
	}

	private Button ViewTypeButton(string text, ViewMode mode)
	{
		var btn = new Button { Text = text, ToggleMode = true, ButtonPressed = _viewMode == mode, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		AssetBrowserTheme.StylePillButton(btn);
		btn.Pressed += () =>
		{
			_viewMode = mode;
			SaveSettings();
			RefreshView();
			_settingsPopup?.Hide();
		};
		return btn;
	}

	private CheckBox SettingsCheck(string text, bool value, System.Action<bool> onToggled)
	{
		var cb = new CheckBox { Text = text, ButtonPressed = value };
		cb.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		cb.AddThemeColorOverride("font_color", AssetBrowserTheme.Text);
		cb.Toggled += pressed => onToggled(pressed);
		return cb;
	}

	private Button SizePresetButton(string text, float size, HSlider slider)
	{
		var btn = new Button { Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		AssetBrowserTheme.StylePillButton(btn);
		btn.ToggleMode = false;
		btn.Pressed += () =>
		{
			slider.SetValueNoSignal(size);
			OnSizeChanged(size);
		};
		return btn;
	}

	private void ShowImportMenu(Control anchor)
	{
		var menu = new PopupMenu();
		AssetBrowserTheme.StylePopupMenu(menu);
		menu.AddItem("Convert FO4 Assets (Data / MO2)...", 0);
		menu.AddSeparator("From Disk");
		menu.AddItem("Import Files...", 1);
		menu.AddItem("Import Folder...", 2);
		menu.AddSeparator();
		menu.AddItem("Reimport Now (native)", 3);
		menu.AddItem("Go to Folder...", 4);
		menu.AddItem("Rescan", 5);
		menu.AddItem("Clear Thumbnail Cache", 6);
		AddChild(menu);
		menu.IdPressed += id =>
		{
			switch ((int)id)
			{
				case 0:
					RunImport();
					break;
				case 1:
					_diskImport.PickFiles();
					break;
				case 2:
					_diskImport.PickFolder();
					break;
				case 3:
					ReimportNative();
					break;
				case 4:
					PickFolder();
					break;
				case 5:
					InvalidateIndex();
					RefreshView();
					break;
				case 6:
					ClearCache();
					break;
			}
			menu.QueueFree();
		};
		PopupUnder(menu, anchor);
	}

	private void RunImport()
	{
		AssetConverterRunnerPlugin.ShowDialog(ReimportNative);
	}

	private void ReimportNative()
	{
		EditorInterface.Singleton.GetResourceFilesystem().Scan();
		InvalidateIndex();
		RefreshView();
	}
}
#endif
