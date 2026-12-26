using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class Wave7EnvAudioTests
{
    [Fact]
    public void ImadTriggersResolveFallbackEditorIdsWhenGmstsAbsent()
    {
        var reader = new FakeRecordReader();
        reader.Add("030001:Fallout4.esm", "IMAD", "GetHitImod");
        reader.Add("030002:Fallout4.esm", "IMAD", "LowHealthImod");
        reader.Add("030003:Fallout4.esm", "IMAD", "RadDamageImod");
        reader.Add("030004:Fallout4.esm", "IMAD", "ImageSpaceConcussion");
        reader.Add("030005:Fallout4.esm", "IMAD", "VatsImod");
        reader.Add("030006:Fallout4.esm", "IMAD", "IMod_PowerArmorHud_DO");

        var triggers = new RecordImageSpaceTriggers(reader);

        Assert.Equal("030001:Fallout4.esm", triggers.HitRule?.ModifierKey);
        Assert.Equal("030002:Fallout4.esm", triggers.LowHealthRule?.ModifierKey);
        Assert.Equal("030003:Fallout4.esm", triggers.RadHitRule?.ModifierKey);
        Assert.Equal("030004:Fallout4.esm", triggers.ConcussionRule?.ModifierKey);
        Assert.Equal("030005:Fallout4.esm", triggers.VatsTargetingRule?.ModifierKey);
        Assert.Equal("030006:Fallout4.esm", triggers.PowerArmorVisorRule?.ModifierKey);
    }

    [Fact]
    public void ImadTriggerSyncHandlesConcussionRadGainAndVatsCrossFade()
    {
        var reader = new FakeRecordReader();
        reader.Add("030003:Fallout4.esm", "IMAD", "RadDamageImod");
        reader.Add("030004:Fallout4.esm", "IMAD", "ImageSpaceConcussion");
        reader.Add("030005:Fallout4.esm", "IMAD", "VatsImod");

        var blender = new ImageSpaceModifierBlender();
        blender.RegisterProfile("030003:Fallout4.esm", new ImageSpaceModifierProfile(TintG: 1.0, TintStrength: 0.6, Duration: 1.0));
        blender.RegisterProfile("030004:Fallout4.esm", new ImageSpaceModifierProfile(RadialBlurStrength: 0.5));
        blender.RegisterProfile("030005:Fallout4.esm", new ImageSpaceModifierProfile(SaturationMult: 0.3));
        var sync = new ImageSpaceTriggerSync(blender, new RecordImageSpaceTriggers(reader));

        sync.OnRadiationGain(25.0);
        Assert.True(blender.IsActive("030003:Fallout4.esm"));
        Assert.Equal(0.5, blender.WeightOf("030003:Fallout4.esm"), 4);

        reader.Add("030001:Fallout4.esm", "IMAD", "GetHitImod");
        blender.RegisterProfile("030001:Fallout4.esm", new ImageSpaceModifierProfile(RadialBlurStrength: 0.8, Duration: 1.0));
        sync.OnPlayerHit(0.2, hitDirectionX: 1.0, hitDirectionY: -0.5);
        Assert.True(blender.IsActive("030001:Fallout4.esm"));
        Assert.Equal(0.85, blender.Evaluate().RadialBlurCenterX, 3);
        Assert.Equal(0.325, blender.Evaluate().RadialBlurCenterY, 3);

        sync.SyncConcussion(true);
        Assert.True(blender.IsActive("030004:Fallout4.esm"));
        sync.SyncConcussion(false);
        Assert.False(blender.IsActive("030004:Fallout4.esm"));

        sync.SyncVatsTargeting(true, 0.25);
        Assert.Equal("030005:Fallout4.esm", blender.CurrentCrossFade);
        sync.SyncVatsTargeting(false, 0.25);
        Assert.True(blender.IsCrossFadeRemoving);
    }

    [Fact]
    public void ImadMultiplicativeDofAndRadialRampBlendCorrectly()
    {
        var blender = new ImageSpaceModifierBlender();
        const string key = "040001:Fallout4.esm";
        blender.RegisterProfile(key, new ImageSpaceModifierProfile(
            SaturationMult: 0.5,
            ContrastMult: 1.4,
            BrightnessMult: 0.8,
            BloomScaleMult: 2.0,
            BloomThresholdMult: 0.5,
            BloomThresholdAdd: 0.25,
            DofStrength: 0.75,
            DofDistance: 500.0,
            DofRange: 1200.0,
            DofVignetteRadius: 0.6,
            DofFlags: 3,
            RadialBlurStrength: 0.9,
            RadialBlurStart: 0.1,
            RadialBlurRampUp: 0.2,
            RadialBlurDownStart: 0.6,
            RadialBlurRampDown: 0.3));
        blender.Apply(key, 1.0);
        var state = blender.Evaluate();

        Assert.Equal(0.5, state.SaturationMult, 3);
        Assert.Equal(1.4, state.ContrastMult, 3);
        Assert.Equal(0.8, state.BrightnessMult, 3);
        Assert.Equal(2.0, state.BloomScaleMult, 3);
        Assert.Equal(0.5, state.BloomThresholdMult, 3);
        Assert.Equal(0.25, state.BloomThresholdAdd, 3);
        Assert.Equal(0.75, state.DofStrength, 3);
        Assert.Equal(500.0, state.DofDistance, 3);
        Assert.Equal(1200.0, state.DofRange, 3);
        Assert.Equal(0.6, state.DofVignetteRadius, 3);
        Assert.Equal((byte)3, state.DofFlags);
        Assert.Equal(0.1, state.RadialBlurStart, 3);
        Assert.Equal(0.2, state.RadialBlurRampUp, 3);
        Assert.Equal(0.6, state.RadialBlurDownStart, 3);
        Assert.Equal(0.3, state.RadialBlurRampDown, 3);
    }

    [Fact]
    public void NonAnimatableModifierDoesNotAutoExpire()
    {
        var blender = new ImageSpaceModifierBlender();
        const string key = "040002:Fallout4.esm";
        blender.RegisterProfile(key, new ImageSpaceModifierProfile(ExposureDelta: 0.5, Duration: 1.0, Animatable: false));
        blender.Apply(key, 1.0);
        blender.Tick(5.0);

        Assert.True(blender.IsActive(key));
        blender.Remove(key);
        Assert.False(blender.IsActive(key));
    }

    [Fact]
    public void TimedModifierStacksMultipleConcurrentInstancesAndPersists()
    {
        var blender = new ImageSpaceModifierBlender();
        const string key = "040003:Fallout4.esm";
        blender.RegisterProfile(key, new ImageSpaceModifierProfile(ExposureDelta: 0.25, Duration: 2.0));
        blender.Apply(key, 1.0, stack: true);
        blender.Tick(1.0);
        blender.Apply(key, 1.0, stack: true);

        Assert.Equal(2, blender.ActiveInstanceCount(key));
        Assert.Equal(0.5, blender.Evaluate().ExposureDelta, 4);

        var saved = blender.Sections();
        var restored = new ImageSpaceModifierBlender();
        restored.RegisterProfile(key, new ImageSpaceModifierProfile(ExposureDelta: 0.25, Duration: 2.0));
        restored.Apply(saved);
        Assert.Equal(2, restored.ActiveInstanceCount(key));

        blender.Tick(1.0);
        Assert.Equal(1, blender.ActiveInstanceCount(key));
        Assert.Equal(0.25, blender.Evaluate().ExposureDelta, 4);
    }

    [Fact]
    public void PopToPreservesCrossFadeTrackOwnershipAtomically()
    {
        var blender = new ImageSpaceModifierBlender();
        const string from = "040010:Fallout4.esm";
        const string to = "040011:Fallout4.esm";
        blender.ApplyCrossFade(from, 0.0);
        Assert.Equal(from, blender.CurrentCrossFade);
        Assert.Equal(1.0, blender.CrossFadeWeight, 4);

        blender.PopTo(from, to, 1.0);
        Assert.Equal(to, blender.CurrentCrossFade);
        Assert.Equal(1.0, blender.CrossFadeWeight, 4);
        Assert.False(blender.IsActive(from));
        Assert.True(blender.IsActive(to));
    }

    [Fact]
    public void WorldspaceBorderGuardClampsBoundsAndPolygonsWithMessageCooldown()
    {
        var guard = new WorldspaceBorderGuard();
        Assert.False(WorldspaceBorderGuard.ReadEnabledFromIni(_ => "0"));
        Assert.True(WorldspaceBorderGuard.ReadEnabledFromIni(_ => "1"));
        Assert.True(WorldspaceBorderGuard.ReadEnabledFromIni(_ => null));

        guard.SetBounds(-1000, -1000, 1000, 1000);
        Assert.False(guard.CheckAndClamp(0, 0, 1.0, out _, out _, out var msg0));
        Assert.False(msg0);

        Assert.True(guard.CheckAndClamp(1500, 200, 2.0, out var cx, out var cy, out var msg1));
        Assert.Equal(1000, cx);
        Assert.Equal(200, cy);
        Assert.True(msg1);

        Assert.True(guard.CheckAndClamp(1600, 200, 3.0, out _, out _, out var msg2));
        Assert.False(msg2);

        guard.SetBorderPolygons([[new BorderPoint(0, 0), new BorderPoint(100, 0), new BorderPoint(100, 100), new BorderPoint(0, 100)]]);
        Assert.False(guard.CheckAndClamp(50, 50, 10.0, out _, out _, out _));
        Assert.True(guard.CheckAndClamp(150, 50, 10.0, out var px, out var py, out var msg3));
        Assert.Equal(100, px, 3);
        Assert.Equal(50, py, 3);
        Assert.True(msg3);
    }

    [Fact]
    public void MapMarkerSupportsClearedStateAndDiscoverySkipsDisabledAndUsesGmstFallback()
    {
        var cleared = new MapMarker("M1", "Corvega", "location", 0, 0, Discovered: true, Cleared: true);
        Assert.True(cleared.Cleared);

        var reader = new FakeRecordReader();
        reader.Add("G1", "GMST", LocationDiscoveryRadii.RevealDistanceGmstId).Scalars["GMST\\FloatValue"] = "2048";
        var loc = reader.Add("L1", "LCTN");
        loc.Links[LocationDiscoveryRadii.MarkerSubrecord] = ["M1"];
        var radii = LocationDiscoveryRadii.Read(reader);

        Assert.Equal(2048, radii.FallbackRadius);
        Assert.Equal(2048, radii.Of("M1"));
        Assert.Equal("L1", radii.LocationOf("M1"));

        var markers = new[]
        {
            new MapMarker("M1", "Enabled", "location", 500, 0, Discovered: false),
            new MapMarker("M2", "Disabled", "location", 100, 0, Discovered: false),
        };
        var found = LocationDiscovery.Nearby(markers, 0, 0, radii.Of, _ => false, id => id != "M2");
        var only = Assert.Single(found);
        Assert.Equal("M1", only.Id);
    }

    [Fact]
    public void WaterDrinkRulesAndOpenSoundImageSpaceReadCleanly()
    {
        Assert.True(WaterDrinkRules.CanDrinkFromWater(surfaceInReach: true, wadingInWater: false, lookingDown: false));
        Assert.True(WaterDrinkRules.CanDrinkFromWater(surfaceInReach: false, wadingInWater: true, lookingDown: true));
        Assert.False(WaterDrinkRules.CanDrinkFromWater(surfaceInReach: false, wadingInWater: true, lookingDown: false));
        Assert.Equal("Fill", WaterDrinkRules.PromptLabel(hasEmptyBottleInSurvival: true));
        Assert.Equal("Drink", WaterDrinkRules.PromptLabel(hasEmptyBottleInSurvival: false));

        var reader = new FakeRecordReader();
        var water = reader.Add("W1", "WATR");
        water.Links[WaterContactSpell.ImageSpacePath] = ["IMGS1"];
        water.Links[WaterContactSpell.OpenSoundPath] = ["SNDR1"];
        Assert.Equal("IMGS1", WaterContactSpell.ReadImageSpace(reader, "W1"));
        Assert.Equal("SNDR1", WaterContactSpell.ReadOpenSound(reader, "W1"));
    }

    [Fact]
    public void SoundKeywordMapperPrefersDirectOverrideThenMostSpecificKssm()
    {
        var rules = new[]
        {
            new SoundKeywordMappingRule("K1", ["WeaponTypePistol"], "SNDR_Base"),
            new SoundKeywordMappingRule("K2", ["WeaponTypePistol", "s_40_Silenced"], "SNDR_Silenced"),
        };

        Assert.Equal("SNDR_Direct", CombatSoundRules.ResolveSoundOverride(["WeaponTypePistol"], rules, "SNDR_Fallback", "SNDR_Direct"));
        Assert.Equal("SNDR_Silenced", CombatSoundRules.ResolveSoundOverride(["WeaponTypePistol", "s_40_Silenced"], rules, "SNDR_Fallback"));
        Assert.Equal("SNDR_Base", CombatSoundRules.ResolveSoundOverride(["WeaponTypePistol"], rules, "SNDR_Fallback"));
        Assert.Equal("SNDR_Fallback", CombatSoundRules.ResolveSoundOverride(["WeaponTypeMelee"], rules, "SNDR_Fallback"));
    }

    [Fact]
    public void MusicCuePlannerAndReverbFilterFieldsWork()
    {
        Assert.Equal(2.5f, MusicCuePlanner.NextCueDelay([1f, 5f, 10f], 2.5f), 3);
        Assert.Equal(0f, MusicCuePlanner.NextCueDelay([1f, 5f], 12f), 3);

        var tracks = new[]
        {
            new MusicTrackFacts("T1", "a.xwm", 0, 0f, 0f, [], "PAL1", ""),
            new MusicTrackFacts("T2", "b.xwm", 0, 0f, 0f, [], "PAL1", ""),
            new MusicTrackFacts("T3", "c.xwm", 0, 0f, 0f, [], "PAL2", ""),
        };
        var groups = MusicCuePlanner.GroupPaletteStems(tracks);
        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Count);
        Assert.Single(groups[1]);

        var mix = ReverbMix.From(new ReverbFacts(1500, 3000, -400, -800, 0, -200, 80, 10, 20, 90, 80));
        Assert.Equal(-400f, mix.RoomFilter, 1);
        Assert.Equal(-800f, mix.RoomHfFilter, 1);
        Assert.Equal(3000f, mix.HfReferenceHz, 1);
    }
}
