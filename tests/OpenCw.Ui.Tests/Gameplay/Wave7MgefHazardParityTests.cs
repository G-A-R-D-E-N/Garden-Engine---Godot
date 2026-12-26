using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using Vec3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Gameplay;

[Collection("PlayerHealth")]
public sealed class Wave7MgefHazardParityTests
{
    private sealed class MapEffects(params (string Key, MagicEffectInfo Info)[] entries) : IMagicEffectRecords
    {
        private readonly Dictionary<string, MagicEffectInfo> _map = entries.ToDictionary(e => e.Key, e => e.Info, StringComparer.OrdinalIgnoreCase);

        public MagicEffectInfo? Of(string effectKey) => _map.TryGetValue(effectKey, out var info) ? info : null;
    }

    private sealed class RecordingPresentation : IMagicEffectPresentation
    {
        public List<MagicEffectPresentationEvent> Events { get; } = [];

        public void OnStage(MagicEffectPresentationEvent ev) => Events.Add(ev);
    }

    private sealed class TestTarget(TrackedActorValue tracked = TrackedActorValue.Health) : IEffectTarget
    {
        public List<(TrackedActorValue Av, double Amount)> Changes { get; } = [];
        public bool IsDead => false;
        public bool Tracks(TrackedActorValue actorValue) => actorValue == tracked || tracked == TrackedActorValue.Health;
        public bool Change(TrackedActorValue actorValue, double amount)
        {
            Changes.Add((actorValue, amount));
            return true;
        }
    }

    [Theory]
    [InlineData("SlowTime", MagicEffectKind.SlowTime)]
    [InlineData("Slow Time", MagicEffectKind.SlowTime)]
    [InlineData("DualValueModifier", MagicEffectKind.DualValueModifier)]
    [InlineData("Dual Value Modifier", MagicEffectKind.DualValueModifier)]
    [InlineData("Cloak", MagicEffectKind.Cloak)]
    [InlineData("Invisibility", MagicEffectKind.Invisibility)]
    [InlineData("Chameleon", MagicEffectKind.Chameleon)]
    [InlineData("NightEye", MagicEffectKind.NightEye)]
    [InlineData("Night Eye", MagicEffectKind.NightEye)]
    [InlineData("DetectLife", MagicEffectKind.DetectLife)]
    [InlineData("Paralysis", MagicEffectKind.Paralysis)]
    [InlineData("Frenzy", MagicEffectKind.Frenzy)]
    [InlineData("Calm", MagicEffectKind.Calm)]
    [InlineData("Demoralize", MagicEffectKind.Demoralize)]
    [InlineData("Rally", MagicEffectKind.Rally)]
    [InlineData("Stagger", MagicEffectKind.Stagger)]
    [InlineData("Absorb", MagicEffectKind.Absorb)]
    [InlineData("Dispel", MagicEffectKind.Dispel)]
    [InlineData("SpawnHazard", MagicEffectKind.SpawnHazard)]
    [InlineData("Light", MagicEffectKind.Light)]
    [InlineData("SummonCreature", MagicEffectKind.SummonCreature)]
    [InlineData("CommandSummoned", MagicEffectKind.CommandSummoned)]
    [InlineData("Reanimate", MagicEffectKind.Reanimate)]
    public void MagicEffectArchetypesResolveAllWave7Names(string name, MagicEffectKind expected)
    {
        Assert.Equal(expected, MagicEffectArchetypes.KindOfName(name));
    }

    [Fact]
    public void DualValueModifierDeliversPrimaryAndWeightedSecondaryActorValue()
    {
        var vitals = new PlayerVitals(100, 50, 100, 40);
        var info = new MagicEffectInfo(MagicEffectKind.DualValueModifier, VitalsEffects.RecoverFlag, TrackedActorValue.Strength, 0, "Strength")
        {
            SecondActorValueEditorId = "Endurance",
            SecondActorValueWeight = 0.5f,
        };
        var records = new MapEffects(("dual", info));

        Assert.True(VitalsEffects.Apply(vitals, "buff", [new ConsumableEffect("dual", 4, 60)], records));
        Assert.Contains(vitals.Buffs, b => b.ActorValue == "Strength" && Math.Abs(b.Amount - 4.0) < 1e-6);
        Assert.Contains(vitals.Buffs, b => b.ActorValue == "Endurance" && Math.Abs(b.Amount - 2.0) < 1e-6);
    }

    [Fact]
    public void StateAndActionArchetypesDeliverAndEmitPresentation()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var presentation = new RecordingPresentation();
        var actions = new List<MagicEffectActionEvent>();
        var records = new MapEffects(
            ("jet", new MagicEffectInfo(MagicEffectKind.SlowTime, 0, TrackedActorValue.None) { ImageSpaceModifierKey = "IMAD_Jet", SoundHitKey = "SND_Jet" }),
            ("invis", new MagicEffectInfo(MagicEffectKind.Invisibility, VitalsEffects.NoMagnitudeFlag | VitalsEffects.FXPersistFlag, TrackedActorValue.None) { HitShaderKey = "EFSH_Invis" }),
            ("stagger", new MagicEffectInfo(MagicEffectKind.Stagger, VitalsEffects.HostileFlag | VitalsEffects.PainlessFlag | VitalsEffects.NoHitEffectFlag, TrackedActorValue.None) { HitShaderKey = "EFSH_Hidden" }),
            ("haz", new MagicEffectInfo(MagicEffectKind.SpawnHazard, VitalsEffects.HostileFlag, TrackedActorValue.None) { AssociatedItemKey = "HAZD_Fire" })
        );

        Assert.True(VitalsEffects.Apply(vitals, "jetItem", [new ConsumableEffect("jet", 0.5, 10)], records, onAction: actions.Add, presentation: presentation));
        Assert.True(VitalsEffects.Apply(vitals, "sb", [new ConsumableEffect("invis", 0, 30)], records, onAction: actions.Add, presentation: presentation));
        Assert.True(VitalsEffects.ApplyHostile(vitals, "trap", [new ConsumableEffect("stagger", 1.5, 0)], records, onAction: actions.Add, presentation: presentation));
        Assert.True(VitalsEffects.ApplyHostile(vitals, "spell", [new ConsumableEffect("haz", 0, 0)], records, onAction: actions.Add, presentation: presentation));

        Assert.Contains(vitals.Buffs, b => b.ActorValue == "SlowTime" && Math.Abs(b.Amount - 0.5) < 1e-6);
        Assert.Contains(vitals.Buffs, b => b.ActorValue == "Invisibility");
        Assert.Contains(actions, a => a.Archetype == MagicEffectKind.Stagger && a.Painless);
        Assert.Contains(actions, a => a.Archetype == MagicEffectKind.SpawnHazard && a.AssociatedItemKey == "HAZD_Fire");
        Assert.Contains(presentation.Events, e => e.Effect == "jet" && e.ImageSpaceModifierKey == "IMAD_Jet" && e.SoundKey == "SND_Jet");
        Assert.Contains(presentation.Events, e => e.Effect == "invis" && e.Persist && e.HitShaderKey == "EFSH_Invis");
        Assert.Contains(presentation.Events, e => e.Effect == "stagger" && e.NoHitEffect && e.HitShaderKey is null);
    }

    [Fact]
    public void HideInUiAndNoDeathDispelAndNoRefreshFlagsAreHonored()
    {
        var records = new MapEffects(
            ("hidden", new MagicEffectInfo(MagicEffectKind.ValueModifier, VitalsEffects.HideInUIFlag, TrackedActorValue.Health)),
            ("shown", new MagicEffectInfo(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health))
        );
        var rows = new[]
        {
            new StatusEffectRow("src", "hidden", "Health", 5, 10, false),
            new StatusEffectRow("src", "shown", "Health", 5, 10, false),
        };
        var visible = VitalsEffects.VisibleInUi(rows, records);
        Assert.Single(visible);
        Assert.Equal("shown", visible[0].Effect);

        var active = new ActiveMagicEffects();
        active.Apply("actor1", "s1", "keep", "Health", 1, 60);
        active.Apply("actor1", "s2", "drop", "Health", 1, 60);
        Assert.Equal(1, active.DispelOnDeath("actor1", key => key == "keep"));
        Assert.True(active.HasEffect("actor1", "s1", "keep"));
        Assert.False(active.HasEffect("actor1", "s2", "drop"));
    }

    [Fact]
    public void EffectScalingSeparatesCasterAndTargetPerksAndRespectsNoDurationNoMagnitude()
    {
        var casterCalls = new List<(byte Ep, string? Form, string? Target)>();
        var targetCalls = new List<(byte Ep, string? Form, string? Target)>();
        var records = new MapEffects(
            ("eff", new MagicEffectInfo(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag, TrackedActorValue.Health)),
            ("nodur", new MagicEffectInfo(MagicEffectKind.ValueModifier, VitalsEffects.NoDurationFlag | VitalsEffects.NoMagnitudeFlag, TrackedActorValue.Health))
        );
        var scaling = new EffectScaling(
            records,
            (ep, v, form, target) => { casterCalls.Add((ep, form, target)); return ep == 29 ? v * 2 : v * 1.5; },
            (ep, v, form, target) => { targetCalls.Add((ep, form, target)); return ep == 41 ? v * 0.5 : v; },
            _ => null,
            OpenCommonwealth.Core.GameDifficultyLevel.Normal);

        var scaled = scaling.Cast(new RecordSpellEffect("eff", 10, 10), playerCaster: true, spellKey: "SPEL_1", targetKey: "NPC_1");
        Assert.Equal(10, scaled.Magnitude, 5);
        Assert.Equal(15, scaled.Duration);
        Assert.Contains(casterCalls, c => c.Ep == 29 && c.Form == "SPEL_1" && c.Target == "NPC_1");
        Assert.Contains(targetCalls, c => c.Ep == 41 && c.Form == "SPEL_1" && c.Target == "NPC_1");

        casterCalls.Clear();
        targetCalls.Clear();
        var unchanged = scaling.Cast(new RecordSpellEffect("nodur", 10, 5), playerCaster: true, spellKey: "SPEL_2", targetKey: "NPC_2");
        Assert.Equal(10, unchanged.Magnitude);
        Assert.Equal(5, unchanged.Duration);
        Assert.Empty(casterCalls);
        Assert.Empty(targetCalls);
    }

    [Fact]
    public void WornEnchantmentsSupportsArbitraryActorValuesMulAddAndStateEffects()
    {
        var reader = new FakeRecordReader();
        var armor = "000010:Test.esm";
        var mod = "000020:Test.esm";
        var speedAv = "000030:Test.esm";
        var ench = "000040:Test.esm";
        var mgefInvis = "000050:Test.esm";

        reader.Add(armor, "ARMO");
        reader.Add(speedAv, "AVIF", "SpeedMult");
        reader.Add(mgefInvis, "MGEF");
        reader.Add(ench, "ENCH").Effects = [new MagicEffectRow(mgefInvis, 0f, 0, false)];
        reader.Add(mod, "OMOD").OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.FormFloat, 2, WornEnchantments.ActorValuesProperty, 0u, BitConverter.SingleToUInt32Bits(10f), 0f, new FormKey("Test.esm", 0x30)),
            new OmodPropertyEntry((byte)OmodValueType.FormFloat, 1, WornEnchantments.ActorValuesProperty, 0u, BitConverter.SingleToUInt32Bits(0.5f), 0f, new FormKey("Test.esm", 0x30)),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 0, WornEnchantments.EnchantmentsProperty, 0u, 0u, 0f, new FormKey("Test.esm", 0x40)),
        ];

        var magic = new MapEffects((mgefInvis, new MagicEffectInfo(MagicEffectKind.Invisibility, VitalsEffects.NoMagnitudeFlag, TrackedActorValue.None)));
        var state = new ItemState([mod]);
        var bonuses = WornEnchantments.Read(reader, magic, [new EquippedArmor(armor, state, 1u)]);

        Assert.Equal(15.0, bonuses["SpeedMult"], 5);
        Assert.Equal(1.0, bonuses["Invisibility"], 5);
    }

    [Fact]
    public void HazardDetailsTaperAndExpandedFieldSupportOwnerAndNonValueModifierEffects()
    {
        var records = new MapEffects(
            ("fire", new MagicEffectInfo(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag, TrackedActorValue.Health)),
            ("frenzy", new MagicEffectInfo(MagicEffectKind.Frenzy, VitalsEffects.HostileFlag, TrackedActorValue.None))
        );
        var details = new HazardDetails(
            (uint)(HazardFlags.InheritDurationFromSpawnSpell | HazardFlags.InheritRadiusFromSpawnSpell | HazardFlags.TaperEffectivenessByProximity),
            Model: "Effects/Fire.nif",
            TaperFullEffectRadius: 2f,
            TaperWeight: 1f,
            TaperCurve: 1f);

        Assert.Equal(1.0, details.TaperFactor(1.0, 10.0), 5);
        Assert.Equal(0.5, details.TaperFactor(6.0, 10.0), 5);
        Assert.Equal(0.0, details.TaperFactor(10.0, 10.0), 5);

        var field = new HazardField(records, unitsPerMeter: 10.0);
        var hits = new List<HazardHitEvent>();
        var expired = new List<(string BaseKey, int Id)>();
        field.Hit += hits.Add;
        field.Expired += (b, id) => expired.Add((b, id));

        var info = new HazardInfo(10f, 1f, 0.5f, 0, false, "SPEL_HAZ");
        var spawn = field.Spawn("HAZD_1", info, Vec3.Zero,
            [new ConsumableEffect("fire", 20, 0), new ConsumableEffect("frenzy", 10, 5)],
            details, ownerRefKey: "PLAYER", spawnDurationSeconds: 2.0, spawnRadiusUnits: 100f);

        Assert.NotNull(spawn.Id);
        Assert.Equal("PLAYER", field.OwnerOf("HAZD_1", spawn.Id!.Value));

        var victim = new TestTarget(TrackedActorValue.Health);
        field.Advance(0.5, () => [new HazardVictim(new Vec3(6f, 0f, 0f), false, victim) { RefKey = "NPC_1" }]);
        var hit = Assert.Single(hits);
        Assert.Equal("PLAYER", hit.OwnerRefKey);
        Assert.Equal(0.5, hit.TaperFactor, 5);
        Assert.Equal(5.0, hit.Plan.Specs[0].Amount, 5);
        Assert.Single(hit.Plan.ExtraEffects);

        field.Advance(2.0, () => []);
        Assert.Contains(expired, e => e.BaseKey == "HAZD_1" && e.Id == spawn.Id.Value);
    }

    [Fact]
    public void ProximityMineSupportsFuseDelayDisarmWhileTriggeredAndSneakAllyChecks()
    {
        var config = new ProximityMineConfig(0.5, 2.0) { DetonationDelaySeconds = 1.5 };
        var mine = new ProximityMineState(config);

        Assert.False(mine.Advance(0.5, 1.0));
        Assert.True(mine.Armed);
        Assert.True(mine.Triggered);
        Assert.True(mine.JustTriggered);
        Assert.False(mine.Detonated);
        Assert.False(mine.Advance(1.0, 1.0));
        Assert.False(mine.JustTriggered);
        Assert.True(mine.Advance(0.5, 1.0));
        Assert.True(mine.Detonated);

        // Disarm during triggered fuse window stops detonation.
        var mine2 = new ProximityMineState(new ProximityMineConfig(0, 2.0) { DetonationDelaySeconds = 1.5 });
        var mineInfo = new ProjectileInfo(
            "PROJ_MINE",
            new ProjectileMotion(0f, 0f, 0f, 0f),
            new ProjectilePayload(0f, 0f, 2f, 0f),
            new ProjectileMine(0u, 128u, "EXPL_1", null));
        var placed = new PlacedMine(mineInfo, "WEAP_MINE", "Frag Mine");
        var ledger = new ContainerLedger();
        Assert.False(PlacedMines.Trip(placed, "REF_M", ledger, 1.0, 0.1, mine2, targetIgnoresTraps: true, isAlly: false));
        Assert.False(mine2.Triggered);
        Assert.False(PlacedMines.Trip(placed, "REF_M", ledger, 1.0, 0.1, mine2, targetIgnoresTraps: false, isAlly: true));
        Assert.False(mine2.Triggered);
        Assert.False(PlacedMines.Trip(placed, "REF_M", ledger, 1.0, 0.1, mine2, targetIgnoresTraps: false, isAlly: false));
        Assert.True(mine2.Triggered);

        var xp = 0;
        Assert.True(PlacedMines.TryDisarmInPlace("REF_M", ledger, mine2, isOwnedByOther: true, out var stoleDisarm, gained => xp += gained));
        Assert.True(stoleDisarm);
        Assert.Equal(15, xp);
        Assert.False(mine2.Advance(5.0, 0.5));

        var items = new PlayerItems();
        Assert.True(PlacedMines.TryPickupDisarmed(placed, "REF_M", ledger, items, mine2, isOwnedByOther: true, out var stolePickup));
        Assert.True(stolePickup);
        Assert.Equal(1, items.CountOf("WEAP_MINE"));
    }

    [Fact]
    public void DiseaseSystemRespectsResistanceAndDeliversTrackedAndScriptEffects()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        var records = new MapEffects(
            ("fatigue", new MagicEffectInfo(MagicEffectKind.ValueModifier, VitalsEffects.DetrimentalFlag, TrackedActorValue.Fatigue)),
            ("scriptDis", new MagicEffectInfo(MagicEffectKind.Script, VitalsEffects.DetrimentalFlag, TrackedActorValue.None))
        );
        var scriptStarted = false;

        Assert.False(DiseaseSystem.CanContract(100, 0.99));
        Assert.False(DiseaseSystem.TryContract(vitals, "DIS_1", [new ConsumableEffect("fatigue", 10, 0)], records, 75, 0.5));
        Assert.False(vitals.HasDisease);

        Assert.True(DiseaseSystem.TryContract(vitals, "DIS_1",
            [new ConsumableEffect("fatigue", 10, 0), new ConsumableEffect("scriptDis", 1, 60)],
            records, 25, 0.5, startScript: (_, _) => { scriptStarted = true; return true; }));
        Assert.True(vitals.HasDisease);
        Assert.True(scriptStarted);
        Assert.True(DiseaseSystem.ShouldPersistAcrossRest(true));
        Assert.True(VitalsEffects.CureDiseases(vitals));
        Assert.False(vitals.HasDisease);
    }

    [Fact]
    public void HitEffectsAndWeaponHitEffectsRouteBeneficialSpecialAndInstantScriptEffects()
    {
        var reader = new FakeRecordReader();
        var ench = "000100:Test.esm";
        var mgefHeal = "000101:Test.esm";
        var mgefStagger = "000102:Test.esm";
        var mgefScript = "000103:Test.esm";
        var mgefNoRef = "000104:Test.esm";
        var healRec = reader.Add(mgefHeal, "MGEF");
        healRec.Scalars["MGEF\\Archetype"] = "0";
        healRec.Scalars["MGEF\\Flags"] = "0";
        healRec.Rows = [];
        var stagRec = reader.Add(mgefStagger, "MGEF");
        stagRec.Scalars["MGEF\\Archetype"] = "18";
        stagRec.Scalars["MGEF\\Flags"] = (VitalsEffects.HostileFlag | VitalsEffects.PainlessFlag).ToString();
        stagRec.Rows = [];
        var scrRec = reader.Add(mgefScript, "MGEF");
        scrRec.Scalars["MGEF\\Archetype"] = "6";
        scrRec.Scalars["MGEF\\Flags"] = "0";
        scrRec.Rows = [];
        var nrRec = reader.Add(mgefNoRef, "MGEF");
        nrRec.Scalars["MGEF\\Archetype"] = "0";
        nrRec.Scalars["MGEF\\Flags"] = VitalsEffects.NoRefreshFlag.ToString();
        nrRec.Rows = [];
        reader.Add(ench, "ENCH").Effects =
        [
            new MagicEffectRow(mgefStagger, 1f, 0, false),
            new MagicEffectRow(mgefScript, 1f, 0, false),
        ];

        var prevSchema = MagicEffectArchetypes.Schema;
        try
        {
            MagicEffectArchetypes.Schema = new TestSchema();
            var specials = new List<MagicEffectActionEvent>();
            var active = new ActiveMagicEffects();
            var target = new TestTarget(TrackedActorValue.Health);
            var hit = new HitEffect(target, "PLAYER", new ConditionSubject("NPC_1", active))
            {
                OnSpecialEffect = specials.Add,
                Presentation = new RecordingPresentation(),
            };
            HitEffects.Apply(new EffectApplier(), reader, ench, [[], []], hit);
            Assert.Contains(specials, s => s.Archetype == MagicEffectKind.Stagger && s.Painless);
            Assert.Single(active.TakeInstantScripts());

            var weaponSpecials = new List<MagicEffectActionEvent>();
            Assert.True(WeaponHitEffects.ApplyOnHit(new EffectApplier(), target, reader, [ench], null, weaponSpecials.Add));
            Assert.Contains(weaponSpecials, s => s.Archetype == MagicEffectKind.Stagger);
            Assert.Contains(weaponSpecials, s => s.Archetype == MagicEffectKind.Script);

            // NoRefresh preserves existing active effect when re-consumed.
            active.Apply(PlayerIdentity.PlayerRefKey, "POT_1", mgefNoRef, "", 5, 30);
            active.Advance(10);
            var before = active.Capture().Single().RemainingSeconds;
            ActiveSpellEffects.Consume(active, PlayerIdentity.PlayerRefKey, "POT_1",
                [new ConsumableEffect(mgefNoRef, 5, 30, ConditionsMet: true)],
                _ => true, records: reader);
            Assert.Equal(before, active.Capture().Single().RemainingSeconds, 5);

            // RunOn 1 (Caster), 2 (Reference), 3 (CombatTarget), 4 (LinkedRef) resolve through ConditionSubject.
            var getHealthId = ConditionFunctions.Id("GetHealthPercentage");
            Assert.True(getHealthId.HasValue && getHealthId.Value > 0, "GetHealthPercentage condition function must exist in schema");
            var getHealth = (ushort)getHealthId!.Value;
            {
                var healthMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    ["SUBJ"] = 0.25,
                    ["CASTER"] = 0.50,
                    ["REFX"] = 0.75,
                    ["COMBAT"] = 0.90,
                    ["LINK"] = 0.10,
                };
                var subject = new ConditionSubject("SUBJ", HealthFraction: key => healthMap.TryGetValue(key, out var h) ? h : null)
                {
                    Caster = "CASTER",
                    CombatTarget = "COMBAT",
                    LinkedRef = "LINK",
                    ReferenceResolver = id => id == 42u ? "REFX" : null,
                };
                RecordCondition Cond(int runOn, uint reference, float expected) =>
                    new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(expected), getHealth, 0, 0, 0, (uint)runOn, reference, 0, null, null), null, null, null, null);
                Assert.True(ActiveSpellEffects.Met(reader, [Cond(0, 0, 0.25f)], subject));
                Assert.True(ActiveSpellEffects.Met(reader, [Cond(1, 0, 0.50f)], subject));
                Assert.True(ActiveSpellEffects.Met(reader, [Cond(2, 42u, 0.75f)], subject));
                Assert.True(ActiveSpellEffects.Met(reader, [Cond(3, 0, 0.90f)], subject));
                Assert.True(ActiveSpellEffects.Met(reader, [Cond(4, 0, 0.10f)], subject));
            }
        }
        finally
        {
            MagicEffectArchetypes.Schema = prevSchema;
        }
    }

    private sealed class TestSchema : IArchetypeSchema
    {
        public IReadOnlyList<(string Name, uint Value)> Members(string signature, string path) =>
        [
            ("ValueModifier", 0),
            ("Script", 6),
            ("Stagger", 18),
        ];
    }
}
