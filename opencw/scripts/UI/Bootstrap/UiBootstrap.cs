using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.Bridge;
using OpenCommonwealth.UI.Character;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Service;
using OpenCommonwealth.UI.Settings;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace OpenCommonwealth.UI.Bootstrap;

public partial class UiBootstrap : Node, ICharGenHost, IUiRuntimeHost
{
    public const string PauseInputAction = "ui_pause";
    public const string GalleryInputAction = "ui_gallery";
    public const string PipBoyInputAction = "ui_pipboy";
    public const string LooksMenuId = CharGenMenuCoordinator.LooksMenuId;
    public const string CharGenMenuId = CharGenMenuCoordinator.CharGenMenuId;
    public const string SpecialMenuId = CharGenMenuCoordinator.SpecialMenuId;

    private static readonly CharGenHudSuppression CharGenHud = new();
    private readonly ModalSession _modal = new();
    private readonly UiPapyrusBridge _papyrusBridge = new();
    private readonly CharGenMenuCoordinator _charGen;
    private Input.MouseModeEnum _priorMouseMode;
    private bool _hasPauseAction;
    private bool _hasGalleryAction;
    private bool _hasPipBoyAction;
    private bool _built;
    private PlayerController? _player;
    private LevelUpHost? _levelUp;
    private BrowseProgression? _progression;

    public UiBootstrap()
    {
        _charGen = new CharGenMenuCoordinator(this, CharGenHud);
    }

    public static UiBootstrap? Instance { get; private set; }

    public static bool OwnsEscape => Instance?._hasPauseAction == true;

    internal static void ApplyCharGenActive(bool active) => CharGenHud.SetInCharGen(active);

    internal static void ApplyCharGenHudMode(int mode) => CharGenHud.SetHudMode(mode);

    public GameSession? PapyrusSession => _papyrusBridge.Session;

    internal GameUiAttachment? PapyrusUi => _papyrusBridge.Attachment;

    public GameUI Ui { get; private set; } = null!;

    public SettingsModel PlayerSettings { get; private set; } = null!;

    public KeyBindingModel PlayerKeys { get; private set; } = null!;

    public PauseMenuFlow Pause { get; private set; } = null!;

    public SettingsApplier Effects { get; private set; } = null!;

    public string PlayerName => _charGen.PlayerName;

    public string AppearancePreset => _charGen.AppearancePreset;

    bool ICharGenHost.IsHostReady => _built;

    bool ICharGenHost.IsInsideHostTree => IsInsideTree();

    GameUI? ICharGenHost.Ui => Ui;

    PlayerController? ICharGenHost.LivePlayer => HasPlayer() ? _player : null;

    void ICharGenHost.AddOverlayChild(Node child) => AddChild(child);

    IUiService? IUiRuntimeHost.PapyrusUiService => PapyrusUi?.Service;

    bool IUiRuntimeHost.IsPapyrusAttached(GameSession? session) =>
        GodotObject.IsInstanceValid(this) && IsInsideTree() && PapyrusUi is not null && PapyrusSession == session;

    bool IUiRuntimeHost.OpenPipBoy() => Pause?.OpenPipBoy() ?? false;

    void IUiRuntimeHost.ResetPlaythrough() => Pause?.ResetPlaythrough();

    public override void _Ready()
    {
        SetProcess(false);
        SetProcessInput(false);
        SetProcessUnhandledInput(false);
        if (!ShouldRun())
            return;
        Instance = this;
        UiRuntimeHost.Current = this;
        PlayerController.EnteredTree = Register;
        PlayerController.EscapeOwned = () => OwnsEscape;
        PlayerController.HitLanded = () => Instance?.Ui?.Hud.State.Hit.Start();
        PlayCellMain.Warned = text => Instance?.Ui.Hud.Toasts.Post(text, ToastKind.Warning);
        ProcessMode = ProcessModeEnum.Always;
        Swf.SwfMovieSource.ReportArtFailure(this);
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
            CharGenHud.Attach(null);
            Instance = null;
        }
        if (ReferenceEquals(UiRuntimeHost.Current, this))
            UiRuntimeHost.Current = null;
        DetachPapyrus();
        _progression?.Dispose();
        Effects?.Dispose();
    }

    public static void Register(PlayerController player) => Instance?.OnPlayerEntered(player);

    public override void _Process(double delta)
    {
        if (_player is null)
            return;
        if (!IsInstanceValid(_player) || !_player.IsInsideTree())
            _player = null;
        else
        {
            PlayerHudBinding.Push(Ui.Hud.State, _player, PlayerKeys);
            PipBoyMapFeed.TrackRooms();
        }
    }

    public override void _Input(InputEvent input)
    {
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
        if (pressed is { } action && Dispatch(action))
            GetViewport().SetInputAsHandled();
    }

    public bool PlayScriptBink(BinkPlaybackRequest request, Action completed) =>
        _charGen.PlayScriptBink(request, completed);

    public bool OpenCharGen(Action<CharGenResult> completed) =>
        _charGen.OpenCharGen(completed);

    public bool OpenSpecialMenu(string? initialName, Action<SpecialAllocationResult> completed) =>
        _charGen.OpenSpecialMenu(initialName, completed);

    public bool OpenLooks(Action closed, LooksEdit edit = LooksEdit.BodyMod) =>
        _charGen.OpenLooks(closed, edit);

    public bool AttachPapyrus(GameSession session) =>
        _papyrusBridge.Attach(session, _built, Ui);

    public void DetachPapyrus() =>
        _papyrusBridge.Detach();

    public void DetachPapyrus(GameSession session) =>
        _papyrusBridge.Detach(session);

    private UiRoute RouteOf(UiInputAction action) =>
        UiInputRouter.Route(action, Pause.Context(DisplayServer.GetName() == "headless", HasPlayer()));

    private bool Dispatch(UiInputAction action)
    {
        return RouteOf(action) switch
        {
            UiRoute.OpenPause => Pause.Open(),
            UiRoute.OpenGallery => Pause.OpenGallery(),
            UiRoute.OpenPipBoy => !PlayHost.IsInputDisabled(PlayerControlMask.Menu)
                && !PlayHost.IsInputDisabled(PlayerControlMask.JournalTabs)
                && Pause.OpenPipBoy(),
            UiRoute.ClosePipBoy => Pause.ClosePipBoy(),
            _ => false,
        };
    }

    private bool HasPlayer() => _player is not null && IsInstanceValid(_player) && _player.IsInsideTree();

    private static bool ShouldRun()
    {
        if (DisplayServer.GetName() == "headless")
            return false;
        var args = OS.GetCmdlineUserArgs();
        return Array.IndexOf(args, "--nocapture") < 0 && Array.IndexOf(args, "--no-ui") < 0;
    }

    private void OnPlayerEntered(PlayerController player) =>
        Callable.From(() => Adopt(player)).CallDeferred();

    private void Adopt(PlayerController player)
    {
        if (!IsInstanceValid(player) || !player.IsInsideTree())
            return;
        Build();
        Effects.Track(player);
        if (_player is not null && IsInstanceValid(_player) && _player.IsInsideTree())
            return;
        _player = player;
        PlayerHudBinding.Configure(Ui.Hud.State, player);
        player.ActivationNoticed += text => Ui.Hud.Toasts.Post(text, ToastKind.Info);
        Ui.Hud.PowerArmorSource = player.PowerArmorSession;
        Ui.Hud.ScopeSource = player.ScopeSource;
        Pause.Player = player;
    }

    private void ImportTitleBindings()
    {
        if (!GameSettings.Loaded)
            return;
        var raw = new Dictionary<string, string>();
        foreach (var action in DefaultBindableActions.All)
        {
            string name = KeyBindingInputMap.ActionNameFor(action.Id);
            if (Array.Exists(GameSettings.BindableActions, b => b.Action == name) && GameSettings.ChangedBindingText(name) is { } text)
                raw[action.Id] = text;
        }
        PlayerKeys.ImportLegacyKeyboard(KeyBindingLegacy.Normalize(raw));
    }

    private void Build()
    {
        if (_built)
            return;
        _built = true;
        var store = new DiskFileStore();
        PlayerSettings = new SettingsModel(DefaultSettingDefs.All, store);
        PlayerKeys = new KeyBindingModel(DefaultBindableActions.All, store);
        ImportTitleBindings();
        Ui = new GameUI { Name = "GameUI", Layer = 5 };
        AddChild(Ui);
        CharGenHud.Attach(Ui.Hud.State);
        Ui.Menus.Layouts = MenuLayoutLoader.Load();
        Effects = new SettingsApplier(PlayerSettings, GetTree(), Ui);
        AddChild(new KeyBindingApplier(PlayerKeys) { Name = "KeyBindingApplier" });
        var page = new SettingsPageModel(PlayerSettings, PlayerKeys);
        ServiceMenuLauncher? services = null;
        var pauseHost = new UiPauseHostAdapter(() => _player, () => _papyrusBridge.Session, IsLootOpen, () => GetTree().Quit());
        Pause = new PauseMenuFlow(Ui, page, pauseHost, new InMemoryFavouriteStore(), OS.IsDebugBuild(), services);
        PlayerStatTracker.Install();
        _levelUp = new LevelUpHost(Ui, _progression = new BrowseProgression(new BrowseProgressionSource())) { Name = "LevelUpHost" };
        AddChild(_levelUp);
        Ui.Menus.Stack.TopChanged += OnTopChanged;
        SetProcess(true);
        SetProcessInput(true);
        SetProcessUnhandledInput(true);
        _papyrusBridge.FlushWaiting(_built, Ui);
    }

    private bool IsLootOpen() =>
        _player is not null && IsInstanceValid(_player) && _player.GetNodeOrNull<LootMenu>("LootMenu") is { IsOpen: true };

    private void OnTopChanged(IMenu? previous, IMenu? current)
    {
        var tree = GetTree();
        var change = _modal.Update(Ui.IsAnyMenuOpen, Input.MouseMode == Input.MouseModeEnum.Captured);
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

internal static class UiBootstrapHooks
{
    [ModuleInitializer]
    internal static void Install()
    {
        UiRuntimeHost.CharGenActive = UiBootstrap.ApplyCharGenActive;
        UiRuntimeHost.CharGenHudMode = UiBootstrap.ApplyCharGenHudMode;
        UiRuntimeHost.LocationOf = PipBoyStatusFeed.Location;
        UiRuntimeHost.RadioQuestSynced = PipBoyRadioFeed.SyncQuest;
        UiRuntimeHost.AliasTagsFor = AliasBindings.For;
        UiRuntimeHost.PrimeAliases = AliasBindings.Prime;
        UiRuntimeHost.WarmAliasesAsync = AliasBindings.WarmAsync;
        UiRuntimeHost.IsAliasRef = AliasBindings.IsAliasRef;
    }
}
