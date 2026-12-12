using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ActorFactsServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ActorBase", "SetEssential"),
        new("ActorBase", "SetProtected"),
        new("ActorBase", "SetInvulnerable"),
        new("ActorBase", "IsEssential"),
        new("ActorBase", "IsProtected"),
        new("ActorBase", "IsInvulnerable"),
        new("ActorBase", "IsUnique"),
        new("ActorBase", "GetSex"),
        new("Actor", "GetLevel"),
        new("Actor", "IsChild"),
        new("Actor", "IsSneaking"),
        new("Actor", "IsRunning"),
        new("Actor", "IsSprinting"),
        new("Actor", "GetRace"),
        new("ActorBase", "GetRace"),
        new("Actor", "GetLeveledActorBase"),
        new("Actor", "AddSpell"),
        new("Actor", "GetAllCombatTargets"),
        new("Actor", "IsDoingFavor"),
        new("Actor", "SetDoingFavor"),
        new("Actor", "SetDontMove"),
        new("Actor", "SetRestrained"),
        new("Actor", "EnableAI"),
        new("Actor", "AllowPCDialogue"),
        new("Actor", "SetGhost"),
        new("Actor", "AllowBleedoutDialogue"),
        new("Actor", "SetNoBleedoutRecovery"),
        new("Actor", "GetNoBleedoutRecovery"),
        new("Actor", "IsBeingRidden"),
        new("Actor", "IsOnMount"),
        new("ObjectReference", "IgnoreFriendlyHits"),
        new("Actor", "SetNotShowOnStealthMeter"),
        new("Actor", "SetEssential"),
        new("Actor", "SetProtected"),
        new("Actor", "IsEssential"),
        new("Actor", "EvaluatePackage"),
        new("Actor", "IsTalking"),
        new("Actor", "MoveToPackageLocation"),
        new("Actor", "GetCurrentPackage"),
    };

    [PapyrusNative("Actor", "IsTalking")]
    public static bool IsTalking(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.IsActorTalking(RefKey(receiver));

    [PapyrusNative("ActorBase", "SetEssential")]
    public static void SetEssential(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value = true) =>
        SetFlag(actors, receiver, "SetEssential", ActorBaseFlag.Essential, value);

    [PapyrusNative("ActorBase", "SetProtected")]
    public static void SetProtected(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value = true) =>
        SetFlag(actors, receiver, "SetProtected", ActorBaseFlag.Protected, value);

    [PapyrusNative("ActorBase", "SetInvulnerable")]
    public static void SetInvulnerable(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value = true) =>
        SetFlag(actors, receiver, "SetInvulnerable", ActorBaseFlag.Invulnerable, value);

    [PapyrusNative("ActorBase", "IsEssential")]
    public static bool IsEssential(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        GetFlag(actors, receiver, "IsEssential", ActorBaseFlag.Essential);

    [PapyrusNative("ActorBase", "IsProtected")]
    public static bool IsProtected(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        GetFlag(actors, receiver, "IsProtected", ActorBaseFlag.Protected);

    [PapyrusNative("ActorBase", "IsInvulnerable")]
    public static bool IsInvulnerable(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        GetFlag(actors, receiver, "IsInvulnerable", ActorBaseFlag.Invulnerable);

    [PapyrusNative("ActorBase", "IsUnique")]
    public static bool IsUnique(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        GetFlag(actors, receiver, "IsUnique", ActorBaseFlag.Unique);

    [PapyrusNative("ActorBase", "GetSex")]
    public static int GetSex(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        var key = ObjectKey(receiver);
        return actors.TryGetActorBaseSex(key, out var sex) ? sex : throw Unreadable("ActorBase.GetSex", key);
    }

    [PapyrusNative("Actor", "GetLevel")]
    public static int GetLevel(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        var key = RefKey(receiver);
        return actors.TryGetActorLevel(key, out var level) ? level : throw Unreadable("Actor.GetLevel", key);
    }

    [PapyrusNative("Actor", "IsChild")]
    public static bool IsChild(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        var key = RefKey(receiver);
        return actors.TryIsActorChild(key, out var child) ? child : throw Unreadable("Actor.IsChild", key);
    }

    [PapyrusNative("Actor", "IsSneaking")]
    public static bool IsSneaking(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        Movement(actors, receiver, "IsSneaking", ActorMovementQuery.Sneaking);

    [PapyrusNative("Actor", "IsRunning")]
    public static bool IsRunning(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        Movement(actors, receiver, "IsRunning", ActorMovementQuery.Running);

    [PapyrusNative("Actor", "IsSprinting")]
    public static bool IsSprinting(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        Movement(actors, receiver, "IsSprinting", ActorMovementQuery.Sprinting);

    [PapyrusNative("Actor", "GetRace")]
    public static EngineRefHandle GetActorRace(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        var key = RefKey(receiver);
        return actors.TryGetActorRace(key, out var race) ? Form(race, "Race") : throw Unreadable("Actor.GetRace", key);
    }

    [PapyrusNative("ActorBase", "GetRace")]
    public static EngineRefHandle GetBaseRace(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        var key = ObjectKey(receiver);
        return actors.TryGetActorRace(key, out var race) ? Form(race, "Race") : throw Unreadable("ActorBase.GetRace", key);
    }

    [PapyrusNative("Actor", "GetLeveledActorBase")]
    public static EngineRefHandle GetLeveledActorBase(IActorStateService actors, [PapyrusReceiver] EngineValue receiver)
    {
        var key = RefKey(receiver);
        return actors.TryGetActorLeveledBase(key, out var baseKey)
            ? Form(baseKey, "ActorBase")
            : throw Unreadable("Actor.GetLeveledActorBase", key);
    }

    [PapyrusNative("Actor", "AddSpell")]
    public static bool AddSpell(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue spell, bool verbose = true)
    {
        var actor = ObjectKey(receiver);
        return spell.Kind == EngineValueKind.Reference && actors.AddActorSpell(actor, ObjectKey(spell));
    }

    [PapyrusNative("Actor", "GetAllCombatTargets")]
    public static EngineValue GetAllCombatTargets(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        EngineValue.FromArray(actors.ActorCombatTargets(ObjectKey(receiver)).Select(EngineValue.FromReference).ToArray());

    [PapyrusNative("Actor", "IsDoingFavor")]
    public static bool IsDoingFavor(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.IsActorDoingFavor(ObjectKey(receiver));

    [PapyrusNative("Actor", "SetDoingFavor")]
    public static void SetDoingFavor(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool doingFavor = true, bool workshopMode = false) =>
        actors.SetActorDoingFavor(ObjectKey(receiver), doingFavor, workshopMode);

    [PapyrusNative("Actor", "SetDontMove")]
    public static void SetDontMove(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool dontMove = true) =>
        actors.SetActorDontMove(ObjectKey(receiver), dontMove);

    [PapyrusNative("Actor", "EnableAI")]
    public static void EnableAi(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool enable = true, bool pauseVoice = false) =>
        actors.SetActorAiEnabled(ObjectKey(receiver), enable, pauseVoice);

    [PapyrusNative("Actor", "SetRestrained")]
    public static void SetRestrained(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool restrained = true) =>
        actors.SetActorRestrained(ObjectKey(receiver), restrained);

    [PapyrusNative("Actor", "AllowPCDialogue")]
    public static void AllowPcDialogue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool allow = true) =>
        actors.SetActorAllowsPcDialogue(ObjectKey(receiver), allow);

    [PapyrusNative("Actor", "SetGhost")]
    public static void SetGhost(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool ghost = true) =>
        actors.SetActorGhost(ObjectKey(receiver), ghost);

    [PapyrusNative("Actor", "EvaluatePackage")]
    public static void EvaluatePackage(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count > 1) throw new InvalidOperationException("Actor.EvaluatePackage takes at most one flag");
        actors.EvaluatePackages(RefKey(receiver));
    }

    [PapyrusNative("Actor", "MoveToPackageLocation")]
    public static void MoveToPackageLocation(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.MoveToPackageLocation(RefKey(receiver));

    [PapyrusNative("Actor", "GetCurrentPackage")]
    public static EngineRefHandle GetCurrentPackage(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        actors.CurrentPackageOf(RefKey(receiver)) is { } package
            ? NativeReferenceKeys.Handle(new EngineObjectReference(package) { ScriptType = "Package" })
            : EngineRefHandle.Empty;

    [PapyrusNative("Actor", "AllowBleedoutDialogue")]
    public static void AllowBleedoutDialogue(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value)
    {
        if (TryRefKey(receiver, out var key)) actors.TrySetActorStateFlag(key, (int)ActorStateFlag.CanSpeakWhenDown, value);
    }

    [PapyrusNative("Actor", "SetNoBleedoutRecovery")]
    public static void SetNoBleedoutRecovery(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value)
    {
        if (TryRefKey(receiver, out var key)) actors.TrySetActorStateFlag(key, (int)ActorStateFlag.NoBleedoutRecovery, value);
    }

    [PapyrusNative("Actor", "GetNoBleedoutRecovery")]
    public static bool GetNoBleedoutRecovery(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        TryRefKey(receiver, out var key) && actors.TryGetActorStateQuery(key, (int)ActorStateQuery.NoBleedoutRecovery, out var value) && value;

    [PapyrusNative("Actor", "IsBeingRidden")]
    public static bool IsBeingRidden(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        TryRefKey(receiver, out var key) && actors.TryGetActorStateQuery(key, (int)ActorStateQuery.BeingRidden, out var value) && value;

    [PapyrusNative("Actor", "IsOnMount")]
    public static bool IsOnMount(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        TryRefKey(receiver, out var key) && actors.TryGetActorStateQuery(key, (int)ActorStateQuery.OnMount, out var value) && value;

    [PapyrusNative("ObjectReference", "IgnoreFriendlyHits")]
    public static void IgnoreFriendlyHits(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value)
    {
        if (TryRefKey(receiver, out var key)) actors.TrySetActorStateFlag(key, (int)ActorStateFlag.IgnoreFriendlyHits, value);
    }

    [PapyrusNative("Actor", "SetNotShowOnStealthMeter")]
    public static void SetNotShowOnStealthMeter(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value)
    {
        if (TryRefKey(receiver, out var key)) actors.TrySetActorStateFlag(key, (int)ActorStateFlag.NotShowOnStealthMeter, value);
    }

    [PapyrusNative("Actor", "SetEssential")]
    public static void SetActorEssential(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value)
    {
        if (!TryRefKey(receiver, out var key) || !actors.TrySetActorStateFlag(key, (int)ActorStateFlag.Essential, value)) throw NoState("SetEssential");
    }

    [PapyrusNative("Actor", "SetProtected")]
    public static void SetActorProtected(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, bool value)
    {
        if (!TryRefKey(receiver, out var key) || !actors.TrySetActorStateFlag(key, (int)ActorStateFlag.Protected, value)) throw NoState("SetProtected");
    }

    [PapyrusNative("Actor", "IsEssential")]
    public static bool IsActorEssential(IActorStateService actors, [PapyrusReceiver] EngineValue receiver) =>
        TryRefKey(receiver, out var key) && actors.TryGetActorStateQuery(key, (int)ActorStateQuery.Essential, out var value) ? value : throw NoState("IsEssential");

    private static InvalidOperationException NoState(string name) => new($"Actor.{name} reached no live actor state");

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

    private static EngineRefHandle Form(string? key, string scriptType) =>
        key is null ? EngineRefHandle.Empty : NativeReferenceKeys.Handle(new EngineObjectReference(key) { ScriptType = scriptType });

    private static void SetFlag(IActorStateService actors, EngineValue receiver, string name, ActorBaseFlag flag, bool value)
    {
        var key = ObjectKey(receiver);
        if (!actors.TrySetActorBaseFlag(key, (int)flag, value))
            throw new InvalidOperationException($"ActorBase.{name} found no NPC record for {key}");
    }

    private static bool GetFlag(IActorStateService actors, EngineValue receiver, string name, ActorBaseFlag flag)
    {
        var key = ObjectKey(receiver);
        return actors.TryGetActorBaseFlag(key, (int)flag, out var value)
            ? value
            : throw new InvalidOperationException($"ActorBase.{name} found no NPC record for {key}");
    }

    private static bool Movement(IActorStateService actors, EngineValue receiver, string name, ActorMovementQuery query)
    {
        var key = RefKey(receiver);
        return actors.TryGetActorMovement(key, (int)query, out var value)
            ? value
            : throw new InvalidOperationException($"Actor.{name} is answered for the player only; {key} has no movement mode");
    }

    private static InvalidOperationException Unreadable(string name, string key) =>
        new($"{name} cannot read {key}: no live actor or NPC_ record answers for it");
}
