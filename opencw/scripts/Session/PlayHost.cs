using System.Text;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Ui;

namespace OpenCommonwealth;

internal sealed class PlayHost(string tag)
{
    internal static EngineServicesContainer CreatePapyrusServices(Func<string, EngineVector3?> position, IWorldValueOwner values, IAudioVisualService audioVisual, OpenCommonwealth.Services.Papyrus.World.FastTravelState fastTravel, PapyrusRuntime runtime, IActorStateService actorState, IInventoryService inventory, Func<string, string, string?>? placeLive = null)
    {
        return PapyrusServiceComposition.Compose(position, values, placeLive, actorState, inventory, audioVisual, new LiveUiMenuService(() => UiRuntimeHost.Current, runtime),
            runtime.References.PlayActorIdle, (key, animation) => runtime.AnimationPlayback.Play(key, animation), new LiveFactionOwner(), InputControls, fastTravel,
            () => runtime.Session, () => runtime.Scenes, () => runtime.SceneHost?.Aliases,
            new OpenCommonwealth.Services.Papyrus.Session.LiveScriptHostState(runtime.Timers, runtime.GameTimers, runtime.Registrations, runtime.CustomEvents,
                () => runtime.AnimationPlayback, () => runtime.Session?.FormLists, () => runtime.Session?.ObjectMods, () => runtime.Looks,
                () => runtime.Session?.ChargenHost)
            {
                ChargenAdaptersSource = () => runtime.ChargenNatives,
                ReferenceAnimationsAdapterSource = () => runtime.Animations,
            });
    }

    private const double StartupDeadlineSeconds = 90.0;

    static PlayHost()
    {
        PlayImageSpaceHost.EnsureResolver();
    }

    private readonly PlayOpeningSequence _opening = new(tag);
    private double _recordWaited, _papyrusWaited;
    private IPlaySaveHost? _saveHost;
    private Node? _recordStreamer;
    private IPlayRecordHost? _recordHost;
    private Node? _node;
    private IPlayStartupHost? _startupHost;
    private LimitedModeBanner? _banner;
    private string _hostKind = "";
    private bool _startGatePassed, _startupRan;

    public StartupEnvironment? Startup { get; private set; }
    public PapyrusRuntime? Papyrus { get; private set; }
    public bool RecordsResolved { get; private set; }
    public bool RecordsLoaded { get; private set; }
    public bool StartupFailed { get; private set; }
    public bool OpeningSettled => _opening.OpeningSettled;
    public PlayCellTravelHelper Travel { get; } = new(tag, DetachCellScripts, WakeCellScripts);

    private static void DetachCellScripts(Node host, Node cell) => PapyrusRuntime.Find(host)?.DetachCell(cell);

    private static void WakeCellScripts(Node host, Node cell) => PapyrusRuntime.Find(host)?.NotifyCell3DLoaded(cell);

    public static void DepartCell(Node host, Node3D cell, Node3D player, Node? audio, IPlaySaveHost saveHost) =>
        PlayCellLifecycle.DepartCell(host, cell, player, audio, saveHost, DetachCellScripts);

    public static bool SaveSlot(bool allowed, bool writing, string slot, Node root, string directory) =>
        PlayCellLifecycle.SaveSlot(allowed, writing, slot, root, directory);

    public static void Teleport(Node3D player, Vector3 point, float yaw)
    {
        if (player is PlayerController controller) controller.TeleportTo(point, yaw);
        else player.GlobalPosition = point;
    }

    public static void SpawnCellActors(Node3D cell, bool restore) =>
        PlayCellLifecycle.SpawnCellActors(cell, restore);

    public static void EnsurePlayerRig(PlayerController? player, bool prewar) =>
        PlayCellLifecycle.EnsurePlayerRig(player, prewar);

    public static void BindWorldspace(Node host, string manifestPath) =>
        PlayCellLifecycle.BindWorldspace(host, manifestPath);

    public void SetUpTravel<T>(T host, PlayerController? player) where T : Node, IPlayTravelHost
    {
        if (Travel.SetUp(host, player))
            RegisterTravel(host, () => Travel.InteriorKey, Travel.CanTravel, (key, landing) => Travel.ToCell(host, key, landing));
    }

    public void RegisterTravel(object owner, Func<string?> currentCell, Func<string?, bool> canTravel, Func<string?, Transform3D, bool> travel) =>
        PlayTravelHost.Register(owner, currentCell, canTravel, travel);

    public static void RegisterPlayer(Node3D player) =>
        PerceptionFootsteps.Attach(player, ActorRegistry.Register(player, ActorKind.Player)?.RefKey);

    public void RegisterSaves(object owner, IPlaySaveHost host)
    {
        _saveHost = host;
        SaveRoute.Current.Register(owner, host.Save, host.Load, host.Autosave);
    }

    public void UnregisterSaves(object owner) => SaveRoute.Current.Unregister(owner);

    public LimitedModeBanner Begin<T>(T host, string hostKind, bool refuseStale = false) where T : Node, IPlaySaveHost, IPlayStartupHost
    {
        PlayerInput.EnsureActions();
        (_node, _startupHost, _hostKind) = (host, host, hostKind);
        RegisterSaves(host, host);
        return _banner = LimitedModeBanner.AddTo(host, refuseStale);
    }

    public void Leave(Node host, bool abandonTitleLoad, bool forgetPapyrus)
    {
        if (abandonTitleLoad) TitleLoadHandoff.AbandonIfArmed();
        if (Travel.Interior is { } cell && GodotObject.IsInstanceValid(cell)) PapyrusRuntime.Find(host)?.DetachCell(cell);
        PlayTravelHost.Unregister(host);
        UnregisterSaves(host);
        if (forgetPapyrus) Papyrus = null;
        Travel.FreeParkedStreamer();
    }

    public void QuickKeys(InputEvent @event)
    {
        if (@event.IsActionPressed(PlayerInput.QuickSave)) _saveHost?.Save(SaveSlotNames.QuickSlot);
        else if (@event.IsActionPressed(PlayerInput.QuickLoad)) _saveHost?.Load(SaveSlotNames.QuickSlot);
    }

    public void BeginRecords() => Startup = StartupEnvironment.Begin();

    public void StartRecords(Node? streamer, IPlayRecordHost host)
    {
        if (GameLoader.ActiveRecords != null)
        {
            host.FinishRecords(null);
            return;
        }
        (_recordStreamer, _recordHost) = (streamer, host);
        BeginRecords();
        streamer?.SetProcess(false);
    }

    public void ContinueRecords(double delta)
    {
        if (!TryFinishRecords(delta, out var error)) return;
        _recordHost!.FinishRecords(error);
        _recordStreamer?.SetProcess(true);
    }

    public void Notified(int what)
    {
        if (what == GodotObject.NotificationPredelete) Startup?.Discard();
        else if (what == Node.NotificationWMCloseRequest) _saveHost?.Autosave();
    }

    public bool TryFinishRecords(double delta, out Exception? error)
    {
        error = null;
        if (Startup is null) return false;
        if (!Startup.TryFinish(out error))
        {
            if ((_recordWaited += delta) < StartupDeadlineSeconds) return false;
            Startup.Discard();
            error = new TimeoutException($"Record startup did not finish within {StartupDeadlineSeconds:0} seconds.");
        }
        Startup = null;
        return true;
    }

    public bool AcceptRecords(Exception? error, string cause = "no load order")
    {
        if (error is null)
        {
            RecordEnvironmentStatus.Succeeded();
            PlayImageSpaceHost.ResetOnRecordsAccepted();
            return true;
        }
        RecordEnvironmentStatus.Failed(error);
        GD.PrintErr($"{tag} LIMITED MODE: {cause}: {error.Message}; scripts, quests and record-driven interactions are unavailable.");
        return false;
    }

    public void ResolveRecords(Exception? error, string cause = "no load order", Action? accepted = null)
    {
        RecordsResolved = true;
        if (!(RecordsLoaded = AcceptRecords(error, cause))) return;
        accepted?.Invoke();
        EnsurePapyrus(_node!);
    }

    public void Advance(double delta, Func<bool, PapyrusRuntime?> follow, bool followNeedsLoadedRecords)
    {
        ContinueRecords(delta);
        follow((followNeedsLoadedRecords ? RecordsLoaded : RecordsResolved) && !StartupFailed);
        if (_startupRan || StartupFailed || !PassStartGate(delta)) return;
        _startupRan = true;
        FinishStartup();
    }

    public bool PassStartGate(double delta)
    {
        if (_startGatePassed) return true;
        if (!RecordsResolved || !PassPapyrusGate(delta)) return false;
        return _startGatePassed = true;
    }

    public void UpdateBanner(RuntimeDataVerdict? verdict)
    {
        if (!StartupFailed) _banner!.Update(RecordEnvironmentStatus.Failure, verdict);
    }

    public void FailStartup(Node3D? player, string logged)
    {
        StartupFailed = true;
        GD.PrintErr($"{tag} STARTUP FAILED: {logged}");
        if (player is not null) player.ProcessMode = Node.ProcessModeEnum.Disabled;
        _node!.SetPhysicsProcess(false);
    }

    public void FinishStartup()
    {
        try { _startupHost!.FinishStartup(); }
        catch (Exception ex)
        {
            GD.PrintErr(ex.ToString());
            _startupHost!.FailStartup($"{_hostKind} startup failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void EnsurePapyrus(Node node) => Papyrus = PapyrusRuntime.Ensure(node);

    public PapyrusRuntime? FollowPapyrus(Node node, bool create)
    {
        var current = PapyrusRuntime.Find(node);
        if (current is null && create && GameLoader.ActiveRecords is not null)
            current = PapyrusRuntime.Ensure(node);
        if (ReferenceEquals(current, Papyrus)) return null;
        return Papyrus = current;
    }

    public bool PassPapyrusGate(double delta)
    {
        var gate = Papyrus is { } papyrus
            ? PapyrusStartGate.Decide(papyrus.Initialization.State, (_papyrusWaited += delta) >= StartupDeadlineSeconds)
            : StartGate.Proceed;
        var step = StartupSequence.Next(false, false, gate);
        if (step == StartupStep.Fail)
            Papyrus!.FailInitialization(new TimeoutException($"Papyrus startup did not finish within {StartupDeadlineSeconds:0} seconds."));
        else if (step == StartupStep.FinishLimited)
        {
            _banner!.SetLimited(PlayBannerText.PapyrusLimited());
            GD.PrintErr($"{tag} LIMITED MODE: Papyrus failed to load: {Papyrus!.Initialization.Error?.Message}; scripts and quests are unavailable.");
        }
        return step is StartupStep.Finish or StartupStep.FinishLimited;
    }

    public void SkipOpening() => _opening.SkipOpening();

    public void StartOpening(Node node, string questKey) => _opening.StartOpening(node, questKey, Warn);

    public static PapyrusRuntime? RuntimeOf(Node? context) =>
        context is null ? null : PapyrusRuntime.Find(context);

    public static int Notify3DLoaded(Node? context, string refKey) =>
        RuntimeOf(context)?.Notify3DLoaded(refKey) ?? 0;

    public static int NotifyCell3DLoaded(Node? context, Node cellRoot) =>
        RuntimeOf(context)?.NotifyCell3DLoaded(cellRoot) ?? 0;

    public static void Notify3DUnloaded(Node? context, string refKey) =>
        RuntimeOf(context)?.Notify3DUnloaded(refKey);

    public static void RetireRuntime() => PapyrusRuntime.Retire();

    public static PlayerControlLock InputControls => PlayerControlLock.Current;

    public static PlayerControlMask DisabledInputMask => PlayerControlLock.Current.ActiveMask;

    public static bool IsInputEnabled(PlayerControlMask flag) => PlayerControlLock.Current.IsEnabled(flag);

    public static bool IsInputDisabled(PlayerControlMask flag) => PlayerControlLock.Current.IsDisabled(flag);

    public static ImageSpaceModifierBlender ImageSpaceModifiers => PlayImageSpaceHost.Modifiers;

    public static ImageSpaceBlendState ActiveImageSpaceBlend => PlayImageSpaceHost.ActiveBlend;

    public static void TickImageSpaceModifiers(double delta) => PlayImageSpaceHost.Tick(delta);

    public static bool HasRecords => PlayRecordAccess.HasRecords;

    public static int RecordSessionId => PlayRecordAccess.RecordSessionId;

    public static bool IsRecordLockHeld => PlayRecordAccess.IsRecordLockHeld;

    public static Encoding RecordEncoding => PlayRecordAccess.RecordEncoding;

    public static bool TryParseFormKey(string text, out Radicle.Interop.FormKey key) =>
        PlayRecordAccess.TryParseFormKey(text, out key);

    public static bool TryReadRecords(Action<RecordSource> read, Action<Exception>? onError = null) =>
        PlayRecordAccess.TryReadRecords(read, onError);

    public static bool TryReadRecords<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null) =>
        PlayRecordAccess.TryReadRecords(read, out value, onError);

    public static RecordReadScope ReadRecords() => new();

    public static bool TryReadActiveRecords<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null) =>
        PlayRecordAccess.TryReadActiveRecords(read, out value, onError);

    public static ITerminalRecords CreateTerminalRecords(RadicleLockFacts? lockFacts) =>
        PlayRecordAccess.CreateTerminalRecords(lockFacts);

    public static IBodyPartSource CreateBodyPartSource() =>
        PlayRecordAccess.CreateBodyPartSource();

    public static CharGenCatalog LoadCharGenCatalog() =>
        PlayRecordAccess.LoadCharGenCatalog();

    public static void ApplyCharacterAppearance(PlayerController? player, CharGenAppearanceState state) =>
        PlayCellLifecycle.ApplyCharacterAppearance(player, state);

    public static string? ReadDataText(string relativePath, out Exception? archiveError) =>
        PlayRecordAccess.ReadDataText(relativePath, out archiveError);

    public static Action<string>? Warned { get; set; }

    private static void Warn(string text) => GameUI.Current?.Hud?.Toasts.Post(text, ToastKind.Warning);
}

internal sealed class LiveUiMenuService(Func<IUiRuntimeHost?> bootstrap, PapyrusRuntime runtime) : IUiMenuService
{
    private IUiRuntimeHost? Host
    {
        get
        {
            var host = bootstrap();
            return host is not null && host.IsPapyrusAttached(runtime.Session) ? host : null;
        }
    }

    private static string MenuId(string name) => name.Equals("PipboyMenu", StringComparison.OrdinalIgnoreCase) ? "pipboy" : name;
    public bool IsInMenuMode() => Host?.Ui.IsAnyMenuOpen ?? false;
    public bool IsMenuOpen(string menuName) => !string.IsNullOrWhiteSpace(menuName) && (Host?.Ui.Menus.Stack.Menus.Any(menu => string.Equals(menu.Id, MenuId(menuName), StringComparison.OrdinalIgnoreCase)) ?? false);
    public bool OpenMenu(string menuName) => string.Equals(menuName, "PipboyMenu", StringComparison.OrdinalIgnoreCase) && (Host?.OpenPipBoy() ?? false);
    public bool CloseMenu(string menuName)
    {
        var host = Host;
        if (host is null || string.IsNullOrWhiteSpace(menuName) || !string.Equals(host.Ui.Menus.Stack.Top?.Id, MenuId(menuName), StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(menuName, "PipboyMenu", StringComparison.OrdinalIgnoreCase) && host.Ui.Menus.TopView is OpenCommonwealth.UI.PipBoy.PipBoyMenu pipboy)
        {
            pipboy.RequestClose();
            return true;
        }
        return host.Ui.CloseMenu();
    }
    public MenuModalMode GetActiveModalMode() => IsInMenuMode() ? MenuModalMode.PauseWorld : MenuModalMode.None;
    private static UnimplementedNativeException NoMemberAccess(string menuName, string memberPath) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, $"{menuName}.{memberPath}", "no menu member access is connected", RefusalReason.MissingService);
    private IUiService RequireUi(string operation) =>
        Host?.PapyrusUiService ?? runtime.Flow.HeadlessUiService
        ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, "no message UI is attached", RefusalReason.MissingService);
    public void ShowNotification(string text) => RequireUi(nameof(ShowNotification)).Notify(text);
    public void ShowMessageBox(string text) => RequireUi(nameof(ShowMessageBox)).MessageBox(text);
    public void ShowTerminalText(string text) => RequireUi(nameof(ShowTerminalText)).Terminal(text);
    public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onAnswered);
        RequireUi(nameof(ShowInteractiveMessage)).ShowMessage(text, onAnswered, cancellationToken);
    }
    public EngineValue GetMenuValue(string menuName, string memberPath) => throw NoMemberAccess(menuName, memberPath);
    public void SetMenuValue(string menuName, string memberPath, EngineValue value) => throw NoMemberAccess(menuName, memberPath);
    public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) => throw NoMemberAccess(menuName, memberPath);
}

internal sealed class PlayOpeningSequence(string tag)
{
    private bool _warnedNoRecords;

    public bool OpeningSettled { get; private set; }

    public void SkipOpening() => OpeningSettled = true;

    public void StartOpening(Node node, string questKey, Action<string> warn)
    {
        if (GameLoader.ActiveRecords is null)
        {
            if (!_warnedNoRecords) GD.PushWarning($"{tag} no records are loaded yet, so MQ101 waits for them.");
            _warnedNoRecords = true;
            return;
        }
        var runtime = PapyrusRuntime.Ensure(node);
        if (runtime.LoadFailure is { } failure)
        {
            GD.PushWarning($"{tag} MQ101 not started: the script session failed to load: {failure}");
            warn("MQ101 could not start: the script session failed to load.");
            OpeningSettled = true;
            return;
        }
        if (runtime.Session is not { } session) return;
        OpeningSettled = true;
        var result = session.StartQuest(questKey);
        GD.Print($"{tag} MQ101 start: applied={result.Applied} stage={session.QuestStages.StageOf(questKey)} state={session.QuestStages.StateOf(questKey)} queued={session.QuestStages.QueuedFragments}{(result.Reasons.Count > 0 ? " reasons=" + string.Join("; ", result.Reasons) : "")}");
        if (!result.Applied) warn("MQ101 could not start; see the log for the reason.");
    }
}
