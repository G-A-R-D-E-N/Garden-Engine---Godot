using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Net.Steam;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Mcm;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Mods;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.Credits;
using OpenCommonwealth.UI.MainMenu;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Mods;
using OpenCommonwealth.UI.Multiplayer;
using OpenCommonwealth.UI.Service;
using OpenCommonwealth.UI.Settings;
using OpenCommonwealth.UI.Swf;
using MainMenuView = OpenCommonwealth.UI.MainMenu.MainMenu;

namespace OpenCommonwealth.UI.Bootstrap;

public partial class TitleScreenHost : Control
{
    internal const string ModuleOriginId = "ge:opencw:titlescreen:6b8f0d32";
    private const string WindowTitle = "Fallout 4: Godot";

    [Export(PropertyHint.File, "*.tscn")]
    public string LoadGameScene { get; set; } = "res://scenes/play/play_cell.tscn";

    private GameUI _ui = null!;
    private MenuAudio? _audio;
    public MainMenuBackdrop Backdrop { get; private set; } = null!;
    private readonly DiskSaveSource _saves = new();
    private readonly TitleSceneLauncher _launcher = new();
    private SettingsPageModel _settingsPage = null!;
    private SettingsModel _settingsModel = null!;
    private SettingsApplier? _settingsApplier;
    private MainMenuModel _menuModel = null!;
    private MainMenuView? _mainMenu;
    private ServiceMenuLauncher? _services;
    private ShaderWarmupOverlay? _warmup;
    private PanelContainer? _legacyMcmBanner;
    private bool _leaving;
    private bool _legacyMcmNoticeShown;
    private bool _mediaAllowed;
    private static bool? s_mediaAllowed;
    private static bool s_bootIntroTaken;
    private static Task? s_settingsRead;
    private Task? _settingsRead;
    private Task? _lateSettingsRead;
    private SettingsMenu? _openedSettings;
    private double _settingsWait;
    private CanvasLayer? _multiplayerLayer;
    private Button? _multiplayerButton;
    private MultiplayerMenuPanel? _multiplayerPanel;
    private bool _startupLobbyChecked;

    public MultiplayerMenuPanel? MultiplayerPanel => _multiplayerPanel;

    public override void _Ready()
    {
        TitleSceneLauncher.EnsureSceneChangedHook(GetTree());
        NetSessionController.CoOpSceneChangeRequested += OnCoOpSceneChangeRequested;
        DisplayServer.WindowSetTitle(WindowTitle);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        GameSettings.Load();

        var store = new DiskFileStore();
        var settings = new SettingsModel(DefaultSettingDefs.All, store);
        _settingsModel = settings;
        var keys = new KeyBindingModel(DefaultBindableActions.All, store);
        _settingsPage = new SettingsPageModel(settings, keys);
        _ui = new GameUI { Name = "GameUI", Layer = 5, LoadHudArt = false };
        AddChild(_ui);
        _ui.Hud.Visible = false;
        _settingsApplier = new SettingsApplier(settings, GetTree(), _ui);

        _mediaAllowed = s_mediaAllowed ??= MediaAllowedAtBoot();
        if (_mediaAllowed && OpenCommonwealth.Services.Ui.Records.EngineSettingDefaults.NeedsGame)
        {
            _settingsRead = ReadSettings();
            ProcessMode = ProcessModeEnum.Always;
        }
        else
            EnterTitle();
    }

    private void EnterTitle()
    {
        if (!TryPlayBootIntro())
            OpenTitle();
    }

    private static Task ReadSettings()
    {
        if (s_settingsRead is { IsCompleted: false } pending) return pending;
        var cacheRoot = ProjectSettings.GlobalizePath(AssetCachePaths.Root);
        return s_settingsRead = Task.Factory.StartNew(
            () => GameLoader.EnsureEngineSettings(SettingRoots(cacheRoot)),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private void FinishSettingsRead(Task read, double delta)
    {
        _settingsWait += Math.Max(delta, 0.0);
        if (!read.IsCompleted && _settingsWait < IntroVideoPlayer.DecodeStallTimeoutSeconds) return;
        _settingsRead = null;
        ProcessMode = ProcessModeEnum.Inherit;
        if (!read.IsCompleted)
        {
            GD.PushWarning($"[Title] the game settings were not read within {_settingsWait:0.0}s; opening the title without them");
            _lateSettingsRead = read;
        }
        else
        {
            ApplySettingsRead(read);
        }
        EnterTitle();
    }

    private void ApplySettingsRead(Task read)
    {
        if (read.Exception is { } failure)
            WarnSettingsFailure(failure.GetBaseException());
        _settingsApplier?.SeedFromGame();
        if (_openedSettings is not null && IsInstanceValid(_openedSettings))
            _openedSettings.RefreshRows();
    }

    private static void WarnSettingsFailure(Exception ex) =>
        GD.PushWarning($"[Title] looking up the game settings for the intro video and menu music failed: {ex.GetType().Name}: {ex.Message}");

    private static bool MediaAllowedAtBoot()
    {
        var display = DisplayServer.GetName();
        return BootMedia.MayPlay(LauncherBootGatePolicy.Validate(OS.GetEnvironment, Engine.IsEditorHint(), display).Allowed, display);
    }

    private static IEnumerable<string> SettingRoots(string cacheRoot)
    {
        if (ConvertSourceFile.Read(cacheRoot) is { DataFolder.Length: > 0 } source)
            yield return source.DataFolder;
        if (ToolPaths.Fallout4Root() is { } root)
            yield return System.IO.Path.Combine(root, "Data");
    }

    private static NewGameIntroRequest? FindBootIntro()
    {
        var first = !s_bootIntroTaken;
        s_bootIntroTaken = true;
        try
        {
            if (!first || BootMedia.IntroVideo() is not { } setting) return null;
            var media = NewGameRuntimeService.LocateScriptVideo(setting);
            if (media.VideoPath is not null)
                return new NewGameIntroRequest(media.VideoPath, media.LibraryPath, NewGameRuntimeService.BinkDecoderFactory);
            GD.PushWarning($"[Title] the video '{setting}' named by {BootMedia.IntroSetting} was not found");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            WarnSettingsFailure(ex);
        }
        return null;
    }

    private bool TryPlayBootIntro()
    {
        if (!_mediaAllowed || FindBootIntro() is not { } request) return false;
        var player = new IntroVideoPlayer
        {
            Name = "BootIntroVideoPlayer",
            Hold = new MovieGameHold(GetTree(), true, true),
            OpenInBackground = true,
        };
        AddChild(player);
        player.Start(request, OnBootIntroFinished);
        return true;
    }

    private void OnBootIntroFinished()
    {
        if (IsInstanceValid(this) && IsInsideTree())
            OpenTitle();
    }

    private void OpenTitle()
    {
        var backdrop = new MainMenuBackdrop { Name = "MainMenuBackdrop" };
        AddChild(backdrop);
        MoveChild(backdrop, 0);
        Backdrop = backdrop;
        _audio = new MenuAudio { Name = "MenuAudio", ProcessMode = ProcessModeEnum.Always, MusicAllowed = _mediaAllowed };
        AddChild(_audio);
        _ui.Menus.Layouts = MenuLayoutLoader.Load();

        _services = new ServiceMenuLauncher(_ui, RuntimeServiceBackends.Create(), inGame: false);
        _menuModel = new MainMenuModel(_saves, extrasLabel: null, showCredits: true, showMods: true);
        var menu = new MainMenuView(_ui, _menuModel, "GARDEN ENGINE", new TitleCredits());
        _mainMenu = menu;
        menu.Chosen += OnChosen;
        if (!_ui.OpenMenu(menu))
        {
            menu.Free();
            _mainMenu = null;
            GD.PrintErr("[Title] the main menu did not open");
            ShowFailure("The main menu could not be opened. Please restart the game.");
        }

        _warmup = new ShaderWarmupOverlay { Name = "ShaderWarmupOverlay" };
        AddChild(_warmup);
        MountMultiplayerOverlay();
        if (_mainMenu is not null && IsInstanceValid(_mainMenu) && _warmup.IsWarming)
        {
            _mainMenu.SetInteractionBlocked(true, "COMPILING SHADERS FOR YOUR GPU. MENU UNLOCKS WHEN FINISHED, OR CLICK SKIP.");
            _warmup.Finished += OnWarmupFinished;
            if (_multiplayerButton is not null)
                _multiplayerButton.Disabled = true;
        }
        else
        {
            NewGamePreloadSession.PreloadRecords();
            CheckStartupSteamLobbyArg();
            ShowLegacyMcmNoticeIfNeeded();
        }
    }

    public override void _Process(double delta)
    {
        if (_settingsRead is { } read)
        {
            FinishSettingsRead(read, delta);
            return;
        }
        if (_lateSettingsRead is { IsCompleted: true } late)
        {
            _lateSettingsRead = null;
            ApplySettingsRead(late);
        }
        if (!_leaving && _warmup is not { IsWarming: true })
            NewGamePreloadSession.Pump();
    }

    private void OnWarmupFinished()
    {
        if (_mainMenu is not null && IsInstanceValid(_mainMenu))
            _mainMenu.SetInteractionBlocked(false);
        if (_multiplayerButton is not null && IsInstanceValid(_multiplayerButton))
            _multiplayerButton.Disabled = false;
        if (!_leaving)
        {
            NewGamePreloadSession.PreloadRecords();
            CheckStartupSteamLobbyArg();
            ShowLegacyMcmNoticeIfNeeded();
        }
    }

    public void ToggleMultiplayerMenu()
    {
        if (_leaving || _warmup is { IsWarming: true } || _multiplayerPanel is null || !IsInstanceValid(_multiplayerPanel))
            return;
        if (_multiplayerPanel.Visible)
        {
            _multiplayerPanel.Visible = false;
            if (_multiplayerButton is not null && IsInstanceValid(_multiplayerButton))
                _multiplayerButton.Visible = true;
            if (_mainMenu is not null && IsInstanceValid(_mainMenu))
                _mainMenu.Visible = true;
            return;
        }
        if (_multiplayerButton is not null && IsInstanceValid(_multiplayerButton))
            _multiplayerButton.Visible = false;
        if (_mainMenu is not null && IsInstanceValid(_mainMenu))
            _mainMenu.Visible = false;
        _multiplayerPanel.OpenPanel(showHostTab: true);
    }

    private void MountMultiplayerOverlay()
    {
        if (_multiplayerLayer is not null && IsInstanceValid(_multiplayerLayer))
            return;

        _multiplayerLayer = new CanvasLayer
        {
            Name = "TitleMultiplayerLayer",
            Layer = 6,
        };
        AddChild(_multiplayerLayer);

        var button = new Button
        {
            Name = "TitleMultiplayerButton",
            Text = "MULTIPLAYER",
            FocusMode = FocusModeEnum.None,
            Alignment = HorizontalAlignment.Left,
            CustomMinimumSize = new Vector2(340f, 44f),
        };
        var menuFont = SwfStageView.FontFor("$MAIN_Font", true) ?? SwfStageView.FontFor("$MAIN_Font_Bold", true);
        if (menuFont is not null)
            button.AddThemeFontOverride("font", menuFont);
        button.AddThemeFontSizeOverride("font_size", 20);
        var normalStyle = GardenMenuTheme.MakeNavItemStyle(new Color(0.06f, 0.068f, 0.082f, 0.42f), GardenMenuTheme.AccentMuted, leftAccent: 2, marginH: 20, marginV: 10);
        var hoverStyle = GardenMenuTheme.MakeNavItemStyle(GardenMenuTheme.SurfaceRowSelected, GardenMenuTheme.Accent, leftAccent: 4, marginH: 20, marginV: 10);
        button.AddThemeStyleboxOverride("normal", normalStyle);
        button.AddThemeStyleboxOverride("hover", hoverStyle);
        button.AddThemeStyleboxOverride("pressed", hoverStyle);
        button.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        button.AddThemeColorOverride("font_hover_color", Colors.White);
        button.AnchorLeft = 0.06f;
        button.AnchorRight = 0.06f;
        button.AnchorTop = 0.78f;
        button.AnchorBottom = 0.78f;
        button.OffsetRight = 340f;
        button.OffsetBottom = 46f;
        button.Pressed += ToggleMultiplayerMenu;
        _multiplayerLayer.AddChild(button);
        _multiplayerButton = button;

        var panel = new MultiplayerMenuPanel
        {
            Visible = false,
        };
        panel.CloseRequested += () =>
        {
            if (_multiplayerButton is not null && IsInstanceValid(_multiplayerButton))
                _multiplayerButton.Visible = true;
            if (_mainMenu is not null && IsInstanceValid(_mainMenu))
                _mainMenu.Visible = true;
        };
        _multiplayerLayer.AddChild(panel);
        _multiplayerPanel = panel;
    }

    private void CheckStartupSteamLobbyArg()
    {
        if (_startupLobbyChecked || _leaving || !IsInsideTree() || _multiplayerPanel is null || !IsInstanceValid(_multiplayerPanel))
            return;
        _startupLobbyChecked = true;
        var args = new List<string>();
        args.AddRange(OS.GetCmdlineArgs());
        args.AddRange(OS.GetCmdlineUserArgs());
        if (SteamLobbyService.TryParseConnectLobbyArg(args, out var lobbyId) && lobbyId.IsValid)
        {
            _multiplayerPanel.JoinSteamLobbyDirect(lobbyId);
        }
    }

    private void ShowLegacyMcmNoticeIfNeeded()
    {
        if (_legacyMcmNoticeShown || !GameLoader.LegacyMcm.Detected)
            return;

        _legacyMcmNoticeShown = true;
        var guidance = string.IsNullOrWhiteSpace(GameLoader.LegacyMcm.UserGuidance)
            ? "Legacy MCM detected and suppressed. Garden Engine has a built-in Mod Configuration Menu — please disable the old MCM mod in your mod manager."
            : GameLoader.LegacyMcm.UserGuidance;

        if (_legacyMcmBanner is not null && IsInstanceValid(_legacyMcmBanner))
            return;

        var banner = new PanelContainer
        {
            Name = "LegacyMcmBanner",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        banner.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakeActionButtonStyle(
            new Color(0.18f, 0.14f, 0.05f, 0.94f),
            GardenMenuTheme.WarningGold,
            borderSize: 1,
            marginH: 16,
            marginV: 10));
        banner.AnchorLeft = 0.50f;
        banner.AnchorRight = 0.96f;
        banner.AnchorTop = 0.04f;
        banner.AnchorBottom = 0.04f;
        banner.OffsetLeft = 0f;
        banner.OffsetRight = 0f;
        banner.OffsetTop = 0f;
        banner.OffsetBottom = 0f;

        var label = new Label
        {
            Text = $"LEGACY MCM SUPPRESSED — {guidance}",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", 14);
        label.AddThemeColorOverride("font_color", GardenMenuTheme.WarningGold);
        banner.AddChild(label);

        AddChild(banner);
        _legacyMcmBanner = banner;
    }

    private void OnChosen(MainMenuAction action)
    {
        if (_leaving || _warmup is { IsWarming: true }) return;
        switch (action)
        {
            case MainMenuAction.NewGame:
                CancelWarmup();
                _launcher.StartNewGame(LaunchTarget(), LaunchCallbacks());
                break;
            case MainMenuAction.Continue:
                _menuModel.Refresh();
                if (_menuModel.LastSave is { } last && SaveResolution.IsLoadable(_saves, last.Id))
                {
                    CancelWarmup();
                    _launcher.StartLoad(LaunchTarget(), _saves, LoadGameScene, last.Id, LaunchCallbacks());
                }
                else
                {
                    GD.PushWarning("[Title] Continue was chosen but no loadable last save exists.");
                    _mainMenu?.Refresh();
                }
                break;
            case MainMenuAction.Load:
                OpenLoadMenu();
                break;
            case MainMenuAction.Settings:
            {
                var settings = _openedSettings = new SettingsMenu(_ui, _settingsPage);
                if (!_ui.OpenMenu(settings))
                {
                    settings.Free();
                    GD.PushWarning("[Title] the settings menu did not open");
                    ShowFailure("The settings menu could not be opened.");
                }
                break;
            }
            case MainMenuAction.Mods:
                OpenEngineModsMenu();
                break;
            case MainMenuAction.Extras:
            {
                if (_services is null || !_ui.OpenMenu(_services.NewHub()))
                {
                    GD.PushWarning("[Title] the mods menu did not open");
                    ShowFailure("The mods menu could not be opened.");
                }
                break;
            }
            case MainMenuAction.Quit:
                CancelWarmup();
                GetTree().Quit();
                break;
        }
    }

    private void OpenEngineModsMenu()
    {
        var userRoot = ProjectSettings.GlobalizePath("user://");
        var prefs = new EngineModsPrefStore(EngineModsBuiltins.DefaultPrefsPath(userRoot));
        var mcmPrefs = new McmUiPrefsStore(userRoot);
        var registry = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
        {
            Prefs = prefs,
            Settings = _settingsModel,
            McmPrefs = mcmPrefs,
            LegacyMcmDetected = GameLoader.LegacyMcm.Detected,
            LoadedPluginCount = GameLoader.PluginPaths.Count,
        });
        var model = new EngineModsMenuModel(registry, prefs);
        var quickLinks = new EngineModsQuickLinks
        {
            OpenLoadOrder = _services is null ? null : () => _services.OpenMods(),
            OpenServicesHub = _services is null ? null : () => _ui.OpenMenu(_services.NewHub()),
            OpenSettings = () =>
            {
                var settings = _openedSettings = new SettingsMenu(_ui, _settingsPage);
                if (!_ui.OpenMenu(settings))
                    settings.Free();
            },
        };
        var view = new EngineModsMenuView(_ui, model, quickLinks);
        if (!_ui.OpenMenu(view))
        {
            view.Free();
            GD.PushWarning("[Title] the mods menu did not open");
            ShowFailure("The mods menu could not be opened.");
        }
    }

    private void OpenLoadMenu()
    {
        var load = new LoadGameMenu(_ui, _saves, new FileFavouriteStore(ProjectSettings.GlobalizePath("user://save_favourites.txt")));
        load.SaveChosen += slot =>
        {
            if (_leaving) return;
            CancelWarmup();
            _launcher.StartLoad(LaunchTarget(), _saves, LoadGameScene, slot.Id, LaunchCallbacks());
        };
        if (!_ui.OpenMenu(load))
        {
            load.Free();
            GD.PushWarning("[Title] the load menu did not open");
            ShowFailure("The load menu could not be opened.");
        }
    }

    public override void _ExitTree()
    {
        NetSessionController.CoOpSceneChangeRequested -= OnCoOpSceneChangeRequested;
        CancelWarmup();
        if (!_leaving)
            NewGamePreloadSession.Clear();
        _settingsApplier?.Dispose();
        TitleSceneLauncher.ReleaseTrackedNewGameDestination(true);
    }

    private void OnCoOpSceneChangeRequested(string scenePath, string cellKey)
    {
        _ = cellKey;
        if (_leaving || string.IsNullOrWhiteSpace(scenePath) || !IsInsideTree())
        {
            return;
        }
        CancelWarmup();
        _leaving = true;
        var error = GetTree().ChangeSceneToFile(scenePath);
        if (error != Error.Ok)
        {
            _leaving = false;
            GD.PushWarning($"[Title] Co-Op scene transition failed for '{scenePath}': {error}");
            ShowFailure($"Unable to load Co-Op scene '{scenePath}' ({error}).");
        }
    }

    private void CancelWarmup()
    {
        if (_warmup is not null && IsInstanceValid(_warmup))
        {
            _warmup.Finished -= OnWarmupFinished;
            _warmup.CancelAndClose();
        }
        _warmup = null;
        OnWarmupFinished();
    }

    private TitleLaunchHost LaunchTarget() => new(this, Backdrop, _audio, _ui);

    private TitleLaunchCallbacks LaunchCallbacks() => new(() => _leaving = true, () => _leaving = false, ShowFailure);

    private void ShowFailure(string message)
    {
        var dialog = new AcceptDialog { DialogText = message, Title = "Unable to continue" };
        AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
