using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class SurvivalModeParityTests : IDisposable
{
    public SurvivalModeParityTests() => ResetState();

    public void Dispose() => ResetState();

    private static void ResetState()
    {
        GameDifficulty.Configure(["very_easy", "easy", "normal", "hard", "very_hard", "survival"], "normal", 5);
        GameDifficulty.SetSurvivalOptedOut(false);
        GameDifficulty.Set("normal");
        SurvivalGate.Reset();
    }

    [Fact]
    public void SaveWriterGateBlocksManualSaveInSurvivalMode()
    {
        var gate = new SaveWriterGate(() => _ => true);
        Assert.True(gate.CanSave(out var normalReason));
        Assert.Equal(string.Empty, normalReason);

        GameDifficulty.Set("survival");
        Assert.False(gate.CanSave(out var survivalReason));
        Assert.Contains("bed", survivalReason, StringComparison.OrdinalIgnoreCase);

        GameDifficulty.Set("normal");
        Assert.True(gate.CanSave(out var restoredReason));
        Assert.Equal(string.Empty, restoredReason);
    }

    [Fact]
    public void FastTravelWhitelistAllowsOnlyWhitelistedMarkersInSurvival()
    {
        const string institute = "000100:Fallout4.esm";
        const string sanctuary = "000200:Fallout4.esm";
        var instituteMarker = new MapMarker(institute, "Institute", "location", 0, 0, Discovered: true, CanFastTravel: true);
        var sanctuaryMarker = new MapMarker(sanctuary, "Sanctuary", "location", 100, 0, Discovered: true, CanFastTravel: true);

        GameDifficulty.Set("survival");
        var parityContext = new FastTravelParityContext(Survival: true);
        var paritySettings = new FastTravelParitySettings(1, 500);
        Assert.False(FastTravelEvaluator.Decide(instituteMarker, parityContext, paritySettings).Allowed);
        Assert.False(FastTravelEvaluator.Decide(sanctuaryMarker, parityContext, paritySettings).Allowed);
        Assert.NotNull(SurvivalGate.FastTravelRefusal(institute));

        SurvivalGate.AllowFastTravelDestination(institute);
        Assert.Null(SurvivalGate.FastTravelRefusal(institute));
        Assert.NotNull(SurvivalGate.FastTravelRefusal(sanctuary));
        Assert.True(FastTravelEvaluator.Decide(instituteMarker, parityContext, paritySettings).Allowed);
        Assert.False(FastTravelEvaluator.Decide(sanctuaryMarker, parityContext, paritySettings).Allowed);

        var gmstSettings = new FastTravelSettings(
            new FastTravelSpeed(1f, 100f, 20f),
            new FastTravelLimits(float.PositiveInfinity, null),
            new FastTravelRestrictions(false, false, SurvivalDisablesFastTravel: true, IsSurvival: true));
        var gmstRules = new GmstMapTravelRules(gmstSettings, _ => new FastTravelContext(true, true, true, false, false, true, false, 100));
        Assert.True(gmstRules.CanFastTravel(instituteMarker).Allowed);
        Assert.False(gmstRules.CanFastTravel(sanctuaryMarker).Allowed);

        SurvivalGate.Reset();
        Assert.False(FastTravelEvaluator.Decide(instituteMarker, parityContext, paritySettings).Allowed);
    }

    [Fact]
    public void AmmoStimpakAndRepairKitCarryWeightAreZeroOutsideSurvivalAndFullInSurvival()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Fallout4.esm", "AMMO", "Ammo10mm", "10mm Round").Scalars["AMMO\\Weight"] = "0.025";
        var stimpakRecord = reader.Add("000020:Fallout4.esm", "ALCH", "Stimpak", "Stimpak");
        stimpakRecord.Scalars["ALCH\\Weight"] = "0.1";
        reader.Records["00000020:Fallout4.esm"] = stimpakRecord;
        reader.Add("000021:Fallout4.esm", "ALCH", "RobotRepairKit", "Robot Repair Kit").Scalars["ALCH\\Weight"] = "0.1";
        reader.Add("000022:Fallout4.esm", "ALCH", "PurifiedWater", "Purified Water").Scalars["ALCH\\Weight"] = "0.5";
        reader.Add("000030:Fallout4.esm", "DFOB", "StimpackObject_DO").Scalars["DFOB\\Object"] = "000020:Fallout4.esm";
        reader.Add("000031:Fallout4.esm", "DFOB", "RepairKitObject_DO").Scalars["DFOB\\Object"] = "000021:Fallout4.esm";

        var items = new RecordItems(reader);
        var ammo = items.Find("000010:Fallout4.esm");
        var stimpak = items.Find("000020:Fallout4.esm");
        var paddedStimpak = items.Find("00000020:Fallout4.esm");
        var repairKit = items.Find("000021:Fallout4.esm");
        var water = items.Find("000022:Fallout4.esm");

        Assert.NotNull(ammo);
        Assert.NotNull(stimpak);
        Assert.NotNull(paddedStimpak);
        Assert.NotNull(repairKit);
        Assert.NotNull(water);

        Assert.Equal("00000020:Fallout4.esm", paddedStimpak!.Id);
        Assert.Equal(0, ammo!.CarryWeight);
        Assert.Equal(0, stimpak!.CarryWeight);
        Assert.Equal(0, paddedStimpak.CarryWeight);
        Assert.Equal(0, repairKit!.CarryWeight);
        Assert.Equal(0.5, water!.CarryWeight);

        GameDifficulty.Set("survival");
        Assert.Equal(0.025, ammo.CarryWeight);
        Assert.Equal(0.1, stimpak.CarryWeight);
        Assert.Equal(0.1, paddedStimpak.CarryWeight);
        Assert.Equal(0.1, repairKit.CarryWeight);
        Assert.Equal(0.5, water.CarryWeight);
    }

    [Fact]
    public void CureDiseaseAndScriptEffectsWorkEndToEndInVitalsAndActiveSpells()
    {
        Assert.Equal(MagicEffectKind.CureDisease, MagicEffectArchetypes.KindOfName("CureDisease"));
        Assert.Equal(MagicEffectKind.CureDisease, MagicEffectArchetypes.KindOfName("Cure Disease"));
        Assert.Equal(MagicEffectKind.Script, MagicEffectArchetypes.KindOfName("Script"));
        Assert.Equal(MagicEffectKind.Script, MagicEffectArchetypes.KindOfName("Script Effect"));

        var vitals = new PlayerVitals(100, 100, 50, 50);
        vitals.AddDisease("000500:Fallout4.esm", "000501:Fallout4.esm");
        Assert.True(vitals.HasDisease);
        Assert.Single(vitals.ActiveDiseases);

        var magic = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["000600:Fallout4.esm"] = new(MagicEffectKind.CureDisease, 0, TrackedActorValue.None),
            ["000601:Fallout4.esm"] = new(MagicEffectKind.Script, 0, TrackedActorValue.None),
            ["000602:Fallout4.esm"] = new(MagicEffectKind.Script, VitalsEffects.DetrimentalFlag, TrackedActorValue.None),
        });

        var antibiotics = new[] { new ConsumableEffect("000600:Fallout4.esm", 0, 0) };
        Assert.Empty(VitalsEffects.Unapplied(antibiotics, magic));
        Assert.True(VitalsEffects.Apply(vitals, "Antibiotics", antibiotics, magic));
        Assert.False(vitals.HasDisease);
        Assert.Empty(vitals.ActiveDiseases);

        var timedScript = new[]
        {
            new ConsumableEffect("000601:Fallout4.esm", 0, 0),
            new ConsumableEffect("000602:Fallout4.esm", 1, 10),
        };
        Assert.Empty(VitalsEffects.Unapplied(timedScript, magic));
        Assert.False(VitalsEffects.Apply(vitals, "HC_Hunger", timedScript, magic));
        Assert.DoesNotContain(vitals.ActiveEffects, row => row.Effect == "000602:Fallout4.esm");
        Assert.True(VitalsEffects.Apply(vitals, "HC_Hunger", timedScript, magic, startScript: (effect, _) => effect.Duration > 0));
        Assert.Contains(vitals.ActiveEffects, row => row.Source == "HC_Hunger" && row.Effect == "000602:Fallout4.esm" && row.Hostile);

        vitals.Tick(11);
        Assert.DoesNotContain(vitals.ActiveEffects, row => row.Effect == "000602:Fallout4.esm");

        var reader = new FakeRecordReader();
        reader.Add("000700:Fallout4.esm", "SPEL", "HC_Disease_Infection").Scalars[RecordChemRecords.SpellTypePath] = "7";
        reader.Add("000701:Fallout4.esm", "SPEL", "WellRested").Scalars[RecordChemRecords.SpellTypePath] = "0";
        var active = new ActiveMagicEffects();
        active.Apply("000014:Fallout4.esm", "000700:Fallout4.esm", "000710:Fallout4.esm", "Health", -5, 600);
        active.Apply("000014:Fallout4.esm", "000701:Fallout4.esm", "000711:Fallout4.esm", "XP", 10, 600);

        Assert.Equal(1, ActiveSpellEffects.DispelDiseases(reader, active, "000014:Fallout4.esm"));
        var remaining = Assert.Single(active.Capture());
        Assert.Equal("000701:Fallout4.esm", remaining.Source);
    }

    [Fact]
    public void TrackedEffectsPersistThroughSaveRefreshAndReset()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        vitals.AddDisease("000500:Fallout4.esm", "000501:Fallout4.esm");
        vitals.AddScriptEffect("HC_Hunger", "000602:Fallout4.esm", 1, 300, hostile: true);

        var limbs = new PlayerLimbs();
        var sections = PlayerVitalsSave.Sections(vitals.Capture(), limbs);
        var loaded = PlayerVitalsSave.Read(sections);
        Assert.NotNull(loaded);

        var fresh = new PlayerVitals(100, 100, 50, 50);
        PlayerVitalsSave.Apply(loaded, fresh, new PlayerLimbs());
        Assert.True(fresh.HasDisease);
        var disease = Assert.Single(fresh.ActiveDiseases);
        Assert.True(double.IsPositiveInfinity(disease.RemainingSeconds));
        Assert.Contains(fresh.ActiveEffects, row => row.Source == "HC_Hunger" && row.Effect == "000602:Fallout4.esm" && row.RemainingSeconds == 300 && row.Hostile);

        fresh.Tick(100);
        Assert.True(fresh.Refresh("HC_Hunger", effect => effect == "000602:Fallout4.esm", () =>
        {
            fresh.AddScriptEffect("HC_Hunger", "000602:Fallout4.esm", 1, 300, hostile: true);
            return true;
        }));
        var refreshed = Assert.Single(fresh.ActiveEffects, row => row.Source == "HC_Hunger" && row.Effect == "000602:Fallout4.esm");
        Assert.Equal(300, refreshed.RemainingSeconds);

        Assert.True(fresh.Refresh("HC_Hunger", _ => false, () =>
        {
            fresh.AddScriptEffect("HC_Hunger", "000602:Fallout4.esm", 1, 150, hostile: true);
            return true;
        }));
        Assert.Equal(2, fresh.ActiveEffects.Count(row => row.Effect == "000602:Fallout4.esm"));

        var empty = PlayerVitalsSave.Read(PlayerVitalsSave.Sections(new PlayerVitals(100, 100, 50, 50).Capture(), limbs));
        PlayerVitalsSave.Apply(empty, fresh, new PlayerLimbs());
        Assert.False(fresh.HasDisease);
        Assert.Empty(fresh.ActiveEffects);

        fresh.AddDisease("000500:Fallout4.esm", "000501:Fallout4.esm");
        fresh.AddScriptEffect("HC_Hunger", "000602:Fallout4.esm", 1, 60, hostile: true);
        fresh.ResetToFull();
        Assert.False(fresh.HasDisease);
        Assert.Empty(fresh.ActiveEffects);
    }

    [Fact]
    public void WeaponInventoryHostRefusesInvalidCureDiseaseAndUnstartedScriptEffects()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        vitals.AddDisease("000500:Fallout4.esm", "000501:Fallout4.esm");
        var magic = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["000600:Fallout4.esm"] = new(MagicEffectKind.CureDisease, 0, TrackedActorValue.None),
            ["000601:Fallout4.esm"] = new(MagicEffectKind.CureDisease, VitalsEffects.HostileFlag, TrackedActorValue.None),
            ["000602:Fallout4.esm"] = new(MagicEffectKind.CureDisease, 0, TrackedActorValue.None, Conditions: 1),
            ["000603:Fallout4.esm"] = new(MagicEffectKind.Script, 0, TrackedActorValue.None),
        });

        var cures = 0;
        var items = new PlayerItems();
        var host = new WeaponInventoryHost(new WeaponController(items), items, _ => null, new WeaponHostOptions(Vitals: vitals, Magic: magic)
        {
            CureDiseases = () => { cures++; return true; },
        });

        var invalidCures = new[]
        {
            new ConsumableEffect("000600:Fallout4.esm", 0, 0, Conditional: true),
            new ConsumableEffect("000600:Fallout4.esm", -1, 0),
            new ConsumableEffect("000601:Fallout4.esm", 0, 0),
            new ConsumableEffect("000602:Fallout4.esm", 0, 0, ConditionsMet: false),
        };
        Assert.False(VitalsEffects.CuresDisease(invalidCures, magic));
        Assert.False(host.ApplyEffects("BadCure", invalidCures));
        Assert.Equal(0, cures);
        Assert.True(vitals.HasDisease);

        Assert.False(host.ApplyEffects("ScriptOnly", [new ConsumableEffect("000603:Fallout4.esm", 1, 10)]));
        Assert.NotEmpty(host.Unapplied("ScriptOnly", [new ConsumableEffect("000603:Fallout4.esm", 1, 10)]));

        var validCure = new[] { new ConsumableEffect("000600:Fallout4.esm", 0, 0) };
        Assert.True(VitalsEffects.CuresDisease(validCure, magic));
        Assert.True(host.ApplyEffects("GoodCure", validCure));
        Assert.Equal(1, cures);
        Assert.False(vitals.HasDisease);
    }

    [Fact]
    public void HudEffectIconClassifiesSurvivalNeedsDiseasesAdrenalineAndChems()
    {
        Assert.Contains(HudEffectIcon.Adrenaline, HudEffectIcon.Used);
        Assert.Contains(HudEffectIcon.Sleep, HudEffectIcon.Used);
        Assert.Equal(HudEffectIcon.Disease, HudEffectIcon.Classify(hostile: true, isDiseaseSpell: true));
        Assert.Equal(HudEffectIcon.Disease, HudEffectIcon.Classify(hostile: true, actorValue: "Disease"));
        Assert.Equal(HudEffectIcon.Hunger, HudEffectIcon.Classify(hostile: true, ["HC_HungerEffect"]));
        Assert.Equal(HudEffectIcon.Thirst, HudEffectIcon.Classify(hostile: true, ["HC_ThirstEffect"]));
        Assert.Equal(HudEffectIcon.Sleep, HudEffectIcon.Classify(hostile: true, ["HC_SleepEffect"]));
        Assert.Equal(HudEffectIcon.Sleep, HudEffectIcon.Classify(hostile: true, ["HC_FatigueEffect"]));
        Assert.Equal(HudEffectIcon.Adrenaline, HudEffectIcon.Classify(hostile: false, ["HC_AdrenalineEffect"]));
        Assert.Equal(HudEffectIcon.Chems, HudEffectIcon.Classify(hostile: false, ["JetEffect"]));
    }

    [Fact]
    public void RefreshHandlesDestructiveCureAndExternalScriptOwnership()
    {
        var vitals = new PlayerVitals(100, 50, 50, 50);
        vitals.AddDisease("000500:Fallout4.esm", "000501:Fallout4.esm");
        var magic = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["000600:Fallout4.esm"] = new(MagicEffectKind.CureDisease, 0, TrackedActorValue.None),
            ["000601:Fallout4.esm"] = new(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Health),
            ["000602:Fallout4.esm"] = new(MagicEffectKind.Script, 0, TrackedActorValue.None),
        });

        var items = new PlayerItems();
        var cureAndHeal = new[]
        {
            new ConsumableEffect("000600:Fallout4.esm", 0, 0),
            new ConsumableEffect("000601:Fallout4.esm", 2, 10),
        };
        var host = new WeaponInventoryHost(new WeaponController(items), items, _ => null, new WeaponHostOptions(Vitals: vitals, Magic: magic)
        {
            CureDiseases = () => true,
        });

        Assert.True(host.ApplyEffects("CureAndHeal", cureAndHeal));
        Assert.False(vitals.HasDisease);
        Assert.Contains(vitals.ActiveEffects, row => row.Source == "CureAndHeal" && row.Effect == "000601:Fallout4.esm");

        // External script owner (ActiveMagicEffects + bridge): outer ApplyEffects must not add an unprefixed duplicate row.
        var active = new ActiveMagicEffects();
        var started = 0;
        var scriptHost = new WeaponInventoryHost(new WeaponController(items), items, _ => null, new WeaponHostOptions(Vitals: vitals, Magic: magic)
        {
            StartScript = (source, effect, _) =>
            {
                started++;
                return active.ReplaceEffect("000014:Fallout4.esm", source, effect.EffectId, "", effect.Magnitude, effect.Duration, index: effect.Index, inactive: effect.Inactive);
            },
            TrackScriptInVitals = false,
        });

        var timedScript = new[] { new ConsumableEffect("000602:Fallout4.esm", 1, 300) { Index = 3 } };
        Assert.True(scriptHost.ApplyEffects("HC_Hunger", timedScript));
        Assert.Equal(1, started);
        Assert.DoesNotContain(vitals.ActiveEffects, row => row.Source == "HC_Hunger" && row.Effect == "000602:Fallout4.esm");
        var entry = Assert.Single(active.Capture());
        Assert.Equal(3, entry.Index);
        Assert.False(entry.Inactive);
    }

    [Fact]
    public void ActiveMagicEffectsReplaceEffectReplacesOnlyMatchingEffectAndValidatesFirst()
    {
        var active = new ActiveMagicEffects();
        const string player = "000014:Fallout4.esm";
        Assert.True(active.Apply(player, "SRC", "FX_A", "", 1, 300, index: 2));
        Assert.True(active.Apply(player, "SRC", "FX_B", "", 1, 300, index: 5));
        active.Advance(100);

        Assert.False(active.ReplaceEffect(player, "SRC", "FX_A", "", 1, 0, index: 2));
        Assert.Equal(2, active.Capture().Count);

        Assert.True(active.ReplaceEffect(player, "SRC", "FX_A", "", 2, 300, index: 4, inactive: false));
        var remaining = active.Capture();
        Assert.Equal(2, remaining.Count);
        var a = Assert.Single(remaining, e => e.Effect == "FX_A");
        var b = Assert.Single(remaining, e => e.Effect == "FX_B");
        Assert.Equal(300, a.RemainingSeconds);
        Assert.Equal(2, a.Magnitude);
        Assert.Equal(4, a.Index);
        Assert.Equal(200, b.RemainingSeconds);
        Assert.Equal(5, b.Index);
    }

    [Fact]
    public void VitalsEffectsRoutesFatigueInstantAndTimedIntoPlayerVitalsAndCapsAp()
    {
        try
        {
            Assert.True(FatigueSettings.Load(name => name switch
            {
                FatigueSettings.LethalFatigueSetting => 100f,
                FatigueSettings.ActionPointsCurveSetting => 1f,
                FatigueSettings.ActionPointsMinSetting => 0.1f,
                _ => null,
            }));

            var vitals = new PlayerVitals(100, 100, 100, 100);
            var magic = new StubMagicRecords(new Dictionary<string, MagicEffectInfo>(StringComparer.OrdinalIgnoreCase)
            {
                ["000800:Fallout4.esm"] = new(MagicEffectKind.ValueModifier, VitalsEffects.DetrimentalFlag, TrackedActorValue.Fatigue),
                ["000801:Fallout4.esm"] = new(MagicEffectKind.ValueModifier, 0, TrackedActorValue.Fatigue),
                ["000802:Fallout4.esm"] = new(MagicEffectKind.ValueModifier, VitalsEffects.HostileFlag, TrackedActorValue.Fatigue),
            });

            Assert.True(VitalsEffects.Apply(vitals, "HC_Fatigue", [new ConsumableEffect("000800:Fallout4.esm", 25, 0)], magic));
            Assert.Equal(25, vitals.Fatigue);
            Assert.True(vitals.EffectiveMaxActionPoints < 100);
            Assert.Equal(vitals.EffectiveMaxActionPoints, vitals.ActionPoints);

            Assert.True(VitalsEffects.Apply(vitals, "HC_Rest", [new ConsumableEffect("000801:Fallout4.esm", 10, 0)], magic));
            Assert.Equal(15, vitals.Fatigue);

            Assert.True(VitalsEffects.ApplyHostile(vitals, "HC_Drain", [new ConsumableEffect("000802:Fallout4.esm", 5, 4)], magic));
            vitals.Tick(2);
            Assert.Equal(25, vitals.Fatigue);
            Assert.Contains(vitals.ActiveEffects, row => row.Source == "HC_Drain" && row.ActorValue == "Fatigue" && row.Hostile);
            vitals.Tick(2);
            Assert.Equal(35, vitals.Fatigue);
            Assert.DoesNotContain(vitals.ActiveEffects, row => row.Source == "HC_Drain");
        }
        finally
        {
            FatigueSettings.Reset();
        }
    }

    private sealed class StubMagicRecords(IReadOnlyDictionary<string, MagicEffectInfo> map) : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => map.TryGetValue(effectKey, out var info) ? info : null;
    }
}
