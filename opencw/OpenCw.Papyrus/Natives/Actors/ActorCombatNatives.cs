namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IActorLifeSource
{
    bool TryIsDead(PapyrusOwnerId owner, out bool dead);
}

public sealed class CombatNativeAdapters
{
    public const string SystemKey = "system.combat";
    public static readonly GameplayNativeFamily IsDeadFamily =
        new("combat", "Garden.Combat", SystemKey, new NativeId("Actor", "IsDead"));

    private readonly IScriptHost _host;
    private readonly EvidenceGate _gate;
    private readonly IActorLifeSource _life;

    public CombatNativeAdapters(IScriptHost host, EvidenceGate gate, IActorLifeSource life)
    {
        _host = host;
        _gate = gate;
        _life = life;
    }

    public AdapterReport Bind()
    {
        _gate.Gate(SystemKey);
        return _host.TryRegisterNative(IsDeadFamily.Native, IsDead, NativeTargetKind.EngineObject)
            ? Report(AdapterState.Bound, "bound to the receiver's Garden owner")
            : Report(AdapterState.Conflict, "registration conflict: the existing handler was preserved");
    }

    private static AdapterReport Report(AdapterState state, string reason)
    {
        var bound = state == AdapterState.Bound;
        return new AdapterReport(new[] { new AdapterOutcome(IsDeadFamily, state, reason) }, bound ? 1 : 0, bound ? 0 : 1);
    }

    private PapyrusValue IsDead(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        if (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not EngineObjectReference { Owner: { } owner } reference
            || reference.Identity != owner.Key)
            throw new InvalidOperationException("the receiver has no valid Garden owner");
        if (owner.Kind is not (PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference))
            throw new InvalidOperationException($"the receiver owner kind {owner.Kind} is unsupported");
        return _life.TryIsDead(owner, out var dead)
            ? PapyrusValue.FromBool(dead)
            : throw new InvalidOperationException("Garden has no actor state for the receiver");
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public delegate bool CrimeFactionReader(string refKey, out string? faction);

public sealed class CrimeFactionNativeAdapters(IScriptHost host, EvidenceGate gate, CrimeFactionReader read, Action<string, string?>? write = null)
{
    public const string SystemKey = "system.crime";
    public static readonly GameplayNativeFamily GetFamily =
        new("crime", "Garden.Character", SystemKey, new NativeId("Actor", "GetCrimeFaction"));
    public static readonly GameplayNativeFamily SetFamily =
        new("crime", "Garden.Character", SystemKey, new NativeId("Actor", "SetCrimeFaction"));

    public AdapterReport Bind()
    {
        var outcomes = new List<AdapterOutcome>();
        gate.Gate(SystemKey);
        outcomes.Add(BindOne(GetFamily, Get, "bound to the NPC_ crime faction"));
        if (write is not null) outcomes.Add(BindOne(SetFamily, Set, "bound to the Garden crime faction override table"));
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private AdapterOutcome BindOne(GameplayNativeFamily family, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> handler, string bound) =>
        host.TryRegisterNative(family.Native, handler, NativeTargetKind.EngineObject)
            ? new AdapterOutcome(family, AdapterState.Bound, bound)
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");

    private PapyrusValue Get(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (!read(refKey, out var faction)) throw new InvalidOperationException("Garden cannot read the receiver's crime faction");
        return faction is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(faction));
    }

    private PapyrusValue Set(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("the native needs exactly one faction argument");
        var refKey = EnableNativeAdapters.RefKey(receiver);
        var none = arguments[0].Kind == PapyrusValueKind.None || arguments[0].Kind == PapyrusValueKind.Object && arguments[0].Reference is null;
        write!(refKey, none ? null : FactionNativeAdapters.FactionKey(arguments[0]));
        return PapyrusValue.None;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class FactionNativeAdapters(IScriptHost host, EvidenceGate gate, IFactionNativeHost factions)
{
    public FactionNativeAdapters(IScriptHost host, EvidenceGate gate, Func<string, bool> isPlayer, Func<string, int> rankOf, Func<string, int, bool> setRank, Func<string, bool> leave, IActorFactions? actors = null)
        : this(host, gate, new FactionNativeHost(isPlayer, rankOf, setRank, leave, actors)) { }

    public const string SystemKey = "system.factions";
    private static readonly GameplayNativeFamily RankFamily = Family("GetFactionRank");
    public static readonly GameplayNativeFamily InFamily = Family("IsInFaction");
    private static readonly GameplayNativeFamily SetFamily = Family("SetFactionRank");
    private static readonly GameplayNativeFamily RemoveFamily = Family("RemoveFromFaction");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, factions.Actors is not null
        ? "bound to the player's faction overlay; other actors read their base record and a saved overlay"
        : "bound to the player's faction overlay; other actors are refused",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(RankFamily, Rank), new NativeBinding.Native(InFamily, IsIn),
        new NativeBinding.Native(SetFamily, Set), new NativeBinding.Native(RemoveFamily, Remove));

    private static GameplayNativeFamily Family(string name) =>
        new("faction", "Garden.Character", SystemKey, new NativeId("Actor", name));

    internal static string FactionKey(PapyrusValue value) => NativeReferenceKeys.FormKey(value, "faction");

    private (string Actor, string Faction, bool Player) Faction(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, int count)
    {
        var actor = EnableNativeAdapters.RefKey(receiver);
        var player = factions.IsPlayer(actor);
        if (!player && factions.Actors is null) throw new InvalidOperationException("Garden keeps factions for the player only");
        if (arguments.Count != count) throw new InvalidOperationException("the native has the wrong arguments");
        return (actor, FactionKey(arguments[0]), player);
    }

    private int RankOf(string actor, string faction, bool player) =>
        player ? factions.RankOf(faction) : factions.Actors!.Rank(actor, faction) ?? throw new InvalidOperationException($"the base factions of {actor} are unreadable");

    private PapyrusValue Rank(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (actor, faction, player) = Faction(receiver, arguments, 1);
        return PapyrusValue.FromInt(RankOf(actor, faction, player));
    }

    private PapyrusValue IsIn(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (actor, faction, player) = Faction(receiver, arguments, 1);
        return PapyrusValue.FromBool(RankOf(actor, faction, player) >= 0);
    }

    private PapyrusValue Set(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (actor, faction, player) = Faction(receiver, arguments, 2);
        if (arguments[1].Kind != PapyrusValueKind.Int || arguments[1].Integer < 0)
            throw new InvalidOperationException("the faction rank is not a non-negative integer");
        Write(actor, faction, player, (int)arguments[1].Integer);
        return PapyrusValue.None;
    }

    private PapyrusValue Remove(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (actor, faction, player) = Faction(receiver, arguments, 1);
        if (player) factions.Leave(faction);
        else factions.Actors!.Leave(actor, faction);
        return PapyrusValue.None;
    }

    private void Write(string actor, string faction, bool player, int rank)
    {
        if (player) factions.SetRank(faction, rank);
        else factions.Actors!.SetRank(actor, faction, rank);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class PerkNativeAdapters(IScriptHost host, EvidenceGate gate, IPerkNativeHost perks)
{
    public PerkNativeAdapters(IScriptHost host, EvidenceGate gate, Func<string, bool> isPlayer, Func<string, bool> has, Func<string, bool> add, Func<string, bool> remove)
        : this(host, gate, new PerkNativeHost(isPlayer, has, add, remove)) { }

    public const string SystemKey = "system.perks";
    public static readonly GameplayNativeFamily AddFamily = Family("AddPerk");
    private static readonly GameplayNativeFamily RemoveFamily = Family("RemovePerk");
    private static readonly GameplayNativeFamily HasFamily = Family("HasPerk");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the player's perk store",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(AddFamily, Add),
        new NativeBinding.Native(RemoveFamily, Remove), new NativeBinding.Native(HasFamily, Has));

    private static GameplayNativeFamily Family(string name) =>
        new("perk", "Garden.Character", SystemKey, new NativeId("Actor", name));

    internal static string PerkKey(PapyrusValue value) => NativeReferenceKeys.FormKey(value, "perk");

    private string Prepare(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, int most, bool notify, out string actorKey)
    {
        actorKey = EnableNativeAdapters.RefKey(receiver);
        return Check(arguments, most, notify);
    }

    private static string Check(IReadOnlyList<PapyrusValue> arguments, int most, bool notify)
    {
        if (arguments.Count is < 1 || arguments.Count > most || (notify && arguments.Count > 1 && arguments[1].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("the native has the wrong arguments");
        return PerkKey(arguments[0]);
    }

    private PapyrusValue Add(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var perk = Prepare(receiver, arguments, 2, true, out var actorKey);
        if (perks.IsPlayer(actorKey)) perks.Add(perk);
        else ActorPerks.Current.Add(actorKey, perk);
        return PapyrusValue.None;
    }

    private PapyrusValue Remove(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var perk = Prepare(receiver, arguments, 1, false, out var actorKey);
        if (perks.IsPlayer(actorKey)) perks.Remove(perk);
        else ActorPerks.Current.Remove(actorKey, perk);
        return PapyrusValue.None;
    }

    private PapyrusValue Has(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var perk = Check(arguments, 1, false);
        if (receiver.Kind != PapyrusValueKind.Object) throw new InvalidOperationException("the receiver is not an object reference");
        string actorKey;
        try { actorKey = EnableNativeAdapters.RefKey(receiver); }
        catch (InvalidOperationException) { return PapyrusValue.FromBool(false); }
        return PapyrusValue.FromBool(perks.IsPlayer(actorKey) ? perks.Has(perk) : ActorPerks.Current.Has(actorKey, perk));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class TeammateNativeAdapters(IScriptHost host, EvidenceGate gate, ITeammateNativeHost teammate)
{
    public TeammateNativeAdapters(IScriptHost host, EvidenceGate gate, Action<string, bool> setTeammate, Func<string, bool> isTeammate,
        Action<string, bool>? giveXp = null) : this(host, gate, new TeammateNativeHost(setTeammate, isTeammate, giveXp)) { }

    public const string SystemKey = "system.teammate";
    public static readonly GameplayNativeFamily SetFamily =
        new("teammate", "Garden.Interaction", SystemKey, new NativeId("Actor", "SetPlayerTeammate"));
    public static readonly GameplayNativeFamily IsFamily =
        new("teammate", "Garden.Interaction", SystemKey, new NativeId("Actor", "IsPlayerTeammate"));

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the receiver's Garden reference",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(SetFamily, Set), new NativeBinding.Native(IsFamily, Is));

    private PapyrusValue Set(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count > 3 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("SetPlayerTeammate takes up to three bool arguments");
        var on = arguments.Count < 1 || arguments[0].Flag;
        teammate.SetTeammate(refKey, on);
        teammate.GiveXp(refKey, on && arguments.Count > 2 && arguments[2].Flag);
        return PapyrusValue.None;
    }

    private PapyrusValue Is(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        string refKey;
        try { refKey = EnableNativeAdapters.RefKey(receiver); }
        catch (InvalidOperationException) { return PapyrusValue.FromBool(false); }
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        return PapyrusValue.FromBool(teammate.IsTeammate(refKey));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class XpNativeAdapters(IScriptHost host, EvidenceGate gate, IXpNativeHost xp)
{
    public XpNativeAdapters(IScriptHost host, EvidenceGate gate, Action<long, bool> reward, Func<int, long> totalForLevel)
        : this(host, gate, new XpNativeHost(reward, totalForLevel)) { }

    public const string SystemKey = "system.xp";
    public static readonly GameplayNativeFamily RewardFamily = NativeBinding.Family("xp", SystemKey, "Game", "RewardPlayerXP");
    public static readonly GameplayNativeFamily LevelFamily = NativeBinding.Family("xp", SystemKey, "Game", "GetXPForLevel");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the player's experience store",
        NativeTargetKind.Static, null, new NativeBinding.Native(RewardFamily, Reward), new NativeBinding.Native(LevelFamily, TotalFor));

    private PapyrusValue Reward(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2 || arguments[0].Kind != PapyrusValueKind.Int || (arguments.Count == 2 && arguments[1].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("RewardPlayerXP takes an integer amount and an optional bool");
        xp.Reward(arguments[0].Integer, arguments.Count == 2 && arguments[1].Flag);
        return PapyrusValue.None;
    }

    private PapyrusValue TotalFor(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("GetXPForLevel takes one integer level");
        return PapyrusValue.FromInt(Math.Min(xp.TotalForLevel((int)Math.Clamp(arguments[0].Integer, int.MinValue, int.MaxValue)), int.MaxValue));
    }
}

public sealed record EquipmentNativeState(ActorEquipment Equipment, IReferenceInventoryAccess Access, ObjectModStack? Mods = null,
    ReferenceItemEvents? Events = null);

public sealed record EquipmentNativeCombat(EquipSlotReader SlotOf, Func<string, IReadOnlyCollection<string>?> RecordKeywords,
    Action<string, string?>? OnEquip = null);

public sealed record EquipmentNativeContext(IScriptHost Host, EvidenceGate Gate, EquipmentNativeState State, IActorCombatHost Combat);

public sealed class EquipmentNativeAdapters
{
    private readonly IScriptHost _host;
    private readonly EvidenceGate _gate;
    private readonly EquipmentNativeHelpers _helpers;
    private readonly EquipmentNativeQueryHelpers _queries;

    public EquipmentNativeAdapters(EquipmentNativeContext context)
    {
        _host = context.Host;
        _gate = context.Gate;
        _helpers = new EquipmentNativeHelpers(context.State.Equipment, context.State.Access, context.Combat, context.State.Mods,
            context.State.Events);
        _queries = new EquipmentNativeQueryHelpers(_helpers);
    }

    public EquipmentNativeAdapters(IScriptHost host, EvidenceGate gate, EquipmentNativeState state, IActorCombatHost combat)
        : this(new EquipmentNativeContext(host, gate, state, combat)) { }

    public EquipmentNativeAdapters(IScriptHost host, EvidenceGate gate, EquipmentNativeState state, EquipmentNativeCombat combat)
        : this(new EquipmentNativeContext(host, gate, state,
            new DelegateActorCombatHost(combat.SlotOf, combat.RecordKeywords, combat.OnEquip))) { }

    public const string SystemKey = "system.equipment";

    public int Unapplied => _helpers.Unapplied;

    public static readonly GameplayNativeFamily EquipFamily = EquipmentNativeFamilies.EquipFamily;
    public static readonly GameplayNativeFamily UnequipFamily = EquipmentNativeFamilies.UnequipFamily;
    public static readonly GameplayNativeFamily IsEquippedFamily = EquipmentNativeFamilies.IsEquippedFamily;
    public static readonly GameplayNativeFamily UnequipAllFamily = EquipmentNativeFamilies.UnequipAllFamily;
    public static readonly GameplayNativeFamily UnequipSlotFamily = EquipmentNativeFamilies.UnequipSlotFamily;
    public static readonly GameplayNativeFamily WornHasKeywordFamily = EquipmentNativeFamilies.WornHasKeywordFamily;

    public static readonly IReadOnlySet<NativeId> Natives = EquipmentNativeFamilies.Natives;

    public AdapterReport Bind() => EquipmentNativeBinding.Bind(_host, _gate, _helpers, _queries);
}
}
