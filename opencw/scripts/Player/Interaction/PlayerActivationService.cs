using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI.Book;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Terminals;

namespace OpenCommonwealth;

internal sealed record PlayerActivationContext(
    CharacterBody3D Body,
    PlayerIdentityService Identity,
    Func<Node3D?> AimedNode,
    Func<LootMenu?> Loot,
    Func<bool> Sneaking,
    Func<PowerArmorSession?> PowerArmorSession,
    Action<PowerArmorSession> SetPowerArmorSession,
    Action<bool> SetPowerArmor,
    Action<string> Notify,
    Func<string?, bool> AllowsDoorTravel,
    Action<Node3D, string?, Transform3D> TravelThroughDoor,
    Action<Vector3, float> Teleport,
    Action<Node3D> SitAt,
    Action<Node3D> TalkTo);

internal sealed class PlayerActivationService
{
    private readonly PlayerActivationContext _context;
    private readonly CharacterBody3D _player;
    private ActivationDispatcher _activation = null!;
    private DoorInteraction? _doors;
    private Node3D? _promptNode;
    private ActivationPromptText? _prompt;
    private ulong _promptAtMs;
    private PapyrusRuntime? _childActivationRuntime;

    public PlayerActivationService(PlayerActivationContext context)
    {
        _context = context;
        _player = context.Body;
    }

    public void Unsubscribe()
    {
        if (_childActivationRuntime is not null)
            _childActivationRuntime.ChildActivationDue -= OnChildActivationDue;
        _childActivationRuntime = null;
    }

    public ActivationPromptText? AimedPrompt()
    {
        if (_context.AimedNode() is not { } aimed || !GodotObject.IsInstanceValid(aimed) || HidesPrompt(aimed))
        {
            _promptNode = null;
            return null;
        }
        if (_promptNode != aimed || Time.GetTicksMsec() - _promptAtMs > 250)
        {
            _promptNode = aimed;
            _promptAtMs = Time.GetTicksMsec();
            _prompt = ActivationPromptLookup.PromptFor(aimed, PromptContext(aimed), NpcDisplayNameLookup.Of);
        }
        return _prompt;
    }

    private DoorInteraction? Doors()
    {
        var created = DoorInteraction.Create(_doors);
        if (created != null && !ReferenceEquals(created, _doors))
        {
            created.Refused += _ => _context.Notify(ActivationNotice.Refused);
            created.HostAcceptsTravel = key => _context.AllowsDoorTravel(key);
            created.TravelRequested += (door, cell, landing) => _context.TravelThroughDoor(door, cell, landing);
            created.StateChanged += DoorToggle.Apply;
        }
        return _doors = created;
    }

    private ActivationPromptContext PromptContext(Node3D node)
    {
        var target = ActivationTargets.From(node);
        var door = DoorInteraction.IsDoor(node) && Doors() is { } doors ? doors.Peek(node) : (PromptLock.None, false);
        if (target.Groups.Contains("containers")) door.Item1 = ContainerLock(target.RefKey, target.BaseKey);
        return new ActivationPromptContext(
            target.BaseType, target.Count, door.Item1, DoorInteraction.IsDoor(node) ? door.Item2 : null,
            target.Groups.Contains("furniture") && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true,
            ItemPickup.ItemBaseTypes.Contains(target.BaseType) && target.Owner is { Length: > 0 } && !target.OwnerNoCrime && !PlayerOwnership.Allows(target),
            Vendor: node.IsInGroup("actors") && NpcDialogue.CanEngage(node) && NpcDialogue.VendorChests.ChestKey(target.RefKey, NpcSnapshots.BaseKeyOf(node)) != null,
            NpcPrompt: node.IsInGroup("actors") ? NpcPromptOf(node) : NpcPromptKind.Talk);
    }

    private NpcPromptKind NpcPromptOf(Node3D node)
    {
        var kind = NpcInteraction.Prompt(NpcSnapshots.Read(node, _context.Sneaking()), _context.Sneaking());
        return kind switch
        {
            NpcPromptKind.Search or NpcPromptKind.SearchEmpty when _context.Loot() == null || !NpcDialogue.CanLoot(node) => NpcPromptKind.None,
            NpcPromptKind.Pickpocket when _context.Loot() == null => NpcPromptKind.None,
            _ => kind,
        };
    }

    public NpcRoute NpcRouteOf(Node3D node) => NpcInteraction.Route(NpcSnapshots.Read(node, _context.Sneaking()), _context.Sneaking());

    private static PromptLock ContainerLock(string refKey, string baseKey)
    {
        if (refKey.Length == 0 || baseKey.Length == 0 || UiRecordSources.Current() is not { } sources) return PromptLock.None;
        var facts = new RadicleLockFacts(sources.Records, key => PlayerItems.Current.CountOf(key) > 0);
        return LockGate.Decide(facts, refKey, ContainerLedger.Current).Access switch
        {
            LockAccess.Open => PromptLock.None,
            LockAccess.KeyUnlock => PromptLock.HasKey,
            LockAccess.Pick => PromptLock.Pickable,
            _ => PromptLock.Locked,
        };
    }

    public void SyncChildActivationSubscription()
    {
        var runtime = PlayHost.RuntimeOf(_player);
        if (ReferenceEquals(runtime, _childActivationRuntime)) return;
        if (_childActivationRuntime is not null)
            _childActivationRuntime.ChildActivationDue -= OnChildActivationDue;
        _childActivationRuntime = runtime;
        if (_childActivationRuntime is not null)
            _childActivationRuntime.ChildActivationDue += OnChildActivationDue;
    }

    private void OnChildActivationDue(DueChildActivation due)
    {
        if (!GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree()) return;
        if (_context.Identity.FindLinked(due.ChildRefKey) is not { } childNode)
        {
            GD.PushWarning($"[ActivateParent] delayed activation for {due.ChildRefKey} (from parent {due.ParentRefKey}) skipped: child node is not loaded in active scene.");
            return;
        }
        _activation.Dispatch(ActivationTargets.From(childNode), fromActivateParent: true, visited: due.Visited, hop: due.Hop);
    }

    private bool HidesPrompt(Node3D node)
    {
        if (!node.HasMeta("fo4_form_key") || PlayHost.RuntimeOf(_player) is not { } runtime) return false;
        var key = node.GetMeta("fo4_form_key").AsString();
        return runtime.Blocks.HidesText(key) || runtime.ActivateParents.IsParentActivateOnly(key);
    }

    public void BuildActivation()
    {
        _context.SetPowerArmorSession(BuildPowerArmor());
        CrimeLedger.Current.Facts ??= new RecordCrimeFacts(UiRecordSources.Current);
        // Constraint: UiRecordSources.Current installs the default-mod hooks, so it runs before the first pickup or AddItem; BuildWeapons repeats it for a load that finishes later.
        _ = UiRecordSources.Current();
        var pickup = new ItemPickup(PlayerItems.Current, PlayerOwnership.Allows, target =>
        {
            if (target.Handle is not Node picked || !GodotObject.IsInstanceValid(picked)) return;
            if (picked is Node3D holder && target.RefKey.Length > 0 && !target.RefKey.StartsWith(DroppedItemStates.TokenPrefix, StringComparison.Ordinal))
                TakenReference.SetTaken(holder, true);
            else picked.QueueFree();
        }, ContainerLedger.Current, crimes: CrimeLedger.Current);
        pickup.Taken += taken => InteractionSounds.Play(_player, taken.BaseKey, InteractionSound.Pickup, taken.BaseType);
        _activation = ActivationDispatcher.Build(target =>
        {
            _context.Identity.EnsureIdentityMetas();
            return target.Handle is Node3D node && PlayHost.RuntimeOf(_player)?.Activate(node, _player) is { Delivered: > 0 };
        },
            key => PlayHost.RuntimeOf(_player)?.Blocks.IsBlocked(key) == true,
            new ActivationHandlers(
                BookOpener.Wrap(pickup),
                _context.PowerArmorSession(),
                Fallback(target => target.Groups.Contains("containers") && _context.Loot() != null,
                    node =>
                    {
                        var interaction = _player.GetNodeOrNull<PlayerInteraction>("Interaction");
                        if (!WorkshopInteraction.Open(node, _player, () => { interaction?.RefreshAim(); return interaction?.Aimed; })) _context.Loot()!.Open(node);
                    }),
                new DelegateActivationHandler(target => DoorInteraction.IsDoor((Node3D)target.Handle!) && Doors() != null,
                    target => new ActivationResult(_doors!.Activate((Node3D)target.Handle!, _player, _context.Teleport) ? ActivationStatus.Handled : ActivationStatus.Blocked)),
                TerminalOpener.Handler(),
                Fallback(target => target.Groups.Contains("furniture"), node =>
                {
                    if (FurnitureLookup.Of(node)?.Use == FurnitureUse.Workbench)
                    {
                        WorkbenchInteraction.Open(node);
                        return;
                    }
                    _context.SitAt(node);
                }),
                new ActivatorActivation([new("workbench", target => target.Handle is Node3D node && WorkbenchInteraction.Open(node)), _context.Identity.LinkedRefOpener()]),
                Fallback(target => _context.Loot() != null && target.Handle is Node3D node && NpcDialogue.CanLoot(node),
                    node => _context.Loot()!.OpenActor(node)),
                Fallback(target => _context.Loot() != null && target.Groups.Contains("actors") && NpcRouteOf((Node3D)target.Handle!) == NpcRoute.Pickpocket,
                    node => _context.Loot()!.OpenPickpocket(node)),
                Fallback(_ => true, _context.TalkTo)) { Settler = SettlerCommands.Handler },
            key => PlayHost.RuntimeOf(_player)?.ActivateParents.IsParentActivateOnly(key) == true,
            onActivatedChain: (target, visited, hop) => PlayHost.RuntimeOf(_player)?.QueueActivateParentChildren(target.RefKey, _player, visited, hop));
        SettlerCommands.Sneaking = () => _context.Sneaking();
        CompanionMenuHost.Talk = _context.TalkTo;
        CompanionMenuHost.Trade = _context.Loot() is { } loot ? node => loot.OpenActor(node, false) : null;
    }

    // Constraint: frame = FURN record flag PowerArmor; core = item carrying the keyword named by default object PowerArmorBatteryKeyword_DO.
    private PowerArmorSession BuildPowerArmor()
    {
        PowerArmorRecords? records = null;
        var session = new PowerArmorSession(
            target => target.Groups.Contains("furniture") && (target.Handle as Node3D) is { } node && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true,
            key => PlayHost.TryParseFormKey(key, out var item)
                && PlayHost.TryReadRecords(r => (records ??= PowerArmorRecords.Of(r)).IsFusionCore(item), out var isCore, ex => GD.PushWarning($"PlayerActivationService.BuildPowerArmor record read failed: {ex.Message}")) && isCore,
            PlayerItems.Current);
        session.Entered += _ => _context.SetPowerArmor(true);
        session.Exited += _ => _context.SetPowerArmor(false);
        return session;
    }

    private static DelegateActivationHandler Fallback(Func<ActivationTarget, bool> handles, Action<Node3D> act) =>
        new(handles, target =>
        {
            act((Node3D)target.Handle!);
            return new ActivationResult(ActivationStatus.Handled);
        });

    public void OnActivatedNothing()
    {
        GD.Print("[PlayCell] activate: the pick ray hit no activatable reference.");
        _context.PowerArmorSession()?.Exit();
    }

    public bool ActivateDefault(string refKey, bool bypassBlock)
    {
        if (!_player.IsInsideTree() || _context.Identity.FindLinked(refKey) is not { } node) return false;
        var target = ActivationTargets.From(node);
        if (!ActivationDispatcher.SupportsScriptDefault(target)) return false;
        return _activation.DispatchDefault(target, bypassBlock).Status == ActivationStatus.Handled;
    }

    public void OnActivated(Node3D reference)
    {
        _promptNode = null;
        var result = _activation.Dispatch(ActivationTargets.From(reference));
        GD.Print($"[PlayCell] activate pick={reference.Name} ref={reference.GetMeta("fo4_form_key", "?").AsString()} actors={reference.IsInGroup("actors")} status={result.Status}");
        if (result.NeedsNotice && ActivationNotice.ForBlocked(HidesPrompt(reference)) is { Length: > 0 } notice)
            _context.Notify(notice);
    }
}
