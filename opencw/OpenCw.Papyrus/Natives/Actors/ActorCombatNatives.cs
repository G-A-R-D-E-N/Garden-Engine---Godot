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

    internal static string FactionKey(PapyrusValue value)
    {
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException("the faction is none or not a form");
        var key = reference.Identity;
        if (reference.Owner is { } owner)
        {
            if (owner.Kind != PapyrusOwnerKind.Form) throw new InvalidOperationException($"the faction owner kind {owner.Kind} is unsupported");
            key = owner.BaseFormKey;
        }
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the faction identity is not a form key");
        return key;
    }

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

    internal static string PerkKey(PapyrusValue value)
    {
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException("the perk is none or not a form");
        var key = reference.Identity;
        if (reference.Owner is { } owner)
        {
            if (owner.Kind != PapyrusOwnerKind.Form) throw new InvalidOperationException($"the perk owner kind {owner.Kind} is unsupported");
            key = owner.BaseFormKey;
        }
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the perk identity is not a form key");
        return key;
    }

    private string Prepare(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, int most, bool notify)
    {
        if (!perks.IsPlayer(EnableNativeAdapters.RefKey(receiver))) throw new InvalidOperationException("Garden keeps perks for the player only");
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
        perks.Add(Prepare(receiver, arguments, 2, true));
        return PapyrusValue.None;
    }

    private PapyrusValue Remove(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        perks.Remove(Prepare(receiver, arguments, 1, false));
        return PapyrusValue.None;
    }

    private PapyrusValue Has(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromBool(Check(arguments, 1, false) is var perk && IsPlayerReceiver(receiver) && perks.Has(perk));

    private bool IsPlayerReceiver(PapyrusValue receiver)
    {
        if (receiver.Kind != PapyrusValueKind.Object) throw new InvalidOperationException("the receiver is not an object reference");
        try { return perks.IsPlayer(EnableNativeAdapters.RefKey(receiver)); }
        catch (InvalidOperationException) { return false; }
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
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class EquipmentNativeAdapters(IScriptHost host, EvidenceGate gate, ActorEquipment equipment, IReferenceInventoryAccess access,
    IActorCombatHost combat, ObjectModStack? mods = null, ReferenceItemEvents? events = null)
{
    public EquipmentNativeAdapters(IScriptHost host, EvidenceGate gate, ActorEquipment equipment, IReferenceInventoryAccess access,
        EquipSlotReader slotOf, Func<string, IReadOnlyCollection<string>?> recordKeywords, ObjectModStack? mods = null,
        ReferenceItemEvents? events = null, Action<string, string?>? onEquip = null)
        : this(host, gate, equipment, access, new DelegateActorCombatHost(slotOf, recordKeywords, onEquip), mods, events) { }

    public const string SystemKey = "system.equipment";
    public static readonly GameplayNativeFamily EquipFamily = Family("EquipItem");
    public static readonly GameplayNativeFamily UnequipFamily = Family("UnequipItem");
    public static readonly GameplayNativeFamily IsEquippedFamily = Family("IsEquipped");
    public static readonly GameplayNativeFamily UnequipAllFamily = Family("UnequipAll");
    public static readonly GameplayNativeFamily UnequipSlotFamily = Family("UnequipItemSlot");
    public static readonly GameplayNativeFamily WornHasKeywordFamily = Family("WornHasKeyword");

    public static readonly IReadOnlySet<NativeId> Natives = new HashSet<NativeId>
    {
        EquipFamily.Native, UnequipFamily.Native, IsEquippedFamily.Native, UnequipAllFamily.Native, UnequipSlotFamily.Native, WornHasKeywordFamily.Native,
    };

    public int Unapplied { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the actor's Garden equipment with biped slot exclusivity",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(EquipFamily, Equip), new NativeBinding.Native(UnequipFamily, Unequip),
        new NativeBinding.Native(IsEquippedFamily, IsEquipped), new NativeBinding.Native(UnequipAllFamily, UnequipAll),
        new NativeBinding.Native(UnequipSlotFamily, UnequipSlot), new NativeBinding.Native(WornHasKeywordFamily, WornHasKeyword));

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("equipment", SystemKey, "Actor", name);

    private static (string? Item, bool Flag) ItemAndFlag(IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 3) throw new InvalidOperationException("the native takes an item and up to two bool flags");
        var form = InventoryNativeAdapters.Argument(arguments, 0, 3, PapyrusValueKind.Object);
        var flag = InventoryNativeAdapters.Argument(arguments, 1, 3, PapyrusValueKind.Bool) is { Flag: true };
        InventoryNativeAdapters.Argument(arguments, 2, 3, PapyrusValueKind.Bool);
        return (form is { } value ? InventoryNativeAdapters.FormKey(value) : null, flag);
    }

    private PapyrusValue Equip(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (item, preventRemoval) = ItemAndFlag(arguments);
        if (InventoryNativeAdapters.RefKey(receiver) is not { } actor)
        {
            Unapplied++;
            return PapyrusValue.None;
        }
        combat.OnEquip(actor, item);
        if (item is null || combat.SlotOf(item) is not { Equippable: true } slot)
        {
            Unapplied++;
            return PapyrusValue.None;
        }
        if (access.Count(actor, item) <= 0)
        {
            if (!access.TryAdd(actor, item, 1))
            {
                Unapplied++;
                return PapyrusValue.None;
            }
            events?.ItemAdded(actor, item, 1, null);
        }
        var wasWorn = equipment.IsEquipped(actor, item);
        foreach (var displaced in equipment.Equip(actor, item, slot, preventRemoval)) events?.ItemUnequipped(actor, displaced);
        if (!wasWorn) events?.ItemEquipped(actor, item);
        return PapyrusValue.None;
    }

    private PapyrusValue Unequip(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (item, preventEquip) = ItemAndFlag(arguments);
        if (item is null || InventoryNativeAdapters.RefKey(receiver) is not { } actor || !equipment.Unequip(actor, item, preventEquip)) Unapplied++;
        else events?.ItemUnequipped(actor, item);
        return PapyrusValue.None;
    }

    private PapyrusValue IsEquipped(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("IsEquipped takes one item");
        var item = InventoryNativeAdapters.Argument(arguments, 0, 1, PapyrusValueKind.Object) is { } form ? InventoryNativeAdapters.FormKey(form) : null;
        return PapyrusValue.FromBool(item is not null && InventoryNativeAdapters.RefKey(receiver) is { } actor && equipment.IsEquipped(actor, item));
    }

    private PapyrusValue UnequipAll(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("UnequipAll takes no arguments");
        if (InventoryNativeAdapters.RefKey(receiver) is not { } actor) Unapplied++;
        else foreach (var gone in equipment.UnequipAll(actor)) events?.ItemUnequipped(actor, gone);
        return PapyrusValue.None;
    }

    private PapyrusValue UnequipSlot(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int) throw new InvalidOperationException("UnequipItemSlot takes one integer slot");
        if (InventoryNativeAdapters.RefKey(receiver) is not { } actor) Unapplied++;
        else foreach (var gone in equipment.UnequipSlot(actor, (int)Math.Clamp(arguments[0].Integer, -1, 32))) events?.ItemUnequipped(actor, gone);
        return PapyrusValue.None;
    }

    private PapyrusValue WornHasKeyword(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("WornHasKeyword takes one keyword");
        var keyword = InventoryNativeAdapters.Argument(arguments, 0, 1, PapyrusValueKind.Object) is { } form ? InventoryNativeAdapters.FormKey(form) : null;
        if (keyword is null || InventoryNativeAdapters.RefKey(receiver) is not { } actor) return PapyrusValue.FromBool(false);
        return PapyrusValue.FromBool(equipment.WornBy(actor).Any(item =>
        {
            var keywords = mods?.Keywords(actor, item, combat.RecordKeywords(item)) ?? combat.RecordKeywords(item) ?? Array.Empty<string>();
            return keywords.Contains(keyword, StringComparer.OrdinalIgnoreCase);
        }));
    }
}
}
