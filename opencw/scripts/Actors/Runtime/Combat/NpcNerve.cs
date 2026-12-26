using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth;

internal sealed class NpcNerve
{
    private sealed record Settings(float[] Thresholds, float ModifierMin, float ModifierMax, float RefreshSeconds);

    private static readonly string[] ThresholdSettings =
        ["fConfidenceCowardly", "fConfidenceCautious", "fConfidenceAverage", "fConfidenceBrave", "fConfidenceFoolhardy"];
    private const ulong FailedReadRetryMs = 30_000;
    private static (int Session, Settings? Value, ulong RetryAt) _settings = (-1, null, 0);

    private float? _modifier;
    private bool _attacked;
    private double _next;
    private bool? _flees;
    private string? _against;
    private Node3D? _againstNode;

    public void Hit()
    {
        if (!_attacked) _next = 0;
        _attacked = true;
    }

    public void End()
    {
        _modifier = null;
        _attacked = false;
        _flees = null;
        _against = null;
        _againstNode = null;
        _next = 0;
    }

    /* Constraint: null means the settings or AI data could not be read, and the brain keeps its health rule. */
    public bool? Flees(ActorIdentity self, ActorIdentity? target, double clock)
    {
        if (target is null) return null;
        if (clock < _next && target.RefKey == _against && ReferenceEquals(target.Node, _againstNode)) return _flees;
        if (Read() is not { } settings) return null;
        _next = clock + settings.RefreshSeconds;
        _against = target.RefKey;
        _againstNode = target.Node;
        if (Confidence(self) is not { } confidence) return _flees = null;
        _modifier ??= settings.ModifierMin + (settings.ModifierMax - settings.ModifierMin) * Random.Shared.NextSingle();
        var (own, enemy) = Sides(self, target);
        var frenzied = LiveAggression.Of(self) is { } aggression && aggression >= AggressionRelations.Frenzied;
        var threshold = FleeRules.Threshold(FleeRules.Level(confidence, _modifier.Value), settings.Thresholds);
        return _flees = FleeRules.Flees(confidence, threshold, frenzied, _attacked, own, enemy);
    }

    private static Settings? Read()
    {
        if (_settings.Session == GameLoader.SessionId && (_settings.Value is not null || Time.GetTicksMsec() < _settings.RetryAt))
            return _settings.Value;
        static float? Number(string name) => (float?)(RadicleFormLookup.GameSettingFloat(name) ?? EngineDefaultSettings.Number(name));
        var thresholds = ThresholdSettings.Select(Number).ToArray();
        Settings? read = null;
        if (thresholds.All(value => value is not null)
            && Number("fCombatConfidenceModifierMin") is { } min && Number("fCombatConfidenceModifierMax") is { } max
            && Number("fCombatThreatRatioUpdateTime") is { } refresh)
            read = new Settings(thresholds.Select(value => value!.Value).ToArray(), min, max, refresh);
        else
            GD.PushWarning("NpcNerve: a confidence game setting is unread; NPCs flee on health alone.");
        _settings = (GameLoader.SessionId, read, Time.GetTicksMsec() + FailedReadRetryMs);
        return read;
    }

    /* The live value includes scripted changes and magic bonuses; the AI record stands in when there is no value. */
    private static int? Confidence(ActorIdentity actor)
    {
        int? recorded = ServicesNpcCombatRuntimePort.TryReadAiData(actor.NpcKey, out var ai,
                ex => GD.PushWarning($"NpcNerve AIDT read failed: {ex.Message}")) && ai is not null
            ? ai.Confidence
            : null;
        if (ScriptRuntimeAccess.Of(actor.Node)?.Session?.Services?.ActorState is not { } actors
            || !PlayRecordAccess.TryReadRecords(records => ActorValues.KeyFor(records, "Confidence"), out var key,
                ex => GD.PushWarning($"NpcNerve confidence key read failed: {ex.Message}"))
            || key is null)
            return recorded;
        if (actors.TryGetLiveActorValue(actor.RefKey, key, out var live) && double.IsFinite(live.CurrentValue))
            return (int)live.CurrentValue;
        return recorded is { } own && actors.TryGetActorValue(actor.RefKey, key, out var entry)
            && double.IsFinite(entry.CurrentValue - entry.BaseValue)
            ? (int)(own + (entry.CurrentValue - entry.BaseValue))
            : recorded;
    }

    private static (double Own, double Enemy) Sides(ActorIdentity self, ActorIdentity target)
    {
        var fighting = new List<(ActorIdentity Actor, string Foe)>();
        foreach (var npc in ActorRegistry.Npcs())
            if (npc.RefKey != self.RefKey && npc.RefKey != target.RefKey && GodotObject.IsInstanceValid(npc.Node)
                && npc.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain is { Engaged: true, Target: { } foe })
                fighting.Add((npc, foe));

        var allies = fighting.Where(f => f.Foe == target.RefKey).Select(f => f.Actor).Append(self).ToList();
        var keys = allies.Select(a => a.RefKey).ToHashSet();
        var enemies = fighting.Where(f => keys.Contains(f.Foe) && !keys.Contains(f.Actor.RefKey)).Select(f => f.Actor).Append(target);
        return (allies.Sum(Strength), enemies.Sum(Strength));
    }

    private static double Strength(ActorIdentity actor)
    {
        if (actor.Kind == ActorKind.Player)
        {
            if (PlayerHealth.Current is not { } vitals || (actor.Node as PlayerController)?.Weapons.Weapon is not { } weapon) return 0;
            var attack = NpcCombatProfile.From(CombatTunables.Default, weapon, 0, WorldScale.Fo4UnitsPerMeter, null).Attack;
            return FleeRules.Strength(attack.Damage, attack.Cooldown, vitals.Health);
        }
        return actor.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain is { } brain
            && ActorCombat.Of(actor.Node)?.State is { IsDead: false, Health: { } health }
            ? FleeRules.Strength(brain.Tunables.AttackDamage, brain.Tunables.AttackCooldown, health)
            : 0;
    }
}
