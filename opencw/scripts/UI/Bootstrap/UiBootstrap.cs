using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.F4se;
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
using OpenCommonwealth.UI.Mcm;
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
    private WheelMenu? _wheelMenu;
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
        McmRuntimeCatalog.ConsoleCommandExecutor = null;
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
        if (!PlayerController.IsAnyCharGenCameraActive && !PlayerController.IsMirrorSequenceActive)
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
        else if (HandleSquadKey(input))
            GetViewport().SetInputAsHandled();
    }

    private bool HandleSquadKey(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false, MetaPressed: false } key)
            return false;
        if (UiGame?.Hud?.State is not { } hudState || PausedWithoutMenu() || UiGame.IsAnyMenuOpen)
            return false;
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        var wheel = hudState.SquadWheel;
        if (code == Key.Y && SquadRoster.Current.Config.Enabled && SquadRoster.Current.Config.TacticalWheelEnabled && SquadRoster.Current.Count > 0)
        {
            if (wheel.IsOpen)
            {
                SquadRuntime.ExecuteWheelOrder(wheel);
                wheel.Close();
            }
            else
            {
                wheel.Open();
            }
            return true;
        }
        if (wheel.IsOpen)
        {
            if (code == Key.Escape)
            {
                wheel.Close();
                return true;
            }
            if (code is Key.Left or Key.A or Key.Up or Key.W)
            {
                wheel.Step(-1);
                return true;
            }
            if (code is Key.Right or Key.D or Key.Down or Key.S)
            {
                wheel.Step(1);
                return true;
            }
            if (code is Key.Enter or Key.KpEnter or Key.E)
            {
                SquadRuntime.ExecuteWheelOrder(wheel);
                wheel.Close();
                return true;
            }
            if (code >= Key.Key1 && code <= Key.Key8)
            {
                wheel.SelectIndex((int)(code - Key.Key1));
                SquadRuntime.ExecuteWheelOrder(wheel);
                wheel.Close();
                return true;
            }
        }
        if (code == Key.K && SquadRoster.Current.Config.Enabled && SquadRoster.Current.Count > 1
            && _player?.PlayerNode is PlayerController pc && pc._interaction.PickAt(6f) is { } targetNode)
        {
            return SquadRuntime.TryQuickPromoteNearestOrTarget(targetNode);
        }
        return false;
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
        if (input is InputEventJoypadButton { Pressed: true } pad && FavouriteArmOf(pad.ButtonIndex) is { } arm)
            return _player?.PlayerNode is PlayerController { _interaction.Carried: null } && TryOpenFavouritesCross(arm);
        if (input is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false, MetaPressed: false } key)
            return false;
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code == (Key)FavouritesCrossModel.OpenKey)
            return !InputMap.GetActions().Any(action => key.IsAction(action)) && TryOpenFavouritesCross();
        if (FavouriteSlotOf(code) is { } slot)
            return QuickUseFavourite(slot);
        return false;
    }

    private static int? FavouriteArmOf(JoyButton button) => button switch
    {
        JoyButton.DpadLeft => 0,
        JoyButton.DpadRight => 1,
        JoyButton.DpadUp => 2,
        JoyButton.DpadDown => 3,
        _ => null,
    };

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

    internal bool TryOpenFavouritesCross(int? initialArm = null)
    {
        if (!HasPlayer() || _favouriteActions is null || UiGame.IsAnyMenuOpen || UiGame.IsModalOverlayOpen
            || UiGame.Loading.Model.IsVisible || GetTree()?.Paused == true
            || PlayerControlLock.Current.FavoritesDisabled || PlayerControlLock.Current.MenuDisabled)
            return false;
        if (_favouriteActions.OpenQuick(anotherModalOpen: false, treePaused: false) is not { } model)
            return false;
        if (initialArm is { } arm)
            model.Select(FavouritesCrossModel.SlotAt(arm, 1));
        return OpenFavouritesCross(model);
    }

    private bool OpenFavouritesCross(FavouritesCrossModel model)
    {
        if (model.Mode == CrossMode.Quick
            && (PlayerSettings?.AppliedValue(WheelMenuModel.SettingId).Flag ?? false))
        {
            return OpenWheelMenu(model);
        }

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

    private bool OpenWheelMenu(FavouritesCrossModel crossModel)
    {
        var entries = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
        for (int i = 0; i < entries.Length; i++)
            entries[i] = crossModel.Slot(i + 1);
        var wheelModel = new WheelMenuModel(WheelMenuModel.MaxSectorCount);
        wheelModel.Open(entries);
        wheelModel.Activated += OnWheelFavouriteUsed;
        wheelModel.Closed += OnWheelClosed;
        var wheel = new WheelMenu(wheelModel);
        if (UiGame.OpenMenu(wheel))
        {
            _wheelMenu = wheel;
            return true;
        }
        wheelModel.Activated -= OnWheelFavouriteUsed;
        wheelModel.Closed -= OnWheelClosed;
        wheel.QueueFree();
        return false;
    }

    private void OnWheelFavouriteUsed(int sector, FavoriteEntry entry) =>
        OnFavouriteUsed(sector + 1, entry);

    private void OnWheelClosed()
    {
        if (_wheelMenu is { } wheel)
        {
            wheel.Model.Activated -= OnWheelFavouriteUsed;
            wheel.Model.Closed -= OnWheelClosed;
            _wheelMenu = null;
        }
    }

    private bool QuickUseFavourite(int slot)
    {
        if (!HasPlayer() || _favouriteActions is null || UiGame.IsAnyMenuOpen || UiGame.IsModalOverlayOpen
            || UiGame.Loading.Model.IsVisible || GetTree()?.Paused == true
            || PlayerControlLock.Current.FavoritesDisabled)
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

    internal bool OpenConsole() => TryOpenConsoleMenu();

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
        return TryOpenConsoleMenu();
    }

    private bool TryOpenConsoleMenu()
    {
        if (!_built || UiGame is null || _consoleModel is null || UiGame.Loading.Model.IsVisible) return false;
        if (UiGame.IsAnyMenuOpen || UiGame.IsModalOverlayOpen || UiGame.Menus.IsOpen("console_menu")) return false;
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
        PlayerRumble.Attach(player.PlayerNode);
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
            PlayerWeaponRecords.WeaponInfoOf)
        {
            SecondaryThrowEnabled = () => ThrowHold.UserDelay() is not null,
            ObjectMods = PlayerWeaponRecords.ModRecords(),
            LoadedClipOf = (id, state) =>
                player.HudWeapons.WeaponKey is { } key
                && string.Equals(key, id, StringComparison.OrdinalIgnoreCase)
                && Equals(player.HudWeapons.Item, state)
                    ? player.HudWeapons.Clip
                    : 0,
        };
    }

    private void BuildGameUi()
    {
        if (_built)
            return;
        _built = true;
        var bundle = UiSessionAssembler.BuildSession(this, GetTree(), () => _player?.PlayerNode, () => _papyrusBridge, IsLootMenuOpen, OnTopChanged);
        UiGame = bundle.UiGame;
        UiGame.Menus.Stack.StackChanged += OnMenuStackChanged;
        PlayerSettings = bundle.PlayerSettings;
        SyncRawMouseInput();
        OpenCommonwealth.Core.Mods.FriendlyFirePolicy.Current.Enabled =
            PlayerSettings.AppliedValue(OpenCommonwealth.Core.Mods.FriendlyFirePolicy.SettingId).Flag;
        PlayerSettings.Applied += _ =>
        {
            SyncRawMouseInput();
            OpenCommonwealth.Core.Mods.FriendlyFirePolicy.Current.Enabled =
                PlayerSettings.AppliedValue(OpenCommonwealth.Core.Mods.FriendlyFirePolicy.SettingId).Flag;
        };
        PlayerKeys = bundle.PlayerKeys;
        Pause = bundle.Pause;
        Effects = bundle.Effects;
        _progression = bundle.Progression;
        var consoleHost = new GameConsoleHost(
            new LiveVitalsConsoleHost(
                new RuntimeConsoleHost(
                    new InMemoryConsoleHost(),
                    () => HudLiveDiagnostics.Read(UiGame),
                    debugControl: SetMasterDebugFromConsole,
                    carSpawner: SpawnCarFromConsole),
                () => HasPlayer() ? _player : null),
            new GameConsoleWorld(this));
        _consoleModel = new ConsoleModel(consoleHost)
        {
            ReadBatch = ConsoleBatchFile.Read,
        };
        McmRuntimeCatalog.ConsoleCommandExecutor = command =>
        {
            var result = consoleHost.Execute(command, _consoleModel.Target);
            foreach (var line in result.Lines)
                _consoleModel.Append(line.Severity, line.Text);
            return result.Lines.All(line => line.Severity != ConsoleSeverity.Error);
        };
        F4seConsoleBridge.Attach(
            commandExecutor: command =>
            {
                var result = consoleHost.Execute(command, _consoleModel.Target);
                foreach (var line in result.Lines)
                    _consoleModel.Append(line.Severity, line.Text);
                return string.Join("\n", result.Lines.Select(line => line.Text));
            },
            messagePrinter: message => _consoleModel.Append(ConsoleSeverity.Info, message),
            selectedReferenceGetter: () => _consoleModel.Target?.Name,
            selectedReferenceSetter: refKey =>
            {
                if (!string.IsNullOrWhiteSpace(refKey))
                    consoleHost.Execute($"prid {refKey}", _consoleModel.Target);
            });
        SupF4seNativePlugin.FileSandboxRoot = OpenCommonwealth.Services.GameLoader.GameDataFolder;
        LighthouseNativePlugin.PluginLoadedQuery = plugin =>
            OpenCommonwealth.Services.GameLoader.PluginPaths.Any(p =>
                string.Equals(System.IO.Path.GetFileName(p), plugin, StringComparison.OrdinalIgnoreCase));
        SetProcess(true);
        SetProcessInput(true);
        SetProcessUnhandledInput(true);
        _papyrusBridge.FlushWaiting(_built, UiGame);
    }

    private void SyncRawMouseInput()
    {
        var raw = PlayerSettings.AppliedValue(OpenCommonwealth.Core.Mods.RawMouseInputPolicy.RawInputSettingId).Flag;
        var ratio = (float)PlayerSettings.AppliedValue(OpenCommonwealth.Core.Mods.RawMouseInputPolicy.XyRatioSettingId).Number;
        OpenCommonwealth.Core.Mods.RawMouseInputPolicy.Current.Enabled = raw;
        OpenCommonwealth.Core.Mods.RawMouseInputPolicy.Current.VerticalSensitivityScale = ratio;
        Input.UseAccumulatedInput = !raw;
    }

    private (bool Applied, string Message) SpawnCarFromConsole(string? model)
    {
        if (!HasPlayer() || _player is null)
            return (false, "No active player in scene.");
        var playerNode = _player.PlayerNode;
        var parent = playerNode.GetParent() ?? GetTree()?.CurrentScene;
        if (parent is null)
            return (false, "No active scene parent to spawn vehicle.");
        var forward = -playerNode.GlobalBasis.Z;
        forward.Y = 0;
        if (forward.LengthSquared() < 1e-4f) forward = Vector3.Forward;
        forward = forward.Normalized();
        var spec = VehicleCatalog.ResolveByName(model);
        var forwardDist = spec.AmphibiousRocket
            ? 36f
            : spec.Domain switch
            {
                VehicleDomain.Airship => 48f,
                VehicleDomain.Plane => 22f,
                VehicleDomain.Vtol => 12f,
                VehicleDomain.Train => 12f,
                VehicleDomain.Bus or VehicleDomain.Tank => 9.5f,
                _ => 5.5f,
            };
        var heightOffset = spec.AmphibiousRocket
            ? 1.5f
            : spec.Domain switch
            {
                VehicleDomain.Airship => 24f,
                VehicleDomain.Plane => 8f,
                VehicleDomain.Vtol => 4.5f,
                _ => 0.8f,
            };
        var pos = playerNode.GlobalPosition + forward * forwardDist + Vector3.Up * heightOffset;
        var basis = Basis.LookingAt(forward, Vector3.Up);
        if (VehicleCatalog.IsFlightOrMarine(spec.Domain))
        {
            var craft = FlightVehicle.SpawnTestVehicle(parent, new Transform3D(basis, pos), spec);
            string verb = spec.Domain == VehicleDomain.Boat ? "pilot" : "fly";
            return (true, $"Spawned {craft.Spec.DisplayName}. Press [E] to {verb}.");
        }
        var car = DriveableVehicle.SpawnTestCar(parent, new Transform3D(basis, pos), spec);
        return (true, $"Spawned {car.Spec.DisplayName} ahead of player. Press [E] to drive.");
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
        SyncStackPresentation(current);
    }

    private void OnMenuStackChanged() => SyncStackPresentation(UiGame?.Menus.Stack.Top);

    private void SyncStackPresentation(IMenu? current)
    {
        if (!IsInsideTree() || GetTree() is not { } tree) return;
        var change = _modal.Update(UiGame.IsAnyMenuOpen, Input.MouseMode == Input.MouseModeEnum.Captured);
        var pausesWorld = UiGame.Menus.Stack.PausesGame;
        if (current is Vats.VatsMenu vats) pausesWorld = vats.PausesWorld;
        if (pausesWorld && UnpausedMenuPolicy.ShouldKeepWorldUnpaused(current?.Id, PlayerSettings))
            pausesWorld = false;
        if (change == ModalChange.Entered)
        {
            tree.Paused = pausesWorld || MovieGameHold.Active;
            _priorMouseMode = Input.MouseMode;
        }
        else if (change is ModalChange.Exited or ModalChange.ExitedRestoreCapture)
        {
            tree.Paused = MovieGameHold.Active;
            Input.MouseMode = _priorMouseMode;
        }
        else if (UiGame.IsAnyMenuOpen)
        {
            tree.Paused = pausesWorld || MovieGameHold.Active;
        }
        if (UiGame.IsAnyMenuOpen)
        {
            if (UiGame.Menus.Stack.CursorVisible)
                Input.MouseMode = Input.MouseModeEnum.Visible;
            else if (UiGame.Menus.Stack.CursorOwner is MenuView view)
                Input.MouseMode = view.MouseMode;
            else
                Input.MouseMode = _priorMouseMode;
        }
    }
}
