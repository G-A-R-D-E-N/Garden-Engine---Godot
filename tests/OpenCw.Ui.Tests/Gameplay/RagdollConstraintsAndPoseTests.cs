using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests;

public class RagdollConstraintsAndPoseTests
{
    [Fact]
    public void CompanionHkxPaths_OrdersRagdollAndSkeletonThenStem()
    {
        var std = HkxRagdollConstraintsParser.CompanionHkxPaths("meshes/actors/character/characterassets/skeleton.nif");
        Assert.Equal(
            new[]
            {
                "meshes/actors/character/characterassets/ragdoll.hkx",
                "meshes/actors/character/characterassets/skeleton.hkx",
            },
            std);

        var custom = HkxRagdollConstraintsParser.CompanionHkxPaths(@"meshes\actors\dog\custom_rig.nif");
        Assert.Equal(
            new[]
            {
                "meshes/actors/dog/ragdoll.hkx",
                "meshes/actors/dog/skeleton.hkx",
                "meshes/actors/dog/custom_rig.hkx",
            },
            custom);

        Assert.Empty(HkxRagdollConstraintsParser.CompanionHkxPaths("   "));
    }

    [Fact]
    public void ParseJson_MatchesRadicleSchemaAndResolvesBindings()
    {
        const string json = """
        {
          "bodies": [
            { "id": 0, "name": "COM", "bone_index": 0, "mass": 15.0 },
            { "id": 1, "name": "LLeg_Calf", "bone_index": -1, "mass": 4.5 },
            { "id": 2, "name": "LArm_UpperArm", "bone_index": 2, "mass": 3.0 },
            { "id": 3, "name": "Head", "mass": 2.5 }
          ],
          "bone_bindings": [
            { "bone_index": 1, "body_id": 1 },
            { "bone_index": 3, "body_id": 3 }
          ],
          "constraints": [
            {
              "id": 0,
              "kind": "limited_hinge",
              "body_a": 0,
              "body_b": 1,
              "min_angle": -1.5707964,
              "max_angle": 0.0872665,
              "twist_min_angle": null,
              "twist_max_angle": null,
              "cone_max_angle": null,
              "plane_min_angle": null,
              "plane_max_angle": null,
              "friction": 1.25
            },
            {
              "id": 1,
              "kind": "ragdoll",
              "body_a": 0,
              "body_b": 2,
              "min_angle": 0.0,
              "max_angle": 0.0,
              "twist_min_angle": -0.5235988,
              "twist_max_angle": 0.7853982,
              "cone_max_angle": 1.0471976,
              "plane_min_angle": -0.6,
              "plane_max_angle": 0.6,
              "friction": 0.5,
              "frame_a": [1, 0, 0, 0, 1, 0, 0, 0, 1],
              "frame_b": [1, 0, 0, 0, 1, 0, 0, 0, 1]
            },
            {
              "id": 2,
              "kind": "fixed",
              "body_a": 0,
              "body_b": 3,
              "min_angle": 0.0,
              "max_angle": 0.0
            },
            {
              "id": 3,
              "kind": "unknown",
              "body_a": 0,
              "body_b": 1,
              "min_angle": 0.0,
              "max_angle": 0.0
            }
          ]
        }
        """;

        string[] boneNames = ["NPC COM", "NPC L Calf", "NPC L UpperArm", "NPC Head"];
        var parsed = HkxRagdollConstraintsParser.ParseJson(json, boneNames);

        Assert.Equal(3, parsed.Count);

        var calf = parsed[0];
        Assert.Equal(HkxRagdollConstraintKind.LimitedHinge, calf.Kind);
        Assert.Equal(0, calf.ParentBodyId);
        Assert.Equal(1, calf.ChildBodyId);
        Assert.Equal("NPC L Calf", calf.ChildBoneName);
        Assert.Equal(1.25f, calf.Friction);
        var calfJoint = HkxRagdollConstraintsParser.MapConstraint(calf);
        Assert.Equal(RagdollJointKind.Hinge, calfJoint.Kind);
        Assert.InRange(calfJoint.HingeLowerDegrees, -90.5f, -89.5f);
        Assert.InRange(calfJoint.HingeUpperDegrees, 4.5f, 5.5f);

        var arm = parsed[1];
        Assert.Equal(HkxRagdollConstraintKind.Ragdoll, arm.Kind);
        Assert.Equal("NPC L UpperArm", arm.ChildBoneName);
        Assert.Equal(9, arm.FrameA?.Length);
        Assert.Equal(9, arm.FrameB?.Length);
        var armJoint = HkxRagdollConstraintsParser.MapConstraint(arm);
        Assert.Equal(RagdollJointKind.Cone, armJoint.Kind);
        Assert.InRange(armJoint.SwingSpanDegrees, 59.5f, 60.5f);
        Assert.InRange(armJoint.TwistSpanDegrees, 44.5f, 45.5f);

        var head = parsed[2];
        Assert.Equal(HkxRagdollConstraintKind.Fixed, head.Kind);
        Assert.Equal("NPC Head", head.ChildBoneName);
        var headJoint = HkxRagdollConstraintsParser.MapConstraint(head);
        Assert.Equal(RagdollJointKind.Cone, headJoint.Kind);
        Assert.Equal(0f, headJoint.SwingSpanDegrees);
        Assert.Equal(0f, headJoint.TwistSpanDegrees);
    }

    [Fact]
    public void CreateConstraint_SanitizesNullableScalarsAndFrameVectors()
    {
        var bodyBoneIndex = new Dictionary<int, int> { [1] = 0 };
        var bodyNames = new Dictionary<int, string> { [1] = "FallbackBody" };
        string[] boneNames = ["NPC Head"];

        float[]? axes = HkxRagdollConstraintsParser.ToFiniteMatrix3x3([
            [1f, 0f, 0f],
            [0f, 1f, 0f],
            [0f, 0f, 1f],
        ]);
        float[]? badAxes = HkxRagdollConstraintsParser.ToFiniteMatrix3x3([
            [1f, float.NaN, 0f],
            [0f, 1f, 0f],
            [0f, 0f, 1f],
        ]);
        float[]? pivot = HkxRagdollConstraintsParser.ToFiniteVector([0.1f, -0.2f, 0.3f], 3);
        float[]? badPivot = HkxRagdollConstraintsParser.ToFiniteVector([0.1f, null, 0.3f], 3);

        Assert.NotNull(axes);
        Assert.Equal(9, axes!.Length);
        Assert.Null(badAxes);
        Assert.NotNull(pivot);
        Assert.Equal(3, pivot!.Length);
        Assert.Null(badPivot);

        var created = HkxRagdollConstraintsParser.CreateConstraint(
            kindText: "ragdoll",
            parentBodyId: 0,
            childBodyId: 1,
            bodyBoneIndex: bodyBoneIndex,
            bodyNames: bodyNames,
            boneNames: boneNames,
            minAngleRadians: float.PositiveInfinity,
            maxAngleRadians: null,
            coneMaxAngleRadians: 0.75f,
            friction: float.NaN,
            frameA: axes,
            frameB: badAxes,
            pivotA: pivot,
            pivotB: badPivot);

        Assert.NotNull(created);
        Assert.Equal("NPC Head", created!.ChildBoneName);
        Assert.Equal(0f, created.MinAngleRadians);
        Assert.Equal(0f, created.MaxAngleRadians);
        Assert.Equal(0.75f, created.ConeMaxAngleRadians);
        Assert.Null(created.Friction);
        Assert.Equal(9, created.FrameA?.Length);
        Assert.Null(created.FrameB);
        Assert.Equal(3, created.PivotA?.Length);
        Assert.Null(created.PivotB);
    }

    [Fact]
    public void ParseJson_FallsBackToBodyNameWithoutSkeletonBones()
    {
        const string json = """
        {
          "bodies": [
            { "id": 10, "name": "LArm_ForeArm1", "bone_index": 5 }
          ],
          "constraints": [
            { "id": 0, "kind": "hinge", "body_a": 0, "body_b": 10, "min_angle": 0.0, "max_angle": 0.0 }
          ]
        }
        """;

        var parsed = HkxRagdollConstraintsParser.ParseJson(json, boneNames: null);
        Assert.Single(parsed);
        Assert.Equal("LArm_ForeArm1", parsed[0].ChildBoneName);
        var joint = HkxRagdollConstraintsParser.MapConstraint(parsed[0]);
        Assert.Equal(RagdollJointKind.Hinge, joint.Kind);
        Assert.Equal(-120f, joint.HingeLowerDegrees);
        Assert.Equal(120f, joint.HingeUpperDegrees);
    }

    [Fact]
    public void FrozenRagdollPose_JsonRoundTripAndValidation()
    {
        var pose = new FrozenRagdollPose(
            1.25f,
            2.5f,
            -3.75f,
            [
                new FrozenBonePose("COM", 0.1f, 0.2f, 0.3f, 0f, 0f, 0f, 1f),
                new FrozenBonePose("Head", 0f, 0.5f, 0f, 0f, 0.70710677f, 0f, 0.70710677f),
            ]);

        Assert.True(FrozenRagdollPose.IsFinite(pose));
        string json = FrozenRagdollPose.ToJson(pose);
        var restored = FrozenRagdollPose.FromJson(json);
        Assert.NotNull(restored);
        Assert.Equal(pose.HipsWorldX, restored!.HipsWorldX);
        Assert.Equal(pose.HipsWorldY, restored.HipsWorldY);
        Assert.Equal(pose.HipsWorldZ, restored.HipsWorldZ);
        Assert.Equal(2, restored.Bones.Count);
        Assert.Equal("Head", restored.Bones[1].Name);
        Assert.Equal(0.70710677f, restored.Bones[1].RotY, 5);

        Assert.False(FrozenRagdollPose.IsFinite(pose with { HipsWorldX = float.NaN }));
        Assert.False(FrozenRagdollPose.IsFinite(pose with { Bones = [new FrozenBonePose("", 0, 0, 0, 0, 0, 0, 1)] }));
        Assert.False(FrozenRagdollPose.IsFinite(pose with { Bones = [new FrozenBonePose("COM", 0, float.PositiveInfinity, 0, 0, 0, 0, 1)] }));
        Assert.Null(FrozenRagdollPose.FromJson("{not json"));
        Assert.Null(FrozenRagdollPose.FromJson(""));
    }

    [Fact]
    public void FrozenRagdollPoseStore_SectionRoundTripAndRejectsCorruptPayload()
    {
        var store = new FrozenRagdollPoseStore();
        var pose = new FrozenRagdollPose(
            10f,
            0.5f,
            -4f,
            [new FrozenBonePose("COM", 0f, 0.4f, 0f, 0f, 0f, 0f, 1f)]);

        store.Set("00012345:Fallout4.esm", pose);
        Assert.Equal(1, store.Count);

        var sections = store.Sections();
        Assert.True(sections.ContainsKey(FrozenRagdollPoseStore.SectionName));

        var loaded = new FrozenRagdollPoseStore();
        FrozenRagdollPoseStore.Validate(sections);
        loaded.Apply(sections);
        Assert.True(loaded.TryGet("00012345:fallout4.esm", out var roundTripped));
        Assert.Equal(10f, roundTripped.HipsWorldX);
        Assert.Single(roundTripped.Bones);

        var bad = new Dictionary<string, byte[]>
        {
            [FrozenRagdollPoseStore.SectionName] = Encoding.UTF8.GetBytes("{\"bad\":{\"HipsWorldX\":0,\"HipsWorldY\":0,\"HipsWorldZ\":0,\"Bones\":[]}}"),
        };
        Assert.Throws<InvalidDataException>(() => FrozenRagdollPoseStore.Validate(bad));
    }

    [Fact]
    public void MapConstraint_ValidatesOrthonormalFramesAndPivots()
    {
        const string json = """
        {
          "bodies": [
            { "id": 1, "name": "LArm_UpperArm", "bone_index": 0 }
          ],
          "constraints": [
            {
              "id": 0,
              "kind": "ragdoll",
              "body_a": 0,
              "body_b": 1,
              "cone_max_angle": 0.9,
              "frame_a": [1, 0, 0, 0, 1, 0, 0, 0, 1],
              "frame_b": [0, -1, 0, 1, 0, 0, 0, 0, 1],
              "pivot_a": [0.1, 0.2, 0.3],
              "pivot_b": [-0.05, 0.15, 0.0]
            }
          ]
        }
        """;

        var parsed = HkxRagdollConstraintsParser.ParseJson(json, ["NPC L UpperArm"]);
        Assert.Single(parsed);
        var mapped = HkxRagdollConstraintsParser.MapConstraint(parsed[0]);
        Assert.NotNull(mapped.FrameA);
        Assert.NotNull(mapped.FrameB);
        Assert.True(HkxRagdollConstraintsParser.ValidateOrthonormalMatrix3x3(mapped.FrameA));
        Assert.True(HkxRagdollConstraintsParser.ValidateOrthonormalMatrix3x3(mapped.FrameB));
        Assert.NotNull(mapped.PivotA);
        Assert.NotNull(mapped.PivotB);
        Assert.Equal([0.1f, 0.2f, 0.3f], mapped.PivotA!);
        Assert.Equal([-0.05f, 0.15f, 0.0f], mapped.PivotB!);

        // Skewed right-handed frame orthonormalizes cleanly.
        float[]? skewed = HkxRagdollConstraintsParser.OrthonormalizeMatrix3x3([
            2f, 0f, 0f,
            0.2f, 1.5f, 0f,
            0f, 0f, 1f,
        ]);
        Assert.NotNull(skewed);
        Assert.True(HkxRagdollConstraintsParser.ValidateOrthonormalMatrix3x3(skewed));

        // Left-handed, degenerate, and non-finite frames are rejected.
        Assert.False(HkxRagdollConstraintsParser.ValidateOrthonormalMatrix3x3([-1, 0, 0, 0, 1, 0, 0, 0, 1]));
        Assert.Null(HkxRagdollConstraintsParser.OrthonormalizeMatrix3x3([-1, 0, 0, 0, 1, 0, 0, 0, 1]));
        Assert.Null(HkxRagdollConstraintsParser.OrthonormalizeMatrix3x3([0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Null(HkxRagdollConstraintsParser.OrthonormalizeMatrix3x3([float.NaN, 0, 0, 0, 1, 0, 0, 0, 1]));

        // Wrong-length or non-finite pivots are rejected.
        Assert.Null(HkxRagdollConstraintsParser.ValidateVector3([1f, 2f]));
        Assert.Null(HkxRagdollConstraintsParser.ValidateVector3([1f, float.PositiveInfinity, 3f]));
    }
}
