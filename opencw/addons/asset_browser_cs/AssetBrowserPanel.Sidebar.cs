#if TOOLS
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenCommonwealth.AssetBrowser;

public partial class AssetBrowserPanel
{
	private Control BuildSidebar()
	{
		var scroll = new ScrollContainer
		{
			CustomMinimumSize = new Vector2(AssetBrowserTheme.SidebarWidth, 0),
			SizeFlagsVertical = SizeFlags.ExpandFill,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
		};
		var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		col.AddThemeConstantOverride("separation", AssetBrowserTheme.S(8));
		scroll.AddChild(col);

		Control favBody = CreateSection(col, "Favorites", true, MakeMagnifier(() => _search?.GrabFocus()));
		_libraryList = new ItemList { CustomMinimumSize = new Vector2(0, 66) };
		AssetBrowserTheme.StyleSidebarList(_libraryList);
		_libraryList.AddItem("All Assets");
		_libraryList.SetItemMetadata(0, "all");
		_libraryList.AddItem("Favorites");
		_libraryList.SetItemMetadata(1, "favorites");
		_libraryList.AddItem("Recent");
		_libraryList.SetItemMetadata(2, "recent");
		_libraryList.Select(0);
		_libraryList.ItemSelected += OnLibrarySelected;
		favBody.AddChild(_libraryList);

		Control folderBody = CreateSection(col, "Folders", true, MakeMagnifier(PickFolder));
		_folderTree = new Tree
		{
			HideRoot = false,
			SelectMode = Tree.SelectModeEnum.Single,
			CustomMinimumSize = new Vector2(0, AssetBrowserTheme.FolderTreeMinHeight),
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		AssetBrowserTheme.StyleTree(_folderTree);
		_folderTree.ItemSelected += OnFolderTreeSelected;
		_folderTree.ItemCollapsed += OnFolderTreeCollapsed;
		folderBody.AddChild(_folderTree);
		RebuildFolderTree();

		var addCollection = MakeIconButton("Add", "+", "Create a new collection", CreateCollection);
		Control collectionBody = CreateSection(col, "Collections", false, addCollection);
		_collectionRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_collectionRows.AddThemeConstantOverride("separation", 2);
		collectionBody.AddChild(_collectionRows);
		RefreshCollectionList();

		return scroll;
	}

	private Button MakeMagnifier(System.Action onPressed)
	{
		return MakeIconButton("Search", "Q", "Search", onPressed);
	}

	private Button MakeIconButton(string iconName, string fallback, string tooltip, System.Action onPressed)
	{
		var btn = new Button { TooltipText = tooltip };
		btn.CustomMinimumSize = new Vector2(AssetBrowserTheme.SmallIconButton, AssetBrowserTheme.SmallIconButton);
		AssetBrowserTheme.StyleIconButton(btn);
		Texture2D tex = Icon(iconName);
		if (tex != null)
		{
			btn.Icon = tex;
		}
		else
		{
			btn.Text = fallback;
		}
		btn.Pressed += () => onPressed();
		return btn;
	}

	private Control CreateSection(Container parent, string title, bool expanded, Control accessory)
	{
		var section = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		section.AddThemeConstantOverride("separation", AssetBrowserTheme.S(4));
		parent.AddChild(section);

		var headerRow = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		section.AddChild(headerRow);

		var header = new Button
		{
			Text = title.ToUpper(),
			ToggleMode = true,
			ButtonPressed = expanded,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		AssetBrowserTheme.StyleSectionHeader(header);
		Texture2D chevron = Icon(expanded ? "GuiTreeArrowDown" : "GuiTreeArrowRight");
		if (chevron != null)
		{
			header.Icon = chevron;
		}
		headerRow.AddChild(header);

		if (accessory != null)
		{
			headerRow.AddChild(accessory);
		}

		var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		body.Visible = expanded;
		section.AddChild(body);

		header.Toggled += pressed =>
		{
			body.Visible = pressed;
			Texture2D arrow = Icon(pressed ? "GuiTreeArrowDown" : "GuiTreeArrowRight");
			if (arrow != null)
			{
				header.Icon = arrow;
			}
		};

		return body;
	}

	private void UpdateBreadcrumbs()
	{
		if (_breadcrumbs == null)
		{
			return;
		}
		foreach (Node child in _breadcrumbs.GetChildren())
		{
			child.QueueFree();
		}

		string trimmed = _assetFolder.TrimPrefix("res://").TrimSuffix("/");
		var segments = new List<string> { "res://" };
		if (!string.IsNullOrEmpty(trimmed))
		{
			segments.AddRange(trimmed.Split('/'));
		}

		string accum = "res://";
		for (int i = 0; i < segments.Count; i++)
		{
			string label = segments[i];
			string target = i == 0 ? "res://" : accum + (accum.EndsWith("/") ? "" : "/") + label;
			if (i > 0)
			{
				accum = target;
			}

			if (i > 0)
			{
				Texture2D chevron = Icon("GuiTreeArrowRight");
				if (chevron != null)
				{
					_breadcrumbs.AddChild(new TextureRect
					{
						Texture = chevron,
						StretchMode = TextureRect.StretchModeEnum.KeepCentered,
						SizeFlagsVertical = SizeFlags.ShrinkCenter,
						Modulate = AssetBrowserTheme.TextFaint,
					});
				}
				else
				{
					var sep = new Label { Text = " > " };
					sep.AddThemeColorOverride("font_color", AssetBrowserTheme.TextFaint);
					_breadcrumbs.AddChild(sep);
				}
			}

			var pill = new Button { Text = label };
			AssetBrowserTheme.StyleBreadcrumbPill(pill, i == segments.Count - 1);
			string navTarget = target;
			pill.Pressed += () => NavigateTo(navTarget);
			_breadcrumbs.AddChild(pill);
		}
	}

	private void NavigateTo(string path)
	{
		if (!DirAccess.DirExistsAbsolute(ProjectSettings.GlobalizePath(path)))
		{
			return;
		}
		_assetFolder = path;
		UpdateBreadcrumbs();
		RefreshView();
		SaveSettings();
	}

	private void OnLibrarySelected(long index)
	{
		_libraryFilter = _libraryList.GetItemMetadata((int)index).AsString();
		_activeCollection = "";
		RefreshView();
	}

	private void RebuildFolderTree()
	{
		_folderTree.Clear();
		TreeItem root = _folderTree.CreateItem();
		root.SetText(0, "All");
		root.SetIcon(0, ResolveFolderIcon(_rootFolder));
		root.SetMetadata(0, _rootFolder);
		if (DirAccess.GetDirectoriesAt(_rootFolder).Length > 0)
		{
			AddLazyPlaceholder(root);
			PopulateTreeChildren(root);
			root.Collapsed = false;
		}
	}

	private void AddLazyPlaceholder(TreeItem item)
	{
		item.Collapsed = true;
		TreeItem placeholder = _folderTree.CreateItem(item);
		placeholder.SetText(0, "...");
		placeholder.SetSelectable(0, false);
		placeholder.SetMetadata(0, "__placeholder__");
	}

	private bool IsUnpopulated(TreeItem item)
	{
		return item.GetChildCount() == 1 && item.GetChild(0).GetMetadata(0).AsString() == "__placeholder__";
	}

	private void PopulateTreeChildren(TreeItem item)
	{
		if (item == null || !IsUnpopulated(item))
		{
			return;
		}
		item.GetChild(0).Free();
		string folder = item.GetMetadata(0).AsString();
		foreach (string dir in CollectSubfolders(folder))
		{
			TreeItem child = _folderTree.CreateItem(item);
			child.SetText(0, dir.GetFile());
			child.SetIcon(0, ResolveFolderIcon(dir));
			child.SetMetadata(0, dir);
			if (DirAccess.GetDirectoriesAt(dir).Length > 0)
			{
				AddLazyPlaceholder(child);
			}
		}
	}

	private void OnFolderTreeCollapsed(TreeItem item)
	{
		// The Tree forbids creating items inside the collapse/mouse-selection signal, so defer the
		// lazy child population to the next idle frame.
		if (item != null && !item.Collapsed)
		{
			Callable.From(() => PopulateTreeChildren(item)).CallDeferred();
		}
	}

	private void OnFolderTreeSelected()
	{
		TreeItem item = _folderTree.GetSelected();
		if (item == null)
		{
			return;
		}
		string path = item.GetMetadata(0).AsString();
		if (!string.IsNullOrEmpty(path) && path != "__placeholder__")
		{
			NavigateTo(path);
		}
	}

	private void PickFolder()
	{
		var dialog = new EditorFileDialog
		{
			FileMode = EditorFileDialog.FileModeEnum.OpenDir,
			Access = EditorFileDialog.AccessEnum.Resources,
			Title = "Choose Asset Folder",
		};
		EditorInterface.Singleton.GetBaseControl().AddChild(dialog);
		dialog.DirSelected += dir =>
		{
			_rootFolder = dir;
			_assetFolder = dir;
			UpdateBreadcrumbs();
			RebuildFolderTree();
			InvalidateIndex();
			RefreshView();
			SaveSettings();
			dialog.QueueFree();
		};
		dialog.PopupCentered(new Vector2I(900, 600));
	}

	private void CreateCollection()
	{
		var dialog = new AcceptDialog { Title = "New Collection", DialogHideOnOk = true };
		var line = new LineEdit { PlaceholderText = "Collection name" };
		dialog.AddChild(line);
		AddChild(dialog);
		dialog.Confirmed += () =>
		{
			string name = line.Text.StripEdges();
			if (!string.IsNullOrEmpty(name) && !_collections.ContainsKey(name))
			{
				_collections[name] = new List<string>();
				RefreshCollectionList(name);
				SaveSettings();
			}
			dialog.QueueFree();
		};
		dialog.PopupCentered(new Vector2I(320, 0));
		line.GrabFocus();
	}

	private void RefreshCollectionList(string selectName = "")
	{
		foreach (Node child in _collectionRows.GetChildren())
		{
			child.QueueFree();
		}
		foreach (string name in _collections.Keys.OrderBy(k => k))
		{
			_collectionRows.AddChild(BuildCollectionRow(name, _collections[name].Count, name == selectName));
		}
	}

	private Control BuildCollectionRow(string name, int count, bool active)
	{
		var row = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		row.AddThemeStyleboxOverride("panel", active
			? AssetBrowserTheme.Flat(new Color(AssetBrowserTheme.Accent, 0.16f), 0, null, 2)
			: AssetBrowserTheme.Flat(new Color(0, 0, 0, 0)));

		var hb = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		hb.AddThemeConstantOverride("separation", 4);
		row.AddChild(hb);

		var nameBtn = new Button
		{
			Text = name,
			Flat = true,
			Alignment = HorizontalAlignment.Left,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		nameBtn.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.LabelFontSize);
		nameBtn.AddThemeColorOverride("font_color", AssetBrowserTheme.Text);
		nameBtn.AddThemeStyleboxOverride("normal", AssetBrowserTheme.Empty());
		nameBtn.AddThemeStyleboxOverride("hover", AssetBrowserTheme.HoverFill(AssetBrowserTheme.CardHover));
		nameBtn.AddThemeStyleboxOverride("pressed", AssetBrowserTheme.HoverFill(AssetBrowserTheme.Border));
		string collName = name;
		nameBtn.Pressed += () => SelectCollection(collName);
		nameBtn.GuiInput += @event =>
		{
			if (@event is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Right)
			{
				ShowCollectionMenu(collName, mb.GlobalPosition);
			}
		};
		hb.AddChild(nameBtn);

		var badge = new PanelContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter };
		badge.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Badge());
		var badgeLabel = new Label { Text = count.ToString() };
		badgeLabel.AddThemeFontSizeOverride("font_size", AssetBrowserTheme.TypeFontSize);
		badgeLabel.AddThemeColorOverride("font_color", AssetBrowserTheme.BadgeText);
		badge.AddChild(badgeLabel);
		hb.AddChild(badge);

		return row;
	}

	private void SelectCollection(string name)
	{
		_activeCollection = name;
		_libraryFilter = "collection";
		_libraryList.DeselectAll();
		RefreshCollectionList(name);
		RefreshView();
	}

	private void ShowCollectionMenu(string name, Vector2 globalPos)
	{
		var menu = new PopupMenu();
		menu.AddItem("Add Selected", 0);
		menu.AddItem("Remove Selected", 1);
		menu.AddSeparator();
		menu.AddItem("Rename", 2);
		menu.AddItem("Delete", 3);
		AddChild(menu);
		menu.IdPressed += id =>
		{
			switch ((int)id)
			{
				case 0:
					foreach (string p in SelectedPaths())
					{
						AddToCollection(name, p, false);
					}
					RefreshCollectionList(_activeCollection);
					RefreshLibraryView();
					break;
				case 1:
					foreach (string p in SelectedPaths())
					{
						RemoveFromCollection(name, p, false);
					}
					RefreshCollectionList(_activeCollection);
					RefreshLibraryView();
					break;
				case 2:
					RenameCollection(name);
					break;
				case 3:
					DeleteCollection(name);
					break;
			}
			menu.QueueFree();
		};
		menu.Position = (Vector2I)globalPos;
		menu.Popup();
	}

	private void AddToCollection(string name, string path, bool refresh = true)
	{
		if (_collections.TryGetValue(name, out var paths) && !paths.Contains(path))
		{
			paths.Add(path);
			SaveSettings();
			if (refresh)
			{
				RefreshCollectionList(_activeCollection);
				RefreshLibraryView();
			}
		}
	}

	private void RemoveFromCollection(string name, string path, bool refresh = true)
	{
		if (_collections.TryGetValue(name, out var paths))
		{
			paths.Remove(path);
			SaveSettings();
			if (refresh)
			{
				RefreshCollectionList(_activeCollection);
				RefreshLibraryView();
			}
		}
	}

	private void RenameCollection(string name)
	{
		var dialog = new AcceptDialog { Title = "Rename Collection" };
		var line = new LineEdit { Text = name };
		dialog.AddChild(line);
		AddChild(dialog);
		dialog.Confirmed += () =>
		{
			string newName = line.Text.StripEdges();
			if (!string.IsNullOrEmpty(newName) && !_collections.ContainsKey(newName) && _collections.TryGetValue(name, out var paths))
			{
				_collections.Remove(name);
				_collections[newName] = paths;
				if (_activeCollection == name)
				{
					_activeCollection = newName;
				}
				RefreshCollectionList(_activeCollection);
				SaveSettings();
			}
			dialog.QueueFree();
		};
		dialog.PopupCentered(new Vector2I(320, 0));
	}

	private void DeleteCollection(string name)
	{
		_collections.Remove(name);
		if (_activeCollection == name)
		{
			_activeCollection = "";
			_libraryFilter = "all";
		}
		RefreshCollectionList();
		RefreshView();
		SaveSettings();
	}

	private void ToggleFavorite(string path)
	{
		if (_favorites.Contains(path))
		{
			_favorites.Remove(path);
		}
		else
		{
			_favorites.Add(path);
		}
		SaveSettings();
		RefreshLibraryView();
	}

	private void AddRecent(string path)
	{
		_recent.Remove(path);
		_recent.Insert(0, path);
		while (_recent.Count > RecentLimit)
		{
			_recent.RemoveAt(_recent.Count - 1);
		}
		SaveSettings();
	}
}
#endif
