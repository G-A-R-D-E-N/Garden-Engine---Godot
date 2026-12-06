using Godot;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenu;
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
    private SettingsPageModel _settingsPage = null!;
    private SettingsApplier? _settingsApplier;
    private MainMenuModel _menuModel = null!;
    private NewGameRuntimeController? _newGame;
    private IntroVideoPlayer? _introPlayer;
    private bool _leaving;
    private static ulong s_newGameSceneChangeTreeId;
    private static readonly PendingSceneLease s_pendingNewGameDestination = new();

    public override void _Ready()
    {
        var tree = GetTree();
        if (s_newGameSceneChangeTreeId != tree.GetInstanceId())
        {
            tree.Connect(SceneTree.SignalName.SceneChanged, Callable.From(ReleaseOrphanedNewGameDestination));
            s_newGameSceneChangeTreeId = tree.GetInstanceId();
        }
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
        _ui = new GameUI { Name = "GameUI", Layer = 5 };
        AddChild(_ui);
        _ui.Hud.Visible = false;
        _settingsApplier = new SettingsApplier(settings, GetTree(), _ui);
        _audio = new MenuAudio { Name = "MenuAudio", ProcessMode = ProcessModeEnum.Always };
        AddChild(_audio);
        _ui.Menus.Layouts = MenuLayoutLoader.Load();

        _menuModel = new MainMenuModel(_saves, null, true);
        var menu = new MainMenuView(_ui, _menuModel, "GARDEN ENGINE", new TitleCredits());
        menu.Chosen += OnChosen;
        if (!_ui.OpenMenu(menu))
        {
            menu.Free();
            GD.PrintErr("[Title] the main menu did not open");
            ShowFailure("The main menu could not be opened. Please restart the game.");
        }
    }

    private void OnChosen(MainMenuAction action)
    {
        if (_leaving) return;
        switch (action)
        {
            case MainMenuAction.NewGame:
                StartNewGame();
                break;
            case MainMenuAction.Continue:
                if (_menuModel.LastSave is { } last)
                    StartLoad(last.Id);
                else
                    GD.PushWarning("[Title] Continue was chosen but no last save exists.");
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
                GetTree().Quit();
                break;
        }
    }

    private void OpenLoadMenu()
    {
        var load = new LoadGameMenu(_ui, _saves, new InMemoryFavouriteStore());
        load.SaveChosen += slot => StartLoad(slot.Id);
        if (!_ui.OpenMenu(load))
        {
            load.Free();
            GD.PushWarning("[Title] the load menu did not open");
            ShowFailure("The load menu could not be opened.");
        }
    }

    public override void _ExitTree()
    {
        _settingsApplier?.Dispose();
        ReleaseTrackedNewGameDestination(true);
    }

    private void StartNewGame()
    {
        if (s_pendingNewGameDestination.ChangeInFlight) return;
        _newGame ??= NewGameRuntimeService.CreateController(this, LaunchNewGameTarget, new GameSaveOrchestrator(), PlayIntroVideo,
            retirePreviousSession: () => PapyrusRuntime.RetireForNewGame(this));
        if (_newGame.IsBusy) return;
        _leaving = true;
        if (!_newGame.BeginNewGame())
            _leaving = false;
    }

    private void PlayIntroVideo(NewGameIntroRequest request, Action onFinished)
    {
        Backdrop?.StopLiveScene();
        Backdrop?.StopVideo();
        _audio?.StopMusic();
        _introPlayer?.QueueFree();
        var player = new IntroVideoPlayer { Name = "IntroVideoPlayer" };
        _introPlayer = player;
        AddChild(player);
        player.Start(request, () =>
        {
            if (ReferenceEquals(_introPlayer, player))
                _introPlayer = null;
            onFinished();
        });
    }

    private bool LaunchNewGameTarget(NewGameStartTarget target)
    {
        ReleaseTrackedNewGameDestination(false);
        var scene = ResourceLoader.Load<PackedScene>(target.ScenePath)?.Instantiate();
        if (scene == null)
        {
            GD.PrintErr($"[Title] could not load the new game scene {target.ScenePath}");
            ShowFailure("Could not start a new game. Please check the game files and try again.");
            _leaving = false;
            return false;
        }
        scene.Connect(Node.SignalName.TreeEntered, Callable.From(OnPendingNewGameDestinationEnteredTree), (uint)GodotObject.ConnectFlags.OneShot);
        if (GetTree().ChangeSceneToNode(scene) != Error.Ok)
        {
            scene.Free();
            GD.PrintErr($"[Title] could not change to the new game scene {target.ScenePath}");
            ShowFailure("Could not start a new game. Please check the game files and try again.");
            _leaving = false;
            return false;
        }
        s_pendingNewGameDestination.HandToEngine(scene.GetInstanceId());
        return true;
    }

    private static void OnPendingNewGameDestinationEnteredTree()
    {
        s_pendingNewGameDestination.AdoptThen(GameSaveService.ResetForNewGame);
    }

    private static void ReleaseOrphanedNewGameDestination()
    {
        if (!s_pendingNewGameDestination.IsArmed) return;
        Callable.From(SettleNewGameDestination).CallDeferred();
    }

    private static void SettleNewGameDestination()
    {
        s_pendingNewGameDestination.Settled();
        ReleaseTrackedNewGameDestination(false);
    }

    private static void ReleaseTrackedNewGameDestination(bool exitingTree)
    {
        if (!s_pendingNewGameDestination.IsArmed) return;
        var id = s_pendingNewGameDestination.PendingId;
        bool valid = GodotObject.IsInstanceIdValid(id);
        bool insideTree = valid && GodotObject.InstanceFromId(id) is Node pending && pending.IsInsideTree();
        var verdict = exitingTree
            ? s_pendingNewGameDestination.ReleaseOnExit(valid, insideTree)
            : s_pendingNewGameDestination.ReleaseOrphan(valid, insideTree);
        if (verdict != PendingSceneVerdict.Free) return;
        if (GodotObject.InstanceFromId(id) is Node orphan && GodotObject.IsInstanceValid(orphan) && !orphan.IsInsideTree()) orphan.QueueFree();
    }

    private void ShowFailure(string message)
    {
        var dialog = new AcceptDialog { DialogText = message, Title = "Unable to continue" };
        AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
    private void StartLoad(string slot)
    {
        if (!PlayCellMain.ArmTitleLoad(slot, GameSaveService.DefaultDirectory))
        {
            GD.PushWarning($"[Title] save {slot} has an invalid id and cannot be loaded");
            ShowFailure("That save cannot be loaded.");
            return;
        }
        _leaving = true;
        var save = _saves.List().FirstOrDefault(save => save.Id == slot);
        var scene = NewGameRuntimeService.ResolveLoadScene(save?.Location, LoadGameScene, save?.HostScene);
        if (GetTree().ChangeSceneToFile(scene) != Error.Ok)
        {
            PlayCellMain.ClearTitleLoad();
            GD.PushWarning($"[Title] could not change to {scene} to load save {slot}");
            ShowFailure("Could not load the save. Please check the game files and try again.");
            _leaving = false;
        }
    }
}
