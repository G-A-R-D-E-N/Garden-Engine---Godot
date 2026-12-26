using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using OmodPropertyEntry = Radicle.Interop.OmodPropertyEntry;
using OmodValueType = Radicle.Interop.OmodValueType;

namespace OpenCw.Ui.Tests.Gameplay;

[Collection("PlayerHealth")]
public sealed class Wave7OmodPerkTests : IDisposable
{
    private static readonly FormKey PerkA = new("Synthetic.esp", 0x501);
    private static readonly FormKey SpellA = new("Synthetic.esp", 0x502);
    private static readonly FormKey SpellB = new("Synthetic.esp", 0x503);
    private static readonly FormKey ListA = new("Synthetic.esp", 0x504);
    private static readonly FormKey KwA = new("Synthetic.esp", 0x505);
    private static readonly FormKey KwB = new("Synthetic.esp", 0x506);
    private static readonly FormKey EnchA = new("Synthetic.esp", 0x507);
    private static readonly FormKey AvA = new("Synthetic.esp", 0x508);
    private static readonly FormKey ZoomLow = new("Synthetic.esp", 0x509);
    private static readonly FormKey ZoomHigh = new("Synthetic.esp", 0x50A);
    private static readonly FormKey AimA = new("Synthetic.esp", 0x50B);
    private static readonly FormKey MatA = new("Synthetic.esp", 0x50C);
    private static readonly FormKey ArmorA = new("Synthetic.esp", 0x50D);
    private static readonly FormKey MiscA = new("Synthetic.esp", 0x50E);

    public void Dispose()
    {
        MagicEffectArchetypes.Schema = null;
    }

    private static OmodPropertyEntry FloatRow(byte fn, ushort prop, float value, float step = 0f) =>
        new((byte)OmodValueType.Float, fn, prop, BitConverter.SingleToUInt32Bits(value), 0, step, null);

    private static OmodPropertyEntry IntRow(byte fn, ushort prop, int value, float step = 0f) =>
        new((byte)OmodValueType.Int, fn, prop, unchecked((uint)value), 0, step, null);

    private static OmodPropertyEntry IntMulAddRow(ushort prop, float mult, float step = 0f) =>
        new((byte)OmodValueType.Int, 1, prop, BitConverter.SingleToUInt32Bits(mult), 0, step, null);

    private static OmodPropertyEntry FormIntMulAddRow(ushort prop, FormKey form, float mult, float step = 0f) =>
        new((byte)OmodValueType.FormInt, 1, prop, 0, BitConverter.SingleToUInt32Bits(mult), step, form);

    private static OmodPropertyEntry FormIntRow(byte fn, ushort prop, FormKey form, int value = 0) =>
        new((byte)OmodValueType.FormInt, fn, prop, 0, unchecked((uint)value), 0f, form);

    private static OmodPropertyEntry FormFloatRow(byte fn, ushort prop, FormKey form, float value, float step = 0f) =>
        new((byte)OmodValueType.FormFloat, fn, prop, 0, BitConverter.SingleToUInt32Bits(value), step, form);

    private static OmodPropertyEntry BoolRow(byte fn, ushort prop, bool value) =>
        new((byte)OmodValueType.Bool, fn, prop, value ? 1u : 0u, 0, 0f, null);

    private static OmodPropertyEntry EnumRow(byte fn, ushort prop, uint value) =>
        new((byte)OmodValueType.Enum, fn, prop, value, 0, 0f, null);

    private static WeaponInfo BaseWeapon() => new(
        new WeaponCore(9, "AMMO0", 10, 100, 1, 2000, 1) { Weight = 10, Value = 100 },
        new WeaponTiming(new WeaponAnimationTiming(0.5, 2.0, 0.2), new WeaponPerformance(0, 1.0, 20) { ReloadSpeed = 1.0 }),
        new WeaponLinks(new WeaponRecoil(1.0, 2.0, 1.0, 5, new WeaponRecoilCurve(1.0, 1.0, 10.0, 0.0)), null, null)
        {
            Keywords = [KwA.ToString()],
            Enchantments = [EnchA.ToString()],
            ActorValues = [(AvA.ToString(), 20.0)],
        });

    private sealed class PriorityModRecords(
        Dictionary<string, OmodModProperties> mods,
        Dictionary<string, float>? zooms = null,
        Dictionary<string, double>? ammo = null) : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) => mods.GetValueOrDefault(modKey)?.Rows;
        public OmodModProperties? Mod(string modKey) => mods.GetValueOrDefault(modKey);
        public byte Priority(string modKey) => mods.GetValueOrDefault(modKey)?.Priority ?? 0;
        public float? ZoomFovMultiplier(string zoomKey) => zooms is not null && zooms.TryGetValue(zoomKey, out var fov) ? fov : null;
        public double? AmmoDamage(string ammoKey) => ammo is not null && ammo.TryGetValue(ammoKey, out var dmg) ? dmg : null;
    }

    [Fact]
    public void MulAddAppliesToIntAndFormIntProperties()
    {
        Assert.Equal(150.0, ObjectModMath.ApplyNumeric(100.0, 100.0, IntMulAddRow(WeaponProperty.AttackDamage, 0.5f)), 4);
        Assert.Equal(150.0, ObjectModMath.ApplyNumeric(100.0, 100.0, FormIntMulAddRow(ArmorProperty.DamageTypeValues, KwA, 0.5f)), 4);
        Assert.Equal(150.0, OmodFold.Number(100.0, 100.0, IntMulAddRow(WeaponProperty.AttackDamage, 0.5f)), 4);
        Assert.Equal(150.0, OmodFold.Number(100.0, 100.0, FormIntMulAddRow(ArmorProperty.DamageTypeValues, KwA, 0.5f)), 4);
    }

    [Fact]
    public void MulAddIsAdditiveOnBaseInsteadOfCompounding()
    {
        var twoQuarterMods = ObjectModMath.Fold(100.0, [
            FloatRow(1, WeaponProperty.AttackDamage, 0.25f),
            FloatRow(1, WeaponProperty.AttackDamage, 0.25f),
        ], WeaponProperty.AttackDamage);
        Assert.Equal(150.0, twoQuarterMods, 4);

        var addThenMulAdd = ObjectModMath.Fold(100.0, [
            FloatRow(2, WeaponProperty.AttackDamage, 10f),
            FloatRow(1, WeaponProperty.AttackDamage, 0.5f),
        ], WeaponProperty.AttackDamage);
        Assert.Equal(160.0, addThenMulAdd, 4);

        var weapon = ObjectModMath.Apply(BaseWeapon(), [
            FloatRow(2, WeaponProperty.AttackDamage, 10f),
            FloatRow(1, WeaponProperty.AttackDamage, 0.5f),
        ]);
        Assert.Equal(160.0, weapon.BaseDamage, 4);

        var typed = WeaponDamageChannels.Apply([new WeaponTypedDamage(KwA.ToString(), 100)], [
            FormFloatRow(1, WeaponDamageChannels.DamageTypeValuesProperty, KwA, 0.25f),
            FormFloatRow(1, WeaponDamageChannels.DamageTypeValuesProperty, KwA, 0.25f),
        ]);
        Assert.Equal(150.0, Assert.Single(typed).Amount, 4);

        var reader = new FakeRecordReader();
        var armor = reader.Add(ArmorA.ToString(), "ARMO", "Armor");
        armor.Scalars[DamageResistanceRecords.RatingPath] = "100";
        var profile = DamageResistanceRecords.WithModRows(reader, DamageResistanceRecords.OfArmor(reader, ArmorA.ToString()), [
            FloatRow(1, DamageResistanceRecords.ArmorRatingProperty, 0.25f),
            FloatRow(1, DamageResistanceRecords.ArmorRatingProperty, 0.25f),
        ]);
        Assert.Equal(150.0, profile.Ballistic, 4);

        var stack = new ObjectModStack(
            key => key == "M" ? [FloatRow(1, WeaponProperty.AttackDamage, 0.25f), FloatRow(1, WeaponProperty.AttackDamage, 0.25f)] : [],
            _ => false,
            (_, _) => false);
        Assert.True(stack.Attach("P", "W", "M"));
        Assert.Equal(150.0, stack.Stat("P", "W", WeaponProperty.AttackDamage, 100.0), 4);
    }

    [Fact]
    public void PrioritySortingAndStepScalingWorkOnWeaponOmods()
    {
        var records = new PriorityModRecords(
            new Dictionary<string, OmodModProperties>
            {
                ["HIGH"] = new(ObjectModMath.WeaponFormType, [FloatRow(0, WeaponProperty.AttackDamage, 50f), FormIntRow(0, WeaponProperty.ZoomData, ZoomHigh)], Priority: 20),
                ["LOW"] = new(ObjectModMath.WeaponFormType, [FloatRow(0, WeaponProperty.AttackDamage, 10f), FormIntRow(0, WeaponProperty.ZoomData, ZoomLow)], Priority: 5),
            },
            zooms: new Dictionary<string, float> { [ZoomLow.ToString()] = 0.8f, [ZoomHigh.ToString()] = 0.4f });

        var modded = ObjectModMath.Apply(BaseWeapon(), ["HIGH", "LOW"], records);
        Assert.Equal(50.0, modded.BaseDamage, 4);
        Assert.Equal(ZoomHigh.ToString(), modded.ZoomKey);
        Assert.Equal(0.4f, modded.ZoomFovMultiplier);

        var stepped = ObjectModMath.Apply(BaseWeapon(), [FloatRow(1, WeaponProperty.AttackDamage, 0.2f, step: 10f)], rank: 3);
        Assert.Equal(140.0, stepped.BaseDamage, 4);
    }

    [Fact]
    public void WeaponOmodHandlesListRemActorValuesWeightValueSoundAimAndFlags()
    {
        var modded = ObjectModMath.Apply(BaseWeapon(), [
            FormIntRow(1, WeaponProperty.Keywords, KwA),
            FormIntRow(2, WeaponProperty.Keywords, KwB),
            FormIntRow(1, WeaponProperty.Enchantments, EnchA),
            FormFloatRow(1, WeaponProperty.ActorValues, AvA, 0.5f),
            FormFloatRow(2, WeaponProperty.ActorValues, AvA, 5f),
            FloatRow(2, WeaponProperty.Weight, 2.5f),
            IntRow(1, WeaponProperty.Value, BitConverter.ToInt32(BitConverter.GetBytes(0.5f), 0)),
            EnumRow(0, WeaponProperty.SoundLevel, 3),
            FloatRow(0, WeaponProperty.SoundLevelMult, 0.2f),
            FormIntRow(0, WeaponProperty.AimModel, AimA),
            FloatRow(0, WeaponProperty.AimModelConeIncreasePerShot, 1.5f),
            FloatRow(0, WeaponProperty.AimModelRecoilDiminishSpringForce, 4.0f),
            FormIntRow(2, WeaponProperty.MaterialSwaps, MatA),
            FloatRow(0, WeaponProperty.ColorRemappingIndex, 2.0f),
            BoolRow(0, WeaponProperty.BoltAction, true),
            BoolRow(0, WeaponProperty.HoldInputToPower, true),
            BoolRow(0, WeaponProperty.RepeatableSingleFire, true),
            BoolRow(0, WeaponProperty.ChargeAttack, true),
            BoolRow(0, WeaponProperty.DisableShells, true),
        ]);

        Assert.Equal([KwB.ToString()], modded.Links.Keywords);
        Assert.Empty(modded.Links.Enchantments);
        Assert.Equal(35.0, Assert.Single(modded.Links.ActorValues).Amount, 4);
        Assert.Equal(12.5, modded.Weight, 4);
        Assert.Equal(150.0, modded.Core.Value, 4);
        Assert.Equal(3, modded.Links.SoundLevel);
        Assert.Equal(0.2f, modded.Links.SoundLevelMult);
        Assert.Equal(AimA.ToString(), modded.Links.AimModelKey);
        Assert.Equal(1.5f, modded.Links.AimConeIncreasePerShot);
        Assert.Equal(4.0, modded.Recoil!.DiminishSpringForce, 4);
        Assert.Equal([MatA.ToString()], modded.Links.MaterialSwaps);
        Assert.Equal(2.0f, modded.Links.ColorRemappingIndex);
        Assert.True(modded.Timing.Flags.BoltAction);
        Assert.True(modded.Timing.Flags.HoldInputToPower);
        Assert.True(modded.Timing.Flags.RepeatableSingleFire);
        Assert.True(modded.Timing.Flags.ChargeAttack);
        Assert.True(modded.Timing.Flags.DisableShells);
    }

    [Fact]
    public void FoldItemUsesPerFormTypeWeightAndValueProperties()
    {
        var weaponFacts = ObjectModMath.FoldItem(10, 100, [
            FloatRow(2, WeaponProperty.Weight, 5f),
            IntRow(2, WeaponProperty.Value, 25),
        ], ObjectModMath.WeaponFormType);
        Assert.Equal(15.0, weaponFacts.Weight, 4);
        Assert.Equal(125.0, weaponFacts.Value, 4);

        var armorFacts = ObjectModMath.FoldItem(20, 200, [
            FloatRow(2, ArmorProperty.Weight, 4f),
            IntRow(2, ArmorProperty.Value, 50),
        ], ObjectModMath.ArmorFormType);
        Assert.Equal(24.0, armorFacts.Weight, 4);
        Assert.Equal(250.0, armorFacts.Value, 4);
    }

    [Fact]
    public void ModdedItemKeywordsFiltersPropertyIdHonorsSetAndSortsPriority()
    {
        var reader = new FakeRecordReader();
        var weap = reader.Add("000010:Test.esm", "WEAP", "Rifle");
        weap.Lists["WEAP\\Keywords"] = [KwA.ToString()];
        var mHigh = reader.Add("000020:Test.esm", "OMOD", "High");
        mHigh.Scalars["OMOD\\Priority"] = "10";
        mHigh.OmodRows = [FormIntRow(0, WeaponProperty.Keywords, KwB), FormIntRow(2, WeaponProperty.Ammo, KwA)];
        var mLow = reader.Add("000021:Test.esm", "OMOD", "Low");
        mLow.Scalars["OMOD\\Priority"] = "1";
        mLow.OmodRows = [FormIntRow(2, WeaponProperty.Keywords, KwA)];

        Assert.False(ModdedItemKeywords.Has(reader, "000010:Test.esm", ["000020:Test.esm", "000021:Test.esm"], KwA.ToString()));
        Assert.True(ModdedItemKeywords.Has(reader, "000010:Test.esm", ["000020:Test.esm", "000021:Test.esm"], KwB.ToString()));
    }

    [Fact]
    public void ArmorAndNpcOmodEvaluatorsApplyFullPropertySets()
    {
        var armorBase = new ArmorInstanceState(40, 10, 100, 200, new DamageResistanceProfile(40, 20, 0, 0))
        {
            Keywords = [KwA.ToString()],
            ActorValues = [(AvA.ToString(), 10.0)],
        };
        var armor = ArmorObjectModEvaluator.Apply(armorBase, [
            FloatRow(1, ArmorProperty.Health, 0.5f),
            IntRow(2, ArmorProperty.AddonIndex, 3),
            FloatRow(0, ArmorProperty.ColorRemappingIndex, 1.5f),
            FormIntRow(2, ArmorProperty.MaterialSwaps, MatA),
            FormIntRow(1, ArmorProperty.Keywords, KwA),
            FormIntRow(2, ArmorProperty.Keywords, KwB),
            FormFloatRow(1, ArmorProperty.ActorValues, AvA, 0.5f),
        ]);
        Assert.Equal(300.0, armor.Health, 4);
        Assert.Equal(3, armor.AddonIndex);
        Assert.Equal(1.5f, armor.ColorRemappingIndex);
        Assert.Equal([MatA.ToString()], armor.MaterialSwaps);
        Assert.Equal([KwB.ToString()], armor.Keywords);
        Assert.Equal(15.0, Assert.Single(armor.ActorValues).Amount, 4);

        var npc = NpcObjectModEvaluator.Apply(new NpcOmodResult(), [
            FormIntRow(2, NpcOmodProperty.ForcedInventory, ArmorA),
            FormIntRow(2, NpcOmodProperty.ForcedInventory, MiscA),
            FormIntRow(2, NpcOmodProperty.Keywords, KwA),
            FormIntRow(2, NpcOmodProperty.Enchantments, EnchA),
            FormIntRow(2, NpcOmodProperty.MaterialSwaps, MatA),
            FloatRow(2, NpcOmodProperty.XpOffset, 25f),
            FloatRow(0, NpcOmodProperty.ColorRemappingIndex, 0.75f),
        ]);
        Assert.Equal([ArmorA.ToString(), MiscA.ToString()], npc.ForcedInventory);
        Assert.Equal([KwA.ToString()], npc.Keywords);
        Assert.Equal([EnchA.ToString()], npc.Enchantments);
        Assert.Equal([MatA.ToString()], npc.MaterialSwaps);
        Assert.Equal(25.0, npc.XpOffset, 4);
        Assert.Equal(0.75f, npc.ColorRemappingIndex);
    }

    [Fact]
    public void PerkNonNumericFunctionsAndNewEntryPointsWork()
    {
        var record = new PerkEntryPointsRecord(PerkA, [
            new(0, 1, PerkEntryPointEvaluator.ModAddLeveledListOnDeath, PerkEntryPointEvaluator.AddLeveledList, 3, null, [], PerkFunctionType.LeveledItem, Form: ListA),
            new(0, 2, PerkEntryPointEvaluator.Activate, PerkEntryPointEvaluator.AddActivateChoice, 4, null, [], PerkFunctionType.LabeledSpell, Form: SpellA, Text: "Feed"),
            new(0, 1, PerkEntryPointEvaluator.ApplyCombatHitSpell, PerkEntryPointEvaluator.SelectSpell, 5, null, [], PerkFunctionType.Spell, Form: SpellB),
            new(0, 1, PerkEntryPointEvaluator.Activate, PerkEntryPointEvaluator.SetText, 6, null, [], PerkFunctionType.Text, Text: "Override"),
            new(0, 1, PerkEntryPointEvaluator.ModIgnoreTraps, PerkEntryPointEvaluator.SetValue, 1, 1f, []),
            new(0, 1, PerkEntryPointEvaluator.ModVatsAttackActionPoints, PerkEntryPointEvaluator.MultiplyValue, 1, 0.5f, []),
            new(0, 1, PerkEntryPointEvaluator.ModVatsGunFu2ndTargetDmgMult, PerkEntryPointEvaluator.MultiplyValue, 1, 1.25f, []),
            new(0, 1, PerkEntryPointEvaluator.ModVatsGunFu3rdTargetDmgMult, PerkEntryPointEvaluator.MultiplyValue, 1, 1.5f, []),
            new(0, 1, PerkEntryPointEvaluator.ModifyOutgoingLimbDamage, PerkEntryPointEvaluator.MultiplyValue, 1, 2.0f, []),
            new(0, 1, PerkEntryPointEvaluator.ModRicochetChance, PerkEntryPointEvaluator.AddValue, 1, 0.1f, []),
        ]);

        var ev = new PerkEntryPointEvaluator(_ => [new HeldPerk(PerkA, 1)], _ => record, (_, _) => true);
        Assert.Equal([ListA], ev.CollectLeveledLists(PerkEntryPointEvaluator.ModAddLeveledListOnDeath, "Player"));
        var choice = Assert.Single(ev.CollectActivateChoices("Player"));
        Assert.Equal("Feed", choice.Label);
        Assert.Equal(SpellA, choice.Spell);
        Assert.Equal([SpellB], ev.CombatHitSpells("Player"));
        Assert.Equal("Override", ev.ResolveText(PerkEntryPointEvaluator.Activate, "Player", "Default"));
        Assert.True(ev.IgnoreTraps("Player"));
        Assert.Equal(10.0, ev.VatsAttackActionPoints("Player", 20.0), 4);
        Assert.Equal(1.25, ev.VatsGunFuDamageMult("Player", 1, 1.0), 4);
        Assert.Equal(1.5, ev.VatsGunFuDamageMult("Player", 2, 1.0), 4);
        Assert.Equal(20.0, ev.OutgoingLimbDamage("Player", 10.0), 4);
        Assert.Equal(0.1, ev.RicochetChance("Player", 0.0), 4);

        var prompts = ActivationPrompt.ExtraPromptsFor("Raider", new ActivationPromptContext(ExtraChoices: [choice]));
        Assert.Equal("Feed", Assert.Single(prompts).Verb);
    }

    [Fact]
    public void CanonicalPerkSubjectsAreSharedAcrossSimulationAndPapyrus()
    {
        Assert.Equal(PerkSubject.Spell, PerkEntryPointSubjects.Of(PerkEntryPointEvaluator.ModSpellMagnitude, 1));
        Assert.Equal(PerkSubject.Spell, PerkEntryPointSubjects.Of(PerkEntryPointEvaluator.ModSpellDuration, 1));
        Assert.Equal(PerkSubject.Item, PerkEntryPointSubjects.Of(PerkEntryPointEvaluator.ModArmorWeight, 1));
        Assert.Equal(PerkSubject.Weapon, PerkEntryPointSubjects.Of(PerkEntryPointEvaluator.ApplyCombatHitSpell, 1));
        Assert.Equal(PerkSubjectKind.Spell, PerkEntrySubjectTable.Of(PerkEntryPointEvaluator.ModSpellMagnitude, 1));
        Assert.Equal(PerkSubjectKind.Item, PerkEntrySubjectTable.Of(PerkEntryPointEvaluator.ModArmorWeight, 1));
    }

    [Fact]
    public void PlayerPerksFiresPerkAddedAndPerkAbilitiesCapturesNonAvEffects()
    {
        var store = new PlayerPerks();
        var added = new List<(string Perk, int Rank)>();
        store.PerkAdded += (perk, rank) => added.Add((perk, rank));
        Assert.True(store.Add(PerkA.ToString(), 1, []));
        Assert.True(store.Increment(PerkA.ToString(), 2));
        Assert.Equal([(PerkA.ToString(), 1), (PerkA.ToString(), 2)], added);

        MagicEffectArchetypes.Schema = RadiationTestArchetypeSchema.Instance;
        var reader = new FakeRecordReader();
        var scriptMgefId = "000030:Test.esm";
        var scriptMgef = reader.Add(scriptMgefId, "MGEF", "ScriptEff");
        scriptMgef.Scalars["MGEF\\Archetype"] = "1";
        scriptMgef.Scalars["MGEF\\Flags"] = "0";
        scriptMgef.Conditions = 0;
        var ability = reader.Add(SpellA.ToString(), "SPEL", "Passive");
        ability.Scalars["SPEL\\Type"] = ((IRecordReader)reader).SchemaValue("SPEL", "SPEL\\Type", "Ability")!.Value.ToString();
        ability.SpellEffects = [new RecordSpellEffect(scriptMgefId, 0, 0, false)];

        var found = PerkAbilities.Find(reader, new Dictionary<string, int>(), [SpellA.ToString()]);
        Assert.Empty(found.Effects);
        Assert.Equal(scriptMgefId, Assert.Single(found.NonAvEffects).EffectId);
    }

    [Fact]
    public void ArmorRatingPreservesPriorBallisticDamageTypeAdjustment()
    {
        var basis = new ArmorInstanceState(40, 10, 50, 100, new DamageResistanceProfile(40, 0, 0, 0));
        var rows = new[]
        {
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, ArmorProperty.DamageTypeValues, 0, 10, 0f, KwA),
            IntRow(2, ArmorProperty.Rating, 5),
        };
        var result = ArmorObjectModEvaluator.Apply(basis, rows, key => string.Equals(key, KwA.ToString(), StringComparison.OrdinalIgnoreCase) ? DamageType.Ballistic : null);
        Assert.Equal(45.0, result.Rating, 4);
        Assert.Equal(55.0, result.Resistances.Ballistic, 4);
    }

    [Fact]
    public void WeaponInfoReaderInitializesValueAndAimConeFields()
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["WEAP\\Value"] = "250",
        };
        var linked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AMDL\\ConeOfFireMinAngle"] = "1.5",
            ["AMDL\\ConeOfFireMaxAngle"] = "6.0",
            ["AMDL\\ConeOfFireIncreasePerShot"] = "0.75",
            ["AMDL\\ConeOfFireDecreasePerSec"] = "2.5",
            ["AMDL\\ConeOfFireDecreaseDelayMs"] = "120",
            ["AMDL\\ConeOfFireSneakMult"] = "0.5",
            ["AMDL\\ConeOfFireIronSightsMult"] = "0.6",
            ["AMDL\\StabilityBaseStability"] = "0.8",
        };
        var info = WeaponInfo.Read(
            path => fields.GetValueOrDefault(path),
            path => path == "WEAP\\AimModel" ? AimA.ToString() : null,
            linkedField: (_, path) => linked.GetValueOrDefault(path));
        Assert.Equal(250.0, info.Core.Value, 4);
        Assert.Equal(0.75f, info.Links.AimConeIncreasePerShot);
        Assert.Equal(2.5f, info.Links.AimConeDecreasePerSec);
        Assert.Equal(120f, info.Links.AimConeDecreaseDelayMs);
        Assert.Equal(0.5f, info.Links.AimConeSneakMult);
    }

    private sealed class AimModelSwapModRecords(Dictionary<string, OmodModProperties> mods, Dictionary<string, WeaponAimModelData> aimModels) : IObjectModRecords
    {
        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) => mods.GetValueOrDefault(modKey)?.Rows;
        public OmodModProperties? Mod(string modKey) => mods.GetValueOrDefault(modKey);
        public byte Priority(string modKey) => mods.GetValueOrDefault(modKey)?.Priority ?? 0;
        public WeaponAimModelData? AimModelData(string aimModelKey) => aimModels.GetValueOrDefault(aimModelKey);
    }

    [Fact]
    public void AimModelSwapLoadsReplacementRecoilAndConeBeforeNumericRows()
    {
        var replacement = new WeaponAimModelData(
            new WeaponRecoil(0.2, 0.4, 1.5, 8, new WeaponRecoilCurve(2.0, 1.2, 5.0, -1.0)),
            0.5f, 3.0f, 0.25f, 4.0f, 50f, 0.4f, 0.3f, 0.9f);
        var mods = new AimModelSwapModRecords(
            new Dictionary<string, OmodModProperties>(StringComparer.OrdinalIgnoreCase)
            {
                ["swap"] = new(ObjectModMath.WeaponFormType,
                [
                    FormIntRow(0, WeaponProperty.AimModel, AimA),
                    FloatRow(2, WeaponProperty.AimModelMinConeDegrees, 0.5f),
                ], Priority: 1),
            },
            new Dictionary<string, WeaponAimModelData>(StringComparer.OrdinalIgnoreCase)
            {
                [AimA.ToString()] = replacement,
            });
        var updated = ObjectModMath.Apply(BaseWeapon(), ["swap"], mods);
        Assert.Equal(AimA.ToString(), updated.Links.AimModelKey);
        Assert.Equal(0.2, updated.Recoil!.MinPerShot, 4);
        Assert.Equal(1.0f, updated.AimConeMinDegrees);
        Assert.Equal(3.0f, updated.AimConeMaxDegrees);
        Assert.Equal(0.25f, updated.Links.AimConeIncreasePerShot);
        Assert.Equal(0.9f, updated.AimBaseStability);
    }

    [Fact]
    public void PerkQuestStageResolveRankTargetFollowsNextPerkChain()
    {
        const string head = "000100:Test.esm";
        const string rank2 = "000101:Test.esm";
        var reader = new FakeRecordReader();
        reader.Add(head, "PERK").Scalars["PERK\\NextPerk"] = rank2;
        reader.Add(rank2, "PERK");

        Assert.Equal((head, 1), PerkQuestStageEffects.ResolveRankTarget(reader, head, 1));
        Assert.Equal((rank2, 1), PerkQuestStageEffects.ResolveRankTarget(reader, head, 2));
        Assert.Equal((rank2, 2), PerkQuestStageEffects.ResolveRankTarget(reader, head, 3));
    }
}
