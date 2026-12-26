using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PlayerPerkAbilities
{
    private const string RetestIntervalSetting = "fActiveEffectConditionUpdateInterval";

    private static PlayerVitals? _applied;
    private static bool _dirty = true;
    private static ulong _retryAt, _testAt;
    private static ushort _level;
    private static int _factions;
    private static ActorRuntimeOverlay? _overlay;
    private static long _spells;
    private static AbilityEffects? _found;
    private static ulong _testEveryMs;
    private static object? _questSession;
    private static readonly HashSet<string> _questStagesApplied = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<(string Source, string EffectId)> _activeNonAv = new();

    static PlayerPerkAbilities()
    {
        PlayerPerks.Current.Changed += () => _dirty = true;
        PlayerPerks.Current.PerkAdded += OnPerkAdded;
    }

    private static void OnPerkAdded(string perk, int rank)
    {
        if (!PlayRecordAccess.HasRecords) return;
        var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        var session = PlayHost.RuntimeOf(node)?.Session;
        var quests = session?.Services?.QuestScenes;
        if (quests is null) return;
        ResetQuestSessionIfChanged(session);
        var key = $"{perk}|{rank}";
        if (PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = Warn };
            PerkQuestStageEffects.ApplyOnAdd(reader, perk, rank, (questId, stage) =>
            {
                if (!quests.SetQuestStage(questId, stage))
                    GD.PushWarning($"PlayerPerkAbilities: quest stage {questId}:{stage} refused when adding perk {perk} rank {rank}.");
            });
            return 0;
        }, out _, Warn))
            _questStagesApplied.Add(key);
    }

    private static void ResetQuestSessionIfChanged(object? session)
    {
        if (ReferenceEquals(session, _questSession)) return;
        _questSession = session;
        _questStagesApplied.Clear();
        _activeNonAv.Clear();
    }

    private static void ReplaySeededQuestStages(RadicleRecordReader reader, object? session, OpenCommonwealth.Core.IQuestSceneService quests)
    {
        ResetQuestSessionIfChanged(session);
        foreach (var (perk, rank) in PlayerPerks.Current.RanksWithGranted)
        {
            var key = $"{perk}|{rank}";
            if (!_questStagesApplied.Add(key)) continue;
            PerkQuestStageEffects.ApplyOnAdd(reader, perk, rank, (questId, stage) =>
            {
                if (!quests.SetQuestStage(questId, stage))
                    GD.PushWarning($"PlayerPerkAbilities: quest stage {questId}:{stage} refused when replaying perk {perk} rank {rank}.");
            });
        }
    }

    public static void Refresh()
    {
        if (PlayerHealth.Current is not { } vitals) return;
        var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        var runtime = PlayHost.RuntimeOf(node);
        var overlay = runtime?.ActorRuntimeOverlay;
        var spells = overlay?.SpellRevision ?? 0;
        var session = runtime?.Session;
        var quests = session?.Services?.QuestScenes;
        var pendingQuestReplay = quests is not null && !ReferenceEquals(session, _questSession);
        var stale = _dirty || pendingQuestReplay || vitals.AwaitsAbilities || !ReferenceEquals(vitals, _applied) || _level != PlayerLevelSource.Current || _factions != PlayerFactions.Current.Version
            || !ReferenceEquals(overlay, _overlay) || spells != _spells;
        var due = _found is { Conditional: true } && Time.GetTicksMsec() >= _testAt;
        if ((!stale && !due) || Time.GetTicksMsec() < _retryAt || !PlayRecordAccess.HasRecords) return;
        RadicleRecordReader? reader = null, own = null, tester = null;
        if (!PlayRecordAccess.TryReadRecords(
                records =>
                {
                    reader = new RadicleRecordReader(records) { OnFailure = Warn };
                    own = new RadicleRecordReader(records) { OnFailure = Warn };
                    if (quests is not null) ReplaySeededQuestStages(reader, session, quests);
                    AbilityEffects found;
                    if (!stale && _found is { } kept) found = kept;
                    else
                    {
                        var listed = PlayerOwnership.PlayerBaseKey(records) is { } basis ? PerkAbilities.ListedSpells(own, RecordKey.Format(basis)) : [];
                        var added = overlay?.SpellsOf(PlayerIdentity.PlayerRefKey) ?? [];
                        found = _found = PerkAbilities.Find(reader, PlayerPerks.Current.RanksWithGranted, [.. listed, .. added], own);
                        _testEveryMs = (ulong)(Math.Max(0, GmstSettings.FloatOrNull(reader, RetestIntervalSetting) ?? 0) * 1000);
                    }
                    tester = new RadicleRecordReader(records) { OnFailure = Warn };
                    var subject = PapyrusActorServiceWiring.Subject(PlayerIdentity.PlayerRefKey, runtime?.ActiveMagicEffects, runtime?.Session?.Services?.ActorState)
                        with { HasPerk = (_, perk) => found.Held.ContainsKey(perk) };
                    var passing = found.Passing((_, rows) => ActiveSpellEffects.Met(tester, rows, subject));
                    var nonAv = found.PassingNonAv((_, rows) => ActiveSpellEffects.Met(tester, rows, subject));
                    return (Buffs: passing, NonAv: nonAv);
                },
                out var evaluated, Warn)
            || reader!.FailureCount > 0)
        {
            _retryAt = Time.GetTicksMsec() + 1000;
            return;
        }
        _dirty = own!.FailureCount > 0 || tester!.FailureCount > 0;
        if (_dirty) _retryAt = Time.GetTicksMsec() + 1000;
        _applied = vitals;
        _level = PlayerLevelSource.Current;
        _factions = PlayerFactions.Current.Version;
        _overlay = overlay;
        _spells = spells;
        _testAt = Time.GetTicksMsec() + _testEveryMs;
        vitals.SetAbilities(evaluated.Buffs, partial: _dirty);
        SyncNonAvEffects(runtime?.ActiveMagicEffects, evaluated.NonAv);
    }

    private static void SyncNonAvEffects(ActiveMagicEffects? active, IReadOnlyList<NonAvAbilityEffect> passing)
    {
        if (active is null) return;
        var desired = new HashSet<(string Source, string EffectId)>();
        var playerKey = OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey;
        foreach (var entry in passing)
        {
            var source = "ability:" + entry.SpellId;
            var key = (source, entry.EffectId);
            desired.Add(key);
            if (_activeNonAv.Contains(key)) continue;
            if (entry.Archetype == MagicEffectKind.Script)
                active.DeliveredInstantScript(playerKey, source, entry.EffectId, entry.Magnitude, playerKey);
            else if (MagicEffectArchetypes.IsStateArchetype(entry.Archetype) || MagicEffectArchetypes.IsActionArchetype(entry.Archetype))
            {
                active.Apply(playerKey, source, entry.EffectId, entry.Archetype.ToString(), entry.Magnitude > 0 ? entry.Magnitude : 1.0, double.PositiveInfinity, playerKey);
                WeaponHitEffectsHost.ApplyPlayerSpecialEffect(
                    new MagicEffectActionEvent(source, entry.EffectId, entry.Archetype, entry.Magnitude, 0, false, true, null, null),
                    ActorRegistry.Player?.Node as PlayerController);
            }
            _activeNonAv.Add(key);
        }
        var stale = new List<(string Source, string EffectId)>();
        foreach (var existing in _activeNonAv)
            if (!desired.Contains(existing)) stale.Add(existing);
        foreach (var old in stale)
        {
            active.DispelEffect(playerKey, old.Source, old.EffectId);
            WeaponHitEffectsHost.ClearSpecialStatesForSource(old.Source, old.EffectId);
            _activeNonAv.Remove(old);
        }
    }

    private static void Warn(Exception ex) => GD.PushWarning($"PlayerPerkAbilities record read failed: {ex.Message}");
}
