namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Lists;
using System.Reflection;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Ui;
using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Papyrus.World;
using System.Text;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

public class ActorLimbsTests
{
    private const string Base = "000800:Npcs.esp";

    private static readonly PapyrusOwnerId Actor = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
    private static readonly PapyrusOwnerId Other = PapyrusOwnerId.ForPlacedReference(Base, "000A01");

    private sealed class PartRules(params ActorBodyPartRule[] rules) : IActorBodyPartSource
    {
        public IReadOnlyList<ActorBodyPartRule>? Rules(PapyrusOwnerId actor) => rules;
    }

    private sealed class BrokenRules : IActorBodyPartSource
    {
        public IReadOnlyList<ActorBodyPartRule>? Rules(PapyrusOwnerId actor) =>
            throw new InvalidOperationException("rules unavailable");
    }

    [Fact]
    public void DamageIsScaledByTheMultiplierAndThePartsShareOfHealth()
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Head, 1.5f, 0.5f)));

        limbs.Apply(Actor, ActorBodyPart.Head, 0.1);

        Assert.Equal(0.7f, limbs.Condition(Actor, ActorBodyPart.Head).Fraction, 3);
        Assert.Equal(0, limbs.Unruled);
    }

    [Fact]
    public void AlreadyMultipliedDamageSkipsThePartMultiplierSoItIsNotAppliedTwice()
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Head, 2f, 0.5f)));

        limbs.Apply(Actor, ActorBodyPart.Head, 0.2, partDamageAlreadyMultiplied: true);

        Assert.Equal(0.6f, limbs.Condition(Actor, ActorBodyPart.Head).Fraction, 3);
        Assert.Equal(0, limbs.Unruled);
    }

    [Fact]
    public void ZeroMultiplierMakesPartImmuneToDamage()
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Head, 0f, 0.5f)));

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Head, 0.5));
        Assert.Equal(ActorBodyPartCondition.Intact, limbs.Condition(Actor, ActorBodyPart.Head));
        Assert.Equal(1, limbs.Hits);
        Assert.Equal(0, limbs.Crippled);
        Assert.Equal(0, limbs.Unruled);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void InvalidMultiplierDefaultsToOne(float multiplier)
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Head, multiplier, 0.5f)));

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Head, 0.25));
        Assert.Equal(0.5f, limbs.Condition(Actor, ActorBodyPart.Head).Fraction, 3);
    }

    [Fact]
    public void APartWithNoRuleIsTreatedAsTheWholeBodyAndCounted()
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Head, 2f, 0.5f)));

        limbs.Apply(Actor, ActorBodyPart.LeftLeg, 0.4);

        Assert.Equal(0.6f, limbs.Condition(Actor, ActorBodyPart.LeftLeg).Fraction, 3);
        Assert.Equal(1, limbs.Unruled);
    }

    [Fact]
    public void ANonFiniteDamageFractionChangesNothing()
    {
        var limbs = new ActorLimbs();

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Torso, double.NaN));
        Assert.Equal(0, limbs.Hits);
        Assert.Equal(ActorBodyPartCondition.Intact, limbs.Condition(Actor, ActorBodyPart.Torso));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void ADamageFractionAtOrBelowZeroChangesNothing(double damage)
    {
        var limbs = new ActorLimbs();

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Torso, damage));
        Assert.Equal(0, limbs.Hits);
        Assert.Equal(ActorBodyPartCondition.Intact, limbs.Condition(Actor, ActorBodyPart.Torso));
    }

    [Fact]
    public void APartCripplesOnceAndStaysCrippled()
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Torso, 1f, 0.5f)));

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Torso, 0.25));
        Assert.True(limbs.Apply(Actor, ActorBodyPart.Torso, 0.5));
        Assert.False(limbs.Apply(Actor, ActorBodyPart.Torso, 0.5));

        var condition = limbs.Condition(Actor, ActorBodyPart.Torso);
        Assert.True(condition.Crippled);
        Assert.Equal(0f, condition.Fraction, 3);
        Assert.Equal(1, limbs.Crippled);
        Assert.Equal(3, limbs.Hits);
    }

    [Fact]
    public void ResetClearsOnlyTheGivenActorsParts()
    {
        var limbs = new ActorLimbs();
        limbs.Apply(Actor, ActorBodyPart.Head, 0.5);
        limbs.Apply(Other, ActorBodyPart.Head, 0.5);

        limbs.Reset(Actor);

        Assert.Equal(ActorBodyPartCondition.Intact, limbs.Condition(Actor, ActorBodyPart.Head));
        Assert.Equal(0.5f, limbs.Condition(Other, ActorBodyPart.Head).Fraction, 3);
        Assert.Single(limbs.Parts(Other));
        Assert.Empty(limbs.Parts(Actor));
    }

    [Fact]
    public void ASourceThatFailsIsCountedAndThePartIsTreatedAsTheWholeBody()
    {
        var limbs = new ActorLimbs(new BrokenRules());

        limbs.Apply(Actor, ActorBodyPart.Torso, 0.5);

        Assert.Equal(1, limbs.RuleFailures);
        Assert.Equal(1, limbs.Unruled);
        Assert.Equal(0.5f, limbs.Condition(Actor, ActorBodyPart.Torso).Fraction, 3);
    }

    [Fact]
    public void TheCrippleLimitCripplesAtOrBelowTheLimitNotOnlyAtZero()
    {
        var limbs = new ActorLimbs(new PartRules(new ActorBodyPartRule(ActorBodyPart.Torso, 1f, 0.5f)));
        limbs.CrippleFraction = 0.2f;

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Torso, 0.1));
        Assert.True(limbs.Apply(Actor, ActorBodyPart.Torso, 0.35));
        Assert.True(limbs.Condition(Actor, ActorBodyPart.Torso).Crippled);
    }

    [Fact]
    public void APastLimitPartIsCrippledAndTakesNoFurtherDamage()
    {
        var limbs = new ActorLimbs();
        limbs.ReplaceOwner(Actor, new Dictionary<ActorBodyPart, ActorBodyPartCondition> {
            [ActorBodyPart.Head] = new(0.1f) });
        limbs.CrippleFraction = 0.2f;

        Assert.False(limbs.Apply(Actor, ActorBodyPart.Head, 0.5));
        Assert.Equal(0.1f, limbs.Condition(Actor, ActorBodyPart.Head).Fraction, 3);
        Assert.Equal(0, limbs.Crippled);
    }

    [Fact]
    public void HealUncripplesOnlyAboveTheLimit()
    {
        var limbs = new ActorLimbs { CrippleFraction = 0.2f };
        limbs.ReplaceOwner(Actor, new Dictionary<ActorBodyPart, ActorBodyPartCondition> {
            [ActorBodyPart.Head] = new(0.1f) });

        Assert.False(limbs.Heal(Actor, ActorBodyPart.Head, 0.05));
        Assert.True(limbs.Heal(Actor, ActorBodyPart.Head, 0.1));
        Assert.False(limbs.Condition(Actor, ActorBodyPart.Head).Crippled);
    }

    [Fact]
    public void CureAllRestoresEveryPartAndReportsWhetherAnyWasCrippled()
    {
        var limbs = new ActorLimbs { CrippleFraction = 0.2f };
        limbs.Apply(Actor, ActorBodyPart.Head, 0.9);
        limbs.Apply(Actor, ActorBodyPart.LeftLeg, 0.5);

        Assert.True(limbs.CureAll(Actor));
        Assert.Equal(ActorBodyPartCondition.Intact, limbs.Condition(Actor, ActorBodyPart.Head));
    }

    [Fact]
    public void CaptureRestoreRoundTripsAndRestoreReplacesOnlySavedOwners()
    {
        var limbs = new ActorLimbs();
        limbs.Apply(Actor, ActorBodyPart.Head, 0.4);
        limbs.Apply(Other, ActorBodyPart.LeftLeg, 0.25);
        var saved = limbs.Capture();

        var restored = new ActorLimbs();
        restored.Apply(Actor, ActorBodyPart.RightArm, 0.5);
        restored.Apply(Other, ActorBodyPart.Torso, 0.5);
        restored.Restore(saved);

        Assert.Equal(0.6f, restored.Condition(Actor, ActorBodyPart.Head).Fraction, 3);
        Assert.Empty(restored.Parts(Actor).Keys.Where(part => part == ActorBodyPart.RightArm));
        Assert.Equal(0.75f, restored.Condition(Other, ActorBodyPart.LeftLeg).Fraction, 3);
    }

    [Fact]
    public void RestoreClampsFractionsAndKeepsASparedLimbUncrippled()
    {
        var limbs = new ActorLimbs { CrippleFraction = 0.2f };

        limbs.Restore(new[] { (Actor.Key, ActorBodyPart.Head, 1.5f, true), (Actor.Key, ActorBodyPart.LeftLeg, 0.1f, true), (Actor.Key, ActorBodyPart.RightLeg, 0f, false) });

        Assert.Equal(1f, limbs.Condition(Actor, ActorBodyPart.Head).Fraction);
        Assert.False(limbs.Condition(Actor, ActorBodyPart.Head).Crippled);
        Assert.True(limbs.Condition(Actor, ActorBodyPart.LeftLeg).Crippled);
        Assert.False(limbs.Condition(Actor, ActorBodyPart.RightLeg).Crippled);
        Assert.False(limbs.Heal(Actor, ActorBodyPart.RightLeg, 0.5));
    }

    [Fact]
    public void OwnerKeysRoundTripThroughFromKey()
    {
        Assert.Equal(Actor, PapyrusOwnerId.FromKey(Actor.Key));
        Assert.Equal(PapyrusOwnerId.ForForm(Base), PapyrusOwnerId.FromKey(PapyrusOwnerId.ForForm(Base).Key));
        Assert.Null(PapyrusOwnerId.FromKey("nonsense"));
        Assert.Null(PapyrusOwnerId.FromKey(null));
        Assert.Null(PapyrusOwnerId.FromKey("placed:000800:Npcs.esp#"));
    }

    [Theory]
    [InlineData(0, ActorBodyPart.Torso)]
    [InlineData(1, ActorBodyPart.Head)]
    [InlineData(5, ActorBodyPart.Head)]
    [InlineData(6, ActorBodyPart.LeftArm)]
    [InlineData(7, ActorBodyPart.LeftArm)]
    [InlineData(8, ActorBodyPart.RightArm)]
    [InlineData(10, ActorBodyPart.LeftLeg)]
    [InlineData(12, ActorBodyPart.LeftLeg)]
    [InlineData(13, ActorBodyPart.RightLeg)]
    [InlineData(15, ActorBodyPart.RightLeg)]
    [InlineData(2, null)]
    [InlineData(16, null)]
    [InlineData(99, null)]
    public void BodyPartTypesMapOntoLimbsAndUnmappedTypesStayUnmapped(byte raw, ActorBodyPart? expected) =>
        Assert.Equal(expected, RadicleActorBodyPartSource.MapPart((Radicle.Interop.Native.BodyPartType)raw));
}

public class ActorLimbsSaveTests
{
    private const string Base = "000800:Npcs.esp";
    private static readonly PapyrusOwnerId Actor = PapyrusOwnerId.ForPlacedReference(Base, "000A00");

    private static IReadOnlyDictionary<string, byte[]> Json(string text) =>
        new Dictionary<string, byte[]> { [ActorLimbsSave.SectionName] = Encoding.UTF8.GetBytes(text) };

    [Fact]
    public void SectionsRoundTripThroughRead()
    {
        var limbs = new ActorLimbs();
        limbs.Apply(Actor, ActorBodyPart.Head, 0.3);

        var rows = ActorLimbsSave.Read(ActorLimbsSave.Sections(limbs));

        var row = Assert.Single(rows);
        Assert.Equal(Actor.Key, row.OwnerKey);
        Assert.Equal(ActorBodyPart.Head, row.Part);
        Assert.Equal(0.7f, row.Fraction, 3);
        Assert.False(row.Crippled);
    }

    [Fact]
    public void AnEmptyStoreWritesNoSectionAndReadsBackEmpty()
    {
        Assert.Empty(ActorLimbsSave.Sections(new ActorLimbs()));
        Assert.Empty(ActorLimbsSave.Read(new Dictionary<string, byte[]>()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"parts\":[]}")]
    [InlineData("{\"version\":1,\"version\":1,\"parts\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"parts\":[{\"owner\":\"placed:000800:Npcs.esp#000A00\",\"part\":\"Tail\",\"fraction\":0.5,\"crippled\":false}]}")]
    [InlineData("{\"version\":1,\"parts\":[{\"owner\":\"placed:000800:Npcs.esp#000A00\",\"part\":\"Head\",\"fraction\":\"x\",\"crippled\":false}]}")]
    [InlineData("{\"version\":1,\"parts\":[{\"owner\":\"bogus\",\"part\":\"Head\",\"fraction\":0.5,\"crippled\":false}]}")]
    [InlineData("{\"version\":1,\"parts\":[{\"owner\":\"placed:000800:Npcs.esp#000A00\",\"part\":\"Head\",\"fraction\":0.5}]}")]
    public void MalformedSectionsAreRefusedAsFormatErrors(string json) =>
        Assert.Throws<FormatException>(() => ActorLimbsSave.Read(Json(json)));

    [Fact]
    public void AFailedLoadRollsBackToTheCapturedLimbs()
    {
        var limbs = new ActorLimbs();
        limbs.Apply(Actor, ActorBodyPart.Head, 0.4);
        var other = PapyrusOwnerId.ForPlacedReference("000801:Npcs.esp", "000A00:Npcs.esp");
        var transaction = new LoadTransaction();
        ActorLimbsSave.RegisterRollback(transaction, limbs);
        transaction.Add(LoadStage.Actors, "restore", () =>
        {
            limbs.Apply(Actor, ActorBodyPart.Head, 0.5);
            limbs.Apply(other, ActorBodyPart.LeftLeg, 0.8);
            throw new InvalidOperationException("failed restore");
        });

        Assert.NotEmpty(transaction.Run().Failures);
        Assert.Equal(0.6f, limbs.Condition(Actor, ActorBodyPart.Head).Fraction, 3);
        Assert.Empty(limbs.Parts(other));
    }
}

internal sealed class HeldItems : IReferenceInventoryAccess
{
    public Dictionary<string, Dictionary<string, int>> Stock { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HeldItems With(string refKey, params (string Item, int Count)[] items)
    {
        Stock[refKey] = items.ToDictionary(pair => pair.Item, pair => pair.Count, StringComparer.OrdinalIgnoreCase);
        return this;
    }

    public bool TryAddItem(string refKey, string itemKey, int count)
    {
        if (!Stock.TryGetValue(refKey, out var items)) return false;
        items[itemKey] = items.GetValueOrDefault(itemKey) + count;
        return true;
    }

    public int Count(string refKey, string? itemKey) =>
        !Stock.TryGetValue(refKey, out var items) ? 0 : itemKey is null ? items.Values.Sum() : items.GetValueOrDefault(itemKey);

    public int MoveItems(string refKey, string? toRefKey, string? itemKey, int count)
    {
        if (!Stock.TryGetValue(refKey, out var source) || (toRefKey is not null && !Stock.ContainsKey(toRefKey))) return 0;
        var moved = 0;
        foreach (var (item, held) in source.ToArray().Where(pair => itemKey is null || string.Equals(pair.Key, itemKey, StringComparison.OrdinalIgnoreCase)))
        {
            var take = itemKey is null ? held : Math.Min(count, held);
            moved += take;
            if (toRefKey is not null) Stock[toRefKey][item] = Stock[toRefKey].GetValueOrDefault(item) + take;
            if (take == held) source.Remove(item);
            else source[item] = held - take;
        }
        return moved;
    }

    public IReadOnlyList<(string Item, int Count)> Held(string refKey) =>
        Stock.TryGetValue(refKey, out var items) ? items.Select(pair => (pair.Key, pair.Value)).ToArray() : Array.Empty<(string, int)>();
}

internal static class Omods
{
    public static OmodPropertyEntry Float(ushort property, byte function, float value) =>
        new((byte)OmodValueType.Float, function, property, BitConverter.SingleToUInt32Bits(value), 0, 0, null);

    public static OmodPropertyEntry Int(ushort property, byte function, int value) =>
        new((byte)OmodValueType.Int, function, property, unchecked((uint)value), 0, 0, null);

    public static OmodPropertyEntry Bool(ushort property, byte function, bool value) =>
        new((byte)OmodValueType.Bool, function, property, value ? 1u : 0u, 0, 0, null);

    public static OmodPropertyEntry Keyword(ushort property, byte function, string plugin, uint id) =>
        new((byte)OmodValueType.FormInt, function, property, id, 0, 0, new FormKey(plugin, id));
}

public sealed class ActorEquipmentNativeTests : HostFixture
{
    private const string Actor = "000A10:Base.esm";
    private const string Helmet = "000B01:Base.esm";
    private const string Hat = "000B02:Base.esm";
    private const string Suit = "000B03:Base.esm";
    private const string Shirt = "000B04:Base.esm";
    private const string Rifle = "000B05:Base.esm";
    private const string Pistol = "000B06:Base.esm";
    private const string Bottle = "000B07:Base.esm";
    private const string Ballistic = "000C01:Base.esm";
    private const string Lining = "000C02:Base.esm";
    private const string Hardened = "0000E1:Base.esm";
    private const string Plated = "0000E2:Base.esm";
    private static readonly string[] Forms = { Helmet, Hat, Suit, Shirt, Rifle, Pistol, Bottle, Ballistic, Lining, Hardened, Plated };

    private static readonly Dictionary<string, EquipSlot> Slots = new(StringComparer.OrdinalIgnoreCase)
    {
        [Helmet] = new EquipSlot(1u << 0, false),
        [Hat] = new EquipSlot(1u << 0, false),
        [Suit] = new EquipSlot((1u << 1) | (1u << 2), false),
        [Shirt] = new EquipSlot(1u << 1, false),
        [Rifle] = new EquipSlot(0, true),
        [Pistol] = new EquipSlot(0, true),
    };

    private sealed class CombatHost(Dictionary<string, IReadOnlyCollection<string>> keywords, Action<string, string?>? onEquip) : IActorCombatHost
    {
        public EquipSlot? SlotOf(string itemKey) => Slots.TryGetValue(itemKey, out var slot) ? slot : null;
        public IReadOnlyCollection<string>? RecordKeywords(string itemKey) => keywords.GetValueOrDefault(itemKey);
        public void OnEquip(string actor, string? item) => onEquip?.Invoke(actor, item);
    }

    private sealed record Run(List<long> Reported, EquipmentNativeAdapters Equipment, ObjectModNativeAdapters Mods,
        ActorEquipment State, ReferenceItemEvents Events, AdapterReport Report);

    private Run Play(HostKind kind, HeldItems access, string body, OmodPropertiesReader? omods = null,
        Action<string, string?>? onEquip = null)
    {
        var reported = new List<long>();
        var gate = TestHosts.Gate((EquipmentNativeAdapters.SystemKey, "APPROXIMATED"), (ObjectModNativeAdapters.SystemKey, "APPROXIMATED"),
            (InventoryNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "Function RemoveItem(Form akItemToRemove, int aiCount = 1, bool abSilent = false, ObjectReference akOtherContainer = None) native",
                "bool Function AttachModToInventoryItem(Form akItem, Form akMod) native",
                "bool Function AttachMod(Form akMod, int index = 0) native",
                "Function RemoveMod(Form akMod) native",
                "Function RemoveAllMods() native",
                "Form[] Function GetAllMods() native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function EquipItem(Form akItem, bool abPreventRemoval = false, bool abSilent = false) native",
                "Function UnequipItem(Form akItem, bool abPreventEquip = false, bool abSilent = false) native",
                "bool Function IsEquipped(Form akItem) native",
                "Function UnequipAll() native",
                "Function UnequipItemSlot(int aiSlot) native",
                "bool Function WornHasKeyword(Form akKeyword) native"),
            TestHosts.Stub("Probe", null,
                "Actor Function Wearer() global native",
                "Form Function F(int i) global native",
                "Function Report(bool value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  Actor a = Probe.Wearer()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Wearer"), _ => PapyrusValue.FromObject(new EngineObjectReference(Actor) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "F"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer])));
        host.RegisterNative(new NativeId("Probe", "Report"), arguments => { reported.Add(arguments[0].Flag ? 1 : 0); return PapyrusValue.None; });

        var state = new ActorEquipment();
        var events = new ReferenceItemEvents(new EventRegistrations());
        var stack = new ObjectModStack(omods ?? (_ => null), key => key.StartsWith("0000E", StringComparison.Ordinal), (_, row) => row.Property == 31);
        var keywords = new Dictionary<string, IReadOnlyCollection<string>> { [Helmet] = new[] { Hardened } };
        var equipment = new EquipmentNativeAdapters(host, gate, new EquipmentNativeState(state, access, stack, events), new CombatHost(keywords, onEquip));
        var mods = new ObjectModNativeAdapters(host, gate, stack, access);
        var report = equipment.Bind();
        mods.Bind();
        new InventoryNativeAdapters(host, gate, access, events, state, stack).Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        return new Run(reported, equipment, mods, state, events, report);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ReferenceModNativesReturnAttachedModsAndRemoveThem(HostKind kind)
    {
        var access = new HeldItems().With(Actor);
        var run = Play(kind, access,
            "  Probe.Report(a.GetAllMods().Length == 0)\n" +
            "  Probe.Report(a.AttachMod(Probe.F(8)))\n" +
            "  Probe.Report(a.GetAllMods().Length == 1)\n" +
            "  a.RemoveMod(Probe.F(8))\n" +
            "  Probe.Report(a.GetAllMods().Length == 0)\n" +
            "  Probe.Report(a.AttachMod(Probe.F(8)))\n" +
            "  a.RemoveAllMods()\n" +
            "  Probe.Report(a.GetAllMods().Length == 0)\n",
            _ => Array.Empty<OmodPropertyEntry>());
        Assert.Equal(new long[] { 1, 1, 1, 1, 1, 1 }, run.Reported);
    }

    private static string Equipped(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"  Probe.Report(a.IsEquipped(Probe.F({i})))\n"));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EquipPreservesCarriedFormForNonEquipmentAndNone(HostKind kind)
    {
        var carried = new List<(string, string?)>();
        Play(kind, new HeldItems(), "  a.EquipItem(Probe.F(6))\n  a.EquipItem(None)",
            onEquip: (actor, item) => carried.Add((actor, item)));
        Assert.Equal(new[] { (Actor, (string?)Bottle), (Actor, (string?)null) }, carried);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EquippingDisplacesEveryWornPieceThatSharesABipedSlotAndOnlyOneWeaponIsHeld(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Helmet, 1), (Hat, 1), (Suit, 1), (Shirt, 1), (Rifle, 1), (Pistol, 1));

        var run = Play(kind, access,
            "  a.EquipItem(Probe.F(0))\n  a.EquipItem(Probe.F(2))\n  a.EquipItem(Probe.F(4))\n" + Equipped(6) +
            "  a.EquipItem(Probe.F(1))\n  a.EquipItem(Probe.F(3))\n  a.EquipItem(Probe.F(5))\n" + Equipped(6));

        Assert.Equal(6, run.Report.Bound);
        Assert.Equal(new long[] { 1, 0, 1, 0, 1, 0, 0, 1, 0, 1, 0, 1 }, run.Reported.ToArray());
        Assert.Equal(new[] { Hat, Shirt, Pistol }, run.State.WornBy(Actor).OrderBy(item => item, StringComparer.Ordinal).ToArray());
        Assert.Equal((1u << 0) | (1u << 1), run.State.OccupiedMask(Actor));
        Assert.Equal(0, run.Equipment.Unapplied);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void EquipItemAddsAnItemTheActorLacksAndRefusesAnItemWithNoSlot(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Bottle, 3));

        var run = Play(kind, access, "  a.EquipItem(Probe.F(0), True)\n  a.EquipItem(Probe.F(6))\n  a.EquipItem(None)\n" + Equipped(7));

        Assert.Equal(new long[] { 1, 0, 0, 0, 0, 0, 0 }, run.Reported.ToArray());
        Assert.Equal(1, access.Count(Actor, Helmet));
        Assert.Equal(3, access.Count(Actor, Bottle));
        Assert.True(run.State.IsRemovalPrevented(Actor, Helmet));
        Assert.Equal(2, run.Equipment.Unapplied);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ScriptEquipDoesNotDisplaceAPinnedPieceUntilUnpinned(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Suit, 1), (Shirt, 1));
        var run = Play(kind, access,
            "  a.EquipItem(Probe.F(2), True)\n" + Equipped(3) +
            "  a.EquipItem(Probe.F(3))\n" + Equipped(4) +
            "  a.EquipItem(Probe.F(2), False)\n" +
            "  a.EquipItem(Probe.F(3))\n" + Equipped(4));
        Assert.Equal(new long[] { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 1 }, run.Reported.ToArray());
        Assert.False(run.State.IsEquipped(Actor, Suit));
        Assert.False(run.State.IsRemovalPrevented(Actor, Suit));
        Assert.True(run.State.IsEquipped(Actor, Shirt));
        Assert.Equal(1, run.Equipment.Unapplied);
        Assert.Equal(new[] { "OnItemEquipped", "OnItemUnequipped", "OnItemEquipped" }, run.Events.Queued.Select(queued => queued.Name).ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ExplicitScriptEquipOverridesPreventEquipButRespectsPreventRemoval(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Helmet, 1), (Suit, 1), (Shirt, 1));
        var run = Play(kind, access,
            "  a.UnequipItem(Probe.F(0), True)\n" +
            "  a.EquipItem(Probe.F(0))\n" +
            "  a.EquipItem(Probe.F(2), True)\n" +
            "  a.EquipItem(Probe.F(3))\n" + Equipped(4));
        Assert.Equal(new long[] { 1, 0, 1, 0 }, run.Reported.ToArray());
        Assert.True(run.State.IsEquipped(Actor, Helmet));
        Assert.False(run.State.IsEquipBlocked(Actor, Helmet));
        Assert.True(run.State.IsEquipped(Actor, Suit));
        Assert.True(run.State.IsRemovalPrevented(Actor, Suit));
        Assert.False(run.State.IsEquipped(Actor, Shirt));
        Assert.Equal(2, run.Equipment.Unapplied);
        Assert.Equal(2, run.Events.Queued.Count(queued => queued.Name == "OnItemEquipped"));
        Assert.True(run.State.CanEquip(Actor, Helmet));
        var pinned = new ActorEquipment();
        pinned.Equip("actor", "suit", new EquipSlot(6, false), true);
        pinned.Unequip("actor", "gear", true);
        Assert.False(pinned.CanEquipTo("actor", "gear", new EquipSlot(2, false)));
        Assert.False(pinned.CanEquipTo("actor", "vest", new EquipSlot(2, false)));
        Assert.False(pinned.EquipOk("actor", "gear", new EquipSlot(2, false)));
        Assert.Empty(pinned.Equip("actor", "vest", new EquipSlot(2, false), false));
        Assert.False(pinned.IsEquipped("actor", "vest"));
        Assert.Empty(pinned.EquipForced("actor", "vest", new EquipSlot(2, false), false));
        Assert.True(pinned.IsEquipped("actor", "suit"));
        Assert.False(pinned.IsEquipped("actor", "vest"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void UnequipItemSlotAndUnequipAllTakeOffWornPiecesAndKeepThemInTheInventory(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Helmet, 1), (Suit, 1), (Rifle, 1));

        var run = Play(kind, access,
            "  a.EquipItem(Probe.F(0))\n  a.EquipItem(Probe.F(2))\n  a.EquipItem(Probe.F(4))\n" +
            "  a.UnequipItemSlot(2)\n  a.UnequipItemSlot(40)\n" + Equipped(5) +
            "  a.UnequipItem(Probe.F(0), True)\n  a.UnequipItem(Probe.F(0))\n" + Equipped(1) +
            "  a.UnequipAll()\n" + Equipped(5));

        Assert.Equal(new long[] { 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, run.Reported.ToArray());
        Assert.True(run.State.IsEquipBlocked(Actor, Helmet));
        Assert.Equal(3, access.Count(Actor, null));
        Assert.Equal(1, run.Equipment.Unapplied);
        Assert.Equal(new[] { "OnItemEquipped", "OnItemEquipped", "OnItemEquipped", "OnItemUnequipped", "OnItemUnequipped", "OnItemUnequipped" },
            run.Events.Queued.Select(queued => queued.Name).ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RemovingTheLastWornCopyUnequipsItButRemovingASpareDoesNot(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Helmet, 2), (Rifle, 1));

        var run = Play(kind, access,
            "  a.EquipItem(Probe.F(0))\n  a.EquipItem(Probe.F(4))\n  a.RemoveItem(Probe.F(0), 1)\n" + Equipped(1) +
            "  a.RemoveItem(Probe.F(0), 1)\n  a.RemoveItem(Probe.F(4), 1)\n" + Equipped(5));

        Assert.Equal(new long[] { 1, 0, 0, 0, 0, 0 }, run.Reported.ToArray());
        Assert.Empty(run.State.WornBy(Actor));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WornHasKeywordReadsRecordKeywordsWithTheAttachedModKeywordRowsApplied(HostKind kind)
    {
        var access = new HeldItems().With(Actor, (Helmet, 1), (Suit, 1));
        var omods = new Dictionary<string, IReadOnlyList<OmodPropertyEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            [Ballistic] = new[] { Omods.Keyword(31, 2, "Base.esm", 0xE2), Omods.Keyword(31, 1, "Base.esm", 0xE1), Omods.Keyword(99, 2, "Base.esm", 0xE1) },
            [Lining] = new[] { Omods.Keyword(31, 2, "Base.esm", 0xE3) },
        };

        var run = Play(kind, access,
            "  a.EquipItem(Probe.F(0))\n" +
            "  Probe.Report(a.WornHasKeyword(Probe.F(9)))\n  Probe.Report(a.WornHasKeyword(Probe.F(10)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(0), Probe.F(7)))\n" +
            "  Probe.Report(a.WornHasKeyword(Probe.F(9)))\n  Probe.Report(a.WornHasKeyword(Probe.F(10)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(1), Probe.F(8)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(2), Probe.F(6)))\n" +
            "  Probe.Report(a.WornHasKeyword(None))\n",
            key => omods.GetValueOrDefault(key));

        Assert.Equal(new long[] { 1, 0, 1, 0, 1, 0, 0, 0 }, run.Reported.ToArray());
        Assert.Equal(2, run.Mods.Unapplied);
    }
}

public sealed class ObjectModStackTests
{
    private const string Holder = "000A10:Base.esm";
    private const string Crate = "000A11:Base.esm";
    private const string Rifle = "000B05:Base.esm";
    private const ushort Damage = 28;
    private const ushort Automatic = 25;
    private const ushort Capacity = 12;

    private static readonly Dictionary<string, IReadOnlyList<OmodPropertyEntry>> Records = new(StringComparer.OrdinalIgnoreCase)
    {
        ["000C01:Base.esm"] = new[] { Omods.Float(Damage, 1, 0.5f), Omods.Bool(Automatic, 2, true) },
        ["000C02:Base.esm"] = new[] { Omods.Float(Damage, 2, 4f), Omods.Int(Capacity, 1, 3) },
        ["000C03:Base.esm"] = new[] { Omods.Float(Damage, 0, 10f), Omods.Int(Capacity, 0, 30), Omods.Bool(Automatic, 1, false) },
    };

    private static ObjectModStack Stack() => new(key => Records.GetValueOrDefault(key), _ => true, (_, row) => row.Property == 31);

    [Fact]
    public void ModStacksRoundTripInOrderAndRejectInvalidStateWithoutMutation()
    {
        var source = Stack();
        Assert.True(source.Attach(Holder, ObjectModStack.Self, "000C01:Base.esm"));
        Assert.True(source.Attach(Holder, "000B01:Base.esm", "000C02:Base.esm"));
        var saved = source.Sections();
        var target = Stack();
        target.Apply(saved);
        Assert.Equal(source.ModsOf(Holder, ObjectModStack.Self), target.ModsOf(Holder, ObjectModStack.Self));
        Assert.Equal(source.ModsOf(Holder, "000B01:Base.esm"), target.ModsOf(Holder, "000B01:Base.esm"));
        var invalid = new Dictionary<string, byte[]> { [ObjectModStack.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"Version\":1,\"Stacks\":[{\"Holder\":\"x\",\"Item\":\"\",\"Mods\":[\"a\",\"A\"]}]}") };
        Assert.Throws<FormatException>(() => target.Apply(invalid));
        Assert.Equal(source.ModsOf(Holder, ObjectModStack.Self), target.ModsOf(Holder, ObjectModStack.Self));
        target.Apply(new Dictionary<string, byte[]>());
        Assert.False(target.HasMods);
    }

    [Fact]
    public void ARelativeZoomFovRowAppliesToAWeaponWithNoZoomMultiplier()
    {
        var gun = OpenCommonwealth.Services.Combat.WeaponInfo.Read(_ => null, _ => null);
        var row = Omods.Float(OpenCommonwealth.Services.Combat.WeaponProperty.FovMult, 1, 0.5f);

        Assert.Equal(1.5f, OpenCommonwealth.Services.Combat.ObjectModMath.Apply(gun, [row]).ZoomFovMultiplier);
    }

    [Fact]
    public void StatRowsFoldInAttachOrderAsSetMulAddAndAdd()
    {
        var stack = Stack();
        Assert.Equal(20, stack.Stat(Holder, Rifle, Damage, 20));

        Assert.True(stack.Attach(Holder, Rifle, "000C01:Base.esm"));
        Assert.True(stack.Attach(Holder, Rifle, "000C02:Base.esm"));
        Assert.False(stack.Attach(Holder, Rifle, "000C02:Base.esm"));
        Assert.False(stack.Attach(Holder, Rifle, "000C09:Base.esm"));

        Assert.Equal(34, stack.Stat(Holder, Rifle, Damage, 20));
        Assert.Equal(10, stack.Stat(Holder, Rifle, Capacity, 10));
        Assert.True(stack.Flag(Holder, Rifle, Automatic, false));

        Assert.True(stack.Attach(Holder, Rifle, "000C03:Base.esm"));
        Assert.Equal(10, stack.Stat(Holder, Rifle, Damage, 20));
        Assert.Equal(30, stack.Stat(Holder, Rifle, Capacity, 10));
        Assert.False(stack.Flag(Holder, Rifle, Automatic, false));
    }

    [Fact]
    public void ModsOnTheHolderItselfAreKeptApartFromModsOnItsInventoryItems()
    {
        var stack = Stack();
        Assert.True(stack.Attach(Holder, ObjectModStack.Self, "000C01:Base.esm"));
        Assert.True(stack.Attach(Holder, Rifle, "000C02:Base.esm"));

        Assert.Equal(new[] { "000C01:Base.esm" }, stack.ModsOf(Holder, ObjectModStack.Self).ToArray());
        Assert.True(stack.Remove(Holder, ObjectModStack.Self, "000C01:Base.esm"));
        Assert.False(stack.Remove(Holder, ObjectModStack.Self, "000C01:Base.esm"));
        Assert.Equal(new[] { "000C02:Base.esm" }, stack.ModsOf(Holder, Rifle).ToArray());
        Assert.Equal(1, stack.RemoveAll(Holder, Rifle));
        Assert.Empty(stack.ModsOf(Holder, Rifle));
    }

    [Fact]
    public void ModsFollowAnItemThatLeftItsHolderAndAreDroppedWhenItLeavesTheGame()
    {
        var stack = Stack();
        stack.Attach(Holder, Rifle, "000C01:Base.esm");
        stack.MoveItem(Holder, Crate, Rifle);
        Assert.Empty(stack.ModsOf(Holder, Rifle));
        Assert.Equal(new[] { "000C01:Base.esm" }, stack.ModsOf(Crate, Rifle).ToArray());

        stack.MoveItem(Crate, null, Rifle);
        Assert.Empty(stack.ModsOf(Crate, Rifle));
    }

    [Fact]
    public void KeywordRowsAddRemoveAndIgnoreFormsThatAreNotKeywords()
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "0000E1:Base.esm" };
        KeywordFormPredicate isKeyword = key => key.StartsWith("0000E", StringComparison.Ordinal);

        OmodFold.Keyword(keywords, Omods.Keyword(31, 2, "Base.esm", 0xE2), isKeyword);
        OmodFold.Keyword(keywords, Omods.Keyword(31, 1, "Base.esm", 0xE1), isKeyword);
        OmodFold.Keyword(keywords, Omods.Keyword(31, 2, "Base.esm", 0xF1), isKeyword);
        OmodFold.Keyword(keywords, Omods.Float(31, 2, 1f), isKeyword);

        Assert.Equal(new[] { "0000E2:Base.esm" }, keywords.ToArray());
    }

    private sealed class FakeMods(Dictionary<string, OmodModProperties> mods) : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) => mods.GetValueOrDefault(modKey)?.Rows;

        public OmodModProperties? Mod(string modKey) => mods.GetValueOrDefault(modKey);
    }

    private sealed class MirrorAccess : IReferenceInventoryAccess
    {
        public readonly List<(string Item, object? State, int Count)> Entries = [];

        public List<(string Item, object? From, object? To)> Replaced { get; } = [];

        public bool TryAddItem(string refKey, string itemKey, int count) => false;

        public int Count(string refKey, string? itemKey) => 0;

        public int MoveItems(string refKey, string? toRefKey, string? itemKey, int count) => 0;

        public IReadOnlyList<(string Item, int Count)> Held(string refKey) => [];

        public IReadOnlyList<(string Item, object? State, int Count)>? EntriesOf(string refKey) => Entries;

        public bool ReplaceEntryState(string refKey, string itemKey, object? fromState, object? toState)
        {
            Replaced.Add((itemKey, fromState, toState));
            return true;
        }
    }

    [Fact]
    public void FoldItemKeepsWeaponAndArmorPropertyIdsApartByFormType()
    {
        var genericRows = new[] { Omods.Float(ItemProperty.Weight, 2, 3f), Omods.Float(ItemProperty.Value, 2, 5f) };
        var armorRows = new[] { Omods.Float(ArmorProperty.Weight, 2, 3f), Omods.Float(ArmorProperty.Value, 2, 5f) };
        Assert.Equal(10, ObjectModMath.FoldItem(10, 100, genericRows, ObjectModMath.WeaponFormType).Weight);
        Assert.Equal(100, ObjectModMath.FoldItem(10, 100, genericRows, ObjectModMath.WeaponFormType).Value);
        Assert.Equal(10, ObjectModMath.FoldItem(10, 100, genericRows, ObjectModMath.ArmorFormType).Weight);
        Assert.Equal(100, ObjectModMath.FoldItem(10, 100, genericRows, ObjectModMath.ArmorFormType).Value);
        Assert.Equal(10, ObjectModMath.FoldItem(10, 100, armorRows, ObjectModMath.WeaponFormType).Weight);
        Assert.Equal(100, ObjectModMath.FoldItem(10, 100, armorRows, ObjectModMath.WeaponFormType).Value);
        var armor = ObjectModMath.FoldItem(10, 100, armorRows, ObjectModMath.ArmorFormType);
        Assert.Equal(13, armor.Weight);
        Assert.Equal(105, armor.Value);
    }

    [Fact]
    public void RowsForDropsModsWhoseFormTypeDoesNotMatchTheItem()
    {
        var weaponMod = new OmodModProperties(ObjectModMath.WeaponFormType, [Omods.Float(0, 2, 3f)]);
        var armorMod = new OmodModProperties(ObjectModMath.ArmorFormType, [Omods.Float(0, 2, 7f)]);
        var records = new FakeMods(new Dictionary<string, OmodModProperties>(StringComparer.OrdinalIgnoreCase)
        {
            ["000C01:Base.esm"] = weaponMod,
            ["000C02:Base.esm"] = armorMod,
        });
        var armorRows = ObjectModMath.RowsFor(["000C01:Base.esm", "000C02:Base.esm"], records, ObjectModMath.ArmorFormType).ToArray();
        Assert.Equal(armorMod.Rows, armorRows);
    }

    [Fact]
    public void DisplayNameAppendsEachModNameOnce()
    {
        var reader = new FakeNames().With("000C01:Base.esm", "Polished").With("000C02:Base.esm", "Rifle");
        var state = new ItemState(["000C01:Base.esm", "000C02:Base.esm"]);
        Assert.Equal("Rifle Polished", PlayerInventoryItems.DisplayName("Rifle", state, reader));
        Assert.Equal("Rifle", PlayerInventoryItems.DisplayName("Rifle", ItemState.Plain, reader));
    }

    internal sealed class FakeNames : IRecordReader
    {
        private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

        public FakeNames With(string id, string name)
        {
            _names[id] = name;
            return this;
        }

        public long FailureCount => 0;
        public string? Signature(string id) => null;
        public string? EditorId(string id) => null;
        public string? Name(string id) => _names.GetValueOrDefault(id);
        public string? Scalar(string id, string path) => null;
        public string? Text(string id, string path) => null;
        public string? Description(string id) => null;
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => null;
        public IReadOnlyList<string>? List(string id, string path) => null;
        public string? ResolveFormId(string id, uint rawFormId) => null;
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => [];
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => null;
        public IReadOnlyList<RecordCondition>? Conditions(string id) => null;
        public int? ConditionCount(string id) => null;
        public LockData? Lock(string id) => null;
        public IReadOnlyList<string> Winners(string signature) => [];
        public string? FindEditorId(string editorId, string? signature = null) => null;
        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => [];
        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => [];
        public RadioReceiverFacts? RadioReceiver(string transmitterId) => null;
        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => null;
        public int? BenchTypeOf(string id) => null;
        public bool IsPowerArmorFrame(string id) => false;
        public IReadOnlyList<string> KeywordsOf(string id) => [];
    }

    [Fact]
    public void MirrorReplacesOnlyTheEntryWhoseStateMatchesTheStack()
    {
        var plain = ItemState.Plain;
        var other = new ItemState(["000C09:Base.esm"]);
        var access = new MirrorAccess();
        access.Entries.Add((Rifle, plain, 1));
        access.Entries.Add((Rifle, other, 2));
        var stack = Mirrored(access);
        Assert.True(stack.Attach(Holder, Rifle, "000C01:Base.esm"));
        Assert.Single(access.Replaced);
        Assert.Equal(plain, access.Replaced[0].From as ItemState);
        Assert.Equal(new ItemState(["000C01:Base.esm"]), access.Replaced[0].To as ItemState);
    }

    [Fact]
    public void AScriptModReachesAnItemThatAlreadyCarriesModsAndComesOffAgain()
    {
        var templated = new ItemState(["000C09:Base.esm"]);
        var access = new MirrorAccess();
        access.Entries.Add((Rifle, templated, 1));
        var stack = Mirrored(access);
        Assert.True(stack.Attach(Holder, Rifle, "000C01:Base.esm"));
        var modded = access.Replaced[0].To;
        Assert.Equal(new ItemState(["000C01:Base.esm", "000C09:Base.esm"]), modded as ItemState);

        access.Entries[0] = (Rifle, modded, 1);
        Assert.True(stack.Remove(Holder, Rifle, "000C01:Base.esm"));
        Assert.Equal(templated, access.Replaced[1].To as ItemState);
    }

    [Fact]
    public void TheCopyThatTookAScriptModIsStillChosenAfterASaveAndLoad()
    {
        var access = new MirrorAccess();
        access.Entries.Add((Rifle, new ItemState(["000C09:Base.esm", "000C08:Base.esm"]), 1));
        access.Entries.Add((Rifle, new ItemState(["000C01:Base.esm", "000C07:Base.esm"]), 1));
        var stack = Mirrored(access);
        Assert.True(stack.Attach(Holder, Rifle, "000C01:Base.esm"));
        var modded = access.Replaced[0].To;
        access.Entries[0] = (Rifle, modded, 1);

        var loaded = Mirrored(access);
        loaded.Apply(stack.Sections());
        Assert.True(loaded.Attach(Holder, Rifle, "000C02:Base.esm"));

        Assert.Equal(modded as ItemState, access.Replaced[1].From as ItemState);
    }

    [Fact]
    public void AScriptAttachOfAModTheCopyAlreadyCarriesLeavesItOnThroughARemove()
    {
        var access = new MirrorAccess();
        access.Entries.Add((Rifle, new ItemState(["000C01:Base.esm"]), 1));
        var stack = Mirrored(access);

        Assert.False(stack.Attach(Holder, Rifle, "000C01:Base.esm"));
        Assert.False(stack.Remove(Holder, Rifle, "000C01:Base.esm"));

        Assert.Empty(access.Replaced);
        Assert.Empty(stack.ModsOf(Holder, Rifle));
    }

    private static ObjectModStack Mirrored(MirrorAccess access) =>
        new(key => Records.GetValueOrDefault(key), _ => true, (_, row) => row.Property == 31)
        {
            MirrorAccess = access,
            WithModState = (state, mod) => state is ItemState item && !item.Has(mod) ? item.With(mod) : state,
            WithoutModState = (state, mod) => state is ItemState item && item.Has(mod) ? item.Without(mod) : state,
            ModsReader = (state, _) => state is ItemState item ? item.Mods.ToArray() : null,
        };
}

public sealed class ReferenceItemEventTests : HostFixture
{
    private const string Chest = "000A00:Base.esm";
    private const string Crate = "000A01:Base.esm";
    private const string Actor = "000A10:Base.esm";
    private const string Ammo = "000B02:Base.esm";
    private const string Helmet = "000B01:Base.esm";
    private const string Listener =
        "Form Property Filter Auto\nFunction Subscribe()\n  AddInventoryEventFilter(Filter)\nEndFunction\n" +
        "Function AddFilter(Form value)\n  AddInventoryEventFilter(value)\nEndFunction\nFunction RemoveFilter(Form value)\n  RemoveInventoryEventFilter(value)\nEndFunction\n" +
        "Event OnItemAdded(Form akBaseItem, int aiItemCount, ObjectReference akItemReference, ObjectReference akSourceContainer)\n" +
        "  Probe.Heard(\"added\", aiItemCount, akSourceContainer)\nEndEvent\n" +
        "Event OnItemRemoved(Form akBaseItem, int aiItemCount, ObjectReference akItemReference, ObjectReference akDestContainer)\n" +
        "  Probe.Heard(\"removed\", aiItemCount, akDestContainer)\nEndEvent\n" +
        "Event OnItemEquipped(Form akBaseObject, ObjectReference akReference)\n  Probe.Heard(\"equipped\", 1, None)\nEndEvent\n" +
        "Event OnItemUnequipped(Form akBaseObject, ObjectReference akReference)\n  Probe.Heard(\"unequipped\", 1, None)\nEndEvent\n";

    private IScriptHost Host(EvidenceGate gate, List<string> heard, string body)
    {
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "Function AddInventoryEventFilter(Form akFilter) native", "Function RemoveInventoryEventFilter(Form akFilter) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function AddItem(Form akItemToAdd, int aiCount = 1, bool abSilent = false) native",
                "Function RemoveItem(Form akItemToRemove, int aiCount = 1, bool abSilent = false, ObjectReference akOtherContainer = None) native",
                "Function RemoveAllItems(ObjectReference akTransferTo = None, bool abKeepOwnership = false) native"),
            TestHosts.Stub("Actor", "ObjectReference", "Function EquipItem(Form akItem, bool abPreventRemoval = false, bool abSilent = false) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Ref(int i) global native",
                "Actor Function Wearer() global native",
                "Form Function Item(int i) global native",
                "Function Heard(string what, int count, ObjectReference other) global native"),
            new ScriptSpec("FilterForm", "Scriptname FilterForm extends Form\n"),
            new ScriptSpec("ContainerListener", "Scriptname ContainerListener extends ObjectReference\n" + Listener),
            new ScriptSpec("ActorListener", "Scriptname ActorListener extends Actor\n" + Listener),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" + body + "\nEndFunction\n")));
        var refs = new[] { Chest, Crate };
        var items = new[] { Ammo, Helmet };
        host.RegisterNative(new NativeId("Probe", "Ref"), arguments => PapyrusValue.FromObject(new EngineObjectReference(refs[arguments[0].Integer]) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Wearer"), _ => PapyrusValue.FromObject(new EngineObjectReference(Actor) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Item"), arguments => PapyrusValue.FromObject(new EngineObjectReference(items[arguments[0].Integer])));
        host.RegisterNative(new NativeId("Probe", "Heard"), arguments =>
        {
            var other = arguments[2].Reference is EngineObjectReference reference ? reference.Identity : "none";
            heard.Add($"{arguments[0].Text} {arguments[1].Integer} {other}");
            return PapyrusValue.None;
        });
        return host;
    }

    private static ScriptInstance Listen(IScriptHost host, string script, string refKey)
    {
        var instance = host.Attach(script, owner: PapyrusOwnerId.ForPlacedReference("000900:Base.esm", refKey));
        Assert.True(host.Initialize(instance).Completed);
        return instance;
    }

    private static void Call(IScriptHost host)
    {
        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed);
        var result = host.RunEvent(caller, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
    }

    private static EvidenceGate Gate() => TestHosts.Gate((InventoryNativeAdapters.SystemKey, "APPROXIMATED"), (EquipmentNativeAdapters.SystemKey, "APPROXIMATED"), (ScriptEventNativeAdapters.SystemKey, "ENGINE_POLICY"));

    [Fact]
    public void ATransferRaisesRemovedOnTheSourceAndAddedOnTheDestinationOnlyThroughAnInventoryFilter()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard,
            "  Probe.Ref(0).AddItem(Probe.Item(0), 5)\n  Probe.Ref(0).RemoveItem(Probe.Item(0), 2, False, Probe.Ref(1))\n  Probe.Ref(0).RemoveItem(Probe.Item(1), 1)");
        var registrations = new EventRegistrations();
        var events = new ReferenceItemEvents(registrations);
        var access = new HeldItems().With(Chest).With(Crate, (Helmet, 1));
        new InventoryNativeAdapters(host, gate, access, events).Bind();
        var chest = Listen(host, "ContainerListener", Chest);
        var crate = Listen(host, "ContainerListener", Crate);
        registrations.Add(chest, ScriptEventNativeAdapters.InventoryFilterKind, Ammo);

        Call(host);
        Assert.Empty(heard);
        Assert.Equal(3, events.Pending);
        Assert.Equal(2, events.Drain(host));
        Assert.Equal(new[] { "added 5 none", "removed 2 " + Crate }, heard.ToArray());
        Assert.Equal(1, events.Unheard);
        Assert.Equal(2, access.Count(Crate, Ammo));

        registrations.Add(crate, ScriptEventNativeAdapters.InventoryFilterKind, "none");
        heard.Clear();
        events.ItemAdded(Crate, Ammo, 3, Chest);
        Assert.Equal(1, events.Drain(host));
        Assert.Equal(new[] { "added 3 " + Chest }, heard.ToArray());
    }

    [Fact]
    public void FormOwnerFilterReceivesEventsForItsBareItemKey()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard, "  Probe.Ref(0).AddItem(Probe.Item(0), 1)");
        var registrations = new EventRegistrations();
        var events = new ReferenceItemEvents(registrations);
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();
        new InventoryNativeAdapters(host, gate, new HeldItems().With(Chest), events).Bind();
        var form = host.Attach("FilterForm", owner: PapyrusOwnerId.ForForm(Ammo));
        Assert.True(host.Initialize(form).Completed);
        var listener = host.Attach("ContainerListener", new Dictionary<string, PapyrusValue> { ["Filter"] = PapyrusValue.FromObject(form) }, PapyrusOwnerId.ForPlacedReference("000900:Base.esm", Chest));
        Assert.True(host.Initialize(listener).Completed);
        Assert.True(host.RunEvent(listener, "Subscribe").Completed);
        Call(host);
        Assert.Equal(1, events.Drain(host));
        Assert.Equal(new[] { "added 1 none" }, heard);
    }

    [Fact]
    public void InventoryFilterCanonicalizesFormsForAddRemoveAndListLookup()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard, "");
        var registrations = new EventRegistrations();
        var lookups = new List<string>();
        var events = new ReferenceItemEvents(registrations, (filter, item) => { lookups.Add(filter); return filter == Ammo && item == Helmet; });
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();
        var listener = Listen(host, "ContainerListener", Chest);
        var form = host.Attach("FilterForm", owner: PapyrusOwnerId.ForForm(Ammo));
        Assert.True(host.Initialize(form).Completed);
        var owned = PapyrusValue.FromObject(form);
        var bare = PapyrusValue.FromObject(new EngineObjectReference(Ammo.ToLowerInvariant()));

        Assert.True(host.RunEvent(listener, "AddFilter", owned).Completed);
        Assert.True(host.RunEvent(listener, "AddFilter", bare).Completed);
        Assert.Equal(Ammo, Assert.Single(registrations.Of(ScriptEventNativeAdapters.InventoryFilterKind)).Filter);
        events.ItemAdded(Chest, Helmet, 1, null);
        Assert.Equal(1, events.Drain(host));
        Assert.Equal(new[] { Ammo }, lookups);
        Assert.True(host.RunEvent(listener, "RemoveFilter", bare).Completed);
        Assert.Empty(registrations.Of(ScriptEventNativeAdapters.InventoryFilterKind));
        events.ItemAdded(Chest, Ammo, 1, null);
        Assert.Equal(0, events.Drain(host));
    }

    private sealed class InventoryLists : IFormListSource
    {
        public IReadOnlyList<string>? BaseForms(string key) => key == Ammo ? new[] { Helmet } : null;
    }

    [Fact]
    public void FormListFiltersFollowBaseAndScriptAddedMembers()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard, "");
        var registrations = new EventRegistrations();
        var lists = new FormListRuntime(new InventoryLists());
        var events = new ReferenceItemEvents(registrations, lists.HasForm);
        var listener = Listen(host, "ContainerListener", Chest);
        registrations.Add(listener, ScriptEventNativeAdapters.InventoryFilterKind, Ammo);

        events.ItemAdded(Chest, Helmet, 1, null);
        Assert.Equal(1, events.Drain(host));
        Assert.True(lists.AddForm(Ammo, "000B03:Base.esm"));
        events.ItemRemoved(Chest, "000B03:Base.esm", 2, null);
        Assert.Equal(1, events.Drain(host));
        Assert.True(lists.RemoveAddedForm(Ammo, "000B03:Base.esm"));
        events.ItemRemoved(Chest, "000B03:Base.esm", 1, null);
        Assert.Equal(0, events.Drain(host));
        Assert.Equal(new[] { "added 1 none", "removed 2 none" }, heard);
    }

    [Fact]
    public void LegacyReferenceOwnerFilterUsesItsReferenceIdentity()
    {
        var gate = Gate();
        var host = Host(gate, new List<string>(), "");
        var registrations = new EventRegistrations();
        var lookups = new List<string>();
        var events = new ReferenceItemEvents(registrations, (filter, _) => { lookups.Add(filter); return true; });
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();
        var listener = Listen(host, "ContainerListener", Chest);
        var owner = PapyrusOwnerId.ForPlacedReference(Ammo, Crate);
        var filter = host.Attach("FilterForm", owner: owner);
        Assert.True(host.Initialize(filter).Completed);
        registrations.Add(listener, ScriptEventNativeAdapters.InventoryFilterKind, owner.Key);

        events.ItemAdded(Chest, Helmet, 1, null);
        Assert.Equal(1, events.Drain(host));
        Assert.Equal(new[] { Crate }, lookups);
        Assert.True(host.RunEvent(listener, "AddFilter", PapyrusValue.FromObject(filter)).Completed);
        Assert.Single(registrations.Of(ScriptEventNativeAdapters.InventoryFilterKind));
        Assert.True(host.RunEvent(listener, "RemoveFilter", PapyrusValue.FromObject(filter)).Completed);
        Assert.Empty(registrations.Of(ScriptEventNativeAdapters.InventoryFilterKind));
    }

    [Fact]
    public void InventoryAccessRequiresAnExplicitHeldSnapshot()
    {
        Assert.True(typeof(IReferenceInventoryAccess).GetMethod(nameof(IReferenceInventoryAccess.Held))!.IsAbstract);
    }

    [Fact]
    public void FailedLoadRestoresQueuedItemEventsInOrder()
    {
        var events = new ReferenceItemEvents(new EventRegistrations());
        events.ItemEquipped(Actor, Helmet);
        events.ItemUnequipped(Actor, Helmet);
        var before = events.Queued;
        var transaction = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        transaction.RegisterRollback(_ => events.Restore(before));
        transaction.Add(OpenCommonwealth.Services.Papyrus.Save.LoadStage.Actors, "clear", () =>
        {
            events.Clear();
            events.ItemEquipped(Actor, Ammo);
            throw new InvalidOperationException("failed restore");
        });

        Assert.NotEmpty(transaction.Run().Failures);
        Assert.Equal(before, events.Queued);
    }

    [Fact]
    public void EquippingMissingItemEmitsOneAddedEventBeforeEquipped()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard, "  Probe.Wearer().EquipItem(Probe.Item(1))\n  Probe.Wearer().EquipItem(Probe.Item(1))");
        var registrations = new EventRegistrations();
        var events = new ReferenceItemEvents(registrations);
        var access = new HeldItems().With(Actor);
        new EquipmentNativeAdapters(host, gate, new EquipmentNativeState(new ActorEquipment(), access, null, events), new EquipmentNativeCombat(_ => new EquipSlot(1, false), _ => null)).Bind();
        registrations.Add(Listen(host, "ActorListener", Actor), ScriptEventNativeAdapters.InventoryFilterKind, Helmet);
        Call(host);
        Assert.Equal(2, events.Drain(host));
        Assert.Equal(new[] { "added 1 none", "equipped 1 none" }, heard);
        Assert.Equal(1, access.Count(Actor, Helmet));
    }

    [Fact]
    public void RemoveAllItemsIntoAContainerRaisesOneEventPerItemOnEachSide()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard, "  Probe.Ref(0).RemoveAllItems(Probe.Ref(1))");
        var registrations = new EventRegistrations();
        var events = new ReferenceItemEvents(registrations);
        var access = new HeldItems().With(Chest, (Ammo, 4), (Helmet, 1)).With(Crate);
        var mods = new ObjectModStack(_ => Array.Empty<OmodPropertyEntry>(), _ => false, (_, _) => false);
        Assert.True(mods.Attach(Chest, Helmet, "000C01:Base.esm"));
        new InventoryNativeAdapters(host, gate, access, events, mods: mods).Bind();
        registrations.Add(Listen(host, "ContainerListener", Chest), ScriptEventNativeAdapters.InventoryFilterKind, "none");
        registrations.Add(Listen(host, "ContainerListener", Crate), ScriptEventNativeAdapters.InventoryFilterKind, "none");

        Call(host);
        Assert.Equal(4, events.Drain(host));

        Assert.Equal(new[] { "added 1 " + Chest, "added 4 " + Chest, "removed 1 " + Crate, "removed 4 " + Crate },
            heard.OrderBy(line => line, StringComparer.Ordinal).ToArray());
        Assert.Equal(5, access.Count(Crate, null));
        Assert.Empty(mods.ModsOf(Chest, Helmet));
        Assert.Equal(new[] { "000C01:Base.esm" }, mods.ModsOf(Crate, Helmet));
    }

    [Fact]
    public void EquipEventsReachTheActorsOwnScriptsWithoutAFilter()
    {
        var gate = Gate();
        var heard = new List<string>();
        var host = Host(gate, heard, "  Probe.Wearer().EquipItem(Probe.Item(1))\n  Probe.Wearer().EquipItem(Probe.Item(1))");
        var events = new ReferenceItemEvents(new EventRegistrations());
        var access = new HeldItems().With(Actor, ("000B09:Base.esm", 1));
        var state = new ActorEquipment();
        state.Equip(Actor, "000B09:Base.esm", new EquipSlot(1, false), false);
        new EquipmentNativeAdapters(host, gate, new EquipmentNativeState(state, access, null, events), new EquipmentNativeCombat(_ => new EquipSlot(1, false), _ => null)).Bind();
        Listen(host, "ActorListener", Actor);
        Listen(host, "ContainerListener", Chest);

        Call(host);
        Assert.Equal(2, events.Drain(host));

        Assert.Equal(new[] { "unequipped 1 none", "equipped 1 none" }, heard.ToArray());
        Assert.Equal(1, access.Count(Actor, Helmet));
    }
}

public sealed class InventoryQuestUiServicesPhase2Tests
{
    private const string Player = "000014:Fallout4.esm";
    private const string Chest = "000200:Fallout4.esm";
    private const string Pistol = "000300:Fallout4.esm";
    private const string Stimpak = "000400:Fallout4.esm";

    [Fact]
    public void InventoryCountsAreCaseInsensitiveAndSaturate()
    {
        var inventory = new InventoryService();
        Assert.False(inventory.AddItem(Player, Stimpak, 0));
        Assert.False(inventory.AddItem("", Stimpak, 1));
        Assert.True(inventory.AddItem(Player, Stimpak, int.MaxValue));
        Assert.True(inventory.AddItem(Player, Stimpak.ToLowerInvariant(), 5));
        Assert.Equal(int.MaxValue, inventory.GetItemCount(Player.ToLowerInvariant(), Stimpak));
        Assert.Equal(0, inventory.GetItemCount(Chest, Stimpak));
    }

    [Fact]
    public void RemoveItemIsAtomicTransfersAndDropsEquipState()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Player, Pistol, 2);
        Assert.True(inventory.EquipItem(Player, Pistol));
        Assert.False(inventory.RemoveItem(Player, Pistol, 3));
        Assert.Equal(2, inventory.GetItemCount(Player, Pistol));
        Assert.False(inventory.RemoveItem(Player, Pistol, 0));
        Assert.True(inventory.RemoveItem(Player, Pistol, 1, targetContainerRefKey: Chest));
        Assert.True(inventory.IsItemEquipped(Player, Pistol));
        Assert.Equal(1, inventory.GetItemCount(Chest, Pistol));
        Assert.True(inventory.RemoveItem(Player, Pistol, 1));
        Assert.False(inventory.IsItemEquipped(Player, Pistol));
        Assert.Empty(inventory.GetInventoryItems(Player));
        Assert.False(inventory.EquipItem(Player, Pistol));
    }

    [Fact]
    public void TransfersRejectOverflowAndWhitespaceWithoutChangingInventoryOrEquipment()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Player, Pistol, 2);
        inventory.AddItem(Player, Stimpak, 1);
        inventory.AddItem(Chest, Pistol, int.MaxValue - 1);
        inventory.EquipItem(Player, Pistol);

        Assert.False(inventory.RemoveItem(Player, Pistol, 2, targetContainerRefKey: Chest));
        Assert.False(inventory.RemoveItem(Player, Pistol, 2, targetContainerRefKey: "  "));
        Assert.False(inventory.RemoveAllItems(Player, Chest));
        Assert.False(inventory.RemoveAllItems(Player, "  "));
        Assert.Equal(2, inventory.GetItemCount(Player, Pistol));
        Assert.Equal(1, inventory.GetItemCount(Player, Stimpak));
        Assert.Equal(int.MaxValue - 1, inventory.GetItemCount(Chest, Pistol));
        Assert.Equal(0, inventory.GetItemCount(Chest, Stimpak));
        Assert.True(inventory.IsItemEquipped(Player, Pistol));

        Assert.True(inventory.RemoveItem(Player, Pistol, 2, targetContainerRefKey: Player.ToLowerInvariant()));
        Assert.True(inventory.RemoveAllItems(Player, Player.ToLowerInvariant()));
        Assert.Equal(2, inventory.GetItemCount(Player, Pistol));
        Assert.True(inventory.IsItemEquipped(Player, Pistol));
        Assert.True(inventory.RemoveItem(Player, Pistol, 1, targetContainerRefKey: Chest));
        Assert.Equal(int.MaxValue, inventory.GetItemCount(Chest, Pistol));
    }

    [Fact]
    public void RemoveAllItemsMovesEverythingAndClearsEquips()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Player, Pistol, 1);
        inventory.AddItem(Player, Stimpak, 4);
        inventory.EquipItem(Player, Pistol);
        Assert.True(inventory.RemoveAllItems(Player, Chest));
        Assert.Equal(4, inventory.GetItemCount(Chest, Stimpak));
        Assert.Equal(1, inventory.GetItemCount(Chest, Pistol));
        Assert.False(inventory.IsItemEquipped(Chest, Pistol));
        Assert.Empty(inventory.GetInventoryItems(Player));
        Assert.True(inventory.RemoveAllItems(Player));
        Assert.False(inventory.RemoveAllItems(""));
    }

    [Fact]
    public void TransfersToSameContainerPreserveInventoryAndEquipment()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Player, Pistol, 1);
        inventory.EquipItem(Player, Pistol);
        Assert.True(inventory.RemoveItem(Player, Pistol, 1, targetContainerRefKey: Player.ToLowerInvariant()));
        Assert.True(inventory.RemoveAllItems(Player, Player.ToLowerInvariant()));
        Assert.Equal(1, inventory.GetItemCount(Player, Pistol));
        Assert.True(inventory.IsItemEquipped(Player, Pistol));
    }

    [Fact]
    public void TransfersRejectOverflowWithoutChangingEitherContainer()
    {
        var inventory = new InventoryService();
        inventory.AddItem(Player, Pistol, 1);
        inventory.AddItem(Player, Stimpak, 2);
        inventory.EquipItem(Player, Pistol);
        inventory.AddItem(Chest, Pistol, int.MaxValue);
        Assert.False(inventory.RemoveItem(Player, Pistol, 1, targetContainerRefKey: Chest));
        Assert.False(inventory.RemoveAllItems(Player, Chest));
        Assert.Equal(1, inventory.GetItemCount(Player, Pistol));
        Assert.Equal(2, inventory.GetItemCount(Player, Stimpak));
        Assert.True(inventory.IsItemEquipped(Player, Pistol));
        Assert.Equal(int.MaxValue, inventory.GetItemCount(Chest, Pistol));
        Assert.Equal(0, inventory.GetItemCount(Chest, Stimpak));
    }

    [Fact]
    public void InventoryEntriesUseCatalogForWeightKeywordsAndFlags()
    {
        var inventory = new InventoryService(new TestCatalog());
        inventory.AddItem(Player, Pistol, 2);
        inventory.AddItem(Player, Stimpak, 3);
        inventory.EquipItem(Player, Pistol);
        var pistol = Assert.Single(inventory.GetInventoryItems(Player), entry => entry.ItemKey == Pistol);
        Assert.Equal("10mm Pistol", pistol.DisplayName);
        Assert.Equal(2, pistol.Count);
        Assert.True(pistol.IsEquipped && pistol.IsQuestItem && pistol.IsFavorite);
        var stimpak = Assert.Single(inventory.GetInventoryItems(Player), entry => entry.ItemKey == Stimpak);
        Assert.Equal(Stimpak, stimpak.DisplayName);
        Assert.Equal(9.0, inventory.GetTotalWeight(Player));
        Assert.True(inventory.HasKeywordInInventory(Player, "WeaponTypeGun"));
        Assert.False(inventory.HasKeywordInInventory(Chest, "WeaponTypeGun"));
        Assert.False(new InventoryService().HasKeywordInInventory(Player, "WeaponTypeGun"));
    }

    [Fact]
    public void QuestLifecycleGatesStagesAndCompletion()
    {
        var quests = new QuestSceneService();
        const string quest = "000A00:Fallout4.esm";
        Assert.False(quests.SetQuestStage(quest, 10));
        Assert.Equal(new QuestStageStatus(quest, 0, false, false, false), quests.GetQuestStatus(quest));
        Assert.True(quests.StartQuest(quest));
        Assert.True(quests.SetQuestStage(quest, 10));
        Assert.False(quests.SetQuestStage(quest, -1));
        Assert.True(quests.SetQuestStage(quest, 20));
        Assert.Equal(20, quests.GetQuestStage(quest.ToLowerInvariant()));
        Assert.True(quests.IsQuestStageDone(quest, 10));
        Assert.False(quests.IsQuestStageDone(quest, 15));
        Assert.True(quests.StopQuest(quest));
        Assert.False(quests.StopQuest(quest));
        Assert.True(quests.StartQuest(quest));
        Assert.True(quests.CompleteQuest(quest));
        Assert.False(quests.CompleteQuest(quest));
        Assert.False(quests.StartQuest(quest));
        Assert.False(quests.IsQuestRunning(quest));
        Assert.Equal(new QuestStageStatus(quest, 20, false, true, false), quests.GetQuestStatus(quest));
    }

    [Fact]
    public void ObjectivesAliasesAndScenesFollowTheirPreconditions()
    {
        var quests = new QuestSceneService();
        const string quest = "000A00:Fallout4.esm";
        Assert.False(quests.SetObjectiveDisplayed(quest, 1, true));
        quests.StartQuest(quest);
        Assert.False(quests.SetObjectiveCompleted(quest, 1, true));
        Assert.True(quests.SetObjectiveDisplayed(quest, 1, true));
        Assert.True(quests.SetObjectiveCompleted(quest, 1, true));
        Assert.False(quests.SetObjectiveDisplayed(quest, -1, true));
        quests.StopQuest(quest);
        Assert.False(quests.SetObjectiveDisplayed(quest, 2, true));
        Assert.True(quests.SetObjectiveDisplayed(quest, 2, true, force: true));

        Assert.False(quests.ClearAlias(quest, "Companion"));
        Assert.False(quests.ForceAliasToReference(quest, "", Player));
        Assert.True(quests.ForceAliasToReference(quest, "Companion", Player));
        Assert.True(quests.ClearAlias(quest, "companion"));
        Assert.False(quests.ClearAlias(quest, "Companion"));

        Assert.False(quests.IsScenePlaying("Intro"));
        Assert.True(quests.StartScene("Intro"));
        Assert.False(quests.StartScene("intro"));
        Assert.True(quests.IsScenePlaying("INTRO"));
        Assert.True(quests.StopScene("Intro"));
        Assert.False(quests.StopScene("Intro"));
    }

    [Fact]
    public void MenusTrackOpenStateAndHighestModalMode()
    {
        var ui = new UiMenuService(new TestMenuHost());
        Assert.False(ui.IsInMenuMode());
        Assert.Equal(MenuModalMode.None, ui.GetActiveModalMode());
        Assert.True(ui.OpenMenu("PipboyMenu"));
        Assert.False(ui.OpenMenu("pipboymenu"));
        Assert.False(ui.OpenMenu(""));
        Assert.True(ui.OpenMenu("Terminal"));
        Assert.True(ui.IsMenuOpen("pipboymenu"));
        Assert.Equal(MenuModalMode.SystemModal, ui.GetActiveModalMode());
        Assert.True(ui.CloseMenu("Terminal"));
        Assert.False(ui.CloseMenu("Terminal"));
        Assert.Equal(MenuModalMode.Overlay, ui.GetActiveModalMode());
        Assert.True(ui.CloseMenu("PipboyMenu"));
        Assert.False(ui.IsInMenuMode());
        Assert.Equal(MenuModalMode.PauseWorld, OpenDefault());
    }

    [Fact]
    public void InteractiveMessagesAnswerInOrderAndHonorCancellation()
    {
        var shown = new List<string>();
        var ui = new UiMenuService(new TestMenuHost(shown));
        var answers = new List<int>();
        using var cancelled = new CancellationTokenSource();
        ui.ShowInteractiveMessage("first", answers.Add);
        ui.ShowInteractiveMessage("second", value => answers.Add(value + 100), cancelled.Token);
        ui.ShowInteractiveMessage("third", value => answers.Add(value + 200));
        ui.ShowNotification("note");
        Assert.Equal(new[] { "first", "second", "third", "note" }, shown);
        Assert.True(ui.AnswerInteractiveMessage(1));
        cancelled.Cancel();
        Assert.True(ui.AnswerInteractiveMessage(2));
        Assert.True(ui.AnswerInteractiveMessage(3));
        Assert.False(ui.AnswerInteractiveMessage(4));
        Assert.Equal(new[] { 1, 203 }, answers);
        using var already = new CancellationTokenSource();
        already.Cancel();
        ui.ShowInteractiveMessage("late", answers.Add, already.Token);
        Assert.False(ui.AnswerInteractiveMessage(5));
        Assert.Throws<ArgumentNullException>(() => ui.ShowInteractiveMessage("x", null!));
    }

    [Fact]
    public void MenuValuesRoundTripAndInvokeRefusesWithoutHost()
    {
        var ui = new UiMenuService();
        Assert.Equal(EngineValueKind.None, ui.GetMenuValue("HUDMenu", "root.hp").Kind);
        ui.SetMenuValue("HUDMenu", "root.hp", EngineValue.FromInt(75));
        Assert.Equal(75, ui.GetMenuValue("hudmenu", "root.hp").AsInt64());
        Assert.Equal(EngineValueKind.None, ui.GetMenuValue("HUDMenu", "root.ap").Kind);
        var refusal = Assert.Throws<UnimplementedNativeException>(
            () => ui.InvokeMenuMember("HUDMenu", "root.flash", Array.Empty<EngineValue>()));
        Assert.Equal(RefusalReason.MissingService, refusal.Reason);
        Assert.Equal(CompatibilitySurfaceKind.PapyrusNative, refusal.Surface);

        var wired = new UiMenuService(new TestMenuHost());
        Assert.Equal("HUDMenuroot.flash1", wired.InvokeMenuMember("HUDMenu", "root.flash", new[] { EngineValue.None }).AsString());
    }

    [Fact]
    public void ContainerExposesEverySlotAndRejectsNulls()
    {
        var inventory = new InventoryService();
        var quests = new QuestSceneService();
        var ui = new UiMenuService();
        var factions = new FactionService();
        var input = new InputLayerService();
        var presentation = new ActorPresentationService();
        var audio = new AudioVisualService();
        IVolumetricLightingService volumetric = MissingVolumetricLightingService.Instance;
        var query = Stub<IWorldQueryService>();
        var mutation = Stub<IWorldMutationService>();
        var state = Stub<IActorStateService>();
        var leveled = Stub<ILeveledSpawnService>();
        var container = Build(query, mutation, state, presentation, factions, input, inventory, quests, audio, ui, volumetric, leveled);
        Assert.Same(inventory, container.Inventory);
        Assert.Same(quests, container.QuestScenes);
        Assert.Same(ui, container.UiMenus);
        Assert.Same(volumetric, container.VolumetricLighting);
        var expected = new Dictionary<EngineServiceSlot, object>
        {
            [EngineServiceSlot.WorldQuery] = query,
            [EngineServiceSlot.WorldMutation] = mutation,
            [EngineServiceSlot.ActorState] = state,
            [EngineServiceSlot.ActorPresentation] = presentation,
            [EngineServiceSlot.Faction] = factions,
            [EngineServiceSlot.InputLayer] = input,
            [EngineServiceSlot.Inventory] = inventory,
            [EngineServiceSlot.QuestScene] = quests,
            [EngineServiceSlot.AudioVisual] = audio,
            [EngineServiceSlot.UiMenu] = ui,
            [EngineServiceSlot.LeveledSpawn] = leveled,
            [EngineServiceSlot.ScriptHostState] = MissingScriptHostState.Instance,
            [EngineServiceSlot.VolumetricLighting] = volumetric,
        };
        Assert.Equal(Enum.GetValues<EngineServiceSlot>().Length, expected.Count);
        foreach (var (slot, service) in expected)
        {
            Assert.True(container.TryGetService(slot, out var resolved));
            Assert.Same(service, resolved);
        }
        Assert.False(container.TryGetService((EngineServiceSlot)999, out var missing));
        Assert.Null(missing);
        Assert.Same(inventory, CompatibilityDispatch.RequireService<IInventoryService>(container, EngineServiceSlot.Inventory, "op"));
        Assert.Throws<ArgumentNullException>(() => Build(query, mutation, state, presentation, factions, input, null!, quests, audio, ui, volumetric, leveled));
        Assert.Throws<ArgumentNullException>(() => Build(null!, mutation, state, presentation, factions, input, inventory, quests, audio, ui, volumetric, leveled));
        Assert.Throws<ArgumentNullException>(() => Build(query, mutation, state, presentation, factions, input, inventory, quests, audio, null!, volumetric, leveled));
        Assert.Throws<ArgumentNullException>(() => Build(query, mutation, state, presentation, factions, input, inventory, quests, audio, ui, null!, leveled));
    }

    private sealed class TestCatalog : IInventoryCatalog
    {
        public InventoryItemEntry? FindItem(string key) => key == Pistol
            ? new InventoryItemEntry(key, "10mm Pistol", 0, 4.5, 50, false, true, true) : null;
        public bool HasKeyword(string item, string keyword) => item == Pistol && keyword == "WeaponTypeGun";
    }

    private sealed class TestMenuHost(List<string>? shown = null) : IUiMenuHost
    {
        public MenuModalMode GetModalMode(string name) => name == "Terminal" ? MenuModalMode.SystemModal : MenuModalMode.Overlay;
        public void ShowText(string text) => shown?.Add(text);
        public EngineValue InvokeMember(string menu, string path, IReadOnlyList<EngineValue> args) =>
            EngineValue.FromString(menu + path + args.Count);
    }

    private static MenuModalMode OpenDefault()
    {
        var ui = new UiMenuService();
        ui.OpenMenu("Any");
        return ui.GetActiveModalMode();
    }

    private static EngineServicesContainer Build(
        IWorldQueryService query,
        IWorldMutationService mutation,
        IActorStateService state,
        IActorPresentationService presentation,
        IFactionService factions,
        IInputLayerService input,
        IInventoryService inventory,
        IQuestSceneService quests,
        IAudioVisualService audio,
        IUiMenuService ui,
        IVolumetricLightingService volumetricLighting,
        ILeveledSpawnService? leveled = null) =>
        new(query, mutation, state, presentation, factions, input, inventory, quests, audio, ui)
        {
            VolumetricLighting = volumetricLighting ?? throw new ArgumentNullException(nameof(volumetricLighting)),
            LeveledSpawns = leveled,
        };

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, NullProxy>();

    public class NullProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }
}

public sealed class PerkEntryPointsTests
{
    private const string Player = "000014";
    private const string Target = "000ABC";
    private const byte ModIngestible = 0x2A;
    private const byte Other = 0x01;
    private static readonly FormKey Chemist = new("Fallout4.esm", 0x500);
    private static readonly FormKey Medic = new("Fallout4.esm", 0x501);
    private static readonly FormKey Intelligence = new("Fallout4.esm", 0x2C3);

    private static readonly RecipeCondition Condition = new(default, null, null, null, null);

    private static PerkEntryPointEffect Effect(PerkEntryFunction function, float? value, byte rank = 0, byte priority = 0, byte entry = ModIngestible,
        PerkActorValue? actorValue = null, params PerkEntryPointTab[] tabs) =>
        new(rank, priority, entry, (byte)function, null, value, tabs, ActorValue: actorValue);

    private static PerkEntryPoints Build(Dictionary<FormKey, IReadOnlyList<PerkEntryPointEffect>> records, IReadOnlyList<PerkRank> held,
        PerkConditionEvaluator? conditions = null, Func<string, string, double?>? actorValue = null) =>
        new(owner => owner == Player ? held : [],
            perk => records.FirstOrDefault(pair => pair.Key.ToString() == perk) is { Value: { } effects } found ? new PerkEntryPointsRecord(found.Key, effects) : null,
            conditions ?? ((_, _) => true), actorValue);

    [Fact]
    public void EffectsOfTheHeldRankApplyInPriorityOrder()
    {
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.AddValue, 5, priority: 2), Effect(PerkEntryFunction.MultiplyValue, 2, priority: 1),
                Effect(PerkEntryFunction.MultiplyValue, 100, rank: 1), Effect(PerkEntryFunction.MultiplyValue, 100, entry: Other)],
        }, [new PerkRank(Chemist.ToString(), 1)]);

        var result = perks.Apply(ModIngestible, Player, 10);

        Assert.Equal(new PerkEntryResult(25, 2, 0, 0), result);
    }

    [Fact]
    public void AFailingConditionTabBlocksTheEffectAndAnUndecidedOneIsCounted()
    {
        const byte ModIncomingDamage = 0x24;
        var owner = new PerkEntryPointTab(PerkEntryPoints.RunOnOwner, [Condition]);
        var target = new PerkEntryPointTab(PerkEntryPoints.RunOnTarget, [Condition]);
        var asked = new List<string>();
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.AddValue, 1, entry: ModIncomingDamage, tabs: owner), Effect(PerkEntryFunction.AddValue, 10, entry: ModIncomingDamage, tabs: target)],
        }, [new PerkRank(Chemist.ToString(), 1)], (subject, _) =>
        {
            asked.Add(subject);
            return subject == Player ? false : null;
        });

        var result = perks.Apply(ModIncomingDamage, Player, 0, Target);

        Assert.Equal(new PerkEntryResult(0, 0, 1, 0), result);
        Assert.Equal([Player, Target], asked);
    }

    [Fact]
    public void ATargetTabWithNoTargetIsUndecidedAndAnEmptyTabPasses()
    {
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.AddValue, 1, tabs: new PerkEntryPointTab(PerkEntryPoints.RunOnTarget, [Condition])),
                Effect(PerkEntryFunction.AddValue, 2, tabs: new PerkEntryPointTab(PerkEntryPoints.RunOnTarget, []))],
        }, [new PerkRank(Chemist.ToString(), 1)]);

        Assert.Equal(new PerkEntryResult(2, 1, 1, 0), perks.Apply(ModIngestible, Player, 0));
    }

    [Fact]
    public void ActorValueFunctionsReadTheOwnersCurrentValue()
    {
        var mult = new PerkActorValue(Intelligence, 0.5f);
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.MultiplyOnePlusActorValueMult, null, priority: 0, actorValue: mult),
                Effect(PerkEntryFunction.AddActorValueMult, null, priority: 1, actorValue: mult)],
            [Medic] = [Effect(PerkEntryFunction.MultiplyActorValueMult, null, priority: 2, actorValue: mult)],
        }, [new PerkRank(Chemist.ToString(), 1), new PerkRank(Medic.ToString(), 1)], actorValue: (_, _) => 4);

        Assert.Equal(new PerkEntryResult(64, 3, 0, 0), perks.Apply(ModIngestible, Player, 10));
    }

    [Fact]
    public void UnsupportedAndUnreadableFunctionsLeaveTheValueAndAreCounted()
    {
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.AddRangeToValue, 3), Effect(PerkEntryFunction.SetToActorValueMult, null, actorValue: new PerkActorValue(Intelligence, 2)),
                Effect(PerkEntryFunction.AddValue, null), Effect(PerkEntryFunction.NegativeAbsoluteValue, null, priority: 9)],
        }, [new PerkRank(Chemist.ToString(), 1)]);

        Assert.Equal(new PerkEntryResult(-7, 1, 0, 3), perks.Apply(ModIngestible, Player, 7));
    }

    [Fact]
    public void SetAndAbsoluteValueReplaceTheValue()
    {
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.SetValue, -12, priority: 0), Effect(PerkEntryFunction.AbsoluteValue, null, priority: 1)],
        }, [new PerkRank(Chemist.ToString(), 1)]);

        Assert.Equal(12, perks.Apply(ModIngestible, Player, 3).Value);
    }

    [Fact]
    public void UnheldZeroRankAndUnreadablePerksAreIgnored()
    {
        var perks = Build(new()
        {
            [Chemist] = [Effect(PerkEntryFunction.AddValue, 1)],
        }, [new PerkRank(Chemist.ToString(), 0), new PerkRank("FFFFFF:Fallout4.esm", 1)]);

        Assert.Equal(new PerkEntryResult(5, 0, 0, 0), perks.Apply(ModIngestible, Player, 5));
        Assert.Equal(new PerkEntryResult(5, 0, 0, 0), perks.Apply(ModIngestible, Target, 5));
    }

}

public sealed class ReferenceLifecycleTests : HostFixture
{
    private const string Base = "000800:Quests.esp";

    private static readonly (string Key, string Status)[] Rows =
    {
        (ReferenceLifecycle.LifecycleKey, "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnLoad", "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnCellAttach", "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnCellDetach", "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnUnload", "PROVEN"),
    };

    private static PapyrusOwnerId Owner(string reference) => PapyrusOwnerId.ForPlacedReference(Base, reference);

    private (ReferenceLifecycle Lifecycle, PapyrusEventBridge Bridge, List<string> Seen) Setup(
        HostKind kind, EvidenceGate gate, string reference = "000A00")
    {
        var host = Track(TestHosts.Create(kind, gate, TestHosts.Events("RefScript",
            "OnInit", "OnLoad", "OnUnload", "OnCellAttach", "OnCellDetach")));
        var seen = new List<string>();
        var overrides = new ScriptOverrideRegistry(gate);
        host.Overrides = overrides;
        foreach (var name in new[] { "OnLoad", "OnUnload", "OnCellAttach", "OnCellDetach" })
        {
            overrides.Register("RefScript", name, ScriptOverrideRegistry.AnyParameterCount, context =>
            {
                seen.Add(context.Function);
                return OverrideResult.Handled(PapyrusValue.None);
            });
        }

        var bridge = new PapyrusEventBridge(host, gate);
        var instance = host.Attach("RefScript");
        host.Initialize(instance);
        bridge.Register(Owner(reference), instance);
        return (new ReferenceLifecycle(bridge, gate), bridge, seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void LoadingDeliversOnLoadThroughTheBridge(HostKind kind)
    {
        var (lifecycle, bridge, seen) = Setup(kind, TestHosts.Gate(Rows));

        var outcome = lifecycle.Transition(Owner("000A00"), LifecycleTransition.Loaded);

        Assert.True(outcome.Delivered);
        Assert.Equal(new[] { "OnLoad" }, seen);
        Assert.Equal(1, bridge.Delivered);
        Assert.Equal(1, lifecycle.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CellAttachAndDetachDeliverTheirEvents(HostKind kind)
    {
        var (lifecycle, bridge, seen) = Setup(kind, TestHosts.Gate(Rows));

        Assert.True(lifecycle.Transition(Owner("000A00"), LifecycleTransition.CellAttached).Delivered);
        Assert.True(lifecycle.Transition(Owner("000A00"), LifecycleTransition.CellDetached).Delivered);

        Assert.Equal(new[] { "OnCellAttach", "OnCellDetach" }, seen);
        Assert.Equal(2, bridge.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AProvenUnloadDeliversAndRemovesTheUncertainty(HostKind kind)
    {
        var (lifecycle, bridge, seen) = Setup(kind,
            TestHosts.Gate(Rows.Append((ReferenceLifecycle.UnloadedKey, "PROVEN")).ToArray()));

        var outcome = lifecycle.Transition(Owner("000A00"), LifecycleTransition.Unloaded);

        Assert.True(outcome.Delivered);
        Assert.False(outcome.Parked);
        Assert.Equal(new[] { "OnUnload" }, seen);
        Assert.Equal(0, lifecycle.UnloadedUncertainty);
        Assert.Equal(0, lifecycle.Parked);
        Assert.Equal(1, bridge.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnloadedOwnerStillReceivesLifecycleEventsAndNothingIsParked(HostKind kind)
    {
        var (lifecycle, bridge, seen) = Setup(kind,
            TestHosts.Gate(Rows.Append((ReferenceLifecycle.UnloadedKey, "UNPROVEN")).ToArray()));

        Assert.True(lifecycle.Transition(Owner("000A00"), LifecycleTransition.Unloaded).Delivered);
        Assert.True(lifecycle.Transition(Owner("000A00"), LifecycleTransition.Loaded).Delivered);

        Assert.Equal(new[] { "OnUnload", "OnLoad" }, seen);
        Assert.Equal(0, lifecycle.UnloadedUncertainty);
        Assert.Equal(0, lifecycle.Parked);
        Assert.Equal(2, lifecycle.Delivered);
        Assert.Equal(2, bridge.Delivered);
    }
}

public sealed class ActiveMagicEffectTests
{
    [Fact]
    public void PersistedEffectsRetainRemainingTimeAndRejectMalformedData()
    {
        var source = new ActiveMagicEffects();
        source.Apply("actor", "spell", "effect", "health", 4, 10);
        source.Advance(3);
        var restored = new ActiveMagicEffects();
        restored.Restore(ActiveMagicEffectsSave.Read(ActiveMagicEffectsSave.Sections(source)));
        Assert.Equal(4, restored.Bonus("actor", "health"));
        restored.Advance(7);
        Assert.Equal(0, restored.Bonus("actor", "health"));
        var invalid = new Dictionary<string, byte[]> { [ActiveMagicEffectsSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"effects\":[{\"target\":\"actor\",\"source\":\"spell\",\"effect\":\"effect\",\"value\":\"health\",\"magnitude\":4,\"remaining\":-1}]}") };
        Assert.Throws<FormatException>(() => ActiveMagicEffectsSave.Read(invalid));
        foreach (var field in new[] { "\"index\":0.5", "\"inactive\":\"true\"" })
        {
            var mistyped = new Dictionary<string, byte[]> { [ActiveMagicEffectsSave.SectionName] = System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"effects\":[{\"target\":\"actor\",\"source\":\"spell\",\"effect\":\"effect\",\"value\":\"health\",\"magnitude\":4,\"remaining\":5," + field + "}]}") };
            Assert.Throws<FormatException>(() => ActiveMagicEffectsSave.Read(mistyped));
        }
    }

    [Fact]
    public void StackedEffectsExpireIndependentlyAndDispelBySource()
    {
        var effects = new ActiveMagicEffects();
        Assert.True(effects.Apply("Actor", "Spell", "Effect1", "Strength", 5, 10));
        Assert.True(effects.Apply("actor", "Potion", "Effect2", "strength", -2, 3));
        Assert.True(effects.Apply("Other", "Spell", "Effect1", "Strength", 8, 20));
        Assert.Equal(3, effects.Bonus("ACTOR", "STRENGTH"));
        effects.Advance(3);
        Assert.Equal(5, effects.Bonus("Actor", "Strength"));
        Assert.Equal(1, effects.Dispel("actor", "spell"));
        Assert.Equal(0, effects.Bonus("Actor", "Strength"));
        Assert.Equal(8, effects.Bonus("Other", "Strength"));
    }

    [Fact]
    public void SaveAndRestorePreservesRemainingTimeWithoutReapplyingTwice()
    {
        var original = new ActiveMagicEffects();
        original.Apply("a", "s", "e", "v", 4, 10);
        original.Advance(4);
        var restored = new ActiveMagicEffects();
        restored.Restore(original.Capture());
        restored.Restore(original.Capture());
        Assert.Equal(4, restored.Bonus("a", "v"));
        restored.Advance(5);
        Assert.Equal(4, restored.Bonus("a", "v"));
        restored.Advance(1);
        Assert.Equal(0, restored.Bonus("a", "v"));
    }

    [Fact]
    public void InvalidEntriesAreRejectedAndMalformedRestoreDoesNotAlterState()
    {
        var effects = new ActiveMagicEffects();
        Assert.True(effects.Apply("a", "s", "e", "v", 2, 5));
        Assert.False(effects.Apply("a", "s", "e", "v", double.NaN, 5));
        Assert.False(effects.Apply("a", "s", "e", "v", 1, 0));
        Assert.Throws<ArgumentException>(() => effects.Restore(new[] { new ActiveMagicEffect("a", "s", "e", "v", 3, -1) }));
        effects.Advance(double.PositiveInfinity);
        Assert.Equal(2, effects.Bonus("a", "v"));
    }
    [Fact]
    public void ResolvedApplicationsAreAtomicAndDispelAllPreservesPotions()
    {
        var active = new ActiveMagicEffects();
        var app = new MagicEffectApplication(active, (source, caster, target) => source == "bad"
            ? new[] { new ResolvedMagicModifier("e", "v", 2, 5), new ResolvedMagicModifier("e2", "v", 1, 0) }
            : new[] { new ResolvedMagicModifier("e", "v", 2, 5) });
        Assert.False(app.Apply("bad", "caster", "actor"));
        Assert.Empty(active.Capture());
        Assert.True(app.Apply("spell", "caster", "actor"));
        Assert.True(app.Apply("potion", "caster", "actor"));
        Assert.Equal(1, active.DispelAll("actor", key => key == "spell"));
        Assert.Equal(2, active.Bonus("actor", "v"));
    }
}

public class ActorHitEventsTests : HostFixture
{
    private const string Base = "000800:Npcs.esp";

    private static readonly PapyrusOwnerId Victim = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
    private static readonly PapyrusOwnerId Bystander = PapyrusOwnerId.ForPlacedReference(Base, "000A01");
    private static readonly PapyrusOwnerId Aggressor = PapyrusOwnerId.ForPlacedReference(Base, "000B00");
    private static readonly PapyrusOwnerId Weapon = PapyrusOwnerId.ForForm("000C00:Weapons.esp");
    private static readonly PapyrusOwnerId Ammo = PapyrusOwnerId.ForForm("000D00:Fallout4.esm");

    private const string HitScript =
        "Scriptname HitScript extends ObjectReference\n" +
        "Function Report(String tag, ObjectReference aggressor, Form source, Projectile projectile, Bool power, Bool sneak, Bool bash, Bool blocked) global native\n" +
        "Event OnHit(ObjectReference akAggressor, Form akSource, Projectile akProjectile, Bool abPowerAttack, Bool abSneakAttack, Bool abBashAttack, Bool abHitBlocked)\n" +
        "  Report(\"hit\", akAggressor, akSource, akProjectile, abPowerAttack, abSneakAttack, abBashAttack, abHitBlocked)\n" +
        "EndEvent\n";

    private static EvidenceGate Gate() => TestHosts.Gate(
        (ActorEventFamilies.DirectKey, "ENGINE_POLICY"),
        (PapyrusEventBridge.KeyPrefix + ActorHitEvents.OnHit, "APPROXIMATED"));

    private (ActorHitEvents Hits, List<string> Seen) Setup(ActorLimbs? limbs = null)
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Projectile"),
            TestHosts.Stub("ObjectReference"),
            new ScriptSpec("HitScript", HitScript)));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("HitScript", "Report"), arguments =>
        {
            seen.Add($"{arguments[0].Text}:{Name(arguments[1])}|{Name(arguments[2])}|{Name(arguments[3])}|" +
                $"{arguments[4].Flag}|{arguments[5].Flag}|{arguments[6].Flag}|{arguments[7].Flag}");
            return PapyrusValue.None;
        });
        var bridge = new PapyrusEventBridge(host, gate);
        var instance = host.Attach("HitScript");
        host.Initialize(instance);
        bridge.Register(Victim, instance);
        return (new ActorHitEvents(new ActorEventFamilies(bridge, new ScriptRegistrationRegistry(), gate), limbs), seen);
    }

    private static string Name(PapyrusValue value) =>
        value.Reference is EngineObjectReference reference ? reference.Identity : "None";

    [Fact]
    public void TheSevenArgumentsReachTheVictimsOnHit()
    {
        var (hits, seen) = Setup();

        var report = hits.Hit(Victim, new ActorHit(Aggressor, Weapon, Ammo, new ActorHitFlags(true, false, true, false)));

        Assert.Equal(1, report.Delivered);
        Assert.Equal($"hit:{Aggressor.Key}|{Weapon.Key}|{Ammo.Key}|True|False|True|False", Assert.Single(seen));
    }

    [Fact]
    public void AMissingAggressorSourceAndProjectileArriveAsNone()
    {
        var (hits, seen) = Setup();

        hits.Hit(Victim, new ActorHit(null, null, null));

        Assert.Equal("hit:None|None|None|False|False|False|False", Assert.Single(seen));
    }

    [Fact]
    public void TheBodyPartIsTrackedEvenWhenTheOwnerReceivesNothing()
    {
        var limbs = new ActorLimbs();
        var (hits, seen) = Setup(limbs);

        var report = hits.Hit(Bystander, new ActorHit(Aggressor, Weapon, null, default, ActorBodyPart.Torso, 0.25));

        Assert.Equal(0, report.Delivered);
        Assert.Equal(1, report.Refused);
        Assert.Empty(seen);
        Assert.Equal(0.75f, limbs.Condition(Bystander, ActorBodyPart.Torso).Fraction, 3);
        Assert.Equal(1, hits.Hits);
    }

    [Fact]
    public void AHitThatCripplesThePartIsCounted()
    {
        var (hits, _) = Setup();

        hits.Hit(Victim, new ActorHit(Aggressor, Weapon, null, default, ActorBodyPart.Head, 1.5));

        Assert.Equal(1, hits.Crippled);
        var condition = hits.Limbs.Condition(Victim, ActorBodyPart.Head);
        Assert.True(condition.Crippled);
        Assert.Equal(0f, condition.Fraction, 3);
    }
}

public class ActorHitContractTests
{
    [Fact]
    public void OnHitIsConstructedAndItsRecordedKeyStaysUnproven()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(
            System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));

        var support = PapyrusEventContract.Classify(ActorHitEvents.OnHit, registry);

        Assert.Equal(EventSupportState.Blocked, support.State);
        Assert.False(support.Deliverable);
        Assert.Equal("event.reference.hit", support.FamilyKey);
        Assert.Contains("event.OnHit", support.Reason, StringComparison.Ordinal);
    }
}

public sealed class ActorLifeServiceAdoptionTests : HostFixture
{
    private static readonly Dictionary<string, LiveActorLife> Known = new()
    {
        ["000A00"] = new(false, false),
        ["000A01"] = new(true, false),
        ["000A02"] = new(false, true),
        ["FF0001"] = new(true, false),
    };

    private static readonly List<string> ServiceReads = new();

    private sealed class LegacyLife : IActorLifeSource
    {
        public bool TryIsDead(PapyrusOwnerId owner, out bool dead)
        {
            dead = false;
            if (!Known.TryGetValue(owner.Discriminator, out var life)) return false;
            dead = life.Dead;
            return true;
        }
    }

    private sealed class LegacyState : IActorStateAccess
    {
        public bool TrySet(string refKey, ActorStateFlag flag, bool value) => false;

        public bool TryGet(string refKey, ActorStateQuery query, out bool value)
        {
            value = false;
            if (query != ActorStateQuery.BleedingOut || !Known.TryGetValue(refKey, out var life)) return false;
            value = life.BleedingOut;
            return true;
        }
    }

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    private (RadicleScriptHost Host, ScriptInstance Caller) Rig(bool generated, PapyrusValue receiver)
    {
        var gate = TestHosts.Gate((CombatNativeAdapters.SystemKey, "ENGINE_POLICY"), (ActorStateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null, "Function IgnoreFriendlyHits(bool abIgnore = true) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Bool Function IsDead() native\nBool Function IsBleedingOut() native\n" +
                "Function AllowBleedoutDialogue(bool abCanTalk) native\nFunction SetNotShowOnStealthMeter(bool abNotShow) native\n" +
                "Function SetNoBleedoutRecovery(bool abAllowed) native\nbool Function GetNoBleedoutRecovery() native\n" +
                "bool Function IsBeingRidden() native\nbool Function IsOnMount() native"),
            TestHosts.Stub("ReceiverSource", null, "Actor Function Target() global native"),
            new ScriptSpec("LifeCaller",
                "Scriptname LifeCaller\nBool Function Dead()\n  Actor target = ReceiverSource.Target()\n  Return target.IsDead()\nEndFunction\n" +
                "Bool Function Down()\n  Actor target = ReceiverSource.Target()\n  Return target.IsBleedingOut()\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        var combat = new CombatNativeAdapters(host, gate, new LegacyLife()).Bind();
        var state = new ActorStateNativeAdapters(host, gate, new LegacyState()).Bind();
        if (generated)
        {
            var world = new WorldQueryService();
            var services = new EngineServicesContainer(world, new WorldMutationService(world),
                new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(),
                    (string actor, string value, out string source) => { source = ""; return null; },
                    new LiveActorHosts(actor =>
                    {
                        ServiceReads.Add(actor);
                        return Known.TryGetValue(actor, out var life) ? life : null;
                    })),
                new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
                new QuestSceneService(), new AudioVisualService(), new UiMenuService());
            host.EnableGeneratedDispatch(services, combat.Natives.Concat(state.Natives)
                .Where(outcome => ActorLifeServiceNativeAdapters.Adopted.Contains(outcome.Family.Native))
                .Select(outcome => outcome.Family.Native));
        }
        var caller = host.Attach("LifeCaller");
        Assert.True(host.Initialize(caller).Completed);
        return (host, caller);
    }

    private static readonly PapyrusOwnerId Alive = PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000A00");
    private static readonly PapyrusOwnerId Dead = PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000A01");
    private static readonly PapyrusOwnerId Down = PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000A02");
    private static readonly PapyrusOwnerId Unknown = PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000B00");
    private static readonly PapyrusOwnerId Spawned = PapyrusOwnerId.ForDynamicReference("000800:Npcs.esp", "FF0001");

    public static IEnumerable<object[]> Receivers()
    {
        yield return new object[] { "alive" };
        yield return new object[] { "dead" };
        yield return new object[] { "down" };
        yield return new object[] { "unknown" };
        yield return new object[] { "dynamic" };
        yield return new object[] { "ownerless" };
        yield return new object[] { "ownerless-known" };
        yield return new object[] { "form-owner" };
    }

    private static PapyrusValue Receiver(string name) => name switch
    {
        "alive" => Ref(Alive),
        "dead" => Ref(Dead),
        "down" => Ref(Down),
        "unknown" => Ref(Unknown),
        "dynamic" => Ref(Spawned),
        "ownerless" => PapyrusValue.FromObject(new EngineObjectReference("loose")),
        "ownerless-known" => PapyrusValue.FromObject(new EngineObjectReference("000A01")),
        _ => Ref(PapyrusOwnerId.ForForm("000800:Npcs.esp")),
    };

    private static (bool Completed, bool? Value) Answer(RadicleScriptHost host, ScriptInstance caller, string function)
    {
        var result = host.RunEvent(caller, function);
        return (result.Completed, result.Completed ? result.Value.Flag : null);
    }

    [Theory]
    [MemberData(nameof(Receivers))]
    public void IsDeadAnswersOrRefusesLikeLegacy(string receiver)
    {
        var legacy = Rig(false, Receiver(receiver));
        var service = Rig(true, Receiver(receiver));
        Assert.Equal(Answer(legacy.Host, legacy.Caller, "Dead"), Answer(service.Host, service.Caller, "Dead"));
    }

    [Theory]
    [MemberData(nameof(Receivers))]
    public void IsBleedingOutAnswersLikeLegacyAndNeverRefuses(string receiver)
    {
        var legacy = Rig(false, Receiver(receiver));
        var service = Rig(true, Receiver(receiver));
        var expected = Answer(legacy.Host, legacy.Caller, "Down");
        Assert.True(expected.Completed);
        Assert.Equal(expected, Answer(service.Host, service.Caller, "Down"));
    }

    [Fact]
    public void AdoptedNativesReachTheServiceAndLegacyOnesDoNot()
    {
        ServiceReads.Clear();
        var legacy = Rig(false, Ref(Alive));
        Assert.True(legacy.Host.RunEvent(legacy.Caller, "Dead").Completed);
        Assert.True(legacy.Host.RunEvent(legacy.Caller, "Down").Completed);
        Assert.Empty(ServiceReads);
        var service = Rig(true, Ref(Alive));
        Assert.True(service.Host.RunEvent(service.Caller, "Dead").Completed);
        Assert.True(service.Host.RunEvent(service.Caller, "Down").Completed);
        Assert.Equal(new[] { "000A00", "000A00" }, ServiceReads);
    }

    [Fact]
    public void TheServiceAnswersTheLiveFlagsForKnownActors()
    {
        var alive = Rig(true, Ref(Alive));
        Assert.Equal((true, (bool?)false), Answer(alive.Host, alive.Caller, "Dead"));
        var dead = Rig(true, Ref(Dead));
        Assert.Equal((true, (bool?)true), Answer(dead.Host, dead.Caller, "Dead"));
        var down = Rig(true, Ref(Down));
        Assert.Equal((true, (bool?)true), Answer(down.Host, down.Caller, "Down"));
        Assert.Equal((true, (bool?)false), Answer(down.Host, down.Caller, "Dead"));
        var spawned = Rig(true, Ref(Spawned));
        Assert.Equal((true, (bool?)true), Answer(spawned.Host, spawned.Caller, "Dead"));
    }

    [Fact]
    public void OnlyPlacedAndDynamicReceiversReachTheServiceAndTheRestAreRefused()
    {
        ServiceReads.Clear();
        foreach (var receiver in new[] { "ownerless-known", "form-owner" })
        {
            var rig = Rig(true, Receiver(receiver));
            Assert.False(rig.Host.RunEvent(rig.Caller, "Dead").Completed);
            Assert.True(rig.Host.RunEvent(rig.Caller, "Down").Completed);
        }
        Assert.Empty(ServiceReads);
        var alias = Rig(true, Ref(PapyrusOwnerId.ForQuestAlias("000800:Npcs.esp", 1)));
        Assert.False(alias.Host.RunEvent(alias.Caller, "Dead").Completed);
        Assert.Empty(ServiceReads);
    }

    [Fact]
    public void AnUnknownActorIsRefusedByNameNotReadAsAlive()
    {
        var rig = Rig(true, Ref(Unknown));
        Assert.False(rig.Host.RunEvent(rig.Caller, "Dead").Completed);
        Assert.Contains("000B00", rig.Host.LastNativeFailure);
    }
}

public sealed class ActorPresentationAdoptionTests : HostFixture
{
    private sealed class CountingSink : IActorPresentationService
    {
        public int Calls;
        public List<string> Clips { get; } = new();

        public bool PlayIdleAnimation(string actorRefKey, string idleKey) { Calls++; return true; }
        public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) { Calls++; Clips.Add($"{refKey} {animName} {backwards}"); return true; }
        public bool SendAnimationEvent(string refKey, string eventName) { Calls++; return true; }
        public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) { Calls++; return false; }
        public bool ClearLookAtTarget(string actorRefKey) { Calls++; return false; }
        public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) { Calls++; return false; }
        public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) { Calls++; return false; }
        public bool ClearExpressionOverride(string actorRefKey) { Calls++; return false; }
        public bool AttachHeadPart(string actorRefKey, string headPartKey) { Calls++; return false; }
        public bool UpdateBodyPreset(string actorRefKey, string presetJson) { Calls++; return false; }
    }

    [Fact]
    public void AdoptedActorPresentationNativesTolerateNoneAndEmptyArgumentsThroughTheService()
    {
        var actor = TestHosts.Stub("Actor", "ObjectReference",
            "Bool Function PlayIdle(Form akIdle) native",
            "Function SetLookAt(ObjectReference akTarget, Bool abPathingLookAt = false) native",
            "Function ClearLookAt() native");
        var reference = TestHosts.Stub("ObjectReference", null, "Bool Function PlayAnimation(String asEventName) native");
        var user = new ScriptSpec("ActorPresentationUser", "Scriptname ActorPresentationUser\n" +
            "Actor Property Who Auto\nBool Property Idle Auto\nBool Property Anim Auto\n" +
            "Event OnInit()\n  Idle = Who.PlayIdle(None)\n  Anim = Who.PlayAnimation(\"\")\n  Who.SetLookAt(None)\n  Who.ClearLookAt()\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), TestHosts.Stub("Form"), reference, actor, user));
        var legacy = new int[4];
        host.TryRegisterNative(new NativeId("Actor", "PlayIdle"), (_, _) => { legacy[0]++; return PapyrusValue.FromBool(false); }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("ObjectReference", "PlayAnimation"), (_, _) => { legacy[1]++; return PapyrusValue.FromBool(false); }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("Actor", "SetLookAt"), (_, _) => { legacy[2]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("Actor", "ClearLookAt"), (_, _) => { legacy[3]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        var sink = new CountingSink();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(sink), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        CoreServiceAdoption.Enable(host, services);

        var instance = host.Attach("ActorPresentationUser", new Dictionary<string, PapyrusValue>
        {
            ["Who"] = PapyrusValue.FromObject(new EngineObjectReference("000014:Fallout4.esm")),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal([0, 0, 0, 0], legacy);
        Assert.Equal(2, sink.Calls);
        Assert.True(host.TryReadScalarProperty(instance, "Idle", out var idle));
        Assert.Equal(false, idle);
        Assert.True(host.TryReadScalarProperty(instance, "Anim", out var anim));
        Assert.Equal(false, anim);
    }

    [Fact]
    public void AdoptedActorPresentationNativesAreInTheCoreSetAndUnwiredOnesStayOut()
    {
        foreach (var native in new[]
        {
            new NativeId("Actor", "PlayIdle"), new NativeId("ObjectReference", "PlayAnimation"),
            new NativeId("Actor", "SetLookAt"), new NativeId("Actor", "ClearLookAt"),
        })
            Assert.Contains(native, CoreServiceNativeAdapters.Adopted);
        foreach (var native in new[]
        {
            new NativeId("Actor", "SetHeadTracking"),
            new NativeId("Actor", "ClearExpressionOverride"), new NativeId("Actor", "ChangeHeadPart"),
        })
            Assert.DoesNotContain(native, CoreServiceNativeAdapters.Adopted);
    }

    [Fact]
    public void TheGeneratedPlayAnimationAdapterPlaysAGamebryoClipNotABehaviourEvent()
    {
        var sink = new CountingSink();
        var service = new ActorPresentationService(sink);
        Assert.True(CoreServiceNativeAdapters.PlayAnimation(service, new EngineRefHandle("000014:Fallout4.esm"), "wave"));
        Assert.Equal(["000014:Fallout4.esm wave False"], sink.Clips);
        Assert.Equal(1, sink.Calls);
        var state = service.GetState("000014:Fallout4.esm");
        Assert.Equal(("wave", false), state.GamebryoAnimation);
        Assert.Null(state.LastAnimationEvent);
    }
}

public sealed class ActorValueOverlayStackTests
{
    private const string Ref = "000A00";
    private const string Health = "0002D4:Fallout4.esm";

    [Fact]
    public void TheCurrentValueIsBasePlusEveryModifierAndDamageNeverRisesAboveZero()
    {
        var overlay = new ActorValueOverlay();
        overlay.Set(Ref, Health, 100);
        overlay.Modify(Ref, Health, ActorValueModifier.Permanent, 10);
        overlay.Modify(Ref, Health, ActorValueModifier.Temporary, 5);
        overlay.Damage(Ref, Health, 40);

        var state = overlay.State(Ref, Health)!.Value;
        Assert.Equal(100, state.Base);
        Assert.Equal(115, state.Maximum);
        Assert.Equal(75, state.Current);
        Assert.Equal(75, overlay.Get(Ref, Health));

        overlay.Restore(Ref, Health, 1000);
        Assert.Equal(0, overlay.State(Ref, Health)!.Value.Damage);
        Assert.Equal(115, overlay.Get(Ref, Health));
    }

    [Fact]
    public void SetUpdatesBaseAndPreservesActiveModifiers()
    {
        var overlay = new ActorValueOverlay();
        overlay.Set(Ref, Health, 100);
        overlay.Modify(Ref, Health, ActorValueModifier.Permanent, 10);
        overlay.Modify(Ref, Health, ActorValueModifier.Temporary, 5);
        overlay.Damage(Ref, Health, 30);
        overlay.Set(Ref, Health, 200);

        Assert.Equal(200, overlay.BaseOf(Ref, Health));
        Assert.Equal(185, overlay.Get(Ref, Health));
        Assert.Equal(new ActorValueState(200, 10, 5, -30), overlay.State(Ref, Health));
    }

    [Fact]
    public void NonPositiveDamageAndRestoreAreIgnoredAndSeedNeverOverwrites()
    {
        var overlay = new ActorValueOverlay();
        Assert.True(overlay.Seed(Ref, Health, 50));
        Assert.False(overlay.Seed(Ref, Health, 99));
        overlay.Damage(Ref, Health, -10);
        overlay.Restore(Ref, Health, 0);
        Assert.Equal(50, overlay.Get(Ref, Health));
    }

    [Fact]
    public void AModifierOnAValueWithNoBaseThrowsAndKeysIgnoreCase()
    {
        var overlay = new ActorValueOverlay();
        Assert.Throws<InvalidOperationException>(() => overlay.Modify(Ref, Health, ActorValueModifier.Temporary, 1));
        overlay.Set("000a00", "0002d4:fallout4.esm", 7);
        Assert.Equal(7, overlay.Get(Ref, Health));
    }

    [Fact]
    public void EveryWriteRaisesChanged()
    {
        var overlay = new ActorValueOverlay();
        var changes = new List<(string, string)>();
        overlay.Changed += (reference, value) => changes.Add((reference, value));
        overlay.Set(Ref, Health, 1);
        overlay.Damage(Ref, Health, 1);
        Assert.Equal(2, changes.Count);
    }
}

public sealed class ActorValueModifierNativeTests : HostFixture
{
    private const string Reference = "02A8A7:Test.esm";
    private const string Av = "0001A:Test.esm";

    private static readonly ScriptSpec RefSpec = TestHosts.Stub("ObjectReference", null,
        "Function SetValue(ActorValue akValue, Float afValue) native",
        "Float Function GetValue(ActorValue akValue) native",
        "Float Function GetBaseValue(ActorValue akValue) native",
        "Float Function GetValuePercentage(ActorValue akValue) native",
        "Function ModValue(ActorValue akValue, Float afValue) native",
        "Function DamageValue(ActorValue akValue, Float afValue) native",
        "Function RestoreValue(ActorValue akValue, Float afValue) native");

    private static readonly ScriptSpec AvSpec = TestHosts.Stub("ActorValue");

    private static readonly ScriptSpec UserSpec = new("AvStackUser",
        "Scriptname AvStackUser extends ObjectReference\n" +
        "ActorValue Property Av Auto\n" +
        "Float Property Out Auto\n" +
        "Float Property BaseOut Auto\n" +
        "Float Property PercentOut Auto\n" +
        "Function Stack()\n" +
        "  SetValue(Av, 100.0)\n" +
        "  ModValue(Av, 20.0)\n" +
        "  DamageValue(Av, 60.0)\n" +
        "  Out = GetValue(Av)\n" +
        "  BaseOut = GetBaseValue(Av)\n" +
        "  PercentOut = GetValuePercentage(Av)\n" +
        "EndFunction\n" +
        "Function Heal()\n" +
        "  RestoreValue(Av, 500)\n" +
        "  Out = GetValue(Av)\n" +
        "EndFunction\n" +
        "Function DamageUnset()\n" +
        "  DamageValue(Av, 5.0)\n" +
        "  Out = GetValue(Av)\n" +
        "  BaseOut = GetBaseValue(Av)\n" +
        "EndFunction\n");

    private (RadicleScriptHost Host, ActorValueOverlay Overlay, ScriptInstance User, AdapterReport Report) Setup(ActorValueBaseReader? baseOf = null)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), RefSpec, AvSpec, UserSpec));
        var overlay = new ActorValueOverlay();
        var report = new ActorValueNativeAdapters(host, TestHosts.DefaultGate(), overlay, baseOf).Bind();
        var user = host.Attach("AvStackUser", new Dictionary<string, PapyrusValue> { ["Av"] = PapyrusValue.FromObject(new EngineObjectReference(Av)) },
            PapyrusOwnerId.ForPlacedReference("02740E:Test.esm", Reference));
        Assert.True(host.Initialize(user).Completed, user.Failure);
        return (host, overlay, user, report);
    }

    private static float Read(RadicleScriptHost host, ScriptInstance user, string property)
    {
        Assert.True(host.TryReadScalarProperty(user, property, out var value));
        return Assert.IsType<float>(value);
    }

    [Fact]
    public void AllEightNativesBind()
    {
        var (_, _, _, report) = Setup();
        Assert.Equal(8, report.Bound);
        Assert.Contains(report.Natives, outcome => outcome.Family == ActorValueNativeAdapters.DamageFamily);
        Assert.Contains(report.Natives, outcome => outcome.Family == ActorValueNativeAdapters.RestoreFamily);
        Assert.Contains(report.Natives, outcome => outcome.Family == ActorValueNativeAdapters.GetBaseFamily);
        Assert.Contains(report.Natives, outcome => outcome.Family == ActorValueNativeAdapters.GetPermanentFamily);
        Assert.Contains(report.Natives, outcome => outcome.Family == ActorValueNativeAdapters.PercentageFamily);
    }

    [Fact]
    public void SetIsTheBaseModIsPermanentAndDamageLowersOnlyTheCurrentValue()
    {
        var (host, overlay, user, _) = Setup();

        var run = host.RunEvent(user, "Stack");

        Assert.True(run.Completed, run.Message + " / " + host.LastNativeFailure);
        Assert.Equal(60f, Read(host, user, "Out"));
        Assert.Equal(100f, Read(host, user, "BaseOut"));
        Assert.Equal(0.5f, Read(host, user, "PercentOut"));
        Assert.Equal(new ActorValueState(100, 20, 0, -60), overlay.State(Reference, Av));
    }

    [Fact]
    public void RestoreHealsDamageButNeverPastTheMaximum()
    {
        var (host, overlay, user, _) = Setup();
        Assert.True(host.RunEvent(user, "Stack").Completed, host.LastNativeFailure);

        Assert.True(host.RunEvent(user, "Heal").Completed, host.LastNativeFailure);

        Assert.Equal(120f, Read(host, user, "Out"));
        Assert.Equal(0, overlay.State(Reference, Av)!.Value.Damage);
    }

    [Fact]
    public void DamageOnANeverSetValueSeedsTheHostBaseFirst()
    {
        static double? Base(string reference, string value, out string source)
        {
            source = "the test record";
            return 30;
        }

        var (host, overlay, user, _) = Setup(Base);

        Assert.True(host.RunEvent(user, "DamageUnset").Completed, host.LastNativeFailure);

        Assert.Equal(25f, Read(host, user, "Out"));
        Assert.Equal(30f, Read(host, user, "BaseOut"));
        Assert.Equal(30, overlay.BaseOf(Reference, Av));
    }

    [Fact]
    public void DamageOnANeverSetValueWithNoBaseStopsByName()
    {
        var (host, overlay, user, _) = Setup();

        Assert.False(host.RunEvent(user, "DamageUnset").Completed);

        Assert.Contains(Av, host.LastNativeFailure);
        Assert.False(overlay.Has(Reference, Av));
    }
}

public class ActorValuePersistenceTests
{
    [Fact]
    public void SaveRoundTripsModifiersAndReplacesPriorState()
    {
        var source = new ActorValueOverlay();
        source.Set("Actor", "Health", 100);
        source.Modify("Actor", "Health", ActorValueModifier.Permanent, 20);
        source.Modify("Actor", "Health", ActorValueModifier.Temporary, 5);
        source.Damage("Actor", "Health", 30);
        var restored = new ActorValueOverlay();
        restored.Set("old", "value", 5);
        restored.RestoreSnapshot(ActorValuesSave.Read(ActorValuesSave.Sections(source)));
        Assert.Equal(new ActorValueState(100, 20, 5, -30), restored.State("ACTOR", "HEALTH"));
        Assert.False(restored.Has("old", "value"));
    }

    [Fact]
    public void InvalidSaveDoesNotChangeExistingState()
    {
        var overlay = new ActorValueOverlay();
        overlay.Set("actor", "health", 10);
        var sections = new Dictionary<string, byte[]> { [ActorValuesSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"values\":[{\"reference\":\"actor\",\"value\":\"health\",\"base\":1,\"permanent\":0,\"temporary\":0,\"damage\":1}]}") };
        Assert.Throws<FormatException>(() => overlay.RestoreSnapshot(ActorValuesSave.Read(sections)));
        Assert.Equal(10, overlay.Get("actor", "health"));
    }
    [Fact]
    public void FailedStateStageRestoresValuesFromBeforeQuestWork()
    {
        var overlay = new ActorValueOverlay();
        overlay.Set("actor", "health", 100);
        var transaction = new LoadTransaction();
        ActorValuesSave.RegisterRollback(transaction, overlay);
        transaction.Add(LoadStage.Quests, "quest", () => overlay.Set("actor", "health", 25));
        transaction.Add(LoadStage.State, "failing state", () => throw new InvalidOperationException("failure"));
        transaction.Add(LoadStage.Actors, "saved actor values", () => overlay.Set("actor", "health", 50), null, LoadStage.Quests, LoadStage.Scripts);
        Assert.False(transaction.Run().Succeeded);
        Assert.Equal(100, overlay.Get("actor", "health"));
    }

    [Fact]
    public void FailedQuestStageRestoresValuesEvenWhenActorsAreSkipped()
    {
        var overlay = new ActorValueOverlay();
        overlay.Set("actor", "health", 100);
        var transaction = new LoadTransaction();
        ActorValuesSave.RegisterRollback(transaction, overlay);
        transaction.Add(LoadStage.Quests, "quest", () => { overlay.Set("actor", "health", 25); throw new InvalidOperationException("failure"); });
        transaction.Add(LoadStage.Actors, "saved actor values", () => overlay.Clear(), null, LoadStage.Quests);
        Assert.False(transaction.Run().Succeeded);
        Assert.Equal(100, overlay.Get("actor", "health"));
    }
    [Fact]
    public void EmptyOverlayDoesNotCreateSection()
    {
        Assert.Empty(ActorValuesSave.Sections(new ActorValueOverlay()));
    }

    [Fact]
    public void AiOffSurvivesSaveAndLoadAndDropsStaleActors()
    {
        var source = new ActorRuntimeOverlay();
        source.SetAiEnabled("00000014:Example.esm", false);
        var restored = new ActorRuntimeOverlay();
        restored.SetAiEnabled("stale", false);

        restored.RestoreAiDisabled(ActorRuntimeSave.Read(ActorRuntimeSave.Sections(source)));

        Assert.False(restored.IsAiEnabled("00000014:Example.esm"));
        Assert.True(restored.IsAiEnabled("stale"));
        restored.RestoreAiDisabled(ActorRuntimeSave.Read(ActorRuntimeSave.Sections(new ActorRuntimeOverlay())));
        Assert.False(restored.AnyAiDisabled);
        Assert.Empty(ActorRuntimeSave.Sections(restored));
    }

    [Fact]
    public void FailedLoadPutsAiOffBack()
    {
        var overlay = new ActorRuntimeOverlay();
        overlay.SetAiEnabled("actor", false);
        var transaction = new LoadTransaction();
        ActorRuntimeSave.RegisterRollback(transaction, overlay);
        transaction.Add(LoadStage.Quests, "quest", () => { overlay.Clear(); throw new InvalidOperationException("failure"); });
        Assert.False(transaction.Run().Succeeded);
        Assert.False(overlay.IsAiEnabled("actor"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"aiOff\":[]}")]
    [InlineData("{\"version\":1,\"aiOff\":[{}]}")]
    public void BrokenActorRuntimeSectionIsRejected(string payload)
    {
        var sections = new Dictionary<string, byte[]> { [ActorRuntimeSave.SectionName] = Encoding.UTF8.GetBytes(payload) };
        Assert.Throws<FormatException>(() => ActorRuntimeSave.Read(sections));
    }

    [Fact]
    public void AddedAndRemovedKeywordsSurviveSaveAndLoad()
    {
        var source = new KeywordOverlay();
        source.Set("chest", "added", true);
        source.Set("chest", "removed", false);
        var restored = new KeywordOverlay();
        restored.Set("stale", "added", true);

        restored.Restore(ScriptKeywordsSave.Read(ScriptKeywordsSave.Sections(source)));

        Assert.True(restored.Changed("chest", "added"));
        Assert.False(restored.Changed("chest", "removed"));
        Assert.Null(restored.Changed("stale", "added"));
        restored.Restore(ScriptKeywordsSave.Read(new Dictionary<string, byte[]>()));
        Assert.Empty(ScriptKeywordsSave.Sections(restored));
    }

    [Fact]
    public void FailedLoadPutsScriptKeywordsBack()
    {
        var overlay = new KeywordOverlay();
        overlay.Set("chest", "added", true);
        var transaction = new LoadTransaction();
        ScriptKeywordsSave.RegisterRollback(transaction, overlay);
        transaction.Add(LoadStage.Quests, "quest", () => { overlay.Clear(); throw new InvalidOperationException("failure"); });
        Assert.False(transaction.Run().Succeeded);
        Assert.True(overlay.Changed("chest", "added"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":2,\"changes\":[]}")]
    [InlineData("{\"version\":1,\"changes\":[{\"reference\":\"chest\",\"keyword\":\"added\"}]}")]
    public void BrokenScriptKeywordSectionIsRejected(string payload)
    {
        var sections = new Dictionary<string, byte[]> { [ScriptKeywordsSave.SectionName] = Encoding.UTF8.GetBytes(payload) };
        Assert.Throws<FormatException>(() => ScriptKeywordsSave.Read(sections));
    }
}

public class ActorEquipmentPersistenceTests
{
    [Fact]
    public void RoundTripReplacesPriorStateAndPreservesEquipmentFlags()
    {
        var source = new ActorEquipment();
        source.Equip("Actor", "Armor", new EquipSlot(0x80000000, false), true);
        source.Equip("Actor", "Gun", new EquipSlot(0, true), false);
        source.Unequip("Actor", "Hat", true);
        var restored = new ActorEquipment();
        restored.Equip("old", "item", new EquipSlot(1, false), false);
        restored.RestoreSnapshot(ActorEquipmentSave.Read(ActorEquipmentSave.Sections(source)));
        Assert.True(restored.IsEquipped("actor", "armor"));
        Assert.True(restored.IsRemovalPrevented("actor", "armor"));
        Assert.True(restored.IsEquipped("actor", "gun"));
        Assert.True(restored.IsEquipBlocked("actor", "hat"));
        Assert.Equal(0x80000000u, restored.OccupiedMask("actor"));
        Assert.False(restored.IsEquipped("old", "item"));
    }

    [Fact]
    public void InvalidConflictingSaveDoesNotMutateLiveState()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "kept", new EquipSlot(1, false), false);
        var json = "{\"version\":1,\"worn\":[{\"actor\":\"actor\",\"item\":\"a\",\"mask\":1,\"weapon\":false,\"preventRemoval\":false},{\"actor\":\"ACTOR\",\"item\":\"b\",\"mask\":1,\"weapon\":false,\"preventRemoval\":false}],\"blocked\":[]}";
        var sections = new Dictionary<string, byte[]> { [ActorEquipmentSave.SectionName] = Encoding.UTF8.GetBytes(json) };
        Assert.Throws<FormatException>(() => equipment.RestoreSnapshot(ActorEquipmentSave.Read(sections)));
        Assert.True(equipment.IsEquipped("actor", "kept"));
    }

    [Fact]
    public void FailedLoadRestoresEquipmentEvenWhenActorsStageIsSkipped()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "armor", new EquipSlot(1, false), true);
        equipment.Unequip("actor", "hat", true);
        var transaction = new LoadTransaction();
        ActorEquipmentSave.RegisterRollback(transaction, equipment);
        transaction.Add(LoadStage.Quests, "quest", () => { equipment.Clear(); throw new InvalidOperationException("failure"); });
        transaction.Add(LoadStage.Actors, "equipment", () => equipment.Clear(), null, LoadStage.Quests);
        Assert.False(transaction.Run().Succeeded);
        Assert.True(equipment.IsRemovalPrevented("actor", "armor"));
        Assert.True(equipment.IsEquipBlocked("actor", "hat"));
    }

    [Fact]
    public void PinnedPieceWithDeferredPreventEquipRestoresCleanly()
    {
        var source = new ActorEquipment();
        source.Equip("actor", "suit", new EquipSlot(6, false), true);
        Assert.False(source.Unequip("actor", "suit", true));
        Assert.True(source.IsEquipBlocked("actor", "suit"));
        Assert.True(source.IsRemovalPrevented("actor", "suit"));
        var restored = new ActorEquipment();
        restored.RestoreSnapshot(ActorEquipmentSave.Read(ActorEquipmentSave.Sections(source)));
        Assert.True(restored.IsEquipped("actor", "suit"));
        Assert.True(restored.IsRemovalPrevented("actor", "suit"));
        Assert.True(restored.IsEquipBlocked("actor", "suit"));
        restored.Equip("actor", "suit", new EquipSlot(6, false), false);
        Assert.True(restored.Unequip("actor", "suit", true));
        Assert.False(restored.IsEquipped("actor", "suit"));
        Assert.True(restored.IsEquipBlocked("actor", "suit"));
    }

    [Fact]
    public void MissingSectionRestoresEmptyState()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "armor", new EquipSlot(1, false), false);
        equipment.RestoreSnapshot(ActorEquipmentSave.Read(new Dictionary<string, byte[]>()));
        Assert.Empty(equipment.WornBy("actor"));
        Assert.Empty(ActorEquipmentSave.Sections(equipment));
    }
}

public sealed class ActorValueServiceAdoptionTests : HostFixture
{
    private const string Reference = "02A8A7:Test.esm";
    private const string Av = "0001A:Test.esm";

    private static readonly ScriptSpec RefSpec = TestHosts.Stub("ObjectReference", null,
        "Function SetValue(ActorValue akValue, Float afValue) native",
        "Float Function GetValue(ActorValue akValue) native",
        "Float Function GetBaseValue(ActorValue akValue) native",
        "Float Function GetValuePercentage(ActorValue akValue) native",
        "Function ModValue(ActorValue akValue, Float afValue) native",
        "Function DamageValue(ActorValue akValue, Float afValue) native",
        "Function RestoreValue(ActorValue akValue, Float afValue) native");

    private static readonly ScriptSpec User = new("AvParityUser",
        "Scriptname AvParityUser extends ObjectReference\n" +
        "ActorValue Property Av Auto\nFloat Property Out Auto\nFloat Property BaseOut Auto\nFloat Property PercentOut Auto\n" +
        "Function SetTo(Float amount)\n  SetValue(Av, amount)\nEndFunction\n" +
        "Function Mod(Float amount)\n  ModValue(Av, amount)\nEndFunction\n" +
        "Function Hurt(Float amount)\n  DamageValue(Av, amount)\nEndFunction\n" +
        "Function Heal(Float amount)\n  RestoreValue(Av, amount)\nEndFunction\n" +
        "Function HealInt()\n  RestoreValue(Av, 500)\nEndFunction\n" +
        "Function Read()\n  Out = GetValue(Av)\n  BaseOut = GetBaseValue(Av)\n  PercentOut = GetValuePercentage(Av)\nEndFunction\n" +
        "Function ReadValue()\n  Out = GetValue(Av)\nEndFunction\n" +
        "Function ReadBase()\n  BaseOut = GetBaseValue(Av)\nEndFunction\n" +
        "Function ReadPercent()\n  PercentOut = GetValuePercentage(Av)\nEndFunction\n");

    private sealed class Rig
    {
        public required RadicleScriptHost Host { get; init; }
        public required ScriptInstance User { get; init; }
        public required ActorValueOverlay Overlay { get; init; }
        public required ActiveMagicEffects Magic { get; init; }

        public VmResult Run(string function, params double[] args) =>
            Host.RunEvent(User, function, args.Select(arg => PapyrusValue.FromFloat(arg)).ToArray());

        public float? Peek(string property) =>
            Host.TryReadScalarProperty(User, property, out var value) ? Assert.IsType<float>(value) : null;

        public float Read(string property)
        {
            Assert.True(Host.TryReadScalarProperty(User, property, out var value));
            return Assert.IsType<float>(value);
        }
    }

    private Rig NewRig(bool generated, ActorValueBaseReader? baseOf = null, PapyrusOwnerId? owner = null, string av = Av, PapyrusOwnerId? avOwner = null)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), RefSpec, TestHosts.Stub("ActorValue"), User));
        var overlay = new ActorValueOverlay();
        var magic = new ActiveMagicEffects();
        var report = new ActorValueNativeAdapters(host, TestHosts.DefaultGate(), overlay, baseOf, null, magic).Bind();
        if (generated)
        {
            var world = new WorldQueryService();
            var services = new EngineServicesContainer(world, new WorldMutationService(world),
                new LiveActorValueService(new ActorStateService(), overlay, magic, baseOf ?? NoBase),
                new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
                new QuestSceneService(), new AudioVisualService(), new UiMenuService());
            host.EnableGeneratedDispatch(services, report.Natives
                .Where(outcome => ActorValueServiceNativeAdapters.Adopted.Contains(outcome.Family.Native))
                .Select(outcome => outcome.Family.Native));
        }
        var user = host.Attach("AvParityUser", new Dictionary<string, PapyrusValue> { ["Av"] = PapyrusValue.FromObject(avOwner is { } avKey ? new EngineObjectReference(avKey) : new EngineObjectReference(av)) },
            owner ?? PapyrusOwnerId.ForPlacedReference("02740E:Test.esm", Reference));
        Assert.True(host.Initialize(user).Completed, user.Failure);
        return new Rig { Host = host, User = user, Overlay = overlay, Magic = magic };
    }

    private static double? NoBase(string reference, string value, out string source)
    {
        source = "";
        return null;
    }

    private static double? Base30(string reference, string value, out string source)
    {
        source = "the test record";
        return 30;
    }

    private void Parity(Action<Rig> scenario, ActorValueBaseReader? baseOf = null)
    {
        var legacy = NewRig(false, baseOf);
        var service = NewRig(true, baseOf);
        scenario(legacy);
        scenario(service);
        Assert.Equal(legacy.Overlay.Capture(), service.Overlay.Capture());
        foreach (var property in new[] { "Out", "BaseOut", "PercentOut" })
            Assert.Equal(legacy.Peek(property), service.Peek(property));
    }

    private static void Ok(VmResult run, Rig rig) => Assert.True(run.Completed, run.Message + " / " + rig.Host.LastNativeFailure);

    [Fact]
    public void EverySevenAdoptedNativeIsBoundByTheLegacyAdapterAndDispatchedThroughTheService()
    {
        var rig = NewRig(true);
        Assert.Equal(8, ActorValueServiceNativeAdapters.Adopted.Count);
        Ok(rig.Run("SetTo", 80), rig);
        Assert.Equal(new ActorValueState(80, 0, 0, 0), rig.Overlay.State(Reference, Av));
    }

    [Fact]
    public void NoneActorValueReturnsZeroOrNoOpsWhileNonReferenceTypesStillRefuse()
    {
        var actors = new ActorStateService();
        var receiver = EngineValue.FromReference(new EngineRefHandle(Reference));
        var emptyHandle = EngineValue.FromReference(EngineRefHandle.Empty);

        foreach (var missing in new[] { EngineValue.None, emptyHandle })
        {
            Assert.Equal(0, ActorValueServiceNativeAdapters.GetValue(actors, receiver, missing));
            Assert.Equal(0, ActorValueServiceNativeAdapters.GetBaseValue(actors, receiver, missing));
            Assert.Equal(0, ActorValueServiceNativeAdapters.GetValuePercentage(actors, receiver, missing));
            ActorValueServiceNativeAdapters.SetValue(actors, receiver, missing, 42);
            ActorValueServiceNativeAdapters.ModValue(actors, receiver, missing, 10);
            ActorValueServiceNativeAdapters.DamageValue(actors, receiver, missing, 5);
            ActorValueServiceNativeAdapters.RestoreValue(actors, receiver, missing, 5);
        }

        var wrongInt = EngineValue.FromInt(7);
        var wrongString = EngineValue.FromString("Health");
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.GetValue(actors, receiver, wrongInt));
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.GetBaseValue(actors, receiver, wrongString));
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.GetValuePercentage(actors, receiver, wrongInt));
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.SetValue(actors, receiver, wrongInt, 1));
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.ModValue(actors, receiver, wrongString, 1));
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.DamageValue(actors, receiver, wrongInt, 1));
        Assert.Throws<UnimplementedNativeException>(() => ActorValueServiceNativeAdapters.RestoreValue(actors, receiver, wrongString, 1));
    }

    [Fact]
    public void NoneActorValueLogsDedupedWarningNamingOperationAndReceiver()
    {
        const string actorKey = "00099A:ActorValueWarn.esp";
        var actors = new ActorStateService();
        var receiver = EngineValue.FromReference(new EngineRefHandle(actorKey));
        var warnings = new List<(GardenLogLevel Level, string Message)>();
        GardenLog.SetSink((level, message) => warnings.Add((level, message)));
        try
        {
            ActorValueServiceNativeAdapters.SetValue(actors, receiver, EngineValue.None, 5);
            ActorValueServiceNativeAdapters.SetValue(actors, receiver, EngineValue.FromReference(EngineRefHandle.Empty), 10);
            Assert.Equal(0, ActorValueServiceNativeAdapters.GetValue(actors, receiver, EngineValue.None));
        }
        finally
        {
            GardenLog.SetSink(null);
        }

        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, entry => Assert.Equal(GardenLogLevel.Warn, entry.Level));
        Assert.Single(warnings, entry => entry.Message.Contains("ObjectReference.SetValue") && entry.Message.Contains(actorKey));
        Assert.Single(warnings, entry => entry.Message.Contains("ObjectReference.GetValue") && entry.Message.Contains(actorKey));
    }

    [Fact]
    public void SetModDamageGetBaseAndPercentageMatchLegacy() => Parity(rig =>
    {
        Ok(rig.Run("SetTo", 100), rig);
        Ok(rig.Run("Mod", 20), rig);
        Ok(rig.Run("Hurt", 60), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(60f, rig.Read("Out"));
        Assert.Equal(100f, rig.Read("BaseOut"));
        Assert.Equal(0.5f, rig.Read("PercentOut"));
    });

    [Fact]
    public void RestoreClampsAtTheMaximumAndAnIntegerArgumentIsAccepted() => Parity(rig =>
    {
        Ok(rig.Run("SetTo", 100), rig);
        Ok(rig.Run("Mod", 20), rig);
        Ok(rig.Run("Hurt", 60), rig);
        Ok(rig.Run("HealInt"), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(120f, rig.Read("Out"));
        Assert.Equal(1f, rig.Read("PercentOut"));
        Assert.Equal(0, rig.Overlay.State(Reference, Av)!.Value.Damage);
    });

    [Fact]
    public void DamageBeyondTheMaximumClampsThePercentageAtZero() => Parity(rig =>
    {
        Ok(rig.Run("SetTo", 50), rig);
        Ok(rig.Run("Hurt", 80), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(-30f, rig.Read("Out"));
        Assert.Equal(0f, rig.Read("PercentOut"));
    });

    [Fact]
    public void AZeroMaximumAnswersZeroPercent() => Parity(rig =>
    {
        Ok(rig.Run("SetTo", 0), rig);
        Ok(rig.Run("ReadPercent"), rig);
        Assert.Equal(0f, rig.Read("PercentOut"));
    });

    [Fact]
    public void ANeverSetValueSeedsItsRecordBaseOnDamageAndNotOnRead() => Parity(rig =>
    {
        Ok(rig.Run("Read"), rig);
        Assert.False(rig.Overlay.Has(Reference, Av));
        Assert.Equal(30f, rig.Read("Out"));
        Ok(rig.Run("Hurt", 5), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(25f, rig.Read("Out"));
        Assert.Equal(30, rig.Overlay.BaseOf(Reference, Av));
    }, Base30);

    [Theory]
    [InlineData("Hurt")]
    [InlineData("Heal")]
    public void NonPositiveDamageAndRestoreSeedTheBaseAndChangeNothing(string function) => Parity(rig =>
    {
        Ok(rig.Run(function, -5), rig);
        Ok(rig.Run(function, 0), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(30f, rig.Read("Out"));
        Assert.Equal(new ActorValueState(30, 0, 0, 0), rig.Overlay.State(Reference, Av));
    }, Base30);

    [Fact]
    public void ModOnANeverSetValueSeedsTheBaseFirst() => Parity(rig =>
    {
        Ok(rig.Run("Mod", 7), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(37f, rig.Read("Out"));
        Assert.Equal(30f, rig.Read("BaseOut"));
    }, Base30);

    [Fact]
    public void MagicBonusesAreInTheCurrentValueAndThePercentage() => Parity(rig =>
    {
        Ok(rig.Run("SetTo", 100), rig);
        Assert.True(rig.Magic.Apply(Reference, "spell", "effect", Av, 25, 10));
        Ok(rig.Run("Hurt", 25), rig);
        Ok(rig.Run("Read"), rig);
        Assert.Equal(100f, rig.Read("Out"));
        Assert.Equal(100f, rig.Read("BaseOut"));
        Assert.Equal(0.8f, rig.Read("PercentOut"));
    });

    [Theory]
    [InlineData("ReadValue")]
    [InlineData("ReadBase")]
    [InlineData("ReadPercent")]
    public void ANeverSetValueWithNoBaseStopsByNameOnBothPaths(string function)
    {
        foreach (var generated in new[] { false, true })
        {
            var rig = NewRig(generated);
            Assert.False(rig.Run(function).Completed);
            Assert.Contains(Av, rig.Host.LastNativeFailure);
            Assert.False(rig.Overlay.Has(Reference, Av));
        }
    }

    [Theory]
    [InlineData("Mod")]
    [InlineData("Hurt")]
    [InlineData("Heal")]
    public void ModifyingANeverSetValueWithNoBaseStopsByNameAndLeavesTheOverlayEmpty(string function)
    {
        foreach (var generated in new[] { false, true })
        {
            var rig = NewRig(generated);
            Assert.False(rig.Run(function, 5).Completed);
            Assert.Contains(Av, rig.Host.LastNativeFailure);
            Assert.Empty(rig.Overlay.Capture());
        }
    }

    [Fact]
    public void AnUnknownActorIsJustAnotherKeyOnBothPaths()
    {
        var other = PapyrusOwnerId.ForPlacedReference("02740E:Test.esm", "0BEEF1:Test.esm");
        foreach (var generated in new[] { false, true })
        {
            var rig = NewRig(generated, owner: other);
            Ok(rig.Run("SetTo", 12), rig);
            Assert.Equal(new ActorValueState(12, 0, 0, 0), rig.Overlay.State("0BEEF1:Test.esm", Av));
            Assert.Null(rig.Overlay.State(Reference, Av));
        }
    }

    [Fact]
    public void AnActorValueKeyKeepsItsExactIdentity() => Parity(rig =>
    {
        Ok(rig.Run("SetTo", 3), rig);
        Assert.True(rig.Overlay.Has(Reference, Av));
    });

    [Fact]
    public void AFormOwnedReceiverIsKeyedByItsBaseFormOnBothPaths()
    {
        var form = PapyrusOwnerId.ForForm("0A0A0A:Test.esm");
        foreach (var generated in new[] { false, true })
        {
            var rig = NewRig(generated, owner: form);
            Ok(rig.Run("SetTo", 4), rig);
            Assert.Equal(new ActorValueState(4, 0, 0, 0), rig.Overlay.State("0A0A0A:Test.esm", Av));
        }
    }

    private void SameRowsAndSaveBytes(PapyrusOwnerId? owner, PapyrusOwnerId? avOwner, string expectedReference, string expectedValue)
    {
        var legacy = NewRig(false, owner: owner, avOwner: avOwner);
        var service = NewRig(true, owner: owner, avOwner: avOwner);
        foreach (var rig in new[] { legacy, service })
        {
            Ok(rig.Run("SetTo", 9), rig);
            Ok(rig.Run("Mod", 3), rig);
        }
        Assert.True(service.Overlay.Has(expectedReference, expectedValue));
        Assert.Equal(legacy.Overlay.Capture(), service.Overlay.Capture());
        Assert.Equal(ActorValuesSave.Serialize(legacy.Overlay.Capture()), ActorValuesSave.Serialize(service.Overlay.Capture()));
        Assert.Equal(service.Overlay.Capture(), ActorValuesSave.Read(ActorValuesSave.Sections(service.Overlay)));
    }

    [Fact]
    public void ADynamicReferenceKeepsTheLegacyRowKeyAndSaveBytes()
    {
        var dynamic = PapyrusOwnerId.ForDynamicReference("02740E:Test.esm", "FF0001:Test.esm");
        SameRowsAndSaveBytes(dynamic, null, dynamic.Key, Av);
        var service = NewRig(true, owner: dynamic);
        Ok(service.Run("SetTo", 9), service);
        Assert.False(service.Overlay.Has(dynamic.Discriminator, Av));
        Assert.True(service.Magic.Apply(dynamic.Key, "spell", "effect", Av, 3, 10));
        Ok(service.Run("ReadValue"), service);
        Assert.Equal(12f, service.Read("Out"));
    }

    [Fact]
    public void AnUnfilledQuestAliasReceiverIsRefusedByTheGeneratedPath()
    {
        var alias = PapyrusOwnerId.ForQuestAlias("0A0B0C:Test.esm", 3);
        var rig = NewRig(true, owner: alias);
        Assert.False(rig.Run("SetTo", 9).Completed);
        Assert.Contains("is currently unfilled", rig.Host.LastNativeFailure);
        Assert.False(rig.Overlay.Has(alias.Key, Av));
    }

    [Fact]
    public void ARuntimeInstanceReceiverIsRefusedByTheGeneratedPath()
    {
        var instance = PapyrusOwnerId.ForRuntimeInstance("0A0B0C:Test.esm", 7);
        var rig = NewRig(true, owner: instance);
        Assert.False(rig.Run("SetTo", 9).Completed);
        Assert.Contains("has no reference key", rig.Host.LastNativeFailure);
        Assert.False(rig.Overlay.Has(instance.Key, Av));
    }

    [Fact]
    public void AnOwnedActorValueFormKeepsTheLegacyRowKey()
    {
        var form = PapyrusOwnerId.ForForm("0001A:Test.esm");
        SameRowsAndSaveBytes(null, form, Reference, form.Key);
    }

    [Fact]
    public void APlacedReceiverStillUsesTheServicePathAndTheSameRowKey()
    {
        SameRowsAndSaveBytes(null, null, Reference, Av);
    }

    [Fact]
    public void TheServiceAndTheNativesShareOneStoreInBothDirections()
    {
        var rig = NewRig(true);
        var service = new LiveActorValueService(new ActorStateService(), rig.Overlay, rig.Magic, NoBase);
        Ok(rig.Run("SetTo", 100), rig);
        Assert.True(service.TryGetActorValue(Reference, Av, out var entry));
        Assert.Equal(100, entry.CurrentValue);
        Assert.True(service.DamageActorValue(Reference, Av, 40));
        Ok(rig.Run("ReadValue"), rig);
        Assert.Equal(60f, rig.Read("Out"));
    }

    [Fact]
    public void TheNativeRefusesWhenTheServiceCannotAnswer()
    {
        var refused = new List<string>();
        void Seen(CompatibilitySurfaceKind kind, string key, string message) => refused.Add(key);
        StrictRefusal.RefusalObserved += Seen;
        try
        {
            var rig = NewRig(true);
            Assert.False(rig.Run("ReadValue").Completed);
        }
        finally { StrictRefusal.RefusalObserved -= Seen; }
        Assert.Contains("ObjectReference.GetValue", refused);
    }
}

public sealed class SoundVariationPoolTests
{
    private static double Linear(int shift) => 1.0 + shift / 100.0;

    private sealed class VariationHost(Func<int, int> pick, double unit, Func<int, double> frequency) : ISoundVariationHost
    {
        public int PickIndex(int count) => pick(count);
        public double NextVariationUnit() => unit;
        public double FrequencyFactor(int shift) => frequency(shift);
    }

    private sealed class RecordingHost : ISoundVariationHost
    {
        public List<string> Calls { get; } = [];
        public int PickIndex(int count) { Calls.Add($"pick:{count}"); return count - 1; }
        public double NextVariationUnit() { Calls.Add("unit"); return Calls.Count == 3 ? 0 : 1; }
        public double FrequencyFactor(int shift) { Calls.Add($"frequency:{shift}"); return Linear(shift); }
    }

    private sealed class GatedHost(params string[] refused) : ISoundVariationHost
    {
        public int PickIndex(int count) => 0;
        public double NextVariationUnit() => 0.5;
        public double FrequencyFactor(int shift) => 1;
        public bool Allows(string gate) => !refused.Contains(gate);
    }

    [Fact]
    public void ACompoundSkipsLayersWhoseConditionsFail()
    {
        var compound = new SoundShotFacts("lift", [], Children:
            [new SoundShotFacts("prewar", ["pre.wav"], Gate: "prewar"), new SoundShotFacts("postwar", ["post.wav"], Gate: "postwar")]);
        Assert.Equal("post.wav", new SoundVariationPool().Plan(compound, new GatedHost("prewar"))!.Value.File);
        Assert.Equal("pre.wav", new SoundVariationPool().Plan(compound, new GatedHost("postwar"))!.Value.File);
        Assert.Null(new SoundVariationPool().Plan(compound, new GatedHost("prewar", "postwar")));
        Assert.Null(new SoundVariationPool().Plan(new SoundShotFacts("leaf", ["a.wav"], Gate: "leaf"), new GatedHost("leaf")));
        Assert.Equal("a.wav", new SoundVariationPool().Plan(new SoundShotFacts("leaf", ["a.wav"], Gate: "leaf"), new GatedHost())!.Value.File);
    }

    [Fact]
    public void AShotKeepsTheGatesOfTheLayerThatWasPicked()
    {
        var compound = new SoundShotFacts("loop", [], Gate: "outer", Children:
            [new SoundShotFacts("a", ["same.wav"], Gate: "a"), new SoundShotFacts("b", ["same.wav"], Gate: "b")]);
        Assert.Equal(["outer", "a"], new SoundVariationPool().Plan(compound, new GatedHost())!.Value.Gates);
        Assert.Equal(["outer", "b"], new SoundVariationPool().Plan(compound, new GatedHost("a"))!.Value.Gates);
    }

    [Fact]
    public void RateOnlyLayersAreDroppedForPlaybackWithoutRpm()
    {
        var rateOnly = new SoundShotFacts("rpm", [], RateFiles: [new SoundRateEntry(600, "r.wav")]);
        var compound = new SoundShotFacts("step", [], Children: [rateOnly, new SoundShotFacts("leaf", ["a.wav"])]);
        Assert.Equal("a.wav", new SoundVariationPool().Plan(compound.WithoutRateOnly()!, new GatedHost())!.Value.File);
        Assert.Null(new SoundShotFacts("step", [], Children: [rateOnly]).WithoutRateOnly());
        Assert.Null(rateOnly.WithoutRateOnly());

        var gated = new SoundShotFacts("step", [], Children: [rateOnly with { Gate = "rpm" }]);
        Assert.True(gated.GatesAllow(new GatedHost()));
        Assert.False(gated.GatesAllow(new GatedHost("rpm")));
    }

    [Fact]
    public void CompoundPlanningKeepsHostDrawOrderAndUsesSeparateVarianceDraws()
    {
        var host = new RecordingHost();
        var child = new SoundShotFacts("child", ["a.wav", "b.wav"], FrequencyVariance: 10, DbVariance: 4);
        var shot = new SoundVariationPool().Plan(new SoundShotFacts("parent", [], Children: [child]), host)!.Value;
        Assert.Equal(new[] { "pick:1", "pick:2", "unit", "frequency:-10", "unit" }, host.Calls);
        Assert.Equal("b.wav", shot.File);
        Assert.Equal(0.9f, shot.Pitch, 3);
        Assert.Equal(-4f, shot.VolumeDb, 3);
    }

    [Fact]
    public void ACompoundShotCarriesTheCategoryOfTheVariantItPicked()
    {
        var quiet = new SoundShotFacts("quiet", ["q.wav"], Category: "voice");
        var loud = new SoundShotFacts("loud", ["l.wav"], Category: "effects");
        var parent = new SoundShotFacts("parent", [], Children: [quiet, loud]);
        var shot = new SoundVariationPool().Plan(parent, new VariationHost(count => count - 1, 0.5, Linear))!.Value;
        Assert.Equal("l.wav", shot.File);
        Assert.Equal("effects", shot.Category);
        Assert.Null(parent.Category);
    }

    private static SoundShotFacts Facts(params string[] files) => new("000801:Test.esm", files);

    [Fact]
    public void ADescriptorWithNoFilesPlansNothing() =>
        Assert.Null(new SoundVariationPool().Plan(Facts(), new VariationHost(_ => 0, 0.5, Linear)));

    [Fact]
    public void ASingleFileIsReplayed()
    {
        var pool = new SoundVariationPool();
        Assert.Equal("a.wav", pool.Plan(Facts("a.wav"), new VariationHost(_ => 0, 0.5, Linear))!.Value.File);
        Assert.Equal("a.wav", pool.Plan(Facts("a.wav"), new VariationHost(_ => 0, 0.5, Linear))!.Value.File);
    }

    [Fact]
    public void TheSameVariationIsNeverPickedTwiceInARow()
    {
        var facts = Facts("a.wav", "b.wav", "c.wav");
        Assert.Equal(1, new SoundVariationPool().Plan(facts, new VariationHost(_ => 1, 0.5, Linear))!.Value.FileIndex);
        for (int roll = 0; roll < 2; roll++)
        {
            var pool = new SoundVariationPool();
            pool.Plan(facts, new VariationHost(_ => 1, 0.5, Linear));
            Assert.NotEqual(1, pool.Plan(facts, new VariationHost(_ => roll, 0.5, Linear))!.Value.FileIndex);
        }
    }

    [Fact]
    public void CompoundChoicesUseEachChildPlaybackSettings()
    {
        var compound = new SoundShotFacts("compound", [], Children:
        [new SoundShotFacts("one", ["one.wav"], FrequencyShift: 10),
         new SoundShotFacts("two", ["two.wav"], FrequencyShift: -10)]);
        var shot = new SoundVariationPool().Plan(compound, new VariationHost(count => count - 1, 0.5, Linear))!.Value;
        Assert.Equal("two.wav", shot.File);
        Assert.Equal(0.9f, shot.Pitch, 3);
    }

    [Fact]
    public void TheRepeatGuardIsPerDescriptor()
    {
        var pool = new SoundVariationPool();
        pool.Plan(new SoundShotFacts("a", ["x.wav", "y.wav"]), new VariationHost(_ => 0, 0.5, Linear));
        Assert.Equal(0, pool.Plan(new SoundShotFacts("b", ["x.wav", "y.wav"]), new VariationHost(_ => 0, 0.5, Linear))!.Value.FileIndex);
        Assert.Equal(1, pool.Plan(new SoundShotFacts("a", ["x.wav", "y.wav"]), new VariationHost(_ => 0, 0.5, Linear))!.Value.FileIndex);
    }

    [Fact]
    public void PitchFollowsTheShiftAndStaysInsideTheVariance()
    {
        var facts = Facts("a.wav") with { FrequencyShift = 10, FrequencyVariance = 5 };
        Assert.Equal(1.05f, new SoundVariationPool().Plan(facts, new VariationHost(_ => 0, 0.0, Linear))!.Value.Pitch, 3);
        Assert.Equal(1.10f, new SoundVariationPool().Plan(facts, new VariationHost(_ => 0, 0.5, Linear))!.Value.Pitch, 3);
        Assert.Equal(1.15f, new SoundVariationPool().Plan(facts, new VariationHost(_ => 0, 1.0, Linear))!.Value.Pitch, 3);
    }

    [Fact]
    public void ABrokenFrequencyFactorFallsBackToUnitPitch() =>
        Assert.Equal(1f, new SoundVariationPool().Plan(Facts("a.wav"), new VariationHost(_ => 0, 0.5, _ => double.NaN))!.Value.Pitch);

    [Fact]
    public void AttenuationAndVarianceOnlyLowerTheVolume()
    {
        var facts = Facts("a.wav") with { AttenuationDb = 6, DbVariance = 4 };
        Assert.Equal(-6f, new SoundVariationPool().Plan(facts, new VariationHost(_ => 0, 0.0, Linear))!.Value.VolumeDb, 3);
        Assert.Equal(-10f, new SoundVariationPool().Plan(facts, new VariationHost(_ => 0, 1.0, Linear))!.Value.VolumeDb, 3);
    }

    [Fact]
    public void TheCategoryChainScalesTheVolume()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("child", "parent", 0.5));
        mix.Define(new SoundCategoryFacts("parent", null, 0.5));
        var shot = new SoundVariationPool().Plan(Facts("a.wav") with { Category = "child" }, new VariationHost(_ => 0, 0.0, Linear), mix)!.Value;
        Assert.Equal((float)(20 * Math.Log10(0.25)), shot.VolumeDb, 3);
    }

    [Fact]
    public void AMutedCategorySilencesTheShot()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("child", "parent"));
        mix.Define(new SoundCategoryFacts("parent", null));
        mix.SetMuted("parent", true);
        Assert.Null(new SoundVariationPool().Plan(Facts("a.wav") with { Category = "child" }, new VariationHost(_ => 0, 0.0, Linear), mix));
    }

    [Fact]
    public void ADescriptorKeepsItsLoopFlag() =>
        Assert.True(new SoundVariationPool().Plan(Facts("a.wav") with { Looping = true }, new VariationHost(_ => 0, 0.5, Linear))!.Value.Looping);
}

public sealed class SoundFileSelectionTests
{
    private sealed class SelectingHost(Func<int, int, int?, int> file, Func<IReadOnlyList<SoundRateEntry>, uint, int?> rate) : ISoundVariationHost
    {
        public List<(int Count, int Draw, int? Previous)> FileCalls { get; } = [];
        public int PickIndex(int count) => 0;
        public double NextVariationUnit() => 0.5;
        public double FrequencyFactor(int shift) => 1.0 + shift / 100.0;

        public int SelectFile(int count, int draw, int? previous)
        {
            FileCalls.Add((count, draw, previous));
            return file(count, draw, previous);
        }

        public int? SelectRateFile(IReadOnlyList<SoundRateEntry> rateFiles, uint rpm) => rate(rateFiles, rpm);
    }

    private static int? Nearest(IReadOnlyList<SoundRateEntry> rates, uint rpm)
    {
        int? best = null;
        for (int i = 0; i < rates.Count; i++)
            if (best is null || Math.Abs((long)rates[i].Rpm - rpm) < Math.Abs((long)rates[best.Value].Rpm - rpm)) best = i;
        return best;
    }

    private static readonly SoundRateEntry[] Rates = [new(420, "slow.wav"), new(540, "mid.wav"), new(780, "fast.wav")];

    private static SoundShotFacts Auto() => new("auto", ["base.wav"], RateFiles: Rates);

    [Fact]
    public void TheHostChoosesTheVariationAndSeesTheDrawAndThePreviousIndex()
    {
        var host = new SelectingHost((count, _, _) => count - 1, (_, _) => null);
        var facts = new SoundShotFacts("steps", ["a.wav", "b.wav", "c.wav"]);
        var pool = new SoundVariationPool();
        Assert.Equal(2, pool.Plan(facts, host)!.Value.FileIndex);
        Assert.Equal(2, pool.Plan(facts, host)!.Value.FileIndex);
        Assert.Equal(new[] { (3, 0, (int?)null), (3, 0, (int?)2) }, host.FileCalls);
    }

    [Fact]
    public void AHostAnswerOutsideTheListIsClamped()
    {
        var host = new SelectingHost((_, _, _) => 99, (_, _) => null);
        Assert.Equal(1, new SoundVariationPool().Plan(new SoundShotFacts("x", ["a.wav", "b.wav"]), host)!.Value.FileIndex);
    }

    [Fact]
    public void ASingleFileNeverAsksTheHost()
    {
        var host = new SelectingHost((_, _, _) => 5, (_, _) => null);
        Assert.Equal(0, new SoundVariationPool().Plan(new SoundShotFacts("x", ["a.wav"]), host)!.Value.FileIndex);
        Assert.Empty(host.FileCalls);
    }

    [Fact]
    public void TheRateFileNearestTheFireRateIsPlayed()
    {
        var host = new SelectingHost((_, draw, _) => draw, Nearest);
        var shot = new SoundVariationPool().Plan(Auto(), host, rpm: 500)!.Value;
        Assert.Equal("mid.wav", shot.File);
        Assert.Equal(2, shot.FileIndex);
        Assert.Empty(host.FileCalls);
    }

    [Fact]
    public void ACompoundDescriptorWithRateFilesPlaysTheRateFileBeforePickingAChild()
    {
        var host = new SelectingHost((_, draw, _) => draw, Nearest);
        var compound = new SoundShotFacts("auto", [], Children: [new SoundShotFacts("child", ["base.wav"])], RateFiles: Rates);
        Assert.Equal("fast.wav", new SoundVariationPool().Plan(compound, host, rpm: 800)!.Value.File);
        Assert.Equal("base.wav", new SoundVariationPool().Plan(compound, host)!.Value.File);
    }

    [Fact]
    public void WithoutAFireRateTheBaseFilesPlay()
    {
        var host = new SelectingHost((_, draw, _) => draw, Nearest);
        Assert.Equal("base.wav", new SoundVariationPool().Plan(Auto(), host)!.Value.File);
    }

    [Fact]
    public void AHostWithoutRateSupportFallsBackToTheBaseFiles()
    {
        var host = new SelectingHost((_, draw, _) => draw, (_, _) => null);
        Assert.Equal("base.wav", new SoundVariationPool().Plan(Auto(), host, rpm: 500)!.Value.File);
    }

    [Fact]
    public void ARateIndexOutsideTheListIsIgnored()
    {
        var host = new SelectingHost((_, draw, _) => draw, (_, _) => 7);
        Assert.Equal("base.wav", new SoundVariationPool().Plan(Auto(), host, rpm: 500)!.Value.File);
    }

    [Fact]
    public void ARateFileDoesNotTouchTheRepeatGuard()
    {
        var pool = new SoundVariationPool();
        pool.Plan(Auto(), new SelectingHost((_, draw, _) => draw, Nearest), rpm: 780);
        Assert.Null(pool.LastIndex("auto"));
    }

    [Fact]
    public void ADescriptorWithOnlyRateFilesStillPlaysByRate()
    {
        var facts = new SoundShotFacts("auto", [], RateFiles: Rates);
        var host = new SelectingHost((_, draw, _) => draw, Nearest);
        Assert.Equal("fast.wav", new SoundVariationPool().Plan(facts, host, rpm: 900)!.Value.File);
        Assert.Null(new SoundVariationPool().Plan(facts, host));
    }

    [Fact]
    public void ACompoundDescriptorPassesTheFireRateToItsChild()
    {
        var compound = new SoundShotFacts("compound", [], Children: [Auto()]);
        var host = new SelectingHost((_, draw, _) => draw, Nearest);
        Assert.Equal("slow.wav", new SoundVariationPool().Plan(compound, host, rpm: 100)!.Value.File);
    }
}

public sealed class ObjectLoopSoundsTests
{
    [Theory]
    [InlineData("MovableStatic")]
    [InlineData("Activator")]
    [InlineData("TalkingActivator")]
    public void ObjectsWhoseRecordCanCarryALoopingSoundAreBound(string baseType) => Assert.True(ObjectLoopSounds.MayLoop(baseType));

    [Theory]
    [InlineData("MiscItem")]
    [InlineData("SoundMarker")]
    [InlineData("Door")]
    [InlineData("Static")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherObjectsAreLeftToTheirOwnSoundPaths(string? baseType) => Assert.False(ObjectLoopSounds.MayLoop(baseType));

    [Theory]
    [InlineData("MSTT", "MSTT\\LoopingSound")]
    [InlineData("ACTI", "ACTI\\LoopingSound")]
    [InlineData("TACT", "TACT\\LoopingSound")]
    public void TheLoopIsReadFromTheRecordsOwnLoopingSoundField(string signature, string path) => Assert.Equal(path, ObjectLoopSounds.FieldPath(signature));

    [Theory]
    [InlineData("SOUN")]
    [InlineData("DOOR")]
    [InlineData("STAT")]
    [InlineData(null)]
    public void OtherRecordsHaveNoObjectLoop(string? signature) => Assert.Null(ObjectLoopSounds.FieldPath(signature));

    [Theory]
    [InlineData("Light", "LIGH", "LIGH\\Sound")]
    [InlineData("Hazard", "HAZD", "HAZD\\Sound")]
    public void PlacedLightsAndHazardsAreBoundThroughTheirSoundField(string baseType, string signature, string path)
    {
        Assert.True(ObjectLoopSounds.MayLoop(baseType));
        Assert.Equal(path, ObjectLoopSounds.SoundPath(signature));
    }

    [Theory]
    [InlineData("DOOR")]
    [InlineData("SOUN")]
    [InlineData("ACTI")]
    [InlineData(null)]
    public void OnlyLightsAndHazardsUseThePlainSoundField(string? signature) => Assert.Null(ObjectLoopSounds.SoundPath(signature));
}

public sealed class SoundMarkerPlanTests
{
    [Fact]
    public void ALoopingDescriptorLoopsWhateverTheRepeatSays() =>
        Assert.Equal(SoundMarkerMode.Loop, SoundMarkerPlan.Of(true, 5f, 10f, 1).Mode);

    [Fact]
    public void ARepeatingMarkerWaitsBetweenTheMinimumAndMaximum()
    {
        var plan = SoundMarkerPlan.Of(false, 4f, 10f, 0);
        Assert.Equal(SoundMarkerMode.Repeat, plan.Mode);
        Assert.False(plan.Stackable);
        Assert.Equal(4.0, plan.NextDelay(0.0), 6);
        Assert.Equal(7.0, plan.NextDelay(0.5), 6);
        Assert.Equal(10.0, plan.NextDelay(1.0), 6);
    }

    [Fact]
    public void AStackableRepeatIsMarkedStackable() => Assert.True(SoundMarkerPlan.Of(false, 1f, 2f, 1).Stackable);

    [Fact]
    public void AMarkerWithNoUsableRepeatPlaysOnce()
    {
        Assert.Equal(SoundMarkerMode.Once, SoundMarkerPlan.Of(false, null, null, null).Mode);
        Assert.Equal(SoundMarkerMode.Once, SoundMarkerPlan.Of(false, 0f, 0f, 1).Mode);
        Assert.Equal(SoundMarkerMode.Once, SoundMarkerPlan.Of(false, 3f, float.NaN, 1).Mode);
        Assert.Equal(SoundMarkerMode.Once, SoundMarkerPlan.Of(false, 3f, -2f, 1).Mode);
    }

    [Fact]
    public void AMinimumPastTheMaximumIsClampedToIt()
    {
        var plan = SoundMarkerPlan.Of(false, 20f, 6f, 0);
        Assert.Equal(6.0, plan.MinSeconds);
        Assert.Equal(6.0, plan.NextDelay(0.3), 6);
    }

    [Fact]
    public void TheGapNeverDropsBelowTheFloorAndIgnoresBadDraws()
    {
        var plan = SoundMarkerPlan.Of(false, 0f, 0.05f, 0);
        Assert.Equal(SoundMarkerPlan.MinimumGapSeconds, plan.NextDelay(0.0));
        Assert.Equal(SoundMarkerPlan.MinimumGapSeconds, plan.NextDelay(double.NaN));
        Assert.Equal(SoundMarkerPlan.MinimumGapSeconds, plan.NextDelay(-5.0));
        Assert.Equal(SoundMarkerPlan.MinimumGapSeconds, plan.NextDelay(9.0));
    }
}

public sealed class SoundCategoryMixTests
{
    [Fact]
    public void AnUnknownCategoryIsFullVolume() => Assert.Equal(1.0, new SoundCategoryMix().Volume("missing"));

    [Fact]
    public void ANullCategoryIsFullVolume() => Assert.Equal(1.0, new SoundCategoryMix().Volume(null));

    [Fact]
    public void StaticAndRuntimeVolumesMultiplyUpTheChain()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("fx", "master", 0.8));
        mix.Define(new SoundCategoryFacts("master", null, 0.5));
        mix.SetVolume("master", 0.5);
        Assert.Equal(0.2, mix.Volume("fx"), 6);
        Assert.Equal(new[] { "fx", "master" }, mix.Chain("fx"));
    }

    [Fact]
    public void ACycleInTheParentChainEnds()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("a", "b", 0.5));
        mix.Define(new SoundCategoryFacts("b", "a", 0.5));
        Assert.Equal(new[] { "a", "b" }, mix.Chain("a"));
        Assert.Equal(0.25, mix.Volume("a"), 6);
    }

    [Fact]
    public void VolumesAreClampedToAFraction()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("loud", null, 4.0));
        mix.SetVolume("loud", double.NaN);
        Assert.Equal(1.0, mix.Volume("loud"));
    }

    [Fact]
    public void UnmutingRestoresTheVolumeAndFrequencyMultipliesUpTheChain()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("a", "b"));
        mix.SetMuted("b", true);
        mix.SetMuted("b", false);
        mix.SetFrequency("a", 0.5);
        mix.SetFrequency("b", 2.0);
        Assert.Equal(1.0, mix.Volume("a"));
        Assert.Equal(1.0, mix.Frequency("a"), 6);
    }
}

public sealed class AcousticSpaceStateTests
{
    private static readonly ReverbFacts Hall = new(2000, 5000, -3, -6, -10, 0, 50, 10, 40, 80, 100);

    [Fact]
    public void EnteringASpaceRaisesOneChange()
    {
        var state = new AcousticSpaceState();
        var seen = new List<AcousticSpaceFacts?>();
        state.Changed += seen.Add;
        var space = new AcousticSpaceFacts("000900:Test.esm", true, 3, null, Hall);
        Assert.True(state.Enter(space));
        Assert.False(state.Enter(space with { }));
        Assert.True(state.Leave());
        Assert.Equal(new AcousticSpaceFacts?[] { space, null }, seen);
    }

    [Fact]
    public void ASpaceWithoutAnEnvironmentTypeHasNoReverb()
    {
        var state = new AcousticSpaceState();
        state.Enter(new AcousticSpaceFacts("k", false, 3));
        Assert.Null(state.Reverb);
        Assert.Equal(-3, state.WeatherAttenuationDb);
    }

    [Fact]
    public void TheReverbMixStaysInsideGodotRanges()
    {
        var mix = ReverbMix.From(Hall);
        Assert.InRange(mix.RoomSize, 0f, 1f);
        Assert.InRange(mix.Wet, 0f, 0.5f);
        Assert.Equal(0.75f, mix.Damping, 3);
        Assert.Equal(0.8f, mix.Spread, 3);
        Assert.Equal(40f, mix.PredelayMs);
    }

    [Fact]
    public void ALongerDecayIsABiggerRoom() =>
        Assert.True(ReverbMix.From(Hall with { DecayMs = 8000 }).RoomSize > ReverbMix.From(Hall with { DecayMs = 500 }).RoomSize);

    [Fact]
    public void DecayIsClampedAtBothEnds()
    {
        Assert.Equal(0f, ReverbMix.From(Hall with { DecayMs = 0 }).RoomSize, 4);
        Assert.Equal(1f, ReverbMix.From(Hall with { DecayMs = 99999 }).RoomSize, 4);
    }
}

public sealed class RadioBroadcasterTests
{
    private static RadioBroadcaster WithStations()
    {
        var radio = new RadioBroadcaster();
        radio.Register(new RadioStationFacts("0A0001:Fallout4.esm", "QuestDiamondCity", 91.0));
        radio.Register(new RadioStationFacts("0A0002:Fallout4.esm", "QuestClassical", 99.5));
        return radio;
    }

    [Fact]
    public void AQuestThatIsNotAStationIsNotRadio() =>
        Assert.Equal(RadioRoute.NotRadio, WithStations().Route("QuestOther"));

    [Fact]
    public void AnUntunedStationIsOffAir() =>
        Assert.Equal(RadioRoute.OffAir, WithStations().Route("QuestDiamondCity"));

    [Fact]
    public void TheTunedStationBroadcastsAndTheOthersAreOffAir()
    {
        var radio = WithStations();
        Assert.True(radio.Tune("0A0001:Fallout4.esm"));
        Assert.Equal(RadioRoute.Broadcast, radio.Route("questdiamondcity"));
        Assert.Equal(RadioRoute.OffAir, radio.Route("QuestClassical"));
        Assert.Equal(91.0, radio.TunedFrequency);
    }

    [Fact]
    public void TuningByFrequencyPicksTheNearestStationInsideTheTolerance()
    {
        var radio = WithStations();
        Assert.True(radio.TuneFrequency(99.52));
        Assert.Equal("0A0002:Fallout4.esm", radio.Tuned);
        Assert.False(radio.TuneFrequency(95.0));
        Assert.False(radio.TuneFrequency(double.NaN));
        Assert.Equal("0A0002:Fallout4.esm", radio.Tuned);
    }

    [Fact]
    public void MutingKeepsTheTuningButTakesTheStationOffAir()
    {
        var radio = WithStations();
        radio.Tune("0A0001:Fallout4.esm");
        radio.SetMuted(true);
        Assert.Equal(RadioRoute.OffAir, radio.Route("QuestDiamondCity"));
        radio.SetMuted(false);
        Assert.Equal(RadioRoute.Broadcast, radio.Route("QuestDiamondCity"));
    }

    [Fact]
    public void TurningOffAndClearingRaiseOneChangeEach()
    {
        var radio = WithStations();
        var seen = new List<string?>();
        radio.TunedChanged += seen.Add;
        radio.Tune("0A0001:Fallout4.esm");
        Assert.False(radio.Tune("0a0001:fallout4.esm"));
        Assert.True(radio.Off());
        Assert.False(radio.Off());
        radio.Tune("0A0002:Fallout4.esm");
        radio.Clear();
        Assert.Equal(new string?[] { "0A0001:Fallout4.esm", null, "0A0002:Fallout4.esm", null }, seen);
        Assert.Empty(radio.Stations);
        Assert.Equal(RadioRoute.NotRadio, radio.Route("QuestDiamondCity"));
    }

    [Fact]
    public void AStationWithoutATransmitterOrQuestIsIgnored()
    {
        var radio = new RadioBroadcaster();
        radio.Register(new RadioStationFacts("", "Q", 90));
        radio.Register(new RadioStationFacts("T", " ", 90));
        Assert.Empty(radio.Stations);
    }

    [Fact]
    public void AQuestWithTwoTransmittersKeepsBothUntilReplaced()
    {
        var radio = new RadioBroadcaster();
        var first = new RadioStationFacts("0A0001:Fallout4.esm", "QuestA", 95.0);
        var second = new RadioStationFacts("0A0002:Fallout4.esm", "QuestA", 88.0);
        radio.Register(first);
        radio.Register(second);
        Assert.True(radio.InRange(95.0, _ => null));
        Assert.True(radio.InRange(88.0, _ => null));
        radio.Tune(first.Transmitter);
        Assert.Equal(RadioRoute.Broadcast, radio.Route("QuestA"));
        radio.ReplaceQuest("QuestA", [second]);
        Assert.Null(radio.Tuned);
        Assert.False(radio.InRange(95.0, _ => null));
        Assert.Equal(RadioRoute.OffAir, radio.Route("QuestA"));
    }

    [Fact]
    public void UnregisteringATunedStationTakesItOffAirAndClearsTuning()
    {
        var radio = WithStations();
        radio.Tune("0A0001:Fallout4.esm");
        Assert.True(radio.Unregister("QuestDiamondCity"));
        Assert.False(radio.Unregister("QuestDiamondCity"));
        Assert.Equal(RadioRoute.NotRadio, radio.Route("QuestDiamondCity"));
        Assert.Null(radio.Tuned);
        Assert.Equal(RadioRoute.OffAir, radio.Route("QuestClassical"));
    }

    [Fact]
    public void UnregisteringOneQuestOfASharedTransmitterKeepsTheTransmitterTuned()
    {
        var radio = new RadioBroadcaster();
        radio.Register(new RadioStationFacts("0A0001:Fallout4.esm", "QuestA", 91.0));
        radio.Register(new RadioStationFacts("0A0001:Fallout4.esm", "QuestB", 91.0));
        radio.Tune("0A0001:Fallout4.esm");
        Assert.True(radio.Unregister("QuestA"));
        Assert.Equal("0A0001:Fallout4.esm", radio.Tuned);
        Assert.Equal(RadioRoute.Broadcast, radio.Route("QuestB"));
        Assert.Equal(RadioRoute.NotRadio, radio.Route("QuestA"));
    }

    [Fact]
    public void RouteAt_goes_off_air_beyond_the_record_max_weak_distance()
    {
        var radio = new RadioBroadcaster();
        radio.Register(new RadioStationFacts("0A0001:Fallout4.esm", "QuestDiamondCity", 91.0,
            MinWeakDistance: 100, MaxWeakDistance: 300));
        radio.Tune("0A0001:Fallout4.esm");

        Assert.Equal(RadioRoute.Broadcast, radio.RouteAt("QuestDiamondCity", 200));
        Assert.Equal(0.5, radio.SignalStrength("0A0001:Fallout4.esm", 200));
        Assert.Equal(RadioRoute.OffAir, radio.RouteAt("QuestDiamondCity", 300));
        Assert.Equal(RadioRoute.OffAir, radio.RouteAt("QuestDiamondCity", 500));
        Assert.Equal(RadioRoute.NotRadio, radio.RouteAt("QuestOther", 10));
        Assert.Equal(0.0, radio.SignalStrength("unknown", 0));
        radio.SetMuted(true);
        Assert.Equal(RadioRoute.OffAir, radio.RouteAt("QuestDiamondCity", 0));
    }

    [Fact]
    public void RouteAt_ignores_distance_when_the_record_says_so()
    {
        var radio = new RadioBroadcaster();
        radio.Register(new RadioStationFacts("0A0001:Fallout4.esm", "QuestA", 91.0,
            MinWeakDistance: 100, MaxWeakDistance: 300, IgnoresDistance: true));
        radio.Tune("0A0001:Fallout4.esm");

        Assert.Equal(RadioRoute.Broadcast, radio.RouteAt("QuestA", 100_000));
        Assert.Equal(1.0, radio.SignalStrength("0A0001:Fallout4.esm", 100_000));
    }
}

public sealed class AudioVisualAdoptionTests : HostFixture
{
    private const string Modifier = "000100:Fallout4.esm";
    private const string Radio = "000ABC:Fallout4.esm";

    private sealed class RecordingSink : IAudioVisualService
    {
        public readonly List<string> Calls = new();
        public bool RadioOn;

        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => AudioPlayHandle.Invalid;
        public bool StopSound(AudioPlayHandle handle) => false;
        public bool SetMusicTypeActive(string musicTypeKey, bool active) => true;

        public bool SetRadioStationActive(string radioRefKey, bool active)
        {
            Calls.Add($"radio {radioRefKey} {active}");
            RadioOn = active;
            return true;
        }

        public bool IsRadioStationActive(string radioRefKey) => RadioOn;

        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0)
        {
            Calls.Add($"apply {imodKey} {strength} {crossFadeSeconds}");
            return true;
        }

        public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds)
        {
            Calls.Add($"cross {imodKey} {fadeSeconds}");
            return true;
        }

        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;

        public bool RemoveImageSpaceModifier(string imodKey)
        {
            Calls.Add($"remove {imodKey}");
            return true;
        }

        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0)
        {
            Calls.Add($"removecross {fadeSeconds}");
            return true;
        }

        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => true;
    }

    private (RadicleScriptHost Host, RecordingSink Sink, int[] Legacy) NewRig()
    {
        var imod = TestHosts.Stub("ImageSpaceModifier", null,
            "Function Apply(Float afStrength = 1.0) native",
            "Function ApplyCrossFade(Float afTransitionDuration = 1.0) native",
            "Function Remove() native",
            "Function RemoveCrossFade(Float afTransitionDuration = 1.0) global native");
        var reference = TestHosts.Stub("ObjectReference", null,
            "Function SetRadioOn(Bool abRadioOn) native",
            "Bool Function IsRadioOn() native");
        var user = new ScriptSpec("AvAdoptionUser", "Scriptname AvAdoptionUser\n" +
            "ImageSpaceModifier Property Imod Auto\nObjectReference Property Radio Auto\nBool Property RadioOn Auto\n" +
            "Event OnInit()\n  Imod.Apply(0.5)\n  Radio.SetRadioOn(true)\n  RadioOn = Radio.IsRadioOn()\n" +
            "  Imod.ApplyCrossFade(0.0)\n  Imod.Remove()\n  ImageSpaceModifier.RemoveCrossFade(2.0)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), imod, reference, user));
        var legacy = new int[5];
        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "Apply"), (_, _) => { legacy[0]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), (_, _) => { legacy[1]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "Remove"), (_, _) => { legacy[2]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "RemoveCrossFade"), (_, _) => { legacy[3]++; return PapyrusValue.None; }, NativeTargetKind.Static);
        host.TryRegisterNative(new NativeId("ObjectReference", "SetRadioOn"), (_, _) => { legacy[4]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        host.TryRegisterNative(new NativeId("ObjectReference", "IsRadioOn"), (_, _) => PapyrusValue.FromBool(false), NativeTargetKind.EngineObject);
        var sink = new RecordingSink();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(sink), new UiMenuService());
        CoreServiceAdoption.Enable(host, services);
        return (host, sink, legacy);
    }

    [Fact]
    public void AdoptedImageSpaceAndRadioNativesReachTheSinkThroughTheService()
    {
        var (host, sink, legacy) = NewRig();
        var instance = host.Attach("AvAdoptionUser", new Dictionary<string, PapyrusValue>
        {
            ["Imod"] = PapyrusValue.FromObject(new EngineObjectReference(Modifier)),
            ["Radio"] = PapyrusValue.FromObject(new EngineObjectReference(Radio)),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.Equal([$"apply {Modifier} {0.5} {0.0}", $"radio {Radio} True", $"cross {Modifier} {0.0}", "remove " + Modifier, $"removecross {2.0}"], sink.Calls);
        Assert.True(host.TryReadScalarProperty(instance, "RadioOn", out var on));
        Assert.Equal(true, on);
        Assert.Equal([0, 0, 0, 0, 0], legacy);
    }

    [Fact]
    public void OnlyNativesWhoseGeneratedAdapterMatchesLegacyAreAdopted()
    {
        foreach (var native in new[]
        {
            new NativeId("Game", "FadeOutGame"), new NativeId("MusicType", "Add"), new NativeId("MusicType", "Remove"),
            new NativeId("Sound", "Play"),
            new NativeId("ImageSpaceModifier", "Remove"), new NativeId("ObjectReference", "SetRadioOn"),
            new NativeId("ObjectReference", "IsRadioOn"),
            new NativeId("ImageSpaceModifier", "Apply"), new NativeId("ImageSpaceModifier", "RemoveCrossFade"),
            new NativeId("ImageSpaceModifier", "ApplyCrossFade"), new NativeId("ImageSpaceModifier", "PopTo"),
            new NativeId("Sound", "StopInstance"),
        })
            Assert.Contains(native, CoreServiceNativeAdapters.Adopted);
    }
}

public sealed class ChargenNativeAdaptersTests : HostFixture
{
    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body, List<string> done)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Game", null, "Function SetInCharGen(bool abDisableSaving, bool abDisableWaiting, bool abShowControlsDisabledMessage) native global", "Function PlayBink(string asFileName, bool abInterruptible = false, bool abMuteAudio = true, bool abMuteMusic = true, bool abLetterbox = true, bool abIsNewGameBink = false) native global"),
            TestHosts.Stub("Utility", null, "Function Wait(float afSeconds) native global"),
            TestHosts.Stub("InputEnableLayer", null, "InputEnableLayer Function Create() native global", "Function DisablePlayerControls(bool abMovement = true) native"),
            TestHosts.Stub("ObjectReference", null, "Function MoveTo(ObjectReference akTarget, float afXOffset = 0.0, float afYOffset = 0.0, float afZOffset = 0.0, bool abMatchRotation = true) native"),
            TestHosts.Stub("Sound", null, "int Function Play(ObjectReference akSource) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Mover() global native", "ObjectReference Function Companion() global native", "ObjectReference Function Marker() global native", "Sound Function Cue() global native", "Function Done(string asWhat) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Mover"), _ => PapyrusValue.FromObject(new EngineObjectReference("000014:Fallout4.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Companion"), _ => PapyrusValue.FromObject(new EngineObjectReference("0001D162:Fallout4.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Marker"), _ => PapyrusValue.FromObject(new EngineObjectReference("0A7D33:Fallout4.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Cue"), _ => PapyrusValue.FromObject(new EngineObjectReference("01D4EC:Fallout4.esm") { ScriptType = "Sound" }));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { done.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate() => TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetInCharGenExitRaisesInactiveEvent(HostKind kind)
    {
        var done = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, "Game.SetInCharGen(true, true, false)\n  Game.SetInCharGen(false, false, false)", done);
        var adapters = new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } });
        var changes = new List<bool>();
        adapters.CharGenChanged += changes.Add;
        adapters.Bind();

        Assert.True(Run(host).Completed);
        Assert.False(adapters.InCharGen);
        Assert.Equal(new[] { true, false }, changes);
    }

    [Fact]
    public void AGameTimeWaitEndsOnceTheGameClockPassesItsHours()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate, "", new List<string>());
        var adapters = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { });
        var clock = new FixedHours { TotalHours = 10 };
        adapters.GameHours = clock;
        adapters.BeginGameTimeWait(2);
        clock.TotalHours = 11.5;
        adapters.Tick(60);
        Assert.Equal(1, adapters.PendingGameTimeWaits);
        clock.TotalHours = 12;
        adapters.Tick(0);
        Assert.Equal(0, adapters.PendingGameTimeWaits);
    }

    [Fact]
    public void OnlyDroppingScriptWaitsForgetsThemAndItCanBeUndone()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate, "", new List<string>());
        var adapters = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { });
        adapters.GameHours = new FixedHours { TotalHours = 10 };
        adapters.BeginUtilityWait(5);
        adapters.BeginGameTimeWait(2);
        adapters.Clear();
        Assert.Equal(1, adapters.PendingWaits);
        Assert.Equal(1, adapters.PendingGameTimeWaits);

        var restore = adapters.DropScriptWaits();
        Assert.Equal(0, adapters.PendingWaits);
        Assert.Equal(0, adapters.PendingGameTimeWaits);

        adapters.BeginUtilityWait(1);
        adapters.BeginUtilityWait(1);
        restore();
        Assert.Equal(1, adapters.PendingWaits);
        Assert.Equal(1, adapters.PendingGameTimeWaits);

        adapters.Notify3DLoaded("000330C9:Fallout4.esm");
        var restoreLoaded = adapters.CaptureLoaded3D();
        adapters.Clear();
        Assert.Equal(0, adapters.Loaded3DReferences);
        restoreLoaded();
        Assert.Equal(1, adapters.Loaded3DReferences);
    }

    private sealed class FixedHours : IGameHourSource
    {
        public double? TotalHours { get; set; }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayBinkDispatchesArgumentsAndWaitsForCompletion(HostKind kind)
    {
        var done = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, "Game.PlayBink(\"Intro.bk2\", true, false, true, false, true)\n  Probe.Done(\"finished\")", done);
        var adapters = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { });
        BinkPlaybackRequest? captured = null;
        Action? complete = null;
        adapters.PlayBink = (request, callback) => { captured = request; complete = callback; return true; };
        adapters.Bind();

        Assert.Equal(VmStopReason.Waiting, Run(host).Reason);
        Assert.Equal(new BinkPlaybackRequest("Intro.bk2", true, false, true, false, true), captured);
        Assert.Empty(done);
        complete!();
        complete();
        Assert.Equal(1, adapters.Tick(0));
        host.RunStep(32);
        Assert.Equal(new[] { "finished" }, done);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheOpeningCallsRunRaiseTheChargenHookAndWaitForTheirSeconds(HostKind kind)
    {
        var done = new List<string>();
        var logged = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, "Game.SetInCharGen(true, true, false)\n  InputEnableLayer layer = InputEnableLayer.Create()\n  Game.PlayBink(\"Intro.bk2\", true, true, true, true, true)\n  Utility.Wait(0.5)\n  Probe.Done(\"after wait\")", done);
        var adapters = new ChargenNativeAdapters(host, gate, (_, _, _) => false, logged.Add);
        var hooked = new List<bool>();
        adapters.CharGenChanged += hooked.Add;
        var report = adapters.Bind();

        var result = Run(host);

        Assert.Equal(7, report.Unbound);
        Assert.Equal(VmStopReason.Waiting, result.Reason);
        Assert.True(adapters.InCharGen);
        Assert.Equal(new[] { true }, hooked);
        Assert.Contains(logged, line => line.StartsWith("Game.PlayBink"));
        Assert.Equal(0, adapters.Tick(0.3));
        host.RunStep(32);
        Assert.Empty(done);
        Assert.Equal(1, adapters.Tick(0.3));
        host.RunStep(32);
        Assert.Equal(new[] { "after wait" }, done);
        Assert.Equal(0, adapters.PendingWaits);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MoveToHandlesPlayerAndNonPlayerMoversAndLogsUnavailableTargetsWithoutAborting(HostKind kind)
    {
        var done = new List<string>();
        var gate = Gate();
        var moves = new List<(string Mover, string Target, double[] Offsets)>();
        var host = Host(kind, gate, "Probe.Mover().MoveTo(Probe.Marker(), 1.0, 2.0, 3.0, true)\n  Probe.Companion().MoveTo(Probe.Mover(), 4.0, 5.0, 6.0, false)\n  Probe.Done(\"moved\")", done);
        new ChargenNativeAdapters(host, gate, (mover, target, offsets) => { moves.Add((mover, target, offsets)); return true; }, _ => { }).Bind();

        Assert.True(Run(host).Completed);
        Assert.Equal(2, moves.Count);
        Assert.Equal(("000014:Fallout4.esm", "0A7D33:Fallout4.esm"), (moves[0].Mover, moves[0].Target));
        Assert.Equal(new[] { 1.0, 2.0, 3.0 }, moves[0].Offsets);
        Assert.Equal(("0001D162:Fallout4.esm", "000014:Fallout4.esm"), (moves[1].Mover, moves[1].Target));
        Assert.Equal(new[] { 4.0, 5.0, 6.0 }, moves[1].Offsets);
        Assert.Equal(new[] { "moved" }, done);

        var logged = new List<string>();
        var unavailableDone = new List<string>();
        var unavailable = Host(kind, gate, "Probe.Companion().MoveTo(Probe.Marker(), 0.0, 0.0, 0.0, true)\n  Probe.Done(\"continued\")", unavailableDone);
        new ChargenNativeAdapters(unavailable, gate, (_, _, _) => false, logged.Add).Bind();
        Assert.True(Run(unavailable).Completed);
        Assert.Equal(new[] { "continued" }, unavailableDone);
        Assert.Contains(logged, line => line.Contains("0001D162:Fallout4.esm") && line.Contains("0A7D33:Fallout4.esm"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SoundPlayDelegatesToHostAudioCallbackAndDefaultsCleanly(HostKind kind)
    {
        var done = new List<string>();
        var played = new List<(string SoundKey, string? SourceKey)>();
        var gate = Gate();
        var host = Host(kind, gate, "int id = Probe.Cue().Play(Probe.Mover())\n  if id == 42\n    Probe.Done(\"played\")\n  endif", done);
        new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { }, playSound: (soundKey, sourceKey) =>
        {
            played.Add((soundKey, sourceKey));
            return 42;
        }).Bind();

        Assert.True(Run(host).Completed);
        var call = Assert.Single(played);
        Assert.Equal(("01D4EC:Fallout4.esm", "000014:Fallout4.esm"), call);
        Assert.Equal(new[] { "played" }, done);

        var silentDone = new List<string>();
        var silentHost = Host(kind, gate, "int id = Probe.Cue().Play(Probe.Mover())\n  if id == 0\n    Probe.Done(\"silent\")\n  endif", silentDone);
        new ChargenNativeAdapters(silentHost, gate, (_, _, _) => false, _ => { }).Bind();
        Assert.True(Run(silentHost).Completed);
        Assert.Equal(new[] { "silent" }, silentDone);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TranslationAndLoadQueriesResolveQuestAlias(HostKind kind)
    {
        const string quest = "000123:Test.esm";
        const string target = "000124:Test.esm";
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null, "bool Function Is3DLoaded() native", "bool Function WaitFor3DLoad() native", "Function TranslateTo(float x, float y, float z, float rx, float ry, float rz, float speed, float rotationSpeed = 0.0) native", "Function StopTranslation() native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Target() global native"),
            new ScriptSpec("AliasMotion", "Scriptname AliasMotion\nFunction Run()\n  Probe.Target().Is3DLoaded()\n  Probe.Target().WaitFor3DLoad()\n  Probe.Target().TranslateTo(1.0, 2.0, 3.0, 0.0, 0.0, 0.0, 10.0, 0.0)\n  Probe.Target().StopTranslation()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Target"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 1)) { ScriptType = "ObjectReference" }));
        var calls = new List<string>();
        new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { },
            is3DLoaded: key => { calls.Add($"loaded {key}"); return true; },
            translateTo: (key, x, y, z, rx, ry, rz, speed, rotation) => { calls.Add($"translate {key}"); return true; },
            stopTranslation: key => calls.Add($"stop {key}"),
            resolveAlias: (key, id) => key == quest && id == 1 ? target : null).Bind();
        var instance = host.Attach("AliasMotion");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, instance.Failure);
        Assert.Equal(new[] { $"loaded {target}", $"loaded {target}", $"translate {target}", $"stop {target}" }, calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void OpeningAudioAndIdleResolveQuestAliasesBeforeCallingHosts(HostKind kind)
    {
        const string quest = "000123:Test.esm";
        const string actor = "000124:Test.esm";
        const string target = "000125:Test.esm";
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Actor", "ObjectReference", "bool Function PlayIdleWithTarget(ObjectReference idle, ObjectReference target) native"),
            TestHosts.Stub("Sound", null, "int Function Play(ObjectReference source) native"),
            TestHosts.Stub("Probe", null, "Actor Function Spouse() global native", "ObjectReference Function Target() global native", "ObjectReference Function Idle() global native", "Sound Function Cue() global native"),
            new ScriptSpec("AliasOpening", "Scriptname AliasOpening\nFunction Run()\n  Probe.Spouse().PlayIdleWithTarget(Probe.Idle(), Probe.Target())\n  Probe.Cue().Play(Probe.Target())\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Spouse"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 1)) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Target"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 2)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Idle"), _ => PapyrusValue.FromObject(new EngineObjectReference("000126:Test.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Cue"), _ => PapyrusValue.FromObject(new EngineObjectReference("000127:Test.esm") { ScriptType = "Sound" }));
        var calls = new List<string>();
        new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { },
            playSound: (sound, source) => { calls.Add($"sound {sound} {source}"); return 1; },
            playIdleWithTarget: (who, idle, where) => { calls.Add($"idle {who} {idle} {where}"); return true; },
            resolveAlias: (key, id) => key == quest ? id switch { 1 => actor, 2 => target, _ => null } : null).Bind();
        var instance = host.Attach("AliasOpening");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"idle {actor} 000126:Test.esm {target}", $"sound 000127:Test.esm {target}" }, calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayIdleHandsTheActorAndIdleToTheAnimationHostAndAnswersItsResult(HostKind kind)
    {
        var played = new List<(string Actor, string Idle)>();
        var done = RunPlayIdle(kind, "Probe.IdleForm()", (actor, idle) => { played.Add((actor, idle)); return true; }, out _);

        Assert.Equal(new[] { "played" }, done);
        Assert.Equal(new[] { ("0001D162:Fallout4.esm", "0A7D40:Fallout4.esm") }, played);

        Assert.Equal(new[] { "not played" }, RunPlayIdle(kind, "Probe.IdleForm()", (_, _) => false, out _));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlayIdleAnswersFalseAndSaysWhyWithoutAHostOrAnIdle(HostKind kind)
    {
        Assert.Equal(new[] { "not played" }, RunPlayIdle(kind, "Probe.IdleForm()", null, out var silent));
        Assert.Contains(silent, line => line.Contains("no animation host configured") && line.Contains("0A7D40:Fallout4.esm"));

        var calls = 0;
        Assert.Equal(new[] { "not played" }, RunPlayIdle(kind, "None", (_, _) => { calls++; return true; }, out var empty));
        Assert.Equal(0, calls);
        Assert.Contains(empty, line => line.Contains("no idle was given"));
    }

    private List<string> RunPlayIdle(HostKind kind, string idle, Func<string, string, bool>? playIdle, out List<string> logged)
    {
        var done = new List<string>();
        var lines = logged = new List<string>();
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Actor", null, "bool Function PlayIdle(Form akIdle) native"),
            TestHosts.Stub("Probe", null, "Actor Function Companion() global native", "Form Function IdleForm() global native", "Function Done(string asWhat) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" +
                $"  Actor companion = Probe.Companion()\n  if companion.PlayIdle({idle})\n    Probe.Done(\"played\")\n  else\n    Probe.Done(\"not played\")\n  endif\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Companion"), _ => PapyrusValue.FromObject(new EngineObjectReference("0001D162:Fallout4.esm") { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "IdleForm"), _ => PapyrusValue.FromObject(new EngineObjectReference("0A7D40:Fallout4.esm") { ScriptType = "Form" }));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { done.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        new ChargenNativeAdapters(host, gate, (_, _, _) => false, lines.Add, playIdle: playIdle).Bind();

        Assert.True(Run(host).Completed);
        return done;
    }

    [Fact]
    public void MirrorCharGenAndSpecialMenuRoundTripThroughMainframeToPapyrus()
    {
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (NativeWait.Key, "ENGINE_POLICY"),
            (LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"),
            (ActorValueNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var gameSpec = TestHosts.Stub("Game", null,
            "Function SetInCharGen(bool abDisableSaving, bool abDisableWaiting, bool abShowControlsDisabledMessage) native global",
            "Function ShowSPECIALMenu() native global",
            "Function ShowRaceMenu(ScriptObject akMenuTarget = None, int uiMode = 0, ScriptObject akMenuSpouseFemale = None, ScriptObject akMenuSpouseMale = None, ScriptObject akVendor = None) native global");
        var objSpec = TestHosts.Stub("ScriptObject", null,
            "Function RegisterForMenuOpenCloseEvent(String asMenuName) native",
            "Function UnregisterForMenuOpenCloseEvent(String asMenuName) native");
        var refSpec = TestHosts.Stub("ObjectReference", null,
            "Function MoveTo(ObjectReference akTarget, float afXOffset = 0.0, float afYOffset = 0.0, float afZOffset = 0.0, bool abMatchRotation = true) native",
            "Float Function GetValue(ScriptObject akAV) native",
            "Function SetValue(ScriptObject akAV, float afValue) native",
            "Function ModValue(ScriptObject akAV, float afValue) native");
        var probeSpec = TestHosts.Stub("Probe", null,
            "ObjectReference Function Player() global native",
            "ScriptObject Function StrengthAv() global native");
        var questSpec = new ScriptSpec("OpeningQuest",
            "Scriptname OpeningQuest extends ScriptObject\n" +
            "Int Property Stage Auto\n" +
            "Float Property ReadStrength Auto\n" +
            "Function StartCharGen()\n" +
            "  RegisterForMenuOpenCloseEvent(\"LooksMenu\")\n" +
            "  Game.SetInCharGen(True, True, False)\n" +
            "EndFunction\n" +
            "Function StartMirror()\n" +
            "  Game.ShowRaceMenu()\n" +
            "EndFunction\n" +
            "Function StartSpecial()\n" +
            "  RegisterForMenuOpenCloseEvent(\"SPECIALMenu\")\n" +
            "  Game.ShowSPECIALMenu()\n" +
            "EndFunction\n" +
            "Event OnMenuOpenCloseEvent(String asMenuName, Bool abOpening)\n" +
            "  If asMenuName == \"LooksMenu\" && !abOpening\n" +
            "    Stage = 10\n" +
            "  ElseIf asMenuName == \"SPECIALMenu\" && !abOpening\n" +
            "    ReadStrength = Probe.Player().GetValue(Probe.StrengthAv())\n" +
            "    Stage = 20\n" +
            "  EndIf\n" +
            "EndEvent\n");

        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, objSpec, refSpec, probeSpec, questSpec));
        host.RegisterNative(new NativeId("Probe", "Player"), _ => PapyrusValue.FromObject(new EngineObjectReference("000014:Fallout4.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "StrengthAv"), _ => PapyrusValue.FromObject(new EngineObjectReference("Strength") { ScriptType = "ActorValue" }));

        var registrations = new EventRegistrations();
        var overlay = new ActorValueOverlay();
        Action<CharGenResult>? finishCharGen = null;
        Action<SpecialAllocationResult>? finishSpecial = null;
        string? specialInitialName = null;
        ChargenNativeAdapters? chargen = null;
        var looks = new LooksMenuNativeAdapters(host, gate, registrations, (_, closed) =>
        {
            finishCharGen = result =>
            {
                chargen!.RecordCharGenResult(result);
                closed();
            };
            return true;
        });
        Assert.Equal(5, looks.Bind().Bound);
        new ActorValueNativeAdapters(host, gate, overlay).Bind();

        chargen = new ChargenNativeAdapters(
            host,
            gate,
            (_, _, _) => true,
            _ => { },
            looks.EnqueueMenuEvent,
            overlay.Set,
            () => "000014:Fallout4.esm")
        {
            OpenCharGen = done => { finishCharGen = done; return true; },
            OpenSpecialMenu = (name, done) => { specialInitialName = name; finishSpecial = done; return true; },
        };
        Assert.Equal(7, chargen.Bind().Unbound);

        var quest = host.Attach("OpeningQuest");
        Assert.True(host.Initialize(quest).Completed, quest.Failure);

        Assert.True(host.RunEvent(quest, "StartCharGen").Completed, quest.Failure);
        Assert.True(chargen.InCharGen);
        Assert.False(chargen.IsCharGenOpen);
        Assert.False(looks.IsOpen);
        Assert.Null(finishCharGen);

        Assert.True(host.RunEvent(quest, "StartMirror").Completed, quest.Failure);
        Assert.True(looks.IsOpen);
        Assert.NotNull(finishCharGen);
        Assert.Equal(1, looks.Drain());

        finishCharGen!(new CharGenResult("female", "Nora", "preset_classic", true));
        Assert.False(chargen.InCharGen);
        Assert.False(looks.IsOpen);
        Assert.Equal(1, looks.Drain());
        Assert.True(host.TryReadScalarProperty(quest, "Stage", out var stageAfterMirror));
        Assert.Equal(10, stageAfterMirror);

        var specialRun = host.RunEvent(quest, "StartSpecial");
        Assert.Equal(VmStopReason.Waiting, specialRun.Reason);
        Assert.True(chargen.IsSpecialMenuOpen);
        Assert.Equal("Nora", specialInitialName);
        Assert.NotNull(finishSpecial);
        Assert.Equal(1, looks.Drain());

        var stats = new Dictionary<string, int>
        {
            ["Strength"] = 6, ["Perception"] = 5, ["Endurance"] = 5, ["Charisma"] = 3,
            ["Intelligence"] = 3, ["Agility"] = 4, ["Luck"] = 2,
        };
        finishSpecial!(new SpecialAllocationResult(stats, "Vault Dweller", true));
        Assert.False(chargen.IsSpecialMenuOpen);
        Assert.Equal(1, chargen.Tick(0.016));
        host.RunStep(1000);
        Assert.Equal("Vault Dweller", chargen.LastCharGenResult!.PlayerName);
        Assert.All(stats, pair => Assert.Equal((double)pair.Value, overlay.BaseOf("000014:Fallout4.esm", pair.Key)));
        Assert.Equal(1, looks.Drain());
        Assert.True(host.TryReadScalarProperty(quest, "Stage", out var stageAfterSpecial));
        Assert.Equal(20, stageAfterSpecial);
        Assert.True(host.TryReadScalarProperty(quest, "ReadStrength", out var strength));
        Assert.Equal(6.0f, Convert.ToSingle(strength));
        Assert.Equal(2.0, overlay.Get("000014:Fallout4.esm", "Luck"));
    }

    [Fact]
    public void ShowSpecialMenuWithoutUiQueuesOpenAndCloseAndClearIgnoresStaleCallbacks()
    {
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (NativeWait.Key, "ENGINE_POLICY"),
            (LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"));
        var gameSpec = TestHosts.Stub("Game", null,
            "Function SetInCharGen(bool abDisableSaving, bool abDisableWaiting, bool abShowControlsDisabledMessage) native global",
            "Function ShowSPECIALMenu() native global");
        var objSpec = TestHosts.Stub("ScriptObject", null,
            "Function RegisterForMenuOpenCloseEvent(String asMenuName) native",
            "Function UnregisterForMenuOpenCloseEvent(String asMenuName) native");
        var callerSpec = new ScriptSpec("SpecialCaller",
            "Scriptname SpecialCaller extends ScriptObject\n" +
            "Bool Property Closed Auto\n" +
            "Function Run()\n" +
            "  RegisterForMenuOpenCloseEvent(\"specialmenu\")\n" +
            "  Game.ShowSPECIALMenu()\n" +
            "EndFunction\n" +
            "Event OnMenuOpenCloseEvent(String asMenuName, Bool abOpening)\n" +
            "  If asMenuName == \"SPECIALMenu\" && !abOpening\n" +
            "    Closed = True\n" +
            "  EndIf\n" +
            "EndEvent\n");

        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, objSpec, callerSpec));
        var registrations = new EventRegistrations();
        var looks = new LooksMenuNativeAdapters(host, gate, registrations, (_, _) => false);
        looks.Bind();
        var chargen = new ChargenNativeAdapters(host, gate, (_, _, _) => true, _ => { }, looks.EnqueueMenuEvent);
        chargen.Bind();

        var caller = host.Attach("SpecialCaller");
        Assert.True(host.Initialize(caller).Completed, caller.Failure);
        Assert.True(host.RunEvent(caller, "Run").Completed, caller.Failure);

        Assert.False(chargen.IsSpecialMenuOpen);
        Assert.Equal(2, looks.Drain());
        Assert.True(host.TryReadScalarProperty(caller, "Closed", out var closed) && Equals(closed, true));

        Action<SpecialAllocationResult>? staleCallback = null;
        chargen.OpenSpecialMenu = (_, done) => { staleCallback = done; return true; };
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(caller, "Run").Reason);
        Assert.True(chargen.IsSpecialMenuOpen);
        chargen.Clear();
        Assert.False(chargen.IsSpecialMenuOpen);
        staleCallback!(new SpecialAllocationResult(new Dictionary<string, int> { ["Strength"] = 9 }, "Nate", true));
        Assert.Null(chargen.LastSpecialResult);
    }

    [Fact]
    public void AUiThatThrowsLeavesTheMenusShutAndTheScriptRunning()
    {
        var done = new List<string>();
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var gameSpec = TestHosts.Stub("Game", null,
            "Function SetInCharGen(bool abDisableSaving, bool abDisableWaiting, bool abShowControlsDisabledMessage) native global",
            "Function ShowSPECIALMenu() native global");
        var probeSpec = TestHosts.Stub("Probe", null, "Function Done(string asWhat) global native");
        var callerSpec = new ScriptSpec("ThrowingCaller",
            "Scriptname ThrowingCaller\n" +
            "Function Run()\n" +
            "  Game.SetInCharGen(True, True, False)\n" +
            "  Game.ShowSPECIALMenu()\n" +
            "  Probe.Done(\"both\")\n" +
            "EndFunction\n");
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, probeSpec, callerSpec));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { done.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        var logged = new List<string>();
        var chargen = new ChargenNativeAdapters(host, gate, (_, _, _) => true, logged.Add, (_, _) => { })
        {
            OpenCharGen = _ => throw new InvalidOperationException("no ui"),
            OpenSpecialMenu = (_, _) => throw new InvalidOperationException("no ui"),
        };
        chargen.Bind();

        var caller = host.Attach("ThrowingCaller");
        Assert.True(host.Initialize(caller).Completed, caller.Failure);
        Assert.True(host.RunEvent(caller, "Run").Completed, caller.Failure);
        Assert.False(chargen.RequestCharGen());

        Assert.False(chargen.IsCharGenOpen);
        Assert.False(chargen.IsSpecialMenuOpen);
        Assert.NotNull(chargen.LastCharGenResult);
        Assert.False(chargen.LastCharGenResult!.Confirmed);
        Assert.Equal(string.Empty, chargen.LastCharGenResult.PlayerName);
        Assert.NotNull(chargen.LastSpecialResult);
        Assert.False(chargen.LastSpecialResult!.Confirmed);
        Assert.Equal(new[] { "both" }, done);
        Assert.Contains(logged, line => line.StartsWith("Game.SetInCharGen: the character generation menu failed to open"));
        Assert.Contains(logged, line => line.StartsWith("Game.ShowSPECIALMenu: the SPECIAL menu failed to open"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SoundCategorySnapshotPushAndRemoveBindAndComplete(HostKind kind)
    {
        var done = new List<string>();
        var logged = new List<string>();
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("SoundCategorySnapshot", null,
                "Function Push(float afTransitionSeconds = 0.0) native",
                "Function Remove() native"),
            TestHosts.Stub("Probe", null,
                "SoundCategorySnapshot Function Snap() global native",
                "Function Done(string asWhat) global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Function Run()\n" +
                "  SoundCategorySnapshot snap = Probe.Snap()\n" +
                "  snap.Push(1.0)\n" +
                "  snap.Remove()\n" +
                "  Probe.Done(\"snapshot\")\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Snap"), _ => PapyrusValue.FromObject(new EngineObjectReference("01D4ED:Fallout4.esm") { ScriptType = "SoundCategorySnapshot" }));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { done.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        var report = new ChargenNativeAdapters(host, gate, (_, _, _) => false, logged.Add).Bind();

        Assert.Equal(7, report.Unbound);
        Assert.True(Run(host).Completed);
        Assert.Equal(new[] { "snapshot" }, done);
        Assert.Contains(logged, line => line.StartsWith("SoundCategorySnapshot.Push"));
        Assert.Contains(logged, line => line.StartsWith("SoundCategorySnapshot.Remove"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetCharGenHudModeTracksModeRaisesEventsAndResetsOnClear(HostKind kind)
    {
        var done = new List<string>();
        var logged = new List<string>();
        var modes = new List<int>();
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Game", null, "Function SetCharGenHUDMode(int aiMode) native global"),
            TestHosts.Stub("Probe", null, "Function Done(string asWhat) global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Function Run()\n" +
                "  Game.SetCharGenHUDMode(1)\n" +
                "  Probe.Done(\"hud\")\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { done.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        var adapters = new ChargenNativeAdapters(host, gate, (_, _, _) => false, logged.Add);
        adapters.CharGenHudModeChanged += modes.Add;
        var report = adapters.Bind();

        Assert.Equal(7, report.Unbound);
        Assert.True(Run(host).Completed);
        Assert.Equal(1, adapters.CharGenHudMode);
        Assert.Equal(new[] { 1 }, modes);
        Assert.Equal(new[] { "hud" }, done);

        adapters.Clear();
        Assert.Equal(0, adapters.CharGenHudMode);
        Assert.Equal(new[] { 1, 0 }, modes);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void InputEnableLayerCreateUsesCustomLayerAllocatorWhenProvided(HostKind kind)
    {
        var seen = new List<string>();
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("InputEnableLayer", null,
                "InputEnableLayer Function Create() native global",
                "Function DisablePlayerControls(bool abMovement = true) native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Function Run()\n" +
                "  InputEnableLayer first = InputEnableLayer.Create()\n" +
                "  first.DisablePlayerControls(true)\n" +
                "  InputEnableLayer second = InputEnableLayer.Create()\n" +
                "  second.DisablePlayerControls(true)\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("InputEnableLayer", "DisablePlayerControls"), (receiver, _) =>
        {
            if (receiver.Reference is EngineObjectReference obj) seen.Add(obj.Identity);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        var counter = 10;
        var adapters = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { }, createLayerId: () => $"InputEnableLayer:{++counter}");
        adapters.Bind(new HashSet<NativeId> { new("InputEnableLayer", "DisablePlayerControls") });

        Assert.True(Run(host).Completed);
        Assert.Equal(new[] { "InputEnableLayer:11", "InputEnableLayer:12" }, seen);
    }

    [Fact]
    public void CellLifecycleTransitionEmitsStrictDeterministicOrder()
    {
        var log = new List<string>();
        var gate = TestHosts.Gate(
            (OpenCommonwealth.Services.Papyrus.Events.ReferenceLifecycle.LifecycleKey, "ENGINE_POLICY"),
            (OpenCommonwealth.Services.Papyrus.Events.ReferenceLifecycle.UnloadedKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Probe", null, "Function Record(string asTag) global native"),
            new ScriptSpec("CellObserver",
                "Scriptname CellObserver\n" +
                "String Property Tag Auto\n" +
                "Event OnCellDetach()\n" +
                "  Probe.Record(Tag + \":OnCellDetach\")\n" +
                "EndEvent\n" +
                "Event OnUnload()\n" +
                "  Probe.Record(Tag + \":OnUnload\")\n" +
                "EndEvent\n" +
                "Event OnCellLoad()\n" +
                "  Probe.Record(Tag + \":OnCellLoad\")\n" +
                "EndEvent\n" +
                "Event OnCellAttach()\n" +
                "  Probe.Record(Tag + \":OnCellAttach\")\n" +
                "EndEvent\n" +
                "Event OnLoad()\n" +
                "  Probe.Record(Tag + \":OnLoad\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Record"), arguments => { log.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        var session = new GameSession(host, gate);
        var oldA = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference("000100:A.esm", "000101:A.esm");
        var oldB = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference("000100:A.esm", "000102:A.esm");
        var newA = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference("000200:A.esm", "000201:A.esm");
        var instOldA = host.Attach("CellObserver", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString("oldA") }, oldA);
        var instOldB = host.Attach("CellObserver", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString("oldB") }, oldB);
        var instNewA = host.Attach("CellObserver", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString("newA") }, newA);
        Assert.True(host.Initialize(instOldA).Completed);
        Assert.True(host.Initialize(instOldB).Completed);
        Assert.True(host.Initialize(instNewA).Completed);
        session.Events.Register(oldA, instOldA);
        session.Events.Register(oldB, instOldB);
        session.Events.Register(newA, instNewA);

        var outcomes = session.Lifecycle.TransitionCell(new[] { oldB, oldA }, new[] { newA });

        Assert.All(outcomes, outcome => Assert.True(outcome.Delivered));
        Assert.Equal(new[]
        {
            "oldA:OnCellDetach",
            "oldB:OnCellDetach",
            "oldA:OnUnload",
            "oldB:OnUnload",
            "newA:OnCellLoad",
            "newA:OnCellAttach",
            "newA:OnLoad",
        }, log);
    }

    [Fact]
    public void WaitFor3DLoadSuspendsUntilNotify3DLoadedThenRunsActions()
    {
        var loadedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var steps = new List<string>();
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (NativeWait.Key, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null,
                "bool Function Is3DLoaded() native",
                "bool Function WaitFor3DLoad() native",
                "Function TranslateTo(float afX, float afY, float afZ, float afAngleX, float afAngleY, float afAngleZ, float afSpeed, float afMaxRotationSpeed = 0.0) native",
                "Function MoveTo(ObjectReference akTarget, float afXOffset = 0.0, float afYOffset = 0.0, float afZOffset = 0.0, bool abMatchRotation = true) native"),
            TestHosts.Stub("Probe", null, "Function Record(string asTag) global native"),
            new ScriptSpec("LoadGateCaller",
                "Scriptname LoadGateCaller\n" +
                "ObjectReference Property TargetRef Auto\n" +
                "ObjectReference Property MarkerRef Auto\n" +
                "Function Run()\n" +
                "  If TargetRef.Is3DLoaded()\n" +
                "    Probe.Record(\"early-loaded\")\n" +
                "  Else\n" +
                "    Probe.Record(\"not-loaded\")\n" +
                "  EndIf\n" +
                "  If TargetRef.WaitFor3DLoad()\n" +
                "    Probe.Record(\"woke-loaded\")\n" +
                "    TargetRef.TranslateTo(1.0, 2.0, 3.0, 0.0, 0.0, 0.0, 10.0, 0.0)\n" +
                "    TargetRef.MoveTo(MarkerRef, 0.0, 0.0, 0.0, True)\n" +
                "  Else\n" +
                "    Probe.Record(\"woke-timeout\")\n" +
                "  EndIf\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Record"), arguments => { steps.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        var chargen = new ChargenNativeAdapters(
            host,
            gate,
            (mover, target, _) => { steps.Add($"move:{mover}->{target}"); return true; },
            _ => { },
            is3DLoaded: refKey => loadedRefs.Contains(refKey),
            translateTo: (refKey, _, _, _, _, _, _, _, _) => { steps.Add($"translate:{refKey}"); return true; });
        chargen.Bind();

        var caller = host.Attach("LoadGateCaller", new Dictionary<string, PapyrusValue>
        {
            ["TargetRef"] = PapyrusValue.FromObject(new EngineObjectReference("000330C9:Fallout4.esm") { ScriptType = "ObjectReference" }),
            ["MarkerRef"] = PapyrusValue.FromObject(new EngineObjectReference("0001A270:Fallout4.esm") { ScriptType = "ObjectReference" }),
        });
        Assert.True(host.Initialize(caller).Completed, caller.Failure);

        var run = host.RunEvent(caller, "Run");
        Assert.Equal(VmStopReason.Waiting, run.Reason);
        Assert.Equal(1, chargen.Pending3DLoadWaits);
        Assert.Equal(new[] { "not-loaded" }, steps);

        Assert.Equal(0, chargen.Notify3DLoaded("000330C9:Fallout4.esm"));
        Assert.Equal(0, chargen.Tick(0.1));
        Assert.Equal(1, chargen.Pending3DLoadWaits);
        Assert.Equal(new[] { "not-loaded" }, steps);

        loadedRefs.Add("000330C9:Fallout4.esm");
        Assert.Equal(1, chargen.Notify3DLoaded("000330C9:Fallout4.esm"));
        Assert.Equal(0, chargen.Pending3DLoadWaits);
        host.RunStep(10_000);

        Assert.Equal(new[]
        {
            "not-loaded",
            "woke-loaded",
            "translate:000330C9:Fallout4.esm",
            "move:000330C9:Fallout4.esm->0001A270:Fallout4.esm",
        }, steps);

        steps.Clear();
        chargen.Notify3DUnloaded("000330C9:Fallout4.esm");
        loadedRefs.Remove("000330C9:Fallout4.esm");
        chargen.Wait3DLoadTimeoutSeconds = 0.5;
        var timedOut = host.RunEvent(caller, "Run");
        Assert.Equal(VmStopReason.Waiting, timedOut.Reason);
        Assert.Equal(1, chargen.Tick(1.0));
        host.RunStep(10_000);
        Assert.Equal(new[] { "not-loaded", "woke-timeout" }, steps);
    }

    [Fact]
    public void ReferenceBaseUsesOwnerAndPreservesDerivedType()
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Weapon", "Form"),
            TestHosts.Stub("ObjectReference", "Form", "Form Function GetBaseObject() native"),
            new ScriptSpec("ReferenceTypeProbe", "Scriptname ReferenceTypeProbe\nObjectReference Property Target Auto\nBool Property Typed Auto\nFunction Run()\n  Typed = (Target.GetBaseObject() as Weapon) != None\nEndFunction\n")));
        string? requestedType = null;
        var adapter = new ChargenNativeAdapters(host, gate, (_, _, _) => true, _ => { },
            baseObject: _ => throw new InvalidOperationException("Owner should provide the base form"),
            formType: key => { requestedType = key; return "Weapon"; });
        adapter.Bind();
        var owner = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference("000002:Test.esm", "000001:Test.esm");
        var caller = host.Attach("ReferenceTypeProbe", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference(owner) { ScriptType = "ObjectReference" }),
        });
        Assert.True(host.Initialize(caller).Completed);
        var run = host.RunEvent(caller, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.Equal("000002:Test.esm", requestedType);
        Assert.True(host.TryReadScalarProperty(caller, "Typed", out var typed));
        Assert.Equal(true, typed);
    }

    [Fact]
    public void ReferenceBaseAndUnknown3DUseHostState()
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Form Function GetBaseObject() native", "Bool Function Is3DLoaded() native"),
            new ScriptSpec("ReferenceProbe", "Scriptname ReferenceProbe\nObjectReference Property Target Auto\nForm Property Expected Auto\nBool Property Matches Auto\nBool Property Loaded Auto\nFunction Run()\n  Matches = Target.GetBaseObject() == Expected\n  Loaded = Target.Is3DLoaded()\nEndFunction\n")));
        var adapter = new ChargenNativeAdapters(host, gate, (_, _, _) => true, _ => { }, baseObject: key => key == "000001:Test.esm" ? "000002:Test.esm" : null);
        adapter.Bind();
        var caller = host.Attach("ReferenceProbe", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference("000001:Test.esm") { ScriptType = "ObjectReference" }),
            ["Expected"] = PapyrusValue.FromObject(new EngineObjectReference("000002:Test.esm") { ScriptType = "Form" }),
        });
        Assert.True(host.Initialize(caller).Completed);
        var run = host.RunEvent(caller, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(caller, "Loaded", out var loaded));
        Assert.Equal(false, loaded);
        Assert.True(host.TryReadScalarProperty(caller, "Matches", out var matches));
        Assert.Equal(true, matches);
    }

    [Fact]
    public void PromoteToPersistentViaAliasKeepsRefActiveAcrossCellUnloadAndRoundTripsInSave()
    {
        var gate = TestHosts.Gate(
            (OpenCommonwealth.Services.Papyrus.Events.ReferenceLifecycle.LifecycleKey, "ENGINE_POLICY"),
            (OpenCommonwealth.Services.Papyrus.Events.ReferenceLifecycle.UnloadedKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            new ScriptSpec("RefScript", "Scriptname RefScript\nInt Property Hits Auto\nEvent OnActivate(ObjectReference akActionRef)\n  Hits = Hits + 1\nEndEvent\n")));
        var session = new GameSession(host, gate);
        var aliases = new OpenCommonwealth.Services.Papyrus.Scenes.QuestAliasResolver(_ => Array.Empty<OpenCommonwealth.Services.Papyrus.Scenes.AliasFillDef>(), _ => null)
        {
            OnReferenceHeld = refKey => session.PromoteToPersistent(refKey),
        };
        var keptOwner = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference("000500:A.esm", "000501:A.esm");
        var tempOwner = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForPlacedReference("000500:A.esm", "000502:A.esm");
        var metadata = "[{\"name\":\"RefScript\",\"properties\":[]}]";
        Assert.True(session.AttachReference("CellA", keptOwner, metadata).Ready);
        Assert.True(session.AttachReference("CellA", tempOwner, metadata).Ready);

        aliases.ForceRefTo("000900:A.esm", 0, "000501:A.esm");
        Assert.True(session.IsPersistent("000501:A.esm"));
        Assert.False(session.IsPersistent("000502:A.esm"));

        session.DetachCell("CellA");

        Assert.Equal(1, session.Activate(keptOwner, keptOwner).Delivered);
        Assert.Equal(1, session.Activate(tempOwner, tempOwner).SkippedParked);

        Assert.False(session.TrySetPersistentPosition("000502:A.esm", 10.0, 20.0, 30.0));
        Assert.True(session.TrySetPersistentPosition("000501:A.esm", 128.5, -256.0, 64.25));
        Assert.Equal((128.5, -256.0, 64.25), session.PersistentPositionOf("000501:A.esm"));

        Assert.True(session.PromoteToPersistent("000502:A.esm"));
        Assert.Equal(1, session.Activate(tempOwner, tempOwner).Delivered);

        var sections = OpenCommonwealth.Services.Papyrus.Session.SessionSave.Sections(session);
        Assert.True(sections.ContainsKey(OpenCommonwealth.Services.Papyrus.Save.PersistentReferencesSave.SectionName));
        var carried = OpenCommonwealth.Services.Papyrus.Save.SaveCarry.QuestSections(sections);
        Assert.True(carried.ContainsKey(OpenCommonwealth.Services.Papyrus.Save.PersistentReferencesSave.SectionName));
        var readBack = OpenCommonwealth.Services.Papyrus.Save.PersistentReferencesSave.Read(sections);
        Assert.NotNull(readBack);
        Assert.Equal(new[] { "000501:A.esm", "000502:A.esm" }, readBack!.Refs);
        Assert.Equal(new[] { new PersistentRefPosition("000501:A.esm", 128.5, -256.0, 64.25) }, readBack.Positions);

        var restoredSession = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        OpenCommonwealth.Services.Papyrus.Session.SessionRestore.Apply(restoredSession, null, null, null, null, readBack);
        Assert.True(restoredSession.IsPersistent("000501:A.esm"));
        Assert.True(restoredSession.IsPersistent("000502:A.esm"));
        Assert.Equal((128.5, -256.0, 64.25), restoredSession.PersistentPositionOf("000501:A.esm"));

        OpenCommonwealth.Services.Papyrus.Session.SessionRestore.Apply(restoredSession, null, null, null, null, null);
        Assert.False(restoredSession.IsPersistent("000501:A.esm"));
        Assert.False(restoredSession.IsPersistent("000502:A.esm"));
        Assert.Null(restoredSession.PersistentPositionOf("000501:A.esm"));
        Assert.Empty(restoredSession.PersistentReferences);

        restoredSession.PromoteToPersistent("000501:A.esm");
        Assert.True(restoredSession.TrySetPersistentPosition("000501:A.esm", 1.0, 2.0, 3.0));
        OpenCommonwealth.Services.Papyrus.Session.SessionRestore.Apply(restoredSession, null, null, null, null, OpenCommonwealth.Services.Papyrus.Save.PersistentReferencesSnapshot.Empty);
        Assert.False(restoredSession.IsPersistent("000501:A.esm"));
        Assert.Null(restoredSession.PersistentPositionOf("000501:A.esm"));
        Assert.Empty(restoredSession.PersistentReferences);
    }

    [Fact]
    public void PersistentPositionCellKeyRoundTripsOverwritesAndLoadsOldSavesWithoutCellKey()
    {
        const string movedRef = "000501:A.esm";
        const string blankCellRef = "000502:A.esm";
        const string unmovedRef = "000503:A.esm";
        const string originCell = "000600:A.esm";
        const string destCell = "000700:A.esm";
        const string originWorld = "00003C:A.esm";
        const string destWorld = "000099:A.esm";
        const string originLocation = "000800:A.esm";
        const string destLocation = "000900:A.esm";

        var gate = TestHosts.DefaultGate();
        var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        Assert.True(session.PromoteToPersistent(movedRef));
        Assert.True(session.PromoteToPersistent(blankCellRef));
        Assert.True(session.TrySetPersistentPosition(movedRef, 10.0, 20.0, 30.0, " " + destCell + " "));
        Assert.True(session.TrySetPersistentPosition(blankCellRef, 40.0, 50.0, 60.0, "   "));
        Assert.Equal((10.0, 20.0, 30.0), session.PersistentPositionOf(movedRef));
        Assert.Equal(destCell, session.PersistentCellOf(movedRef));
        Assert.Null(session.PersistentCellOf(blankCellRef));
        Assert.Null(session.PersistentCellOf(unmovedRef));

        var sections = SessionSave.Sections(session);
        var readBack = PersistentReferencesSave.Read(sections);
        Assert.NotNull(readBack);
        Assert.Equal(new[]
        {
            new PersistentRefPosition(movedRef, 10.0, 20.0, 30.0, destCell),
            new PersistentRefPosition(blankCellRef, 40.0, 50.0, 60.0, null),
        }, readBack!.Positions);

        var restored = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate)), gate);
        SessionRestore.Apply(restored, null, null, null, null, readBack);
        Assert.Equal(destCell, restored.PersistentCellOf(movedRef));
        Assert.Null(restored.PersistentCellOf(blankCellRef));

        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
            () => null, () => null, () => null, () => null, () => null)
        {
            CurrentLocationSource = key =>
            {
                var cell = restored.UnloadedCellOf(key, _ => originCell);
                return cell == destCell ? destLocation : cell == originCell ? originLocation : null;
            },
            WorldSpaceSource = key =>
            {
                var cell = restored.UnloadedCellOf(key, _ => originCell);
                return cell == destCell ? destWorld : cell == originCell ? originWorld : null;
            },
        };
        EngineValue Reference(string key) => EngineValue.FromReference(new EngineRefHandle(key));
        Assert.Equal(destWorld, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(movedRef)).RefKey);
        Assert.Equal(originWorld, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(unmovedRef)).RefKey);
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(blankCellRef)));
        Assert.Equal(destLocation, ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(movedRef)).RefKey);
        Assert.Equal(originLocation, ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(unmovedRef)).RefKey);
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(blankCellRef)));

        Assert.True(restored.TrySetPersistentPosition(movedRef, 11.0, 22.0, 33.0, null));
        Assert.Null(restored.PersistentCellOf(movedRef));
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(movedRef)));
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(movedRef)));

        var legacyJson = "{\"FormatVersion\":1,\"Refs\":[\"000501:A.esm\",\"000502:A.esm\"],\"Positions\":[{\"RefKey\":\"000501:A.esm\",\"X\":1.5,\"Y\":2.5,\"Z\":3.5},{\"RefKey\":\"000502:A.esm\",\"X\":4.5,\"Y\":5.5,\"Z\":6.5,\"CellKey\":\"   \"}]}";
        var legacy = PersistentReferencesSave.Deserialize(legacyJson);
        Assert.Equal(new[]
        {
            new PersistentRefPosition(movedRef, 1.5, 2.5, 3.5),
            new PersistentRefPosition(blankCellRef, 4.5, 5.5, 6.5),
        }, legacy.Positions);

        SessionRestore.Apply(restored, null, null, null, null, legacy);
        Assert.Equal((1.5, 2.5, 3.5), restored.PersistentPositionOf(movedRef));
        Assert.Null(restored.PersistentCellOf(movedRef));
        Assert.Equal((4.5, 5.5, 6.5), restored.PersistentPositionOf(blankCellRef));
        Assert.Null(restored.PersistentCellOf(blankCellRef));
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(movedRef)));
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(movedRef)));

        SessionRestore.Apply(restored, null, null, null, null, PersistentReferencesSnapshot.Empty);
        Assert.Null(restored.PersistentCellOf(movedRef));
    }
}

public sealed class ActorEquipmentFlagTests
{
    private static readonly EquipSlot Body = new((1u << 1) | (1u << 2), false);

    [Fact]
    public void PreventRemovalHoldsAgainstUnequipSlotAndUnequipAllUntilTheItemIsReequippedWithoutIt()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "suit", Body, true);
        Assert.False(equipment.Unequip("actor", "suit"));
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.True(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.False(equipment.Unequip("actor", "suit", true));
        Assert.True(equipment.IsEquipBlocked("actor", "suit"));
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.Empty(equipment.UnequipSlot("actor", 1));
        Assert.Empty(equipment.UnequipAll("actor"));
        Assert.True(equipment.IsEquipped("actor", "suit"));
        equipment.Equip("actor", "suit", Body, false);
        Assert.False(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.Equal(new[] { "suit" }, equipment.UnequipAll("actor"));
    }

    [Fact]
    public void AnUnequippedOutfitItemStaysWithheldAcrossASaveUntilItIsEquippedAgain()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "suit", Body, false);
        Assert.True(equipment.Unequip("actor", "suit"));
        Assert.False(equipment.Unequip("actor", "hat"));
        Assert.False(equipment.IsEquipBlocked("actor", "suit"));
        var restored = new ActorEquipment();
        restored.RestoreSnapshot(ActorEquipmentSave.Read(ActorEquipmentSave.Sections(equipment)));
        Assert.Equal(new[] { "hat", "suit" }, restored.WithheldFrom("actor"));
        Assert.True(restored.IsOutfitWithheld("ACTOR", "Suit"));
        restored.Equip("actor", "suit", Body, false);
        Assert.False(restored.IsOutfitWithheld("actor", "suit"));
        Assert.Equal(new[] { "suit" }, restored.UnequipAll("actor"));
        Assert.True(restored.IsOutfitWithheld("actor", "suit"));
    }

    [Fact]
    public void PreventEquipBlocksAutomaticEquipUntilAnExplicitEquipOverridesIt()
    {
        var equipment = new ActorEquipment();
        Assert.False(equipment.Unequip("actor", "suit", true));
        Assert.True(equipment.IsEquipBlocked("actor", "suit"));
        Assert.False(equipment.CanEquip("actor", "suit"));
        Assert.Empty(equipment.Equip("actor", "suit", Body, false));
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.True(equipment.CanEquip("actor", "suit"));
        Assert.True(equipment.Unequip("actor", "suit"));
        Assert.False(equipment.Unequip("actor", "suit", true));
        Assert.False(equipment.CanEquip("actor", "suit"));
        Assert.True(equipment.IsEquipBlocked("actor", "suit"));
    }

    [Fact]
    public void EquipDoesNotDisplaceAPreventRemovalPiece()
    {
        var equipment = new ActorEquipment();
        var changes = 0;
        equipment.Changed += _ => changes++;
        equipment.Equip("actor", "suit", Body, true);
        Assert.Equal(1, changes);
        Assert.True(equipment.EquipBlockedByPinnedPiece("actor", Body));
        Assert.Empty(equipment.Equip("actor", "vest", Body, false));
        Assert.Equal(1, changes);
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.True(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.False(equipment.IsEquipped("actor", "vest"));
        Assert.Equal(new[] { "suit" }, equipment.WornBy("actor"));

        var weapons = new ActorEquipment();
        weapons.Equip("actor", "rifle", new EquipSlot(0, true), true);
        Assert.True(weapons.EquipBlockedByPinnedPiece("actor", new EquipSlot(0, true)));
        Assert.Empty(weapons.Equip("actor", "pistol", new EquipSlot(0, true), false));
        Assert.True(weapons.IsEquipped("actor", "rifle"));
        Assert.True(weapons.IsRemovalPrevented("actor", "rifle"));
        Assert.False(weapons.IsEquipped("actor", "pistol"));
        Assert.Equal(new[] { "rifle" }, weapons.WornBy("actor"));
    }

    [Fact]
    public void PreventEquipBlockOnAPinnedPieceIsDeferredUntilThePinClears()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "suit", Body, true);
        Assert.False(equipment.Unequip("actor", "suit", true));
        Assert.True(equipment.IsEquipBlocked("actor", "suit"));
        Assert.True(equipment.IsRemovalPrevented("actor", "suit"));
        equipment.Equip("actor", "suit", Body, false);
        Assert.True(equipment.Unequip("actor", "suit", true));
        Assert.True(equipment.IsEquipBlocked("actor", "suit"));
        var removed = new ActorEquipment();
        removed.Equip("actor", "suit", Body, true);
        Assert.Equal(new[] { "suit" }, removed.Reconcile("actor", _ => 0));
        Assert.False(removed.IsEquipped("actor", "suit"));
        Assert.False(removed.IsEquipBlocked("actor", "suit"));
        Assert.True(removed.CanEquip("actor", "suit"));
        Assert.True(removed.IsOutfitWithheld("actor", "suit"));
    }

    [Fact]
    public void UnequipOnAPinnedPieceHandlesPreventEquipAndPreventRemovalProperly()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "suit", Body, true);
        Assert.False(equipment.Unequip("actor", "suit"));
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.True(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.False(equipment.IsEquipBlocked("actor", "suit"));
        Assert.False(equipment.Unequip("actor", "suit", true));
        Assert.True(equipment.IsEquipBlocked("actor", "suit"));
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.True(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.Empty(equipment.UnequipAll("actor"));
        Assert.Empty(equipment.UnequipSlot("actor", 1));
        Assert.True(equipment.IsEquipped("actor", "suit"));
    }

    [Fact]
    public void AnEquipMadeWhileReconcileNotifiesIsNotLeftRecordedAsRemoved()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "suit", Body, false);
        var again = true;
        equipment.Changed += actor =>
        {
            if (!again) return;
            again = false;
            equipment.Equip(actor, "suit", Body, false);
        };

        equipment.Reconcile("actor", _ => 0);

        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.False(equipment.IsOutfitWithheld("actor", "suit"));
    }

    [Fact]
    public void LiveServiceHonoursPreventRemovalAcrossUnequipPaths()
    {
        var equipment = new ActorEquipment();
        var inventory = new FlagAccess();
        var service = new LiveInventoryService(inventory, equipment, new ObjectModStack(_ => null, _ => false, (_, _) => false),
            new ReferenceItemEvents(new EventRegistrations()), _ => Body, _ => null, _ => null, (_, _) => { });
        Assert.True(service.EquipItem("actor", "suit", preventRemoval: true));
        Assert.Equal(1, inventory.Count("actor", "suit"));
        service.UnequipAll("actor");
        Assert.True(equipment.IsEquipped("actor", "suit"));
        Assert.False(service.UnequipItem("actor", "suit"));
        Assert.True(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.Equal(new[] { "suit" }, equipment.Reconcile("actor", _ => 0));
        Assert.False(equipment.IsEquipped("actor", "suit"));
        Assert.False(equipment.IsRemovalPrevented("actor", "suit"));
        Assert.False(equipment.IsEquipBlocked("actor", "suit"));
    }

    private sealed class FlagAccess : IReferenceInventoryAccess
    {
        private readonly Dictionary<string, Dictionary<string, int>> _items = new() { ["actor"] = new(StringComparer.OrdinalIgnoreCase) };
        public bool TryAddItem(string reference, string item, int count)
        {
            if (!_items.TryGetValue(reference, out var items)) return false;
            items[item] = items.GetValueOrDefault(item) + count;
            return true;
        }
        public int Count(string reference, string? item) => !_items.TryGetValue(reference, out var items) ? 0 :
            item is null ? items.Values.Sum() : items.GetValueOrDefault(item);
        public IReadOnlyList<(string Item, int Count)> Held(string reference) => _items.TryGetValue(reference, out var items)
            ? items.Where(pair => pair.Value > 0).Select(pair => (pair.Key, pair.Value)).ToArray() : [];
        public int MoveItems(string reference, string? target, string? item, int count) => 0;
    }
}

public sealed class RadicleEquipSlotsTests
{
    [Fact]
    public void TypedArmorMasksDriveConflictsAndSlotRemoval()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".esm");
        try
        {
            File.WriteAllBytes(path, Plugin());
            using var env = RadicleEnvironment.Load(new[] { path });
            var name = Path.GetFileName(path);
            EquipSlot? Read(uint id) => env.Winner(new FormKey(name, id)) is { } record ? RadicleEquipSlots.Read(RecordEnvironmentAdapter.Of(env), record) : null;
            Assert.Equal(new EquipSlot(0x80000009u, false), Read(0x800));
            Assert.Equal(new EquipSlot(8, false), Read(0x801));
            Assert.Null(Read(0x802));
            Assert.Null(Read(0x803));
            Assert.Equal(new EquipSlot(0, true), Read(0x804));
            Assert.Equal(new EquipSlot(0, false) { Grenade = true }, Read(0x807));
            Assert.Equal(new EquipSlot(0, true), Read(0x809));
            Assert.Equal(new EquipSlot(0, true), Read(0x80A));
            Assert.Equal(new EquipSlot(0, true), Read(0x80C));
            Assert.Equal(new EquipSlot(0, true), Read(0x80E));
            Assert.Null(Read(0x805));
            Assert.Throws<RadicleException>(() => Read(0x806));
            Assert.Null(Read(0x999));

            var equipment = new ActorEquipment();
            Assert.Empty(equipment.Equip("actor", "first", Read(0x800)!.Value, false));
            Assert.Equal(new[] { "first" }, equipment.Equip("actor", "second", Read(0x801)!.Value, false));
            Assert.Equal(new[] { "second" }, equipment.UnequipSlot("actor", 3));
            equipment.Equip("actor", "first", Read(0x800)!.Value, false);
            Assert.Equal(new[] { "first" }, equipment.UnequipSlot("actor", 31));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AGrenadeSlotOccupantLeavesTheWeaponSlotAndSurvivesASave()
    {
        var equipment = new ActorEquipment();
        equipment.Equip("actor", "rifle", new EquipSlot(0, true), false);
        Assert.Empty(equipment.Equip("actor", "frag", new EquipSlot(0, false) { Grenade = true }, false));
        Assert.Equal(new[] { "frag" }, equipment.Equip("actor", "mine", new EquipSlot(0, false) { Grenade = true }, false));
        Assert.Equal(new[] { "rifle", "mine" }, equipment.WornBy("actor"));
        var sections = ActorEquipmentSave.Sections(equipment);
        using var json = System.Text.Json.JsonDocument.Parse(System.Linq.Enumerable.Single(sections.Values));
        Assert.Equal("rifle", System.Linq.Enumerable.Single(json.RootElement.GetProperty("worn").EnumerateArray()).GetProperty("item").GetString());
        var restored = new ActorEquipment();
        restored.RestoreSnapshot(ActorEquipmentSave.Read(sections));
        Assert.True(restored.TrySlotOf("actor", "mine", out var slot));
        Assert.True(slot.Grenade);
        Assert.False(slot.Weapon);
    }

    [Fact]
    public void AGrenadeFallsBackToTheWeaponSlotWithoutASecondaryThrow()
    {
        var grenade = new EquipSlot(0, false) { Grenade = true };
        Assert.Equal(new EquipSlot(0, true), RadicleEquipSlots.Effective(grenade, separateGrenadeSlot: false));
        Assert.Equal(grenade, RadicleEquipSlots.Effective(grenade, separateGrenadeSlot: true));
        Assert.Null(RadicleEquipSlots.Effective(null, separateGrenadeSlot: false));
    }

    private static byte[] Plugin()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Record(string signature, uint id, byte[] payload, uint flags = 0)
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes(signature));
            writer.Write((uint)payload.Length);
            writer.Write(flags);
            writer.Write(id);
            writer.Write(0u);
            writer.Write((ushort)131);
            writer.Write((ushort)0);
            writer.Write(payload);
        }
        byte[] Sub(string signature, byte[] data) => System.Text.Encoding.ASCII.GetBytes(signature)
            .Concat(BitConverter.GetBytes((ushort)data.Length)).Concat(data).ToArray();
        var header = BitConverter.GetBytes(1f).Concat(BitConverter.GetBytes(0u)).Concat(BitConverter.GetBytes(0x900u)).ToArray();
        Record("TES4", 0, Sub("HEDR", header), 1);
        void Group(string signature, Action body)
        {
            var at = stream.Position;
            writer.Write(System.Text.Encoding.ASCII.GetBytes("GRUP"));
            writer.Write(0u);
            writer.Write(System.Text.Encoding.ASCII.GetBytes(signature));
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            body();
            var end = stream.Position;
            stream.Position = at + 4;
            writer.Write((uint)(end - at));
            stream.Position = end;
        }
        Group("ARMO", () =>
        {
            Record("ARMO", 0x800, Sub("BOD2", BitConverter.GetBytes(0x80000009u)));
            Record("ARMO", 0x801, Sub("BOD2", BitConverter.GetBytes(8u).Concat(BitConverter.GetBytes(1u)).ToArray()));
            Record("ARMO", 0x802, Array.Empty<byte>());
            Record("ARMO", 0x803, Sub("BOD2", BitConverter.GetBytes(0u)));
            Record("ARMO", 0x806, Sub("BOD2", new byte[] { 1, 2 }));
        });
        Group("EQUP", () =>
        {
            Record("EQUP", 0x808, Sub("DATA", BitConverter.GetBytes(0u)));
            Record("EQUP", 0x80B, Sub("DATA", BitConverter.GetBytes(4u)));
            Record("EQUP", 0x80D, Sub("PNAM", BitConverter.GetBytes(0x80Bu)).Concat(Sub("DATA", BitConverter.GetBytes(0u))).ToArray());
        });
        Group("WEAP", () =>
        {
            Record("WEAP", 0x804, Array.Empty<byte>());
            var grenadeSlot = Sub("ETYP", BitConverter.GetBytes(0x808u));
            byte[] Animation(byte type)
            {
                var data = new byte[132];
                data[54] = type;
                return Sub("DNAM", data);
            }
            Record("WEAP", 0x807, grenadeSlot.Concat(Animation(10)).ToArray());
            Record("WEAP", 0x809, grenadeSlot.Concat(Animation(1)).ToArray());
            Record("WEAP", 0x80A, Animation(10));
            Record("WEAP", 0x80C, Sub("ETYP", BitConverter.GetBytes(0x80Bu)).Concat(Animation(10)).ToArray());
            Record("WEAP", 0x80E, Sub("ETYP", BitConverter.GetBytes(0x80Du)).Concat(Animation(11)).ToArray());
        });
        Group("MISC", () => Record("MISC", 0x805, Sub("BOD2", BitConverter.GetBytes(8u))));
        return stream.ToArray();
    }
}

public sealed class EquipmentBindingTests : HostFixture
{
    [Fact]
    public void ChargenSkipsTheEquipmentNativesSoTheEquipmentAdapterOwnsEquipItem()
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"), (EquipmentNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("ObjectReference", null), TestHosts.Stub("Actor", "ObjectReference")));

        var equipment = new EquipmentNativeAdapters(host, gate, new EquipmentNativeState(new ActorEquipment(), new HeldItems()), new EquipmentNativeCombat(_ => null, _ => null)).Bind();
        var chargen = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { }).Bind(EquipmentNativeAdapters.Natives);

        Assert.Equal(6, equipment.Bound);
        Assert.DoesNotContain(chargen.Natives, outcome => outcome.Family.Native == EquipmentNativeAdapters.EquipFamily.Native);
    }

    [Fact]
    public void TheRegistryApproximatesTheEquipmentAndObjectModSystems()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(EquipmentNativeAdapters.SystemKey));
        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(ObjectModNativeAdapters.SystemKey));
    }
}

public class LiveActorValueServiceTests
{
    private static double? Base(string actor, string value, out string source)
    {
        source = "record";
        return value == "health" ? 100 : null;
    }

    [Fact]
    public void SharesOverlayAndMagicWithRuntimeOwners()
    {
        var overlay = new ActorValueOverlay();
        var magic = new ActiveMagicEffects();
        var service = new LiveActorValueService(new ActorStateService(), overlay, magic, Base);
        Assert.True(magic.Apply("actor", "spell", "effect", "health", 12, 10));
        Assert.True(service.DamageActorValue("actor", "health", 20));
        Assert.Equal(80, overlay.Get("actor", "health"));
        Assert.True(service.TryGetActorValue("actor", "health", out var entry));
        Assert.Equal(92, entry.CurrentValue);
        Assert.Equal(12, entry.TempDelta);
        overlay.Set("actor", "health", 45);
        Assert.True(service.TryGetActorValue("actor", "health", out entry));
        Assert.Equal(37, entry.CurrentValue);
        magic.Advance(10);
        Assert.True(service.TryGetActorValue("actor", "health", out entry));
        Assert.Equal(25, entry.CurrentValue);
    }

    [Fact]
    public void DamageAddsToAValueWhoseDamageIsPositive()
    {
        var service = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), Base,
            damageIsPositive: value => value == "health");
        Assert.True(service.DamageActorValue("actor", "health", 30));
        Assert.True(service.TryGetActorValue("actor", "health", out var entry));
        Assert.Equal(130, entry.CurrentValue);
        Assert.True(service.RestoreActorValue("actor", "health", 100));
        Assert.True(service.TryGetActorValue("actor", "health", out entry));
        Assert.Equal(100, entry.CurrentValue);
    }

    [Fact]
    public void RejectsUnknownBasesAndInvalidChangesWithoutMutatingOverlay()
    {
        var overlay = new ActorValueOverlay();
        var service = new LiveActorValueService(new ActorStateService(), overlay, new ActiveMagicEffects(), Base);
        Assert.False(service.ModifyActorValue("actor", "unknown", ActorValueModifierKind.Permanent, 1));
        Assert.False(service.SetActorValue("actor", "health", double.NaN));
        Assert.False(service.DamageActorValue("actor", "health", double.PositiveInfinity));
        Assert.Empty(overlay.Capture());
    }

    [Fact]
    public void LifeFlagsComeFromTheLiveReaderAndUnknownActorsAreNotAlive()
    {
        var known = new Dictionary<string, LiveActorLife>
        {
            ["dead"] = new(true, false), ["down"] = new(false, true), ["fine"] = new(false, false),
        };
        var service = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), Base,
            new LiveActorHosts(actor => known.TryGetValue(actor, out var life) ? life : null));
        Assert.True(service.IsActorDead("dead"));
        Assert.False(service.IsActorAlive("dead"));
        Assert.True(service.TryGetActorDead("dead", out var dead) && dead);
        Assert.True(service.IsActorBleedingOut("down"));
        Assert.True(service.IsActorAlive("down"));
        Assert.True(service.TryGetActorDead("fine", out dead) && !dead);
        Assert.False(service.IsActorBleedingOut("fine"));
        Assert.False(service.TryGetActorDead("nobody", out dead));
        Assert.False(dead);
        Assert.False(service.IsActorAlive("nobody"));
        Assert.False(service.IsActorDead("nobody"));
        Assert.False(service.IsActorBleedingOut("nobody"));
    }

    [Fact]
    public void WithoutALiveReaderTheLifeFlagsStayOnTheInnerState()
    {
        var inner = new ActorStateService();
        Assert.True(inner.SetState("actor", new ActorStateService.State { IsDead = true }));
        var service = new LiveActorValueService(inner, new ActorValueOverlay(), new ActiveMagicEffects(), Base);
        Assert.True(service.IsActorDead("actor"));
        Assert.True(service.TryGetActorDead("actor", out var dead) && dead);
    }
}

public sealed class LiveActorValueLegacyParityTests : HostFixture
{
    private const string Reference = "02A8A7:Test.esm";
    private const string Av = "0001A:Test.esm";

    private static readonly ScriptSpec RefSpec = TestHosts.Stub("ObjectReference", null,
        "Function SetValue(ActorValue akValue, Float afValue) native",
        "Float Function GetValue(ActorValue akValue) native",
        "Float Function GetBaseValue(ActorValue akValue) native",
        "Function DamageValue(ActorValue akValue, Float afValue) native");

    private static readonly ScriptSpec User = new("AvShareUser",
        "Scriptname AvShareUser extends ObjectReference\n" +
        "ActorValue Property Av Auto\nFloat Property Out Auto\n" +
        "Function Write()\n  SetValue(Av, 100.0)\nEndFunction\n" +
        "Function Hurt()\n  DamageValue(Av, 30.0)\nEndFunction\n" +
        "Function Read()\n  Out = GetValue(Av)\nEndFunction\n");

    private static double? NoBase(string actor, string value, out string source)
    {
        source = "";
        return null;
    }

    [Fact]
    public void ALegacyWriteIsReadByTheServiceAndAServiceWriteIsReadByTheLegacyNative()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), RefSpec, TestHosts.Stub("ActorValue"), User));
        var overlay = new ActorValueOverlay();
        var magic = new ActiveMagicEffects();
        Assert.Equal(8, new ActorValueNativeAdapters(host, TestHosts.DefaultGate(), overlay, NoBase, null, magic).Bind().Bound);
        var service = new LiveActorValueService(new ActorStateService(), overlay, magic, NoBase);
        var user = host.Attach("AvShareUser", new Dictionary<string, PapyrusValue> { ["Av"] = PapyrusValue.FromObject(new EngineObjectReference(Av)) },
            PapyrusOwnerId.ForPlacedReference("02740E:Test.esm", Reference));
        Assert.True(host.Initialize(user).Completed, user.Failure);

        Assert.True(host.RunEvent(user, "Write").Completed, host.LastNativeFailure);
        Assert.True(service.TryGetActorValue(Reference, Av, out var entry));
        Assert.Equal(100, entry.BaseValue);
        Assert.Equal(100, entry.CurrentValue);

        Assert.True(service.DamageActorValue(Reference, Av, 25));
        Assert.True(host.RunEvent(user, "Read").Completed, host.LastNativeFailure);
        Assert.True(host.TryReadScalarProperty(user, "Out", out var seen));
        Assert.Equal(75f, seen);

        Assert.True(host.RunEvent(user, "Hurt").Completed, host.LastNativeFailure);
        Assert.True(service.TryGetActorValue(Reference, Av, out entry));
        Assert.Equal(45, entry.CurrentValue);
        Assert.Equal(-55, entry.DamageDelta);

        Assert.True(service.SetActorValue(Reference, Av, 10));
        Assert.True(host.RunEvent(user, "Read").Completed, host.LastNativeFailure);
        Assert.True(host.TryReadScalarProperty(user, "Out", out seen));
        Assert.Equal(-45f, seen);
        Assert.Equal(new ActorValueState(10, 0, 0, -55), overlay.State(Reference, Av));
    }
}

public class LiveInventoryServiceTests
{
    [Fact]
    public void EquipCarriesNonWearableAndNoneClearsWithoutChangingEquipment()
    {
        var inventory = new Access();
        var equipment = new ActorEquipment();
        var events = new ReferenceItemEvents(new EventRegistrations());
        var mods = new ObjectModStack(_ => null, _ => false, (_, _) => false);
        var carried = new List<(string Actor, string? Item)>();
        var slotsRead = new List<string>();
        var service = new LiveInventoryService(inventory, equipment, mods, events,
            item => { slotsRead.Add(item); return new EquipSlot(0, false); },
            _ => null, _ => null, (actor, item) => carried.Add((actor, item)));

        Assert.False(service.EquipItem("actor", "bottle"));
        Assert.False(service.EquipItem("actor", CompatibilityDispatch.ArgString([EngineValue.None], 0, false, null, "item")));
        Assert.Equal(new[] { ("actor", (string?)"bottle"), ("actor", (string?)null) }, carried);
        Assert.Equal(new[] { "bottle" }, slotsRead);
        Assert.Empty(inventory.Held("actor"));
        Assert.Empty(events.Queued);
        Assert.False(equipment.IsEquipped("actor", "bottle"));
    }

    [Fact]
    public void TransferUsesOwnersAndEmitsEventsAndReconcilesEquipment()
    {
        var inventory = new Access();
        var equipment = new ActorEquipment();
        var events = new ReferenceItemEvents(new EventRegistrations());
        var mods = new ObjectModStack(_ => null, _ => false, (_, _) => false);
        var service = new LiveInventoryService(inventory, equipment, mods, events, _ => new EquipSlot(0, true),
            item => new InventoryItemEntry(item, item, 0, 2, 5, false, false, false), _ => ["keyword"], (_, _) => { });
        Assert.True(service.AddItem("actor", "item", 2));
        Assert.True(service.EquipItem("actor", "item"));
        Assert.True(equipment.IsEquipped("actor", "item"));
        Assert.True(service.HasKeywordInInventory("actor", "keyword"));
        Assert.Equal(4, service.GetTotalWeight("actor"));
        Assert.True(service.RemoveItem("actor", "item", 2, targetContainerRefKey: "chest"));
        Assert.Equal(2, inventory.Count("chest", "item"));
        Assert.False(equipment.IsEquipped("actor", "item"));
        Assert.Equal(new[] { ReferenceItemEvents.Added, ReferenceItemEvents.Equipped, ReferenceItemEvents.Removed,
            ReferenceItemEvents.Added, ReferenceItemEvents.Unequipped }, events.Queued.Select(e => e.Name));
    }

    [Fact]
    public void AddItemGivenAWorldItemAddsItsStackAndMovesIt()
    {
        var inventory = new Access();
        var moved = new List<string>();
        var warnings = new List<string>();
        var service = new LiveInventoryService(inventory, new ActorEquipment(), new ObjectModStack(_ => null, _ => false, (_, _) => false),
            new ReferenceItemEvents(new EventRegistrations()), _ => null, _ => null, _ => null, (_, _) => { })
        {
            WorldItems = key => key switch
            {
                "placed" => new WorldItem("item", 3, moved.Add),
                "empty" => new WorldItem("item", 0, moved.Add),
                _ => null,
            },
            Warn = warnings.Add,
        };
        var chest = EngineValue.FromReference(new EngineRefHandle("chest"));

        InventoryServiceNativeAdapters.AddItem(service, chest, EngineValue.FromReference(new EngineRefHandle("placed", FormOwner: false)));
        InventoryServiceNativeAdapters.AddItem(service, chest, EngineValue.FromReference(new EngineRefHandle("gone", FormOwner: false)));
        Assert.False(service.AddReference("chest", "empty"));

        Assert.Equal(3, inventory.Count("chest", "item"));
        Assert.Equal(new[] { "chest" }, moved);
        Assert.Equal(2, warnings.Count);
        Assert.Contains("gone", warnings[0]);
        Assert.Contains("not loaded", warnings[0]);
        Assert.Contains("empty", warnings[1]);
        Assert.Contains("refused", warnings[1]);
        Assert.DoesNotContain("not loaded", warnings[1]);
    }

    [Fact]
    public void AddItemKeepsTheStateOfADroppedItem()
    {
        var hands = new OpenCommonwealth.Services.Ui.Trade.PlayerItems();
        var access = new OpenCommonwealth.LedgerInventoryAccess(new OpenCommonwealth.Services.Ui.Trade.ContainerLedger(), hands, key => key == "player");
        var state = new OpenCommonwealth.Services.Ui.Trade.ItemState(["mod"], 0.5);
        var service = new LiveInventoryService(access, new ActorEquipment(), new ObjectModStack(_ => null, _ => false, (_, _) => false),
            new ReferenceItemEvents(new EventRegistrations()), _ => null, _ => null, _ => null, (_, _) => { })
        {
            WorldItems = _ => new WorldItem("item", 1, _ => { }, state),
        };

        Assert.True(service.AddReference("player", "Dropped:00000001"));

        Assert.Equal(state, Assert.Single(hands.Entries).State);
    }

    [Fact]
    public void AScriptCanStillNameAReferenceItPutInAContainer()
    {
        var access = new OpenCommonwealth.LedgerInventoryAccess(new OpenCommonwealth.Services.Ui.Trade.ContainerLedger(),
            new OpenCommonwealth.Services.Ui.Trade.PlayerItems(), key => key == "player", _ => []);
        var events = new ReferenceItemEvents(new EventRegistrations());
        var warnings = new List<string>();
        var inWorld = true;
        var service = new LiveInventoryService(access, new ActorEquipment(), new ObjectModStack(_ => null, _ => false, (_, _) => false),
            events, _ => null, _ => null, _ => null, (_, _) => { })
        {
            WorldItems = key => key == "placed" && inWorld ? new WorldItem("item", 1, _ => inWorld = false) : null,
            Warn = warnings.Add,
        };
        var placed = EngineValue.FromReference(new EngineRefHandle("placed", FormOwner: false));
        var chest = EngineValue.FromReference(new EngineRefHandle("chest"));
        var player = EngineValue.FromReference(new EngineRefHandle("player"));
        int Named(EngineValue holder) => InventoryServiceNativeAdapters.GetItemCount(service, holder, placed);
        var other = EngineValue.FromReference(new EngineRefHandle("other"));
        service.AddItem("chest", "item", 2);

        InventoryServiceNativeAdapters.AddItem(service, chest, placed);
        Assert.Equal(1, Named(chest));
        Assert.Contains(events.Queued, e => e.Name == ReferenceItemEvents.Added
            && e.Arguments[2].Equals(PapyrusValue.FromObject(new EngineObjectReference("placed"))));

        service.RemoveItem("chest", "item", 2, targetContainerRefKey: "other");
        Assert.Equal(1, Named(chest));
        Assert.Equal(0, Named(other));

        InventoryServiceNativeAdapters.AddItem(service, player, placed);
        Assert.Equal(0, Named(chest));
        Assert.Equal(1, Named(player));

        InventoryServiceNativeAdapters.RemoveItem(service, player, placed, other: new EngineRefHandle("chest"));
        Assert.Equal(1, Named(chest));
        Assert.Equal(0, Named(player));

        InventoryServiceNativeAdapters.RemoveAllItems(service, chest, new EngineRefHandle("other"));
        Assert.Equal(1, Named(other));
        Assert.Equal(3, service.GetItemCount("other", "item"));

        service.RemoveItem("other", "item", 3, targetContainerRefKey: "player");
        Assert.Equal(1, Named(player));

        InventoryServiceNativeAdapters.RemoveItem(service, player, placed);
        Assert.Equal(0, Named(player));
        Assert.Equal(2, service.GetItemCount("player", "item"));
        Assert.Empty(warnings);
    }

    private sealed class Access : IReferenceInventoryAccess
    {
        private readonly Dictionary<string, Dictionary<string, int>> _items = new()
        {
            ["actor"] = new(), ["chest"] = new(),
        };
        public bool TryAddItem(string reference, string item, int count)
        {
            if (!_items.TryGetValue(reference, out var items)) return false;
            items[item] = items.GetValueOrDefault(item) + count;
            return true;
        }
        public int Count(string reference, string? item) => !_items.TryGetValue(reference, out var items) ? 0 :
            item is null ? items.Values.Sum() : items.GetValueOrDefault(item);
        public IReadOnlyList<(string Item, int Count)> Held(string reference) => _items.TryGetValue(reference, out var items)
            ? items.Where(pair => pair.Value > 0).Select(pair => (pair.Key, pair.Value)).ToArray() : [];
        public int MoveItems(string reference, string? target, string? item, int count)
        {
            if (!_items.TryGetValue(reference, out var items) || (target is not null && (!_items.ContainsKey(target) || target == reference))) return 0;
            var stacks = Held(reference).Where(pair => item is null || pair.Item == item).ToArray();
            var total = 0;
            foreach (var stack in stacks)
            {
                var moved = Math.Min(stack.Count, count);
                items[stack.Item] -= moved;
                if (target is not null) TryAddItem(target, stack.Item, moved);
                total += moved;
            }
            return total;
        }
    }
}

public sealed class LooksMenuHostTests : HostFixture
{
    private sealed class MenuHost : ILooksMenuNativeHost
    {
        public int Mode { get; private set; }
        public Action? Close { get; private set; }
        public (string? Female, string? Male) Spouses { get; private set; }
        public bool Open(int mode, Action closed) { Mode = mode; Close = closed; return true; }
        public void SetMenuSpouses(string? femaleRefKey, string? maleRefKey) => Spouses = (femaleRefKey, maleRefKey);
    }

    [Fact]
    public void HostReceivesModeAndCloseCallbackUpdatesState()
    {
        var gate = TestHosts.Gate((LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Game", null, "Function ShowRaceMenu(bool unused = false, int mode = 0) native global"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n Game.ShowRaceMenu(False, 2)\nEndFunction\n")));
        var menu = new MenuHost();
        var adapter = new LooksMenuNativeAdapters(host, gate, new EventRegistrations(), menu);
        adapter.Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Run").Completed);
        Assert.Equal(2, menu.Mode);
        Assert.True(adapter.IsOpen);
        Assert.NotNull(menu.Close);
        menu.Close!();
        Assert.False(adapter.IsOpen);
        Assert.Equal(2, adapter.Pending);
    }

    [Fact]
    public void HostReceivesBothSpousesTheScriptPassed()
    {
        var gate = TestHosts.Gate((LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject"),
            TestHosts.Stub("Game", null, "Function ShowRaceMenu(ScriptObject akMenuTarget = None, int uiMode = 0, ScriptObject akMenuSpouseFemale = None, ScriptObject akMenuSpouseMale = None) native global"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run(ScriptObject akWife, ScriptObject akHusband)\n Game.ShowRaceMenu(None, 0, akWife, akHusband)\nEndFunction\n")));
        var menu = new MenuHost();
        new LooksMenuNativeAdapters(host, gate, new EventRegistrations(), menu).Bind();
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        static PapyrusValue Ref(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "ScriptObject" });
        Assert.True(host.RunEvent(instance, "Run", Ref("000A01:Test.esm"), Ref("000A02:Test.esm")).Completed, instance.Failure);
        Assert.Equal(("000A01:Test.esm", "000A02:Test.esm"), menu.Spouses);
    }
}

public sealed class LooksMenuNativeAdaptersTests : HostFixture
{
    private static readonly ScriptSpec GameSpec = TestHosts.Stub("Game", null,
        "Function ShowRaceMenu(ScriptObject akMenuTarget = None, int uiMode = 0, ScriptObject akMenuSpouseFemale = None, ScriptObject akMenuSpouseMale = None, ScriptObject akVendor = None) native global");

    private static readonly ScriptSpec ObjectSpec = TestHosts.Stub("ScriptObject", null,
        "Function RegisterForMenuOpenCloseEvent(String asMenuName) native",
        "Function UnregisterForMenuOpenCloseEvent(String asMenuName) native");

    private static readonly ScriptSpec MirrorSpec = new("Mirror",
        "Scriptname Mirror extends ScriptObject\n" +
        "Bool Property Opened Auto\n" +
        "Bool Property Closed Auto\n" +
        "Event OnInit()\n" +
        "  RegisterForMenuOpenCloseEvent(\"LooksMenu\")\n" +
        "  Game.ShowRaceMenu(None, 1, None, None, None)\n" +
        "EndEvent\n" +
        "Event OnMenuOpenCloseEvent(String asMenuName, Bool abOpening)\n" +
        "  If asMenuName == \"LooksMenu\" && abOpening\n" +
        "    Opened = True\n" +
        "  ElseIf asMenuName == \"LooksMenu\"\n" +
        "    Closed = True\n" +
        "  EndIf\n" +
        "EndEvent\n" +
        "Function Again()\n" +
        "  RegisterForMenuOpenCloseEvent(\"looksmenu\")\n" +
        "  Game.ShowRaceMenu()\n" +
        "EndFunction\n" +
        "Function Stop()\n" +
        "  UnregisterForMenuOpenCloseEvent(\"LOOKSMENU\")\n" +
        "EndFunction\n");

    private (RadicleScriptHost Host, ScriptInstance Mirror, LooksMenuNativeAdapters Looks) Start(Func<int, Action, bool> open, EventRegistrations? registrations = null, bool initialized = true)
    {
        var gate = TestHosts.Gate((LooksMenuNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, GameSpec, ObjectSpec, MirrorSpec));
        var looks = new LooksMenuNativeAdapters(host, gate, registrations ?? new EventRegistrations(), open);
        Assert.Equal(5, looks.Bind().Bound);
        var mirror = host.Attach("Mirror");
        var result = host.Initialize(mirror);
        if (initialized) Assert.True(result.Completed, mirror.Failure);
        return (host, mirror, looks);
    }

    private static bool Flag(RadicleScriptHost host, ScriptInstance mirror, string name) =>
        host.TryReadScalarProperty(mirror, name, out var value) && Equals(value, true);

    [Fact]
    public void ShowRaceMenuOpensTheMenuAndTheCloseEventReachesTheRegisteredScript()
    {
        var modes = new List<int>();
        Action? close = null;
        var (host, mirror, looks) = Start((mode, closed) => { modes.Add(mode); close = closed; return true; });

        Assert.Equal(new[] { 1 }, modes);
        Assert.True(looks.IsOpen);
        Assert.Equal(1, looks.Drain());
        Assert.True(Flag(host, mirror, "Opened"));
        Assert.False(Flag(host, mirror, "Closed"));

        close!();
        Assert.False(looks.IsOpen);
        Assert.Equal(1, looks.Drain());
        Assert.True(Flag(host, mirror, "Closed"));
    }

    [Fact]
    public void AStaleCloseFromAMenuLeftOpenAcrossAClearDoesNotCloseTheNextOne()
    {
        var closes = new List<Action>();
        var (host, mirror, looks) = Start((_, closed) => { closes.Add(closed); return true; });
        Assert.Equal(1, looks.Drain());

        looks.Clear();
        Assert.True(host.RunEvent(mirror, "Again").Completed, mirror.Failure);
        Assert.Equal(2, closes.Count);
        closes[0]();
        Assert.True(looks.IsOpen);
        closes[1]();
        Assert.False(looks.IsOpen);
        Assert.Equal(2, looks.Drain());
    }

    [Fact]
    public void MenuNamesMatchWhateverTheirCaseAndRegisterOncePerScript()
    {
        var registrations = new EventRegistrations();
        var (host, mirror, looks) = Start((_, _) => false, registrations);
        Assert.Equal(2, looks.Drain());

        Assert.True(host.RunEvent(mirror, "Again").Completed, mirror.Failure);
        var entry = Assert.Single(registrations.Of(LooksMenuNativeAdapters.EventKind));
        Assert.Equal(LooksMenuNativeAdapters.MenuName, entry.Filter);
        Assert.Equal(2, looks.Drain());

        Assert.True(host.RunEvent(mirror, "Stop").Completed, mirror.Failure);
        Assert.Empty(registrations.Of(LooksMenuNativeAdapters.EventKind));
    }

    [Fact]
    public void AnOpenThatThrowsStillQueuesTheCloseAndLeavesTheMenuShut()
    {
        var (_, _, looks) = Start((_, _) => throw new InvalidOperationException("no ui"), initialized: false);

        Assert.False(looks.IsOpen);
        Assert.Equal(2, looks.Pending);
    }

    [Fact]
    public void ShowRaceMenuWithNoMenuSendsOpenAndCloseTogether()
    {
        var (host, mirror, looks) = Start((_, _) => false);

        Assert.False(looks.IsOpen);
        Assert.Equal(2, looks.Drain());
        Assert.True(Flag(host, mirror, "Opened"));
        Assert.True(Flag(host, mirror, "Closed"));
        Assert.Equal(0, looks.Drain());
    }

    [Fact]
    public void TheRecordedRegistryApproximatesTheLooksSystem()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));

        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(LooksMenuNativeAdapters.SystemKey));
    }
}

public sealed class PerkNativeAdaptersTests : HostFixture
{
    private const string Player = "000014:Base.esm";
    private const string Perk = "000F01:Base.esm";

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string receiver, PapyrusValue perk, string body, List<bool>? reported = null, PapyrusOwnerId? owner = null)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Perk"),
            TestHosts.Stub("Actor", null,
                "Function AddPerk(Perk akPerk, bool abNotify = true) native\n" +
                "Function RemovePerk(Perk akPerk) native\n" +
                "bool Function HasPerk(Perk akPerk) native"),
            TestHosts.Stub("Source", null,
                "Actor Function Who() global native",
                "Perk Function Which() global native",
                "Function Report(bool value) global native"),
            new ScriptSpec("Caller",
                $"Scriptname Caller\nFunction Run()\n  Actor who = Source.Who()\n  Perk p = Source.Which()\n  {body}\nEndFunction\n")));
        host.RegisterNative(new NativeId("Source", "Who"), _ => PapyrusValue.FromObject(owner is { } carried ? new EngineObjectReference(carried) : new EngineObjectReference(receiver)));
        host.RegisterNative(new NativeId("Source", "Which"), _ => perk);
        host.RegisterNative(new NativeId("Source", "Report"), arguments =>
        {
            reported?.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });
        return host;
    }

    private static PapyrusValue Bare(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static PerkNativeAdapters Adapters(IScriptHost host, EvidenceGate gate, List<string> log, HashSet<string> held) =>
        new(host, gate, key => key == Player, held.Contains,
            key => { log.Add("add " + key); return held.Add(key); },
            key => { log.Add("remove " + key); return held.Remove(key); });

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AddAndRemoveReachTheStoreForThePlayer(HostKind kind)
    {
        var log = new List<string>();
        var held = new HashSet<string>();
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Perk), "who.AddPerk(p)\n  who.AddPerk(p, False)\n  who.RemovePerk(p)");
        var report = Adapters(host, gate, log, held).Bind();

        var result = Run(host);

        Assert.Equal(3, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "add " + Perk, "add " + Perk, "remove " + Perk }, log.ToArray());
        Assert.Empty(held);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void HasPerkAnswersFromTheStore(HostKind kind)
    {
        var reported = new List<bool>();
        var held = new HashSet<string> { Perk };
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Perk), "Source.Report(who.HasPerk(p))\n  who.RemovePerk(p)\n  Source.Report(who.HasPerk(p))", reported);
        Adapters(host, gate, [], held).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { true, false }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AFormOwnerIsTheSamePerkAsItsBareKey(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(Perk))), "who.AddPerk(p)");
        Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "add " + Perk }, log.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPlayerReceiverIsRefusedAndTheStoreIsUntouched(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, "000AAA:Base.esm", Bare(Perk), "who.AddPerk(p)");
        Adapters(host, gate, log, []).Bind();
        OpenCommonwealth.Services.ActorPerks.Current.Remove("000AAA:Base.esm", Perk);
        try
        {
            var result = Run(host);

            Assert.True(result.Completed, TestHosts.Describe(host, result));
            Assert.Empty(log);
            Assert.True(OpenCommonwealth.Services.ActorPerks.Current.Has("000AAA:Base.esm", Perk));
        }
        finally
        {
            OpenCommonwealth.Services.ActorPerks.Current.Remove("000AAA:Base.esm", Perk);
        }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void HasPerkOnANonPlayerAnswersFalseWithoutFailing(HostKind kind)
    {
        var reported = new List<bool>();
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, "000AAA:Base.esm", Bare(Perk), "Source.Report(who.HasPerk(p))", reported);
        Adapters(host, gate, [], new HashSet<string> { Perk }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { false }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void HasPerkOnAnAliasOwnedReceiverAnswersFalseWithoutFailing(HostKind kind)
    {
        var reported = new List<bool>();
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare(Perk), "Source.Report(who.HasPerk(p))", reported, PapyrusOwnerId.ForQuestAlias("000AAA:Base.esm", 3));
        Adapters(host, gate, [], new HashSet<string> { Perk }).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { false }, reported.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void APerkThatIsNotAFormKeyIsRefusedAndTheStoreIsUntouched(HostKind kind)
    {
        var log = new List<string>();
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Player, Bare("no-colon"), "who.AddPerk(p)");
        Adapters(host, gate, log, []).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(log);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((PerkNativeAdapters.SystemKey, "UNPROVEN"));
        var host = Host(kind, gate, Player, Bare(Perk), "who.AddPerk(p)");

        var report = Adapters(host, gate, [], []).Bind();

        Assert.Equal(3, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }
}

public sealed class PrewarAlertNativeTests : HostFixture
{
    private const string Receiver = "000700:Test.esm";

    [Fact]
    public void SetRadioOnAndIsRadioOnDriveTheLoopingRefState()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var refSpec = TestHosts.Stub("ObjectReference", null,
            "Function SetRadioOn(Bool abOn) native",
            "Bool Function IsRadioOn() native");
        var callerSpec = new ScriptSpec("RadioCaller",
            "Scriptname RadioCaller\n" +
            "ObjectReference Property Receiver Auto\n" +
            "Bool Property Before Auto\n" +
            "Bool Property After Auto\n" +
            "Function Run()\n" +
            "  Before = Receiver.IsRadioOn()\n" +
            "  Receiver.SetRadioOn(True)\n" +
            "  After = Receiver.IsRadioOn()\n" +
            "EndFunction\n" +
            "Function Off()\n" +
            "  Receiver.SetRadioOn(False)\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, refSpec, callerSpec));
        var loops = new LoopingRefs();
        var switched = new List<(string Key, bool On)>();
        var logged = new List<string>();
        var report = new StartupNativeAdapters(host, gate, new StartupHostCallbacks
        {
            Log = logged.Add,
            SetRadioOn = (key, on) =>
            {
                switched.Add((key, on));
                loops.Set(key, on);
            },
            IsRadioOn = loops.IsOn,
        }).Bind();

        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "SetRadioOn" && outcome.State == AdapterState.Bound);
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "IsRadioOn" && outcome.State == AdapterState.Bound);

        var instance = host.Attach("RadioCaller", new Dictionary<string, PapyrusValue>
        {
            ["Receiver"] = PapyrusValue.FromObject(new EngineObjectReference(Receiver)),
        });
        Assert.True(host.Initialize(instance).Completed);

        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "Before", out var before));
        Assert.Equal(false, before);
        Assert.True(host.TryReadScalarProperty(instance, "After", out var after));
        Assert.Equal(true, after);
        Assert.Equal(new[] { (Receiver, true) }, switched);
        Assert.True(loops.IsOn(Receiver));
        Assert.Contains(logged, line => line.Contains($"ObjectReference.SetRadioOn: {Receiver} on"));

        Assert.True(host.RunEvent(instance, "Off").Completed);
        Assert.False(loops.IsOn(Receiver));
        Assert.Equal(new[] { (Receiver, true), (Receiver, false) }, switched);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SirenMarkerEnableAndDisableReachTheReferenceHost(HostKind kind)
    {
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function EnableNoWait(Bool abFadeIn = false) native",
                "Function DisableNoWait(Bool abFadeOut = false) native"),
            new ScriptSpec("SirenCaller",
                "Scriptname SirenCaller\n" +
                "ObjectReference Property Marker Auto\n" +
                "Function StartAlert()\n" +
                "  Marker.EnableNoWait()\n" +
                "EndFunction\n" +
                "Function StopAlert()\n" +
                "  Marker.DisableNoWait()\n" +
                "EndFunction\n")));
        var calls = new List<(string Key, bool Enabled)>();
        new EnableNativeAdapters(host, gate, (key, enabled) => calls.Add((key, enabled))).Bind();
        var instance = host.Attach("SirenCaller", new Dictionary<string, PapyrusValue>
        {
            ["Marker"] = PapyrusValue.FromObject(new EngineObjectReference(Receiver)),
        });
        Assert.True(host.Initialize(instance).Completed);
        var start = host.RunEvent(instance, "StartAlert");
        Assert.True(start.Completed, TestHosts.Describe(host, start));
        var stop = host.RunEvent(instance, "StopAlert");
        Assert.True(stop.Completed, TestHosts.Describe(host, stop));
        Assert.Equal(new[] { (Receiver, true), (Receiver, false) }, calls);
    }

    [Fact]
    public void SetRadioOnWithoutACallbackIsRefusedByTheAdapter()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var refSpec = TestHosts.Stub("ObjectReference", null, "Function SetRadioOn(Bool abOn) native");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, refSpec));
        var report = new StartupNativeAdapters(host, gate, new StartupHostCallbacks()).Bind();

        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "SetRadioOn" && outcome.State == AdapterState.Unsupported);
    }

    [Fact]
    public void LoopingRefsAndCarryStateRaiseOneChangePerRealTransition()
    {
        var loops = new LoopingRefs();
        var loopChanges = new List<(string Key, bool On)>();
        loops.Changed += (key, on) => loopChanges.Add((key, on));

        Assert.False(loops.IsOn(Receiver));
        Assert.True(loops.Set(Receiver, true));
        Assert.False(loops.Set(Receiver, true));
        Assert.True(loops.Set(Receiver, false));
        Assert.Equal(new[] { (Receiver, true), (Receiver, false) }, loopChanges);

        Assert.True(loops.Set(Receiver, true));
        loops.Clear();
        Assert.False(loops.IsOn(Receiver));
        Assert.Equal(new[] { (Receiver, true), (Receiver, false), (Receiver, true), (Receiver, false) }, loopChanges);

        var carried = new CarryState();
        var carryChanges = new List<(string Actor, string? Form)>();
        carried.Changed += (actor, form) => carryChanges.Add((actor, form));
        Assert.True(carried.Set("000A00:Test.esm", "000B00:Test.esm"));
        Assert.False(carried.Set("000A00:Test.esm", "000B00:Test.esm"));
        Assert.True(carried.Clear("000A00:Test.esm"));
        Assert.Equal(new[] { ("000A00:Test.esm", (string?)"000B00:Test.esm"), ("000A00:Test.esm", (string?)null) }, carryChanges);
    }
}

public sealed class ReferenceNativeSelfTests : HostFixture
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "First:Probe.esp");
    private static readonly PapyrusOwnerId Activator = PapyrusOwnerId.ForPlacedReference("Actor:Probe.esp", "Player:Probe.esp");
    private const string Metadata = "[{\"name\":\"ReferenceProbe\",\"properties\":[]}]";

    private static readonly string[] Keys =
    {
        "vm.session.cell_lifecycle",
        "vm.session.activation_routing",
        "vmad.reference_compiled_attachments",
        "vmad.reference_source",
        "owner.engine_identity",
        "event.OnActivate",
        NativeWait.Key,
    };

    private static readonly ScriptSpec FormStub = new("Form", "Scriptname Form\n");

    private static readonly ScriptSpec ObjectReferenceStub = new("ObjectReference",
        "Scriptname ObjectReference\n" +
        "Function Observe(Int value) native\n" +
        "Int Function Wait() native\n");

    private static readonly ScriptSpec ExternalStub = new("External",
        "Scriptname External\n" +
        "Function Observe() global native\n");

    private static EvidenceGate Gate(string? denied = null) => denied is null
        ? TestHosts.Gate(Keys.Select(key => (key, "ENGINE_POLICY")).ToArray())
        : TestHosts.GateDenying(denied, Keys);

    private static ScriptSpec Probe(bool onInit, params string[] body) => new("ReferenceProbe",
        "Scriptname ReferenceProbe extends ObjectReference\n" +
        (onInit ? "Function OnInit()\n" : "Function OnActivate(ObjectReference akActionRef)\n") +
        string.Concat(body.Select(line => "  " + line + "\n")) +
        "EndFunction\n");

    private static ScriptSpec[] Specs(ScriptSpec probe) =>
        new[] { FormStub, ObjectReferenceStub, ExternalStub, probe };

    private GameSession Session(HostKind kind, ScriptSpec probe, EvidenceGate? gate = null)
    {
        var evidence = gate ?? Gate();
        var host = Track(TestHosts.Create(kind, evidence, Specs(probe)));
        return new GameSession(host, evidence);
    }

    private static void AssertStopped(IScriptHost host, VmResult result)
    {
        Assert.False(result.Completed, TestHosts.Describe(host, result));
    }

    public static IEnumerable<object[]> HostAndBool()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new object[] { host[0], false };
            yield return new object[] { host[0], true };
        }
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void AnAttachedReferenceSuppliesItsExplicitOwnerToEngineNatives(HostKind kind, bool onInit)
    {
        var session = Session(kind, Probe(onInit, "Observe(7)"));
        var observed = new List<EngineObjectReference>();
        session.Host.RegisterNative(new NativeId("ObjectReference", "Observe"), (receiver, arguments) =>
        {
            observed.Add(Assert.IsType<EngineObjectReference>(receiver.Reference));
            Assert.Equal(PapyrusValue.FromInt(7), Assert.Single(arguments));
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        var attached = session.AttachReference("Cell", Owner, Metadata);
        Assert.Null(attached.Refusal);
        Assert.True(Assert.Single(attached.Initialization).Completed);
        Assert.Equal(Owner, Assert.Single(attached.Instances).Owner);
        if (!onInit) Assert.Equal(1, session.Activate(Owner, Activator).Delivered);
        var receiver = Assert.Single(observed);
        Assert.Equal(Owner, receiver.Owner);
        Assert.Equal(Owner.Key, receiver.Identity);
        Assert.Equal(0, TestHosts.NativeTargetRefusals(session.Host));
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void SelfReceiverSurvivesLatentCompletionAndExactInstanceReattachment(HostKind kind, bool completeFirst)
    {
        var session = Session(kind, Probe(false, "Int got = Wait()", "Observe(got)"));
        var observed = new List<PapyrusValue>();
        session.Host.RegisterNative(new NativeId("ObjectReference", "Wait"), (receiver, _) =>
        {
            Assert.Equal(Owner, Assert.IsType<EngineObjectReference>(receiver.Reference).Owner);
            throw new NativeWait(42);
        }, NativeTargetKind.EngineObject);
        session.Host.RegisterNative(new NativeId("ObjectReference", "Observe"), (receiver, arguments) =>
        {
            Assert.Equal(Owner, Assert.IsType<EngineObjectReference>(receiver.Reference).Owner);
            observed.Add(Assert.Single(arguments));
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        var instance = Assert.Single(session.AttachReference("Cell", Owner, Metadata).Instances);
        Assert.Equal(1, session.Activate(Owner, Activator).Pending);
        if (completeFirst) Assert.True(session.Host.CompleteLatent(42, PapyrusValue.FromInt(9)));
        session.DetachCell("Cell");
        if (!completeFirst) Assert.True(session.Host.CompleteLatent(42, PapyrusValue.FromInt(9)));
        session.Host.RunStep(32);
        session.ReattachCell("Cell");
        Assert.Same(instance, Assert.Single(session.AttachReference("Cell", Owner, Metadata).Instances));
        session.Host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(9), Assert.Single(observed));
        Assert.Equal(1, session.Events.Pending);
        Assert.Equal(0, session.Events.Delivered);
        Assert.Equal(0, session.Host.WaitingCount);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ScriptInstanceNativesStillReceiveTheOriginalScriptSelf(HostKind kind)
    {
        var session = Session(kind, Probe(false, "Observe(7)"));
        ScriptInstance? observed = null;
        session.Host.RegisterNative(new NativeId("ObjectReference", "Observe"), (self, _) =>
        {
            observed = Assert.IsType<ScriptInstance>(self.Reference);
            return PapyrusValue.None;
        }, NativeTargetKind.ScriptInstance);
        var instance = Assert.Single(session.AttachReference("Cell", Owner, Metadata).Instances);
        Assert.Equal(1, session.Activate(Owner, Activator).Delivered);
        Assert.Same(instance, observed);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void StaticNativesReceiveNoScriptSelf(HostKind kind)
    {
        var session = Session(kind, Probe(false, "External.Observe()"));
        PapyrusValue? observed = null;
        session.Host.RegisterNative(new NativeId("External", "Observe"), (self, _) =>
        {
            observed = self;
            return PapyrusValue.None;
        }, NativeTargetKind.Static);
        Assert.Single(session.AttachReference("Cell", Owner, Metadata).Instances);
        Assert.Equal(1, session.Activate(Owner, Activator).Delivered);
        Assert.Equal(PapyrusValue.None, observed);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AStandaloneScriptCannotFabricateAnEngineReceiver(HostKind kind)
    {
        var session = Session(kind, Probe(false, "Observe(7)"));
        var calls = 0;
        session.Host.RegisterNative(new NativeId("ObjectReference", "Observe"), (_, _) =>
        {
            calls++;
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);
        var instance = session.Host.Attach("ReferenceProbe");
        Assert.True(session.Host.Initialize(instance).Completed);
        var result = session.Host.RunEvent(instance, "OnActivate", PapyrusValue.None);
        AssertStopped(session.Host, result);
        Assert.Equal(0, calls);
        Assert.Equal(1, TestHosts.NativeTargetRefusals(session.Host));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnInvalidOwnerCannotLeaveAnAttachedInstanceBehind(HostKind kind)
    {
        var session = Session(kind, Probe(false, "Observe(7)"));
        Assert.Throws<ArgumentException>(() => session.Host.Attach("ReferenceProbe", owner: default(PapyrusOwnerId)));
        Assert.Empty(session.Host.Instances);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ACellBindingCannotClaimAnotherOwnersReferenceKey(HostKind kind)
    {
        var session = Session(kind, Probe(false, "Observe(7)"));
        Assert.Throws<ArgumentException>(() => session.Cells.Bind("Cell", "another-reference", "ReferenceProbe", owner: Owner));
        Assert.Empty(session.Host.Instances);
        Assert.Equal(0, session.Cells.BoundInstances);
    }
}

public class ReferenceReuseTests
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
    private static readonly PapyrusOwnerId Activator = PapyrusOwnerId.ForPlacedReference("Actor:Probe.esp", "Player:Probe.esp");
    private const string Metadata = "[{\"name\":\"First\",\"properties\":[{\"name\":\"Count\",\"type\":\"Int\",\"value\":\"7\"}]}]";

    [Theory]
    [InlineData(Metadata, true, "Radicle reported a partial reference VMAD decode")]
    [InlineData("[]", false, "the owner is already bound to different compiled script metadata")]
    [InlineData("[{\"name\":\"First\",\"properties\":[]}]", false, "the owner is already bound to different compiled script metadata")]
    [InlineData("[{\"name\":\"First\",\"properties\":[{\"name\":\"Count\",\"type\":\"Int\",\"value\":\"8\"}]}]", false, "the owner is already bound to different compiled script metadata")]
    [InlineData("[{\"name\":\"Second\",\"properties\":[]}]", false, "the owner is already bound to different compiled script metadata")]
    [InlineData("{}", false, "compiled script metadata has an invalid attachment or property shape")]
    [InlineData("[42]", false, "compiled script metadata has an invalid attachment or property shape")]
    [InlineData("[{\"name\":\"First\",\"properties\":[{\"name\":\"Count\",\"type\":\"Array\"}]}]", false, "the owner is already bound to different compiled script metadata")]
    public void CachedAttachmentCannotAcceptConflictingOrRefusedInput(string metadata, bool partial, string refusal)
    {
        foreach (var parked in new[] { false, true })
        {
            using var session = GameSessionTests.Session();
            var original = session.AttachReference("Cell", Owner, Metadata);
            Assert.Null(original.Refusal);
            var instance = Assert.Single(original.Instances);
            if (parked) session.DetachCell("Cell");
            var refused = session.AttachReference("Cell", Owner, metadata, partial);
            Assert.Equal(refusal, refused.Refusal);
            Assert.Empty(refused.Instances);
            Assert.Equal(1, session.RefusedReferences);
            Assert.Same(instance, Assert.Single(session.Host.Instances));
            Assert.Equal(PapyrusValue.FromInt(7), instance.Properties["Count"]);
            Assert.Equal(parked ? 1 : 0, session.Cells.ParkedInstances);
            Assert.Equal(0, session.FailedInitializations);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusedReuseKeepsOriginalCountersWhileTheDetachedWaitResumes(bool completeFirst)
    {
        using var session = GameSessionTests.Session(waiting: true);
        var original = session.AttachReference("Cell", Owner, Metadata);
        var observed = new List<PapyrusValue>();
        session.Host.RegisterNative(new NativeId("External", "Answer"), _ => throw new NativeWait(42));
        session.Host.RegisterNative(new NativeId("External", "Observe"), args =>
        {
            observed.Add(args[0]);
            return PapyrusValue.None;
        });
        Assert.Equal(1, session.Activate(Owner, Activator).Pending);
        session.DetachCell("Cell");
        if (completeFirst) Assert.True(session.Host.CompleteLatent(42, PapyrusValue.FromInt(9)));
        Assert.Equal("the owner is already bound to different compiled script metadata", session.AttachReference("Cell", Owner, "[]").Refusal);
        Assert.Equal(1, session.Host.WaitingCount);
        if (!completeFirst) Assert.True(session.Host.CompleteLatent(42, PapyrusValue.FromInt(9)));
        session.Host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(9), Assert.Single(observed));
        session.ReattachCell("Cell");
        Assert.Same(original, session.AttachReference("Cell", Owner, Metadata));
        session.Host.RunStep(32);
        Assert.Equal(PapyrusValue.FromInt(9), Assert.Single(observed));
        Assert.Equal(1, session.Events.Pending);
        Assert.Equal(0, session.Events.Delivered);
        Assert.Equal(1, session.RefusedReferences);
    }

    [Fact]
    public void EquivalentMetadataStillReusesTheExactBinding()
    {
        using var session = GameSessionTests.Session();
        var original = session.AttachReference("Cell", Owner, Metadata);
        var equivalent = Metadata.Replace("\"7\"", "\"007\"").Replace("{", "{ ");
        Assert.Same(original, session.AttachReference("Cell", Owner, equivalent));
        Assert.Single(session.Host.Instances);
        Assert.Equal(0, session.RefusedReferences);
    }

    [Fact]
    public void AnotherCellCannotClaimTheOriginalOwner()
    {
        using var session = GameSessionTests.Session();
        var original = session.AttachReference("FirstCell", Owner, Metadata);
        Assert.Equal("the owner is already bound to a different cell", session.AttachReference("SecondCell", Owner, Metadata).Refusal);
        Assert.Same(original, session.AttachReference("FirstCell", Owner, Metadata));
        Assert.Single(session.Host.Instances);
        Assert.Equal(1, session.RefusedReferences);
    }
}

public sealed class ReceiverNativeTests : HostFixture
{
    private static readonly PapyrusOwnerId Actor = PapyrusOwnerId.ForPlacedReference("000800:Npcs.esp", "000A00");
    private static readonly PapyrusValue Item = PapyrusValue.FromObject(new EngineObjectReference("000900:Items.esp"));

    private static readonly ScriptSpec FormStub = new("Form", "Scriptname Form\n");

    private static readonly ScriptSpec SourceStub = new("ReceiverSource",
        "Scriptname ReceiverSource\n" +
        "Actor Function Target() global native\n" +
        "Form Function Thing() global native\n" +
        "ObjectReference Function Holder() global native\n" +
        "ObjectReference Function ObjectTarget() global native\n");

    private static ScriptSpec[] Stubs() => new[]
    {
        FormStub,
        new ScriptSpec("ObjectReference", "Scriptname ObjectReference\n"),
        new ScriptSpec("Actor", "Scriptname Actor extends ObjectReference\n" +
            "Int Function Echo(Form akItem) native\n" +
            "Form Function Pass(Form akItem) native\n"),
        SourceStub,
    };

    private static EvidenceGate Gate() => TestHosts.Gate();

    private static PapyrusValue Receiver() => PapyrusValue.FromObject(new EngineObjectReference(Actor));

    private static ScriptSpec Caller(string receiverType, string returnType, params string[] body) => new("Caller",
        "Scriptname Caller\n" +
        (returnType.Length == 0 ? string.Empty : returnType + " ") +
        "Function Run()\n" +
        $"  {receiverType} target = ReceiverSource.{(receiverType == "ObjectReference" ? "ObjectTarget" : "Target")}()\n" +
        string.Concat(body.Select(line => "  " + line + "\n")) +
        "EndFunction\n");

    private IScriptHost PsHost(HostKind kind, EvidenceGate gate, ScriptSpec caller, PapyrusValue receiver,
        PapyrusValue thing, PapyrusValue holder)
    {
        var host = Track(TestHosts.Create(kind, gate, Stubs().Append(caller).ToArray()));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        host.RegisterNative(new NativeId("ReceiverSource", "ObjectTarget"), _ => receiver);
        host.RegisterNative(new NativeId("ReceiverSource", "Thing"), _ => thing);
        host.RegisterNative(new NativeId("ReceiverSource", "Holder"), _ => holder);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AReceiverNativeGetsTheValidatedReceiverThroughBytecode(HostKind kind)
    {
        var receiver = PapyrusValue.FromObject(new EngineObjectReference("000800:Npcs.esp"));
        var host = PsHost(kind, Gate(), Caller("Actor", "Int",
            "Int got = target.Echo(ReceiverSource.Thing())", "Return got"), receiver, Item, PapyrusValue.None);
        PapyrusValue seen = default;
        host.RegisterNative(new NativeId("Actor", "Echo"), (target, arguments) =>
        {
            seen = target;
            Assert.Equal(Item, Assert.Single(arguments));
            return PapyrusValue.FromInt(17);
        }, NativeTargetKind.EngineObject);

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(receiver, seen);
        Assert.Equal(17, result.Value.Integer);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TryRegisterReceiverNativeDoesNotOverwriteABody(HostKind kind)
    {
        var receiver = PapyrusValue.FromObject(new EngineObjectReference("000800:Npcs.esp"));
        var host = PsHost(kind, Gate(), Caller("Actor", "Int",
            "Int got = target.Echo(ReceiverSource.Thing())", "Return got"), receiver, Item, PapyrusValue.None);
        Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> first = (_, _) => PapyrusValue.FromInt(1);
        Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> second = (_, _) => PapyrusValue.FromInt(2);
        Assert.True(host.TryRegisterNative(new NativeId("Actor", "Echo"), first, NativeTargetKind.EngineObject));
        Assert.False(host.TryRegisterNative(new NativeId("Actor", "Echo"), second, NativeTargetKind.EngineObject));
        Assert.Equal(1, Run(host).Value.Integer);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ArgumentOnlyRegistrationsKeepTheirArgumentsAndResult(HostKind kind)
    {
        var host = PsHost(kind, Gate(), Caller("Actor", "Form", "Return target.Pass(ReceiverSource.Thing())"),
            Receiver(), Item, PapyrusValue.None);
        host.RegisterNative(new NativeId("Actor", "Pass"), args => Assert.Single(args), NativeTargetKind.EngineObject);

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(Item, result.Value);
    }
}

public sealed class TeammateNativeAdaptersTests : HostFixture
{
    private static readonly PapyrusOwnerId Companion = PapyrusOwnerId.ForPlacedReference("000800:Base.esp", "000A00");

    private static PapyrusValue Ref(PapyrusOwnerId owner) => PapyrusValue.FromObject(new EngineObjectReference(owner));

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string body)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Actor", null,
                "Function SetPlayerTeammate(bool abTeammate = true, bool abCanDoFavor=true, bool abGivePlayerXP=false) native\n" +
                "bool Function IsPlayerTeammate() native"),
            TestHosts.Stub("ReceiverSource", null, "Actor Function Target() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nBool Function Run()\n  Actor target = ReceiverSource.Target()\n" +
                $"  {body}\n  Return target.IsPlayerTeammate()\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private sealed class TypedTeammateHost : ITeammateNativeHost
    {
        public string? Actor { get; private set; }
        public bool Teammate { get; private set; }
        public bool Xp { get; private set; }
        public void SetTeammate(string actor, bool on) { Actor = actor; Teammate = on; }
        public bool IsTeammate(string actor) => actor == Actor && Teammate;
        public void GiveXp(string actor, bool on) => Xp = on;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TypedHostReceivesTeammateAndXpChanges(HostKind kind)
    {
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Companion), "target.SetPlayerTeammate(True, False, True)");
        var teammate = new TypedTeammateHost();
        var report = new TeammateNativeAdapters(host, gate, teammate).Bind();

        var result = Run(host);

        Assert.Equal(2, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.Equal("000A00", teammate.Actor);
        Assert.True(teammate.Xp);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetPlayerTeammateDefaultsToTrueAndWritesTheStateKeyedByTheReference(HostKind kind)
    {
        var teammates = new HashSet<string>();
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Companion), "target.SetPlayerTeammate()");
        var report = new TeammateNativeAdapters(host, gate, new TeammateNativeHost((key, on) => { if (on) teammates.Add(key); else teammates.Remove(key); }, teammates.Contains)).Bind();

        var result = Run(host);

        Assert.Equal(2, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.Contains("000A00", teammates);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SetPlayerTeammateFalseClearsItAndTheOtherArgumentsAreIgnored(HostKind kind)
    {
        var teammates = new HashSet<string>();
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Companion), "target.SetPlayerTeammate(True, False, True)\n  target.SetPlayerTeammate(False, True)");
        new TeammateNativeAdapters(host, gate, (key, on) => { if (on) teammates.Add(key); else teammates.Remove(key); }, teammates.Contains).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(result.Value.Flag);
        Assert.Empty(teammates);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AScriptPropertyHoldingTheBareReferenceKeyIsTheSameTarget(HostKind kind)
    {
        var teammates = new HashSet<string>();
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("000A00:Base.esp")), "target.SetPlayerTeammate()");
        new TeammateNativeAdapters(host, gate, (key, on) => { if (on) teammates.Add(key); }, teammates.Contains).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "000A00:Base.esp" }, teammates.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnIdentityThatIsNotAReferenceKeyIsRefusedAndWritesNothing(HostKind kind)
    {
        var teammates = new HashSet<string>();
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("no-colon")), "target.SetPlayerTeammate()");
        new TeammateNativeAdapters(host, gate, (key, on) => { if (on) teammates.Add(key); }, teammates.Contains).Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(teammates);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnsupportedReceiverIsNotATeammate(HostKind kind)
    {
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference("no-colon")), "");
        new TeammateNativeAdapters(host, gate, (_, _) => { }, _ => true).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(result.Value.Flag);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnprovenGateStillBindsTheNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "UNPROVEN"));
        var host = Host(kind, gate, Ref(Companion), "target.SetPlayerTeammate()");

        var report = new TeammateNativeAdapters(host, gate, (_, _) => { }, _ => false).Bind();

        Assert.Equal(2, report.Bound);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Bound, outcome.State));
    }

    [Fact]
    public void TheRecordedRegistryApproximatesTheTeammateSystemSoTheGateAllowsAndCountsOneApproximation()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));
        var gate = new EvidenceGate(registry);

        var decision = gate.Gate(TeammateNativeAdapters.SystemKey);

        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(TeammateNativeAdapters.SystemKey));
        Assert.True(decision.Allowed);
        Assert.Equal(1, gate.ApproximationCount);
        Assert.Equal(0, gate.StopCount);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheGivePlayerXpArgumentMarksTheTeammateAndIsDroppedWithTheFlag(HostKind kind)
    {
        var shares = new List<bool>();
        var gate = TestHosts.Gate((TeammateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, Ref(Companion), "target.SetPlayerTeammate(True, False, True)\n  target.SetPlayerTeammate(True)\n  target.SetPlayerTeammate(False, True, True)");
        new TeammateNativeAdapters(host, gate, (_, _) => { }, _ => false, (_, gives) => shares.Add(gives)).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { true, false, false }, shares);
    }
}

public class UiBoxHostTests
{
    private sealed class Host : IUiBoxHost
    {
        public List<string> Presented { get; } = new();
        public int Closed { get; private set; }
        public bool Present(UiBoxRequest request) { Presented.Add(request.Text); return true; }
        public void Close() => Closed++;
    }

    [Fact]
    public void SchedulerUsesHostForPresentationAndClosing()
    {
        var host = new Host();
        var scheduler = new UiBoxScheduler(host);
        Assert.True(scheduler.Enqueue(new UiBoxRequest("first")));
        scheduler.Pump();
        Assert.Equal(new[] { "first" }, host.Presented);
        scheduler.Clear();
        Assert.Equal(1, host.Closed);
    }
}

public sealed class UiMenuAdoptionTests
{
    private static readonly NativeId[] UiNatives =
    [
        new("Debug", "Notification"), new("Debug", "MessageBox"), new("Message", "Show"), new("UI", "OpenMenu"), new("UI", "IsMenuOpen"),
        new("UI", "Get"), new("UI", "Set"), new("UI", "Invoke"), new("Game", "IsInMenuMode"), new("Game", "RequestSave"), new("Game", "RequestAutoSave"),
    ];

    [Fact]
    public void NoUiMessageOrSaveNativeIsAdoptedAndNoGeneratedAdapterTakesTheUiMenuService()
    {
        foreach (var native in UiNatives)
        {
            Assert.DoesNotContain(native, CoreServiceNativeAdapters.Adopted);
            Assert.DoesNotContain(native, QuestSceneNativeAdapters.Adopted);
            Assert.DoesNotContain(native, InventoryServiceNativeAdapters.Adopted);
            Assert.DoesNotContain(native, EquipmentServiceNativeAdapters.Adopted);
        }
        var adapters = new[] { typeof(CoreServiceNativeAdapters), typeof(QuestSceneNativeAdapters), typeof(InventoryServiceNativeAdapters), typeof(EquipmentServiceNativeAdapters) };
        var takingTheMenuService = adapters
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(method => method.GetCustomAttribute<PapyrusNativeAttribute>() is not null)
            .Where(method => method.GetParameters().Any(parameter => parameter.ParameterType == typeof(IUiMenuService)));
        Assert.Empty(takingTheMenuService);
    }
}

public class UiServicesTests : HostFixture
{
    private const string DebugStub =
        "Scriptname Debug\n" +
        "Function Notification(String asNotification) global native\n" +
        "Function MessageBox(String asMessage) global native\n";

    private const string MessageStub =
        "Scriptname Message\n" +
        "Int Function Show(String asText) global native\n";

    private const string UiStub =
        "Scriptname UI\n" +
        "Function OpenMenu(String asMenu) global native\n" +
        "Bool Function IsMenuOpen(String asMenu) global native\n" +
        "Int Function Get(String asMenu, String asPath) global native\n" +
        "Function Set(String asMenu, String asPath, Int aiValue) global native\n" +
        "Int Function Invoke(String asMenu, String asPath, Int aiValue) global native\n";

    private const string ProbeStub =
        "Scriptname Probe\n" +
        "Function Report(Int aiValue) global native\n";

    private const string AskScript =
        "Function Ask()\n" +
        "  Int choice = Message.Show(\"pick\")\n" +
        "  Probe.Report(choice)\n" +
        "EndFunction\n";

    private static readonly (string Key, string Status)[] Rows =
    {
        (EvidenceKeys.Frames, "ENGINE_POLICY"),
        (EvidenceKeys.Return, "ENGINE_POLICY"),
        (EvidenceKeys.Parameters, "ENGINE_POLICY"),
        (EvidenceKeys.OnInitBarrier, "ENGINE_POLICY"),
        (EvidenceKeys.EventDuringOnInit, "APPROXIMATED"),
        (EvidenceKeys.SchedulerBudget, "ENGINE_POLICY"),
        (EvidenceKeys.Host, "ENGINE_POLICY"),
        (EvidenceKeys.FailClosed, "ENGINE_POLICY"),
        (EvidenceKeys.NativeTarget, "ENGINE_POLICY"),
        (ScriptOverrideRegistry.Key, "ENGINE_POLICY"),
        (NativeWait.Key, "APPROXIMATED"),
        (UiServices.BindingKey, "PROVEN"),
        (UiServices.LatentKey, "PROVEN"),
        (UiServices.MenuKey, "PROVEN"),
    };

    private static EvidenceGate Gate(params (string Key, string Status)[] overrides)
    {
        var rows = Rows.ToDictionary(row => row.Key, row => row.Status, StringComparer.Ordinal);
        foreach (var pair in overrides)
        {
            rows[pair.Key] = pair.Status;
        }
        var entries = rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Value}\"}}");
        return new EvidenceGate(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", entries)}]}}"));
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body, bool withUi = true, string messageStub = MessageStub)
    {
        var scripts = new List<ScriptSpec>
        {
            new ScriptSpec("UiScript", "Scriptname UiScript\n" + body),
            new ScriptSpec("Debug", DebugStub),
            new ScriptSpec("Message", messageStub),
            new ScriptSpec("Probe", ProbeStub),
        };
        if (withUi)
        {
            scripts.Add(new ScriptSpec("UI", UiStub));
        }
        return Track(TestHosts.Create(kind, gate, scripts.ToArray()));
    }

    private static List<long> Reports(IScriptHost host)
    {
        var values = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Report"), arguments =>
        {
            values.Add(arguments[0].Integer);
            return PapyrusValue.None;
        });
        return values;
    }

    private static void Run(IScriptHost host)
    {
        for (var step = 0; step < 10; ++step)
        {
            host.RunStep(512);
        }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MessageShowWithTheRealFloatArgumentsStillWaitsForTheAnswer(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript.Replace("Message.Show(\"pick\")", "Message.Show(1.5)"), true,
            "Scriptname Message\nInt Function Show(Float afArg1 = 0.0) global native\n");
        var reported = Reports(host);
        var service = new RecordingUiService();
        new UiServices(host, service, gate).Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        var asked = host.RunEvent(instance, "Ask");

        Assert.Equal(VmStopReason.Waiting, asked.Reason);
        Assert.Equal(new[] { "" }, service.Shown);

        service.Answers[0](-1);
        Run(host);

        Assert.Equal(new long[] { -1 }, reported);
    }

    private const string MessageFormBody = "Message Property Box Auto\nFunction Ask()\n  Int choice = Box.Show(1.5)\n  Probe.Report(choice)\nEndFunction\n";

    private const string MessageFormStub = "Scriptname Message\nInt Function Show(Float afArg1 = 0.0) native\n";

    private static IReadOnlyDictionary<string, PapyrusValue> BoxOf(string key) =>
        new Dictionary<string, PapyrusValue> { ["Box"] = PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Message" }) };

    [Fact]
    public void MessageShowOnAMessageFormShowsTheTextOfItsRecord()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate, MessageFormBody, true, MessageFormStub);
        var reported = Reports(host);
        var service = new RecordingUiService();
        new UiServices(host, service, gate, messageText: key => key == "0A1B2C:Test.esm" ? "You are now a companion." : null).Attach();
        var instance = host.Attach("UiScript", BoxOf("0A1B2C:Test.esm"));
        Assert.True(host.Initialize(instance).Completed);

        var asked = host.RunEvent(instance, "Ask");

        Assert.Equal(VmStopReason.Waiting, asked.Reason);
        Assert.Equal(new[] { "You are now a companion." }, service.Shown);
        service.Answers[0](1);
        Run(host);
        Assert.Equal(new long[] { 1 }, reported);
    }

    [Fact]
    public void ACornerMessageShowsAsANoticeWithItsNumbersFilledInAndDoesNotWait()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate, MessageFormBody, true, MessageFormStub);
        var reported = Reports(host);
        var service = new RecordingUiService();
        new UiServices(host, service, gate, messageText: _ => "%.0f caps, %.2f%% done, %.0f left.", cornerMessage: key => key == "0A1B2C:Test.esm").Attach();
        var instance = host.Attach("UiScript", BoxOf("0A1B2C:Test.esm"));
        Assert.True(host.Initialize(instance).Completed);

        var asked = host.RunEvent(instance, "Ask");

        Assert.True(asked.Completed);
        Assert.Equal(new long[] { -1 }, reported);
        Assert.Equal(new[] { "2 caps, 0.00% done, 0 left." }, service.Notifications);
        Assert.Empty(service.Shown);
    }

    private sealed class MessageState : IScriptHostStateService
    {
        public long? Token;
        public IReadOnlyList<double>? Numbers;

        public (int Mode, string? Female, string? Male) RaceMenu;

        public long? BeginMessageShow(string? receiverIdentity, string? explicitText, IReadOnlyList<double> numbers)
        {
            Numbers = numbers;
            return Token;
        }

        public void ShowRaceMenu(int mode, string? femaleSpouse = null, string? maleSpouse = null) => RaceMenu = (mode, femaleSpouse, maleSpouse);
    }

    [Fact]
    public void TheHostStateRaceMenuTakesItsModeAndOnlyValidSpouseReferences()
    {
        var state = new MessageState();
        var wife = EngineValue.FromReference(new EngineRefHandle("000A01:Test.esm"));
        var husband = EngineValue.FromReference(new EngineRefHandle("000A02:Test.esm"));

        ScriptHostLatentNativeAdapters.ShowRaceMenu(state, [EngineValue.None, EngineValue.FromInt(1), wife, husband]);
        Assert.Equal((1, "000A01:Test.esm", "000A02:Test.esm"), state.RaceMenu);

        ScriptHostLatentNativeAdapters.ShowRaceMenu(state, [EngineValue.None, EngineValue.FromInt(0), EngineValue.FromReference(EngineRefHandle.Empty), EngineValue.FromInt(5)]);
        Assert.Equal((0, (string?)null, (string?)null), state.RaceMenu);

        ScriptHostLatentNativeAdapters.ShowRaceMenu(state, [EngineValue.None, EngineValue.FromInt(2), wife]);
        Assert.Equal((2, "000A01:Test.esm", (string?)null), state.RaceMenu);

        Assert.Throws<InvalidOperationException>(() => ScriptHostLatentNativeAdapters.ShowRaceMenu(state,
            [EngineValue.None, EngineValue.None, EngineValue.None, EngineValue.None, EngineValue.None, EngineValue.None]));
    }

    [Fact]
    public void TheHostStateMessageShowPassesItsNumbersAndOnlyWaitsForABox()
    {
        var state = new MessageState();
        EngineValue[] arguments = [EngineValue.FromInt(3), EngineValue.FromFloat(1.5)];

        Assert.Equal(-1, ScriptHostLatentNativeAdapters.Show(state, EngineValue.None, arguments));
        Assert.Equal(new[] { 3.0, 1.5 }, state.Numbers);
        state.Token = 7;
        Assert.Throws<NativeWait>(() => ScriptHostLatentNativeAdapters.Show(state, EngineValue.None, arguments));
    }

    private const string HelpFormStub =
        "Scriptname Message\n" +
        "Function ShowAsHelpMessage(String asEvent, Float afDuration, Float afInterval, Int aiMaxTimes, String asContext = \"\", Int aiPriority = 0) native\n" +
        "Function UnshowAsHelpMessage() native\n" +
        "Function ClearHelpMessages() native global\n";

    [Fact]
    public void AHelpMessageCarriesItsRecordTextAndTimingAndUnshowHidesThatMessage()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate,
            "Message Property Box Auto\n" +
            "Function Help()\n  Box.ShowAsHelpMessage(\"Activate\", 8.0, 30.0, 3, \"Gameplay\", 2)\nEndFunction\n" +
            "Function Short()\n  Box.ShowAsHelpMessage(\"Jump\", 5.0, 0.0, 1)\nEndFunction\n" +
            "Function Done()\n  Box.UnshowAsHelpMessage()\nEndFunction\n" +
            "Function Clear()\n  Message.ClearHelpMessages()\nEndFunction\n", true, HelpFormStub);
        var service = new RecordingUiService();
        new UiServices(host, service, gate, messageText: key => key == "0A1B2C:Test.esm" ? "Press Activate to open the door." : null).Attach();
        var instance = host.Attach("UiScript", BoxOf("0A1B2C:Test.esm"));
        Assert.True(host.Initialize(instance).Completed);

        Assert.True(host.RunEvent(instance, "Help").Completed);
        Assert.True(host.RunEvent(instance, "Short").Completed);
        Assert.True(host.RunEvent(instance, "Done").Completed);
        Assert.True(host.RunEvent(instance, "Clear").Completed);

        Assert.Equal(new[]
        {
            new HelpMessage("0A1B2C:Test.esm", "Press Activate to open the door.", "Activate", 8, 30, 3, "Gameplay", 2),
            new HelpMessage("0A1B2C:Test.esm", "Press Activate to open the door.", "Jump", 5, 0, 1, "", 0),
        }, service.Help.Select(help => help with { Source = default }));
        Assert.Equal(new[] { "0A1B2C:Test.esm" }, service.HiddenHelp);
        Assert.Equal(1, service.HelpClears);
        Assert.Empty(service.Shown);
    }

    [Fact]
    public void TutorialEventsReachTheRegisteredScriptOncePerRegistrationWithTheFinishedMessage()
    {
        var gate = Gate((ScriptEventNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            new ScriptSpec("Message", HelpFormStub),
            new ScriptSpec("Probe", ProbeStub),
            TestHosts.Stub("ScriptObject", null, "Function RegisterForTutorialEvent(String asEventName) native"),
            new ScriptSpec("TutorialListener",
                "Scriptname TutorialListener extends ScriptObject\n" +
                "Message Property Box Auto\n" +
                "Message Property Other Auto\n" +
                "Function Setup()\n" +
                "  RegisterForTutorialEvent(\"LooksMenuFaceModeEntered\")\n" +
                "  RegisterForTutorialEvent(\"MessageDoneDisplaying\")\n" +
                "  Box.ShowAsHelpMessage(\"Activate\", 8.0, 0.0, 1)\n" +
                "EndFunction\n" +
                "Event OnTutorialEvent(String asEventName, Message aMessage)\n" +
                "  If asEventName == \"LooksMenuFaceModeEntered\"\n" +
                "    Probe.Report(1)\n" +
                "    Return\n" +
                "  EndIf\n" +
                "  If aMessage == Box\n" +
                "    Probe.Report(2)\n" +
                "  Else\n" +
                "    Probe.Report(3)\n" +
                "  EndIf\n" +
                "  RegisterForTutorialEvent(\"MessageDoneDisplaying\")\n" +
                "EndEvent\n")));
        var reported = Reports(host);
        var service = new RecordingUiService();
        new UiServices(host, service, gate, messageText: _ => "tip").Attach();
        var registrations = new EventRegistrations();
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();
        var tutorials = new PlayerSessionEvents(registrations);
        var properties = new Dictionary<string, PapyrusValue>(BoxOf("0A1B2C:Test.esm"))
        {
            ["Other"] = BoxOf("0D4E5F:Test.esm")["Box"],
        };
        var instance = host.Attach("TutorialListener", properties);
        Assert.True(host.Initialize(instance).Completed);
        var setup = host.RunEvent(instance, "Setup");
        Assert.True(setup.Completed, TestHosts.Describe(host, setup));
        var shown = Assert.Single(service.Help).Source;

        tutorials.Raise("NobodyRegisteredThis");
        Assert.Equal(0, tutorials.Drain(host, 0));
        tutorials.Raise("LooksMenuFaceModeEntered");
        tutorials.Raise("LooksMenuFaceModeEntered");
        Assert.Equal(1, tutorials.Drain(host, 0));
        tutorials.Raise("MessageDoneDisplaying", shown);
        Assert.Equal(1, tutorials.Drain(host, 0));
        tutorials.Raise("MessageDoneDisplaying", properties["Other"]);
        Assert.Equal(1, tutorials.Drain(host, 0));
        Assert.Equal(new long[] { 1, 2, 3 }, reported);
    }

    [Fact]
    public void ATutorialEventWhoseHandlerFailsStaysRegistered()
    {
        var gate = Gate((ScriptEventNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            new ScriptSpec("Message", HelpFormStub),
            TestHosts.Stub("ScriptObject", null, "Function RegisterForTutorialEvent(String asEventName) native"),
            new ScriptSpec("BrokenListener",
                "Scriptname BrokenListener extends ScriptObject\n" +
                "Function NobodyBindsThis() native\n" +
                "Function Setup()\n" +
                "  RegisterForTutorialEvent(\"LooksMenuFaceModeEntered\")\n" +
                "EndFunction\n" +
                "Event OnTutorialEvent(String asEventName, Message aMessage)\n" +
                "  NobodyBindsThis()\n" +
                "EndEvent\n")));
        var registrations = new EventRegistrations();
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();
        var tutorials = new PlayerSessionEvents(registrations);
        var instance = host.Attach("BrokenListener", new Dictionary<string, PapyrusValue>());
        Assert.True(host.Initialize(instance).Completed);
        var setup = host.RunEvent(instance, "Setup");
        Assert.True(setup.Completed, TestHosts.Describe(host, setup));

        tutorials.Raise("LooksMenuFaceModeEntered");

        Assert.Equal(0, tutorials.Drain(host, 0));
        Assert.Single(registrations.Of(ScriptEventNativeAdapters.TutorialKind));
    }

    [Fact]
    public void MessageShowOnAMessageFormOffersTheButtonsOfItsRecord()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate, MessageFormBody, true, MessageFormStub);
        var service = new RecordingUiService();
        new UiServices(host, service, gate, messageButtons: key => key == "0A1B2C:Test.esm" ? new[] { "Yes", "No" } : null).Attach();
        var instance = host.Attach("UiScript", BoxOf("0A1B2C:Test.esm"));
        Assert.True(host.Initialize(instance).Completed);

        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Ask").Reason);

        Assert.Equal(new[] { "Yes", "No" }, Assert.Single(service.ShownButtons));
    }

    [Fact]
    public void ABoxKeepsEachButtonsRecordIndexAndFallsBackToOk()
    {
        Assert.Equal(new[] { ("Yes", 0), ("No", 2) }, new UiBoxRequest("ask", buttons: new[] { "Yes", " ", "No" }).Choices);
        Assert.Equal(new[] { ("OK", 0) }, new UiBoxRequest("tell").Choices);
    }

    [Fact]
    public void MessageShowOnAMessageFormWithNoRecordTextShowsAnEmptyBox()
    {
        var gate = Gate();
        var host = Host(HostKind.Radicle, gate, MessageFormBody, true, MessageFormStub);
        var service = new RecordingUiService();
        new UiServices(host, service, gate, messageText: _ => null).Attach();
        var instance = host.Attach("UiScript", BoxOf("0A1B2C:Test.esm"));
        Assert.True(host.Initialize(instance).Completed);

        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Ask").Reason);

        Assert.Equal(new[] { "" }, service.Shown);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MessageShowWaitsForTheAnswerAndReturnsIt(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript);
        var reported = Reports(host);
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        var asked = host.RunEvent(instance, "Ask");

        Assert.Equal(VmStopReason.Waiting, asked.Reason);
        Assert.Equal(new[] { "pick" }, service.Shown);
        Assert.Empty(reported);

        service.Answers[0](2);
        Run(host);

        Assert.Equal(new long[] { 2 }, reported);
        Assert.Equal(0, services.Refused);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAnswerIsAcceptedOnceAndALaterOneIsCounted(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript);
        var reported = Reports(host);
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Ask").Reason);

        service.Answers[0](2);
        service.Answers[0](3);
        Run(host);

        Assert.Equal(new long[] { 2 }, reported);
        Assert.Equal(1, services.Refused);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAnswerGivenInsideShowMessageIsCountedAndNeverResumes(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript);
        var reported = Reports(host);
        var service = new RecordingUiService { AnswerAtOnce = 1 };
        var services = new UiServices(host, service, gate);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Ask").Reason);
        Run(host);

        Assert.Equal(1, services.Refused);
        Assert.Equal(1, services.Parked);
        Assert.Empty(reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MissingScriptLeavesItsNativesUnbound(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, string.Empty, withUi: false);
        var services = new UiServices(host, new RecordingUiService(), gate);

        var report = services.Attach();

        Assert.Equal(6, report.Bound);
        Assert.Equal(5, report.Blocked);
        Assert.All(report.Natives.Where(native => native.Native.StartsWith("UI.", StringComparison.Ordinal)),
            native => Assert.Contains("no script named UI", native.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheUiServiceSupersedesTheBaseDebugSinks(HostKind kind)
    {
        var gate = Gate((NativeSet.NotificationKey, "ENGINE_POLICY"), (NativeSet.MessageBoxKey, "ENGINE_POLICY"));
        var host = Host(kind, gate,
            "Function Notify()\n" +
            "  Debug.Notification(\"hello\")\n" +
            "EndFunction\n");
        var sinks = new NativeSet(gate);
        sinks.BindBaseSet();
        sinks.Install(host);
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        Assert.True(host.RunEvent(instance, "Notify").Completed);

        Assert.Equal(new[] { "hello" }, service.Notifications);
        Assert.DoesNotContain("notification: hello", sinks.Traces);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void NoUiNativeIsBoundWithoutAService(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, string.Empty);
        var services = new UiServices(host, null, gate);

        var report = services.Attach();

        Assert.Equal(0, report.Bound);
        Assert.Equal(UiServices.Natives.Count, report.Blocked);
        Assert.All(report.Natives, native => Assert.False(native.Bound));
        Assert.All(report.Natives, native => Assert.Contains("no UI service", native.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void NotificationAndMessageBoxReachTheService(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate,
            "Function Notify()\n" +
            "  Debug.Notification(\"hello\")\n" +
            "  Debug.MessageBox(\"world\")\n" +
            "EndFunction\n");
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate);

        Assert.Equal(UiServices.Natives.Count, services.Attach().Bound);

        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Notify").Completed);

        Assert.Equal(new[] { "hello" }, service.Notifications);
        Assert.Equal(new[] { "world" }, service.Messages);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheReportIsDeterministicAndCountsEveryNative(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, string.Empty);
        var services = new UiServices(host, new RecordingUiService(), gate);

        var first = services.Attach();
        var second = services.Attach();

        Assert.Equal(first.Natives.Count, first.Bound + first.Blocked);
        Assert.Equal(first.ToReport(), second.ToReport());
        Assert.Equal(first.Digest(), second.Digest());
        Assert.Equal(64, first.Digest().Length);
        Assert.Equal(UiServices.Natives.Count, first.Bound);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void UiNativesReachTheService(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate,
            "Function Open()\n" +
            "  UI.OpenMenu(\"Inventory\")\n" +
            "EndFunction\n" +
            "Bool Function IsOpen()\n" +
            "  Return UI.IsMenuOpen(\"Inventory\")\n" +
            "EndFunction\n" +
            "Function Write(Int value)\n" +
            "  UI.Set(\"Hud\", \"health\", value)\n" +
            "EndFunction\n" +
            "Int Function Read()\n" +
            "  Return UI.Get(\"Hud\", \"health\")\n" +
            "EndFunction\n" +
            "Int Function Flash()\n" +
            "  Return UI.Invoke(\"Hud\", \"flash\", 7)\n" +
            "EndFunction\n");
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate);
        Assert.Equal(UiServices.Natives.Count, services.Attach().Bound);
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        Assert.True(host.RunEvent(instance, "Open").Completed);
        var open = host.RunEvent(instance, "IsOpen");
        Assert.True(open.Completed);
        Assert.True(open.Value.Flag);
        Assert.True(host.RunEvent(instance, "Write", PapyrusValue.FromInt(40)).Completed);
        var read = host.RunEvent(instance, "Read");
        Assert.True(read.Completed);
        Assert.Equal(40L, read.Value.Integer);
        var flashed = host.RunEvent(instance, "Flash");
        Assert.True(flashed.Completed);
        Assert.Equal(1L, flashed.Value.Integer);

        Assert.Equal(new[] { "Inventory" }, service.Menus);
        var set = Assert.Single(service.Sets);
        Assert.Equal(("Hud", "health"), (set.Menu, set.Path));
        Assert.Equal(40L, set.Value.Integer);
        var call = Assert.Single(service.Invocations);
        Assert.Equal("Hud", call.Item1);
        Assert.Equal("flash", call.Item2, ignoreCase: true);
        Assert.Equal(1, call.Item3);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class MenulessService : MenulessUiService
    {
        public List<string> Texts { get; } = new();

        public override void Notify(string text) => Texts.Add(text);

        public override void MessageBox(string text) => Texts.Add(text);

        public override void ShowMessage(string text, Action<int> answer, System.Threading.CancellationToken cancelled) =>
            Texts.Add(text);

        public override void Terminal(string text) => Texts.Add(text);
    }

    private (IScriptHost Host, ScriptInstance Instance, List<long> Reported, RecordingUiService Service, UiServices Services)
        Parked(HostKind kind, TimeSpan? timeout = null, TimeProvider? clock = null)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript);
        var reported = Reports(host);
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate, timeout, clock);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Ask").Reason);
        return (host, instance, reported, service, services);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ABoxClosedWithoutAChoiceResumesTheScriptWithTheDismissedValue(HostKind kind)
    {
        var (host, _, reported, service, services) = Parked(kind);
        Assert.Equal(1, services.Parked);

        service.Answers[0](UiServices.Dismissed);
        Run(host);

        Assert.Equal(new long[] { UiServices.Dismissed }, reported);
        Assert.Equal(0, services.Parked);
        Assert.Equal(0, services.Refused);
        Assert.False(service.Cancellations[0].IsCancellationRequested);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AWaitPastItsTimeoutIsDismissedAndItsBoxCancelled(HostKind kind)
    {
        var clock = new ManualClock();
        var (host, _, reported, service, services) = Parked(kind, TimeSpan.FromSeconds(30), clock);

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(0, services.Expire());
        Run(host);
        Assert.Empty(reported);
        Assert.Equal(1, services.Parked);
        Assert.False(service.Cancellations[0].IsCancellationRequested);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, services.Expire());
        Run(host);

        Assert.Equal(new long[] { UiServices.Dismissed }, reported);
        Assert.True(service.Cancellations[0].IsCancellationRequested);
        Assert.Equal(0, services.Parked);
        Assert.Equal(1, services.Expired);
        Assert.Equal(0, services.Refused);
        Assert.Equal(0, services.Expire());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAnswerAfterTheTimeoutIsStaleAndNeverResumesTwice(HostKind kind)
    {
        var clock = new ManualClock();
        var (host, _, reported, service, services) = Parked(kind, TimeSpan.FromSeconds(5), clock);
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(1, services.Expire());
        Run(host);

        service.Answers[0](2);
        Run(host);

        Assert.Equal(new long[] { UiServices.Dismissed }, reported);
        Assert.Equal(1, services.Refused);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAnswerThatArrivedTooEarlyIsReleasedByTheTimeout(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript);
        var reported = Reports(host);
        var clock = new ManualClock();
        var service = new RecordingUiService { AnswerAtOnce = 1 };
        var services = new UiServices(host, service, gate, TimeSpan.FromSeconds(10), clock);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Ask").Reason);
        Assert.Equal(1, services.Refused);
        Assert.Equal(1, services.Parked);

        clock.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(1, services.Expire());
        Run(host);

        Assert.Equal(new long[] { UiServices.Dismissed }, reported);
        Assert.Equal(0, services.Parked);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void NoTimeoutMeansAWaitNeverExpires(HostKind kind)
    {
        var clock = new ManualClock();
        var (host, _, reported, _, services) = Parked(kind, null, clock);

        clock.Advance(TimeSpan.FromDays(30));

        Assert.Equal(0, services.Expire());
        Run(host);
        Assert.Empty(reported);
        Assert.Equal(1, services.Parked);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANonPositiveTimeoutIsRejected(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, string.Empty);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new UiServices(host, new RecordingUiService(), gate, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new UiServices(host, new RecordingUiService(), gate, TimeSpan.FromSeconds(-1)));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ShutdownCancelsTheBoxRefusesLaterAnswersAndNewWaits(HostKind kind)
    {
        var (host, _, reported, service, services) = Parked(kind);

        services.Shutdown();

        Assert.True(service.Cancellations[0].IsCancellationRequested);
        Assert.Equal(0, services.Parked);
        Assert.Equal(1, host.WaitingCount);
        service.Answers[0](1);
        Run(host);
        Assert.Empty(reported);
        Assert.Equal(1, services.Refused);

        var later = host.Attach("UiScript");
        Assert.True(host.Initialize(later).Completed);
        Assert.NotEqual(VmStopReason.Waiting, host.RunEvent(later, "Ask").Reason);
        Assert.Equal(new[] { "pick" }, service.Shown);
        Assert.Equal(2, services.Refused);
        services.Shutdown();
        services.Dispose();
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAnswerAfterTheHostIsDisposedIsRefusedWithoutThrowing(HostKind kind)
    {
        var (host, _, _, service, services) = Parked(kind);
        TestHosts.Dispose(host);

        var failure = Xunit.Record.Exception(() => service.Answers[0](1));

        Assert.Null(failure);
        Assert.Equal(1, services.Refused);
        Assert.Equal(0, services.Parked);
        Assert.True(service.Cancellations[0].IsCancellationRequested);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AServiceThatFailsToShowReleasesTheTokenAndFailsTheCall(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, AskScript);
        var reported = Reports(host);
        var service = new RecordingUiService { ShowFailure = new InvalidOperationException("no box") };
        var services = new UiServices(host, service, gate);
        services.Attach();
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        var asked = host.RunEvent(instance, "Ask");
        Run(host);

        Assert.NotEqual(VmStopReason.Waiting, asked.Reason);
        Assert.Equal(0, services.Parked);
        Assert.Equal(1, services.Refused);
        Assert.Empty(reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ATokenFromAnotherUiServicesIsNeverCompleted(HostKind kind)
    {
        var (host, _, reported, service, services) = Parked(kind);
        var other = new UiServices(host, service, Gate());

        Assert.False(other.Complete(services.LastToken, 5));
        Run(host);

        Assert.Equal(1, other.Refused);
        Assert.Empty(reported);
        Assert.Equal(1, services.Parked);
        service.Answers[0](2);
        Run(host);
        Assert.Equal(new long[] { 2 }, reported);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ParkedFollowsTheLifecycleOfTheWait(HostKind kind)
    {
        var (host, _, reported, service, services) = Parked(kind);
        Assert.Equal(1, services.Parked);

        service.Answers[0](0);
        Run(host);

        Assert.Equal(0, services.Parked);
        Assert.Equal(new long[] { 0 }, reported);
        Assert.False(services.Complete(services.LastToken, 0));
        Assert.Equal(1, services.Refused);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TokensNeverRepeatSoASecondServicesOnTheSameHostStillParks(HostKind kind)
    {
        var (host, _, reported, service, first) = Parked(kind);
        first.Shutdown();
        var second = new UiServices(host, service, Gate());
        second.Attach();
        var later = host.Attach("UiScript");
        Assert.True(host.Initialize(later).Completed);

        var asked = host.RunEvent(later, "Ask");

        Assert.Equal(VmStopReason.Waiting, asked.Reason);
        Assert.True(second.LastToken > first.LastToken);
        Assert.Equal(1, second.Parked);
        Assert.Equal(new[] { "pick", "pick" }, service.Shown);
        service.Answers[1](4);
        Run(host);
        Assert.Equal(new long[] { 4 }, reported);
        Assert.Equal(0, second.Refused);
        Assert.Equal(0, second.Parked);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AWaitFromOnInitResumesWhenItsAnswerArrives(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate, "Function OnInit()\n  Int choice = Message.Show(\"boot\")\nEndFunction\n");
        var service = new RecordingUiService();
        var services = new UiServices(host, service, gate);
        services.Attach();
        var instance = host.Attach("UiScript");

        var initialized = host.Initialize(instance);

        Assert.Equal(VmStopReason.Waiting, initialized.Reason);
        Assert.Equal(ScriptLifecycle.Initializing, instance.Lifecycle);
        Assert.Equal(new[] { "boot" }, service.Shown);
        Assert.Equal(1, services.Parked);

        service.Answers[0](1);
        Run(host);

        Assert.Equal(0, services.Refused);
        Assert.Equal(0, services.Parked);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MenuNativesOnAServiceWithoutMenusAnswerBenignDefaultsAndNeverFailTheScript(HostKind kind)
    {
        var gate = Gate();
        var host = Host(kind, gate,
            "Function Open()\n" +
            "  UI.OpenMenu(\"Inventory\")\n" +
            "EndFunction\n" +
            "Bool Function IsOpen()\n" +
            "  Return UI.IsMenuOpen(\"Inventory\")\n" +
            "EndFunction\n" +
            "Function Write()\n" +
            "  UI.Set(\"Hud\", \"health\", 40)\n" +
            "EndFunction\n" +
            "Int Function Read()\n" +
            "  Return UI.Get(\"Hud\", \"health\")\n" +
            "EndFunction\n" +
            "Int Function Flash()\n" +
            "  Return UI.Invoke(\"Hud\", \"flash\", 7)\n" +
            "EndFunction\n");
        var service = new MenulessService();
        var services = new UiServices(host, service, gate);
        Assert.Equal(UiServices.Natives.Count, services.Attach().Bound);
        var instance = host.Attach("UiScript");
        Assert.True(host.Initialize(instance).Completed);

        Assert.True(host.RunEvent(instance, "Open").Completed);
        var open = host.RunEvent(instance, "IsOpen");
        Assert.True(open.Completed);
        Assert.False(open.Value.Flag);
        Assert.True(host.RunEvent(instance, "Write").Completed);
        Assert.True(host.RunEvent(instance, "Read").Completed);
        Assert.True(host.RunEvent(instance, "Flash").Completed);
        Assert.False(service.OpenMenu("Inventory"));
        Assert.Equal(PapyrusValue.None, service.Get("Hud", "health"));
        Assert.Equal(0, services.Refused);
    }
}

public class UiBoxSchedulerTests
{
    private sealed class Probe
    {
        public List<string> Presented { get; } = new();

        public int Closes { get; private set; }

        public bool Busy { get; set; }

        public UiBoxScheduler Scheduler { get; }

        public Probe() => Scheduler = new UiBoxScheduler(Present, () => Closes++);

        private bool Present(UiBoxRequest request)
        {
            if (Busy) return false;
            Presented.Add(request.Text);
            return true;
        }
    }

    private static UiBoxRequest Request(string text, List<int>? answers = null, CancellationToken cancelled = default)
    {
        Action<int>? answer = null;
        if (answers is not null) answer = answers.Add;
        return new UiBoxRequest(text, answer, cancelled);
    }

    [Fact]
    public void BoxesShowOneAtATimeInArrivalOrder()
    {
        var probe = new Probe();
        var first = Request("a");
        var second = Request("b");
        var third = Request("c");
        foreach (var request in new[] { first, second, third }) Assert.True(probe.Scheduler.Enqueue(request));

        probe.Scheduler.Pump();
        probe.Scheduler.Pump();
        Assert.Equal(new[] { "a" }, probe.Presented);
        Assert.Equal(2, probe.Scheduler.Queued);

        probe.Scheduler.Answered(first, 0);
        probe.Scheduler.Pump();
        Assert.Equal(new[] { "a", "b" }, probe.Presented);

        probe.Scheduler.Answered(second, 0);
        probe.Scheduler.Pump();
        Assert.Equal(new[] { "a", "b", "c" }, probe.Presented);
        Assert.Same(third, probe.Scheduler.Active);
        Assert.Equal(0, probe.Scheduler.Queued);
    }

    [Fact]
    public void ABusyControlKeepsTheRequestAtTheFrontUntilItIsFree()
    {
        var probe = new Probe { Busy = true };
        probe.Scheduler.Enqueue(Request("a"));
        probe.Scheduler.Enqueue(Request("b"));

        probe.Scheduler.Pump();
        probe.Scheduler.Pump();
        Assert.Empty(probe.Presented);
        Assert.Null(probe.Scheduler.Active);
        Assert.Equal(2, probe.Scheduler.Queued);

        probe.Busy = false;
        probe.Scheduler.Pump();

        Assert.Equal(new[] { "a" }, probe.Presented);
        Assert.Equal(1, probe.Scheduler.Queued);
    }

    [Fact]
    public void AnAnswerReachesItsRequestOnceAndAStaleAnswerIsIgnored()
    {
        var probe = new Probe();
        var answers = new List<int>();
        var request = Request("a", answers);
        probe.Scheduler.Enqueue(request);
        probe.Scheduler.Pump();

        probe.Scheduler.Answered(request, 3);
        probe.Scheduler.Answered(request, 4);
        probe.Scheduler.Answered(Request("other", answers), 5);

        Assert.Equal(new[] { 3 }, answers);
    }

    [Fact]
    public void ACloseWithoutAnAnswerDismissesTheRequestOnTheNextPump()
    {
        var probe = new Probe();
        var answers = new List<int>();
        var request = Request("a", answers);
        probe.Scheduler.Enqueue(request);
        probe.Scheduler.Enqueue(Request("b"));
        probe.Scheduler.Pump();

        probe.Scheduler.NoteClosed();
        Assert.Empty(answers);
        probe.Scheduler.Pump();

        Assert.Equal(new[] { UiServices.Dismissed }, answers);
        Assert.Equal(new[] { "a", "b" }, probe.Presented);
        probe.Scheduler.Answered(request, 2);
        Assert.Equal(new[] { UiServices.Dismissed }, answers);
    }

    [Fact]
    public void ACloseThatCarriesAnAnswerInTheSameCallStackIsNotADismissal()
    {
        var probe = new Probe();
        var answers = new List<int>();
        var request = Request("a", answers);
        probe.Scheduler.Enqueue(request);
        probe.Scheduler.Pump();

        probe.Scheduler.NoteClosed();
        probe.Scheduler.Answered(request, 2);
        probe.Scheduler.Pump();

        Assert.Equal(new[] { 2 }, answers);
    }

    [Fact]
    public void ACloseWithNothingOpenIsIgnored()
    {
        var probe = new Probe();
        probe.Scheduler.NoteClosed();
        var answers = new List<int>();
        probe.Scheduler.Enqueue(Request("a", answers));

        probe.Scheduler.Pump();
        probe.Scheduler.Pump();

        Assert.Empty(answers);
        Assert.Equal(new[] { "a" }, probe.Presented);
    }

    [Fact]
    public void ACancelledQueuedRequestIsSkippedAndNeverAnswered()
    {
        var probe = new Probe();
        using var source = new CancellationTokenSource();
        var answers = new List<int>();
        var first = Request("a");
        probe.Scheduler.Enqueue(first);
        probe.Scheduler.Enqueue(Request("b", answers, source.Token));
        probe.Scheduler.Enqueue(Request("c"));
        probe.Scheduler.Pump();

        source.Cancel();
        probe.Scheduler.Answered(first, 0);
        probe.Scheduler.Pump();

        Assert.Equal(new[] { "a", "c" }, probe.Presented);
        Assert.Empty(answers);
        Assert.Equal(0, probe.Closes);
    }

    [Fact]
    public void ACancelledOpenRequestClosesItsBoxAndTheNextOneShowsAtOnce()
    {
        var probe = new Probe();
        using var source = new CancellationTokenSource();
        var answers = new List<int>();
        var request = Request("a", answers, source.Token);
        probe.Scheduler.Enqueue(request);
        probe.Scheduler.Enqueue(Request("b"));
        probe.Scheduler.Pump();

        source.Cancel();
        probe.Scheduler.Pump();
        probe.Scheduler.Answered(request, 1);

        Assert.Equal(1, probe.Closes);
        Assert.Equal(new[] { "a", "b" }, probe.Presented);
        Assert.Empty(answers);
    }

    [Fact]
    public void AnAnswerGivenAfterCancellationIsDroppedWithoutClosingTwice()
    {
        var probe = new Probe();
        using var source = new CancellationTokenSource();
        var answers = new List<int>();
        var request = Request("a", answers, source.Token);
        probe.Scheduler.Enqueue(request);
        probe.Scheduler.Pump();

        source.Cancel();
        probe.Scheduler.Answered(request, 1);
        probe.Scheduler.Pump();

        Assert.Empty(answers);
        Assert.Equal(0, probe.Closes);
        Assert.Null(probe.Scheduler.Active);
    }

    [Fact]
    public void ClearClosesTheOpenBoxDropsTheQueueAnswersNothingAndRefusesNewRequests()
    {
        var probe = new Probe();
        var answers = new List<int>();
        var first = Request("a", answers);
        probe.Scheduler.Enqueue(first);
        probe.Scheduler.Enqueue(Request("b", answers));
        probe.Scheduler.Pump();

        probe.Scheduler.Clear();
        probe.Scheduler.Answered(first, 1);
        probe.Scheduler.Pump();

        Assert.Equal(1, probe.Closes);
        Assert.Equal(new[] { "a" }, probe.Presented);
        Assert.Empty(answers);
        Assert.Equal(0, probe.Scheduler.Queued);
        Assert.False(probe.Scheduler.Enqueue(Request("c")));
    }

    [Fact]
    public void ARequestThePresenterRejectsWithAnExceptionIsDismissedNotRetried()
    {
        var answers = new List<int>();
        var calls = 0;
        var scheduler = new UiBoxScheduler(_ =>
        {
            calls++;
            throw new InvalidOperationException("no control");
        }, () => { });
        scheduler.Enqueue(Request("a", answers));

        Assert.Throws<InvalidOperationException>(scheduler.Pump);
        scheduler.Pump();

        Assert.Equal(1, calls);
        Assert.Equal(new[] { UiServices.Dismissed }, answers);
        Assert.Equal(0, scheduler.Queued);
    }

    [Fact]
    public void RequestsFromManyThreadsAreAllAnsweredExactlyOnce()
    {
        var probe = new Probe();
        var answered = new List<int>();
        var gate = new object();
        Parallel.For(0, UiBoxScheduler.MaxQueued, index =>
        {
            var request = new UiBoxRequest($"box{index}", choice =>
            {
                lock (gate) answered.Add(choice);
            });
            Assert.True(probe.Scheduler.Enqueue(request));
        });
        Assert.Equal(UiBoxScheduler.MaxQueued, probe.Scheduler.Queued);

        for (var guard = 0; guard < 1000 && (probe.Scheduler.Queued > 0 || probe.Scheduler.Active is not null); ++guard)
        {
            probe.Scheduler.Pump();
            if (probe.Scheduler.Active is { } active) probe.Scheduler.Answered(active, probe.Presented.Count);
        }

        Assert.Equal(UiBoxScheduler.MaxQueued, probe.Presented.Count);
        Assert.Equal(UiBoxScheduler.MaxQueued, probe.Presented.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, UiBoxScheduler.MaxQueued), answered.OrderBy(value => value));
    }

    [Fact]
    public void TheQueueIsBoundedAndTheRefusalsAreCounted()
    {
        var probe = new Probe();
        for (var index = 0; index < UiBoxScheduler.MaxQueued; ++index)
            Assert.True(probe.Scheduler.Enqueue(Request($"box{index}")));

        Assert.False(probe.Scheduler.Enqueue(Request("over")));
        Assert.False(probe.Scheduler.Enqueue(Request("over again")));

        Assert.Equal(UiBoxScheduler.MaxQueued, probe.Scheduler.Queued);
        Assert.Equal(2, probe.Scheduler.Dropped);

        probe.Scheduler.Pump();

        Assert.Equal(UiBoxScheduler.MaxQueued - 1, probe.Scheduler.Queued);
        Assert.True(probe.Scheduler.Enqueue(Request("room again")));
        Assert.Equal(2, probe.Scheduler.Dropped);
        Assert.Equal(64, UiBoxScheduler.MaxQueued);
    }

    [Fact]
    public void ABusyControlCannotLetTheQueueGrowPastTheBound()
    {
        var probe = new Probe { Busy = true };
        var accepted = 0;
        for (var index = 0; index < 200; ++index)
        {
            probe.Scheduler.Pump();
            if (probe.Scheduler.Enqueue(Request($"box{index}"))) accepted++;
        }

        Assert.Equal(UiBoxScheduler.MaxQueued, accepted);
        Assert.Equal(200 - UiBoxScheduler.MaxQueued, probe.Scheduler.Dropped);
        Assert.Equal(UiBoxScheduler.MaxQueued, probe.Scheduler.Queued);
    }
}

public sealed class XpNativeAdaptersTests : HostFixture
{
    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body) => Track(TestHosts.Create(kind, gate,
        TestHosts.Stub("Game", null,
            "Function RewardPlayerXP(int auiXPAmount, bool abDirect = false) native global\n" +
            "int Function GetXPForLevel(int auiLevel) native global"),
        new ScriptSpec("Caller", $"Scriptname Caller\nInt Function Run()\n  {body}\nEndFunction\n")));

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RewardPlayerXPReachesTheStoreAndGetXPForLevelAnswersFromTheCurve(HostKind kind)
    {
        var rewards = new List<(long Amount, bool Direct)>();
        var gate = TestHosts.Gate((XpNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Host(kind, gate, "Game.RewardPlayerXP(40)\n  Game.RewardPlayerXP(25, True)\n  Return Game.GetXPForLevel(3)");
        var report = new XpNativeAdapters(host, gate, (amount, direct) => rewards.Add((amount, direct)), level => level * 100L).Bind();

        var result = Run(host);

        Assert.Equal(2, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(300, result.Value.Integer);
        Assert.Equal(new[] { (40L, false), (25L, true) }, rewards);
    }

    [Fact]
    public void TheRecordedRegistryApproximatesTheXpSystem()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));

        Assert.Equal(EvidenceStatus.Approximated, registry.StatusFor(XpNativeAdapters.SystemKey));
    }
}

public sealed class CoreServiceAdoptionTests : HostFixture
{
    private static readonly NativeId Create = new("InputEnableLayer", "Create");
    private static readonly NativeId EnableMovement = new("InputEnableLayer", "EnableMovement");

    private sealed class Rig
    {
        public required RadicleScriptHost Host { get; init; }
        public required FactionService Factions { get; init; }
        public required InputLayerService Layers { get; init; }
        public required FastTravelState LegacyTravel { get; init; }
        public required IEngineServices Services { get; init; }
        public int LegacyCreates;
        public int LegacyMovement;

        public void BindLegacy()
        {
            new FastTravelNativeAdapters(Host, TestHosts.DefaultGate(), LegacyTravel, _ => true).Bind();
            Host.TryRegisterNative(Create, _ =>
            {
                LegacyCreates++;
                return PapyrusValue.FromObject(new EngineObjectReference("InputEnableLayer:900") { ScriptType = "InputEnableLayer" });
            });
            Host.TryRegisterNative(EnableMovement, (_, _) => { LegacyMovement++; return PapyrusValue.None; }, NativeTargetKind.EngineObject);
        }
    }

    private Rig NewRig()
    {
        var faction = TestHosts.Stub("Faction", null,
            "Function ModCrimeGold(Int amount, Bool violent = false) native",
            "Function SetCrimeGold(Int amount) native",
            "Function SetCrimeGoldViolent(Int amount) native",
            "Int Function GetCrimeGold() native",
            "Int Function GetCrimeGoldNonViolent() native",
            "Int Function GetCrimeGoldViolent() native");
        var game = TestHosts.Stub("Game", null,
            "Function EnableFastTravel(Bool enabled = true) global native",
            "Bool Function IsFastTravelEnabled() global native");
        var reference = TestHosts.Stub("ObjectReference", null);
        var input = TestHosts.Stub("InputEnableLayer", null,
            "InputEnableLayer Function Create() global native",
            "Function EnableMovement(Bool enabled = true) native");
        var user = new ScriptSpec("CoreAdoptionUser", "Scriptname CoreAdoptionUser\n" +
            "Faction Property Crime Auto\nInt Property Total Auto\nInt Property Plain Auto\nInt Property Violent Auto\nBool Property Travel Auto\n" +
            "Event OnInit()\n  Crime.ModCrimeGold(10)\n  Crime.ModCrimeGold(5, true)\n  Crime.SetCrimeGold(20)\n  Crime.SetCrimeGoldViolent(8)\n" +
            "  Total = Crime.GetCrimeGold()\n  Plain = Crime.GetCrimeGoldNonViolent()\n  Violent = Crime.GetCrimeGoldViolent()\n" +
            "  Game.EnableFastTravel(false)\n  Travel = Game.IsFastTravelEnabled()\n" +
            "  InputEnableLayer layer = InputEnableLayer.Create()\n  layer.EnableMovement(false)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), faction, game, reference, input, user));
        var factions = new FactionService();
        var layers = new InputLayerService();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), factions, layers, new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        return new Rig
        {
            Host = host, Factions = factions, Layers = layers, Services = services,
            LegacyTravel = new FastTravelState(_ => null),
        };
    }

    private static void Run(Rig rig, out ScriptInstance instance)
    {
        instance = rig.Host.Attach("CoreAdoptionUser", new Dictionary<string, PapyrusValue>
        {
            ["Crime"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm")),
        });
        Assert.True(rig.Host.Initialize(instance).Completed, instance.Failure);
    }

    [Fact]
    public void AdoptedFactionAndInputNativesDispatchThroughTheServicesAfterLegacyBinding()
    {
        var rig = NewRig();
        rig.BindLegacy();
        CoreServiceAdoption.Enable(rig.Host, rig.Services);
        Run(rig, out var instance);

        Assert.True(rig.Host.TryReadScalarProperty(instance, "Total", out var total));
        Assert.Equal(28, total);
        Assert.True(rig.Host.TryReadScalarProperty(instance, "Plain", out var plain));
        Assert.Equal(20, plain);
        Assert.True(rig.Host.TryReadScalarProperty(instance, "Violent", out var violent));
        Assert.Equal(8, violent);
        Assert.Equal(20, rig.Factions.GetCrimeGold("000100:Fallout4.esm"));
        Assert.Equal(8, rig.Factions.GetCrimeGold("000100:Fallout4.esm", violent: true));
        Assert.True(rig.Host.TryReadScalarProperty(instance, "Travel", out var travel));
        Assert.Equal(false, travel);
        Assert.False(rig.Layers.IsFastTravelEnabled());
        Assert.True(rig.LegacyTravel.Enabled);
        Assert.Equal(0, rig.LegacyCreates);
        Assert.True(rig.Layers.SetLayerFlags(1, InputLayerFlags.None));
    }

    [Fact]
    public void LayerNativesThatTolerateAMissingLayerDispatchThroughTheService()
    {
        var rig = NewRig();
        rig.BindLegacy();
        CoreServiceAdoption.Enable(rig.Host, rig.Services);
        Run(rig, out _);

        Assert.Contains(EnableMovement, CoreServiceNativeAdapters.Adopted);
        Assert.Contains(new NativeId("InputEnableLayer", "Delete"), CoreServiceNativeAdapters.Adopted);
        Assert.Contains(new NativeId("InputEnableLayer", "Reset"), CoreServiceNativeAdapters.Adopted);
        Assert.Contains(new NativeId("InputEnableLayer", "EnableCamSwitch"), CoreServiceNativeAdapters.Adopted);
        Assert.Equal(0, rig.LegacyMovement);
        Assert.False(rig.Layers.IsControlEnabled(InputLayerFlags.Movement));
    }

    [Fact]
    public void EnablingBeforeTheLegacyBindersRegistersGeneratedNativesDirectly()
    {
        var rig = NewRig();
        CoreServiceAdoption.Enable(rig.Host, rig.Services);
        rig.BindLegacy();
        Run(rig, out _);

        Assert.Equal(0, rig.LegacyCreates);
        Assert.Equal(0, rig.LegacyMovement);
        Assert.True(rig.LegacyTravel.Enabled);
        Assert.False(rig.Layers.IsFastTravelEnabled());
        Assert.True(rig.Layers.SetLayerFlags(1, InputLayerFlags.None));
    }

    [Fact]
    public void RawEnableBeforeLegacyBindingThrowsForANativeWithNoRegistration()
    {
        var rig = NewRig();
        var ex = Assert.Throws<InvalidOperationException>(() => rig.Host.EnableGeneratedDispatch(rig.Services, [Create]));
        Assert.Contains("no registration", ex.Message);
    }
}

public sealed class StartupAndOpeningNativeAdaptersTests : HostFixture
{
    private sealed class DifficultyHost : IStartupNativeHost
    {
        public void Log(string message) { }
        public bool HasDifficulty => true;
        public int Difficulty() => 6;
        public bool HasIsPluginInstalled => false;
        public bool IsPluginInstalled(string arg0) => false;
        public bool HasSetPlayerAiDriven => false;
        public void SetPlayerAiDriven(bool arg0) => throw new InvalidOperationException();
        public bool HasRequestAutoSave => false;
        public void RequestAutoSave() => throw new InvalidOperationException();
        public bool HasRequestSave => false;
        public void RequestSave() => throw new InvalidOperationException();
        public bool HasIsInMenuMode => false;
        public bool IsInMenuMode() => false;
        public bool HasStopSoundInstance => false;
        public void StopSoundInstance(int arg0) => throw new InvalidOperationException();
        public bool HasSetCamSwitch => false;
        public void SetCamSwitch(string arg0, bool arg1) => throw new InvalidOperationException();
        public bool HasSetMusicType => false;
        public void SetMusicType(string arg0, bool arg1) => throw new InvalidOperationException();
        public bool HasChangeImageSpace => false;
        public void ChangeImageSpace(string? arg0, bool arg1, double arg2) => throw new InvalidOperationException();
        public bool HasPopImageSpace => false;
        public void PopImageSpace(string arg0, string? arg1, double arg2) => throw new InvalidOperationException();
        public bool HasPreloadTargetArea => false;
        public void PreloadTargetArea(string arg0) => throw new InvalidOperationException();
        public bool HasSetRadioOn => false;
        public void SetRadioOn(string arg0, bool arg1) => throw new InvalidOperationException();
        public bool HasIsRadioOn => false;
        public bool IsRadioOn(string arg0) => false;
        public bool HasHasDirectLos => false;
        public bool HasDirectLos(string arg0, string arg1, string arg2, string arg3) => false;
        public bool HasIsTalking => false;
        public bool IsTalking(string arg0) => false;
        public bool HasMergeNamingRules => false;
        public void MergeNamingRules(string arg0, string arg1) => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData("ChangeAnimArchetype")]
    [InlineData("ChangeAnimFaceArchetype")]
    [InlineData("ChangeAnimFlavor")]
    [InlineData("SetLookAt")]
    [InlineData("ClearLookAt")]
    [InlineData("SnapIntoInteraction")]
    [InlineData("SetOutfit")]
    public void UnsupportedActorPresentationLogsAndContinuesThroughTheHost(string function)
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var returnsBool = function is "ChangeAnimArchetype" or "ChangeAnimFlavor";
        var actorSpec = TestHosts.Stub("Actor", null, $"{(returnsBool ? "Bool " : "")}Function {function}() native");
        var callerSpec = new ScriptSpec("PresentationCaller",
            "Scriptname PresentationCaller\n" +
            $"Bool Function Run()\n  Actor subject = Probe.Subject()\n" +
            (returnsBool ? $"  return subject.{function}()\n" : $"  subject.{function}()\n  return false\n") + "EndFunction\n");
        var probeSpec = TestHosts.Stub("Probe", null, "Actor Function Subject() global native");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, actorSpec, probeSpec, callerSpec));
        host.RegisterNative(new NativeId("Probe", "Subject"), _ => PapyrusValue.FromObject(new EngineObjectReference("010002:Fallout4.esm")));
        var logged = new List<string>();
        var report = new ChargenNativeAdapters(host, gate, (_, _, _) => true, logged.Add).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == function && outcome.State == AdapterState.Unsupported);
        var instance = host.Attach("PresentationCaller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(result.Value.Flag);
        Assert.Contains(logged, line => line.Contains($"Actor.{function} is not supported"));
    }

    private sealed class RecordingPresentation(bool applies) : IActorPresentationHost
    {
        public List<string> Calls { get; } = new();
        public bool ChangeAnimArchetype(string actor, string? keyword) { Calls.Add($"arch|{actor}|{keyword}"); return applies; }
        public bool ChangeAnimFaceArchetype(string actor, string? keyword) { Calls.Add($"face|{actor}|{keyword}"); return applies; }
        public bool ChangeAnimFlavor(string actor, string? keyword) { Calls.Add($"flavor|{actor}|{keyword}"); return applies; }
        public bool SnapIntoInteraction(string actor, string target) { Calls.Add($"snap|{actor}|{target}"); return applies; }
        public bool SetOutfit(string actor, string? outfit, bool sleep) { Calls.Add($"outfit|{actor}|{outfit}|{sleep}"); return applies; }
    }

    [Theory]
    [InlineData("ChangeAnimArchetype", true, "arch|010002:Fallout4.esm|")]
    [InlineData("ChangeAnimArchetype", false, "arch|010002:Fallout4.esm|")]
    [InlineData("ChangeAnimFaceArchetype", true, "face|010002:Fallout4.esm|")]
    [InlineData("ChangeAnimFlavor", true, "flavor|010002:Fallout4.esm|")]
    [InlineData("SetOutfit", true, "outfit|010002:Fallout4.esm||False")]
    public void ConnectedActorPresentationHostReceivesTheActorPresentationNatives(string function, bool applies, string expectedCall)
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var returnsBool = function is "ChangeAnimArchetype" or "ChangeAnimFlavor";
        var actorSpec = TestHosts.Stub("Actor", null, $"{(returnsBool ? "Bool " : "")}Function {function}() native");
        var callerSpec = new ScriptSpec("PresentationCaller",
            "Scriptname PresentationCaller\n" +
            $"Bool Function Run()\n  Actor subject = Probe.Subject()\n" +
            (returnsBool ? $"  return subject.{function}()\n" : $"  subject.{function}()\n  return true\n") + "EndFunction\n");
        var probeSpec = TestHosts.Stub("Probe", null, "Actor Function Subject() global native");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, actorSpec, probeSpec, callerSpec));
        host.RegisterNative(new NativeId("Probe", "Subject"), _ => PapyrusValue.FromObject(new EngineObjectReference("010002:Fallout4.esm")));
        var logged = new List<string>();
        var presentation = new RecordingPresentation(applies);
        var context = new ChargenHostContext { MoveTo = (_, _, _) => true, Log = logged.Add, Presentation = presentation };
        var report = new ChargenNativeAdapters(host, gate, context).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == function && outcome.State == AdapterState.Bound);
        var instance = host.Attach("PresentationCaller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { expectedCall }, presentation.Calls);
        Assert.Equal(returnsBool ? applies : true, result.Value.Flag);
        Assert.DoesNotContain(logged, line => line.Contains("no actor presentation host"));
        Assert.Equal(!applies, logged.Any(line => line.Contains("not loaded; nothing applied")));
    }

    [Fact]
    public void ActorPresentationStoreKeepsPerActorStateCaseInsensitively()
    {
        var store = new ActorPresentationStore();
        Assert.Null(store.Get("0A7D38:Fallout4.esm").FaceArchetype);
        store.Update("0A7D38:Fallout4.esm", state => state with { FaceArchetype = "Face1", AnimFlavor = "Flavor1" });
        store.Update("0a7d38:fallout4.esm", state => state with { AnimArchetype = "Arch1" });
        var state = store.Get("0A7D38:FALLOUT4.ESM");
        Assert.Equal(("Face1", "Flavor1", "Arch1"), (state.FaceArchetype, state.AnimFlavor, state.AnimArchetype));
        Assert.Single(store.Snapshot());
        store.Clear();
        Assert.Empty(store.Snapshot());
    }

    private sealed class FakeLeveledItemSource(string listKey) : ILeveledListSource
    {
        public LeveledListInfo? List(string key) =>
            string.Equals(key, listKey, StringComparison.OrdinalIgnoreCase)
                ? new LeveledListInfo(LeveledListKind.Item, LeveledListFlags.None, 0, Array.Empty<int>())
                : null;
        public LeveledPickCountOutcome Pick(string key, uint level, ulong seed, LeveledFlagsOverride flags) =>
            new(LeveledPickReason.NoEntryAtLevel, 0, 0, 0, Array.Empty<Radicle.Interop.FormKey>(), Array.Empty<ushort>());
        public string? ZoneKey { get; init; }
        public EncounterZoneInfo? Zone(string zoneKey) =>
            string.Equals(zoneKey, ZoneKey, StringComparison.OrdinalIgnoreCase)
                ? new EncounterZoneInfo(zoneKey, 10, 20, EncounterZoneFlags.None)
                : null;
        public int? HoursToRespawnCell => null;
        public int? HoursToRespawnCellCleared => null;
    }

    [Fact]
    public void SupplementNativesBindUsingGamePadSetDestroyedAndLeveledItemAddForm()
    {
        var gate = TestHosts.DefaultGate();
        var gameSpec = TestHosts.Stub("Game", null, "Bool Function UsingGamePad() global native");
        var formSpec = TestHosts.Stub("Form");
        var refSpec = TestHosts.Stub("ObjectReference", "Form",
            "Function SetDestroyed(Bool abDestroyed = true) native",
            "Bool Function IsDestroyed() native");
        var leveledSpec = TestHosts.Stub("LeveledItem", "Form",
            "Function AddForm(Form apForm, Int auiLevel, Int auiCount) native",
            "Function Revert() native");
        var callerSpec = new ScriptSpec("SupplementCaller",
            "Scriptname SupplementCaller\n" +
            "ObjectReference Property Target Auto\n" +
            "LeveledItem Property Loot Auto\n" +
            "Form Property Item Auto\n" +
            "Bool Property Pad Auto\n" +
            "Bool Property DestroyedAfterSet Auto\n" +
            "Bool Property DestroyedAfterClear Auto\n" +
            "Function Run()\n" +
            "  Pad = Game.UsingGamePad()\n" +
            "  Target.SetDestroyed(true)\n" +
            "  DestroyedAfterSet = Target.IsDestroyed()\n" +
            "  Target.SetDestroyed(false)\n" +
            "  DestroyedAfterClear = Target.IsDestroyed()\n" +
            "  Loot.AddForm(Item, 3, 2)\n" +
            "EndFunction\n" +
            "Function ResetLoot()\n" +
            "  Loot.Revert()\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, formSpec, refSpec, leveledSpec, callerSpec));
        const string listKey = "010010:Fallout4.esm";
        const string itemKey = "010020:Fallout4.esm";
        var source = new FakeLeveledItemSource(listKey);
        var leveled = new LeveledListRuntime(source, new EncounterZoneRuntime(source));
        var logs = new List<string>();
        var adapter = new SupplementNativeAdapters(host, logs.Add, () => leveled);
        adapter.Bind();

        var instance = host.Attach("SupplementCaller", new Dictionary<string, PapyrusValue>
        {
            ["Target"] = PapyrusValue.FromObject(new EngineObjectReference("03C10F:DLCCoast.esm")),
            ["Loot"] = PapyrusValue.FromObject(new EngineObjectReference(listKey)),
            ["Item"] = PapyrusValue.FromObject(new EngineObjectReference(itemKey)),
        });
        Assert.True(host.Initialize(instance).Completed);
        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "Pad", out var pad));
        Assert.Equal(false, pad);
        Assert.True(host.TryReadScalarProperty(instance, "DestroyedAfterSet", out var destroyedAfterSet));
        Assert.Equal(true, destroyedAfterSet);
        Assert.True(host.TryReadScalarProperty(instance, "DestroyedAfterClear", out var destroyedAfterClear));
        Assert.Equal(false, destroyedAfterClear);
        var entry = Assert.Single(leveled.AddedEntries(listKey));
        Assert.Equal((itemKey, 3, 2), (entry.Form, entry.Level, entry.Count));

        var reset = host.RunEvent(instance, "ResetLoot");
        Assert.True(reset.Completed, TestHosts.Describe(host, reset));
        Assert.Empty(leveled.AddedEntries(listKey));
    }

    [Fact]
    public void EncounterZoneResetClearsTheStoredLevelAndMarksTheZone()
    {
        var gate = TestHosts.DefaultGate();
        var formSpec = TestHosts.Stub("Form");
        var zoneSpec = TestHosts.Stub("EncounterZone", "Form", "Function Reset() native");
        var callerSpec = new ScriptSpec("ZoneCaller",
            "Scriptname ZoneCaller\n" +
            "EncounterZone Property Zone Auto\n" +
            "Function Run()\n" +
            "  Zone.Reset()\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, formSpec, zoneSpec, callerSpec));
        const string zoneKey = "010030:Fallout4.esm";
        var source = new FakeLeveledItemSource("010010:Fallout4.esm") { ZoneKey = zoneKey };
        var leveled = new LeveledListRuntime(source, new EncounterZoneRuntime(source));
        Assert.True(leveled.Zones.Determine(zoneKey, 15, 1));
        var logs = new List<string>();
        new SupplementNativeAdapters(host, logs.Add, () => leveled).Bind();

        var instance = host.Attach("ZoneCaller", new Dictionary<string, PapyrusValue>
        {
            ["Zone"] = PapyrusValue.FromObject(new EngineObjectReference(zoneKey)),
        });
        Assert.True(host.Initialize(instance).Completed);
        var run = host.RunEvent(instance, "Run");

        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.Null(leveled.Zones.LockOf(zoneKey));
        Assert.True(leveled.Zones.IsResetPending(zoneKey));
        Assert.Empty(logs);
    }

    [Fact]
    public void WeatherClassificationAndTheFatigueWarningReachTheirSinks()
    {
        var gate = TestHosts.DefaultGate();
        var formSpec = TestHosts.Stub("Form");
        var weatherSpec = TestHosts.Stub("Weather", "Form", "int Function GetClassification() native");
        var gameSpec = TestHosts.Stub("Game", null, "Function ShowFatigueWarningOnHUD() native global");
        var callerSpec = new ScriptSpec("SkyCaller",
            "Scriptname SkyCaller\n" +
            "Weather Property Sky Auto\n" +
            "int Property Kind Auto\n" +
            "Function Run()\n" +
            "  Kind = Sky.GetClassification()\n" +
            "  Game.ShowFatigueWarningOnHUD()\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, formSpec, weatherSpec, gameSpec, callerSpec));
        const string weatherKey = "010040:Fallout4.esm";
        var asked = new List<string>();
        var warnings = 0;
        new SupplementNativeAdapters(host, _ => { }, classifyWeather: key => { asked.Add(key); return 2; }, warnFatigue: () => warnings++).Bind();

        var instance = host.Attach("SkyCaller", new Dictionary<string, PapyrusValue>
        {
            ["Sky"] = PapyrusValue.FromObject(new EngineObjectReference(weatherKey)),
        });
        Assert.True(host.Initialize(instance).Completed);
        var run = host.RunEvent(instance, "Run");

        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "Kind", out var kind));
        Assert.Equal(2, Convert.ToInt32(kind));
        Assert.Equal(new[] { weatherKey }, asked);
        Assert.Equal(1, warnings);
    }

    [Fact]
    public void PresentationCanOwnImageSpaceNativesWithoutStartupConflicts()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate));
        var report = new StartupNativeAdapters(host, gate, new StartupHostCallbacks()).Bind(presentationOwnsImageSpace: true);
        Assert.DoesNotContain(report.Natives, outcome => outcome.Family.Native.Script == "ImageSpaceModifier");
        Assert.True(host.TryRegisterNative(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject));
        Assert.True(host.TryRegisterNative(new NativeId("ImageSpaceModifier", "Remove"), (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject));
        Assert.True(host.TryRegisterNative(new NativeId("ImageSpaceModifier", "RemoveCrossFade"), (_, _) => PapyrusValue.None, NativeTargetKind.Static));
    }

    [Fact]
    public void GameDifficultyUsesTheHostReaderAndRefusesLoudlyWithoutOne()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var gameSpec = TestHosts.Stub("Game", null, "Int Function GetDifficulty() native global");
        var callerSpec = new ScriptSpec("DiffCaller",
            "Scriptname DiffCaller\n" +
            "Int Function Read()\n" +
            "  Return Game.GetDifficulty()\n" +
            "EndFunction\n");

        var missingHost = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, callerSpec));
        var logged = new List<string>();
        var report = new StartupNativeAdapters(missingHost, gate, new StartupHostCallbacks { Log = logged.Add }).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "GetDifficulty" && outcome.State == AdapterState.Unsupported);
        var missingInstance = missingHost.Attach("DiffCaller");
        Assert.True(missingHost.Initialize(missingInstance).Completed);
        var missingResult = missingHost.RunEvent(missingInstance, "Read");
        Assert.False(missingResult.Completed);
        Assert.Contains(logged, line => line.Contains("Game.GetDifficulty is not supported"));

        var customHost = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, callerSpec));
        new StartupNativeAdapters(customHost, gate, new DifficultyHost()).Bind();
        var customInstance = customHost.Attach("DiffCaller");
        Assert.True(customHost.Initialize(customInstance).Completed);
        var customResult = customHost.RunEvent(customInstance, "Read");
        Assert.True(customResult.Completed, TestHosts.Describe(customHost, customResult));
        Assert.Equal(6, customResult.Value.Integer);
    }

    [Fact]
    public void IsPluginInstalledAndNamingRulesMergeUseTheHostCallbacks()
    {
        var gate = TestHosts.DefaultGate();
        var gameSpec = TestHosts.Stub("Game", null, "Bool Function IsPluginInstalled(String asName) native global");
        var rulesSpec = TestHosts.Stub("InstanceNamingRules", null, "Function MergeWith(InstanceNamingRules aSource) native");
        var callerSpec = new ScriptSpec("PluginCaller",
            "Scriptname PluginCaller\n" +
            "InstanceNamingRules Property TargetRules Auto\n" +
            "InstanceNamingRules Property SourceRules Auto\n" +
            "Bool Property HasPresent Auto\n" +
            "Bool Property HasMissing Auto\n" +
            "Event OnInit()\n" +
            "  HasPresent = Game.IsPluginInstalled(\"Addon.esm\")\n" +
            "  HasMissing = Game.IsPluginInstalled(\"Missing.esm\")\n" +
            "  TargetRules.MergeWith(SourceRules)\n" +
            "EndEvent\n" +
            "Function MergeNone()\n" +
            "  TargetRules.MergeWith(None)\n" +
            "EndFunction\n");

        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, gameSpec, rulesSpec, callerSpec));
        var merged = new List<(string Target, string Source)>();
        var adapter = new StartupNativeAdapters(host, gate, new StartupHostCallbacks
        {
            IsPluginInstalled = name => name == "Addon.esm",
            MergeNamingRules = (target, source) => merged.Add((target, source)),
        });
        adapter.Bind();

        var instance = host.Attach("PluginCaller", new Dictionary<string, PapyrusValue>
        {
            ["TargetRules"] = PapyrusValue.FromObject(new EngineObjectReference("000900:Base.esm")),
            ["SourceRules"] = PapyrusValue.FromObject(new EngineObjectReference("000901:Addon.esm")),
        });

        var init = host.Initialize(instance);
        Assert.True(init.Completed, TestHosts.Describe(host, init));
        Assert.True(host.TryReadScalarProperty(instance, "HasPresent", out var present));
        Assert.Equal(true, present);
        Assert.True(host.TryReadScalarProperty(instance, "HasMissing", out var missing));
        Assert.Equal(false, missing);
        Assert.Equal(new[] { ("000900:Base.esm", "000901:Addon.esm") }, merged);
        Assert.False(host.RunEvent(instance, "MergeNone").Completed);
        Assert.Single(merged);
    }

    [Fact]
    public void ScriptEventRegistrationsTrackStatsTutorialDistanceAndInventoryFilters()
    {
        var gate = TestHosts.DefaultGate();
        var formSpec = TestHosts.Stub("Form", "ScriptObject");
        var scriptObjectSpec = TestHosts.Stub("ScriptObject", null,
            "Function RegisterForTrackedStatsEvent(String asStat, Int aiThreshold) native",
            "Function UnregisterForTrackedStatsEvent(String asStat) native",
            "Function RegisterForTutorialEvent(String asEventName) native",
            "Function UnregisterForTutorialEvent(String asEventName) native",
            "Function RegisterForDistanceLessThanEvent(ScriptObject akObj1, ScriptObject akObj2, Float afDistance) native",
            "Function RegisterForDistanceGreaterThanEvent(ScriptObject akObj1, ScriptObject akObj2, Float afDistance) native",
            "Function UnregisterForDistanceEvents(ScriptObject akObj1, ScriptObject akObj2) native",
            "Function AddInventoryEventFilter(Form akFilter) native",
            "Function RemoveInventoryEventFilter(Form akFilter) native",
            "Function RemoveAllInventoryEventFilters() native");
        var listenerSpec = new ScriptSpec("EventSubscriber",
            "Scriptname EventSubscriber extends ScriptObject\n" +
            "Form Property ItemA Auto\n" +
            "Form Property ItemB Auto\n" +
            "Function Subscribe()\n" +
            "  RegisterForTrackedStatsEvent(\"Locations Discovered\", 10)\n" +
            "  RegisterForTutorialEvent(\"TutorialA\")\n" +
            "  RegisterForDistanceLessThanEvent(ItemA, ItemB, 150.0)\n" +
            "  RegisterForDistanceGreaterThanEvent(ItemA, ItemB, 300.0)\n" +
            "  AddInventoryEventFilter(ItemA)\n" +
            "  AddInventoryEventFilter(ItemB)\n" +
            "EndFunction\n" +
            "Function Unsubscribe()\n" +
            "  UnregisterForTrackedStatsEvent(\"Locations Discovered\")\n" +
            "  UnregisterForTutorialEvent(\"TutorialA\")\n" +
            "  UnregisterForDistanceEvents(ItemA, ItemB)\n" +
            "  RemoveInventoryEventFilter(ItemA)\n" +
            "EndFunction\n" +
            "Function ClearFilters()\n" +
            "  RemoveAllInventoryEventFilters()\n" +
            "EndFunction\n");

        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, formSpec, scriptObjectSpec, listenerSpec));
        var registrations = new EventRegistrations();
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();

        var instance = host.Attach("EventSubscriber", new Dictionary<string, PapyrusValue>
        {
            ["ItemA"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Test.esm")),
            ["ItemB"] = PapyrusValue.FromObject(new EngineObjectReference("000101:Test.esm")),
        });
        Assert.True(host.Initialize(instance).Completed);

        var sub = host.RunEvent(instance, "Subscribe");
        Assert.True(sub.Completed, TestHosts.Describe(host, sub));
        Assert.Single(registrations.Of("TrackedStatsEvent"));
        Assert.Single(registrations.Of("TutorialEvent"));
        Assert.Single(registrations.Of("DistanceLessThanEvent"));
        Assert.Single(registrations.Of("DistanceGreaterThanEvent"));
        Assert.Equal(2, registrations.Of("InventoryEventFilter").Count);

        var unsub = host.RunEvent(instance, "Unsubscribe");
        Assert.True(unsub.Completed, TestHosts.Describe(host, unsub));
        Assert.Empty(registrations.Of("TrackedStatsEvent"));
        Assert.Empty(registrations.Of("TutorialEvent"));
        Assert.Empty(registrations.Of("DistanceLessThanEvent"));
        Assert.Empty(registrations.Of("DistanceGreaterThanEvent"));
        Assert.Single(registrations.Of("InventoryEventFilter"));

        var clear = host.RunEvent(instance, "ClearFilters");
        Assert.True(clear.Completed, TestHosts.Describe(host, clear));
        Assert.Empty(registrations.Of("InventoryEventFilter"));
    }

    [Fact]
    public void StartupHostCallbacksReceiveMainframeEffects()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var gameSpec = TestHosts.Stub("Game", null,
            "Function SetPlayerAIDriven(Bool abAIDriven = true) native global",
            "Function RequestAutoSave() native global",
            "Function RequestSave() native global",
            "Bool Function IsInMenuMode() native global");
        var soundSpec = TestHosts.Stub("Sound", null, "Function StopInstance(Int aiPlaybackInstance) native global");
        var layerSpec = TestHosts.Stub("InputEnableLayer", null, "Function EnableCamSwitch(Bool abEnable = true) native");
        var musicSpec = TestHosts.Stub("MusicType", null,
            "Function Add() native",
            "Function Remove() native");
        var refSpec = TestHosts.Stub("ObjectReference", null,
            "Function PreloadTargetArea() native",
            "Bool Function HasDirectLOS(ObjectReference akTarget, String asSourceNode = \"\", String asTargetNode = \"\") native");
        var actorSpec = TestHosts.Stub("Actor", "ObjectReference", "Bool Function IsTalking() native");
        var callerSpec = new ScriptSpec("CoreStateCaller",
            "Scriptname CoreStateCaller\n" +
            "InputEnableLayer Property Layer Auto\n" +
            "MusicType Property Music Auto\n" +
            "ObjectReference Property DoorRef Auto\n" +
            "ObjectReference Property TargetRef Auto\n" +
            "Actor Property Npc Auto\n" +
            "Bool Property SawLos Auto\n" +
            "Bool Property Talking Auto\n" +
            "Bool Property MenuMode Auto\n" +
            "Function Run()\n" +
            "  Game.SetPlayerAIDriven(True)\n" +
            "  Game.RequestAutoSave()\n" +
            "  Game.RequestSave()\n" +
            "  MenuMode = Game.IsInMenuMode()\n" +
            "  Sound.StopInstance(42)\n" +
            "  Layer.EnableCamSwitch(False)\n" +
            "  Music.Add()\n" +
            "  DoorRef.PreloadTargetArea()\n" +
            "  SawLos = DoorRef.HasDirectLOS(TargetRef, \"Head\", \"Torso\")\n" +
            "  Talking = Npc.IsTalking()\n" +
            "EndFunction\n" +
            "Function Cleanup()\n" +
            "  Music.Remove()\n" +
            "  Game.SetPlayerAIDriven(False)\n" +
            "  Layer.EnableCamSwitch(True)\n" +
            "EndFunction\n");

        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            gameSpec, soundSpec, layerSpec, musicSpec, refSpec, actorSpec, callerSpec));
        var ai = new List<bool>();
        var autosaves = 0;
        var saves = 0;
        var stopped = new List<int>();
        var cam = new List<(string, bool)>();
        var music = new List<(string, bool)>();
        var preloaded = new List<string>();
        var callbacks = new StartupHostCallbacks
        {
            SetPlayerAiDriven = ai.Add,
            RequestAutoSave = () => autosaves++,
            RequestSave = () => saves++,
            IsInMenuMode = () => true,
            StopSoundInstance = stopped.Add,
            SetCamSwitch = (layer, enabled) => cam.Add((layer, enabled)),
            SetMusicType = (key, active) => music.Add((key, active)),
            PreloadTargetArea = preloaded.Add,
            SetRadioOn = (_, _) => { },
            IsRadioOn = _ => false,
            HasDirectLos = (viewer, target, from, to) => (viewer, target, from, to) == ("000300:Test.esm", "000301:Test.esm", "Head", "Torso"),
            IsTalking = key => key == "000302:Test.esm",
            Difficulty = () => 2,
            IsPluginInstalled = _ => true,
            MergeNamingRules = (_, _) => { },
        };
        var report = new StartupNativeAdapters(host, gate, callbacks).Bind();
        Assert.Equal(report.Natives.Count, report.Bound);

        var instance = host.Attach("CoreStateCaller", new Dictionary<string, PapyrusValue>
        {
            ["Layer"] = PapyrusValue.FromObject(new EngineObjectReference("InputEnableLayer:1")),
            ["Music"] = PapyrusValue.FromObject(new EngineObjectReference("000201:Test.esm")),
            ["DoorRef"] = PapyrusValue.FromObject(new EngineObjectReference("000300:Test.esm")),
            ["TargetRef"] = PapyrusValue.FromObject(new EngineObjectReference("000301:Test.esm")),
            ["Npc"] = PapyrusValue.FromObject(new EngineObjectReference("000302:Test.esm")),
        });
        Assert.True(host.Initialize(instance).Completed);

        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.Equal(new[] { true }, ai);
        Assert.Equal(1, autosaves);
        Assert.Equal(1, saves);
        Assert.True(host.TryReadScalarProperty(instance, "MenuMode", out var menuMode));
        Assert.Equal(true, menuMode);
        Assert.Equal(new[] { 42 }, stopped);
        Assert.Equal(new[] { ("InputEnableLayer:1", false) }, cam);
        Assert.Equal(new[] { ("000201:Test.esm", true) }, music);
        Assert.Equal(new[] { "000300:Test.esm" }, preloaded);
        Assert.True(host.TryReadScalarProperty(instance, "SawLos", out var los));
        Assert.Equal(true, los);
        Assert.True(host.TryReadScalarProperty(instance, "Talking", out var talking));
        Assert.Equal(true, talking);

        var cleanup = host.RunEvent(instance, "Cleanup");
        Assert.True(cleanup.Completed, TestHosts.Describe(host, cleanup));
        Assert.Equal(new[] { true, false }, ai);
        Assert.Equal(new[] { ("InputEnableLayer:1", false), ("InputEnableLayer:1", true) }, cam);
        Assert.Equal(("000201:Test.esm", false), music[1]);
    }

    [Fact]
    public void ObjectStateBindingReportsEachMissingHostCapability()
    {
        var gate = TestHosts.Gate((ObjectStateNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate));
        IObjectStateNativeHost stateHost = new ObjectStateHostCallbacks { IsLocked = _ => true };

        var report = new ObjectStateNativeAdapters(host, gate, stateHost, _ => { }).Bind();

        Assert.Equal(1, report.Bound);
        Assert.Equal(8, report.Unbound);
        Assert.Equal(AdapterState.Bound, report.Natives.Single(item => item.Family.Native.Function == "IsLocked").State);
        Assert.All(report.Natives.Where(item => item.Family.Native.Function != "IsLocked"), item => Assert.Equal(AdapterState.Unsupported, item.State));
    }

    [Fact]
    public void ObjectStateNativesKeepLocksAndForwardTheRestToHostCallbacks()
    {
        var gate = TestHosts.DefaultGate();
        var msgSpec = TestHosts.Stub("Message");
        var factionSpec = TestHosts.Stub("Faction", null,
            "Function SetEnemy(Faction akOther, Bool abSelfIsNeutralToOther = false, Bool abOtherIsNeutralToSelf = false) native",
            "Function SetAlly(Faction akOther, Bool abSelfIsFriendToOther = false, Bool abOtherIsFriendToSelf = false) native");
        var refSpec = TestHosts.Stub("ObjectReference", null,
            "Function Lock(Bool abLock = true, Bool abAsOwner = false) native",
            "Bool Function IsLocked() native",
            "Bool Function IsLockBroken() native",
            "Int Function GetLockLevel() native",
            "Function SetLockLevel(Int aiLockLevel) native",
            "Function SetActivateTextOverride(Message akText) native",
            "Bool Function PlayGamebryoAnimation(String asAnimation, Bool abStartOver = false, Float afEaseInTime = 0.0) native");
        var callerSpec = new ScriptSpec("ObjectStateCaller",
            "Scriptname ObjectStateCaller\n" +
            "ObjectReference Property DoorRef Auto\n" +
            "Message Property PromptMsg Auto\n" +
            "Faction Property FacA Auto\n" +
            "Faction Property FacB Auto\n" +
            "Bool Property LockedAfter Auto\n" +
            "Bool Property BrokenAfter Auto\n" +
            "Int Property LevelAfter Auto\n" +
            "Bool Property Played Auto\n" +
            "Function Run()\n" +
            "  DoorRef.Lock(True, True)\n" +
            "  DoorRef.SetLockLevel(50)\n" +
            "  LockedAfter = DoorRef.IsLocked()\n" +
            "  BrokenAfter = DoorRef.IsLockBroken()\n" +
            "  LevelAfter = DoorRef.GetLockLevel()\n" +
            "  DoorRef.SetActivateTextOverride(PromptMsg)\n" +
            "  Played = DoorRef.PlayGamebryoAnimation(\"Stage2\", True, 0.25)\n" +
            "  FacA.SetEnemy(FacB, True)\n" +
            "  FacB.SetAlly(FacA)\n" +
            "EndFunction\n" +
            "Function EnemyNone()\n" +
            "  FacA.SetEnemy(None)\n" +
            "EndFunction\n");

        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, msgSpec, factionSpec, refSpec, callerSpec));
        var lockState = new Dictionary<string, bool>();
        var owners = new List<bool>();
        var levels = new List<(string, int)>();
        var texts = new List<(string, string?)>();
        var animations = new List<(string, string, bool, double)>();
        var relations = new List<(string, string, string, bool, bool)>();
        var brokenQueries = new List<string>();
        var adapter = new ObjectStateNativeAdapters(host, gate, new ObjectStateHostCallbacks
        {
            SetLocked = (key, locked, asOwner) =>
            {
                lockState[key] = locked;
                owners.Add(asOwner);
            },
            IsLocked = key => lockState.TryGetValue(key, out var locked) && locked,
            IsLockBroken = key =>
            {
                brokenQueries.Add(key);
                return key == "000500:Test.esm";
            },
            SetLockLevel = (key, level) => levels.Add((key, level)),
            GetLockLevel = key => levels.FindLast(pair => pair.Item1 == key).Item2,
            SetActivateTextOverride = (key, text) => texts.Add((key, text)),
            PlayGamebryoAnimation = (key, name, startOver, ease) =>
            {
                animations.Add((key, name, startOver, ease));
                return true;
            },
            SetFactionRelation = (left, right, relation, self, other) => relations.Add((left, right, relation, self, other)),
        }, _ => { });
        var report = adapter.Bind();
        Assert.Equal(report.Natives.Count, report.Bound);

        var instance = host.Attach("ObjectStateCaller", new Dictionary<string, PapyrusValue>
        {
            ["DoorRef"] = PapyrusValue.FromObject(new EngineObjectReference("000500:Test.esm")),
            ["PromptMsg"] = PapyrusValue.FromObject(new EngineObjectReference("000510:Test.esm")),
            ["FacA"] = PapyrusValue.FromObject(new EngineObjectReference("000530:Test.esm")),
            ["FacB"] = PapyrusValue.FromObject(new EngineObjectReference("000531:Test.esm")),
        });
        Assert.True(host.Initialize(instance).Completed);

        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "LockedAfter", out var locked));
        Assert.Equal(true, locked);
        Assert.True(host.TryReadScalarProperty(instance, "BrokenAfter", out var broken));
        Assert.Equal(true, broken);
        Assert.Equal(new[] { "000500:Test.esm" }, brokenQueries);
        Assert.True(host.TryReadScalarProperty(instance, "LevelAfter", out var levelAfter));
        Assert.Equal(50, levelAfter);
        Assert.True(host.TryReadScalarProperty(instance, "Played", out var played));
        Assert.Equal(true, played);
        Assert.True(lockState["000500:Test.esm"]);
        Assert.Equal(new[] { true }, owners);
        Assert.Equal(new[] { ("000500:Test.esm", 50) }, levels);
        Assert.Equal(new[] { ("000500:Test.esm", (string?)"000510:Test.esm") }, texts);
        Assert.Equal(new[] { ("000500:Test.esm", "Stage2", true, 0.25) }, animations);
        Assert.Equal(new[] { ("000530:Test.esm", "000531:Test.esm", "enemy", true, false), ("000531:Test.esm", "000530:Test.esm", "ally", false, false) }, relations);
        Assert.False(host.RunEvent(instance, "EnemyNone").Completed);
        Assert.Equal(2, relations.Count);
    }
}

public sealed class UnsupportedNativeAdaptersTests : HostFixture
{
    private sealed class WorkshopHost : IReferenceLocationWorkshopHost
    {
        public List<string> Logs { get; } = new();
        public bool IsWithinBuildableArea(string workshopKey, string targetKey) =>
            workshopKey == "000E50:Fallout4.esm" && targetKey == "000F60:Fallout4.esm";
        public void Log(string message) => Logs.Add(message);
    }

    private static readonly NativeId SceneStart = new("Scene", "Start");
    private static readonly (string Script, string Function, string Missing, NativeTargetKind Kind) SceneStartRow = ("Scene", "Start", "scene system", NativeTargetKind.EngineObject);

    private IScriptHost Host(HostKind kind, EvidenceGate gate) => Track(TestHosts.Create(kind, gate,
        TestHosts.Stub("Scene", null, "Function Start() native"),
        TestHosts.Stub("ScriptObject", null, "Function RegisterForCustomEvent(string asEvent) native"),
        TestHosts.Stub("Probe", null, "Scene Function Make() global native"),
        new ScriptSpec("Caller", "Scriptname Caller extends ScriptObject\nFunction Run()\n  Scene target = Probe.Make()\n  target.Start()\nEndFunction\nFunction Register()\n  RegisterForCustomEvent(\"Done\")\nEndFunction\n")));

    private static (IScriptHost Host, AdapterReport Report, List<string> Logged) Setup(UnsupportedNativeAdaptersTests self, HostKind kind)
    {
        var gate = TestHosts.Gate((UnsupportedNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = self.Host(kind, gate);
        host.RegisterNative(new NativeId("Probe", "Make"), _ => PapyrusValue.FromObject(new EngineObjectReference("000A00:Base.esm")));
        var logged = new List<string>();
        var report = new UnsupportedNativeAdapters(host, gate, logged.Add).Bind(new List<(string Script, string Function, string Missing, NativeTargetKind Kind)>
            { SceneStartRow, ("ScriptObject", "RegisterForCustomEvent", "custom event sender", NativeTargetKind.ScriptInstance) });
        return (host, report, logged);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AMemberNativeOnAnEngineObjectStopsAndNamesTheMissingSystem(HostKind kind)
    {
        var (host, report, logged) = Setup(this, kind);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Run");

        Assert.False(result.Completed);
        Assert.All(report.Natives, outcome => Assert.Equal(AdapterState.Unsupported, outcome.State));
        Assert.Equal(new[] { "Scene.Start is not supported: Garden has no scene system" }, logged);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AMemberNativeOnAScriptInstanceStopsAndNamesTheMissingSystem(HostKind kind)
    {
        var (host, _, logged) = Setup(this, kind);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Register");

        Assert.False(result.Completed);
        Assert.Equal(new[] { "ScriptObject.RegisterForCustomEvent is not supported: Garden has no custom event sender" }, logged);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ANativeARealAdapterAlreadyBoundIsNotShadowed(HostKind kind)
    {
        var gate = TestHosts.Gate((UnsupportedNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(kind, gate);
        host.TryRegisterNative(SceneStart, (receiver, arguments) => PapyrusValue.None, NativeTargetKind.EngineObject);

        var report = new UnsupportedNativeAdapters(host, gate, _ => { }).Bind(new[] { SceneStartRow });

        Assert.Equal(AdapterState.Conflict, Assert.Single(report.Natives).State);
    }

    [Fact]
    public void ProductionUnsupportedTableIsEmptyNowThatRefusalStubsAreWired()
    {
        Assert.Empty(UnsupportedNativeAdapters.Table);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ActorRuntimeAndLocationWorkshopNativesWireAllSevenPreviouslyUnsupportedNatives(HostKind kind)
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var done = new List<string>();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Spell", "Form"),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("LocationRefType", "Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function ClearFromOldLocations() native",
                "Function SetLocRefType(Location akLoc, LocationRefType akRefType) native",
                "bool Function IsWithinBuildableArea(ObjectReference akRef) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "bool Function AddSpell(Spell akSpell, bool abVerbose = true) native",
                "Actor[] Function GetAllCombatTargets() native",
                "bool Function IsDoingFavor() native",
                "Function SetDoingFavor(bool abDoingFavor = true, bool abWorkShopMode = false) native"),
            TestHosts.Stub("Probe", null,
                "Actor Function Npc() global native",
                "Spell Function SpellForm() global native",
                "Location Function Loc() global native",
                "LocationRefType Function RefType() global native",
                "ObjectReference Function Workshop() global native",
                "ObjectReference Function Settler() global native",
                "Function Record(string asTag) global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Function Run()\n" +
                "  Actor npc = Probe.Npc()\n" +
                "  bool addedFirst = npc.AddSpell(Probe.SpellForm(), false)\n" +
                "  bool addedSecond = npc.AddSpell(Probe.SpellForm(), false)\n" +
                "  if addedFirst && !addedSecond\n" +
                "    Probe.Record(\"spell_ok\")\n" +
                "  endif\n" +
                "  Actor[] targets = npc.GetAllCombatTargets()\n" +
                "  if targets.Length == 1\n" +
                "    Probe.Record(\"targets\")\n" +
                "  endif\n" +
                "  bool beforeFavor = npc.IsDoingFavor()\n" +
                "  npc.SetDoingFavor(true, true)\n" +
                "  bool duringFavor = npc.IsDoingFavor()\n" +
                "  npc.SetDoingFavor(false, false)\n" +
                "  bool afterFavor = npc.IsDoingFavor()\n" +
                "  if !beforeFavor && duringFavor && !afterFavor\n" +
                "    Probe.Record(\"favor\")\n" +
                "  endif\n" +
                "  ObjectReference settler = Probe.Settler()\n" +
                "  settler.SetLocRefType(Probe.Loc(), Probe.RefType())\n" +
                "  Probe.Record(\"loc_set\")\n" +
                "  settler.ClearFromOldLocations()\n" +
                "  Probe.Record(\"loc_cleared\")\n" +
                "  ObjectReference workshop = Probe.Workshop()\n" +
                "  if workshop.IsWithinBuildableArea(settler) && !workshop.IsWithinBuildableArea(npc)\n" +
                "    Probe.Record(\"buildable\")\n" +
                "  endif\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Npc"), _ => PapyrusValue.FromObject(new EngineObjectReference("000A10:Fallout4.esm") { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "SpellForm"), _ => PapyrusValue.FromObject(new EngineObjectReference("000B20:Fallout4.esm") { ScriptType = "Spell" }));
        host.RegisterNative(new NativeId("Probe", "Loc"), _ => PapyrusValue.FromObject(new EngineObjectReference("000C30:Fallout4.esm") { ScriptType = "Location" }));
        host.RegisterNative(new NativeId("Probe", "RefType"), _ => PapyrusValue.FromObject(new EngineObjectReference("000D40:Fallout4.esm") { ScriptType = "LocationRefType" }));
        host.RegisterNative(new NativeId("Probe", "Workshop"), _ => PapyrusValue.FromObject(new EngineObjectReference("000E50:Fallout4.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Settler"), _ => PapyrusValue.FromObject(new EngineObjectReference("000F60:Fallout4.esm") { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Record"), args => { done.Add(args[0].Text ?? ""); return PapyrusValue.None; });

        var actorOverlay = new ActorRuntimeOverlay();
        var locationOverlay = new LocationRefTypeOverlay();
        var actorReport = new ActorRuntimeNativeAdapters(
            host,
            gate,
            actorOverlay,
            new TestActorStateHost { TargetReader = actorKey => actorKey == "000A10:Fallout4.esm"
                ? new[] { new EngineObjectReference("000999:Fallout4.esm") { ScriptType = "Actor" } }
                : Array.Empty<EngineObjectReference>() }).Bind();
        var workshopHost = new WorkshopHost();
        var refReport = new ReferenceLocationAndWorkshopNativeAdapters(host, gate, workshopHost, locationOverlay).Bind();

        Assert.Equal(9, actorReport.Bound);
        Assert.Equal(0, actorReport.Unbound);
        Assert.Equal(3, refReport.Bound);
        Assert.Equal(0, refReport.Unbound);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "spell_ok", "targets", "favor", "loc_set", "loc_cleared", "buildable" }, done);
        Assert.True(actorOverlay.HasSpell("000A10:Fallout4.esm", "000B20:Fallout4.esm"));
        Assert.False(actorOverlay.IsDoingFavor("000A10:Fallout4.esm"));
        Assert.Empty(locationOverlay.LocationsOf("000F60:Fallout4.esm"));
        Assert.Equal(2, workshopHost.Logs.Count);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Tests;
using Xunit;

public sealed class ActorFactsAdoptionPortTests : HostFixture
{
    private const string BaseNpc = "000C00:Actors.esp";
    private const string OtherNpc = "000C10:Actors.esp";
    private const string Player = "000C01:Actors.esp";
    private const string Npc = "000C02:Actors.esp";
    private const string Missing = "000C03:Actors.esp";
    private const string Elf = "000D01:Actors.esp";
    private const string Raceless = "000C04:Actors.esp";
    private const string Unreadable = ": no live actor or NPC_ record answers for it";

    private const string BaseScript =
        "Scriptname BaseFacts extends ActorBase\n" +
        "Bool Property Flag Auto\n" +
        "Int Property Sex Auto\n" +
        "Function SetE(bool on)\n  SetEssential(on)\nEndFunction\n" +
        "Function SetP(bool on)\n  SetProtected(on)\nEndFunction\n" +
        "Function SetI(bool on)\n  SetInvulnerable(on)\nEndFunction\n" +
        "Function SetEDefault()\n  SetEssential()\nEndFunction\n" +
        "Function SetPDefault()\n  SetProtected()\nEndFunction\n" +
        "Function SetIDefault()\n  SetInvulnerable()\nEndFunction\n" +
        "Function GetE()\n  Flag = IsEssential()\nEndFunction\n" +
        "Function GetP()\n  Flag = IsProtected()\nEndFunction\n" +
        "Function GetI()\n  Flag = IsInvulnerable()\nEndFunction\n" +
        "Function GetU()\n  Flag = IsUnique()\nEndFunction\n" +
        "Function GetS()\n  Sex = GetSex()\nEndFunction\n" +
        "Function SeeRace()\n  Probe.Seen(GetRace())\nEndFunction\n";

    private const string ActorScript =
        "Scriptname ActorFacts extends Actor\n" +
        "Bool Property Flag Auto\n" +
        "Int Property Level Auto\n" +
        "Function GetL()\n  Level = GetLevel()\nEndFunction\n" +
        "Function GetC()\n  Flag = IsChild()\nEndFunction\n" +
        "Function GetSn()\n  Flag = IsSneaking()\nEndFunction\n" +
        "Function GetR()\n  Flag = IsRunning()\nEndFunction\n" +
        "Function GetSp()\n  Flag = IsSprinting()\nEndFunction\n" +
        "Function SeeRace()\n  Probe.Seen(GetRace())\nEndFunction\n" +
        "Function SeeBase()\n  Probe.Seen(GetLeveledActorBase())\nEndFunction\n";

    private static readonly string[] BaseGetters = { "GetE", "GetP", "GetI", "GetU", "GetS" };
    private static readonly string[] ActorGetters = { "GetL", "GetC", "GetSn", "GetR", "GetSp" };

    private sealed class Counted(IActorBaseHost flags, IActorRecordFacts records, IActorMovementHost movement)
        : IActorBaseHost, IActorRecordFacts, IActorMovementHost
    {
        public int Calls { get; private set; }

        public bool TryGetFlag(string baseKey, ActorBaseFlag flag, out bool value)
        {
            Calls++;
            return flags.TryGetFlag(baseKey, flag, out value);
        }

        public bool TrySetFlag(string baseKey, ActorBaseFlag flag, bool value)
        {
            Calls++;
            return flags.TrySetFlag(baseKey, flag, value);
        }

        public bool TryLevelOf(string actorKey, out int level)
        {
            Calls++;
            return records.TryLevelOf(actorKey, out level);
        }

        public bool TryRaceOf(string key, out string? race)
        {
            Calls++;
            return records.TryRaceOf(key, out race);
        }

        public bool TrySexOf(string baseKey, out int sex)
        {
            Calls++;
            return records.TrySexOf(baseKey, out sex);
        }

        public bool TryIsChild(string actorKey, out bool child)
        {
            Calls++;
            return records.TryIsChild(actorKey, out child);
        }

        public bool TryLeveledBaseOf(string actorKey, out string? baseKey)
        {
            Calls++;
            return records.TryLeveledBaseOf(actorKey, out baseKey);
        }

        public bool TryGet(string actorKey, ActorMovementQuery query, out bool value)
        {
            Calls++;
            return movement.TryGet(actorKey, query, out value);
        }
    }

    private sealed class Side
    {
        public Side()
        {
            Store = new ActorBaseFlagStore(
                key => key == BaseNpc ? ActorSpawnRules.UniqueBit | ActorSpawnRules.ProtectedBit : null,
                key => key == BaseNpc ? new[] { Spawned } : Array.Empty<ActorState>());
            Facts.States[Player] = ActorSpawnRules.StateFor(17, null, 100f, ActorProtection.None);
            Facts.Races[Player] = Elf;
            Facts.Races[Raceless] = null;
            Facts.Races[BaseNpc] = Elf;
            Facts.Leveled[Player] = BaseNpc;
            Facts.RaceFlags[Elf] = 1u << 2;
            Facts.BaseFlags[BaseNpc] = ActorSpawnRules.UniqueBit | ActorSpawnRules.FemaleBit;
            Hosts = new Counted(Store, Facts, Movement);
        }

        public ActorState Spawned { get; } = ActorSpawnRules.StateFor(5, null, 100f, ActorProtection.Protected);
        public ActorBaseFlagStore Store { get; }
        public ActorNativeGapTests.Facts Facts { get; } = new();
        public ActorNativeGapTests.Movement Movement { get; } = new() { Player = Player, Sprinting = true };
        public Counted Hosts { get; }
    }

    private sealed record World(RadicleScriptHost Host, Side Ran, Side Idle, int Adopted, List<string> Seen);

    private static double? NoBase(string reference, string value, out string source)
    {
        source = "";
        return null;
    }

    private World Build(bool adopt, bool bareService = false)
    {
        var gate = TestHosts.Gate((ActorBaseNativeAdapters.SystemKey, "ENGINE_POLICY"), (ActorRecordNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (ActorMovementNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Race", "Form"),
            TestHosts.Stub("ActorBase", "Form",
                "Function SetEssential(bool abEssential = true) native",
                "Function SetProtected(bool abProtected = true) native",
                "Function SetInvulnerable(bool abInvulnerable = true) native",
                "bool Function IsEssential() native",
                "bool Function IsProtected() native",
                "bool Function IsInvulnerable() native",
                "bool Function IsUnique() native",
                "int Function GetSex() native",
                "Race Function GetRace() native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "int Function GetLevel() native",
                "Race Function GetRace() native",
                "bool Function IsChild() native",
                "ActorBase Function GetLeveledActorBase() native",
                "bool Function IsSneaking() native",
                "bool Function IsRunning() native",
                "bool Function IsSprinting() native"),
            TestHosts.Stub("Probe", null, "Function Seen(Form akForm) global native"),
            new ScriptSpec("BaseFacts", BaseScript),
            new ScriptSpec("ActorFacts", ActorScript)));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? form.Identity + "|" + form.Owner?.Key + "|" + form.ScriptType : "none");
            return PapyrusValue.None;
        });

        var legacy = new Side();
        var service = new Side();
        IActorStateService actors = bareService
            ? new ActorStateService()
            : new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
                new LiveActorHosts(Facts: new LiveActorFacts(service.Hosts, service.Hosts, service.Hosts)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        Assert.Equal(7, new ActorBaseNativeAdapters(host, gate, legacy.Hosts).Bind().Bound);
        Assert.Equal(6, new ActorRecordNativeAdapters(host, gate, legacy.Hosts).Bind().Bound);
        Assert.Equal(3, new ActorMovementNativeAdapters(host, gate, legacy.Hosts).Bind().Bound);
        var adopted = adopt ? ActorFactsServiceAdoption.Enable(host, services) : 0;
        return adopt ? new World(host, service, legacy, adopted, seen) : new World(host, legacy, service, adopted, seen);
    }

    private static ScriptInstance Base(World world, string key)
    {
        var instance = world.Host.Attach("BaseFacts", owner: PapyrusOwnerId.ForForm(key));
        Assert.True(world.Host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private static ScriptInstance Actor(World world, string reference)
    {
        var instance = world.Host.Attach("ActorFacts", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(world.Host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private static string Step(World world, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = world.Host.RunEvent(instance, function, arguments);
        if (!result.Completed) return "failed: " + world.Host.LastNativeFailure;
        if (!function.StartsWith("Get", StringComparison.Ordinal)) return "ok";
        var read = world.Host.TryReadScalarProperty(instance, function is "GetS" ? "Sex" : function is "GetL" ? "Level" : "Flag", out var value);
        return read ? "ok " + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : "ok unread";
    }

    private static List<string> BaseSteps(World world, string key)
    {
        var npc = Base(world, key);
        var steps = new List<string>();
        void Ask() => steps.AddRange(BaseGetters.Select(getter => getter + " " + Step(world, npc, getter)));
        Ask();
        foreach (var (setter, on) in new[] { ("SetE", true), ("SetP", true), ("SetI", true), ("SetI", false), ("SetP", false), ("SetE", false) })
        {
            steps.Add(setter + " " + Step(world, npc, setter, PapyrusValue.FromBool(on)));
            steps.Add("protection " + world.Ran.Spawned.Protection + " override " + world.Ran.Store.OverriddenProtection(key));
            Ask();
        }
        foreach (var setter in new[] { "SetEDefault", "SetIDefault", "SetPDefault" })
        {
            steps.Add(setter + " " + Step(world, npc, setter));
            steps.Add("protection " + world.Ran.Spawned.Protection + " override " + world.Ran.Store.OverriddenProtection(key));
            Ask();
        }
        return steps;
    }

    private static List<string> ActorSteps(World world, string reference)
    {
        var actor = Actor(world, reference);
        return ActorGetters.Select(getter => getter + " " + Step(world, actor, getter)).ToList();
    }

    private void Same(Func<World, List<string>> steps, Action<string[]> expect)
    {
        var generated = Build(true);
        var legacy = Build(false);
        var ran = steps(generated).ToArray();
        Assert.Equal(16, generated.Adopted);
        Assert.Equal(steps(legacy).ToArray(), ran);
        Assert.True(generated.Ran.Hosts.Calls > 0);
        Assert.Equal(legacy.Ran.Hosts.Calls, generated.Ran.Hosts.Calls);
        Assert.Equal(0, generated.Idle.Hosts.Calls);
        Assert.Equal(0, legacy.Idle.Hosts.Calls);
        Assert.Equal(ActorProtection.Protected, generated.Idle.Spawned.Protection);
        Assert.Null(generated.Idle.Store.OverriddenProtection(BaseNpc));
        expect(ran);
    }

    [Fact]
    public void ActorBaseFlagsAndSexGoThroughTheActorStateServiceWithTheLegacyAnswers()
    {
        Same(world => BaseSteps(world, BaseNpc), steps =>
        {
            Assert.Equal(new[] { "GetE ok False", "GetP ok True", "GetI ok False", "GetU ok True", "GetS ok 1" }, steps.Take(5).ToArray());
            Assert.Equal("SetE ok", steps[5]);
            Assert.Equal("protection Essential override Essential", steps[6]);
            Assert.Equal("GetE ok True", steps[7]);
            Assert.Equal("GetP ok False", steps[8]);
            Assert.Contains("protection Invulnerable override Invulnerable", steps);
            Assert.Equal("GetP ok True", steps[^4]);
            Assert.Equal("GetI ok True", steps[^3]);
            Assert.DoesNotContain(steps, step => step.Contains("failed", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ActorBaseNativesRefuseABaseWithNoNpcRecordWithTheLegacyText()
    {
        Same(world => BaseSteps(world, OtherNpc), steps =>
        {
            Assert.Equal("GetE failed: ActorBase.IsEssential found no NPC record for " + OtherNpc, steps[0]);
            Assert.Equal("GetU failed: ActorBase.IsUnique found no NPC record for " + OtherNpc, steps[3]);
            Assert.Equal("GetS failed: ActorBase.GetSex cannot read " + OtherNpc + ": no live actor or NPC_ record answers for it", steps[4]);
            Assert.Equal("SetE failed: ActorBase.SetEssential found no NPC record for " + OtherNpc, steps[5]);
            Assert.Contains("SetPDefault failed: ActorBase.SetProtected found no NPC record for " + OtherNpc, steps);
            Assert.Contains("SetIDefault failed: ActorBase.SetInvulnerable found no NPC record for " + OtherNpc, steps);
            Assert.DoesNotContain(steps, step => step.Contains(" ok", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ActorLevelChildAndMovementGoThroughTheActorStateServiceWithTheLegacyAnswers()
    {
        Same(world => ActorSteps(world, Player), steps =>
            Assert.Equal(new[] { "GetL ok 17", "GetC ok True", "GetSn ok False", "GetR ok False", "GetSp ok True" }, steps));
    }

    [Fact]
    public void IsWeaponDrawnAnswersFromThePlayersWeaponNotTheLocomotionMode()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle,
            TestHosts.Gate((ActorMovementNativeAdapters.SystemKey, "ENGINE_POLICY")),
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", "bool Function IsWeaponDrawn() native"),
            new ScriptSpec("Armed",
                "Scriptname Armed extends Actor\n" +
                "Bool Property Drawn Auto\n" +
                "Function Ask()\n  Drawn = IsWeaponDrawn()\nEndFunction\n")));
        var side = new Side();
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
            new LiveActorHosts(Facts: new LiveActorFacts(side.Hosts, side.Hosts, side.Hosts)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("Actor", "IsWeaponDrawn"), services, NativeTargetKind.EngineObject));
        var player = host.Attach("Armed", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, Player));
        Assert.True(host.Initialize(player).Completed, player.Failure);

        foreach (var drawn in new[] { false, true })
        {
            side.Movement.WeaponDrawn = drawn;
            Assert.True(host.RunEvent(player, "Ask").Completed, player.Failure);
            Assert.True(host.TryReadScalarProperty(player, "Drawn", out var value));
            Assert.Equal(drawn, Convert.ToBoolean(value, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void ActorNativesRefuseAnActorNothingAnswersForWithTheLegacyText()
    {
        Same(world => ActorSteps(world, Missing).Concat(ActorSteps(world, Npc)).ToList(), steps =>
            Assert.Equal(new[]
            {
                "GetL failed: Actor.GetLevel cannot read " + Missing + ": no live actor or NPC_ record answers for it",
                "GetC failed: Actor.IsChild cannot read " + Missing + ": no live actor or NPC_ record answers for it",
                "GetSn ok False",
                "GetR ok False",
                "GetSp ok False",
            }, steps.Take(5).ToArray()));
    }

    [Fact]
    public void RaceAndLeveledBaseComeBackTypedLikeTheLegacyBodiesAndRefuseWithTheLegacyText()
    {
        Same(world =>
        {
            var player = Actor(world, Player);
            var raceless = Actor(world, Raceless);
            var gone = Actor(world, Missing);
            var npc = Base(world, BaseNpc);
            var other = Base(world, OtherNpc);
            var steps = new List<string>
            {
                Step(world, player, "SeeRace"), Step(world, player, "SeeBase"), Step(world, raceless, "SeeRace"), Step(world, npc, "SeeRace"),
                Step(world, gone, "SeeRace"), Step(world, gone, "SeeBase"), Step(world, raceless, "SeeBase"), Step(world, other, "SeeRace"),
            };
            steps.AddRange(world.Seen);
            return steps;
        }, steps => Assert.Equal(new[]
        {
            "ok", "ok", "ok", "ok",
            "failed: Actor.GetRace cannot read " + Missing + Unreadable,
            "failed: Actor.GetLeveledActorBase cannot read " + Missing + Unreadable,
            "failed: Actor.GetLeveledActorBase cannot read " + Raceless + Unreadable,
            "failed: ActorBase.GetRace cannot read " + OtherNpc + Unreadable,
            Elf + "||Race", BaseNpc + "||ActorBase", "none", Elf + "||Race",
        }, steps));
    }

    [Fact]
    public void AQuestAliasReceiverStaysOnTheLegacyBodyOnceAdopted()
    {
        var world = Build(true);
        var alias = world.Host.Attach("ActorFacts", owner: PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1));
        Assert.True(world.Host.Initialize(alias).Completed, alias.Failure);
        var legacy = Build(false);
        var legacyAlias = legacy.Host.Attach("ActorFacts", owner: PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1));
        Assert.True(legacy.Host.Initialize(legacyAlias).Completed, legacyAlias.Failure);

        var steps = ActorGetters.Select(getter => Step(world, alias, getter)).ToArray();

        Assert.Equal(ActorGetters.Select(getter => Step(legacy, legacyAlias, getter)).ToArray(), steps);
        Assert.All(steps, step => Assert.StartsWith("failed: ", step, StringComparison.Ordinal));
        Assert.Equal(0, world.Ran.Hosts.Calls);
        Assert.Equal(0, world.Idle.Hosts.Calls);
    }

    [Fact]
    public void AServiceWithoutTheActorFactsRefusesInsteadOfAnsweringOnceAdopted()
    {
        var world = Build(true, bareService: true);
        var npc = Base(world, BaseNpc);
        var player = Actor(world, Player);
        var steps = BaseGetters.Select(getter => Step(world, npc, getter))
            .Concat(ActorGetters.Select(getter => Step(world, player, getter))).ToArray();

        Assert.Equal(16, world.Adopted);
        Assert.Equal(10, steps.Length);
        Assert.All(steps, step => Assert.StartsWith("failed: ", step, StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.TryGetActorLevel", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.TryGetActorMovement", StringComparison.Ordinal));
        Assert.Equal(0, world.Ran.Hosts.Calls);
        Assert.Equal(0, world.Idle.Hosts.Calls);
    }

    private const string Spell = "000F01:Actors.esp";

    private const string RuntimeScript =
        "Scriptname RuntimeFacts extends Actor\n" +
        "Bool Property Flag Auto\n" +
        "Function GetSpell(Spell which)\n  Flag = AddSpell(which)\nEndFunction\n" +
        "Function GetFavor()\n  Flag = IsDoingFavor()\nEndFunction\n" +
        "Function Favor(bool on, bool workshop)\n  SetDoingFavor(on, workshop)\nEndFunction\n" +
        "Function Still(bool on)\n  SetDontMove(on)\nEndFunction\n" +
        "Function Bind(bool on)\n  SetRestrained(on)\nEndFunction\n" +
        "Function Talk(bool on)\n  AllowPCDialogue(on)\nEndFunction\n" +
        "Function Ghost(bool on)\n  SetGhost(on)\nEndFunction\n" +
        "Function DownTalk(bool on)\n  AllowBleedoutDialogue(on)\nEndFunction\n" +
        "Function StayDown(bool on)\n  SetNoBleedoutRecovery(on)\nEndFunction\n" +
        "Function Friendly(bool on)\n  IgnoreFriendlyHits(on)\nEndFunction\n" +
        "Function Quiet(bool on)\n  SetNotShowOnStealthMeter(on)\nEndFunction\n" +
        "Function Vital(bool on)\n  SetEssential(on)\nEndFunction\n" +
        "Function Guarded(bool on)\n  SetProtected(on)\nEndFunction\n" +
        "Function GetStayDown()\n  Flag = GetNoBleedoutRecovery()\nEndFunction\n" +
        "Function GetRidden()\n  Flag = IsBeingRidden()\nEndFunction\n" +
        "Function GetGhost()\n  Flag = IsGhost()\nEndFunction\n" +
        "Function GetMounted()\n  Flag = IsOnMount()\nEndFunction\n" +
        "Function GetVital()\n  Flag = IsEssential()\nEndFunction\n" +
        "Function GetTargetCount(int want)\n  Actor[] targets = GetAllCombatTargets()\n  Flag = targets.Length == want\nEndFunction\n" +
        "Function HitTargets()\n  Actor[] targets = GetAllCombatTargets()\n  targets[0].SetGhost(true)\n  targets[1].SetGhost(true)\nEndFunction\n";

    private const string PlacedTarget = "000E02:Actors.esp";
    private const string FormTarget = "000E01:Actors.esp";

    private static IReadOnlyList<EngineObjectReference> TargetsOf(string actorKey) => actorKey == Npc
        ? new[]
        {
            new EngineObjectReference(FormTarget) { ScriptType = "Actor" },
            new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(BaseNpc, PlacedTarget)) { ScriptType = "Actor" },
        }
        : Array.Empty<EngineObjectReference>();

    private sealed class RuntimeSide : IActorStateAccess
    {
        public ActorRuntimeOverlay Overlay { get; } = new();
        public List<string> Log { get; } = new();
        public HashSet<(string Actor, ActorStateFlag Flag)> Flags { get; } = new();
        public int Calls { get; private set; }

        public bool TrySet(string refKey, ActorStateFlag flag, bool value)
        {
            Calls++;
            if (refKey == Missing) return false;
            if (value) Flags.Add((refKey, flag));
            else Flags.Remove((refKey, flag));
            return true;
        }

        public bool TryGet(string refKey, ActorStateQuery query, out bool value)
        {
            Calls++;
            value = query switch
            {
                ActorStateQuery.NoBleedoutRecovery => Flags.Contains((refKey, ActorStateFlag.NoBleedoutRecovery)),
                ActorStateQuery.Essential => Flags.Contains((refKey, ActorStateFlag.Essential)),
                ActorStateQuery.OnMount => refKey == Player,
                _ => false,
            };
            return query == ActorStateQuery.OnMount || refKey != Missing;
        }

        public string Digest(string actor) =>
            "spell=" + Overlay.HasSpell(actor, Spell) + " favor=" + Overlay.IsDoingFavor(actor) + " still=" + Overlay.IsDontMove(actor)
            + " bound=" + Overlay.IsRestrained(actor) + " talk=" + Overlay.AllowsPcDialogue(actor) + " ghost=" + Overlay.IsGhost(actor)
            + " flags=" + string.Join(",", Flags.Where(entry => entry.Actor == actor).Select(entry => entry.Flag.ToString()).OrderBy(name => name, StringComparer.Ordinal))
            + " log=" + string.Join("/", Log);
    }

    [Fact]
    public void EnableAiTurnsOneActorsAiOffAndBackOn()
    {
        var gate = TestHosts.Gate((ActorPackageNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Actor", "ObjectReference", "Function EnableAI(Bool abEnable = true, Bool abPauseVoice = false) native"),
            new ScriptSpec("AiCaller",
                "Scriptname AiCaller extends Actor\n" +
                "Function Freeze()\n  EnableAI(false)\nEndFunction\n" +
                "Function Wake()\n  EnableAI()\nEndFunction\n")));
        var overlay = new ActorRuntimeOverlay();
        var actors = new LiveActorValueService(
            new ActorStateService(),
            new ActorValueOverlay(),
            new ActiveMagicEffects(),
            (string _, string _, out string source) => { source = ""; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(overlay)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        var enableAi = new NativeId("Actor", "EnableAI");
        Assert.Contains(enableAi, ActorFactsServiceNativeAdapters.Adopted);
        Assert.True(host.TryRegisterGeneratedNative(enableAi, services, NativeTargetKind.EngineObject));
        var instance = host.Attach("AiCaller", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, Npc));
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.True(host.RunEvent(instance, "Freeze").Completed, instance.Failure);
        Assert.False(overlay.IsAiEnabled(Npc));
        Assert.False(overlay.IsAiEnabled("00" + Npc));
        Assert.True(overlay.IsAiEnabled(Player));

        Assert.True(host.RunEvent(instance, "Wake").Completed, instance.Failure);
        Assert.True(overlay.IsAiEnabled(Npc));
    }

    [Fact]
    public void GeneratedEvaluatePackageRoutesToLiveActorRuntime()
    {
        var gate = TestHosts.Gate((ActorPackageNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Actor", "ObjectReference", "Function EvaluatePackage(Bool abResetAI = false) native"),
            new ScriptSpec("PackageCaller",
                "Scriptname PackageCaller extends Actor\n" +
                "Function Ping()\n" +
                "  EvaluatePackage()\n" +
                "  EvaluatePackage(true)\n" +
                "EndFunction\n")));
        var seen = new List<string>();
        var logs = new List<string>();
        var state = new ActorStateService();
        state.SetState(Missing, new ActorStateService.State());
        var actors = new LiveActorValueService(
            state,
            new ActorValueOverlay(),
            new ActiveMagicEffects(),
            (string _, string _, out string source) => { source = ""; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(new ActorRuntimeOverlay(), Log: logs.Add,
                ReevaluatePackage: key => { seen.Add(key); return key == Player; })));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        var evaluateId = new NativeId("Actor", "EvaluatePackage");
        Assert.Contains(evaluateId, ActorFactsServiceNativeAdapters.Adopted);
        Assert.True(host.TryRegisterGeneratedNative(evaluateId, services, NativeTargetKind.EngineObject));

        foreach (var target in new[] { Player, Npc, Missing })
        {
            var instance = host.Attach("PackageCaller", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, target));
            Assert.True(host.Initialize(instance).Completed, instance.Failure);
            Assert.True(host.RunEvent(instance, "Ping").Completed, instance.Failure);
        }

        Assert.Equal([Player, Player, Npc, Npc, Missing, Missing], seen);
        Assert.True(state.TakePackageEvaluationRequest(Missing));
        Assert.Equal(2, logs.Count);
        Assert.All(logs, line => Assert.Contains($"Actor.EvaluatePackage on {Npc} reached no package runner", line, StringComparison.Ordinal));
    }

    [Fact]
    public void MoveToPackageLocationAndGetCurrentPackageReachTheLiveRuntime()
    {
        var gate = TestHosts.Gate((ActorPackageNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Package", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", "Function MoveToPackageLocation() native", "Package Function GetCurrentPackage() native"),
            new ScriptSpec("PackageMover",
                "Scriptname PackageMover extends Actor\n" +
                "Function Ping()\n" +
                "  If GetCurrentPackage()\n" +
                "    MoveToPackageLocation()\n" +
                "  EndIf\n" +
                "  MoveToPackageLocation()\n" +
                "EndFunction\n")));
        var moved = new List<string>();
        var logs = new List<string>();
        var overlay = new ActorRuntimeOverlay();
        var actors = new LiveActorValueService(
            new ActorStateService(),
            new ActorValueOverlay(),
            new ActiveMagicEffects(),
            (string _, string _, out string source) => { source = ""; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(overlay,
                Log: logs.Add,
                ReevaluatePackage: key => { moved.Add(key); return true; },
                CurrentPackage: key => key == Npc ? "07585F:Fallout4.esm" : null)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        foreach (var function in new[] { "MoveToPackageLocation", "GetCurrentPackage" })
        {
            var native = new NativeId("Actor", function);
            Assert.Contains(native, ActorFactsServiceNativeAdapters.Adopted);
            Assert.True(host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject));
        }

        foreach (var target in new[] { Player, Npc })
        {
            var instance = host.Attach("PackageMover", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, target));
            Assert.True(host.Initialize(instance).Completed, instance.Failure);
            Assert.True(host.RunEvent(instance, "Ping").Completed, instance.Failure);
        }

        Assert.Equal([Player, Npc, Npc], moved);
        Assert.StartsWith($"Actor.GetCurrentPackage on {Player} ", Assert.Single(logs), StringComparison.Ordinal);
        Assert.True(overlay.TakePackagePlacement(Npc));
        Assert.False(overlay.TakePackagePlacement(Npc));
        actors.EvaluatePackages(Npc);
        Assert.False(overlay.TakePackagePlacement(Npc));
    }

    private sealed record RuntimeWorld(RadicleScriptHost Host, RuntimeSide Ran, RuntimeSide Idle, int Adopted);

    private RuntimeWorld BuildRuntime(bool adopt, bool bareService = false)
    {
        var gate = TestHosts.Gate((ActorRuntimeNativeAdapters.SystemKey, "ENGINE_POLICY"), (ActorStateNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Spell", "Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function IgnoreFriendlyHits(bool abIgnore) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "bool Function AddSpell(Spell akSpell) native",
                "Actor[] Function GetAllCombatTargets() native",
                "bool Function IsDoingFavor() native",
                "Function SetDoingFavor(bool abDoingFavor, bool abWorkshopMode) native",
                "Function SetDontMove(bool abDontMove) native",
                "Function SetRestrained(bool abRestrained) native",
                "Function AllowPCDialogue(bool abTalk) native",
                "Function SetGhost(bool abIsGhost) native",
                "bool Function IsGhost() native",
                "Function AllowBleedoutDialogue(bool abCanTalk) native",
                "Function SetNoBleedoutRecovery(bool abAllowed) native",
                "bool Function GetNoBleedoutRecovery() native",
                "bool Function IsBleedingOut() native",
                "bool Function IsBeingRidden() native",
                "bool Function IsOnMount() native",
                "Function SetNotShowOnStealthMeter(bool abNotShow) native",
                "Function SetEssential(bool abEssential) native",
                "Function SetProtected(bool abProtected) native",
                "bool Function IsEssential() native"),
            new ScriptSpec("RuntimeFacts", RuntimeScript)));

        var legacy = new RuntimeSide();
        var service = new RuntimeSide();
        IActorStateService actors = bareService
            ? new ActorStateService()
            : new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), NoBase,
                new LiveActorHosts(Runtime: new LiveActorRuntime(service.Overlay, service, service.Log.Add, CombatTargets: TargetsOf)));
        var services = new EngineServicesContainer(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), actors,
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        Assert.Equal(9, new ActorRuntimeNativeAdapters(host, gate, legacy.Overlay, TargetsOf, legacy.Log.Add).Bind().Bound);
        Assert.Equal(11, new ActorStateNativeAdapters(host, gate, legacy).Bind().Bound);
        var adopted = adopt ? ActorFactsServiceAdoption.Enable(host, services) : 0;
        return adopt ? new RuntimeWorld(host, service, legacy, adopted) : new RuntimeWorld(host, legacy, service, adopted);
    }

    private static ScriptInstance RuntimeActor(RuntimeWorld world, string reference)
    {
        var instance = world.Host.Attach("RuntimeFacts", owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(world.Host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private static string RuntimeStep(RuntimeWorld world, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = world.Host.RunEvent(instance, function, arguments);
        if (!result.Completed) return function + " failed: " + world.Host.LastNativeFailure;
        if (!function.StartsWith("Get", StringComparison.Ordinal)) return function + " ok";
        return function + (world.Host.TryReadScalarProperty(instance, "Flag", out var value)
            ? " ok " + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
            : " ok unread");
    }

    private static PapyrusValue On(bool value) => PapyrusValue.FromBool(value);

    private string[] SameRuntime(Func<RuntimeWorld, IEnumerable<string>> steps, bool generatedRuns = true)
    {
        var generated = BuildRuntime(true);
        var legacy = BuildRuntime(false);
        var idleBefore = generated.Idle.Digest(Npc);
        var ran = steps(generated).ToArray();
        Assert.Equal(19, generated.Adopted);
        Assert.Equal(steps(legacy).ToArray(), ran);
        var (answered, quiet) = generatedRuns ? (generated.Ran, generated.Idle) : (generated.Idle, generated.Ran);
        Assert.Equal(legacy.Ran.Digest(Npc), answered.Digest(Npc));
        Assert.Equal(legacy.Ran.Calls, answered.Calls);
        Assert.Equal(0, quiet.Calls);
        Assert.Equal(idleBefore, quiet.Digest(Npc));
        Assert.Equal(0, legacy.Idle.Calls);
        Assert.Empty(legacy.Idle.Log);
        return ran;
    }

    [Fact]
    public void RuntimeActorFlagsGoThroughTheActorStateServiceWithTheLegacyOutcomeAndLog()
    {
        var spell = PapyrusValue.FromObject(new EngineObjectReference(Spell) { ScriptType = "Spell" });
        var steps = SameRuntime(world =>
        {
            var npc = RuntimeActor(world, Npc);
            var ran = new List<string>
            {
                RuntimeStep(world, npc, "GetSpell", spell), RuntimeStep(world, npc, "GetSpell", spell), RuntimeStep(world, npc, "GetFavor"),
                RuntimeStep(world, npc, "Favor", On(true), On(true)), RuntimeStep(world, npc, "GetFavor"),
                RuntimeStep(world, npc, "Favor", On(false), On(false)), RuntimeStep(world, npc, "GetFavor"),
                RuntimeStep(world, npc, "Favor", On(true), On(false)),
                RuntimeStep(world, npc, "Still", On(true)), RuntimeStep(world, npc, "Bind", On(true)), RuntimeStep(world, npc, "Talk", On(false)),
                RuntimeStep(world, npc, "Ghost", On(true)), RuntimeStep(world, npc, "Bind", On(false)),
            };
            ran.Add(world.Ran.Digest(Npc));
            return ran;
        });

        Assert.Equal(new[]
        {
            "GetSpell ok True", "GetSpell ok False", "GetFavor ok False", "Favor ok", "GetFavor ok True", "Favor ok", "GetFavor ok False", "Favor ok",
            "Still ok", "Bind ok", "Talk ok", "Ghost ok", "Bind ok",
        }, steps.Take(13).ToArray());
        Assert.Equal("spell=True favor=True still=True bound=False talk=False ghost=True flags= log="
            + "Actor.AddSpell " + Npc + " spell=" + Spell + " added=True/Actor.AddSpell " + Npc + " spell=" + Spell + " added=False/"
            + "Actor.SetDoingFavor " + Npc + " doingFavor=True workshopMode=True/Actor.SetDoingFavor " + Npc + " doingFavor=False workshopMode=False/"
            + "Actor.SetDoingFavor " + Npc + " doingFavor=True workshopMode=False/Actor.SetDontMove " + Npc + " dontMove=True/"
            + "Actor.SetRestrained " + Npc + " restrained=True/Actor.AllowPCDialogue " + Npc + " allow=False/Actor.SetGhost " + Npc + " ghost=True/"
            + "Actor.SetRestrained " + Npc + " restrained=False", steps[13]);
    }

    [Fact]
    public void IsGhostAnswersWhatSetGhostLastSet()
    {
        var steps = SameRuntime(world =>
        {
            var npc = RuntimeActor(world, Npc);
            return new List<string>
            {
                RuntimeStep(world, npc, "GetGhost"), RuntimeStep(world, npc, "Ghost", On(true)), RuntimeStep(world, npc, "GetGhost"),
                RuntimeStep(world, npc, "Ghost", On(false)), RuntimeStep(world, npc, "GetGhost"),
            };
        });

        Assert.Equal(new[] { "GetGhost ok False", "Ghost ok", "GetGhost ok True", "Ghost ok", "GetGhost ok False" }, steps);
    }

    [Fact]
    public void GetAllCombatTargetsGoesThroughTheActorStateServiceWithTheLegacyTargets()
    {
        var steps = SameRuntime(world =>
        {
            var npc = RuntimeActor(world, Npc);
            var player = RuntimeActor(world, Player);
            var ran = new List<string>
            {
                RuntimeStep(world, npc, "GetTargetCount", PapyrusValue.FromInt(2)), RuntimeStep(world, npc, "GetTargetCount", PapyrusValue.FromInt(0)),
                RuntimeStep(world, npc, "HitTargets"),
                RuntimeStep(world, player, "GetTargetCount", PapyrusValue.FromInt(0)), RuntimeStep(world, player, "GetTargetCount", PapyrusValue.FromInt(2)),
            };
            ran.Add(world.Ran.Digest(Npc));
            return ran;
        });

        Assert.Equal(new[]
        {
            "GetTargetCount ok True", "GetTargetCount ok False", "HitTargets ok", "GetTargetCount ok True", "GetTargetCount ok False",
        }, steps.Take(5).ToArray());
        Assert.Equal("spell=False favor=False still=False bound=False talk=True ghost=False flags= log="
            + "Actor.SetGhost " + FormTarget + " ghost=True/Actor.SetGhost " + PlacedTarget + " ghost=True", steps[5]);
    }

    [Fact]
    public void LiveActorStateFlagsGoThroughTheActorStateServiceWithTheLegacyAnswers()
    {
        var steps = SameRuntime(world =>
        {
            var npc = RuntimeActor(world, Npc);
            var player = RuntimeActor(world, Player);
            var gone = RuntimeActor(world, Missing);
            var ran = new List<string>
            {
                RuntimeStep(world, npc, "GetStayDown"), RuntimeStep(world, npc, "StayDown", On(true)), RuntimeStep(world, npc, "GetStayDown"),
                RuntimeStep(world, npc, "DownTalk", On(true)), RuntimeStep(world, npc, "Friendly", On(true)), RuntimeStep(world, npc, "Quiet", On(true)),
                RuntimeStep(world, npc, "GetVital"), RuntimeStep(world, npc, "Vital", On(true)), RuntimeStep(world, npc, "GetVital"),
                RuntimeStep(world, npc, "Guarded", On(true)), RuntimeStep(world, npc, "Quiet", On(false)),
                RuntimeStep(world, npc, "GetRidden"), RuntimeStep(world, npc, "GetMounted"), RuntimeStep(world, player, "GetMounted"),
                RuntimeStep(world, gone, "StayDown", On(true)), RuntimeStep(world, gone, "GetStayDown"), RuntimeStep(world, gone, "GetMounted"),
                RuntimeStep(world, gone, "Vital", On(true)), RuntimeStep(world, gone, "Guarded", On(true)), RuntimeStep(world, gone, "GetVital"),
            };
            ran.Add(world.Ran.Digest(Npc));
            return ran;
        });

        Assert.Equal(new[]
        {
            "GetStayDown ok False", "StayDown ok", "GetStayDown ok True", "DownTalk ok", "Friendly ok", "Quiet ok",
            "GetVital ok False", "Vital ok", "GetVital ok True", "Guarded ok", "Quiet ok",
            "GetRidden ok False", "GetMounted ok False", "GetMounted ok True",
            "StayDown ok", "GetStayDown ok False", "GetMounted ok False",
            "Vital failed: Actor.SetEssential reached no live actor state", "Guarded failed: Actor.SetProtected reached no live actor state",
            "GetVital failed: Actor.IsEssential reached no live actor state",
        }, steps.Take(20).ToArray());
        Assert.Equal("spell=False favor=False still=False bound=False talk=True ghost=False flags=CanSpeakWhenDown,Essential,IgnoreFriendlyHits,NoBleedoutRecovery,Protected log=",
            steps[20]);
    }

    [Fact]
    public void ARuntimeActorCallOnAQuestAliasStaysOnTheLegacyBodyOnceAdopted()
    {
        var spell = PapyrusValue.FromObject(new EngineObjectReference(Spell) { ScriptType = "Spell" });
        var steps = SameRuntime(world =>
        {
            var alias = world.Host.Attach("RuntimeFacts", owner: PapyrusOwnerId.ForQuestAlias("000123:Base.esm", 1));
            Assert.True(world.Host.Initialize(alias).Completed, alias.Failure);
            var npc = RuntimeActor(world, Npc);
            return new[]
            {
                RuntimeStep(world, alias, "GetSpell", spell), RuntimeStep(world, alias, "GetFavor"), RuntimeStep(world, alias, "Still", On(true)),
                RuntimeStep(world, alias, "Vital", On(true)), RuntimeStep(world, alias, "GetVital"), RuntimeStep(world, alias, "StayDown", On(true)),
                RuntimeStep(world, alias, "GetStayDown"), RuntimeStep(world, npc, "GetSpell", PapyrusValue.None),
            };
        }, generatedRuns: true);

        Assert.Equal(new[] { "StayDown ok", "GetStayDown ok False", "GetSpell ok False" }, steps.Skip(5).ToArray());
        Assert.All(steps.Take(5), step => Assert.Contains(" failed: ", step, StringComparison.Ordinal));
    }

    [Fact]
    public void AServiceWithoutTheRuntimeActorStateRefusesInsteadOfAnsweringOnceAdopted()
    {
        var world = BuildRuntime(true, bareService: true);
        var npc = RuntimeActor(world, Npc);
        var steps = new[]
        {
            RuntimeStep(world, npc, "GetFavor"), RuntimeStep(world, npc, "Still", On(true)), RuntimeStep(world, npc, "Ghost", On(true)),
            RuntimeStep(world, npc, "StayDown", On(true)), RuntimeStep(world, npc, "GetVital"), RuntimeStep(world, npc, "GetMounted"),
            RuntimeStep(world, npc, "GetTargetCount", PapyrusValue.FromInt(0)), RuntimeStep(world, npc, "GetGhost"),
        };

        Assert.Equal(19, world.Adopted);
        Assert.All(steps, step => Assert.Contains(" failed: ", step, StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.IsActorGhost", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.SetActorDontMove", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.TryGetActorStateQuery", StringComparison.Ordinal));
        Assert.Contains(steps, step => step.Contains("IActorStateService.ActorCombatTargets", StringComparison.Ordinal));
        Assert.Equal(0, world.Ran.Calls);
        Assert.Equal(0, world.Idle.Calls);
        Assert.Empty(world.Idle.Log);
        Assert.Equal("spell=False favor=False still=False bound=False talk=True ghost=False flags= log=", world.Idle.Digest(Npc));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Tests;
using Xunit;

public sealed class ActorNativeGapTests : HostFixture
{
    private const string BaseNpc = "000C00:Actors.esp";
    private const string OtherNpc = "000C10:Actors.esp";
    private const string RefA = "000C01:Actors.esp";
    private const string RefB = "000C02:Actors.esp";
    private const string RefMissing = "000C03:Actors.esp";

    private static readonly ScriptSpec Form = TestHosts.Stub("Form");
    private static readonly ScriptSpec ObjectReference = TestHosts.Stub("ObjectReference", "Form");

    private RadicleScriptHost Host(EvidenceGate gate, params ScriptSpec[] scripts) =>
        (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, [Form, ObjectReference, .. scripts]));

    private static T Read<T>(RadicleScriptHost host, ScriptInstance instance, string property)
    {
        Assert.True(host.TryReadScalarProperty(instance, property, out var value), property);
        return (T)Convert.ChangeType(value, typeof(T));
    }

    private static void Run(RadicleScriptHost host, ScriptInstance instance, string function, params PapyrusValue[] arguments)
    {
        var result = host.RunEvent(instance, function, arguments);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
    }

    private static ActorState Npc(ActorProtection protection = ActorProtection.None) =>
        ActorSpawnRules.StateFor(5, null, 100f, protection);

    private ScriptInstance Attached(RadicleScriptHost host, string script, string reference)
    {
        var instance = host.Attach(script, owner: PapyrusOwnerId.ForPlacedReference(BaseNpc, reference));
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    private (RadicleScriptHost Host, Dictionary<string, ActorState> States) ActorHost(params ScriptSpec[] scripts)
    {
        var gate = TestHosts.Gate((ActorStateNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(gate, [TestHosts.Stub("Actor", "ObjectReference",
            "Function SetEssential(bool abEssential) native",
            "Function SetProtected(bool abProtected) native",
            "bool Function IsEssential() native"), .. scripts]);
        var states = new Dictionary<string, ActorState>();
        var report = new ActorStateNativeAdapters(host, gate, new ActorStateAccess(key => states.GetValueOrDefault(key), () => states.Values)).Bind();
        foreach (var name in new[] { "SetEssential", "SetProtected", "IsEssential" })
            Assert.Contains(report.Natives, outcome => outcome.Family.Native == new NativeId("Actor", name) && outcome.State == AdapterState.Bound);
        return (host, states);
    }

    private const string Switches =
        "Scriptname Switches extends Actor\n" +
        "Bool Property Essential Auto\n" +
        "Function MakeEssential(bool on)\n" +
        "  SetEssential(on)\n" +
        "  Essential = IsEssential()\n" +
        "EndFunction\n" +
        "Function MakeProtected(bool on)\n" +
        "  SetProtected(on)\n" +
        "EndFunction\n" +
        "Function Ask()\n" +
        "  Essential = IsEssential()\n" +
        "EndFunction\n";

    [Fact]
    public void ActorSetEssentialStopsLethalDamageFromKillingAndFlipsBackWhenCleared()
    {
        var (host, states) = ActorHost(new ScriptSpec("Switches", Switches));
        states[RefA] = Npc();
        states[RefB] = Npc();
        var a = Attached(host, "Switches", RefA);

        Run(host, a, "MakeEssential", PapyrusValue.FromBool(true));
        Assert.True(Read<bool>(host, a, "Essential"));
        Assert.Equal(ActorProtection.Essential, states[RefA].Protection);
        Assert.True(states[RefA].Damage(500f, null));
        Assert.True(states[RefA].IsEssentialDown);
        Assert.False(states[RefA].IsDead);
        Assert.Equal(1f, states[RefA].Health);

        Assert.True(states[RefB].Damage(500f, null));
        Assert.True(states[RefB].IsDead);

        var fresh = Npc();
        states[RefA] = fresh;
        Run(host, a, "MakeEssential", PapyrusValue.FromBool(true));
        Run(host, a, "MakeEssential", PapyrusValue.FromBool(false));
        Assert.False(Read<bool>(host, a, "Essential"));
        Assert.Equal(ActorProtection.None, fresh.Protection);
        Assert.True(fresh.Damage(500f, null));
        Assert.True(fresh.IsDead);
    }

    [Fact]
    public void ActorSetProtectedOnlyLetsThePlayerKillAndReplacesEssential()
    {
        var (host, states) = ActorHost(new ScriptSpec("Switches", Switches));
        states[RefA] = Npc(ActorProtection.Essential);
        var a = Attached(host, "Switches", RefA);

        Run(host, a, "MakeProtected", PapyrusValue.FromBool(true));
        Assert.Equal(ActorProtection.Protected, states[RefA].Protection);
        Run(host, a, "Ask");
        Assert.False(Read<bool>(host, a, "Essential"));
        Assert.True(states[RefA].Damage(500f, "npc", fromPlayer: false));
        Assert.False(states[RefA].IsDead);
        Assert.Equal(1f, states[RefA].Health);
        Assert.True(states[RefA].IsEssentialDown);
        Assert.True(states[RefA].Damage(500f, ActorRegistryPlayer, fromPlayer: true));
        Assert.True(states[RefA].IsDead);
        Assert.Equal(ActorRegistryPlayer, states[RefA].Killer);

        states[RefA] = Npc();
        Run(host, a, "MakeProtected", PapyrusValue.FromBool(true));
        Run(host, a, "MakeProtected", PapyrusValue.FromBool(false));
        Assert.Equal(ActorProtection.None, states[RefA].Protection);
    }

    private const string ActorRegistryPlayer = "player";

    [Fact]
    public void ActorProtectionNativesLeaveInvulnerableAloneAndRefuseWhenThereIsNoLiveState()
    {
        var (host, states) = ActorHost(new ScriptSpec("Switches", Switches));
        states[RefA] = Npc(ActorProtection.Invulnerable);
        var a = Attached(host, "Switches", RefA);
        Run(host, a, "MakeEssential", PapyrusValue.FromBool(true));
        Run(host, a, "MakeProtected", PapyrusValue.FromBool(true));
        Assert.Equal(ActorProtection.Invulnerable, states[RefA].Protection);
        Assert.False(states[RefA].Damage(500f, null));
        Assert.Equal(100f, states[RefA].Health);

        var gone = Attached(host, "Switches", RefMissing);
        Assert.False(host.RunEvent(gone, "MakeEssential", PapyrusValue.FromBool(true)).Completed);
        Assert.False(host.RunEvent(gone, "MakeProtected", PapyrusValue.FromBool(true)).Completed);
        Assert.False(host.RunEvent(gone, "Ask").Completed);
    }

    private const string BaseSwitches =
        "Scriptname BaseSwitches extends ActorBase\n" +
        "Bool Property Essential Auto\n" +
        "Bool Property Protect Auto\n" +
        "Bool Property Invulnerable Auto\n" +
        "Bool Property Unique Auto\n" +
        "Function Essentially(bool on)\n" +
        "  SetEssential(on)\n" +
        "EndFunction\n" +
        "Function Protecting(bool on)\n" +
        "  SetProtected(on)\n" +
        "EndFunction\n" +
        "Function Untouchable(bool on)\n" +
        "  SetInvulnerable(on)\n" +
        "EndFunction\n" +
        "Function DefaultEssential()\n" +
        "  SetEssential()\n" +
        "EndFunction\n" +
        "Function Ask()\n" +
        "  Essential = IsEssential()\n" +
        "  Protect = IsProtected()\n" +
        "  Invulnerable = IsInvulnerable()\n" +
        "  Unique = IsUnique()\n" +
        "EndFunction\n";

    private (RadicleScriptHost Host, ActorBaseFlagStore Store, Dictionary<string, uint> Records, List<ActorState> Live) BaseHost()
    {
        var gate = TestHosts.Gate((ActorBaseNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(gate, TestHosts.Stub("ActorBase", "Form",
            "Function SetEssential(bool abEssential = true) native",
            "Function SetProtected(bool abProtected = true) native",
            "Function SetInvulnerable(bool abInvulnerable = true) native",
            "bool Function IsEssential() native",
            "bool Function IsProtected() native",
            "bool Function IsInvulnerable() native",
            "bool Function IsUnique() native"), new ScriptSpec("BaseSwitches", BaseSwitches));
        var records = new Dictionary<string, uint> { [BaseNpc] = ActorSpawnRules.UniqueBit | ActorSpawnRules.ProtectedBit };
        var live = new List<ActorState>();
        var store = new ActorBaseFlagStore(key => records.TryGetValue(key, out var flags) ? flags : null, key => key == BaseNpc ? live : []);
        var report = new ActorBaseNativeAdapters(host, gate, store).Bind();
        Assert.Equal(7, report.Bound);
        return (host, store, records, live);
    }

    private static ScriptInstance Base(RadicleScriptHost host, string key = BaseNpc)
    {
        var instance = host.Attach("BaseSwitches", owner: PapyrusOwnerId.ForForm(key));
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return instance;
    }

    [Fact]
    public void ActorBaseFlagGettersReadTheRecordBitsAndSettersOverrideThemForSpawnsAndLiveActors()
    {
        var (host, store, records, live) = BaseHost();
        var spawned = Npc(ActorProtection.Protected);
        live.Add(spawned);
        var npc = Base(host);

        Run(host, npc, "Ask");
        Assert.True(Read<bool>(host, npc, "Protect"));
        Assert.True(Read<bool>(host, npc, "Unique"));
        Assert.False(Read<bool>(host, npc, "Essential"));
        Assert.False(Read<bool>(host, npc, "Invulnerable"));

        Run(host, npc, "Essentially", PapyrusValue.FromBool(true));
        Run(host, npc, "Ask");
        Assert.True(Read<bool>(host, npc, "Essential"));
        Assert.False(Read<bool>(host, npc, "Protect"));
        Assert.Equal(ActorProtection.Essential, spawned.Protection);
        Assert.Equal(ActorProtection.Essential, store.OverriddenProtection(BaseNpc));
        Assert.Equal(ActorSpawnRules.UniqueBit | ActorSpawnRules.ProtectedBit, records[BaseNpc]);

        Run(host, npc, "Protecting", PapyrusValue.FromBool(true));
        Run(host, npc, "Ask");
        Assert.True(Read<bool>(host, npc, "Protect"));
        Assert.False(Read<bool>(host, npc, "Essential"));
        Assert.Equal(ActorProtection.Protected, spawned.Protection);

        Run(host, npc, "Untouchable", PapyrusValue.FromBool(true));
        Run(host, npc, "Ask");
        Assert.True(Read<bool>(host, npc, "Invulnerable"));
        Assert.True(Read<bool>(host, npc, "Protect"));
        Assert.Equal(ActorProtection.Invulnerable, spawned.Protection);
        Assert.False(spawned.Damage(50f, null));

        Run(host, npc, "Untouchable", PapyrusValue.FromBool(false));
        Run(host, npc, "Protecting", PapyrusValue.FromBool(false));
        Assert.Equal(ActorProtection.None, spawned.Protection);
        Assert.Equal(ActorProtection.None, store.OverriddenProtection(BaseNpc));
        Assert.True(spawned.Damage(500f, null));
        Assert.True(spawned.IsDead);

        Run(host, npc, "DefaultEssential");
        Run(host, npc, "Ask");
        Assert.True(Read<bool>(host, npc, "Essential"));
    }

    [Fact]
    public void ActorBaseProtectionNativesRefuseABaseWithNoNpcRecordAndAClearedStoreFallsBackToTheRecord()
    {
        var (host, store, _, live) = BaseHost();
        var other = Base(host, OtherNpc);
        Assert.False(host.RunEvent(other, "Ask").Completed);
        Assert.False(host.RunEvent(other, "Essentially", PapyrusValue.FromBool(true)).Completed);
        Assert.False(host.RunEvent(other, "Protecting", PapyrusValue.FromBool(true)).Completed);
        Assert.False(host.RunEvent(other, "Untouchable", PapyrusValue.FromBool(true)).Completed);
        Assert.Null(store.OverriddenProtection(OtherNpc));
        Assert.Empty(live);

        var npc = Base(host);
        Run(host, npc, "Essentially", PapyrusValue.FromBool(true));
        Assert.Equal(ActorProtection.Essential, store.OverriddenProtection(BaseNpc));
        store.Clear();
        Assert.Null(store.OverriddenProtection(BaseNpc));
        Run(host, npc, "Ask");
        Assert.False(Read<bool>(host, npc, "Essential"));
        Assert.True(Read<bool>(host, npc, "Protect"));
    }

    internal sealed class Facts : IActorRecordFacts
    {
        public Dictionary<string, ActorState> States { get; } = new();
        public Dictionary<string, string?> Races { get; } = new();
        public Dictionary<string, uint> BaseFlags { get; } = new();
        public Dictionary<string, uint> RaceFlags { get; } = new();
        public Dictionary<string, string> Leveled { get; } = new();

        public bool TryLevelOf(string actorKey, out int level)
        {
            level = States.GetValueOrDefault(actorKey)?.ResolvedLevel ?? 0;
            return States.GetValueOrDefault(actorKey)?.ResolvedLevel is not null;
        }

        public bool TryRaceOf(string key, out string? race) => Races.TryGetValue(key, out race);

        public bool TrySexOf(string baseKey, out int sex)
        {
            sex = BaseFlags.TryGetValue(baseKey, out var flags) ? ActorSpawnRules.SexOf(flags) : 0;
            return BaseFlags.ContainsKey(baseKey);
        }

        public bool TryIsChild(string actorKey, out bool child)
        {
            child = Races.GetValueOrDefault(actorKey) is { } race && (RaceFlags.GetValueOrDefault(race) & 1u << 2) != 0;
            return Races.ContainsKey(actorKey);
        }

        public bool TryLeveledBaseOf(string actorKey, out string? baseKey)
        {
            baseKey = Leveled.GetValueOrDefault(actorKey);
            return baseKey is not null;
        }
    }

    private const string Elf = "000D01:Actors.esp";
    private const string Human = "000D02:Actors.esp";
    private const string Leveled = "000D03:Actors.esp";

    private const string Asker =
        "Scriptname Asker extends Actor\n" +
        "Int Property Level Auto\n" +
        "Bool Property Child Auto\n" +
        "Function Ask()\n" +
        "  Level = GetLevel()\n" +
        "  Child = IsChild()\n" +
        "  Probe.Seen(GetRace())\n" +
        "  Probe.Seen(GetLeveledActorBase())\n" +
        "EndFunction\n" +
        "Function JustLevel()\n" +
        "  Level = GetLevel()\n" +
        "EndFunction\n";

    private const string BaseAsker =
        "Scriptname BaseAsker extends ActorBase\n" +
        "Int Property Sex Auto\n" +
        "Function Ask()\n" +
        "  Sex = GetSex()\n" +
        "  Probe.Seen(GetRace())\n" +
        "EndFunction\n";

    private (RadicleScriptHost Host, Facts Facts, List<string?> Seen) RecordHost()
    {
        var gate = TestHosts.Gate((ActorRecordNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var seen = new List<string?>();
        var host = Host(gate,
            TestHosts.Stub("Race", "Form"),
            TestHosts.Stub("ActorBase", "Form", "int Function GetSex() native", "Race Function GetRace() native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "int Function GetLevel() native", "Race Function GetRace() native", "bool Function IsChild() native",
                "ActorBase Function GetLeveledActorBase() native"),
            TestHosts.Stub("Probe", null, "Function Seen(Form akForm) global native"),
            new ScriptSpec("Asker", Asker), new ScriptSpec("BaseAsker", BaseAsker));
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? form.Owner?.BaseFormKey ?? form.Identity : null);
            return PapyrusValue.None;
        });
        var facts = new Facts();
        var report = new ActorRecordNativeAdapters(host, gate, facts).Bind();
        Assert.Equal(6, report.Bound);
        return (host, facts, seen);
    }

    [Fact]
    public void ActorRecordNativesAnswerLevelRaceChildAndLeveledBaseFromTheActorAndRefuseWhenUnknown()
    {
        var (host, facts, seen) = RecordHost();
        facts.States[RefA] = ActorSpawnRules.StateFor(17, null, 100f, ActorProtection.None);
        facts.States[RefB] = ActorSpawnRules.StateFor(1, "level is a multiplier of the player level", null, null);
        facts.Races[RefA] = Elf;
        facts.Races[RefB] = Human;
        facts.RaceFlags[Elf] = 1u << 2;
        facts.RaceFlags[Human] = 1u << 0;
        facts.Leveled[RefA] = Leveled;

        var a = Attached(host, "Asker", RefA);
        Run(host, a, "Ask");
        Assert.Equal(17, Read<int>(host, a, "Level"));
        Assert.True(Read<bool>(host, a, "Child"));
        Assert.Equal([Elf, Leveled], seen);

        var b = Attached(host, "Asker", RefB);
        Assert.False(host.RunEvent(b, "JustLevel").Completed);
        Assert.False(host.RunEvent(b, "Ask").Completed);

        var gone = Attached(host, "Asker", RefMissing);
        Assert.False(host.RunEvent(gone, "JustLevel").Completed);
        Assert.False(host.RunEvent(gone, "Ask").Completed);

        facts.Races[RefB] = null;
        facts.States[RefB] = ActorSpawnRules.StateFor(3, null, 50f, ActorProtection.None);
        facts.Leveled[RefB] = Leveled;
        seen.Clear();
        Run(host, b, "Ask");
        Assert.Equal(3, Read<int>(host, b, "Level"));
        Assert.Equal([null, Leveled], seen);
    }

    [Fact]
    public void ActorBaseSexAndRaceReadTheBaseRecord()
    {
        var (host, facts, seen) = RecordHost();
        facts.BaseFlags[BaseNpc] = ActorSpawnRules.UniqueBit | ActorSpawnRules.FemaleBit;
        facts.BaseFlags[OtherNpc] = ActorSpawnRules.UniqueBit;
        facts.Races[BaseNpc] = Human;
        facts.Races[OtherNpc] = Elf;

        var female = host.Attach("BaseAsker", owner: PapyrusOwnerId.ForForm(BaseNpc));
        Assert.True(host.Initialize(female).Completed, female.Failure);
        Run(host, female, "Ask");
        Assert.Equal(1, Read<int>(host, female, "Sex"));
        var male = host.Attach("BaseAsker", owner: PapyrusOwnerId.ForForm(OtherNpc));
        Assert.True(host.Initialize(male).Completed, male.Failure);
        Run(host, male, "Ask");
        Assert.Equal(0, Read<int>(host, male, "Sex"));
        Assert.Equal([Human, Elf], seen);

        var unknown = host.Attach("BaseAsker", owner: PapyrusOwnerId.ForForm("000D09:Actors.esp"));
        Assert.True(host.Initialize(unknown).Completed, unknown.Failure);
        Assert.False(host.RunEvent(unknown, "Ask").Completed);
    }

    internal sealed class Movement : IActorMovementHost
    {
        public string Player { get; init; } = "";
        public bool Sneaking { get; set; }
        public bool Running { get; set; }
        public bool Sprinting { get; set; }
        public bool WeaponDrawn { get; set; }

        public bool TryGet(string actorKey, ActorMovementQuery query, out bool value)
        {
            value = query switch { ActorMovementQuery.Sneaking => Sneaking, ActorMovementQuery.Running => Running, ActorMovementQuery.WeaponDrawn => WeaponDrawn, _ => Sprinting };
            return actorKey == Player;
        }
    }

    [Fact]
    public void PlayerMovementNativesFollowTheLocomotionModeAndRefuseEveryOtherActor()
    {
        var gate = TestHosts.Gate((ActorMovementNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(gate, TestHosts.Stub("Actor", "ObjectReference",
            "bool Function IsSneaking() native", "bool Function IsRunning() native", "bool Function IsSprinting() native"),
            new ScriptSpec("Gait",
                "Scriptname Gait extends Actor\n" +
                "Bool Property Sneak Auto\n" +
                "Bool Property Run Auto\n" +
                "Bool Property Sprint Auto\n" +
                "Function Ask()\n" +
                "  Sneak = IsSneaking()\n" +
                "  Run = IsRunning()\n" +
                "  Sprint = IsSprinting()\n" +
                "EndFunction\n"));
        var movement = new Movement { Player = RefA };
        Assert.Equal(3, new ActorMovementNativeAdapters(host, gate, movement).Bind().Bound);
        var player = Attached(host, "Gait", RefA);
        Run(host, player, "Ask");
        Assert.False(Read<bool>(host, player, "Sneak") || Read<bool>(host, player, "Run") || Read<bool>(host, player, "Sprint"));
        movement.Sneaking = true;
        Run(host, player, "Ask");
        Assert.True(Read<bool>(host, player, "Sneak"));
        Assert.False(Read<bool>(host, player, "Sprint"));
        movement.Sneaking = false;
        movement.Sprinting = true;
        Run(host, player, "Ask");
        Assert.True(Read<bool>(host, player, "Sprint"));
        Assert.False(Read<bool>(host, player, "Sneak"));
        movement.Running = true;
        Run(host, player, "Ask");
        Assert.True(Read<bool>(host, player, "Run"));

        var other = Attached(host, "Gait", RefB);
        Run(host, other, "Ask");
        Assert.False(Read<bool>(host, other, "Sneak") || Read<bool>(host, other, "Run") || Read<bool>(host, other, "Sprint"));
    }
}
}
