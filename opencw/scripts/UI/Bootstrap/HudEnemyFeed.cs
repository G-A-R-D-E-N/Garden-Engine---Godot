using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;

namespace OpenCommonwealth.UI.Bootstrap;

internal static class HudEnemyFeed
{
    private const float EnemyRange = 25f;
    private const ulong EnemyPollMs = 250;

    private static Node3D? _enemy;
    private static string _enemyName = "";
    private static bool _enemyLegendary;
    private static bool _enemyDetailsPending;
    private static ActorRelation _enemyRelation;
    private static ulong _enemyPollAt;

    internal static void PushSneak(HudState state, IUiPlayer player)
    {
        if (!player.HudSneaking || ActorRegistry.Player is not { } self)
        {
            state.Instruments.SetSneak(null, 0);
            return;
        }
        var observations = new List<SneakObservation>();
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat
                || !ActorDetection.IsActive(combat, actor.Node)) continue;
            var detection = actor.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
            var perception = actor.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
            var hostile = ActorRelations.Source.Between(actor, self) == ActorRelation.Enemy;
            var trackedPlayer = perception is not null && string.Equals(perception.TrackedSubject, self.RefKey, StringComparison.OrdinalIgnoreCase);
            var rememberedPlayer = perception is not null && perception.RemembersSubject(self.RefKey);
            var targeting = string.Equals(detection?.AggroTarget, self.RefKey, StringComparison.OrdinalIgnoreCase)
                || (trackedPlayer && perception!.Stealth == StealthState.Danger);
            var aware = rememberedPlayer || (trackedPlayer && perception!.Stealth == StealthState.Caution);
            observations.Add(new SneakObservation(hostile, targeting, aware, trackedPlayer ? perception!.Awareness : 0));
        }
        var result = SneakDetection.Evaluate(observations);
        state.Instruments.SetSneak(result.State.ToString(), result.Level);
    }

    internal static void PushEnemy(HudState state, IUiPlayer player)
    {
        var now = Time.GetTicksMsec();
        if (now - _enemyPollAt >= EnemyPollMs)
        {
            _enemyPollAt = now;
            PollEnemy(player);
        }
        var actor = _enemy is not null && GodotObject.IsInstanceValid(_enemy) ? ActorCombat.Of(_enemy) : null;
        if (_enemyRelation != ActorRelation.Enemy || actor is null || actor.State.IsDead || actor.State.Health is not { } health || actor.State.MaxHealth is not > 0)
        {
            state.Instruments.ClearEnemy();
            return;
        }
        var level = actor.State.LevelUnresolved is null ? (int?)actor.State.StateLevel : null;
        PlayerXp.EnsureCurve();
        state.Instruments.SetEnemy(_enemyName, health / actor.State.MaxHealth.Value);
        state.Instruments.SetEnemyDetails(level, _enemyLegendary, level is { } l && HudEnemyRules.ShowsSkull(l, PlayerExperience.Current.Level, PlayerXp.SkullLevelDifference));
    }

    private static void PollEnemy(IUiPlayer player)
    {
        var node = player.HudAimedNode(EnemyRange);
        if (node is null || !GodotObject.IsInstanceValid(node) || ActorCombat.Of(node) is not { } actor)
        {
            _enemy = null;
            _enemyRelation = ActorRelation.Unknown;
            return;
        }
        _enemyRelation = ActorRegistry.Player is { } self ? ActorRelations.Source.Between(actor.Identity, self) : ActorRelation.Unknown;
        if (_enemyRelation != ActorRelation.Enemy)
        {
            _enemy = null;
            _enemyDetailsPending = true;
            return;
        }
        if (node != _enemy)
        {
            _enemyName = node.Name.ToString();
            _enemyLegendary = false;
            _enemyDetailsPending = true;
        }
        if (_enemyDetailsPending && TryEnemyDetails(actor, node, out var name, out var legendary))
        {
            _enemyName = name;
            _enemyLegendary = legendary;
            _enemyDetailsPending = false;
        }
        _enemy = node;
    }

    private static bool TryEnemyDetails(ActorCombat actor, Node3D node, out string name, out bool legendary)
    {
        name = node.Name.ToString();
        legendary = false;
        var take = !GameLoader.EnvLifetime.IsReadLockHeld;
        if (take && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return false;
        try
        {
            if (GameLoader.HasLoadOrder && UiRecordSources.Current()?.Records is { } records)
            {
                if (records.Name(actor.Identity.NpcKey) is { Length: > 0 } value) name = value;
                legendary = HudEnemyRules.IsLegendary(records, actor.Identity.NpcKey);
            }
            return true;
        }
        catch (Exception) { return true; }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }
}
