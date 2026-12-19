using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.Credits;
using OpenCommonwealth.UI.MainMenu;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Settings;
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
    private SettingsApplier? _settingsApplier;
    private MainMenuModel _menuModel = null!;
    private MainMenuView? _mainMenu;
    private ShaderWarmupOverlay? _warmup;
    private bool _leaving;

    public override void _Ready()
    {
        TitleSceneLauncher.EnsureSceneChangedHook(GetTree());
        DisplayServer.WindowSetTitle(WindowTitle);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        GameSettings.Load();

        var backdrop = new MainMenuBackdrop { Name = "MainMenuBackdrop" };
        AddChild(backdrop);
        Backdrop = backdrop;

        var store = new DiskFileStore();
        var settings = new SettingsModel(DefaultSettingDefs.All, store);
        var keys = new KeyBindingModel(DefaultBindableActions.All, store);
        _settingsPage = new SettingsPageModel(settings, keys);
        _ui = new GameUI { Name = "GameUI", Layer = 5, LoadHudArt = false };
        AddChild(_ui);
        _ui.Hud.Visible = false;
        _settingsApplier = new SettingsApplier(settings, GetTree(), _ui);
        _audio = new MenuAudio { Name = "MenuAudio", ProcessMode = ProcessModeEnum.Always };
        AddChild(_audio);
        _ui.Menus.Layouts = MenuLayoutLoader.Load();

        _menuModel = new MainMenuModel(_saves, null, true);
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
        if (_mainMenu is not null && IsInstanceValid(_mainMenu) && _warmup.IsWarming)
        {
            _mainMenu.SetInteractionBlocked(true, "COMPILING SHADERS FOR YOUR GPU. MENU UNLOCKS WHEN FINISHED, OR CLICK SKIP.");
            _warmup.Finished += OnWarmupFinished;
        }
        else
        {
            NewGamePreloadSession.PreloadRecords();
        }
    }

    public override void _Process(double delta)
    {
        if (!_leaving && _warmup is not { IsWarming: true })
            NewGamePreloadSession.Pump();
    }

    private void OnWarmupFinished()
    {
        if (_mainMenu is not null && IsInstanceValid(_mainMenu))
            _mainMenu.SetInteractionBlocked(false);
        if (!_leaving)
            NewGamePreloadSession.PreloadRecords();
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
                var settings = new SettingsMenu(_ui, _settingsPage);
                if (!_ui.OpenMenu(settings))
                {
                    settings.Free();
                    GD.PushWarning("[Title] the settings menu did not open");
                    ShowFailure("The settings menu could not be opened.");
                }
                break;
            }
            case MainMenuAction.Quit:
                CancelWarmup();
                GetTree().Quit();
                break;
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
        CancelWarmup();
        if (!_leaving)
            NewGamePreloadSession.Clear();
        _settingsApplier?.Dispose();
        TitleSceneLauncher.ReleaseTrackedNewGameDestination(true);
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
