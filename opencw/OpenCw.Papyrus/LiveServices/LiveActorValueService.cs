using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.LiveServices;

public readonly record struct LiveActorLife(bool Dead, bool BleedingOut);

public sealed record LiveActorFacts(IActorBaseHost Base, IActorRecordFacts Records, IActorMovementHost Movement,
    Func<(string BaseKey, int Sex)?>? Player = null, Func<int>? PlayerLevel = null, Func<string, string, bool>? RecordSpell = null);

public sealed record LiveActorCombat(IActorCombatControl Control, IActorRelations Relations, IPlayerEnemyFactions Enemies, IActorValueFormLookup? ValueForms = null);

public sealed record LiveActorRuntime(
    ActorRuntimeOverlay Overlay,
    IActorStateAccess? State = null,
    Action<string>? Log = null,
    IPerkNativeHost? Perks = null,
    ITeammateNativeHost? Teammates = null,
    IXpNativeHost? Xp = null,
    Func<string, IReadOnlyList<EngineObjectReference>>? CombatTargets = null,
    Func<string, bool>? ReevaluatePackage = null,
    Func<string, bool>? IsTalking = null,
    Func<string, string?>? CurrentPackage = null,
    MagicEffectApplication? Spells = null,
    Func<string, string, bool>? CarriedEffect = null);

public sealed record LiveActorHosts(
    Func<string, LiveActorLife?>? Life = null,
    LiveActorFacts? Facts = null,
    LiveActorCombat? Combat = null,
    LiveActorRuntime? Runtime = null);

public sealed class LiveActorValueService(
    IActorStateService state, ActorValueOverlay overlay, ActiveMagicEffects magic, ActorValueBaseReader baseReader,
    LiveActorHosts? hosts = null) : IActorStateService
{
    private readonly Func<string, LiveActorLife?>? life = hosts?.Life;
    private readonly LiveActorFacts? facts = hosts?.Facts;
    private readonly LiveActorCombat? combat = hosts?.Combat;
    private readonly LiveActorRuntime? runtime = hosts?.Runtime;

    public bool AddActorSpell(string actor, string spell)
    {
        if (runtime is null) return state.AddActorSpell(actor, spell);
        var added = runtime.Overlay.AddSpell(actor, spell);
        runtime.Log?.Invoke($"Actor.AddSpell {actor} spell={spell} added={added}");
        return added;
    }

    public bool CastSpell(string spell, string caster, string target)
    {
        if (runtime?.Spells is not { } spells) return state.CastSpell(spell, caster, target);
        var applied = spells.Apply(spell, caster, target);
        if (!applied) runtime.Log?.Invoke($"Spell.Cast {spell} caster={caster} target={target} applied=false");
        return applied;
    }

    public bool HasActorSpell(string actor, string spell) => runtime is null
        ? state.HasActorSpell(actor, spell)
        : runtime.Overlay.HasSpell(actor, spell) || facts?.RecordSpell?.Invoke(actor, spell) == true;

    public bool RemoveActorSpell(string actor, string spell) =>
        runtime is null ? state.RemoveActorSpell(actor, spell) : runtime.Overlay.RemoveSpell(actor, spell);

    public bool HasActorMagicEffect(string actor, string effect) => magic.Capture().Any(entry =>
        string.Equals(entry.Target, actor, StringComparison.OrdinalIgnoreCase) && string.Equals(entry.Effect, effect, StringComparison.OrdinalIgnoreCase))
        || runtime?.CarriedEffect?.Invoke(actor, effect) == true;

    public bool DispelActorSpell(string actor, string spell) => magic.Dispel(actor, spell) > 0;

    public bool IsActorDoingFavor(string actor) => runtime is null ? state.IsActorDoingFavor(actor) : runtime.Overlay.IsDoingFavor(actor);

    public void SetActorDoingFavor(string actor, bool doingFavor, bool workshopMode)
    {
        if (runtime is null)
        {
            state.SetActorDoingFavor(actor, doingFavor, workshopMode);
            return;
        }
        runtime.Overlay.SetDoingFavor(actor, doingFavor, workshopMode);
        runtime.Log?.Invoke($"Actor.SetDoingFavor {actor} doingFavor={doingFavor} workshopMode={workshopMode}");
    }

    public void SetActorDontMove(string actor, bool dontMove)
    {
        if (runtime is null)
        {
            state.SetActorDontMove(actor, dontMove);
            return;
        }
        runtime.Overlay.SetDontMove(actor, dontMove);
        runtime.Log?.Invoke($"Actor.SetDontMove {actor} dontMove={dontMove}");
    }

    public void SetActorRestrained(string actor, bool restrained)
    {
        if (runtime is null)
        {
            state.SetActorRestrained(actor, restrained);
            return;
        }
        runtime.Overlay.SetRestrained(actor, restrained);
        runtime.Log?.Invoke($"Actor.SetRestrained {actor} restrained={restrained}");
    }

    public void SetActorAiEnabled(string actor, bool enabled, bool pauseVoice)
    {
        if (runtime is null)
        {
            state.SetActorAiEnabled(actor, enabled, pauseVoice);
            return;
        }
        runtime.Overlay.SetAiEnabled(actor, enabled);
        runtime.Log?.Invoke($"Actor.EnableAI {actor} enabled={enabled} pauseVoice={pauseVoice}");
    }

    public void SetActorAllowsPcDialogue(string actor, bool allow)
    {
        if (runtime is null)
        {
            state.SetActorAllowsPcDialogue(actor, allow);
            return;
        }
        runtime.Overlay.SetAllowPcDialogue(actor, allow);
        runtime.Log?.Invoke($"Actor.AllowPCDialogue {actor} allow={allow}");
    }

    public bool IsActorGhost(string actor) => runtime is null ? state.IsActorGhost(actor) : runtime.Overlay.IsGhost(actor);

    public void SetActorGhost(string actor, bool ghost)
    {
        if (runtime is null)
        {
            state.SetActorGhost(actor, ghost);
            return;
        }
        runtime.Overlay.SetGhost(actor, ghost);
        runtime.Log?.Invoke($"Actor.SetGhost {actor} ghost={ghost}");
    }

    public bool TrySetActorStateFlag(string actor, int flag, bool value) =>
        runtime?.State is { } access ? access.TrySet(actor, (ActorStateFlag)flag, value) : state.TrySetActorStateFlag(actor, flag, value);

    public bool TryGetActorStateQuery(string actor, int query, out bool value) =>
        runtime?.State is { } access ? access.TryGet(actor, (ActorStateQuery)query, out value) : state.TryGetActorStateQuery(actor, query, out value);

    public bool TryAddActorPerk(string actor, string perk)
    {
        if (runtime?.Perks is not { } perks) return state.TryAddActorPerk(actor, perk);
        if (!perks.IsPlayer(actor)) return false;
        perks.Add(perk);
        return true;
    }

    public bool TryRemoveActorPerk(string actor, string perk)
    {
        if (runtime?.Perks is not { } perks) return state.TryRemoveActorPerk(actor, perk);
        if (!perks.IsPlayer(actor)) return false;
        perks.Remove(perk);
        return true;
    }

    public bool HasActorPerk(string actor, string perk) =>
        runtime?.Perks is { } perks ? perks.IsPlayer(actor) && perks.Has(perk) : state.HasActorPerk(actor, perk);

    public void SetActorPlayerTeammate(string actor, bool teammate, bool givePlayerXp)
    {
        if (runtime?.Teammates is not { } teammates)
        {
            state.SetActorPlayerTeammate(actor, teammate, givePlayerXp);
            return;
        }
        teammates.SetTeammate(actor, teammate);
        teammates.GiveXp(actor, teammate && givePlayerXp);
    }

    public bool IsActorPlayerTeammate(string actor) =>
        runtime?.Teammates is { } teammates ? teammates.IsTeammate(actor) : state.IsActorPlayerTeammate(actor);

    public IReadOnlyList<EngineRefHandle> PlayerFollowers() => runtime?.Teammates is { } teammates
        ? teammates.Followers().Select(key => ActorServiceNativeKeys.Typed(key, "Actor")).ToArray()
        : state.PlayerFollowers();

    public void RewardPlayerXp(long amount, bool direct)
    {
        if (runtime?.Xp is not { } xp)
        {
            state.RewardPlayerXp(amount, direct);
            return;
        }
        xp.Reward(amount, direct);
    }

    public long GetXpForLevel(int level) =>
        runtime?.Xp is { } xp ? xp.TotalForLevel(level) : state.GetXpForLevel(level);


    public bool IsActorAlive(string actor) => life is null ? state.IsActorAlive(actor) : life(actor) is { Dead: false };
    public bool IsActorDead(string actor) => life is null ? state.IsActorDead(actor) : life(actor) is { Dead: true };
    public bool TryGetActorDead(string actor, out bool dead)
    {
        if (life is null) return state.TryGetActorDead(actor, out dead);
        var known = life(actor);
        dead = known is { Dead: true };
        return known is not null;
    }
    public bool IsActorUnconscious(string actor) => state.IsActorUnconscious(actor);
    public bool IsActorBleedingOut(string actor) => life is null ? state.IsActorBleedingOut(actor) : life(actor) is { BleedingOut: true };
    public bool IsActorInCombat(string actor) => state.IsActorInCombat(actor);
    public bool IsActorSneaking(string actor) => state.IsActorSneaking(actor);
    public bool IsActorTalking(string actor) => runtime?.IsTalking is { } talking ? talking(actor) : state.IsActorTalking(actor);
    public bool EvaluatePackages(string actor)
    {
        if (runtime?.ReevaluatePackage is not { } reevaluate) return state.EvaluatePackages(actor);
        if (reevaluate(actor) || state.EvaluatePackages(actor)) return true;
        runtime.Log?.Invoke($"Actor.EvaluatePackage on {actor} reached no package runner");
        return false;
    }
    public bool MoveToPackageLocation(string actor)
    {
        runtime?.Overlay.RequestPackagePlacement(actor);
        return EvaluatePackages(actor);
    }
    public string? CurrentPackageOf(string actor)
    {
        var package = runtime?.CurrentPackage?.Invoke(actor);
        if (package is null) runtime?.Log?.Invoke($"Actor.GetCurrentPackage on {actor} found no loaded package runner with a running package record; returns None");
        return package;
    }
    public bool KillActor(string actor, string? killerRefKey = null) => state.KillActor(actor, killerRefKey);
    public bool ResurrectActor(string actor) => state.ResurrectActor(actor);
    public bool SetPlayerAiDriven(bool driven) => state.SetPlayerAiDriven(driven);
    public int GetDifficulty() => state.GetDifficulty();

    public bool TryGetActorValue(string actor, string value, out ActorValueEntry entry)
    {
        entry = default;
        if (!Valid(actor, value) || Read(actor, value) is not { } current) return false;
        var bonus = magic.Bonus(actor, value);
        entry = new ActorValueEntry(value, current.Base, current.Current + bonus, current.Damage,
            current.Temporary + bonus, current.Permanent);
        return true;
    }

    public bool SetActorValue(string actor, string value, double amount)
    {
        if (!Valid(actor, value) || !double.IsFinite(amount)) return false;
        overlay.Set(actor, value, amount);
        return true;
    }

    public bool DamageActorValue(string actor, string value, double amount) =>
        amount >= 0 && ModifyActorValue(actor, value, ActorValueModifierKind.Damage, -amount);

    public bool RestoreActorValue(string actor, string value, double amount) =>
        amount >= 0 && ModifyActorValue(actor, value, ActorValueModifierKind.Damage, amount);

    public bool ModifyActorValue(string actor, string value, ActorValueModifierKind kind, double delta)
    {
        if (!Valid(actor, value) || !double.IsFinite(delta) || !Enum.IsDefined(kind) || Read(actor, value) is not { } current) return false;
        var updated = kind switch
        {
            ActorValueModifierKind.Permanent => current with { Permanent = current.Permanent + delta },
            ActorValueModifierKind.Temporary => current with { Temporary = current.Temporary + delta },
            _ => current with { Damage = Math.Min(0, current.Damage + delta) },
        };
        if (!double.IsFinite(updated.Permanent) || !double.IsFinite(updated.Temporary) ||
            !double.IsFinite(updated.Damage) || !double.IsFinite(updated.Current)) return false;
        overlay.Seed(actor, value, current.Base);
        overlay.Modify(actor, value, kind switch
        {
            ActorValueModifierKind.Permanent => ActorValueModifier.Permanent,
            ActorValueModifierKind.Temporary => ActorValueModifier.Temporary,
            _ => ActorValueModifier.Damage,
        }, delta);
        return true;
    }

    private ActorValueState? Read(string actor, string value) => overlay.State(actor, value) ??
        (baseReader(actor, value, out _) is { } amount && double.IsFinite(amount) ? new ActorValueState(amount, 0, 0, 0) : null);

    private static bool Valid(string actor, string value) => !string.IsNullOrWhiteSpace(actor) && !string.IsNullOrWhiteSpace(value);

    public bool TrySetActorBaseFlag(string baseKey, int flag, bool value) =>
        facts is null ? state.TrySetActorBaseFlag(baseKey, flag, value) : facts.Base.TrySetFlag(baseKey, (ActorBaseFlag)flag, value);

    public bool TryGetActorBaseFlag(string baseKey, int flag, out bool value) =>
        facts is null ? state.TryGetActorBaseFlag(baseKey, flag, out value) : facts.Base.TryGetFlag(baseKey, (ActorBaseFlag)flag, out value);

    public bool TryGetActorLevel(string actor, out int level)
    {
        if (facts?.PlayerLevel is { } playerLevel && Scenes.FormKeyComparer.Instance.Equals(actor, Scenes.SceneRuntime.PlayerRefKey))
        {
            level = playerLevel();
            return true;
        }
        return facts is null ? state.TryGetActorLevel(actor, out level) : facts.Records.TryLevelOf(actor, out level);
    }

    public bool TryGetActorBaseSex(string baseKey, out int sex)
    {
        if (facts?.Player?.Invoke() is { } player && Scenes.FormKeyComparer.Instance.Equals(baseKey, player.BaseKey))
        {
            sex = player.Sex;
            return true;
        }
        return facts is null ? state.TryGetActorBaseSex(baseKey, out sex) : facts.Records.TrySexOf(baseKey, out sex);
    }

    public bool TryIsActorChild(string actor, out bool child) =>
        facts is null ? state.TryIsActorChild(actor, out child) : facts.Records.TryIsChild(actor, out child);

    public bool TryGetActorMovement(string actor, int query, out bool value) =>
        facts is null ? state.TryGetActorMovement(actor, query, out value) : facts.Movement.TryGet(actor, (ActorMovementQuery)query, out value);

    public bool TryKillActor(string actor, string? killer)
    {
        if (combat is null) return state.TryKillActor(actor, killer);
        if (!combat.Control.Kill(actor, killer)) return false;
        if (life?.Invoke(actor) is not { Dead: false }) state.KillActor(actor, killer);
        return true;
    }

    public bool TryResurrectActor(string actor)
    {
        if (combat is null) return state.TryResurrectActor(actor);
        if (!combat.Control.Resurrect(actor)) return false;
        if (life?.Invoke(actor) is not { Dead: true }) state.ResurrectActor(actor);
        return true;
    }

    public bool TryGetActorInCombat(string actor, out bool inCombat)
    {
        if (combat is null) return state.TryGetActorInCombat(actor, out inCombat);
        inCombat = false;
        if (!combat.Control.IsLive(actor)) return false;
        inCombat = combat.Control.TryIsInCombat(actor, out var value) && value;
        return true;
    }

    public bool TryStartActorCombat(string actor, string target) =>
        combat is null ? state.TryStartActorCombat(actor, target) : combat.Control.StartCombat(actor, target);

    public bool TryStopActorCombat(string actor)
    {
        if (combat is null) return state.TryStopActorCombat(actor);
        if (!combat.Control.IsLive(actor)) return false;
        combat.Control.StopCombat(actor);
        return true;
    }

    public bool TryStopCombatAgainstActor(string actor) =>
        combat is null ? state.TryStopCombatAgainstActor(actor) : combat.Control.StopCombatAgainst(actor);

    public bool TryGetActorUnconscious(string actor, out bool unconscious)
    {
        if (combat is null) return state.TryGetActorUnconscious(actor, out unconscious);
        unconscious = false;
        if (!combat.Control.IsLive(actor)) return false;
        unconscious = combat.Control.TryIsUnconscious(actor, out var value) && value;
        return true;
    }

    public bool TrySetActorUnconscious(string actor, bool unconscious, out bool changed) =>
        combat is null ? state.TrySetActorUnconscious(actor, unconscious, out changed) : combat.Control.SetUnconscious(actor, unconscious, out changed);

    public bool TryGetActorReaction(string actor, string other, out int reaction)
    {
        if (combat is null) return state.TryGetActorReaction(actor, other, out reaction);
        var known = combat.Relations.ReactionOf(actor, other);
        reaction = known ?? 0;
        return known is not null;
    }

    public void SetPlayerEnemyFaction(string faction, bool enemy)
    {
        if (combat is null) state.SetPlayerEnemyFaction(faction, enemy);
        else combat.Enemies.FlagEnemy(faction, enemy);
    }

    public bool IsPlayerEnemyFaction(string faction) => combat is null ? state.IsPlayerEnemyFaction(faction) : combat.Enemies.IsEnemy(faction);

    public bool TryGetActorRace(string key, out string? race) =>
        facts is null ? state.TryGetActorRace(key, out race) : facts.Records.TryRaceOf(key, out race);

    public bool TryGetActorLeveledBase(string actor, out string? baseKey) =>
        facts is null ? state.TryGetActorLeveledBase(actor, out baseKey) : facts.Records.TryLeveledBaseOf(actor, out baseKey);

    public bool TryGetActorCombatTarget(string actor, out string? target)
    {
        if (combat is null) return state.TryGetActorCombatTarget(actor, out target);
        target = null;
        if (!combat.Control.IsLive(actor)) return false;
        target = combat.Control.CombatTarget(actor);
        return true;
    }

    public IReadOnlyList<EngineRefHandle> ActorCombatTargets(string actor) => runtime is null
        ? state.ActorCombatTargets(actor)
        : (runtime.CombatTargets?.Invoke(actor) ?? Array.Empty<EngineObjectReference>()).Select(NativeReferenceKeys.Handle).ToArray();

    public bool TryGetActorKiller(string actor, out string? killer)
    {
        if (combat is null) return state.TryGetActorKiller(actor, out killer);
        killer = null;
        if (!combat.Control.IsLive(actor)) return false;
        killer = combat.Control.Killer(actor);
        return true;
    }

    public string? ActorValueFormKey(string editorId) =>
        combat?.ValueForms is { } forms ? forms.FormKeyOf(editorId) : state.ActorValueFormKey(editorId);
}
