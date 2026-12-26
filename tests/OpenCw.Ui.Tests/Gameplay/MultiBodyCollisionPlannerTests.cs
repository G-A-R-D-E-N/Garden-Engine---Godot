using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Physics;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

// Synthetic fixtures modeling constrained multi-body prop archetypes (no game assets read).
public sealed class MultiBodyCollisionPlannerTests
{
    private const uint LayerStatic = 1;
    private const uint LayerClutter = 4;
    private const uint LayerNonCollidable = 15;
    private const uint LayerNoCollide = 29;

    private static bool CollidesWithNothing(uint layer) => layer == LayerNoCollide;
    private static bool PickOnly(uint layer) => layer == LayerNonCollidable;

    [Fact]
    public void Unconstrained_single_and_multi_body_nifs_stay_on_single_body_path()
    {
        var single = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
        };
        var multi = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerStatic, HasShapes: true),
            new MultiBodyDescriptor(0, 1, Dynamic: false, Trigger: false, LayerStatic, HasShapes: true),
        };

        Assert.False(MultiBodyCollisionPlanner.Plan(single, [], CollidesWithNothing, PickOnly).ShouldSplit);
        Assert.False(MultiBodyCollisionPlanner.Plan(multi, [], CollidesWithNothing, PickOnly).ShouldSplit);
    }

    [Fact]
    public void Single_dynamic_body_with_world_anchor_stays_on_single_body_path()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 0, ParentBody: -1),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.False(plan.ShouldSplit);
        Assert.Contains((0u, 0), plan.ReferencedBodyIds);
    }

    [Fact]
    public void SwingSet01_synthetic_preserves_noncollidable_frame_anchor_and_dynamic_seats()
    {
        // Synthetic SwingSet01-shaped fixture: static L_NONCOLLIDABLE frame anchor (0) + two dynamic seats (1, 2).
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true, NodeIndex: 10),
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 11),
            new MultiBodyDescriptor(0, 2, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 12),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: 0),
            new MultiBodyConstraintRef(0, ChildBody: 2, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.Equal(3, plan.Entries.Count);

        var anchor = plan.Entries[0];
        Assert.True(anchor.IsAnchor);
        Assert.True(anchor.ZeroCollision);
        Assert.False(anchor.Dynamic);
        Assert.Equal("0:0", anchor.BodyId);
        Assert.Equal("Collision_Anchor_0_0", anchor.NodeName);
        Assert.Equal(10, anchor.NodeIndex);

        // Anchor node name must remain eligible for PropConstraints.BuildBodyMap.
        Assert.NotEqual("ConstraintAnchor", anchor.NodeName);
        Assert.NotEqual("PickCollision", anchor.NodeName);
        Assert.NotEqual("TriggerCollision", anchor.NodeName);

        // Carrier prefers first dynamic body (index 1 = seat 1).
        Assert.Equal(1, plan.CarrierEntryIndex);
        Assert.Equal("0:1", plan.Entries[1].BodyId);
        Assert.Equal("Collision_Body_0_1", plan.Entries[1].NodeName);
        Assert.True(plan.Entries[1].Dynamic);
        Assert.Equal("0:2", plan.Entries[2].BodyId);
        Assert.True(plan.Entries[2].Dynamic);
    }

    [Fact]
    public void FlourescentLightThinHanging01_synthetic_preserves_ceiling_mount_anchor()
    {
        // Synthetic FlourescentLightThinHanging01-shaped fixture: static L_NONCOLLIDABLE mount (0) + hanging dynamic light (1).
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true, NodeIndex: 2),
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 5),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.Equal(2, plan.Entries.Count);
        Assert.True(plan.Entries[0].IsAnchor);
        Assert.True(plan.Entries[0].ZeroCollision);
        Assert.Equal("0:0", plan.Entries[0].BodyId);
        Assert.False(plan.Entries[1].IsAnchor);
        Assert.True(plan.Entries[1].Dynamic);
        Assert.Equal("0:1", plan.Entries[1].BodyId);
        Assert.Equal(1, plan.CarrierEntryIndex);
    }

    [Fact]
    public void Tricycle01_synthetic_splits_dynamic_chassis_and_wheels()
    {
        // Synthetic Tricycle01-shaped fixture: 3 dynamic collidable bodies (chassis 0, front wheel 1, rear axle 2).
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 1),
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 2),
            new MultiBodyDescriptor(0, 2, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 3),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: 0),
            new MultiBodyConstraintRef(0, ChildBody: 2, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.Equal(3, plan.Entries.Count);
        Assert.All(plan.Entries, e =>
        {
            Assert.False(e.IsAnchor);
            Assert.False(e.ZeroCollision);
            Assert.True(e.Dynamic);
        });
        Assert.Equal(["0:0", "0:1", "0:2"], plan.Entries.Select(e => e.BodyId).ToArray());
        Assert.Equal(0, plan.CarrierEntryIndex);
    }

    [Fact]
    public void TreeSwing01_synthetic_preserves_branch_anchor_and_chained_bodies()
    {
        // Synthetic TreeSwing01-shaped fixture: static L_NONCOLLIDABLE branch anchor (0) -> rope (1) -> seat (2).
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true),
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
            new MultiBodyDescriptor(0, 2, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: 0),
            new MultiBodyConstraintRef(0, ChildBody: 2, ParentBody: 1),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.Equal(3, plan.Entries.Count);
        Assert.True(plan.Entries[0].IsAnchor);
        Assert.True(plan.Entries[0].ZeroCollision);
        Assert.Equal("0:0", plan.Entries[0].BodyId);
        Assert.Equal("0:1", plan.Entries[1].BodyId);
        Assert.Equal("0:2", plan.Entries[2].BodyId);
    }

    [Fact]
    public void Unreferenced_noncollidable_and_trigger_bodies_are_excluded_and_sparse_indices_preserved()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true), // referenced anchor
            new MultiBodyDescriptor(0, 1, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true), // unreferenced noncollidable -> drop
            new MultiBodyDescriptor(0, 2, Dynamic: false, Trigger: true, LayerStatic, HasShapes: true),          // trigger -> drop
            new MultiBodyDescriptor(0, 5, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),         // sparse dynamic index 5
            new MultiBodyDescriptor(0, 5, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),         // duplicate index 5 -> dedup
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 5, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.Equal(["0:0", "0:5"], plan.Entries.Select(e => e.BodyId).ToArray());
        Assert.Equal("Collision_Anchor_0_0", plan.Entries[0].NodeName);
        Assert.Equal("Collision_Body_0_5", plan.Entries[1].NodeName);
    }

    [Fact]
    public void CollidesWithNothing_body_referenced_by_constraint_is_kept_as_zero_collision_anchor()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(1, 0, Dynamic: false, Trigger: false, LayerNoCollide, HasShapes: true),
            new MultiBodyDescriptor(1, 3, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(1, ChildBody: 3, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.True(plan.Entries[0].IsAnchor);
        Assert.True(plan.Entries[0].ZeroCollision);
        Assert.Equal("Collision_Anchor_1_0", plan.Entries[0].NodeName);
        Assert.Equal("1:3", plan.Entries[1].BodyId);
    }

    [Fact]
    public void FilterSurvivingConstraints_keeps_only_valid_endpoint_pairs()
    {
        var specs = PropConstraintParser.ParsePackedConstraints(
        [
            "0|1|0|limited_hinge|0|0|0|0,0,0|0,0,0|||0|0|0|0|0|0|0|0|0|0|0",
            "0|2|-1|ball_and_socket|0|0|0|0,0,0|0,0,0|||0|0|0|0|0|0|0|0|0|0|0",
            "0|9|0|hinge|0|0|0|0,0,0|0,0,0|||0|0|0|0|0|0|0|0|0|0|0",
            "0|1|7|hinge|0|0|0|0,0,0|0,0,0|||0|0|0|0|0|0|0|0|0|0|0",
            "0|1|1|hinge|0|0|0|0,0,0|0,0,0|||0|0|0|0|0|0|0|0|0|0|0",
        ]);
        var surviving = new HashSet<(uint, int)> { (0u, 0), (0u, 1), (0u, 2) };

        var filtered = MultiBodyCollisionPlanner.FilterSurvivingConstraints(specs, surviving);
        Assert.Equal(2, filtered.Count);
        Assert.Equal((1, 0), (filtered[0].ChildBody, filtered[0].ParentBody));
        Assert.Equal((2, -1), (filtered[1].ChildBody, filtered[1].ParentBody));
    }

    [Fact]
    public void Filtered_endpoints_resolve_cleanly_through_PropConstraintParser()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true),
            new MultiBodyDescriptor(0, 3, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 3, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);

        var bodyMap = new Dictionary<(uint, int), object>();
        foreach (var entry in plan.Entries)
        {
            var ids = PropConstraintParser.ParseBodyIds([entry.BodyId]);
            foreach (var id in ids) bodyMap[id] = entry;
        }

        Assert.True(PropConstraintParser.TryResolveEndpointPair(
            bodyMap, 0u, 3, 0, null,
            obj => obj is MultiBodyEntry e && e.Dynamic,
            out var bodyA, out var bodyB, out bool useWorldAnchor));
        Assert.False(useWorldAnchor);
        Assert.Equal("0:3", ((MultiBodyEntry)bodyA!).BodyId);
        Assert.Equal("0:0", ((MultiBodyEntry)bodyB!).BodyId);
        Assert.True(((MultiBodyEntry)bodyB!).IsAnchor);
    }

    [Fact]
    public void FilterSurviving_keeps_constraint_and_frame_alignment_when_dropping_excluded_body()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: true), // kept anchor
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),         // kept dynamic
            new MultiBodyDescriptor(0, 2, Dynamic: true, Trigger: false, LayerClutter, HasShapes: false),        // dropped (no shapes)
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 2, ParentBody: 0), // dropped (child 2 missing)
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: 0), // kept
        };
        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);

        var survivingIds = plan.Entries.Select(e => (e.CollisionIndex, e.BodyIndex)).ToHashSet();
        var kept = MultiBodyCollisionPlanner.FilterSurviving(constraints, static c => c, survivingIds);

        Assert.Single(kept);
        Assert.Equal((1, 0), (kept[0].ChildBody, kept[0].ParentBody));
    }

    [Fact]
    public void Shapeless_referenced_noncollidable_anchor_is_preserved()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: false, Trigger: false, LayerNonCollidable, HasShapes: false, NodeIndex: 4),
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true, NodeIndex: 5),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: 0),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.True(plan.ShouldSplit);
        Assert.Equal(2, plan.Entries.Count);
        Assert.True(plan.Entries[0].IsAnchor);
        Assert.True(plan.Entries[0].ZeroCollision);
        Assert.Equal("Collision_Anchor_0_0", plan.Entries[0].NodeName);
        Assert.Equal("0:0", plan.Entries[0].BodyId);
        Assert.Equal(1, plan.CarrierEntryIndex);
    }

    [Fact]
    public void World_anchor_only_multi_body_nif_does_not_split()
    {
        var bodies = new[]
        {
            new MultiBodyDescriptor(0, 0, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
            new MultiBodyDescriptor(0, 1, Dynamic: true, Trigger: false, LayerClutter, HasShapes: true),
        };
        var constraints = new[]
        {
            new MultiBodyConstraintRef(0, ChildBody: 0, ParentBody: -1),
            new MultiBodyConstraintRef(0, ChildBody: 1, ParentBody: -1),
        };

        var plan = MultiBodyCollisionPlanner.Plan(bodies, constraints, CollidesWithNothing, PickOnly);
        Assert.False(plan.ShouldSplit);
    }

    [Fact]
    public void IsIdentityComposedRotation_checks_node_body_and_inertia_orientation()
    {
        float[] identity = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        float[] rotY90 = [0, 0, 1, 0, 1, 0, -1, 0, 0];

        Assert.True(MultiBodyCollisionPlanner.IsIdentityComposedRotation(identity, identity, 0f, 0f, 0f, 1f));
        Assert.False(MultiBodyCollisionPlanner.IsIdentityComposedRotation(rotY90, identity, 0f, 0f, 0f, 1f));
        Assert.False(MultiBodyCollisionPlanner.IsIdentityComposedRotation(identity, rotY90, 0f, 0f, 0f, 1f));
        // 90 deg Y quaternion cancels -90 deg Y basis? Use inverse Y90 = (0, -0.7071068, 0, 0.7071068).
        float s = MathF.Sqrt(0.5f);
        Assert.True(MultiBodyCollisionPlanner.IsIdentityComposedRotation(identity, rotY90, 0f, -s, 0f, s));
        Assert.False(MultiBodyCollisionPlanner.IsIdentityComposedRotation(identity, identity, 0f, s, 0f, s));
        Assert.False(MultiBodyCollisionPlanner.IsIdentityComposedRotation(identity, identity, 0f, 0f, 0f, 0f));
    }
}
