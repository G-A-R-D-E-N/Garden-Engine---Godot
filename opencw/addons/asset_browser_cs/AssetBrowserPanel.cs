#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.AssetLibrary;

namespace OpenCommonwealth.AssetBrowser;

[Tool]
public partial class AssetBrowserPanel : Control
{
	private const string SettingsPath = "user://asset_browser_settings.cfg";

	private const float TileMin = 64.0f;
	private const float TileMax = 256.0f;
	private const float TileDefault = 150.0f;
	private const int RecentLimit = 20;
	private const int MaxAutoThumbnails = 150;

	private readonly AssetFolderIcons _folderIcons = new();

	private enum ViewMode { Tiles, List, Columns }

	private string _assetFolder = AssetCachePaths.Root;
	private string _rootFolder = AssetCachePaths.Root;
	private float _tileSize = TileDefault;
	private ViewMode _viewMode = ViewMode.Tiles;
	private bool _showFolders = true;
	private bool _showTypeLabels = true;

	private readonly List<AssetCard> _cards = new();
	private readonly List<AssetCard> _selected = new();

	private readonly List<string> _favorites = new();
	private readonly List<string> _recent = new();
	private readonly Dictionary<string, List<string>> _collections = new();
	private string _libraryFilter = "all";
	private string _activeCollection = "";
	private readonly HashSet<string> _activeFilters = new();

	private const int MaxFilterResults = 400;
	private readonly List<(string Path, string Category)> _index = new();
	private string? _indexedRoot;
	private string _scanRoot = "";
	private bool _indexing;
	private int _scanGeneration;
	private int _libraryMissing;

	// Category key, display label, and the popup group it belongs to.
	private static readonly (string Key, string Label, string Group)[] FilterDefs =
	{
		("Scene", "Scenes", "Core Types"),
		("Mesh", "Meshes", "3D / Geometry"),
		("Texture", "Textures", "Materials & Textures"),
		("Material", "Materials", "Materials & Textures"),
		("Animation", "Animations", "Animation"),
		("Script", "Scripts", "Scripts"),
	};

	private AssetThumbnailLoader _thumbs = null!;
	private AssetDiskImport _diskImport = null!;

	private HBoxContainer _breadcrumbs = null!;
	private HFlowContainer _tileGrid = null!;
	private VBoxContainer _listGrid = null!;
	private Container _grid = null!;
	private ScrollContainer _scroll = null!;
	private HFlowContainer _pillBar = null!;
	private LineEdit _search = null!;
	private Tree _folderTree = null!;
	private ItemList _libraryList = null!;
	private VBoxContainer _collectionRows = null!;
	private PopupPanel _settingsPopup = null!;
	private Label _statusStrip = null!;

	private float TileDisplaySize => AssetBrowserTheme.Sf(_tileSize);

	public override void _Ready()
	{
		CustomMinimumSize = new Vector2(0, AssetBrowserTheme.PanelMinHeight);
		LoadSettings();
		AssetThumbnailLoader.EnsureCacheDir();
		var thumbGen = new AssetThumbnailGenerator();
		AddChild(thumbGen);
		_thumbs = new AssetThumbnailLoader(thumbGen, _cards, MaxAutoThumbnails);
		_diskImport = new AssetDiskImport(() => _assetFolder, ReimportNative);
		BuildUi();
		ScanFolder();
	}

	private Texture2D Icon(string name)
	{
		return EditorInterface.Singleton.GetBaseControl().GetThemeIcon(name, "EditorIcons");
	}

	// The editor's own base grey, so the dock reads as part of the theme instead of a black void.
	private Color EditorBg()
	{
		Control c = EditorInterface.Singleton.GetBaseControl();
		if (c.HasThemeColor("base_color", "Editor"))
		{
			return c.GetThemeColor("base_color", "Editor");
		}
		return AssetBrowserTheme.Bg;
	}

	// Pop a menu/panel flush under the control that triggered it (screen coords).
	private static void PopupUnder(Popup popup, Control anchor)
	{
		Vector2 pos = anchor.GetScreenPosition() + new Vector2(0, anchor.Size.Y + 2);
		popup.Position = (Vector2I)pos;
		popup.Popup();
	}

	// 16px class icons blur when stretched to tile size, so follow FileSystemDock and switch to the
	// Medium/Big thumb variants, which stay sharp.
	private Texture2D ThumbIcon(string bigName, string mediumName, string fallback)
	{
		string iconName = TileDisplaySize < 64.0f ? mediumName : bigName;
		return Icon(iconName) ?? Icon(fallback);
	}

	private void BuildUi()
	{
		Color floor = EditorBg();

		var bg = new PanelContainer();
		bg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		bg.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(floor));
		AddChild(bg);

		var root = new VBoxContainer();
		root.AddThemeConstantOverride("separation", 0);
		bg.AddChild(root);

		root.AddChild(BuildToolbar());
		root.AddChild(BuildDivider());

		var workspace = new HSplitContainer
		{
			SizeFlagsVertical = SizeFlags.ExpandFill,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SplitOffsets = new[] { AssetBrowserTheme.SplitOffset },
		};
		root.AddChild(workspace);

		workspace.AddChild(BuildSidebar());

		var rightPane = new VBoxContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
		};
		rightPane.AddThemeConstantOverride("separation", 0);
		workspace.AddChild(rightPane);

		rightPane.AddChild(BuildSearchRow());
		rightPane.AddChild(BuildPillBar());

		_scroll = new ScrollContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsVertical = SizeFlags.ExpandFill,
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		rightPane.AddChild(_scroll);

		// Explicit floor behind the grid so it matches the editor background, not a black void.
		_scroll.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(floor));

		var gridHost = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		gridHost.AddThemeConstantOverride("margin_left", 6);
		gridHost.AddThemeConstantOverride("margin_right", 6);
		gridHost.AddThemeConstantOverride("margin_top", 6);
		gridHost.AddThemeConstantOverride("margin_bottom", 6);
		_scroll.AddChild(gridHost);

		_tileGrid = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_tileGrid.AddThemeConstantOverride("h_separation", 8);
		_tileGrid.AddThemeConstantOverride("v_separation", 8);
		gridHost.AddChild(_tileGrid);

		_listGrid = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Visible = false };
		_listGrid.AddThemeConstantOverride("separation", 3);
		gridHost.AddChild(_listGrid);

		_grid = _tileGrid;

		rightPane.AddChild(BuildDivider());
		rightPane.AddChild(BuildStatusStrip());
	}

	private Control BuildDivider()
	{
		var line = new Panel { CustomMinimumSize = new Vector2(0, 1) };
		line.AddThemeStyleboxOverride("panel", AssetBrowserTheme.Flat(AssetBrowserTheme.Border));
		return line;
	}

	private void LoadSettings()
	{
		var config = new ConfigFile();
		if (config.Load(SettingsPath) != Error.Ok)
		{
			return;
		}
		_assetFolder = config.GetValue("browser", "asset_folder", _assetFolder).AsString();
		if (!DirAccess.DirExistsAbsolute(ProjectSettings.GlobalizePath(_assetFolder)))
		{
			_assetFolder = AssetCachePaths.Root;
		}
		_rootFolder = config.GetValue("browser", "root_folder", _assetFolder).AsString();
		if (!DirAccess.DirExistsAbsolute(ProjectSettings.GlobalizePath(_rootFolder)))
		{
			_rootFolder = _assetFolder;
		}
		_tileSize = (float)config.GetValue("browser", "tile_size", TileDefault).AsDouble();
		_viewMode = (ViewMode)config.GetValue("browser", "view_mode", (int)ViewMode.Tiles).AsInt32();
		_showFolders = config.GetValue("browser", "show_folders", true).AsBool();
		_showTypeLabels = config.GetValue("browser", "show_type_labels", true).AsBool();
		_favorites.Clear();
		_favorites.AddRange(config.GetValue("library", "favorites", new string[0]).AsStringArray());
		_recent.Clear();
		_recent.AddRange(config.GetValue("library", "recent", new string[0]).AsStringArray());
		_collections.Clear();
		var stored = config.GetValue("library", "collections", new Godot.Collections.Dictionary()).AsGodotDictionary();
		foreach (Variant key in stored.Keys)
		{
			var list = new List<string>();
			list.AddRange(stored[key].AsStringArray());
			_collections[key.AsString()] = list;
		}
	}

	private void SaveSettings()
	{
		var config = new ConfigFile();
		config.Load(SettingsPath);
		config.SetValue("browser", "asset_folder", _assetFolder);
		config.SetValue("browser", "root_folder", _rootFolder);
		config.SetValue("browser", "tile_size", _tileSize);
		config.SetValue("browser", "view_mode", (int)_viewMode);
		config.SetValue("browser", "show_folders", _showFolders);
		config.SetValue("browser", "show_type_labels", _showTypeLabels);
		config.SetValue("library", "favorites", _favorites.ToArray());
		config.SetValue("library", "recent", _recent.ToArray());
		var stored = new Godot.Collections.Dictionary();
		foreach (KeyValuePair<string, List<string>> pair in _collections)
		{
			stored[pair.Key] = pair.Value.ToArray();
		}
		config.SetValue("library", "collections", stored);
		config.Save(SettingsPath);
	}

	private Texture2D ResolveFolderIcon(string folderPath)
	{
		return _folderIcons.Resolve(folderPath, () => ThumbIcon("FolderBigThumb", "FolderMediumThumb", "Folder"));
	}

	private void ClearCache()
	{
		AssetThumbnailLoader.ClearCache();
		RefreshView();
	}

	// Invariant: a library view wins over type-filter results, which win over the folder view.
	private void RefreshView()
	{
		if (_libraryFilter != "all")
		{
			ShowLibraryView();
		}
		else if (_activeFilters.Count > 0)
		{
			EnterFilterMode();
		}
		else
		{
			ScanFolder();
		}
	}

	private void RefreshLibraryView()
	{
		if (_libraryFilter == "all")
		{
			ApplyFilter();
		}
		else
		{
			RefreshView();
		}
	}

	private List<string>? LibraryPaths()
	{
		return _libraryFilter switch
		{
			"favorites" => _favorites,
			"recent" => _recent,
			"collection" => _collections.TryGetValue(_activeCollection, out var paths) ? paths : new List<string>(),
			_ => null,
		};
	}

	private AssetViewCriteria CurrentCriteria()
	{
		List<string>? library = LibraryPaths();
		return new AssetViewCriteria(
			_search != null ? _search.Text.ToLowerInvariant() : "",
			_activeFilters,
			library == null ? null : new HashSet<string>(library));
	}

	private void OnSearchChanged()
	{
		if (_activeFilters.Count > 0 && _libraryFilter == "all" && _indexedRoot == _rootFolder)
		{
			ShowFilterResults();
		}
		else
		{
			ApplyFilter();
		}
	}

	private void ShowLibraryView()
	{
		ResetGrid();
		foreach (string path in LibraryPaths()!.Distinct())
		{
			if (!Godot.FileAccess.FileExists(path))
			{
				_libraryMissing++;
				continue;
			}
			AddAssetCard(path);
		}
		RebuildChips();
		ApplyFilter();
	}

	private void ResetGrid()
	{
		_selected.Clear();
		_cards.Clear();
		_libraryMissing = 0;
		_thumbs.Reset();

		bool tiles = _viewMode == ViewMode.Tiles;
		_grid = tiles ? _tileGrid : _listGrid;
		_tileGrid.Visible = tiles;
		_listGrid.Visible = !tiles;

		foreach (Node child in _tileGrid.GetChildren())
		{
			child.QueueFree();
		}
		foreach (Node child in _listGrid.GetChildren())
		{
			child.QueueFree();
		}
	}

	private void ScanFolder()
	{
		ResetGrid();
		foreach (string dir in CollectSubfolders(_assetFolder))
		{
			AddFolderCard(dir);
		}
		foreach (string scene in CollectScenes(_assetFolder))
		{
			AddAssetCard(scene);
		}
		RebuildChips();
		ApplyFilter();
	}

	private void EnterFilterMode()
	{
		RebuildChips();
		if (_indexedRoot != _rootFolder)
		{
			if (!_indexing)
			{
				StartRecursiveScan(_rootFolder);
			}
			return;
		}
		ShowFilterResults();
	}

	private void ShowFilterResults()
	{
		ResetGrid();
		(List<string> shown, int matches) = AssetViewFilter.Select(_index, CurrentCriteria(), MaxFilterResults);
		foreach (string path in shown)
		{
			AddAssetCard(path);
		}
		RebuildChips();
		ApplyFilter();
		if (_statusStrip != null)
		{
			_statusStrip.Text = matches > shown.Count
				? $"{shown.Count} of {matches} matches shown (recursive)"
				: $"{matches} matches (recursive)";
		}
	}

	private static List<string> CollectSubfolders(string folder)
	{
		var result = new List<string>();
		foreach (string dir in DirAccess.GetDirectoriesAt(folder))
		{
			if (!dir.StartsWith("."))
			{
				result.Add(folder.PathJoin(dir));
			}
		}
		result.Sort();
		return result;
	}

	private static List<string> CollectScenes(string folder)
	{
		var scenes = AssetKinds.BrowsableIn(DirAccess.GetFilesAt(folder)).Select(f => folder.PathJoin(f)).ToList();
		scenes.Sort();
		return scenes;
	}

	private void AddFolderCard(string path)
	{
		var card = new AssetCard(path, true);
		Texture2D icon = ResolveFolderIcon(path);
		if (_viewMode == ViewMode.Tiles)
		{
			card.ConfigureTile(path.GetFile(), "folder", "", icon, _tileSize);
		}
		else
		{
			card.ConfigureRow(path.GetFile(), "folder", "", icon, false);
		}
		card.SetTypeLabelVisible(_showTypeLabels);
		card.Clicked += mods => SelectCard(card, mods);
		card.DoubleClicked += () => NavigateTo(path);
		_grid.AddChild(card);
		_cards.Add(card);
	}

	private void AddAssetCard(string path)
	{
		var card = new AssetCard(path, false);
		string typeText = AssetResourceTypeReader.TypeText(path);
		if (_viewMode == ViewMode.Tiles)
		{
			card.ConfigureTile(path.GetFile().GetBaseName(), typeText, typeText, Icon("PackedScene"), _tileSize);
		}
		else
		{
			card.ConfigureRow(path.GetFile().GetBaseName(), typeText, typeText, Icon("PackedScene"), _viewMode == ViewMode.Columns);
		}
		card.SetTypeLabelVisible(_showTypeLabels);
		card.Clicked += mods => SelectCard(card, mods);
		card.DoubleClicked += () => OpenAsset(card);
		card.RightClicked += pos => ShowCardMenu(card, pos);
		_grid.AddChild(card);
		_cards.Add(card);
	}

	private void SelectCard(AssetCard card, KeyModifierMask mods)
	{
		bool additive = mods.HasFlag(KeyModifierMask.MaskCtrl);
		if (!additive)
		{
			foreach (AssetCard c in _selected)
			{
				c.SetSelected(false);
			}
			_selected.Clear();
		}
		if (_selected.Contains(card))
		{
			_selected.Remove(card);
			card.SetSelected(false);
		}
		else
		{
			_selected.Add(card);
			card.SetSelected(true);
			if (!card.IsFolder)
			{
				AddRecent(card.ScenePath);
			}
		}
		UpdateStatus();
	}

	private List<string> SelectedPaths()
	{
		return _selected.Where(c => !c.IsFolder && c.Visible).Select(c => c.ScenePath).ToList();
	}

	private void OpenAsset(AssetCard card)
	{
		string path = card.ScenePath;
		switch (AssetKinds.OpenKindFor(path.GetExtension(), card.TypeKey ?? ""))
		{
			case AssetOpenKind.Scene:
				OpenStagedSceneInEditor(path);
				break;
			case AssetOpenKind.Script:
				if (ResourceLoader.Load(path) is Script script)
				{
					EditorInterface.Singleton.EditScript(script);
				}
				else
				{
					GD.PushError($"Asset Browser: cannot open '{path}' as a script.");
				}
				break;
			default:
				Resource resource = ResourceLoader.Load(path);
				if (resource != null)
				{
					EditorInterface.Singleton.EditResource(resource);
				}
				else
				{
					GD.PushError($"Asset Browser: cannot open '{path}': the resource did not load.");
				}
				break;
		}
	}

	private void ShowCardMenu(AssetCard card, Vector2 globalPos)
	{
		var menu = new PopupMenu();
		bool fav = _favorites.Contains(card.ScenePath);
		menu.AddItem(fav ? "Remove Favorite" : "Add Favorite", 0);
		menu.AddItem("Open", 1);
		if (_collections.Count > 0 && !string.IsNullOrEmpty(_activeCollection))
		{
			menu.AddItem("Add to \"" + _activeCollection + "\"", 2);
			menu.AddItem("Remove from \"" + _activeCollection + "\"", 3);
		}
		AddChild(menu);
		menu.IdPressed += id =>
		{
			switch ((int)id)
			{
				case 0:
					ToggleFavorite(card.ScenePath);
					break;
				case 1:
					OpenAsset(card);
					break;
				case 2:
					AddToCollection(_activeCollection, card.ScenePath);
					break;
				case 3:
					RemoveFromCollection(_activeCollection, card.ScenePath);
					break;
			}
			menu.QueueFree();
		};
		menu.Position = (Vector2I)globalPos;
		menu.Popup();
	}

	private void OpenStagedSceneInEditor(string scenePath)
	{
		try
		{
			AssetCachePaths.OpenSceneInEditor(scenePath);
			if (_statusStrip != null)
				_statusStrip.Text = "Opened staged copy - edits are not written back to the cache.";
		}
		catch (Exception ex)
		{
			if (_statusStrip != null)
				_statusStrip.Text = $"FAILED: {ex.Message}";
			GD.PrintErr($"Asset Browser open scene: {ex}");
		}
	}

	private void ApplyFilter()
	{
		AssetViewCriteria criteria = CurrentCriteria();
		foreach (AssetCard card in _cards)
		{
			bool visible;
			if (card.IsFolder)
			{
				visible = _showFolders && _libraryFilter == "all" && criteria.Query.Length == 0;
			}
			else
			{
				visible = AssetViewFilter.Matches(card.ScenePath, CategoryForCard(card), criteria);
			}
			card.Visible = visible;
		}
		DeselectHidden();
		UpdateStatus();
		_thumbs.ScheduleVisible();
	}

	private void DeselectHidden()
	{
		for (int i = _selected.Count - 1; i >= 0; i--)
		{
			if (!_selected[i].Visible)
			{
				_selected[i].SetSelected(false);
				_selected.RemoveAt(i);
			}
		}
	}

	private void OnSizeChanged(double value)
	{
		_tileSize = (float)value;
		foreach (AssetCard card in _cards)
		{
			card.SetTileSize(_tileSize);
		}
		SaveSettings();
	}

	private void StartRecursiveScan(string root)
	{
		_indexing = true;
		_scanRoot = root;
		int generation = _scanGeneration;
		if (_statusStrip != null)
		{
			_statusStrip.Text = "Scanning library...";
		}

		string absRoot = ProjectSettings.GlobalizePath(root);

		System.Threading.Tasks.Task.Run(() =>
		{
			AssetIndexResult result = AssetIndexScanner.Scan(absRoot, AssetCachePaths.Localize);
			Callable.From(() => FinishRecursiveScan(result, root, generation)).CallDeferred();
		});
	}

	private void FinishRecursiveScan(AssetIndexResult result, string root, int generation)
	{
		if (!IsInstanceValid(this))
		{
			return;
		}
		_indexing = false;
		if (generation != _scanGeneration)
		{
			if (_activeFilters.Count > 0 && _libraryFilter == "all")
			{
				StartRecursiveScan(_rootFolder);
			}
			return;
		}
		if (result.Error != null)
		{
			GD.PrintErr($"Asset Browser recursive scan failed: {result.Error}");
			if (_statusStrip != null)
			{
				_statusStrip.Text = "Library scan failed: " + result.Error;
			}
			return;
		}
		_index.Clear();
		_index.AddRange(result.Items);
		_indexedRoot = root;
		if (_activeFilters.Count == 0 || _libraryFilter != "all")
		{
			return;
		}
		if (root != _rootFolder)
		{
			StartRecursiveScan(_rootFolder);
			return;
		}
		ShowFilterResults();
	}

	private void InvalidateIndex()
	{
		_scanGeneration++;
		_indexedRoot = null;
		_index.Clear();
	}
}
#endif
