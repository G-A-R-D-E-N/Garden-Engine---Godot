using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Destruction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class DestructionTests
{
    private static DestructionStage Stage(int percent, DestructionStageFlags flags = DestructionStageFlags.None, int selfDamage = 0, int index = 0) =>
        new(percent, index, 0, flags, selfDamage, null, null, 0);

    private static DestructibleData Data(params DestructionStage[] stages) => new(100, 0, [], stages);

    [Fact]
    public void One_hit_passes_every_stage_it_crosses_and_takes_the_last_self_damage_rate()
    {
        var data = Data(Stage(75), Stage(50, selfDamage: 3), Stage(0, DestructionStageFlags.Destroy, selfDamage: 7));

        var step = DestructionRules.Damage(data, 100, null, 60, bypass: false, destroyed: false)!;

        Assert.Equal(40, step.Health);
        Assert.Equal(new[] { 0, 1 }, step.Reached);
        Assert.Equal((0, 2, 3, false), (step.OldCount, step.NewCount, step.SelfDamage, step.Destroyed));

        var last = DestructionRules.Damage(data, 100, step.Health, 100, bypass: false, destroyed: false)!;

        Assert.Equal((0d, true, 2, 3, 0), (last.Health, last.Destroyed, last.OldCount, last.NewCount, last.SelfDamage));
    }

    [Fact]
    public void Cap_damage_holds_health_at_the_stage_percent()
    {
        var data = Data(Stage(60, DestructionStageFlags.CapDamage), Stage(30), Stage(0));

        var step = DestructionRules.Damage(data, 200, null, 500, bypass: false, destroyed: false)!;

        Assert.Equal((120d, 0, 1), (step.Health, step.OldCount, step.NewCount));
        Assert.Equal(1, DestructionRules.StageCount(data, step.Health, 200));
    }

    [Fact]
    public void A_stage_that_ignores_external_damage_is_passed_only_by_self_or_script_damage()
    {
        var data = Data(Stage(50), Stage(10, DestructionStageFlags.IgnoreExternalDamage), Stage(0));

        var stopped = DestructionRules.Damage(data, 100, null, 95, bypass: false, destroyed: false)!;

        Assert.Equal((50d, 1), (stopped.Health, stopped.NewCount));
        Assert.Null(DestructionRules.Damage(data, 100, stopped.Health, 50, bypass: false, destroyed: false));
        Assert.Equal(1, DestructionRules.Damage(data, 100, stopped.Health, 1, bypass: true, destroyed: false)!.NewCount);
        Assert.Equal(2, DestructionRules.Damage(data, 100, stopped.Health, 45, bypass: true, destroyed: false)!.NewCount);
    }

    [Fact]
    public void A_destroyed_or_empty_object_takes_no_external_damage_and_an_actor_uses_its_own_health()
    {
        var data = Data(Stage(50), Stage(0));

        Assert.Null(DestructionRules.Damage(data, 100, 80, 5, bypass: false, destroyed: true));
        Assert.NotNull(DestructionRules.Damage(data, 100, 80, 5, bypass: true, destroyed: true));
        Assert.Null(DestructionRules.Damage(data, 100, 0, 5, bypass: true, destroyed: false));
        Assert.Null(DestructionRules.Damage(data, 100, null, 0, bypass: true, destroyed: false));
        var actor = DestructionRules.Damage(data, 100, null, 1, bypass: true, destroyed: false, actorHealth: 45)!;
        Assert.Equal((45d, 1), (actor.Health, actor.NewCount));
    }

    [Fact]
    public void Any_health_left_is_at_least_one_percent()
    {
        var data = Data(Stage(0));

        var step = DestructionRules.Damage(data, 1000, null, 999.5, bypass: false, destroyed: false)!;

        Assert.Empty(step.Reached);
        Assert.Null(step.SelfDamage);
        Assert.False(step.Destroyed);
        Assert.Equal(1, DestructionRules.Percent(step.Health, 1000));
    }

    [Fact]
    public void Resistances_scale_only_their_own_damage_type()
    {
        var data = new DestructibleData(100, 0, [new(DamageType.Energy, 75), new(DamageType.Ballistic, 250)], [Stage(0)]);

        Assert.Equal(2.5, DestructionRules.Mitigate(data, 10, DamageType.Energy));
        Assert.Equal(0, DestructionRules.Mitigate(data, 10, DamageType.Ballistic));
        Assert.Equal(10, DestructionRules.Mitigate(data, 10, DamageType.Fire));
    }

    [Fact]
    public void Record_bytes_give_header_resistances_and_stage_members()
    {
        static Subrecord Sub(string signature, params byte[][] parts) => new(signature, parts.SelectMany(part => part).ToArray(), false);
        static byte[] I(int value) => BitConverter.GetBytes(value);
        var rows = new List<Subrecord>
        {
            Sub("DEST", I(40), [1, 1, 0, 0]),
            Sub("DAMC", I(7), I(50)),
            Sub("DSTD", [50, 1, 2, (byte)(DestructionStageFlags.CapDamage | DestructionStageFlags.Disable)], I(5), I(9), I(0), I(4)),
            Sub("DMDL", Encoding.Latin1.GetBytes("a\\b.nif\0")),
            Sub("DSTF"),
        };

        var data = DestructionRecords.Parse(rows, raw => raw == 0 ? null : $"{raw:X6}:A.esm", _ => DamageType.Fire)!;

        Assert.Equal((40, true, false), (data.Health, data.VatsTargetable, data.LargeActorDestroys));
        Assert.Equal(new DestructionResistance(DamageType.Fire, 50), Assert.Single(data.Resistances));
        var stage = Assert.Single(data.Stages);
        Assert.Equal((50, 1, 2, 5, 4), (stage.HealthPercent, stage.Index, stage.ModelDamageStage, stage.SelfDamagePerSecond, stage.DebrisCount));
        Assert.Equal(("000009:A.esm", null, "a\\b.nif"), (stage.ExplosionKey, stage.DebrisKey, stage.ModelPath));
        Assert.True(stage.Has(DestructionStageFlags.Disable));
        Assert.Null(DestructionRecords.Parse([rows[0]], _ => null, _ => null));
    }

    [Fact]
    public void Saved_health_and_model_swap_survive_a_world_state_round_trip()
    {
        var saved = new NativeWorldState();
        saved.Destruction.Set("000001:A.esm", new DestructionState(12.5, "000002:A.esm", 2));
        var restored = new NativeWorldState();

        restored.Apply(saved.Sections());

        Assert.Equal(new DestructionState(12.5, "000002:A.esm", 2), restored.Destruction.Of("000001:a.esm"));
        restored.Apply(new Dictionary<string, byte[]>());
        Assert.True(restored.IsEmpty);
    }

    [Fact]
    public void Damage_stage_node_and_blast_node_helpers_classify_expected_names()
    {
        Assert.True(DestructionRules.TryParseDamageStageNodeName("DamageStage1", out var s1));
        Assert.Equal(1, s1);
        Assert.True(DestructionRules.TryParseDamageStageNodeName("Mesh_DestructionStage:2", out var s2));
        Assert.Equal(2, s2);
        Assert.True(DestructionRules.TryParseDamageStageNodeName("Stage_0", out var s0));
        Assert.Equal(0, s0);
        Assert.False(DestructionRules.TryParseDamageStageNodeName("MainBodyMesh", out _));

        Assert.True(DestructionRules.IsBlastNodeName("BlastNode01"));
        Assert.True(DestructionRules.IsBlastNodeName("CarExplosionMarker"));
        Assert.False(DestructionRules.IsBlastNodeName("HeadlightLeft"));
    }

    [Fact]
    public void Debris_parser_extracts_nif_paths_from_data_subrecords()
    {
        var data = new byte[] { 50 }.Concat(Encoding.Latin1.GetBytes("Effects\\Debris\\Wood01.nif\0")).ToArray();
        var bad = new byte[] { 10 }.Concat(Encoding.Latin1.GetBytes("not_a_model.txt\0")).ToArray();
        var models = DestructionRules.ParseDebrisModels([new Subrecord("DATA", data, false), new Subrecord("DATA", bad, false)]);

        Assert.Equal(["Effects\\Debris\\Wood01.nif"], models);
    }
}
}
