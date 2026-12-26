using System;
using System.Collections.Generic;
using System.Numerics;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ClothIkHudInteractionAndOmodTests
{
    [Fact]
    public void NeckSeamWeldLeavesAlreadyWeldedBodyVerticesAlone()
    {
        static Vector3 Tilted(float degrees) => new(MathF.Sin(degrees * MathF.PI / 180f), MathF.Cos(degrees * MathF.PI / 180f), 0f);
        var head = new SeamSurfaceData([Vector3.Zero, Vector3.Zero], [Tilted(40f), Tilted(70f)], null, isHead: true);
        var body = new SeamSurfaceData([Vector3.Zero, Vector3.Zero], [Tilted(0f), Tilted(70f)], null, isHead: false);
        Assert.Equal(4, NeckSeamWelder.WeldSeamNormals([head, body], 0.002f, 0.5f));
        Assert.Equal(head.Normals[0], body.Normals[0]);
    }

    [Fact]
    public void NeckSeamWeldHandlesBoundaryAndSecondaryBodyClusterWhileLeavingDistantBodyUnchanged()
    {
        var headPos = new Vector3(0.3f, 1.6f, 0.1f);
        var head = new SeamSurfaceData([headPos], [Vector3.Normalize(new Vector3(0.2f, 1f, 0f))], null, isHead: true);
        var body = new SeamSurfaceData(
            [new Vector3(0.302f, 1.6f, 0.1f), new Vector3(0.3035f, 1.6f, 0.1f), new Vector3(0f, -1.5f, 0f)],
            [Vector3.Normalize(new Vector3(-0.2f, 1f, 0f)), Vector3.Normalize(new Vector3(0f, 1f, 0.2f)), Vector3.UnitZ],
            null,
            isHead: false);
        const float tol = 0.002f;
        var margin = new Vector3((tol * 2f) + 1e-5f);
        var bodyGrid = NeckSeamWelder.BuildBodySpatialGrid([head, body], 1f / tol, headPos - margin, headPos + margin);
        int indexedBodyVertices = 0;
        foreach (var bucket in bodyGrid.Values) indexedBodyVertices += bucket.Count;
        Assert.Equal(2, indexedBodyVertices);

        Assert.Equal(3, NeckSeamWelder.WeldSeamNormals([head, body], tol));
        Assert.Equal(head.Normals[0], body.Normals[0]);
        Assert.Equal(head.Normals[0], body.Normals[1]);
        Assert.Equal(Vector3.UnitZ, body.Normals[2]);

        var farHead = new SeamSurfaceData([Vector3.Zero], [Vector3.UnitY], null, isHead: true);
        var farBody = new SeamSurfaceData([new Vector3(0.9e20f, 0.9e20f, 0f)], [Vector3.UnitY], null, isHead: false);
        Assert.Equal(0, NeckSeamWelder.WeldSeamNormals([farHead, farBody], 1e20f));
    }

    [Fact]
    public void ClothHairIkBehaviourGraphAndNeckSeamWorkCleanly()
    {
        var cal = new ClothHairCalibration(ClothPresets.LightCurtainLinen, 0.1f, 0.05f, 0.7f, 3, 0.1f, 2f, 1f, "test");
        var chains = ClothHairChainBuilder.BuildLagChains(
            ["Head", "HairA", "HairB", "HairC", "HairD"], [-1, 0, 1, 2, 2], [0f, 0.1f, 0.1f, 0.1f, 0.1f],
            [("HairA", 0.9f), ("HairB", 0.9f), ("HairC", 0.9f), ("HairD", 0.9f)], ["Head"], cal);
        Assert.NotEmpty(chains);

        var behind = ActorIkModel.LookAt(new IkVec3(0f, 1.7f, 0f), new IkVec3(0f, 0f, -1f), new IkVec3(1f, 0f, 0f), new IkVec3(0f, 1f, 0f), new IkVec3(0f, 1.7f, 5f), new IkSettings());
        Assert.InRange(MathF.Abs(behind.PitchRad + behind.SpinePitchRad), 0f, 1e-4f);
        Assert.Equal(-MathF.PI * 0.5f, ActorIkModel.SignedAngle(new IkVec3(0f, 10f, -1f), new IkVec3(1f, -5f, 0f), new IkVec3(0f, 1f, 0f)), 4);

        var states = new[] { new BehaviourStateDefinition(0, "Idle"), new BehaviourStateDefinition(1, "Action") };
        var trans = new[] { new BehaviourTransitionDefinition(0, 1, "Fire", "", 0.1f), new BehaviourTransitionDefinition(1, 0, "Fire", "", 0.1f) };
        var eval = new BehaviourGraphEvaluator(new BehaviourGraphDefinition(Array.Empty<BehaviourVariableDefinition>(), ["Fire"],
            [new BehaviourMachineDefinition("Upper", 0, states, trans), new BehaviourMachineDefinition("Lower", 0, states, trans)]));
        Assert.True(eval.SendEvent("Fire"));
        Assert.Equal(2, eval.Evaluate().Count);
        Assert.Empty(eval.Evaluate());

        var head = new SeamSurfaceData([new Vector3(0f, 0f, 0f)], [Vector3.Normalize(new Vector3(0f, 1f, 0.2f))], null, isHead: true);
        var body = new SeamSurfaceData([new Vector3(float.NaN, 0f, 0f), new Vector3(0.0014f, 0f, 0f), new Vector3(-0.0014f, 0f, 0f)],
            [Vector3.UnitY, Vector3.Normalize(new Vector3(0.2f, 1f, 0f)), Vector3.Normalize(new Vector3(-0.6f, 1f, 0f))], null, isHead: false);
        Assert.Equal(2, NeckSeamWelder.WeldSeamNormals([head, body], 0.002f));
        Assert.Equal(body.Normals[1], head.Normals[0]);
    }

    [Fact]
    public void PowerArmorHudCompassVoiceLimitAndSurfaceGridGuardEdgeCases()
    {
        var items = new PlayerItems();
        items.Add("core", 1);
        var session = new PowerArmorSession(_ => true, key => key == "core", items);
        var frame = session.Frame("ref1", "T-45");
        session.InsertCore(frame, "core", 1, items);
        frame.CoreCharge = 0.01;
        Assert.Equal(PowerArmorRefusal.None, session.Enter(frame));
        var hud = new PowerArmorHudModel();
        var cues = new List<string>();
        hud.SoundRequested += cues.Add;
        hud.Sync(session);
        hud.Tick(PowerArmorHudModel.WarnRepeatSeconds - 5e-10);
        hud.Tick(0.016);
        Assert.Equal(2, cues.Count);

        Assert.Equal(0.0, CompassModel.Normalize360(double.NaN));
        Assert.Equal("N", CompassModel.Cardinal(double.NaN));
        var targets = new[] { new CompassTarget("loc1", 10.0, 20.0, CompassMarkerKind.Location), new CompassTarget("loc2", double.NaN, 5.0, CompassMarkerKind.Location) };
        Assert.Equal("loc1", Assert.Single(CompassMarkerProjection.Project(0.0, 0.0, targets, 100.0)).Id);

        var limit = new VoiceLimit(1);
        limit.Release();
        Assert.True(limit.TryTake());
        Assert.False(limit.TryTake());

        var nanLocate = SurfaceGrid.Locate(double.NaN, 0.0);
        Assert.Equal(int.MinValue, nanLocate.GridX);
        Assert.Equal(int.MinValue, nanLocate.GridY);
        var hugeLocate = SurfaceGrid.Locate(1e30, 0.0);
        Assert.Equal(int.MinValue, hugeLocate.GridX);
        var nanSpot = new SurfaceGrid.Spot(0, 0, double.NaN, double.PositiveInfinity);
        Assert.Equal(0, SurfaceGrid.Nearest(nanSpot));
        var heights = new float[SurfaceGrid.Vertices * SurfaceGrid.Vertices];
        heights[0] = 42.5f;
        Assert.Equal(42.5, SurfaceGrid.HeightAt(heights, nanSpot), 4);
    }

    [Fact]
    public void InteractionPickCarryAlphaSceneChoiceAndOmodMathGuardNaN()
    {
        Assert.Equal("near", InteractionPickPolicy.SelectBest([
            new PickHit<string>("nan", PickTier.Interactable, true, double.NaN),
            new PickHit<string>("far", PickTier.Interactable, true, 3.0),
            new PickHit<string>("near", PickTier.Interactable, true, 1.2),
        ]));

        var exchange = new SceneChoiceExchange<string>();
        exchange.MarkPicked();
        exchange.Enqueue("line-2");
        exchange.ApplyOutcome(false, true, double.NaN, false);
        Assert.False(exchange.TryAdvance(double.NaN, false, out _, out _));
        Assert.True(exchange.TryAdvance(SceneChoiceRules.MissingAudioMinSeconds, false, out string? next, out _));
        Assert.Equal("line-2", next);

        var rows = new[]
        {
            new OmodPropertyEntry((byte)OmodValueType.Float, 1, WeaponProperty.AttackDamage, BitConverter.SingleToUInt32Bits(float.NaN), 0, 0f, null),
            new OmodPropertyEntry((byte)OmodValueType.Float, 2, WeaponProperty.AttackDamage, BitConverter.SingleToUInt32Bits(5f), 0, 0f, null),
        };
        Assert.Equal(25.0, ObjectModMath.Fold(20.0, rows, WeaponProperty.AttackDamage), 6);
    }
}
