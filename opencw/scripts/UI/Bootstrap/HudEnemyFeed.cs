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
    private static ulong _enemyDetailsAt;
    private const ulong EnemyDetailsRefreshMs = 1000;
    private static ActorRelation _enemyRelation;
    private static ulong _enemyPollAt;
    private static readonly List<SneakObservation> SneakObservations = new();
    private static NodePath? _detectionNodePath;
    private static NodePath? _perceptionNodePath;

    internal static void PushSneak(HudState state, IUiPlayer player)
    {
        if (!player.HudSneaking || ActorRegistry.Player is not { } self)
        {
            state.Instruments.SetSneak(null, 0);
            return;
        }
        SneakObservations.Clear();
        var npcs = ActorRegistry.Npcs();
        var detPath = _detectionNodePath ??= new(ActorDetection.NodeName);
        var perPath = _perceptionNodePath ??= new(ActorPerception.NodeName);
        for (int i = 0; i < npcs.Length; i++)
        {
            var actor = npcs[i];
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat
                || !ActorDetection.IsActive(combat, actor.Node)) continue;
            var detection = actor.Node.GetNodeOrNull<ActorDetection>(detPath);
            var perception = actor.Node.GetNodeOrNull<ActorPerception>(perPath);
            var hostile = ActorRelations.Source.Between(actor, self) == ActorRelation.Enemy;
            var trackedPlayer = perception is not null && string.Equals(perception.TrackedSubject, self.RefKey, StringComparison.OrdinalIgnoreCase);
            var rememberedPlayer = perception is not null && perception.RemembersSubject(self.RefKey);
            var targeting = string.Equals(detection?.AggroTarget, self.RefKey, StringComparison.OrdinalIgnoreCase)
                || (trackedPlayer && perception!.Stealth == StealthState.Danger);
            var aware = rememberedPlayer || (trackedPlayer && perception!.Stealth == StealthState.Caution);
            SneakObservations.Add(new SneakObservation(hostile, targeting, aware, trackedPlayer ? perception!.Awareness : 0));
        }
        var result = SneakDetection.Evaluate(SneakObservations);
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
        if (actor is null || actor.State.IsDead || actor.State.Health is not { } health || actor.State.MaxHealth is not { } maxHealth || maxHealth <= 0)
        {
            state.Instruments.ClearEnemy();
            return;
        }
        var hostile = _enemyRelation == ActorRelation.Enemy;
        if (!hostile && health >= maxHealth)
        {
            state.Instruments.ClearEnemy();
            return;
        }
        var level = actor.State.LevelUnresolved is null ? (int?)actor.State.StateLevel : null;
        PlayerXp.EnsureCurve();
        state.Instruments.SetEnemy(_enemyName, health / maxHealth);
        state.Instruments.SetEnemyDetails(level, _enemyLegendary, level is { } l && HudEnemyRules.ShowsSkull(l, PlayerExperience.Current.Level, PlayerXp.SkullLevelDifference), hostile);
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
        var hostile = _enemyRelation == ActorRelation.Enemy;
        var damaged = actor.State.Health is { } h && actor.State.MaxHealth is { } m && m > 0 && h < m;
        if (!hostile && !damaged)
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
        if ((_enemyDetailsPending || Time.GetTicksMsec() >= _enemyDetailsAt) && TryEnemyDetails(actor, node, out var name, out var legendary))
        {
            _enemyName = name;
            _enemyLegendary = legendary;
            _enemyDetailsPending = false;
            _enemyDetailsAt = Time.GetTicksMsec() + EnemyDetailsRefreshMs;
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
                var nameKey = ActorTemplateChoices.Current.Root(actor.Identity.NpcKey, actor.Identity.RefKey, Radicle.Interop.Native.NpcTemplateSlot.BaseData);
                if (records.Name(nameKey) is { Length: > 0 } value) name = value;
                legendary = LegendaryTemplates.IsLegendary(records, actor.Identity.NpcKey, actor.Identity.RefKey,
                    (form, keyword) => EngineLiveState.Store.Keywords?.Changed(form, keyword));
            }
            return true;
        }
        catch (Exception) { return true; }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }
}
