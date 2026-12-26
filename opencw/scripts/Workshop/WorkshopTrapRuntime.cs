using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal static class WorkshopTrapRuntime
{
    private static readonly Dictionary<string, WorkshopTrapKind> KindCache = new(StringComparer.OrdinalIgnoreCase);
    private static long _builtRevision = -1;
    private static long _powerRevision = -1;
    private static double _simSeconds;
    private static bool _hooked;

    private static void EnsureHooked()
    {
        if (_hooked) return;
        _hooked = true;
        BuiltObjectLedger.Current.Changed += OnBuiltChanged;
    }

    private static void OnBuiltChanged(BuiltChange change, string token)
    {
        if (change == BuiltChange.Repaired && !string.IsNullOrEmpty(token))
            WorkshopTrapRuntimeModel.Current.Repair(token);
    }

    internal static void Clear()
    {
        WorkshopTrapRuntimeModel.Current.Clear();
        KindCache.Clear();
        KnownTokens.Clear();
        _builtRevision = -1;
        _powerRevision = -1;
        _simSeconds = 0;
    }

    internal static void Tick(SceneTree tree, IRecordReader records, double deltaSeconds)
    {
        EnsureHooked();
        if (deltaSeconds > 0 && double.IsFinite(deltaSeconds))
            _simSeconds += deltaSeconds;
        var builtRev = BuiltObjectLedger.Current.Revision;
        var powerRev = WorkshopPowerGrid.Current.Revision;
        if (builtRev != _builtRevision || powerRev != _powerRevision)
        {
            _builtRevision = builtRev;
            _powerRevision = powerRev;
            SyncTraps(tree, records);
        }
        if (WorkshopTrapRuntimeModel.Current.Count == 0) return;
        var actors = CollectActors();
        if (actors.Count == 0) return;
        var activations = WorkshopTrapRuntimeModel.Current.Tick(_simSeconds, actors, WorkshopPowerGrid.Current.IsPowered);
        for (var i = 0; i < activations.Count; i++)
            ApplyActivation(activations[i]);
    }

    internal static bool Repair(string token)
    {
        if (!WorkshopTrapRuntimeModel.Current.Repair(token)) return false;
        NativeWorldState.Current.ClearDamage(token);
        return true;
    }

    internal static bool Rearm(string token) => WorkshopTrapRuntimeModel.Current.Rearm(token);

    private static readonly HashSet<string> KnownTokens = new(StringComparer.Ordinal);

    private static void SyncTraps(SceneTree tree, IRecordReader records)
    {
        var found = new List<(string Token, WorkshopTrapKind Kind, Vector3 Pos)>();
        var liveTokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var built in BuiltObjectLedger.Current.All)
        {
            var kind = KindOf(records, built.Base);
            if (kind == WorkshopTrapKind.None) continue;
            if (!WorkshopArtilleryRuntime.TryResolveBuiltPosition(tree, built, out var pos)) continue;
            liveTokens.Add(built.Token);
            found.Add((built.Token, kind, pos));
            WorkshopTrapRuntimeModel.Current.Register(WorkshopTrapClassifier.DefaultSpec(built.Token, kind, pos.X, pos.Y, pos.Z));
            if (WorkshopArtilleryRuntime.IsDamaged(built.Token))
                WorkshopTrapRuntimeModel.Current.MarkBroken(built.Token);
        }
        foreach (var old in KnownTokens.Where(t => !liveTokens.Contains(t)).ToArray())
            WorkshopTrapRuntimeModel.Current.Remove(old);
        KnownTokens.Clear();
        KnownTokens.UnionWith(liveTokens);
        foreach (var (token, kind, pos) in found)
        {
            var linked = FindLinkedTrap(token);
            if (linked is not null)
                WorkshopTrapRuntimeModel.Current.Register(WorkshopTrapClassifier.DefaultSpec(token, kind, pos.X, pos.Y, pos.Z, linked));
        }
    }

    private static string? FindLinkedTrap(string token)
    {
        foreach (var (a, b) in WorkshopPowerGrid.Current.Wires)
        {
            if (string.Equals(a, token, StringComparison.Ordinal) && WorkshopTrapRuntimeModel.Current.StateOf(b) is not null)
                return b;
            if (string.Equals(b, token, StringComparison.Ordinal) && WorkshopTrapRuntimeModel.Current.StateOf(a) is not null)
                return a;
        }
        return null;
    }

    private static WorkshopTrapKind KindOf(IRecordReader records, string baseKey)
    {
        if (string.IsNullOrEmpty(baseKey)) return WorkshopTrapKind.None;
        if (KindCache.TryGetValue(baseKey, out var cached)) return cached;
        var keywords = records.KeywordsOf(baseKey).Select(records.EditorId).OfType<string>();
        var kind = WorkshopTrapClassifier.Classify(keywords, records.EditorId(baseKey), records.Name(baseKey));
        KindCache[baseKey] = kind;
        return kind;
    }

    private static List<TrapActorSample> CollectActors()
    {
        var samples = new List<TrapActorSample>();
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) && player.Node.IsInsideTree())
        {
            var p = player.Node.GlobalPosition;
            var alive = PlayerHealth.Current is not { Health: <= 0 };
            samples.Add(new TrapActorSample(player.RefKey, p.X, p.Y, p.Z, alive));
        }
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(npc.Node) || !npc.Node.IsInsideTree()) continue;
            var p = npc.Node.GlobalPosition;
            samples.Add(new TrapActorSample(npc.RefKey, p.X, p.Y, p.Z, !ActorDetection.IsDead(npc)));
        }
        return samples;
    }

    private static void ApplyActivation(WorkshopTrapActivation activation)
    {
        if (activation.RequiresRepair)
            NativeWorldState.Current.AddDamage(activation.TrapToken, 100.0);
        if (activation.Damage <= 0 && activation.StaggerMagnitude <= 0) return;
        var origin = new Vector3((float)activation.X, (float)activation.Y, (float)activation.Z);
        for (var i = 0; i < activation.HitActorKeys.Count; i++)
        {
            var key = activation.HitActorKeys[i];
            if (ActorRegistry.Player is { } player && string.Equals(player.RefKey, key, StringComparison.OrdinalIgnoreCase))
            {
                if (player.Node is PlayerController controller && GodotObject.IsInstanceValid(controller))
                {
                    if (activation.Damage > 0)
                        PlayerHit.Land(player, new PlayerStrike(activation.Damage, DamageSource.Other, activation.TrapToken, origin, controller.GlobalPosition));
                    if (activation.StaggerMagnitude > 0)
                        controller.ApplyExplosionKnockdown(activation.StaggerMagnitude, ActorCombatPuppet.Knockback());
                }
                continue;
            }
            if (ActorRegistry.Find(key) is { } npc && GodotObject.IsInstanceValid(npc.Node) && ActorCombat.Of(npc.Node) is { } combat && !combat.State.IsDead)
            {
                var dir = (npc.Node.GlobalPosition - origin).Normalized();
                combat.Damage((float)activation.Damage, null, null, new ActorDamageSpec
                {
                    StaggerMagnitude = activation.StaggerMagnitude,
                    HitDirection = dir,
                    Proxy = true,
                });
            }
        }
    }
}
