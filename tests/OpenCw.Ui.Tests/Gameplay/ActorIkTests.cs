using System;
using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public class ActorIkSettingsTests
{
    [Fact]
    public void Defaults_clamp_to_finite_ranges()
    {
        var s = IkSettings.Default;
        Assert.True(s.MaxYawRad > 0f && s.MaxYawRad <= MathF.PI);
        Assert.True(s.MaxPitchRad > 0f);
        Assert.True(s.MinPitchRad < 0f);
        Assert.InRange(s.SpineShare, 0f, 0.9f);
        Assert.InRange(s.FootBlend, 0f, 1f);
    }

    [Fact]
    public void Non_finite_inputs_fall_back_without_throwing()
    {
        var s = new IkSettings
        {
            MaxYawRad = float.NaN,
            MaxPitchRad = float.PositiveInfinity,
            MinPitchRad = float.NaN,
            SpineShare = float.NaN,
            MaxFootCorrection = float.NaN,
            MaxSlopeRad = float.NaN,
            MaxPelvisDrop = float.NaN,
            MaxPelvisRise = float.NaN,
            FootBlend = float.NaN,
        };
        Assert.Equal(0f, s.MaxYawRad);
        Assert.Equal(0f, s.MaxPitchRad);
        Assert.Equal(0f, s.SpineShare);
        Assert.Equal(0f, s.MinPitchRad);
    }

    [Fact]
    public void With_helpers_preserve_other_fields()
    {
        var s = IkSettings.Default.WithFootBlend(0.25f);
        Assert.Equal(0.25f, s.FootBlend, 6);
        Assert.Equal(IkSettings.Default.MaxYawRad, s.MaxYawRad, 6);
        Assert.Equal(IkSettings.Default.MinPitchRad, s.MinPitchRad, 6);
    }
}

public class ActorIkGmstsTests
{
    private sealed class StubReader : IRecordReader
    {
        private readonly Dictionary<string, string> _gmsts;
        public StubReader(Dictionary<string, string> gmsts) => _gmsts = gmsts;
        public long FailureCount => 0;
        public string? Signature(string id) => "GMST";
        public string? EditorId(string id) => id;
        public string? Name(string id) => null;
        public string? Scalar(string id, string path) => _gmsts.TryGetValue(id, out var v) ? v : null;
        public string? Text(string id, string path) => Scalar(id, path);
        public string? Description(string id) => null;
        public IReadOnlyList<string>? List(string id, string path) => null;
        public string? ResolveFormId(string id, uint rawFormId) => null;
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => Array.Empty<string>();
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => null;
        public IReadOnlyList<RecordCondition>? Conditions(string id) => null;
        public int? ConditionCount(string id) => null;
        public LockData? Lock(string id) => null;
        public IReadOnlyList<string> Winners(string signature) => Array.Empty<string>();
        public string? FindEditorId(string editorId, string? signature = null) => _gmsts.ContainsKey(editorId) ? editorId : null;
        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => Array.Empty<AliasDisplay>();
        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => Array.Empty<string>();
        public int? BenchTypeOf(string id) => null;
        public bool IsPowerArmorFrame(string id) => false;
        public IReadOnlyList<string> KeywordsOf(string id) => Array.Empty<string>();
        public RadioReceiverFacts? RadioReceiver(string transmitterId) => null;
        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => null;
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => null;
    }

    [Fact]
    public void Missing_gmsts_keep_defaults()
    {
        var s = IkGmsts.Read(new StubReader(new Dictionary<string, string>()));
        Assert.Equal(IkSettings.Default.MaxYawRad, s.MaxYawRad, 6);
        Assert.Equal(IkSettings.Default.MaxFootCorrection, s.MaxFootCorrection, 6);
    }

    [Fact]
    public void Present_gmsts_override_defaults()
    {
        var s = IkGmsts.Read(new StubReader(new Dictionary<string, string> { [IkGmsts.HeadYawSetting] = "0.5", [IkGmsts.FootBlendSetting] = "0.75" }));
        Assert.Equal(0.5f, s.MaxYawRad, 6);
        Assert.Equal(0.75f, s.FootBlend, 6);
    }
}

public class ActorIkHeadTurnTests
{
    private static readonly IkHeadTurn Turn = new(10f, 30f, 20f, 40f);

    [Fact]
    public void Turn_speed_grows_with_the_angle_still_to_travel()
    {
        Assert.Equal(10f, Turn.DegreesPerSecond(5f), 4);
        Assert.Equal(20f, Turn.DegreesPerSecond(30f), 4);
        Assert.Equal(30f, Turn.DegreesPerSecond(90f), 4);
    }

    [Fact]
    public void Step_moves_at_the_turn_speed_and_stops_on_the_goal()
    {
        var (yaw, pitch) = Turn.Step(0f, 0f, float.DegreesToRadians(90f), 0f, 0.5f);
        Assert.Equal(15f, float.RadiansToDegrees(yaw), 3);
        Assert.Equal(0f, pitch, 6);
        var (nearYaw, _) = Turn.Step(0f, 0f, float.DegreesToRadians(2f), 0f, 1f);
        Assert.Equal(2f, float.RadiansToDegrees(nearYaw), 3);
    }
}

public class ActorIkBoneResolverTests
{
    [Fact]
    public void Humanoid_chain_resolves_from_rig_names()
    {
        var names = new List<string> { "COM", "LLeg_Thigh", "LLeg_Calf", "LLeg_Foot", "RLeg_Thigh", "RLeg_Calf", "RLeg_Foot", "Neck", "Head" };
        var parents = new List<int> { -1, 0, 1, 2, 0, 4, 5, 0, 7 };
        var rest = new List<IkVec3>
        {
            new(0f, 1f, 0f), new(-0.1f, 0.95f, 0f), new(-0.1f, 0.5f, 0f), new(-0.1f, 0.05f, 0.1f),
            new(0.1f, 0.95f, 0f), new(0.1f, 0.5f, 0f), new(0.1f, 0.05f, 0.1f), new(0f, 1.4f, 0f), new(0f, 1.6f, 0f),
        };
        Assert.True(IkBoneResolver.TryLegs(names, parents, rest, out var left, out var right));
        Assert.Equal(1, left.Hip);
        Assert.Equal(2, left.Knee);
        Assert.Equal(3, left.Foot);
        Assert.True(left.ThighLength > 0.4f);
        Assert.True(right.ShinLength > 0.4f);
    }

    [Fact]
    public void Legacy_names_and_missing_legs_fail_closed()
    {
        var names = new List<string> { "root", "Head" };
        var parents = new List<int> { -1, 0 };
        var rest = new List<IkVec3> { new(0f, 0f, 0f), new(0f, 1.6f, 0f) };
        Assert.False(IkBoneResolver.TryLegs(names, parents, rest, out _, out _));
    }

    [Fact]
    public void Spine_chain_walks_from_head_to_spine()
    {
        var names = new List<string> { "Spine1", "Chest", "Neck", "Head" };
        var parents = new List<int> { -1, 0, 1, 2 };
        var chain = IkBoneResolver.SpineChain(names, parents, 3);
        Assert.Equal(new[] { 0, 1, 2, 3 }, chain);
    }
}

public class ActorIkModelTests
{
    private static IkSettings Flat() => IkSettings.Default;

    [Fact]
    public void LookAt_straight_ahead_is_zero()
    {
        var angles = ActorIkModel.LookAt(
            new IkVec3(0f, 1.6f, 0f), new IkVec3(0f, 0f, -1f), new IkVec3(1f, 0f, 0f), new IkVec3(0f, 1f, 0f),
            new IkVec3(0f, 1.6f, -5f), Flat());
        Assert.Equal(0f, angles.YawRad, 5);
        Assert.Equal(0f, angles.PitchRad, 5);
    }

    [Fact]
    public void LookAt_clamps_yaw_and_pitch()
    {
        var angles = ActorIkModel.LookAt(
            new IkVec3(0f, 1.6f, 0f), new IkVec3(0f, 0f, -1f), new IkVec3(1f, 0f, 0f), new IkVec3(0f, 1f, 0f),
            new IkVec3(-5f, 4f, 0.1f), Flat());
        Assert.True(MathF.Abs(angles.YawRad + angles.SpineYawRad) <= Flat().MaxYawRad + 1e-4f);
        Assert.True(angles.PitchRad + angles.SpinePitchRad <= Flat().MaxPitchRad + 1e-4f);
    }

    [Fact]
    public void FootTarget_on_flat_ground_lowers_foot_toward_ground()
    {
        var t = ActorIkModel.FootTarget(
            new IkVec3(0f, 0.2f, 0f), new IkVec3(0f, 0f, 0f), new IkVec3(0f, 1f, 0f), 0.9f, Flat());
        Assert.Equal(1f, t.ContactWeight, 5);
        Assert.True(t.FootPosition.Y < 0.2f);
        Assert.True(t.PelvisDrop > 0f);
    }

    [Fact]
    public void FootTarget_on_steep_slope_disengages()
    {
        var steep = new IkVec3(0.9f, 0.435f, 0f).Normalized;
        var t = ActorIkModel.FootTarget(
            new IkVec3(0f, 0.2f, 0f), new IkVec3(0f, 0f, 0f), steep, 0.9f, Flat());
        Assert.Equal(0f, t.ContactWeight, 5);
    }

    [Fact]
    public void SolveVertical_full_extension_is_straight()
    {
        var n = ActorIkModel.SolveVertical(0.9f, 0.45f, 0.45f, 0f, out var hip, out var knee);
        Assert.Equal(2, n);
        Assert.Equal(0f, knee, 5);
    }

    [Fact]
    public void SolveVertical_bent_leg_produces_knee_bend()
    {
        var n = ActorIkModel.SolveVertical(0.9f, 0.45f, 0.45f, 0.4f, out _, out var knee);
        Assert.Equal(2, n);
        Assert.True(knee > 0.1f);
    }

    [Fact]
    public void SolveLegDelta_is_zero_when_goal_matches_bent_animated_pose_and_signed_on_change()
    {
        float thigh = 0.45f;
        float shin = 0.45f;
        var hip = new IkVec3(0f, 0.9f, 0f);
        float bend = 0.4f;
        var knee = new IkVec3(0f, hip.Y - thigh * MathF.Cos(bend), thigh * MathF.Sin(bend));
        var foot = new IkVec3(0f, knee.Y - shin * MathF.Cos(bend), 0f);
        var pose = new IkLegPose(hip, knee, foot);

        var unchanged = ActorIkModel.SolveLegDelta(pose, thigh, shin, foot.Y);
        Assert.True(unchanged.Solved);
        Assert.Equal(0f, unchanged.HipDeltaRad, 4);
        Assert.Equal(0f, unchanged.KneeDeltaRad, 4);

        var raised = ActorIkModel.SolveLegDelta(pose, thigh, shin, foot.Y + 0.1f);
        Assert.True(raised.Solved);
        Assert.True(raised.KneeDeltaRad > 0f);

        var lowered = ActorIkModel.SolveLegDelta(pose, thigh, shin, foot.Y - 0.1f);
        Assert.True(lowered.Solved);
        Assert.True(lowered.KneeDeltaRad < 0f);
    }

    [Fact]
    public void PelvisCompensation_averages_contact_weighted_drops()
    {
        var feet = new[]
        {
            new IkFootTarget(new IkVec3(0f, 0f, 0f), new IkVec3(0f, 1f, 0f), 1f, 0.1f),
            new IkFootTarget(new IkVec3(0f, 0f, 0f), new IkVec3(0f, 1f, 0f), 1f, 0.3f),
            new IkFootTarget(new IkVec3(0f, 0f, 0f), new IkVec3(0f, 1f, 0f), 0f, 5f),
        };
        var drop = ActorIkModel.PelvisCompensation(feet, Flat()).PelvisDrop;
        Assert.Equal(0.2f, drop, 5);
    }

    [Fact]
    public void PelvisCompensation_empty_feet_is_zero()
    {
        var drop = ActorIkModel.PelvisCompensation(Array.Empty<IkFootTarget>(), Flat()).PelvisDrop;
        Assert.Equal(0f, drop, 5);
    }

    [Fact]
    public void FootTarget_with_ankle_rest_height_offset_produces_zero_pelvis_drop_on_level_floor()
    {
        const float footRestY = 0.09f;
        var footAtRest = new IkVec3(0f, footRestY, 0f);
        var rawGround = new IkVec3(0f, 0f, 0f);
        var groundAnkle = new IkVec3(rawGround.X, rawGround.Y + footRestY, rawGround.Z);

        var adjusted = ActorIkModel.FootTarget(footAtRest, groundAnkle, new IkVec3(0f, 1f, 0f), 0.9f, Flat());
        var unadjusted = ActorIkModel.FootTarget(footAtRest, rawGround, new IkVec3(0f, 1f, 0f), 0.9f, Flat());

        Assert.Equal(0f, adjusted.PelvisDrop, 5);
        Assert.Equal(footRestY * Flat().FootBlend, unadjusted.PelvisDrop, 5);
    }

    [Fact]
    public void LookAt_with_rotated_character_body_basis_is_zero_ahead_and_symmetric()
    {
        var head = new IkVec3(0f, 1.6f, 0f);
        var bodyForward = new IkVec3(1f, 0f, 0f);
        var bodyRight = new IkVec3(0f, 0f, 1f);
        var bodyUp = new IkVec3(0f, 1f, 0f);

        var ahead = ActorIkModel.LookAt(head, bodyForward, bodyRight, bodyUp, new IkVec3(5f, 1.6f, 0f), Flat());
        var left = ActorIkModel.LookAt(head, bodyForward, bodyRight, bodyUp, new IkVec3(4f, 1.6f, -2f), Flat());
        var right = ActorIkModel.LookAt(head, bodyForward, bodyRight, bodyUp, new IkVec3(4f, 1.6f, 2f), Flat());

        Assert.Equal(0f, ahead.YawRad, 5);
        Assert.Equal(0f, ahead.PitchRad, 5);
        Assert.Equal(0f, ahead.SpineYawRad, 5);
        Assert.Equal(-right.YawRad, left.YawRad, 5);
        Assert.Equal(-right.SpineYawRad, left.SpineYawRad, 5);
    }
}
