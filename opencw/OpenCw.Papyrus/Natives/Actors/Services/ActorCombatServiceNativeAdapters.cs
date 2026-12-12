using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ActorCombatServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Actor", "Kill"),
        new("Actor", "KillSilent"),
        new("Actor", "Resurrect"),
        new("Actor", "IsInCombat"),
        new("Actor", "StartCombat"),
        new("Actor", "StopCombat"),
        new("Actor", "StopCombatAlarm"),
        new("Actor", "IsUnconscious"),
        new("Actor", "SetUnconscious"),
        new("Actor", "GetFactionReaction"),
        new("Actor", "IsHostileToActor"),
        new("Faction", "SetPlayerEnemy"),
        new("Faction", "IsPlayerEnemy"),
        new("Actor", "GetCombatTarget"),
        new("Actor", "GetKiller"),
        new("Game", "GetHealthAV"),
        new("Game", "GetLuckAV"),
        new("Actor", "GetFactionRank"),
        new("Actor", "IsInFaction"),
        new("Actor", "SetFactionRank"),
        new("Actor", "RemoveFromFaction"),
        new("Actor", "GetCrimeFaction"),
        new("Actor", "SetCrimeFaction"),
        new("Actor", "AddPerk"),
        new("Actor", "RemovePerk"),
        new("Actor", "HasPerk"),
        new("Actor", "SetPlayerTeammate"),
        new("Actor", "IsPlayerTeammate"),
        new("Game", "RewardPlayerXP"),
        new("Game", "GetXPForLevel"),
    };

    [PapyrusNative("Actor", "Kill")]
    public static void Kill(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue killer = default)
    {
        if (!actors.TryKillActor(RefKey(receiver), killer.Kind == EngineValueKind.None ? null : RefKey(killer))) throw NoState("Kill");
    }

    [PapyrusNative("Actor", "KillSilent")]
    public static void KillSilent(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue killer = default) =>
        Kill(actors, receiver, killer);

    [PapyrusNative("Actor", "Resurrect")]
    public static void Resurrect(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        if (!actors.TryResurrectActor(RefKey(receiver))) throw NoState("Resurrect");
    }

    [PapyrusNative("Actor", "IsInCombat")]
    public static bool IsInCombat(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.TryGetActorInCombat(RefKey(receiver), out var inCombat) ? inCombat : throw NoState("IsInCombat");

    [PapyrusNative("Actor", "StartCombat")]
    public static void StartCombat(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue target, bool preferred = false)
    {
        if (target.Kind == EngineValueKind.None) return;
        if (!actors.TryStartActorCombat(RefKey(receiver), RefKey(target))) throw NoState("StartCombat");
    }

    [PapyrusNative("Actor", "StopCombat")]
    public static void StopCombat(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        if (!actors.TryStopActorCombat(RefKey(receiver))) throw NoState("StopCombat");
    }

    [PapyrusNative("Actor", "StopCombatAlarm")]
    public static void StopCombatAlarm(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        if (!actors.TryStopCombatAgainstActor(RefKey(receiver))) throw NoState("StopCombatAlarm");
    }

    [PapyrusNative("Actor", "IsUnconscious")]
    public static bool IsUnconscious(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.TryGetActorUnconscious(RefKey(receiver), out var unconscious) ? unconscious : throw NoState("IsUnconscious");

    [PapyrusNative("Actor", "SetUnconscious")]
    public static bool SetUnconscious(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool unconscious = true) =>
        actors.TrySetActorUnconscious(RefKey(receiver), unconscious, out var changed) ? changed : throw NoState("SetUnconscious");

    [PapyrusNative("Actor", "GetFactionReaction")]
    public static int GetFactionReaction(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue other)
    {
        if (other.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("Actor.GetFactionReaction takes one actor");
        return Reaction(actors, RefKey(receiver), RefKey(other), "GetFactionReaction");
    }

    [PapyrusNative("Actor", "IsHostileToActor")]
    public static bool IsHostileToActor(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue other)
    {
        var actor = RefKey(receiver);
        return other.Kind == EngineValueKind.Reference
            && Reaction(actors, actor, RefKey(other), "IsHostileToActor") == ActorRelationNativeAdapters.EnemyReaction;
    }

    [PapyrusNative("Faction", "SetPlayerEnemy")]
    public static void SetPlayerEnemy(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool enemy = true) =>
        actors.SetPlayerEnemyFaction(ObjectKey(receiver), enemy);

    [PapyrusNative("Faction", "IsPlayerEnemy")]
    public static bool IsPlayerEnemy(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.IsPlayerEnemyFaction(ObjectKey(receiver));

    [PapyrusNative("Actor", "GetCombatTarget")]
    public static EngineRefHandle GetCombatTarget(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.TryGetActorCombatTarget(RefKey(receiver), out var target) ? Typed(target, "Actor") : throw NoState("GetCombatTarget");

    [PapyrusNative("Actor", "GetKiller")]
    public static EngineRefHandle GetKiller(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.TryGetActorKiller(RefKey(receiver), out var killer) ? Typed(killer, "Actor") : throw NoState("GetKiller");

    [PapyrusNative("Game", "GetHealthAV", IsGlobal = true)]
    public static EngineRefHandle GetHealthAV(IActorStateService actors) => ValueForm(actors, "Health");

    [PapyrusNative("Game", "GetLuckAV", IsGlobal = true)]
    public static EngineRefHandle GetLuckAV(IActorStateService actors) => ValueForm(actors, "Luck");

    [PapyrusNative("Actor", "GetFactionRank")]
    public static int GetFactionRank(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue faction) =>
        Rank(factions, receiver, faction);

    [PapyrusNative("Actor", "IsInFaction")]
    public static bool IsInFaction(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue faction) =>
        Rank(factions, receiver, faction) >= 0;

    [PapyrusNative("Actor", "SetFactionRank")]
    public static void SetFactionRank(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue faction, int rank)
    {
        var actor = RefKey(receiver);
        var key = FormKey(faction, "faction");
        if (rank < 0) throw new InvalidOperationException("the faction rank is not a non-negative integer");
        factions.SetFactionRank(actor, key, rank);
    }

    [PapyrusNative("Actor", "RemoveFromFaction")]
    public static void RemoveFromFaction(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue faction) =>
        factions.RemoveFromFaction(RefKey(receiver), FormKey(faction, "faction"));

    [PapyrusNative("Actor", "GetCrimeFaction")]
    public static EngineRefHandle GetCrimeFaction(IFactionService factions, [PapyrusReceiver] EngineValue receiver) =>
        factions.TryGetCrimeFaction(RefKey(receiver), out var faction)
            ? faction is null ? EngineRefHandle.Empty : new EngineRefHandle(faction)
            : throw new InvalidOperationException("Garden cannot read the receiver's crime faction");

    [PapyrusNative("Actor", "SetCrimeFaction")]
    public static void SetCrimeFaction(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue faction) =>
        factions.SetCrimeFaction(RefKey(receiver), faction.Kind == EngineValueKind.None ? null : FormKey(faction, "faction"));

    [PapyrusNative("Actor", "AddPerk")]
    public static void AddPerk(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue perk, bool notify = true)
    {
        var actor = RefKey(receiver);
        var key = FormKey(perk, "perk");
        if (!actors.TryAddActorPerk(actor, key)) throw PlayerPerksOnly();
    }

    [PapyrusNative("Actor", "RemovePerk")]
    public static void RemovePerk(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue perk)
    {
        var actor = RefKey(receiver);
        var key = FormKey(perk, "perk");
        if (!actors.TryRemoveActorPerk(actor, key)) throw PlayerPerksOnly();
    }

    [PapyrusNative("Actor", "HasPerk")]
    public static bool HasPerk(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue perk)
    {
        var key = FormKey(perk, "perk");
        return TryRefKey(receiver, out var actor) && actors.HasActorPerk(actor, key);
    }

    [PapyrusNative("Actor", "SetPlayerTeammate")]
    public static void SetPlayerTeammate(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool teammate = true, bool canDoFavor = true, bool givePlayerXp = false) =>
        actors.SetActorPlayerTeammate(RefKey(receiver), teammate, teammate && givePlayerXp);

    [PapyrusNative("Actor", "IsPlayerTeammate")]
    public static bool IsPlayerTeammate(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        TryRefKey(receiver, out var actor) && actors.IsActorPlayerTeammate(actor);

    [PapyrusNative("Game", "RewardPlayerXP", IsGlobal = true)]
    public static void RewardPlayerXP(IActorStateService actors, int amount, bool direct = false) =>
        actors.RewardPlayerXp(amount, direct);

    [PapyrusNative("Game", "GetXPForLevel", IsGlobal = true)]
    public static int GetXPForLevel(IActorStateService actors, int level) =>
        (int)Math.Clamp(actors.GetXpForLevel(level), int.MinValue, int.MaxValue);

    private static InvalidOperationException PlayerPerksOnly() => new("Garden keeps perks for the player only");

    private static int Rank(IFactionService factions, EngineValue receiver, EngineValue faction)
    {
        var actor = RefKey(receiver);
        var key = FormKey(faction, "faction");
        return factions.TryGetFactionRank(actor, key, out var rank)
            ? rank
            : throw new InvalidOperationException($"the base factions of {actor} are unreadable");
    }

    private static string ObjectKey(EngineValue value) =>
        value.Kind == EngineValueKind.Reference && value.Reference.IsValid
            ? value.Reference.RefKey
            : value.Kind == EngineValueKind.Reference && value.Reference.OwnerKind is { } kind
                ? throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key")
                : throw new InvalidOperationException("the receiver is not an object reference");

    private static string RefKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (value.Reference.OwnerKind is { } ownerKind)
            return ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)
                ? value.Reference.RefKey
                : throw new InvalidOperationException($"the receiver owner kind {ownerKind} is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    private static bool TryRefKey(EngineValue value, out string key)
    {
        if (value.Kind == EngineValueKind.Reference)
        {
            if (value.Reference.OwnerKind is { } ownerKind)
            {
                if (ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference))
                {
                    key = value.Reference.RefKey;
                    return true;
                }
            }
            else if (value.Reference.RefKey is { Length: > 0 } raw && raw.Contains(':') && !raw.Contains('#'))
            {
                key = raw;
                return true;
            }
        }
        key = string.Empty;
        return false;
    }

    private static string FormKey(EngineValue value, string label)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException($"the {label} is none or not a form");
        if (value.Reference.OwnerKind is { } ownerKind && ownerKind != nameof(PapyrusOwnerKind.Form))
            throw new InvalidOperationException($"the {label} owner kind {ownerKind} is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException($"the {label} identity is not a form key");
        return key;
    }

    private static EngineRefHandle ValueForm(IActorStateService actors, string editorId) =>
        actors.ActorValueFormKey(editorId) is { } key
            ? Typed(key, "ActorValue")
            : throw new InvalidOperationException($"no AVIF record named {editorId} is loaded");

    private static EngineRefHandle Typed(string? key, string scriptType) =>
        key is null ? EngineRefHandle.Empty : NativeReferenceKeys.Handle(new EngineObjectReference(key) { ScriptType = scriptType });

    private static int Reaction(IActorStateService actors, string receiver, string other, string name) =>
        actors.TryGetActorReaction(receiver, other, out var reaction)
            ? reaction
            : throw new InvalidOperationException($"Actor.{name} reached no live actor");

    private static InvalidOperationException NoState(string name) => new($"Actor.{name} reached no live actor state");
}
