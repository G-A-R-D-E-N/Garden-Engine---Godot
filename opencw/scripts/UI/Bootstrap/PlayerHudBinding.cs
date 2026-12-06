using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Hud;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.UI.Bootstrap;

public static class PlayerHudBinding
{
    private const float EnemyRange = 25f;
    private const ulong LocationPollMs = 1000;
    private const ulong EnemyPollMs = 250;

    private static readonly List<int> EffectFrames = new();
    private static ulong _locationAt;
    private static Node3D? _enemy;
    private static string _enemyName = "";
    private static bool _enemyLegendary;
    private static bool _enemyDetailsPending;
    private static ActorRelation _enemyRelation;
    private static ulong _enemyPollAt;

    // Requires: Health stays hidden until PlayerHealth.Current exists, so the bar never shows a made-up value.
    public static void Configure(HudState state, PlayerController player)
    {
        state.Settings.SetEnabled(HudElement.Health, false);
        Vitals.Reset();
        if (player.GetParent() is TestLevelHud)
            state.Settings.SetEnabled(HudElement.Crosshair, false);
    }

    private static readonly HudVitalsFeed Vitals = new();

    public static void Push(HudState state, PlayerController player, KeyBindingModel keys)
    {
        Vitals.Push(state, PlayerHealth.Current);
        state.Instruments.SetRadiationRate(PlayerHealth.Current?.RadsRate ?? 0);
        state.SetActionPoints(player.ActionPoints, player.MaxActionPoints);
        player.Weapons.SyncHud(state);
        PushEnemy(state, player);
        PushSneak(state, player);
        PushEffects(state);
        if (Time.GetTicksMsec() - _locationAt > LocationPollMs)
        {
            _locationAt = Time.GetTicksMsec();
            if (PipBoyStatusFeed.Location(player) is { } place) state.Location.Set(place);
        }
        state.SetHeading(-Mathf.RadToDeg(player.Rotation.Y));
        if (player.AimedPrompt() is { } prompt && player.CarriedName().Length == 0)
        {
            state.SetInteraction(prompt.Verb, prompt.Target, keys.Get("interact", InputDevice.Keyboard, BindingSlot.Primary) ?? "E",
                player.AimedHoldProgress(), prompt.Icon, prompt.Notice);
            if (state.Crosshair == CrosshairState.Default) state.Crosshair = CrosshairState.Interactable;
        }
        else
        {
            state.ClearInteraction();
            if (state.Crosshair == CrosshairState.Interactable) state.Crosshair = CrosshairState.Default;
        }
    }

    private static void PushSneak(HudState state, PlayerController player)
    {
        if (!player.IsCrouching || ActorRegistry.Player is not { } self)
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
            var targeting = string.Equals(detection?.Target, self.RefKey, StringComparison.OrdinalIgnoreCase);
            var aware = perception?.HasMemory == true && string.Equals(perception.LastKnownSubject, self.RefKey, StringComparison.OrdinalIgnoreCase);
            observations.Add(new SneakObservation(hostile, targeting, aware, perception?.Awareness ?? 0));
        }
        var result = SneakDetection.Evaluate(observations);
        state.Instruments.SetSneak(result.State.ToString(), result.Level);
    }

    // Constraint: ActiveBuff carries no item category, so every timed buff shows the chem icon frame.
    private static void PushEffects(HudState state)
    {
        EffectFrames.Clear();
        for (var i = 0; i < (PlayerHealth.Current?.Buffs.Count ?? 0); i++)
            EffectFrames.Add(HudEffectIcon.Chems);
        state.Instruments.SetEffectIcons(EffectFrames);
    }

    // Constraint: the long aim pick and the relation lookup run at most every EnemyPollMs, so a changed relation shows within one poll.
    private static void PushEnemy(HudState state, PlayerController player)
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
        var level = actor.State.LevelUnresolved is null ? (int?)actor.State.Level : null;
        PlayerXp.EnsureCurve();
        state.Instruments.SetEnemy(_enemyName, health / actor.State.MaxHealth.Value);
        state.Instruments.SetEnemyDetails(level, _enemyLegendary, level is { } l && HudEnemyRules.ShowsSkull(l, PlayerExperience.Current.Level, PlayerXp.SkullLevelDifference));
    }

    private static void PollEnemy(PlayerController player)
    {
        var node = player.AimedAt(EnemyRange);
        if (node is null || !GodotObject.IsInstanceValid(node) || ActorCombat.Of(node) is not { } actor)
        {
            _enemy = null;
            _enemyRelation = ActorRelation.Unknown;
            return;
        }
        _enemyRelation = ActorRegistry.Player is { } self ? ActorRelations.Source.Between(actor.Identity, self) : ActorRelation.Unknown;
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

    public static IDisposable AttachQuestHud(HudRoot hud, GameSession session) =>
        new QuestHudSubscription(hud, session);

    private static string? QuestName(string questKey)
    {
        return PlayHost.TryReadRecords(_ => UiRecordSources.Current()?.Records.Name(questKey) is { Length: > 0 } name ? name.Trim() : null, out var questName, ex => GD.PushWarning($"PlayerHudBinding.QuestName record read failed: {ex.Message}")) ? questName : null;
    }

    private sealed class QuestHudSubscription : IDisposable
    {
        private readonly HudRoot _hud;
        private readonly GameSession _session;
        private readonly HashSet<string> _startGameQuests = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _objectiveDisplayedQuests = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public QuestHudSubscription(HudRoot hud, GameSession session)
        {
            _hud = hud;
            _session = session;
            foreach (var entry in session.QuestStartup)
            {
                if (entry.StartGameEnabled)
                    _startGameQuests.Add(entry.Quest);
            }
            _session.QuestStages.ObjectiveChanged += OnObjectiveChanged;
            _session.QuestStages.StateRestored += OnStateRestored;
            _session.QuestStages.QuestStarted += OnQuestStarted;
            _session.QuestStages.QuestCompleted += OnQuestCompleted;
            _session.QuestStages.QuestReset += OnQuestReset;
            try { RefreshActiveObjective(); }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void OnStateRestored()
        {
            if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
            _objectiveDisplayedQuests.Clear();
            foreach (var entry in _session.QuestStages.Capture().Quests)
                if (entry.Objectives is { } objectives && objectives.Any(objective => objective.Displayed))
                    _objectiveDisplayedQuests.Add(entry.Quest);
            RefreshActiveObjective();
        }

        private void OnQuestStarted(string quest)
        {
            if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
            if (_session.StartingNewGame || _startGameQuests.Contains(quest)) return;
            if (QuestName(quest) is { Length: > 0 } name && HudQuestToastPolicy.ShouldToastStarted(name, false, false))
                _hud.Toasts.Post($"Started: {name}", ToastKind.Quest);
        }

        private void OnQuestCompleted(string quest)
        {
            if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
            if (QuestName(quest) is { Length: > 0 } name
                && HudQuestToastPolicy.ShouldToastCompleted(name, _startGameQuests.Contains(quest), _objectiveDisplayedQuests.Contains(quest)))
                _hud.Toasts.Post($"Completed: {name}", ToastKind.Quest);
            RefreshActiveObjective();
        }

        private void OnQuestReset(string quest)
        {
            if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
            _objectiveDisplayedQuests.Remove(quest);
            RefreshActiveObjective();
        }

        private void OnObjectiveChanged(QuestObjectiveChange change)
        {
            if (_disposed || !GodotObject.IsInstanceValid(_hud)) return;
            var text = RadicleFormLookup.QuestObjectiveText(change.Quest, change.Objective);
            if (change.Displayed && !change.Completed && !change.Failed)
            {
                _objectiveDisplayedQuests.Add(change.Quest);
                if (!string.IsNullOrEmpty(text))
                {
                    _hud.State.SetObjective(text);
                    _hud.Toasts.Post(text, ToastKind.Quest);
                }
                return;
            }
            if (change.Completed && !string.IsNullOrEmpty(text))
                _hud.Toasts.Post($"Completed: {text}", ToastKind.Quest);
            else if (change.Failed && !string.IsNullOrEmpty(text))
                _hud.Toasts.Post($"Failed: {text}", ToastKind.Quest);
            RefreshActiveObjective();
        }

        private void RefreshActiveObjective()
        {
            foreach (var (quest, objective) in _session.QuestStages.ActiveObjectives())
            {
                if (RadicleFormLookup.QuestObjectiveText(quest, objective) is { Length: > 0 } text)
                {
                    _hud.State.SetObjective(text);
                    return;
                }
            }
            _hud.State.SetObjective(null);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _session.QuestStages.ObjectiveChanged -= OnObjectiveChanged;
            _session.QuestStages.StateRestored -= OnStateRestored;
            _session.QuestStages.QuestStarted -= OnQuestStarted;
            _session.QuestStages.QuestCompleted -= OnQuestCompleted;
            _session.QuestStages.QuestReset -= OnQuestReset;
            if (GodotObject.IsInstanceValid(_hud))
                _hud.State.SetObjective(null);
        }
    }
}
