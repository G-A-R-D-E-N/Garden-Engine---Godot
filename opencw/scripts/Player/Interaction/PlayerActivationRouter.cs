using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed record PlayerActivationQueries(Func<bool> Sneaking, Func<ILootPort?> LootMenu, Func<Node3D, NpcRoute> NpcRoute);

internal sealed record PlayerActivationMoves(
    Action<Node3D, string?, Transform3D> TravelThroughDoor,
    Action<Vector3, float> Teleport,
    Action<Node3D> SitAt,
    Action<Node3D> TalkTo);

internal sealed record PlayerActivationSignals(
    Action<string> Notify,
    Func<string?, bool> AllowsDoorTravel,
    Action<bool> SetPowerArmor,
    Action InvalidatePrompt,
    Action<Vector2> LookRelative);

internal sealed class PlayerActivationRouter
{
    private readonly CharacterBody3D _player;
    private readonly PlayerIdentityService _identity;
    private readonly Func<bool> _sneaking;
    private readonly Func<ILootPort?> _lootMenu;
    private readonly Func<Node3D, NpcRoute> _npcRoute;
    private readonly Action<string> _notify;
    private readonly Func<string?, bool> _allowsDoorTravel;
    private readonly Action<Node3D, string?, Transform3D> _travelThroughDoor;
    private readonly Action<Vector3, float> _teleport;
    private readonly Action<Node3D> _sitAt;
    private readonly Action<Node3D> _talkTo;
    private readonly Action<bool> _setPowerArmor;
    private readonly Action _invalidatePrompt;
    private readonly Action<Vector2> _lookRelative;

    private ActivationDispatcher _activation = null!;
    private DoorInteraction? _doors;
    private PowerArmorSession? _powerArmor;
    private readonly WalkInDoors _walkIn = new();
    private readonly Dictionary<ulong, Node3D> _walkInDoors = new();
    private readonly List<(ulong Id, System.Numerics.Vector3 Position)> _walkInDoorPositions = new();

    public PlayerActivationRouter(
        CharacterBody3D player,
        PlayerIdentityService identity,
        PlayerActivationQueries queries,
        PlayerActivationMoves moves,
        PlayerActivationSignals signals)
    {
        _player = player;
        _identity = identity;
        _sneaking = queries.Sneaking;
        _lootMenu = queries.LootMenu;
        _npcRoute = queries.NpcRoute;
        _travelThroughDoor = moves.TravelThroughDoor;
        _teleport = moves.Teleport;
        _sitAt = moves.SitAt;
        _talkTo = moves.TalkTo;
        _notify = signals.Notify;
        _allowsDoorTravel = signals.AllowsDoorTravel;
        _setPowerArmor = signals.SetPowerArmor;
        _invalidatePrompt = signals.InvalidatePrompt;
        _lookRelative = signals.LookRelative;
    }

    public PowerArmorSession Build()
    {
        _powerArmor = BuildPowerArmor();
        CrimeLedger.Current.Facts ??= new RecordCrimeFacts(UiRecordSources.Current);
        _ = UiRecordSources.Current();
        var pickup = BuildPickup();
        _activation = ActivationDispatcher.Build(
            DeliverScriptEvent,
            key => ScriptRuntimeAccess.Of(_player)?.Blocks.IsBlocked(key) == true,
            BuildHandlers(pickup),
            key => ScriptRuntimeAccess.Of(_player)?.ActivateParents.IsParentActivateOnly(key) == true,
            onActivatedChain: (target, visited, hop) => ScriptRuntimeAccess.Of(_player)?.QueueActivateParentChildren(target.RefKey, _player, visited, hop),
            isHidden: key => ScriptRuntimeAccess.Of(_player)?.Blocks.HidesText(key) == true);
        _activation.DefaultStarting = target => PlayerActivationRemarks.Say(ScriptRuntimeAccess.Of(_player)?.Session?.SceneWorld, target);
        SettlerCommands.Sneaking = _sneaking;
        CompanionMenuHost.TalkHandler = _talkTo;
        CompanionMenuHost.Trade = node => _lootMenu()?.OpenActorLoot(node, false) == true;
        return _powerArmor;
    }

    private bool DeliverScriptEvent(ActivationTarget target)
    {
        _identity.EnsureIdentityMetas();
        return target.Handle is Node3D node && ScriptRuntimeAccess.Of(_player)?.Activate(node, _player) is { Delivered: > 0 };
    }

    private ActivationHandlers BuildHandlers(ItemPickup pickup) => new(
        new LazyHandler(() => PlayerUi.BookWrap?.Invoke(pickup), pickup),
        _powerArmor,
        ContainerHandler(),
        DoorHandler(),
        new LazyHandler(() => PlayerUi.TerminalHandler?.Invoke(), NoUiTerminal),
        FurnitureHandler(),
        ActivatorHandler(),
        ActorLootHandler(),
        PickpocketHandler(),
        FallbackHandler(target => target.Groups.Contains("actors"), _talkTo)) { Settler = SettlerCommands.Handler };

    private ItemPickup BuildPickup()
    {
        var pickup = new ItemPickup(PlayerItems.Current, PlayerOwnership.Allows, OnPicked, ContainerLedger.Current, crimes: CrimeLedger.Current);
        pickup.Taken += taken => InteractionSounds.Play(_player, taken.BaseKey, InteractionSound.Pickup, taken.BaseType);
        return pickup;
    }

    private void OnPicked(ActivationTarget target)
    {
        if (target.Handle is not Node picked || !GodotObject.IsInstanceValid(picked)) return;
        var runtime = ScriptRuntimeAccess.Of(_player);
        var (sourceRef, bindsContainer) = DroppedItemStates.RoutePickup(target.RefKey);
        if (runtime?.QueueManualPickup(PlayerIdentity.PlayerRefKey, target.BaseKey, Math.Max(1, target.Count), bindsContainer ? sourceRef : null, sourceRef) != true
            && GameLoader.HasLoadOrder)
            GD.PushWarning($"[PlayCell] pickup of {target.BaseKey} from '{target.RefKey}' was not reported to Papyrus: OnItemAdded will not fire.");
        if (picked is Node3D holder && bindsContainer)
        {
            runtime?.ContainerChanged(holder, _player);
            TakenReference.SetTaken(holder, true);
        }
        else picked.QueueFree();
    }

    private IActivationHandler ContainerHandler() =>
        FallbackHandler(target => target.Groups.Contains("containers") && _lootMenu() != null, OpenContainer);

    private void OpenContainer(Node3D node)
    {
        var interaction = _player.GetNodeOrNull<PlayerInteraction>("Interaction");
        if (PlayerUi.OpenWorkshopMenu?.Invoke(node, _player, () => { interaction?.RefreshAim(); return interaction?.Aimed; }, _lookRelative) != true)
            _lootMenu()!.OpenContainerLoot(node);
    }

    private IActivationHandler DoorHandler() =>
        new DelegateActivationHandler(target => DoorInteraction.IsDoor((Node3D)target.Handle!) && Doors() != null,
            target => new ActivationResult(_doors!.Activate((Node3D)target.Handle!, _player, _teleport) ? ActivationStatus.Handled : ActivationStatus.Blocked));

    private IActivationHandler FurnitureHandler() =>
        FallbackHandler(target => target.Groups.Contains("furniture"), UseFurniture);

    private void UseFurniture(Node3D node)
    {
        if (FurnitureLookup.Of(node) is { BenchType: var bench } && bench == (int)Radicle.Interop.FurnitureBenchType.PowerArmor && _powerArmor is { } armorSession)
        {
            var target = ActivationTargets.From(node);
            var frame = armorSession.Frame(target.RefKey.Length > 0 ? target.RefKey : target.BaseKey);
            frame.StationKey = target.BaseKey;
            frame.BaseKey = target.BaseKey;
        }
        if (FurnitureLookup.Of(node)?.Use == FurnitureUse.Workbench)
        {
            PlayerUi.OpenWorkbenchMenu?.Invoke(node);
            return;
        }
        _sitAt(node);
    }

    private IActivationHandler ActivatorHandler() => new ActivatorActivation(
        [new("workbench", target => target.Handle is Node3D node && PlayerUi.OpenWorkbenchMenu?.Invoke(node) == true), _identity.LinkedRefOpener()]);

    private IActivationHandler ActorLootHandler() =>
        FallbackHandler(target => _lootMenu() != null && target.Handle is Node3D node && NpcDialogue.CanLoot(node),
            node => _lootMenu()!.OpenActorLoot(node));

    private IActivationHandler PickpocketHandler() =>
        FallbackHandler(target => _lootMenu() != null && target.Groups.Contains("actors") && _npcRoute((Node3D)target.Handle!) == NpcRoute.Pickpocket,
            node => _lootMenu()!.OpenPickpocketLoot(node));

    public void TickWalkInDoors()
    {
        if (!GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree() || _player.GetTree() is not { } tree) return;
        _walkInDoors.Clear();
        _walkInDoorPositions.Clear();
        try
        {
            foreach (var node in tree.GetNodesInGroup("teleport_doors"))
            {
                if (node is not Node3D door || !GodotObject.IsInstanceValid(door) || !door.IsInsideTree()) continue;
                if (((DoorBaseLookup.Of(door)?.Flags ?? 0) & RandomTeleportRule.AutomaticFlag) == 0 || !ActorEnableState.IsEnabled(door)) continue;
                var id = door.GetInstanceId();
                _walkInDoors[id] = door;
                _walkInDoorPositions.Add((id, Units(door.GlobalPosition)));
            }
            if (_walkIn.Step(Units(_player.GlobalPosition), _walkInDoorPositions) is { } entered
                && _walkInDoors.TryGetValue(entered, out var targetDoor)
                && Doors() is { } interaction
                && interaction.Peek(targetDoor).Item1 is PromptLock.None or PromptLock.HasKey)
                interaction.Activate(targetDoor, _player, _teleport);
        }
        finally
        {
            _walkInDoors.Clear();
            _walkInDoorPositions.Clear();
        }

        static System.Numerics.Vector3 Units(Vector3 at) => new System.Numerics.Vector3((float)at.X, (float)at.Y, (float)at.Z) / (float)WorldScale.Fo4ToGodot;
    }

    public (PromptLock, bool) PeekDoor(Node3D node) =>
        DoorInteraction.IsDoor(node) && Doors() is { } doors ? doors.Peek(node) : (PromptLock.None, false);

    public void DispatchChild(Node3D childNode, IReadOnlySet<string>? visited, int hop) =>
        _activation.Dispatch(ActivationTargets.From(childNode), fromActivateParent: true, visited: visited, hop: hop);

    public void OnActivatedNothing()
    {
        GD.Print("[PlayCell] activate: the pick ray hit no activatable reference.");
        GardenDiagnostics.ReportInteractRejected("(none)", null, null, InteractRejectReason.NoCollider, 0, "pick ray hit no activatable reference");
        _powerArmor?.Exit();
    }

    public bool ActivateDefault(string refKey, bool bypassBlock)
    {
        if (!GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree() || _identity.FindLinked(refKey) is not { } node || !GodotObject.IsInstanceValid(node)) return false;
        var target = ActivationTargets.From(node);
        if (!ActivationDispatcher.SupportsScriptDefault(target)) return false;
        return _activation.DispatchDefault(target, bypassBlock).Status == ActivationStatus.Handled;
    }

    public void OnActivated(Node3D reference, Func<Node3D, bool> hidesPrompt)
    {
        if (!GodotObject.IsInstanceValid(reference)) return;
        _invalidatePrompt();
        var target = ActivationTargets.From(reference);
        var name = reference.Name.ToString();
        string refKey;
        using (var refKeyMeta = reference.GetMeta("fo4_form_key", "?"))
            refKey = refKeyMeta.AsString();
        bool isActor = reference.IsInGroup("actors");
        double distance = GodotObject.IsInstanceValid(_player) && _player.IsInsideTree() && reference.IsInsideTree()
            ? _player.GlobalPosition.DistanceTo(reference.GlobalPosition)
            : 0.0;
        var result = _activation.Dispatch(target);
        GD.Print($"[PlayCell] activate pick={name} ref={refKey} actors={isActor} status={result.Status}");
        var reject = result.Status switch
        {
            ActivationStatus.Blocked => InteractRejectReason.Blocked,
            ActivationStatus.Unhandled => InteractRejectReason.NoHandler,
            _ => InteractRejectReason.None,
        };
        GardenDiagnostics.ReportInteractHit(
            name,
            refKey,
            target.BaseType,
            distance,
            result.Status == ActivationStatus.Handled,
            reject,
            result.Detail);
        if (result.NeedsNotice && GodotObject.IsInstanceValid(reference) && ActivationNotice.ForBlocked(hidesPrompt(reference)) is { Length: > 0 } notice)
            _notify(notice);
    }

    private DoorInteraction? Doors()
    {
        var created = DoorInteraction.Create(_doors);
        if (created != null && !ReferenceEquals(created, _doors))
        {
            created.Refused += _ => _notify(ActivationNotice.Refused);
            created.HostAcceptsTravel = _allowsDoorTravel;
            created.TravelRequested += _travelThroughDoor;
            created.StateChanged += DoorToggle.Apply;
        }
        return _doors = created;
    }

    private PowerArmorSession BuildPowerArmor()
    {
        PowerArmorRecords? records = null;
        var session = new PowerArmorSession(
            target => target.Groups.Contains("furniture") && (target.Handle as Node3D) is { } node && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true
                && !ContainerLedger.Current.Wearers.IsTakenFrom(target.RefKey, LiveStateStore.PlayerKey),
            key => PlayRecordAccess.TryParseFormKey(key, out var item)
                && PlayRecordAccess.TryReadRecords(r => (records ??= PowerArmorRecords.Of(r)).IsFusionCore(item), out var isCore, ex => GD.PushWarning($"PlayerActivationService.BuildPowerArmor record read failed: {ex.Message}")) && isCore,
            PlayerItems.Current);
        ContainerLedger.Current.Wearers.Track(session, LiveStateStore.PlayerKey);
        session.Entered += _ => _setPowerArmor(true);
        session.Exited += _ => _setPowerArmor(false);
        return session;
    }

    private static readonly DelegateActivationHandler NoUiTerminal = new(
        target => target.Groups.Contains("terminals") && target.RefKey.Length > 0,
        _ => new ActivationResult(ActivationStatus.Unhandled));

    private sealed class LazyHandler(Func<IActivationHandler?> resolve, IActivationHandler fallback) : IActivationHandler
    {
        private IActivationHandler? _resolved;

        private IActivationHandler Current => (_resolved ??= resolve()) ?? fallback;

        public bool HandlesTarget(ActivationTarget target) => Current.HandlesTarget(target);

        public ActivationResult ActivateTarget(ActivationTarget target) => Current.ActivateTarget(target);
    }

    private static DelegateActivationHandler FallbackHandler(Func<ActivationTarget, bool> handles, Action<Node3D> act) =>
        new(handles, target =>
        {
            act((Node3D)target.Handle!);
            return new ActivationResult(ActivationStatus.Handled);
        });
}
