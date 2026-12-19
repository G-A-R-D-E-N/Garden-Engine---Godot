using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI.Character;
using OpenCommonwealth.UI.DevConsole;
using OpenCommonwealth.UI.Host;
using OpenCommonwealth.UI.Hud;
using OpenCommonwealth.UI.Menus;
using System;
using System.Linq;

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
    private FavouriteActionService? _favouriteActions;
    private FavouritesCrossMenu? _favouritesMenu;
    private IDisposable? _progression;
    private ConsoleModel? _consoleModel;
    private ulong _consoleToggleStamp;
    private readonly PipBoyButton _pipBoyButton = new();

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
        PollPipBoyButton();
        if (_player is null)
            return;
        if (!IsInstanceValid(_player.PlayerNode) || !_player.PlayerNode.IsInsideTree())
        {
            _player = null;
            return;
        }
        if (PrewarSanctuary.IsLoadingOverlayVisible)
            return;
        UiGame.Hud.EnsureSwfArtLoaded();
        PlayerHudBinding.PushFrame(UiGame.Hud.State, _player, PlayerKeys);
    }

    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Quoteleft } && ToggleConsole())
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_hasPipBoyAction && HandlePipBoyButton(input))
        {
            GetViewport().SetInputAsHandled();
            return;
        }
        if (HandleFavouriteKey(input))
            GetViewport().SetInputAsHandled();
    }

    private bool HandlePipBoyButton(InputEvent input)
    {
        if (input is not InputEventKey { ShiftPressed: true } && input.IsActionPressed(PipBoyInputAction) && RouteOf(UiInputAction.PipBoy) == UiRoute.ClosePipBoy)
        {
            _pipBoyButton.Press(Time.GetTicksMsec(), holdable: false);
            return true;
        }
        if (!_pipBoyButton.IsDown || !input.IsAction(PipBoyInputAction))
            return false;
        if (input.IsActionReleased(PipBoyInputAction))
            ApplyPipBoyButton(_pipBoyButton.Release(Time.GetTicksMsec()));
        return true;
    }

    private void PollPipBoyButton()
    {
        if (!_pipBoyButton.IsDown)
            return;
        if (!Input.IsActionPressed(PipBoyInputAction) || PausedWithoutMenu())
            _pipBoyButton.Cancel();
        else
            ApplyPipBoyButton(_pipBoyButton.Poll(Time.GetTicksMsec()));
    }

    private void ApplyPipBoyButton(PipBoyButtonResult result)
    {
        if (result == PipBoyButtonResult.Tap && !PausedWithoutMenu())
            DispatchEscape(UiInputAction.PipBoy);
        else if (result == PipBoyButtonResult.Hold && RouteOf(UiInputAction.PipBoy) == UiRoute.OpenPipBoy
            && PauseMenuFlow.CanOpenPipBoy() && _player?.PlayerNode is PlayerController player)
            player.RequestFlashlightToggle();
    }

    private bool HandleFavouriteKey(InputEvent input)
    {
        if (input is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.DpadLeft })
            return _player?.PlayerNode is PlayerController { _interaction.Carried: null } && TryOpenFavouritesCross();
        if (input is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false, MetaPressed: false } key)
            return false;
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code == (Key)FavouritesCrossModel.OpenKey)
            return !InputMap.GetActions().Any(action => key.IsAction(action)) && TryOpenFavouritesCross();
        if (FavouriteSlotOf(code) is { } slot)
            return QuickUseFavourite(slot);
        return false;
    }

    public bool TryOpenAssignCross()
    {
        if (_favouriteActions is null || UiGame.Loading.Model.IsVisible)
            return false;
        if (_favouriteActions.OpenAssign(anotherModalOpen: false, treePaused: PausedWithoutMenu()) is not { } model)
            return false;
        return OpenFavouritesCross(model);
    }

    private bool PausedWithoutMenu() => GetTree()?.Paused == true && !UiGame.IsAnyMenuOpen;

    private static int? FavouriteSlotOf(Key code) => code switch
    {
        Key.Key1 => 1, Key.Key2 => 2, Key.Key3 => 3, Key.Key4 => 4, Key.Key5 => 5, Key.Key6 => 6,
        Key.Key7 => 7, Key.Key8 => 8, Key.Key9 => 9, Key.Key0 => 10, Key.Minus => 11, Key.Equal => 12,
        _ => null,
    };

    private bool TryOpenFavouritesCross()
    {
        if (!HasPlayer() || _favouriteActions is null || UiGame.IsAnyMenuOpen || UiGame.IsModalOverlayOpen
            || UiGame.Loading.Model.IsVisible || GetTree()?.Paused == true)
            return false;
        if (_favouriteActions.OpenQuick(anotherModalOpen: false, treePaused: false) is not { } model)
            return false;
        return OpenFavouritesCross(model);
    }

    private bool OpenFavouritesCross(FavouritesCrossModel model)
    {
        var menu = FavouritesCrossMenu.Create(model);
        model.Assigned += OnFavouriteAssigned;
        model.Used += OnFavouriteUsed;
        model.Closed += OnFavouritesClosed;
        UiGame.Hud.State.FavouritesCross.Open(model);
        if (UiGame.OpenMenu(menu))
        {
            _favouritesMenu = menu;
            return true;
        }
        model.Assigned -= OnFavouriteAssigned;
        model.Used -= OnFavouriteUsed;
        model.Closed -= OnFavouritesClosed;
        menu.QueueFree();
        return false;
    }

    private bool QuickUseFavourite(int slot)
    {
        if (!HasPlayer() || _favouriteActions is null || UiGame.IsAnyMenuOpen || UiGame.IsModalOverlayOpen
            || UiGame.Loading.Model.IsVisible || GetTree()?.Paused == true)
            return false;
        var result = _favouriteActions.QuickUse(slot);
        if (result.Done)
            return true;
        if (PlayerFavourites.Current.At(slot) is null)
        {
            GD.PushWarning($"[UI] favourite slot {slot} is empty.");
            return false;
        }
        UiGame.Hud.Toasts.Post(result.Message, ToastKind.Warning);
        GD.PushWarning($"[UI] favourite slot {slot} could not be used: {result.Message}");
        return true;
    }

    private void OnFavouriteAssigned(int slot)
    {
        if (_player is null || _favouriteActions is null)
            return;
        if (CurrentInventoryId() is not { } rowKey)
            return;
        _favouriteActions.AssignRowKey(slot, rowKey);
    }

    private void OnFavouriteUsed(int slot, FavoriteEntry entry)
    {
        if (_favouriteActions is null || _player is null)
            return;
        var result = _favouriteActions.QuickUse(slot);
        if (!result.Done)
            UiGame.Hud.Toasts.Post(result.Message, ToastKind.Warning);
    }

    private void OnFavouritesClosed()
    {
        if (_favouritesMenu is { } menu)
        {
            menu.Model?.Assigned -= OnFavouriteAssigned;
            menu.Model?.Used -= OnFavouriteUsed;
            menu.Model?.Closed -= OnFavouritesClosed;
            _favouritesMenu = null;
        }
    }

    private string? CurrentInventoryId()
    {
        foreach (var menu in UiGame.Menus.Stack.Menus)
        {
            if (menu is OpenCommonwealth.UI.PipBoy.PipBoyMenu pipBoy
                && pipBoy.Model.Tab == OpenCommonwealth.Services.Ui.PipBoy.PipBoyTab.Inventory)
                return pipBoy.Model.RememberedKey(OpenCommonwealth.Services.Ui.PipBoy.PipBoyTab.Inventory);
        }
        return null;
    }

    public override void _UnhandledInput(InputEvent input)
    {
        UiInputAction? pressed = null;
        if (_hasPauseAction && input.IsActionPressed(PauseInputAction))
            pressed = UiInputAction.Pause;
        else if (_hasGalleryAction && input.IsActionPressed(GalleryInputAction))
            pressed = UiInputAction.Gallery;
        else if (_hasPipBoyAction && input.IsActionPressed(PipBoyInputAction) && RouteOf(UiInputAction.PipBoy) == UiRoute.OpenPipBoy)
        {
            _pipBoyButton.Press(Time.GetTicksMsec(), holdable: true);
            GetViewport().SetInputAsHandled();
        }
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
        _favouriteActions = CreateFavouriteActions(player);
    }

    private FavouriteActionService? CreateFavouriteActions(IUiPlayer player)
    {
        if (UiRecordSources.Current() is not { } sources)
            return null;
        return new FavouriteActionService(
            PlayerFavourites.Current,
            PlayerItems.Current,
            sources.Items,
            sources.Records,
            () => player.HudEquipment,
            () => player.HudEquipBinding(sources),
            PlayerWeaponRecords.WeaponInfoOf);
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
            new LiveVitalsConsoleHost(
                new RuntimeConsoleHost(
                    new InMemoryConsoleHost(),
                    () => HudLiveDiagnostics.Read(UiGame),
                    debugControl: SetMasterDebugFromConsole),
                () => HasPlayer() ? _player : null),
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
        _pipBoyButton.Cancel();
        var tree = GetTree();
        var change = _modal.Update(UiGame.IsAnyMenuOpen, Input.MouseMode == Input.MouseModeEnum.Captured);
        if (change == ModalChange.Entered)
        {
            tree.Paused = true;
            _priorMouseMode = Input.MouseMode;
        }
        else if (change is ModalChange.Exited or ModalChange.ExitedRestoreCapture)
        {
            tree.Paused = MovieGameHold.Active;
            Input.MouseMode = _priorMouseMode;
        }
        if (current is MenuView view) Input.MouseMode = view.MouseMode;
        if (current is Vats.VatsMenu vats) tree.Paused = vats.PausesWorld;
        else if (previous is Vats.VatsMenu && current is not null) tree.Paused = true;
    }
}
