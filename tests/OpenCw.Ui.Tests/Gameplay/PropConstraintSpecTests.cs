using System.Collections.Generic;
using OpenCommonwealth.Services.Physics;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PropConstraintSpecTests
{
    private const string ValidHinge =
        "0|1|0|limited_hinge|1|50|1|0,0.5,0|0,1,0|1,0,0,0,1,0,0,0,1|1,0,0,0,1,0,0,0,1|0|0|0|1,-0.5,0.5,0.8|0.2|0|0|0|1|1|0";

    private const string ValidSlider =
        "2|0|-1|prismatic|0|0|0|0,0,0|0,0,0|||0|0|0|0|0.1|0|1,-0.25,0.75,0.9|1|0|0|0";

    [Fact]
    public void ParsePackedConstraints_parses_valid_hinge_and_slider()
    {
        var specs = PropConstraintParser.ParsePackedConstraints([ValidHinge, ValidSlider]);
        Assert.Equal(2, specs.Count);

        var hinge = specs[0];
        Assert.Equal(1, hinge.ChildBody);
        Assert.Equal(0, hinge.ParentBody);
        Assert.True(hinge.Breakable);
        Assert.Equal(50f, hinge.BreakThreshold);
        Assert.True(hinge.HasFrames);
        Assert.Equal(9, hinge.RotationA.Length);
        Assert.Equal(0.5f, hinge.PivotA.Y);
        Assert.True(hinge.Hinge.Present);
        Assert.Equal(-0.5f, hinge.Hinge.Min);
        Assert.Equal(0.5f, hinge.Hinge.Max);
        Assert.True(hinge.SetupStabilization);

        var slider = specs[1];
        Assert.Equal(-1, slider.ParentBody);
        Assert.False(slider.HasFrames);
        Assert.Empty(slider.RotationA);
        Assert.True(slider.LinearLimit.Present);
        Assert.Equal(-0.25f, slider.LinearLimit.Min);
        Assert.Equal(0.75f, slider.LinearLimit.Max);
    }

    [Fact]
    public void ParsePackedConstraints_rejects_malformed_and_non_finite_lines()
    {
        string badCount = "0|1|0|hinge";
        string badFloat = ValidHinge.Replace("|50|", "|NaN|");
        string badInf = ValidHinge.Replace("|0.2|", "|Infinity|");
        string badMatrix = ValidHinge.Replace("|1,0,0,0,1,0,0,0,1|", "|1,0,0|");
        var specs = PropConstraintParser.ParsePackedConstraints([badCount, badFloat, badInf, badMatrix, "", ValidHinge]);
        Assert.Single(specs);
    }

    [Fact]
    public void ClassifyJoint_and_BuildJointPlan_map_all_kinds()
    {
        var hingeSpec = PropConstraintParser.ParsePackedConstraints([ValidHinge])[0];
        var sliderSpec = PropConstraintParser.ParsePackedConstraints([ValidSlider])[0];
        var pinSpec = sliderSpec with { Kind = "ball_and_socket", LinearLimit = default };
        var ragdollSpec = sliderSpec with { Kind = "ragdoll", Twist = new PropLimit(true, -0.4f, 0.4f, 0.6f) };

        Assert.Equal(PropJointKind.Hinge, PropConstraintParser.ClassifyJoint(hingeSpec));
        Assert.Equal(PropJointKind.Slider, PropConstraintParser.ClassifyJoint(sliderSpec));
        Assert.Equal(PropJointKind.Pin, PropConstraintParser.ClassifyJoint(pinSpec));
        Assert.Equal(PropJointKind.Generic6Dof, PropConstraintParser.ClassifyJoint(ragdollSpec));

        var hingePlan = PropConstraintParser.BuildJointPlan(hingeSpec);
        Assert.True(hingePlan.EnableAngularLimit);
        Assert.Equal(-0.5f, hingePlan.AngularLower);
        Assert.Equal(0.5f, hingePlan.AngularUpper);

        var sliderPlan = PropConstraintParser.BuildJointPlan(sliderSpec);
        Assert.True(sliderPlan.EnableLinearLimit);
        Assert.Equal(-0.25f, sliderPlan.LinearLower);
        Assert.Equal(0.75f, sliderPlan.LinearUpper);

        Assert.True(PropConstraintParser.ShouldBreak(hingeSpec, 50f));
        Assert.False(PropConstraintParser.ShouldBreak(hingeSpec, 49.9f));
        Assert.False(PropConstraintParser.ShouldBreak(sliderSpec, 999f));
    }

    [Fact]
    public void ComposeModelFrame_applies_body_translation_rotation_and_scale()
    {
        var spec = PropConstraintParser.ParsePackedConstraints([ValidHinge])[0] with
        {
            PivotA = new PropVec3(1f, 0f, 0f),
            RotationA = [0f, -1f, 0f, 1f, 0f, 0f, 0f, 0f, 1f],
        };
        // Body rotated +90 deg around Y (local X -> model -Z) and translated (2, 3, 4) with scale 2.
        var bodyFrame = new PropBodyFrame(
            true,
            2f,
            new PropVec3(2f, 3f, 4f),
            [0f, 0f, 1f, 0f, 1f, 0f, -1f, 0f, 0f]);

        var composed = PropConstraintParser.ComposeModelFrame(spec, bodyFrame);
        Assert.Equal(2f, composed.Origin.X, 4);
        Assert.Equal(3f, composed.Origin.Y, 4);
        Assert.Equal(2f, composed.Origin.Z, 4);
        Assert.Equal(9, composed.Basis.Length);
        Assert.Equal(1f, composed.Basis[2], 4);
        Assert.Equal(1f, composed.Basis[3], 4);
        Assert.Equal(1f, composed.Basis[7], 4);
    }

    [Fact]
    public void BodyId_resolution_uses_identity_and_skips_merged_self_pair()
    {
        var parsed = PropConstraintParser.ParseBodyIds(["0:1", "0:2", "bad", "1:-1"]);
        Assert.Equal(2, parsed.Count);
        Assert.Contains((0u, 1), parsed);
        Assert.Contains((0u, 2), parsed);

        var bodyA = new object();
        var bodyB = new object();
        var map = new Dictionary<(uint, int), object>
        {
            [(0u, 1)] = bodyA,
            [(0u, 2)] = bodyB,
            [(1u, 0)] = bodyA,
            [(1u, 1)] = bodyA,
        };

        Assert.True(PropConstraintParser.TryResolveEndpointPair(
            map, 0u, 2, 1, null, _ => true, out var resA, out var resB, out bool anchor));
        Assert.Same(bodyB, resA);
        Assert.Same(bodyA, resB);
        Assert.False(anchor);

        // Merged self-pair skips cleanly instead of creating a world anchor.
        Assert.False(PropConstraintParser.TryResolveEndpointPair(
            map, 1u, 0, 1, null, _ => true, out _, out _, out _));

        // Explicit world anchor (-1 parent) on rigid body succeeds.
        Assert.True(PropConstraintParser.TryResolveEndpointPair(
            map, 0u, 1, -1, null, _ => true, out var worldA, out _, out bool worldAnchor));
        Assert.Same(bodyA, worldA);
        Assert.True(worldAnchor);

        // Missing child in populated map skips cleanly.
        Assert.False(PropConstraintParser.TryResolveEndpointPair(
            map, 0u, 9, -1, bodyA, _ => true, out _, out _, out _));
    }

    [Fact]
    public void ComputeLocalJointFrame_does_not_double_scale_pivot_under_holder_scale()
    {
        var modelFrame = new PropJointFrame(new PropVec3(1f, 0f, 0f), PropConstraintParser.IdentityBasis);
        var holderFrame = new PropJointFrame(default, [2f, 0f, 0f, 0f, 2f, 0f, 0f, 0f, 2f]);
        var holderScale = new PropVec3(2f, 2f, 2f);
        var bodyLocal = new PropJointFrame(default, [0.5f, 0f, 0f, 0f, 0.5f, 0f, 0f, 0f, 0.5f]);

        var local = PropConstraintParser.ComputeLocalJointFrame(modelFrame, holderFrame, holderScale, bodyLocal, bodyIsRigid: true);

        Assert.Equal(1f, local.Origin.X, 4);
        Assert.Equal(0f, local.Origin.Y, 4);
        Assert.Equal(0f, local.Origin.Z, 4);
        // Composed into parent/world space: pivot is (2, 0, 0) and basis is orthonormal identity.
        Assert.Equal(2f, local.Origin.X * holderScale.X, 4);
        Assert.Equal(0.5f, local.Basis[0], 4);
        Assert.Equal(0.5f, local.Basis[4], 4);
        Assert.Equal(0.5f, local.Basis[8], 4);
    }

    [Fact]
    public void ParseConstraintFrames_handles_full_and_empty_lines()
    {
        var frames = PropConstraintParser.ParseConstraintFrames(
        [
            "1|2|1,2,3|1,0,0,0,1,0,0,0,1|0|1|0,0,0|",
            "",
        ]);
        Assert.Equal(2, frames.Count);
        Assert.True(frames[0].Child.Present);
        Assert.Equal(2f, frames[0].Child.OwnerScale);
        Assert.Equal(3f, frames[0].Child.Origin.Z);
        Assert.False(frames[0].Parent.Present);
        Assert.False(frames[1].Child.Present);
    }

    [Fact]
    public void ParseConstraintEntries_keeps_frame_alignment_when_earlier_line_is_malformed()
    {
        var entries = PropConstraintParser.ParseConstraintEntries(
        [
            "malformed|line",
            ValidHinge,
        ],
        [
            "1|1|1,0,0|1,0,0,0,1,0,0,0,1|0|1|0,0,0|",
            "1|2|4,5,6|1,0,0,0,1,0,0,0,1|0|1|0,0,0|",
        ]);

        Assert.Single(entries);
        Assert.Equal(2f, entries[0].Frames.Child.OwnerScale);
        Assert.Equal(4f, entries[0].Frames.Child.Origin.X);
        Assert.Equal(5f, entries[0].Frames.Child.Origin.Y);
        Assert.Equal(6f, entries[0].Frames.Child.Origin.Z);
    }
}
