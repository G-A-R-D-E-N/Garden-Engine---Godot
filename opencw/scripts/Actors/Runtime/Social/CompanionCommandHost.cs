using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class CompanionCommandHost
{
    private static readonly Dictionary<string, double> LastPinAt = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, double> LastBarkAt = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, double> DownedSeconds = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, bool> DogmeatCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ActiveCommandMoves = new(StringComparer.OrdinalIgnoreCase);

    internal static bool HasActiveCommandMove(string refKey) =>
        !string.IsNullOrEmpty(refKey) && ActiveCommandMoves.Contains(refKey);

    internal static void Clear()
    {
        LastPinAt.Clear();
        LastBarkAt.Clear();
        DownedSeconds.Clear();
        DogmeatCache.Clear();
        ActiveCommandMoves.Clear();
        CompanionCommandSession.Current.Clear();
    }

    internal static (string WeaponKey, WeaponInfo? Info) ResolveCompanionShotWeapon(string actorRefKey, string weaponKey, WeaponInfo? weaponInfo, string? defaultWeaponKey)
    {
        var ledger = ContainerLedger.Current;
        var isCompanion = ledger.Companions.IsCompanion(actorRefKey) || SquadRoster.Current.IsInSquad(actorRefKey);
        var bag = isCompanion ? ledger.Find(actorRefKey) : null;
        var choice = CompanionAmmoRules.ResolveShotWeapon(
            weaponKey, weaponInfo?.AmmoKey, defaultWeaponKey,
            ammoKey => bag?.CountOf(ammoKey) ?? 0,
            (ammoKey, count) => { if (bag is not null) { bag.Remove(ammoKey, count); ledger.ReconcileHeld(actorRefKey, ammoKey); } },
            isCompanion);
        return choice.FellBackToDefault && !string.IsNullOrEmpty(choice.ActiveWeaponKey)
            ? (choice.ActiveWeaponKey, WeaponRecords.Of(choice.ActiveWeaponKey))
            : (weaponKey, weaponInfo);
    }

    internal static bool HasGrenadeAmmo(string actorRefKey, string grenadeKey)
    {
        var ledger = ContainerLedger.Current;
        var bag = ledger.Find(actorRefKey);
        return CompanionAmmoRules.HasGrenadeAmmo(grenadeKey, bag is null ? null : bag.CountOf, ledger.Companions.IsCompanion(actorRefKey) || SquadRoster.Current.IsInSquad(actorRefKey));
    }

    internal static bool IsDogmeat(string? refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        if (DogmeatCache.TryGetValue(refKey, out var cached)) return cached;
        var identity = ActorRegistry.Find(refKey);
        var records = UiRecordSources.Current()?.Records;
        var baseKey = identity?.BaseKey ?? (ContainerLedger.Current.Companions.Current is { } held && string.Equals(held.RefKey, refKey, StringComparison.OrdinalIgnoreCase) ? held.BaseKey : null);
        var baseEditorId = records is not null && !string.IsNullOrEmpty(baseKey) ? records.EditorId(baseKey) : null;
        var refEditorId = records is not null ? records.EditorId(refKey) : null;
        var name = identity?.Node is { } node && GodotObject.IsInstanceValid(node) && node.HasMeta("fo4_base_name") ? node.GetMeta("fo4_base_name").AsString() : null;
        var keywords = records is not null && !string.IsNullOrEmpty(baseKey)
            ? records.KeywordsOf(baseKey).Select(records.EditorId).OfType<string>()
            : null;
        var result = DogmeatIdentity.IsDogmeat(baseEditorId, refEditorId, name, keywords);
        if (records is not null || !string.IsNullOrEmpty(name))
            DogmeatCache[refKey] = result;
        return result;
    }

    internal static bool TryInterceptCrosshairActivate(Node3D? targetNode, Vector3 fallbackPoint, bool hasGroundHit)
    {
        if (!CompanionCommandSession.Current.IsActive) return false;
        var companionKey = CompanionCommandSession.Current.ActiveCompanionRefKey!;
        var facts = ClassifyNode(companionKey, targetNode, hasGroundHit);
        var at = targetNode is not null && GodotObject.IsInstanceValid(targetNode) && targetNode.IsInsideTree()
            ? targetNode.GlobalPosition
            : fallbackPoint;
        var order = CompanionCommandSession.Current.Issue(facts, (float)at.X, (float)at.Y, (float)at.Z);
        if (order is null) return false;
        ExecuteOrder(order, targetNode);
        return true;
    }

    internal static CompanionCommandTargetFacts ClassifyNode(string companionKey, Node3D? node, bool hasGroundHit)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
            return new CompanionCommandTargetFacts(null, hasGroundHit, false, false, false, false, false, false);
        var target = ActivationTargets.From(node);
        var refKey = target.RefKey;
        var isSelf = string.Equals(refKey, companionKey, StringComparison.OrdinalIgnoreCase);
        var isActor = node.IsInGroup("actors");
        var isEnemy = false;
        if (isActor && !isSelf && ActorRegistry.Player is { } player && ActorRegistry.Find(refKey) is { } actor)
            isEnemy = ActorRelations.Source.Between(player, actor) == ActorRelation.Enemy;
        var isTerminal = node.IsInGroup("terminals") || string.Equals(node.GetMeta("fo4_base_type", "").AsString(), "TERM", StringComparison.OrdinalIgnoreCase);
        var isLocked = IsEffectivelyLocked(refKey);
        var isContainer = node.IsInGroup("containers");
        var isLooseItem = ItemPickup.ItemBaseTypes.Contains(target.BaseType) && target.BaseKey.Length > 0;
        return new CompanionCommandTargetFacts(
            refKey,
            IsGround: hasGroundHit && !isActor && !isTerminal && !isLocked && !isContainer && !isLooseItem,
            IsEnemy: isEnemy,
            IsContainer: isContainer,
            IsLooseItem: isLooseItem,
            IsLockedDoorOrSafe: isLocked,
            IsTerminal: isTerminal,
            IsCompanionSelf: isSelf);
    }

    private static bool IsEffectivelyLocked(string? refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey) || ContainerLedger.Current.IsUnlocked(refKey)) return false;
        if (UiRecordSources.Current() is not { } sources) return false;
        var kind = new RadicleLockFacts(sources.Records, static _ => false, linkedDoor: k => RadicleDoorLegs.Read(k)?.DoorKey).Lock(refKey);
        return kind is not Radicle.Interop.Native.LockKind.None and not Radicle.Interop.Native.LockKind.Inaccessible;
    }

    internal static void ExecuteOrder(CompanionOrder order, Node3D? targetNode)
    {
        var companion = ActorRegistry.Find(order.CompanionRefKey)?.Node;
        if (companion is null || !GodotObject.IsInstanceValid(companion) || !companion.IsInsideTree()) return;
        var roster = ContainerLedger.Current.Companions;
        var isDogmeat = IsDogmeat(order.CompanionRefKey);
        if (order.Kind == CompanionOrderKind.Stay)
        {
            ActiveCommandMoves.Remove(order.CompanionRefKey);
            if (roster.Current is { } stayHeld && string.Equals(stayHeld.RefKey, order.CompanionRefKey, StringComparison.OrdinalIgnoreCase))
                SettlerWorkshopPort.Current.ApplyCompanionCommand(CompanionMenuEntry.Wait, roster, order.CompanionRefKey, stayHeld.BaseKey, possible: true, out _);
            SettlerWorkshopPort.Current.PostInfoToast("Companion waiting here.");
            return;
        }
        if (order.Kind == CompanionOrderKind.Move)
        {
            var destination = new Vector3(order.X, order.Y, order.Z);
            ActiveCommandMoves.Add(order.CompanionRefKey);
            var walker = NavService.WalkTo(companion, destination, NavWalker.DefaultSpeed, null, PathOwner.Follow);
            if (walker is null)
            {
                ActiveCommandMoves.Remove(order.CompanionRefKey);
                return;
            }
            var companionKey = order.CompanionRefKey;
            void OnArrived()
            {
                walker.Arrived -= OnArrived;
                walker.Failed -= OnFailed;
                ActiveCommandMoves.Remove(companionKey);
                if (roster.Current is { } moveHeld && string.Equals(moveHeld.RefKey, companionKey, StringComparison.OrdinalIgnoreCase))
                {
                    SettlerWorkshopPort.Current.ApplyCompanionCommand(CompanionMenuEntry.Wait, roster, companionKey, moveHeld.BaseKey, possible: true, out _);
                    if (GodotObject.IsInstanceValid(companion) && PlayerCellLocation.CellKeyOf(companion) is { } cell)
                        roster.SetSpot(companionKey, new CompanionSpot(cell, order.X, order.Y, order.Z));
                }
            }
            void OnFailed()
            {
                walker.Arrived -= OnArrived;
                walker.Failed -= OnFailed;
                ActiveCommandMoves.Remove(companionKey);
            }
            walker.Arrived += OnArrived;
            walker.Failed += OnFailed;
            SettlerWorkshopPort.Current.PostInfoToast(isDogmeat ? "Dogmeat moving." : "Companion moving.");
            return;
        }
        if (order.Kind == CompanionOrderKind.Attack && !string.IsNullOrEmpty(order.TargetRefKey))
        {
            if (companion.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { } detection)
                detection.Engage(order.TargetRefKey);
            if (isDogmeat && targetNode is not null)
                TryPinTarget(companion, order.CompanionRefKey, targetNode);
            SettlerWorkshopPort.Current.PostInfoToast(isDogmeat ? "Dogmeat attacking target." : "Companion attacking target.");
            return;
        }
        var goal = new Vector3(order.X, order.Y, order.Z);
        if (order.Kind == CompanionOrderKind.Fetch)
        {
            if (targetNode is null || string.IsNullOrEmpty(order.TargetRefKey))
            {
                if (isDogmeat) TryCommandDogmeatSearch(companion, order.CompanionRefKey, DogmeatSearchKind.Item);
                return;
            }
            SettlerWorkshopPort.Current.PostInfoToast(isDogmeat ? "Dogmeat fetching item." : "Companion fetching item.");
            RunOnArrival(companion, order.CompanionRefKey, goal, () => CompleteFetch(order, targetNode, isDogmeat));
            return;
        }
        if (order.Kind == CompanionOrderKind.Inspect)
        {
            if (targetNode is null || string.IsNullOrEmpty(order.TargetRefKey))
            {
                if (isDogmeat) TryCommandDogmeatSearch(companion, order.CompanionRefKey, DogmeatSearchKind.Container);
                return;
            }
            SettlerWorkshopPort.Current.PostInfoToast(isDogmeat ? "Dogmeat searching container." : "Companion inspecting container.");
            RunOnArrival(companion, order.CompanionRefKey, goal, () => CompleteInspect(order, targetNode, isDogmeat));
            return;
        }
        if (order.Kind == CompanionOrderKind.Lockpick)
        {
            if (isDogmeat)
            {
                SettlerWorkshopPort.Current.PostInfoToast("Dogmeat cannot pick locks.");
                return;
            }
            SettlerWorkshopPort.Current.PostInfoToast("Companion moving to pick the lock.");
            RunOnArrival(companion, order.CompanionRefKey, goal, () => CompleteLockpick(order));
            return;
        }
        if (order.Kind == CompanionOrderKind.Hack)
        {
            if (isDogmeat)
            {
                SettlerWorkshopPort.Current.PostInfoToast("Dogmeat cannot hack terminals.");
                return;
            }
            SettlerWorkshopPort.Current.PostInfoToast("Companion moving to hack the terminal.");
            RunOnArrival(companion, order.CompanionRefKey, goal, () => CompleteHack(order));
        }
    }

    private const float ArrivalImmediateMeters = 2.5f;

    private static void RunOnArrival(Node3D companion, string companionKey, Vector3 goal, Action onArrived)
    {
        if (companion.GlobalPosition.DistanceTo(goal) <= ArrivalImmediateMeters)
        {
            onArrived();
            return;
        }
        ActiveCommandMoves.Add(companionKey);
        var walker = NavService.WalkTo(companion, goal, NavWalker.DefaultSpeed, null, PathOwner.Follow);
        if (walker is null)
        {
            ActiveCommandMoves.Remove(companionKey);
            return;
        }
        void OnArrived()
        {
            walker.Arrived -= OnArrived;
            walker.Failed -= OnFailed;
            ActiveCommandMoves.Remove(companionKey);
            if (GodotObject.IsInstanceValid(companion) && companion.IsInsideTree())
                onArrived();
        }
        void OnFailed()
        {
            walker.Arrived -= OnArrived;
            walker.Failed -= OnFailed;
            ActiveCommandMoves.Remove(companionKey);
        }
        walker.Arrived += OnArrived;
        walker.Failed += OnFailed;
    }

    private static void CompleteFetch(CompanionOrder order, Node3D targetNode, bool isDogmeat)
    {
        var refKey = order.TargetRefKey;
        if (string.IsNullOrEmpty(refKey) || !GodotObject.IsInstanceValid(targetNode) || ContainerLedger.Current.IsTaken(refKey))
            return;
        var baseKey = targetNode.GetMeta("fo4_base_form_key", "").AsString();
        if (string.IsNullOrEmpty(baseKey)) return;
        var count = targetNode.HasMeta("fo4_count") ? Math.Max(1, targetNode.GetMeta("fo4_count").AsInt32()) : 1;
        var bag = ContainerLedger.Current.Find(order.CompanionRefKey) ?? ContainerLedger.Current.Freeze(order.CompanionRefKey, Array.Empty<ItemEntry>());
        bag.Add(baseKey, count);
        ContainerLedger.Current.MarkTaken(refKey);
        TakenReference.SetTaken(targetNode, true);
        SettlerWorkshopPort.Current.PostInfoToast(isDogmeat ? "Dogmeat fetched the item." : "Companion fetched the item.");
    }

    private static void CompleteInspect(CompanionOrder order, Node3D targetNode, bool isDogmeat)
    {
        var refKey = order.TargetRefKey;
        if (string.IsNullOrEmpty(refKey) || !GodotObject.IsInstanceValid(targetNode)) return;
        if (IsEffectivelyLocked(refKey))
        {
            SettlerWorkshopPort.Current.PostInfoToast("Container is locked.");
            return;
        }
        var ledger = ContainerLedger.Current;
        var containerBag = ledger.Find(refKey);
        if (containerBag is null)
        {
            var baseKey = targetNode.GetMeta("fo4_base_form_key", "").AsString();
            if (!string.IsNullOrEmpty(baseKey) && PlayRecordAccess.TryReadRecords(
                    records => new RadicleContainerRecords(records, PlayerLevelSource.Current, PlayerOwnership.AllowsHeld).Read(refKey, baseKey),
                    out var setup) && setup is not null)
                containerBag = ledger.Freeze(refKey, setup.Stacks.Select(s => new ItemEntry(s.Id, ItemState.Plain, s.Count)).ToArray());
        }
        if (containerBag is null || containerBag.Entries.Count == 0)
        {
            SettlerWorkshopPort.Current.PostInfoToast("Container is empty.");
            return;
        }
        var companionBag = ledger.Find(order.CompanionRefKey) ?? ledger.Freeze(order.CompanionRefKey, Array.Empty<ItemEntry>());
        int moved = 0;
        foreach (var entry in containerBag.Entries.ToArray())
        {
            if (entry.Count <= 0) continue;
            if (!containerBag.Remove(entry.Id, entry.State, entry.Count)) continue;
            companionBag.Add(entry.Id, entry.State, entry.Count);
            moved += entry.Count;
        }
        SettlerWorkshopPort.Current.PostInfoToast(moved > 0
            ? (isDogmeat ? $"Dogmeat found {moved} item(s)." : $"Companion took {moved} item(s) from the container.")
            : "Container is empty.");
    }

    internal static (bool Allowed, string Message) EvaluateCompanionLockpick(bool isDogmeat, bool isLocked, bool hasBobbyPin, LockLevel lockLevel, double lockpickSkill) =>
        CompanionCommandRules.EvaluateLockpick(isDogmeat, isLocked, hasBobbyPin, (int)lockLevel, lockpickSkill);

    internal static (bool Allowed, string Message) EvaluateCompanionHack(bool isDogmeat, bool isLocked) =>
        CompanionCommandRules.EvaluateHack(isDogmeat, isLocked);

    private static void CompleteLockpick(CompanionOrder order)
    {
        var refKey = order.TargetRefKey;
        if (string.IsNullOrEmpty(refKey)) return;
        var locked = IsEffectivelyLocked(refKey);
        var records = UiRecordSources.Current()?.Records;
        var pinKey = records?.FindEditorId(BobbyPinSessions.EditorId, BobbyPinSessions.Signature);
        var companionBag = ContainerLedger.Current.Find(order.CompanionRefKey);
        var hasPin = !string.IsNullOrEmpty(pinKey) && ((companionBag?.CountOf(pinKey) ?? 0) > 0 || PlayerItems.Current.CountOf(pinKey) > 0);
        var lockLevel = LockLevel.Novice;
        if (records is not null)
        {
            var kind = new RadicleLockFacts(records, static _ => false, linkedDoor: k => RadicleDoorLegs.Read(k)?.DoorKey).Lock(refKey);
            if (RecordLockpickRules.Level(kind) is { } resolved) lockLevel = resolved;
        }
        var skill = 100.0;
        if (PapyrusRuntime.Find(ActorRegistry.Find(order.CompanionRefKey)?.Node)?.Session?.Services?.ActorState is { } actors
            && PlayRecordAccess.TryReadActiveRecords(r => ActorValues.KeyFor(r, "Lockpicking"), out var avKey)
            && avKey is { Length: > 0 }
            && actors.TryGetActorValue(order.CompanionRefKey, avKey, out var entry) && double.IsFinite(entry.CurrentValue))
            skill = Math.Clamp(entry.CurrentValue, 0.0, 100.0);
        var (allowed, message) = EvaluateCompanionLockpick(IsDogmeat(order.CompanionRefKey), locked, hasPin, lockLevel, skill);
        if (allowed)
            ContainerLedger.Current.MarkUnlocked(refKey);
        SettlerWorkshopPort.Current.PostInfoToast(message);
    }

    private static void CompleteHack(CompanionOrder order)
    {
        var refKey = order.TargetRefKey;
        if (string.IsNullOrEmpty(refKey)) return;
        var (allowed, message) = EvaluateCompanionHack(IsDogmeat(order.CompanionRefKey), IsEffectivelyLocked(refKey));
        if (allowed)
            ContainerLedger.Current.MarkUnlocked(refKey);
        SettlerWorkshopPort.Current.PostInfoToast(message);
    }

    internal static bool TryCommandDogmeatSearch(Node3D dogmeat, string dogmeatKey, DogmeatSearchKind kind, double maxRangeMeters = 40.0)
    {
        if (!IsDogmeat(dogmeatKey) || !GodotObject.IsInstanceValid(dogmeat) || !dogmeat.IsInsideTree()) return false;
        var candidates = CollectDogmeatSearchCandidates(dogmeat, dogmeatKey);
        var pos = dogmeat.GlobalPosition;
        var picked = DogmeatBehaviorRules.PickSearchTarget(pos.X, pos.Y, pos.Z, candidates, kind, maxRangeMeters);
        if (picked is null) return false;
        var targetNode = ReferenceEnable.Find(picked.RefKey) ?? ActorRegistry.Find(picked.RefKey)?.Node;
        var orderKind = kind switch
        {
            DogmeatSearchKind.Enemy => CompanionOrderKind.Attack,
            DogmeatSearchKind.Container => CompanionOrderKind.Inspect,
            _ => CompanionOrderKind.Fetch,
        };
        var order = new CompanionOrder(orderKind, dogmeatKey, picked.RefKey, (float)picked.X, (float)picked.Y, (float)picked.Z, kind.ToString());
        ExecuteOrder(order, targetNode);
        return true;
    }

    private static List<DogmeatSearchCandidate> CollectDogmeatSearchCandidates(Node3D dogmeat, string dogmeatKey)
    {
        var candidates = new List<DogmeatSearchCandidate>();
        var player = ActorRegistry.Player;
        if (player is not null)
        {
            foreach (var npc in ActorRegistry.Npcs())
            {
                if (string.Equals(npc.RefKey, dogmeatKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (!GodotObject.IsInstanceValid(npc.Node) || !npc.Node.IsInsideTree() || ActorDetection.IsDead(npc)) continue;
                if (ActorRelations.Source.Between(player, npc) != ActorRelation.Enemy) continue;
                var p = npc.Node.GlobalPosition;
                candidates.Add(new DogmeatSearchCandidate(npc.RefKey, DogmeatSearchKind.Enemy, p.X, p.Y, p.Z));
            }
        }
        if (dogmeat.GetTree() is not { } tree) return candidates;
        foreach (var node in tree.GetNodesInGroup("containers").OfType<Node3D>())
        {
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) continue;
            var key = node.GetMeta("fo4_form_key", "").AsString();
            if (string.IsNullOrEmpty(key)) continue;
            var p = node.GlobalPosition;
            candidates.Add(new DogmeatSearchCandidate(key, DogmeatSearchKind.Container, p.X, p.Y, p.Z));
        }
        foreach (var node in tree.GetNodesInGroup("activators").OfType<Node3D>())
        {
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || !node.Visible) continue;
            var baseType = node.GetMeta("fo4_base_type", "").AsString();
            if (!ItemPickup.ItemBaseTypes.Contains(baseType)) continue;
            var key = node.GetMeta("fo4_form_key", "").AsString();
            if (string.IsNullOrEmpty(key) || ContainerLedger.Current.IsTaken(key)) continue;
            var p = node.GlobalPosition;
            candidates.Add(new DogmeatSearchCandidate(key, DogmeatSearchKind.Item, p.X, p.Y, p.Z));
        }
        return candidates;
    }

    internal static bool TryPinTarget(Node3D dogmeat, string dogmeatKey, Node3D targetNode)
    {
        if (!GodotObject.IsInstanceValid(dogmeat) || !GodotObject.IsInstanceValid(targetNode)) return false;
        if (ActorCombat.Of(targetNode) is not { } combat) return false;
        var now = Time.GetTicksMsec() / 1000.0;
        var cooldownLeft = LastPinAt.TryGetValue(dogmeatKey, out var last)
            ? (float)(DogmeatBehaviorRules.PinCooldownSeconds - (now - last))
            : 0f;
        var dist = (float)dogmeat.GlobalPosition.DistanceTo(targetNode.GlobalPosition);
        var targetRefKey = targetNode.HasMeta("fo4_form_key") ? targetNode.GetMeta("fo4_form_key").AsString() : string.Empty;
        var traits = PackageSeating.TraitsOf(targetNode, targetRefKey);
        var eligible = traits.IsHumanoid && !traits.IsRobot && !traits.IsCreature;
        if (!DogmeatBehaviorRules.CanPinTarget(!combat.State.IsDead, eligible, dist, cooldownLeft))
            return false;
        LastPinAt[dogmeatKey] = now;
        combat.State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
        combat.State.ApplyMagnitude(2);
        return true;
    }

    internal static void TickDogmeatAlerts(Node3D dogmeat, string dogmeatKey)
    {
        if (!IsDogmeat(dogmeatKey) || !GodotObject.IsInstanceValid(dogmeat) || !dogmeat.IsInsideTree()) return;
        var now = Time.GetTicksMsec() / 1000.0;
        var last = LastBarkAt.GetValueOrDefault(dogmeatKey, double.NegativeInfinity);
        var pos = dogmeat.GlobalPosition;
        var range = DogmeatBehaviorRules.AlertDetectRangeMeters;
        var candidates = CollectDogmeatSearchCandidates(dogmeat, dogmeatKey);
        var hasEnemy = DogmeatBehaviorRules.PickSearchTarget(pos.X, pos.Y, pos.Z, candidates, DogmeatSearchKind.Enemy, range) is not null;
        var hasLoot = DogmeatBehaviorRules.PickSearchTarget(pos.X, pos.Y, pos.Z, candidates, DogmeatSearchKind.Container, range * 0.6) is not null
            || DogmeatBehaviorRules.PickSearchTarget(pos.X, pos.Y, pos.Z, candidates, DogmeatSearchKind.Item, range * 0.6) is not null;
        var bark = DogmeatBehaviorRules.ChooseAlertBark(hasEnemy, hasLoot, now, last);
        if (bark == DogmeatAlertBarkKind.None) return;
        LastBarkAt[dogmeatKey] = now;
        GameUI.Current?.Hud?.Toasts.Post(
            bark == DogmeatAlertBarkKind.Enemy ? "Dogmeat barks at a nearby threat." : "Dogmeat found something nearby.",
            ToastKind.Info);
    }

    internal static bool TickBleedoutAbandonment(Node3D puppet, string refKey, double deltaSeconds)
    {
        if (!CompanionPackDriver.IsBleedingOut(puppet))
        {
            DownedSeconds.Remove(refKey);
            return false;
        }
        var elapsed = DownedSeconds.GetValueOrDefault(refKey) + Math.Max(0.0, deltaSeconds);
        DownedSeconds[refKey] = elapsed;
        var player = ActorRegistry.Player?.Node;
        var distance = player is not null && GodotObject.IsInstanceValid(player) && puppet.IsInsideTree()
            ? player.GlobalPosition.DistanceTo(puppet.GlobalPosition)
            : 0.0;
        if (!CompanionBleedoutAbandonment.ShouldDismissOnAbandon(
                OpenCommonwealth.Core.GameDifficulty.IsSurvival,
                isBleedingOut: true,
                distance,
                elapsed))
            return false;
        DownedSeconds.Remove(refKey);
        var roster = ContainerLedger.Current.Companions;
        if (roster.IsCompanion(refKey))
        {
            roster.Dismiss(refKey);
            CompanionPackDriver.AfterCommand(puppet, CompanionMenuEntry.Dismiss, roster, refKey, null);
            GameUI.Current?.Hud?.Toasts.Post("Your companion returned home after being left behind.", ToastKind.Warning);
            return true;
        }
        return false;
    }
}
