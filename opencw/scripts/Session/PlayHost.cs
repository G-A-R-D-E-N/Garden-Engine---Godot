using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;

namespace OpenCommonwealth;

internal sealed class PlayHost
{
    internal const double StartupDeadlineSeconds = 90.0;
    private readonly string _tag;

    static PlayHost()
    {
        PlayImageSpaceHost.EnsureResolver();
    }

    private readonly PlayOpeningSequence _opening;

    public PlayHost(string tag)
    {
        _tag = tag;
        _opening = new PlayOpeningSequence(tag);
        Travel = new PlayCellTravelHelper(tag, DetachCellScripts, WakeCellScripts);
    }
    private double _recordWaited, _papyrusWaited, _scanWaited;
    private IPlaySaveHost? _saveHost;
    private Node? _recordStreamer;
    private IPlayRecordHost? _recordHost;
    private Node? _node;
    private IPlayStartupHost? _startupHost;
    private LimitedModeBanner? _banner;
    private string _hostKind = "";
    private bool _startGatePassed, _startupRan, _rebuildShown;

    public StartupEnvironment? Startup { get; private set; }
    public PapyrusRuntime? Papyrus { get; private set; }
    public bool RecordsResolved { get; private set; }
    public bool RecordsLoaded { get; private set; }
    public bool StartupFailed { get; private set; }
    public bool OpeningSettled => _opening.OpeningSettled;
    public PlayCellTravelHelper Travel { get; }

    private static void DetachCellScripts(Node host, Node cell) => PapyrusRuntime.Find(host)?.DetachCell(cell);

    private static void WakeCellScripts(Node host, Node cell) => PapyrusRuntime.Find(host)?.NotifyCell3DLoaded(cell);

    public static void DepartCell(Node host, Node3D cell, Node3D player, Node? audio, IPlaySaveHost saveHost) =>
        PlayCellLifecycle.DepartCell(host, cell, player, audio, saveHost, DetachCellScripts);

    public static bool SaveSlot(bool allowed, bool writing, string slot, Node root, string directory) =>
        PlayCellLifecycle.SaveSlot(allowed, writing, slot, root, directory);

    public static bool SaveBedSlot(bool allowed, string slot, Node root, string directory) =>
        PlayCellLifecycle.SaveBedSlot(allowed, slot, root, directory);

    public static void TeleportPlayer(Node3D player, Vector3 point, float yaw)
    {
        if (!GodotObject.IsInstanceValid(player)) return;
        if (player is PlayerController controller) controller.TeleportTo(point, yaw);
        else player.GlobalPosition = point;
        UI.Bootstrap.PipBoyMapRadioFeed.SyncDiscoveryAfterTravel(point);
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

    public void RegisterExteriorRelocator(object owner, Func<Transform3D, bool> relocate) =>
        PlayTravelHost.RegisterExteriorRelocator(owner, relocate);

    public static void RegisterPlayer(Node3D player) =>
        PerceptionFootsteps.Attach(player, ActorRegistry.Register(player, ActorKind.Player)?.RefKey);

    public void RegisterSaves(object owner, IPlaySaveHost host)
    {
        _saveHost = host;
        SaveRoute.Current.Register(owner, host.Save, host.Load, host.Autosave);
        SaveRoute.Current.BedSaver = host.SaveAtBed;
    }

    public void UnregisterSaves(object owner)
    {
        SaveRoute.Current.Unregister(owner);
        if (ReferenceEquals(_saveHost, owner)) SaveRoute.Current.BedSaver = null;
    }

    public LimitedModeBanner Begin<T>(T host, string hostKind, bool refuseStale = false) where T : Node, IPlaySaveHost, IPlayStartupHost
    {
        PlayerInput.EnsureActions();
        (_node, _startupHost, _hostKind) = (host, host, hostKind);
        RegisterSaves(host, host);
        return _banner = LimitedModeBanner.AddTo(host, refuseStale);
    }

    public void Leave(Node host, bool abandonTitleLoad, bool forgetPapyrus)
    {
        if (abandonTitleLoad) PlayCellLifecycle.AbandonTitleLoad();
        if (Travel.Interior is { } cell && GodotObject.IsInstanceValid(cell)) PapyrusRuntime.Find(host)?.DetachCell(cell);
        PlayTravelHost.Unregister(host);
        UnregisterSaves(host);
        if (forgetPapyrus) Papyrus = null;
        VoiceFiles.LivePlayerFemale = null;
        Travel.FreeParkedStreamer();
        LeveledSpawnHost.ForgetPlacements();
    }

    public void QuickKeys(InputEvent @event)
    {
        if (GameUI.Current?.IsAnyMenuOpen == true) return;
        if (@event.IsActionPressed(PlayerInput.QuickSave)) SaveRoute.Current.Save(SaveSlotNames.QuickSlot);
        else if (@event.IsActionPressed(PlayerInput.QuickLoad)) _saveHost?.Load(SaveSlotNames.QuickSlot);
        else if (@event.IsActionPressed(PlayerInput.Wait)) OpenWaitMenu();
    }

    private static void OpenWaitMenu()
    {
        if (GameUI.Current is not { } ui || !GodotObject.IsInstanceValid(ui)) return;
        if (ui.IsAnyMenuOpen || ui.IsModalOverlayOpen) return;
        if (ActorRegistry.Player?.Node is PlayerController player && GodotObject.IsInstanceValid(player))
        {
            player.OpenWaitMenu();
        }
    }

    public void BeginRecords() => Startup = UI.Bootstrap.NewGamePreloadSession.TakeStartup() ?? StartupEnvironment.Begin();

    public void StartRecords(Node? streamer, IPlayRecordHost host)
    {
        StartupTimeline.Begin($"{_tag} start requested");
        if (GameLoader.ActiveRecords != null)
        {
            StartupTimeline.Mark("records already active");
            host.FinishRecords(null);
            return;
        }
        (_recordStreamer, _recordHost) = (streamer, host);
        BeginRecords();
        if (streamer is WorldspaceStreamer ws)
            ws.HoldIntegration = true;
        else
            streamer?.SetProcess(false);
    }

    public void ContinueRecords(double delta)
    {
        if (!TryFinishRecords(delta, out var error)) return;
        _recordHost!.FinishRecords(error);
        if (_recordStreamer is WorldspaceStreamer ws)
            Callable.From(() => { if (GodotObject.IsInstanceValid(ws)) ws.HoldIntegration = false; }).CallDeferred();
        else
            _recordStreamer?.SetProcess(true);
    }

    public void Notified(int what)
    {
        if (what == GodotObject.NotificationPredelete)
        {
            Startup?.Discard();
            Startup = null;
        }
        else if (what == Node.NotificationWMCloseRequest) _saveHost?.Autosave();
    }

    public bool TryFinishRecords(double delta, out Exception? error)
    {
        error = null;
        if (Startup is null) return false;
        bool ready = Startup.IsReady;
        long activateStart = System.Diagnostics.Stopwatch.GetTimestamp();
        bool finished = Startup.TryFinish(out error);
        if (ready) StartupTimeline.Mark($"records prepared in background, activated (main thread {System.Diagnostics.Stopwatch.GetElapsedTime(activateStart).TotalMilliseconds:0} ms)");
        if (!finished)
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
            PlayScriptObjects.WarmOnRecordsAccepted();
            return true;
        }
        RecordEnvironmentStatus.Failed(error);
        GD.PrintErr($"{_tag} LIMITED MODE: {cause}: {error.Message}; scripts, quests and record-driven interactions are unavailable.");
        return false;
    }

    public void ResolveRecords(Exception? error, string cause = "no load order", Action? accepted = null)
    {
        RecordsResolved = true;
        PlayerBaseSeed.Current.DropPending();
        if (!(RecordsLoaded = AcceptRecords(error, cause))) return;
        accepted?.Invoke();
        SeedPlayerBase();
        EnsurePapyrus(_node!);
        SettlementBackgroundHost.Ensure(_node!);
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
        if (RecordsLoaded && !PlayScriptObjects.WarmSettled && _scanWaited < StartupDeadlineSeconds)
        {
            if ((_scanWaited += delta) < StartupDeadlineSeconds) return false;
            GD.PushWarning($"{_tag} power script scan still running after {StartupDeadlineSeconds:0} s; starting without waiting for it");
        }
        if (!RecordsResolved || !PassPapyrusGate(delta)) return false;
        StartupTimeline.Mark("start gate passed (records and Papyrus ready)");
        return _startGatePassed = true;
    }

    public void UpdateBanner(RuntimeDataVerdict? verdict)
    {
        if (!StartupFailed) _banner!.Update(RecordEnvironmentStatus.Failure, verdict);
    }

    public void FailStartup(Node3D? player, string logged)
    {
        StartupFailed = true;
        GD.PrintErr($"{_tag} STARTUP FAILED: {logged}");
        if (player is not null && GodotObject.IsInstanceValid(player)) player.ProcessMode = Node.ProcessModeEnum.Disabled;
        if (_node is not null && GodotObject.IsInstanceValid(_node)) _node.SetPhysicsProcess(false);
    }

    public void FinishStartup()
    {
        try { _startupHost!.FinishStartup(); }
        catch (Exception ex)
        {
            GD.PrintErr(ex.ToString());
            _startupHost!.FailStartup($"{_hostKind} startup failed: {ex.GetType().Name}: {ex.Message}");
        }
        if (!StartupFailed) WearPlayerBase();
        StartupTimeline.End($"{_hostKind} startup finished");
    }

    private void SeedPlayerBase()
    {
        UI.UiRecordSources.Current();
        var result = PlayerBaseSeedResult.Unreadable;
        PlayRecordAccess.TryReadRecords(
            records => result = PlayerBaseSeed.Current.Seed(
                new RadicleRecordReader(records) { OnFailure = WarnPlayerBase },
                TitleLoadHandoff.IsArmed, (uint)PlayerExperience.Current.Level, LeveledSpawnHost.Current, LeveledSpawnHost.Hours),
            WarnPlayerBase);
        if (result == PlayerBaseSeedResult.Unreadable)
            GD.PushWarning($"{_tag} the player base record could not be read, so the player starts without its items and perks.");
        foreach (var id in PlayerBaseSeed.Current.Refused)
            GD.PushWarning($"{_tag} the player base record stack {id} does not fit in the inventory and was not added.");
        WearPlayerBase();
    }

    private void WarnPlayerBase(Exception ex) => GD.PushWarning($"{_tag} player base record read failed: {ex.Message}");

    private static void WearPlayerBase()
    {
        if (ActorRegistry.Player?.Node is PlayerController player && GodotObject.IsInstanceValid(player))
            PlayerBaseSeed.Current.Wear(player.Equipment);
    }

    public void EnsurePapyrus(Node node) => Papyrus = PapyrusRuntime.Ensure(node);

    public PapyrusRuntime? FollowPapyrus(Node node, bool create)
    {
        var current = PapyrusRuntime.Find(node);
        if (current is null && create && PlayRecordAccess.HasRecords)
            current = PapyrusRuntime.Ensure(node);
        if (ReferenceEquals(current, Papyrus)) return null;
        return Papyrus = current;
    }

    public bool PassPapyrusGate(double delta)
    {
        if (Papyrus is not null && PapyrusSessionLoader.RebuildingScriptCache)
        {
            if (!_rebuildShown) _banner!.SetLimited(PlayBannerText.ScriptsRebuilding());
            _rebuildShown = true;
            return false;
        }
        if (_rebuildShown)
        {
            _rebuildShown = false;
            _banner!.SetLimited(null);
        }
        var gate = Papyrus is { } papyrus
            ? PapyrusStartGate.Decide(papyrus.Initialization.State,
                (_papyrusWaited += papyrus.StartingQuests ? 0 : delta) >= StartupDeadlineSeconds)
            : StartGate.Proceed;
        var step = StartupSequence.Next(false, false, gate);
        if (step == StartupStep.Fail)
            Papyrus!.FailInitialization(new TimeoutException($"Papyrus startup did not finish within {StartupDeadlineSeconds:0} seconds."));
        else if (step == StartupStep.FinishLimited)
        {
            _banner!.SetPapyrusLimited();
            GD.PrintErr($"{_tag} LIMITED MODE: Papyrus failed to load: {Papyrus!.Initialization.Error?.Message}; scripts and quests are unavailable.");
        }
        return step is StartupStep.Finish or StartupStep.FinishLimited;
    }

    public void SkipOpening() => _opening.SkipOpening();

    public void StartOpening(Node node, string questKey) => _opening.StartOpening(node, questKey);

    public static PapyrusRuntime? RuntimeOf(Node? context) =>
        PapyrusRuntime.Of(context);

    public static int NotifyCell3DLoaded(Node? context, Node cellRoot) =>
        RuntimeOf(context)?.NotifyCell3DLoaded(cellRoot) ?? 0;

    public static PlayerControlLock InputControls => PlayerControlLock.Current;

    public static void ApplyCharacterAppearance(IUiPlayer? player, CharGenAppearanceState state) =>
        PlayCellLifecycle.ApplyCharacterAppearance(player, state);

    public static void RecordUnchangedCharacterAppearance(IUiPlayer? player, CharGenAppearanceState state) =>
        PlayCellLifecycle.RecordUnchangedCharacterAppearance(player, state);

    public static void SetPlayerDisplayName(IUiPlayer? player, string? name) =>
        PlayCellLifecycle.SetPlayerDisplayName(player, name);

    public static Action<string>? Warned
    {
        get => PlayOpeningSequence.Warned;
        set => PlayOpeningSequence.Warned = value;
    }
}
