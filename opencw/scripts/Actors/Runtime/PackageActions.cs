using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class PackageActions
{
    private readonly Dictionary<int, (PackageWeaponAct Act, float Timer)> _concurrentWeapons = new();
    private readonly HashSet<int> _concurrentSaysDone = new();
    private readonly HashSet<int> _concurrentEatsDone = new();
    private readonly Dictionary<int, (float Remaining, double StartHours)> _concurrentWaits = new();
    private readonly HashSet<int> _concurrentWaitsDone = new();
    private DoorInteraction? _doorInteraction;

    public void StopConcurrent(Node3D puppet)
    {
        foreach (var entry in _concurrentWeapons.Values)
            entry.Act.Stop(puppet);
        _concurrentWeapons.Clear();
        _concurrentSaysDone.Clear();
        _concurrentEatsDone.Clear();
        _concurrentWaits.Clear();
        _concurrentWaitsDone.Clear();
    }

    public void TickConcurrent(
        Node3D puppet,
        ActorIdentity actor,
        ActivePackage? current,
        float delta,
        Func<GameClock?> clock,
        Func<PackageAnchor?, Node3D?> anchorNode,
        Func<PackageAnchor, ActorIdentity?> resolveTargetActor,
        Func<PackageAnchor, Vector3?> positionOf,
        Action markHeadtrack)
    {
        if (current?.ConcurrentSteps is not { Count: > 0 } steps) return;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Kind == PackageProcedureKind.Headtrack || step.Kind == PackageProcedureKind.KeepAnEyeOn)
            {
                if (anchorNode(step.Headtrack?.Target ?? step.Anchor) is { } targetNode && GodotObject.IsInstanceValid(targetNode))
                {
                    ActorIkModifier.SetLookAt(puppet, targetNode);
                    markHeadtrack();
                }
            }
            else if (step.Kind == PackageProcedureKind.UseWeapon && step.Weapon is { } use)
            {
                if (!_concurrentWeapons.TryGetValue(i, out var state))
                    state = (new PackageWeaponAct(), 0f);
                if (state.Act.Completed) continue;
                state.Timer -= delta;
                if (state.Timer > 0f)
                {
                    _concurrentWeapons[i] = state;
                    continue;
                }
                var target = step.Aim is { } aimAnchor ? resolveTargetActor(aimAnchor) : null;
                var aimPos = target is not null && GodotObject.IsInstanceValid(target.Node)
                    ? target.Node.GlobalPosition
                    : step.Aim is { } a ? positionOf(a) : null;
                state.Timer = state.Act.Step(puppet, actor, use, aimPos, target);
                _concurrentWeapons[i] = state;
            }
            else if (step.Kind is PackageProcedureKind.Say or PackageProcedureKind.Dialogue)
            {
                if (_concurrentSaysDone.Contains(i)) continue;
                _concurrentSaysDone.Add(i);
                PlaySpeech(puppet, step, anchorNode);
            }
            else if (step.Kind == PackageProcedureKind.Wait)
            {
                if (_concurrentWaitsDone.Contains(i)) continue;
                var wait = step.Wait ?? new PackageWaitData(0f, false);
                if (!_concurrentWaits.TryGetValue(i, out var ws))
                    ws = (wait.GameHours ? 0f : wait.Seconds, clock()?.TotalHours ?? 0.0);
                bool done = wait.GameHours
                    ? (clock() is { } c && (c.TotalHours - ws.StartHours) >= wait.Seconds)
                    : ((ws.Remaining -= delta) <= 0f);
                if (done)
                {
                    _concurrentWaits.Remove(i);
                    _concurrentWaitsDone.Add(i);
                }
                else
                {
                    _concurrentWaits[i] = ws;
                }
            }
            else if (step.Kind == PackageProcedureKind.Eat)
            {
                if (_concurrentEatsDone.Contains(i)) continue;
                _concurrentEatsDone.Add(i);
                TryConsumeFood(puppet, actor);
            }
        }
    }

    public static void PlaySpeech(Node3D puppet, ActivePackage package, Func<PackageAnchor?, Node3D?> anchorNode)
    {
        if (anchorNode(package.Speech?.Target ?? package.Anchor) is { } listener && GodotObject.IsInstanceValid(listener))
            NpcAnimation.TurnTo(puppet, listener.GlobalPosition, out _);
        if (package.Speech?.Topic is { } topic)
        {
            if (PlayerDialogueCoordinator.ForceGreet(puppet, topic, () => GodotObject.IsInstanceValid(puppet), () => { }))
                return;
        }
        NpcDialogue.TryBark(puppet, BarkKind.Proximity, NpcDialogue.BarkClockSeconds);
    }

    public bool ExecuteDoor(Node3D puppet, ActivePackage package, Func<PackageAnchor?, Node3D?> anchorNode)
    {
        if (package.DoorAction is not { } door || anchorNode(door.Target ?? package.Anchor) is not { } doorNode) return false;
        var key = RuntimeFormKey.Normalize(doorNode.GetMeta("fo4_form_key", "").AsString());
        if (string.IsNullOrEmpty(key)) return false;
        _doorInteraction = DoorInteraction.Create(_doorInteraction);
        if (_doorInteraction?.Doors is { } controller)
        {
            if (door.Lock)
            {
                if (controller.IsOpen(key))
                {
                    DoorToggle.Apply(doorNode, open: false);
                    doorNode.SetMeta(DoorToggle.OpenMeta, false);
                    NavService.NotifyDoorStateChanged(doorNode, false);
                }
                controller.Lock(key);
            }
            else
            {
                controller.Unlock(key);
            }
            return true;
        }
        if (door.Lock) ContainerLedger.Current.MarkLocked(key);
        else ContainerLedger.Current.MarkUnlocked(key);
        return true;
    }

    public static void TryConsumeFood(Node3D puppet, ActorIdentity actor)
    {
        var runtime = ScriptRuntimeAccess.Of(puppet);
        var inv = runtime?.Session?.Services?.Inventory;
        string? consumedKey = null;
        if (inv is not null)
        {
            var items = inv.GetInventoryItems(actor.RefKey);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Count <= 0 || !GameLoader.TryParseKey(item.ItemKey, out var itemForm)) continue;
                bool isAlch = PlayRecordAccess.TryReadRecords(
                    records => records.Winner(itemForm) is { } rec && string.Equals(records.Info(rec).Signature, "ALCH", StringComparison.OrdinalIgnoreCase),
                    out var found) && found;
                if (isAlch && inv.RemoveItem(actor.RefKey, item.ItemKey, 1, silent: true))
                {
                    consumedKey = item.ItemKey;
                    break;
                }
            }
        }
        if (consumedKey is not null)
            ApplyConsumableEffects(puppet, actor, consumedKey, runtime);
        puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.Request(NpcLocoState.Use);
    }

    private static void ApplyConsumableEffects(Node3D puppet, ActorIdentity actor, string itemKey, IScriptRuntime? runtime)
    {
        if (PlayerWeaponRecords.AlchRecordEffectsOf(itemKey) is not { Count: > 0 } effects) return;
        var combat = ActorCombat.Of(puppet);
        if (combat is null || combat.State.IsDead) return;
        PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var magicRecords = new RecordMagicEffects(reader);
            for (int i = 0; i < effects.Count; i++)
            {
                var ef = effects[i];
                if (magicRecords.Of(ef.EffectId) is not { } info) continue;
                if (info.Archetype == MagicEffectKind.Stimpak)
                {
                    var maxHp = combat.State.MaxHealth ?? 100f;
                    var heal = (float)(ef.Magnitude * Math.Max(1, ef.Duration) * maxHp / 100.0);
                    if (heal > 0f) combat.State.Heal(heal);
                }
                else if (info.ActorValue == TrackedActorValue.Health)
                {
                    var amount = (float)(ef.Magnitude * (ef.Duration > 0 ? ef.Duration : 1));
                    bool hostile = (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
                    if (hostile) combat.State.Damage(Math.Abs(amount), itemKey, null, fromPlayer: false);
                    else combat.State.Heal(Math.Abs(amount));
                }
                else if (info.ActorValueName is { Length: > 0 } avName && runtime?.Session?.Services?.ActorState is { } actorState)
                {
                    bool hostile = (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
                    var delta = hostile ? -Math.Abs(ef.Magnitude) : ef.Magnitude;
                    if (double.IsFinite(delta) && delta != 0.0)
                        actorState.ModifyActorValue(actor.RefKey, avName, ActorValueModifierKind.Temporary, delta);
                }
            }
            return true;
        }, out _);
    }

    public static bool CastMagic(
        Node3D puppet,
        ActorIdentity actor,
        ActivePackage package,
        Node scope,
        Func<PackageAnchor?, Node3D?> anchorNode)
    {
        var runtime = ScriptRuntimeAccess.Of(puppet);
        if (runtime?.Session?.Services?.ActorState is not { } actorState) return false;
        var spellKey = package.ItemAction?.FormKey;
        if (string.IsNullOrWhiteSpace(spellKey))
        {
            var spells = runtime.ActorRuntimeOverlay.SpellsOf(actor.RefKey);
            if (spells.Count > 0) spellKey = spells[0];
        }
        if (string.IsNullOrWhiteSpace(spellKey)) return false;
        var targetKey = package.Aim is { } aim && PackageAnchorResolver.AnchorRefKey(actor.RefKey, aim, scope) is { Length: > 0 } resolvedAim
            ? resolvedAim
            : package.Anchor is { } anchor && PackageAnchorResolver.AnchorRefKey(actor.RefKey, anchor, scope) is { Length: > 0 } resolvedAnchor
                ? resolvedAnchor
                : actor.RefKey;
        if (anchorNode(package.Aim ?? package.Anchor) is { } targetNode && GodotObject.IsInstanceValid(targetNode))
            NpcAnimation.TurnTo(puppet, targetNode.GlobalPosition, out _);
        return actorState.CastSpell(spellKey, actor.RefKey, targetKey);
    }
}
