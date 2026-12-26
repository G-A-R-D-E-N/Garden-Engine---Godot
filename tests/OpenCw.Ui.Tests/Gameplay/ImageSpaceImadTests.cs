using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCw.Ui.Tests;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ImageSpaceImadTests
{
    private const string TimedKey = "021001:Fallout4.esm";
    private const string PermanentKey = "021002:Fallout4.esm";
    private const string LowHealthImad = "021010:Fallout4.esm";
    private const string RadsImad = "021011:Fallout4.esm";
    private const string HitImad = "021012:Fallout4.esm";
    private const string ChemImad = "021013:Fallout4.esm";
    private const string ChemEffect = "021020:Fallout4.esm";

    [Fact]
    public void TimedModifierExpiresAtRadicleDurationWhilePermanentStays()
    {
        var blender = new ImageSpaceModifierBlender();
        blender.RegisterProfile(TimedKey, new ImageSpaceModifierProfile(ExposureDelta: 1.0, Duration: 2.0));
        blender.RegisterProfile(PermanentKey, new ImageSpaceModifierProfile(ExposureDelta: 0.5));
        blender.Apply(TimedKey, 1.0);
        blender.Apply(PermanentKey, 1.0);
        blender.Tick(1.0);
        Assert.Equal(1.5, blender.Evaluate().ExposureDelta, 4);
        blender.Tick(1.0);
        Assert.Equal(0.5, blender.Evaluate().ExposureDelta, 4);
        Assert.False(blender.IsActive(TimedKey));
        Assert.True(blender.IsActive(PermanentKey));
    }

    [Fact]
    public void CrossFadeModifierExpiresAtRadicleDuration()
    {
        var blender = new ImageSpaceModifierBlender();
        blender.RegisterProfile(TimedKey, new ImageSpaceModifierProfile(ExposureDelta: 1.0, Duration: 1.0));
        blender.ApplyCrossFade(TimedKey, 0.0);
        Assert.Equal(1.0, blender.Evaluate().ExposureDelta, 4);
        blender.Tick(1.0);
        Assert.False(blender.Evaluate().HasActiveModifiers);
    }

    [Fact]
    public void RadialBlurCenterBlendsByStrength()
    {
        var blender = new ImageSpaceModifierBlender();
        blender.RegisterProfile(TimedKey, new ImageSpaceModifierProfile(RadialBlurStrength: 1.0, RadialBlurCenterX: 0.0, RadialBlurCenterY: 1.0));
        blender.RegisterProfile(PermanentKey, new ImageSpaceModifierProfile(RadialBlurStrength: 1.0, RadialBlurCenterX: 1.0, RadialBlurCenterY: 0.0));
        blender.Apply(TimedKey, 1.0);
        blender.Apply(PermanentKey, 1.0);
        var state = blender.Evaluate();
        Assert.Equal(1.0, state.RadialBlurStrength, 4);
        Assert.Equal(0.5, state.RadialBlurCenterX, 4);
        Assert.Equal(0.5, state.RadialBlurCenterY, 4);
    }

    [Fact]
    public void ProfileFromRadicleCarriesDurationAndCenter()
    {
        var modifier = new Radicle.Interop.ImageSpaceModifier(
            HasData: true, AnimatableFlags: 1u, Animatable: true, Duration: 3f,
            RadialBlurUseTarget: false, RadialBlurCenter: (0.25f, 0.75f),
            DofUseTarget: false, DofFlags: 0,
            TintKeys: [], FadeKeys: [],
            ScalarCurves: new Dictionary<Radicle.Interop.Native.ImadScalarCurve, IReadOnlyList<Radicle.Interop.ImadScalarKey>>());
        ImageSpaceModifierProfile profile;
        try
        {
            profile = ImageSpaceModifierProfile.FromRadicle(modifier, 0f);
        }
        catch (DllNotFoundException)
        {
            return;
        }
        Assert.Equal(3.0, profile.Duration, 4);
        Assert.Equal(0.25, profile.RadialBlurCenterX, 4);
        Assert.Equal(0.75, profile.RadialBlurCenterY, 4);
    }

    [Fact]
    public void RecordTriggersResolveGmstsAndThresholdsWithoutHardcodedKeys()
    {
        var reader = TriggerReader();
        var triggers = new RecordImageSpaceTriggers(reader);
        Assert.Equal(LowHealthImad, triggers.LowHealthRule?.ModifierKey);
        Assert.Equal(RadsImad, triggers.HighRadsRule?.ModifierKey);
        Assert.Equal(HitImad, triggers.HitRule?.ModifierKey);
        Assert.Equal(ChemImad, triggers.ChemRule?.ModifierKey);
        Assert.Equal(0.3, triggers.Settings.LowHealthFraction, 4);
        Assert.Equal(500.0, triggers.Settings.HighRads, 4);
        Assert.Equal(ChemImad, triggers.ImadOfMagicEffect(ChemEffect));
    }

    [Fact]
    public void TriggerSyncAppliesAndRemovesByRecordLinkedRules()
    {
        var blender = new ImageSpaceModifierBlender();
        var triggers = new RecordImageSpaceTriggers(TriggerReader());
        var sync = new ImageSpaceTriggerSync(blender, triggers);
        blender.RegisterProfile(LowHealthImad, new ImageSpaceModifierProfile(SaturationDelta: -0.5));
        blender.RegisterProfile(RadsImad, new ImageSpaceModifierProfile(TintR: 0.2, TintG: 1.0, TintB: 0.2, TintStrength: 0.8));
        blender.RegisterProfile(HitImad, new ImageSpaceModifierProfile(RadialBlurStrength: 0.9, RadialBlurCenterX: 0.5, RadialBlurCenterY: 0.5));

        var vitals = new PlayerVitals(100, 100, 100, 100);
        sync.SyncVitals(vitals);
        Assert.False(blender.IsActive(LowHealthImad));

        vitals.AddHealth(-80);
        sync.SyncVitals(vitals);
        Assert.True(blender.IsActive(LowHealthImad));
        Assert.Equal(-0.5, blender.Evaluate().SaturationDelta, 4);

        vitals.AddRads(600);
        sync.SyncVitals(vitals);
        Assert.True(blender.IsActive(RadsImad));

        sync.OnPlayerHit(0.2);
        Assert.True(blender.IsActive(HitImad));
        Assert.Equal(0.9, blender.Evaluate().RadialBlurStrength, 4);

        vitals.AddHealth(80);
        vitals.AddRads(-600);
        sync.SyncVitals(vitals);
        Assert.False(blender.IsActive(LowHealthImad));
        Assert.False(blender.IsActive(RadsImad));
    }

    [Fact]
    public void TriggerSyncChemEffectsFollowActiveMagicLinks()
    {
        var blender = new ImageSpaceModifierBlender();
        var triggers = new RecordImageSpaceTriggers(TriggerReader());
        var sync = new ImageSpaceTriggerSync(blender, triggers);
        blender.RegisterProfile(ChemImad, new ImageSpaceModifierProfile(VignetteStrength: 0.7));
        sync.SyncActiveEffects("player", [ChemEffect], triggers.ImadOfMagicEffect);
        Assert.True(blender.IsActive(ChemImad));
        Assert.Equal(0.7, blender.Evaluate().VignetteStrength, 4);
        sync.SyncActiveEffects("player", [], triggers.ImadOfMagicEffect);
        Assert.False(blender.IsActive(ChemImad));
    }

    [Fact]
    public void HitModifierReappliesAfterRadicleDurationExpiry()
    {
        var blender = new ImageSpaceModifierBlender();
        var triggers = new RecordImageSpaceTriggers(TriggerReader());
        var sync = new ImageSpaceTriggerSync(blender, triggers);
        blender.RegisterProfile(HitImad, new ImageSpaceModifierProfile(RadialBlurStrength: 0.9, Duration: 1.0));
        var vitals = new PlayerVitals(100, 100, 100, 100);
        sync.OnPlayerHit(0.2);
        Assert.Equal(0.9, blender.Evaluate().RadialBlurStrength, 4);
        blender.Tick(1.0);
        Assert.False(blender.IsActive(HitImad));
        sync.SyncVitals(vitals);
        sync.OnPlayerHit(0.2);
        Assert.True(blender.IsActive(HitImad));
        Assert.Equal(0.9, blender.Evaluate().RadialBlurStrength, 4);
    }

    [Fact]
    public void IdleTickAndTriggerSyncAllocateZeroBytes()
    {
        var blender = new ImageSpaceModifierBlender();
        var triggers = new RecordImageSpaceTriggers(TriggerReader());
        var sync = new ImageSpaceTriggerSync(blender, triggers);
        var vitals = new PlayerVitals(100, 100, 100, 100);
        IReadOnlyList<string> empty = Array.Empty<string>();
        Func<string, string?> lookup = triggers.ImadOfMagicEffect;

        // Warm JIT
        blender.Tick(0.016);
        sync.SyncVitals(vitals);
        sync.SyncActiveEffects("player", empty, lookup);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++)
        {
            blender.Tick(0.016);
            sync.SyncVitals(vitals);
            sync.SyncActiveEffects("player", empty, lookup);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    private static FakeRecordReader TriggerReader()
    {
        var reader = new FakeRecordReader();
        reader.Add(LowHealthImad, "IMAD", "imad_low_health");
        reader.Add(RadsImad, "IMAD", "imad_high_rads");
        reader.Add(HitImad, "IMAD", "imad_hit");
        reader.Add(ChemImad, "IMAD", "imad_chem");
        reader.Add(ChemEffect, "MGEF", "chem_effect");
        reader.Records[ChemEffect].Scalars[RecordImageSpaceTriggers.MagicEffectImageSpaceModifierPath] = ChemImad;
        Gmst(reader, RecordImageSpaceTriggers.LowHealthModifierGmst, LowHealthImad);
        Gmst(reader, RecordImageSpaceTriggers.HighRadsModifierGmst, RadsImad);
        Gmst(reader, RecordImageSpaceTriggers.HitModifierGmst, HitImad);
        Gmst(reader, RecordImageSpaceTriggers.ChemConditionGmst, ChemEffect);
        Gmst(reader, RecordImageSpaceTriggers.LowHealthThresholdGmst, "0.3");
        Gmst(reader, RecordImageSpaceTriggers.RadsThresholdGmst, "500");
        return reader;
    }

    private static int _gmstSeq;

    private static void Gmst(FakeRecordReader reader, string editorId, string value)
    {
        var key = $"00022{_gmstSeq++:X3}:Fallout4.esm";
        var record = reader.Add(key, "GMST", editorId);
        record.Scalars[GmstSettings.StringPath] = value;
        record.Scalars[GmstSettings.FloatPath] = value;
    }
}
