using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class UpperBodyLayerTests
{
    [Fact]
    public void ProfileReadsRadicleWeapTimingAndEquipLink()
    {
        var reader = new FakeRecordReader();
        var rec = reader.Add("000800:Fallout4.esm", "WEAP", "WpnRifle");
        rec.Scalars["WEAP\\AnimationType"] = "8";
        rec.Scalars["WEAP\\AnimationFireSeconds"] = "0.25";
        rec.Scalars["WEAP\\AnimationReloadSeconds"] = "1.8";
        rec.Scalars["WEAP\\AnimationAttackSeconds"] = "0.9";
        rec.Scalars["WEAP\\Speed"] = "1.25";
        rec.Links["ETYP"] = ["000801:Fallout4.esm"];
        var profile = UpperBodyLayerProfile.Read(reader, "000800:Fallout4.esm");
        Assert.True(profile.Readable);
        Assert.Equal(8, profile.AnimationType);
        Assert.Equal("000801:Fallout4.esm", profile.EquipTypeKey);
        Assert.Equal(0.25, profile.FireSeconds, precision: 5);
        Assert.Equal(1.8, profile.ReloadSeconds, precision: 5);
        Assert.Equal(0.2, profile.DurationFor("fire", 999), precision: 5);
        Assert.Equal(1.44, profile.DurationFor("reload", 999), precision: 5);
        Assert.Equal(999, profile.DurationFor("draw", 999), precision: 5);
    }

    [Fact]
    public void ProfileRejectsNonWeaponAndFallsBackToClipSeconds()
    {
        var reader = new FakeRecordReader();
        reader.Add("000900:Fallout4.esm", "ARMO");
        var profile = UpperBodyLayerProfile.Read(reader, "000900:Fallout4.esm");
        Assert.Equal(UpperBodyLayerProfile.Unread, profile);
        Assert.Equal(0.5, profile.DurationFor("fire", 0.5), precision: 5);
        Assert.Equal(0, profile.DurationFor("fire", 0), precision: 5);
    }

    [Fact]
    public void ProfileFromWeaponInfoKeepsTimedDurations()
    {
        var info = new WeaponInfo(new WeaponCore(8, null, 10, 5, 1, 100, 1), new WeaponTiming(new WeaponAnimationTiming(0.3, 2.0, 1.0), new WeaponPerformance(0, 2.0, 0), WeaponTimingFlags.None), new WeaponLinks(null, null, null));
        var profile = UpperBodyLayerProfile.From(info);
        Assert.Equal(8, profile.AnimationType);
        Assert.Equal(0.15, profile.DurationFor("fire", 9), precision: 9);
        Assert.Equal(1.0, profile.DurationFor("reload", 9), precision: 9);
        Assert.Equal(0.5, profile.DurationFor("attack", 9), precision: 9);
    }

    [Fact]
    public void StructuralMaskSelectsTorsoArmsAndHeadSubtrees()
    {
        string[] bones = ["Root", "Pelvis", "LLeg_Thigh", "RLeg_Thigh", "Spine1", "Chest", "Neck", "Head", "LArm_Collarbone", "LArm_UpperArm", "LArm_Hand", "RArm_Collarbone", "RArm_UpperArm", "RArm_Hand", "Weapon"];
        int[] parents = [-1, 0, 1, 1, 1, 4, 5, 6, 5, 8, 9, 5, 11, 12, 13];
        var upper = UpperBodyBoneMaskRules.ResolveUpperBodyBones(bones, parents);
        Assert.Contains("Spine1", upper);
        Assert.Contains("Chest", upper);
        Assert.Contains("Head", upper);
        Assert.Contains("LArm_Hand", upper);
        Assert.Contains("RArm_Hand", upper);
        Assert.Contains("Weapon", upper);
        Assert.DoesNotContain("Pelvis", upper);
        Assert.DoesNotContain("LLeg_Thigh", upper);
        Assert.DoesNotContain("Root", upper);
        Assert.True(UpperBodyBoneMaskRules.IsUpperBodyBone(bones, parents, Array.IndexOf(bones, "Chest")));
        Assert.False(UpperBodyBoneMaskRules.IsUpperBodyBone(bones, parents, Array.IndexOf(bones, "RLeg_Thigh")));
        Assert.False(UpperBodyBoneMaskRules.IsUpperBodyBone(bones, parents, -1));
    }

    [Fact]
    public void StructuralMaskIgnoresPipeStyleNamesWithoutHierarchy()
    {
        string[] bones = ["SkinnedMesh|Spine1", "SkinnedMesh|Chest"];
        int[] parents = [-1, 0];
        var upper = UpperBodyBoneMaskRules.ResolveUpperBodyBones(bones, parents);
        Assert.Empty(upper);
    }

    [Fact]
    public void NpcUpperBodyDurationUsesProfileOverClip()
    {
        var profile = new UpperBodyLayerProfile(
            new WeaponAnimIdentity(8, null),
            new OpenCommonwealth.Services.Ui.Records.WeaponAnimTimings(0.4, 2.0, 0.8, 2.0),
            new WeaponAnimPresence(true, true, true));
        Assert.Equal(0.2, profile.DurationFor("fire", 9), precision: 5);
        var blend = new NpcUpperBodyBlendState();
        float duration = (float)profile.DurationFor("fire", 9);
        blend.Trigger("WpnFireSingleReady", duration);
        Assert.True(blend.Active);
        Assert.Equal(1f, blend.Step(duration * 0.5f));
        Assert.True(blend.Active);
        Assert.Equal(0f, blend.Step(duration * 0.5f + 0.01f));
        Assert.False(blend.Active);
    }

    [Fact]
    public void EmptyUpperBodyMaskSkipsWeaponLayers()
    {
        string[] unknown = ["SkinnedMesh|Spine1", "SkinnedMesh|Chest"];
        int[] parents = [-1, 0];
        var emptyMask = UpperBodyBoneMaskRules.ResolveUpperBodyBones(unknown, parents);
        Assert.Empty(emptyMask);
        Assert.False(PlayerUpperBodyState.ShouldApplyWeaponLayers(emptyMask.Count));
        Assert.True(PlayerUpperBodyState.ShouldApplyWeaponLayers(3));
    }

    [Fact]
    public void AHeldPoseStaysUpBetweenOneShots()
    {
        var blend = new NpcUpperBodyBlendState();
        blend.Hold("WpnIdleReady");
        Assert.Equal(1f, blend.Step(0.1f));
        blend.Trigger("WpnFireSingleReady", 0.5f);
        Assert.Equal(1f, blend.Step(0.01f));
        Assert.Equal(1f, blend.Step(1f));
        Assert.False(blend.Active);
        blend.Hold(null);
        Assert.Equal(0f, blend.Step(0.1f));
    }

    [Fact]
    public void AHoldThatArrivesMidOneShotDropsTheFadesOut()
    {
        var blend = new NpcUpperBodyBlendState();
        blend.Trigger("attack", 1f);
        blend.Step(0.5f);
        blend.Hold("WpnIdleReady");
        Assert.Equal(1f, blend.Step(0.41f));
    }
}
