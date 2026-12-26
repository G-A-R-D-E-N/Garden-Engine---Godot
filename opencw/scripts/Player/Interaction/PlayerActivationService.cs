using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;

namespace OpenCommonwealth;

internal sealed record PlayerActivationContext(
    CharacterBody3D Body,
    PlayerIdentityService Identity,
    Func<Node3D?> AimedNode,
    Func<bool> Sneaking,
    Func<PowerArmorSession?> PowerArmorSession,
    Action<PowerArmorSession> SetPowerArmorSession,
    Action<bool> SetPowerArmor,
    Action<string> Notify,
    Func<string?, bool> AllowsDoorTravel,
    Action<Node3D, string?, Transform3D> TravelThroughDoor,
    Action<Vector3, float> TeleportAction,
    Action<Node3D> SeatAt,
    Func<Node3D, bool> SleepAt,
    Action<Node3D> BeginTalk,
    Action<Vector2> LookRelative,
    Func<Node3D, Action, bool>? BeginPowerArmorEntry = null);

internal sealed class PlayerActivationService
{
    private static readonly NodePath LootMenuPath = new("LootMenu");

    private readonly PlayerActivationContext _context;
    private readonly CharacterBody3D _player;
    private readonly PlayerPromptResolver _prompts;
    private readonly PlayerActivationRouter _router;
    private IScriptRuntime? _childActivationRuntime;
    private Node? _cachedLootMenuNode;
    private ILootPort? _cachedLootMenu;
    private bool _lootMenuResolved;
    private bool _childSignalsWired;

    public PlayerActivationService(PlayerActivationContext context)
    {
        _context = context;
        _player = context.Body;
        if (GodotObject.IsInstanceValid(_player))
        {
            _player.ChildEnteredTree += OnPlayerChildChanged;
            _player.ChildExitingTree += OnPlayerChildChanged;
            _childSignalsWired = true;
        }
        _prompts = new PlayerPromptResolver(
            _player,
            context.AimedNode,
            context.Sneaking,
            () => LootMenuNode,
            node => _router!.PeekDoor(node));
        _router = new PlayerActivationRouter(
            _player,
            context.Identity,
            new PlayerActivationQueries(context.Sneaking, () => LootMenuNode, node => _prompts.NpcRouteOf(node)),
            new PlayerActivationMoves(context.TravelThroughDoor, context.TeleportAction, SeatAtOrBedMenu, context.BeginTalk),
            new PlayerActivationSignals(context.Notify, context.AllowsDoorTravel, context.SetPowerArmor, () => _prompts.Invalidate(), context.LookRelative, context.BeginPowerArmorEntry));
    }

    private void SeatAtOrBedMenu(Node3D node)
    {
        if (FurnitureLookup.Of(node)?.Sleep == true && _context.SleepAt(node)) return;
        _context.SeatAt(node);
    }

    private void OnPlayerChildChanged(Node child)
    {
        if (ReferenceEquals(child, _cachedLootMenuNode) || child is ILootPort)
        {
            _lootMenuResolved = false;
            _cachedLootMenuNode = null;
            _cachedLootMenu = null;
        }
    }

    private ILootPort? LootMenuNode
    {
        get
        {
            if (_lootMenuResolved) return _cachedLootMenu;
            if (!GodotObject.IsInstanceValid(_player)) return null;
            _cachedLootMenuNode = _player.GetNodeOrNull(LootMenuPath);
            _cachedLootMenu = _cachedLootMenuNode as ILootPort;
            _lootMenuResolved = true;
            return _cachedLootMenu;
        }
    }

    public bool IsLootOpen => LootMenuNode?.LootIsOpen == true;

    public static bool IsPlayerSneaking(bool crouching, bool swimming, bool powerArmor) =>
        PlayerPromptResolver.IsPlayerSneaking(crouching, swimming, powerArmor);

    public void Unsubscribe()
    {
        if (_childSignalsWired && GodotObject.IsInstanceValid(_player))
        {
            _player.ChildEnteredTree -= OnPlayerChildChanged;
            _player.ChildExitingTree -= OnPlayerChildChanged;
        }
        _childSignalsWired = false;
        _lootMenuResolved = false;
        _cachedLootMenuNode = null;
        _cachedLootMenu = null;
        if (_childActivationRuntime is not null)
            _childActivationRuntime.ChildActivationDue -= OnChildActivationDue;
        _childActivationRuntime = null;
    }

    public ActivationPromptText? AimedPrompt() => _prompts.AimedPrompt();

    public NpcRoute NpcRouteOf(Node3D node) => _prompts.NpcRouteOf(node);

    public void SyncChildActivationSubscription()
    {
        var runtime = GodotObject.IsInstanceValid(_player) ? ScriptRuntimeAccess.Of(_player) : null;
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
        if (_context.Identity.FindLinked(due.ChildRefKey) is not { } childNode || !GodotObject.IsInstanceValid(childNode))
        {
            GD.PushWarning($"[ActivateParent] delayed activation for {due.ChildRefKey} (from parent {due.ParentRefKey}) skipped: child node is not loaded in active scene.");
            return;
        }
        _router.DispatchChild(childNode, due.Visited, due.Hop);
    }

    public void BuildActivation() => _context.SetPowerArmorSession(_router.Build());

    public void TickWalkInDoors() => _router.TickWalkInDoors();

    public void OnActivatedNothing() => _router.OnActivatedNothing();

    public bool ActivateDefault(string refKey, bool bypassBlock) => _router.ActivateDefault(refKey, bypassBlock);

    internal bool HasLinkedActivationTarget(string refKey) => _router.HasLinkedTarget(refKey);

    public void OnActivated(Node3D reference) => _router.OnActivated(reference, _prompts.HidesPrompt);
}
