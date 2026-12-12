using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.DevConsole;
using OpenCommonwealth.UI.Host;
using OpenCommonwealth.UI.Hud;
using OpenCommonwealth.UI.Menus;
using System;

namespace OpenCommonwealth.UI.Bootstrap;

public partial class UiBootstrap : Node
{
    public const string PauseInputAction = "ui_pause";
    public const string GalleryInputAction = "ui_gallery";
    public const string PipBoyInputAction = "ui_pipboy";
    public const string LooksMenuId = CharGenMenuCoordinator.LooksMenuId;
    public const string CharGenMenuId = CharGenMenuCoordinator.CharGenMenuId;
    public const string SpecialMenuId = CharGenMenuCoordinator.SpecialMenuId;

    private readonly ModalSession _modal = new();
    private readonly UiPapyrusBridge _papyrusBridge = new();
    private readonly CharGenMenuCoordinator _charGen;
    private UiRuntimeHostAdapter? _runtimeHost;
    private Input.MouseModeEnum _priorMouseMode;
    private bool _hasPauseAction;
    private bool _hasGalleryAction;
    private bool _hasPipBoyAction;
    private bool _built;
    private IUiPlayer? _player;
    private IDisposable? _progression;
    private ConsoleModel? _consoleModel;
    private ulong _consoleToggleStamp;

    public UiBootstrap()
    {
        _charGen = new CharGenMenuCoordinator(new CharGenHostCallbacks(
            IsHostReady: () => _built,
            IsInsideHostTree: IsInsideTree,
            Surface: () => UiGame,
            LivePlayer: () => HasPlayer() ? _player : null,
            AddOverlayChild: child => AddChild(child)));
    }

    public static UiBootstrap? Instance { get; private set; }

    public static bool OwnsEscape => Instance?._hasPauseAction == true;

    public GameSession? PapyrusSession => _papyrusBridge.Session;

    public ConsoleModel? DeveloperConsole => _consoleModel;

    public GameUI UiGame { get; private set; } = null!;

    public SettingsModel PlayerSettings { get; private set; } = null!;

    public KeyBindingModel PlayerKeys { get; private set; } = null!;

    public PauseMenuFlow Pause { get; private set; } = null!;

    public SettingsApplier Effects { get; private set; } = null!;

    public string PlayerName => _charGen.PlayerName;

    public string AppearancePreset => _charGen.AppearancePreset;

    public override void _Ready()
    {
        SetProcess(false);
        SetProcessInput(false);
        SetProcessUnhandledInput(false);
        if (!ShouldRun())
            return;
        Instance = this;
        _runtimeHost = UiBootstrapHooks.CreateRuntimeHost(this, _papyrusBridge, _charGen, () => _built, () => UiGame, () => Pause);
        PlayerUi.EnteredTree = Register;
        PlayerUi.EscapeOwned = () => OwnsEscape;
        PlayerUi.PipBoyOpenReader = () => Instance?.UiGame?.Menus.TopView is OpenCommonwealth.UI.PipBoy.PipBoyMenu;
        UiBootstrapHooks.InstallGlobalCallbacks(this, () => Instance?.UiGame);
        ProcessMode = ProcessModeEnum.Always;
        _hasPauseAction = InputMap.HasAction(PauseInputAction);
        _hasGalleryAction = InputMap.HasAction(GalleryInputAction);
        _hasPipBoyAction = InputMap.HasAction(PipBoyInputAction);
        if (!_hasPauseAction)
            GD.PushWarning($"[UI] input action '{PauseInputAction}' is missing from project.godot; the pause menu cannot open.");
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            CharGenMenuCoordinator.AttachHud(null);
            Instance = null;
        }
        if (UiRuntimeHost.Uninstall(_runtimeHost))
            _runtimeHost?.NotifyUninstalled();
        _papyrusBridge.Detach();
        _progression?.Dispose();
        Effects?.Dispose();
    }

    public static void Register(IUiPlayer player) => Instance?.OnPlayerEntered(player);

    public override void _Process(double delta)
    {
        if (_player is null)
            return;
        if (!IsInstanceValid(_player.PlayerNode) || !_player.PlayerNode.IsInsideTree())
            _player = null;
        else
            PlayerHudBinding.PushFrame(UiGame.Hud.State, _player, PlayerKeys);
    }

    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Quoteleft } && ToggleConsole())
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_hasPipBoyAction && input.IsActionPressed(PipBoyInputAction) && RouteOf(UiInputAction.PipBoy) == UiRoute.ClosePipBoy
            && Pause.ClosePipBoy())
            GetViewport().SetInputAsHandled();
    }

    public override void _UnhandledInput(InputEvent input)
    {
        UiInputAction? pressed = null;
        if (_hasPauseAction && input.IsActionPressed(PauseInputAction))
            pressed = UiInputAction.Pause;
        else if (_hasGalleryAction && input.IsActionPressed(GalleryInputAction))
            pressed = UiInputAction.Gallery;
        else if (_hasPipBoyAction && input.IsActionPressed(PipBoyInputAction))
            pressed = UiInputAction.PipBoy;
        if (pressed is { } action && DispatchEscape(action))
            GetViewport().SetInputAsHandled();
    }

    public bool ToggleConsole()
    {
        var stamp = Time.GetTicksMsec();
        if (stamp == _consoleToggleStamp) return true;
        _consoleToggleStamp = stamp;
        if (!_built || UiGame is null || _consoleModel is null || UiGame.Loading.Model.IsVisible) return false;
        if (UiGame.Menus.TopView is ConsoleMenu active && !UiGame.IsModalOverlayOpen)
        {
            active.HandleAction(MenuInputAction.Back);
            return true;
        }
        if (UiGame.IsAnyMenuOpen || UiGame.IsModalOverlayOpen) return false;
        return UiGame.OpenMenu(new ConsoleMenu(_consoleModel));
    }
    private UiRoute RouteOf(UiInputAction action) =>
        UiInputRouter.Route(action, Pause.Context(DisplayServer.GetName() == "headless", HasPlayer()));

    private bool DispatchEscape(UiInputAction action)
    {
        return RouteOf(action) switch
        {
            UiRoute.OpenPause => Pause.Open(),
            UiRoute.OpenGallery => Pause.OpenGallery(),
            UiRoute.OpenPipBoy => Pause.TryOpenPipBoy(),
            UiRoute.ClosePipBoy => Pause.ClosePipBoy(),
            _ => false,
        };
    }

    private bool HasPlayer() => _player is not null && IsInstanceValid(_player.PlayerNode) && _player.PlayerNode.IsInsideTree();

    private static bool ShouldRun()
    {
        if (DisplayServer.GetName() == "headless")
            return false;
        var args = OS.GetCmdlineUserArgs();
        return Array.IndexOf(args, "--nocapture") < 0 && Array.IndexOf(args, "--no-ui") < 0;
    }

    private void OnPlayerEntered(IUiPlayer player) =>
        Callable.From(() => Adopt(player)).CallDeferred();

    private void Adopt(IUiPlayer player)
    {
        if (!IsInstanceValid(player.PlayerNode) || !player.PlayerNode.IsInsideTree())
            return;
        BuildGameUi();
        Effects.Track(player);
        if (_player is not null && IsInstanceValid(_player.PlayerNode) && _player.PlayerNode.IsInsideTree())
            return;
        _player = player;
        PlayerHudBinding.AdoptPlayer(UiGame.Hud, player);
        Pause.Player = player;
    }

    private void BuildGameUi()
    {
        if (_built)
            return;
        _built = true;
        var bundle = UiSessionAssembler.BuildSession(this, GetTree(), () => _player?.PlayerNode, () => _papyrusBridge, IsLootMenuOpen, OnTopChanged);
        UiGame = bundle.UiGame;
        PlayerSettings = bundle.PlayerSettings;
        PlayerKeys = bundle.PlayerKeys;
        Pause = bundle.Pause;
        Effects = bundle.Effects;
        _progression = bundle.Progression;
        _consoleModel = new ConsoleModel(new GameConsoleHost(
            new RuntimeConsoleHost(
                new InMemoryConsoleHost(),
                () => HudLiveDiagnostics.Read(UiGame),
                debugControl: SetMasterDebugFromConsole),
            new GameConsoleWorld(this)))
        {
            ReadBatch = ConsoleBatchFile.Read,
        };
        SetProcess(true);
        SetProcessInput(true);
        SetProcessUnhandledInput(true);
        _papyrusBridge.FlushWaiting(_built, UiGame);
    }

    private static (bool Applied, string Message) SetMasterDebugFromConsole(bool? enable)
    {
        if (enable is { } on)
            GardenDiagnostics.SetMasterDebug(on);
        return (true, GardenDiagnostics.MasterDebugEnabled ? "Master debug: on" : "Master debug: off");
    }

    private bool IsLootMenuOpen() =>
        _player is not null && IsInstanceValid(_player.PlayerNode) && _player.PlayerNode.GetNodeOrNull<LootMenu>("LootMenu") is { IsOpen: true };

    private void OnTopChanged(IMenu? previous, IMenu? current)
    {
        var tree = GetTree();
        var change = _modal.Update(UiGame.IsAnyMenuOpen, Input.MouseMode == Input.MouseModeEnum.Captured);
        if (change == ModalChange.Entered)
        {
            tree.Paused = true;
            _priorMouseMode = Input.MouseMode;
        }
        else if (change is ModalChange.Exited or ModalChange.ExitedRestoreCapture)
        {
            tree.Paused = false;
            Input.MouseMode = _priorMouseMode;
        }
        if (current is MenuView view) Input.MouseMode = view.MouseMode;
    }
}
