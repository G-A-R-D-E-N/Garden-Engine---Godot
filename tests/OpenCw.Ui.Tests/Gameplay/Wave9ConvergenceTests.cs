using System;
using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class Wave9ConvergenceTests
{
    [Fact]
    public void CompanionCommandRules_gate_lockpick_and_hack_by_dogmeat_pin_lock_and_skill()
    {
        var dogmeatLock = CompanionCommandRules.EvaluateLockpick(isDogmeat: true, isLocked: true, hasBobbyPin: true, lockLevelTier: 0, lockpickSkill: 100);
        Assert.False(dogmeatLock.Allowed);
        Assert.Contains("Dogmeat", dogmeatLock.Message, StringComparison.OrdinalIgnoreCase);

        var unlocked = CompanionCommandRules.EvaluateLockpick(isDogmeat: false, isLocked: false, hasBobbyPin: true, lockLevelTier: 0, lockpickSkill: 100);
        Assert.False(unlocked.Allowed);

        var noPin = CompanionCommandRules.EvaluateLockpick(isDogmeat: false, isLocked: true, hasBobbyPin: false, lockLevelTier: 0, lockpickSkill: 100);
        Assert.False(noPin.Allowed);
        Assert.Contains("bobby pin", noPin.Message, StringComparison.OrdinalIgnoreCase);

        var tooComplex = CompanionCommandRules.EvaluateLockpick(isDogmeat: false, isLocked: true, hasBobbyPin: true, lockLevelTier: 3, lockpickSkill: 50);
        Assert.False(tooComplex.Allowed);

        var okLock = CompanionCommandRules.EvaluateLockpick(isDogmeat: false, isLocked: true, hasBobbyPin: true, lockLevelTier: 2, lockpickSkill: 75);
        Assert.True(okLock.Allowed);

        Assert.False(CompanionCommandRules.EvaluateHack(isDogmeat: true, isLocked: true).Allowed);
        Assert.False(CompanionCommandRules.EvaluateHack(isDogmeat: false, isLocked: false).Allowed);
        Assert.True(CompanionCommandRules.EvaluateHack(isDogmeat: false, isLocked: true).Allowed);
    }

    [Fact]
    public void ActorState_paralysis_blocks_act_move_and_attack_without_unconscious()
    {
        var state = new ActorState(level: 10, levelUnresolved: null);
        state.SetHealth(100f);
        Assert.True(state.CanAct);
        Assert.True(state.CanMove);
        Assert.True(state.CanAttack);

        Assert.True(state.SetParalyzed(true));
        Assert.False(state.SetParalyzed(true));
        Assert.True(state.Paralyzed);
        Assert.False(state.Unconscious);
        Assert.False(state.CanAct);
        Assert.False(state.CanMove);
        Assert.False(state.CanAttack);

        Assert.True(state.SetParalyzed(false));
        Assert.False(state.Paralyzed);
        Assert.True(state.CanAct);
        Assert.True(state.CanMove);
        Assert.True(state.CanAttack);
    }

    [Fact]
    public void VitalsEffects_EmitPresentation_forwards_target_ref_key()
    {
        MagicEffectPresentationEvent? seen = null;
        var sink = new RecordingSink(ev => seen = ev);
        var info = new MagicEffectInfo(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health)
        {
            HitShaderKey = "efsh:fire",
            HitEffectArtKey = "arto:hit",
            SoundHitKey = "sndr:hit",
        };

        VitalsEffects.EmitPresentation(sink, "ench:1", "mgef:fire", info, "Start", 4.0, "000123:Fallout4.esm");
        Assert.NotNull(seen);
        Assert.Equal("000123:Fallout4.esm", seen!.TargetRefKey);
        Assert.Equal("efsh:fire", seen.HitShaderKey);

        VitalsEffects.EmitPresentation(sink, "ench:1", "mgef:fire", info, "Expire", 0.0);
        Assert.Null(seen!.TargetRefKey);
    }

    [Fact]
    public void LoversEmbrace_game_hours_expires_after_8_game_hours_and_persists()
    {
        var state = new IdiotSavantState();
        // Activate at game hour 10.0 for 8.0 game hours -> ends at 18.0 game hours.
        state.ActivateLoversEmbraceGameHours(10.0);
        Assert.True(state.IsLoversEmbraceActiveAtGameHours(10.5));
        Assert.True(state.HasActiveBuff(nowSeconds: 100.0, nowGameHours: 17.9));
        Assert.False(state.IsLoversEmbraceActiveAtGameHours(18.0));
        // Real-time seconds alone do NOT keep the game-hour buff alive.
        Assert.False(state.IsLoversEmbraceActive(100.0));

        // XP scales by exactly 1.15x (not double-stacked) during the 8 game-hour window.
        var boosted = state.ResolveExperience(100.0, 0, 5, 0.9, nowSeconds: 100.0, isKill: false, out _, nowGameHours: 12.0);
        Assert.Equal(115.0, boosted, 4);
        var expired = state.ResolveExperience(100.0, 0, 5, 0.9, nowSeconds: 100.0, isKill: false, out _, nowGameHours: 18.5);
        Assert.Equal(100.0, expired, 4);

        // Save/load preserves remaining game hours.
        var sections = state.Sections(nowSeconds: 100.0, nowGameHours: 13.0);
        var restored = new IdiotSavantState();
        restored.Apply(sections, nowSeconds: 500.0, nowGameHours: 24.0);
        Assert.Equal(5.0, restored.LoversEmbraceRemainingGameHours(24.0), 4);
        Assert.True(restored.IsLoversEmbraceActiveAtGameHours(28.5));
        Assert.False(restored.IsLoversEmbraceActiveAtGameHours(29.0));
    }

    [Fact]
    public void Scrapper_highlight_gates_by_rank2_and_Dogmeat_search_picks_nearest_candidate()
    {
        var prevChecker = ComponentSearchTags.ItemTagChecker;
        ComponentSearchTags.Current.Clear();
        try
        {
            const string junkId = "000333:Fallout4.esm";
            ComponentSearchTags.ItemTagChecker = id => string.Equals(id, junkId, StringComparison.OrdinalIgnoreCase);
            Assert.False(ComponentSearchTags.ShouldHighlightForScrapper(junkId, 0));
            Assert.False(ComponentSearchTags.ShouldHighlightForScrapper(junkId, 1));
            Assert.True(ComponentSearchTags.ShouldHighlightForScrapper(junkId, 2));
            Assert.False(ComponentSearchTags.ShouldHighlightForScrapper("000999:Fallout4.esm", 2));
        }
        finally
        {
            ComponentSearchTags.ItemTagChecker = prevChecker;
            ComponentSearchTags.Current.Clear();
        }

        var candidates = new DogmeatSearchCandidate[]
        {
            new("far_item", DogmeatSearchKind.Item, 25, 0, 0),
            new("near_item", DogmeatSearchKind.Item, 4, 0, 0),
            new("container", DogmeatSearchKind.Container, 2, 0, 0),
            new("enemy", DogmeatSearchKind.Enemy, 1, 0, 0),
        };
        Assert.Equal("near_item", DogmeatBehaviorRules.PickSearchTarget(0, 0, 0, candidates, DogmeatSearchKind.Item)?.RefKey);
        Assert.Equal("container", DogmeatBehaviorRules.PickSearchTarget(0, 0, 0, candidates, DogmeatSearchKind.Container)?.RefKey);
        Assert.Equal("enemy", DogmeatBehaviorRules.PickSearchTarget(0, 0, 0, candidates, DogmeatSearchKind.Enemy)?.RefKey);
    }

    private sealed class RecordingSink(Action<MagicEffectPresentationEvent> onStage) : IMagicEffectPresentation
    {
        public void OnStage(MagicEffectPresentationEvent ev) => onStage(ev);
    }
}
