using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class VatsCameraTests
{
    private const string Root = "000001:a.esm";
    private const string Child = "000002:a.esm";
    private const string Shoot = "000010:a.esm";

    private static FakeRecordReader CameraReader()
    {
        var reader = new FakeRecordReader();
        var root = reader.Add(Root, "CPTH");
        root.Rows = [];
        var child = reader.Add(Child, "CPTH");
        child.Rows = [];
        child.Scalars["CPTH\\Parent"] = Root;
        child.Scalars["CPTH\\Flags"] = RecordFieldSchemaEx.ValueOf("CPTH", "CPTH\\Flags", "Dynamic Camera Times")!.Value.ToString();
        child.Links["SNAM"] = [Shoot, "000099:a.esm"];
        var shot = reader.Add(Shoot, "CAMS");
        shot.Rows = [];
        shot.Scalars["CAMS\\Action"] = "1";
        shot.Scalars["CAMS\\Target"] = "2";
        shot.Scalars["CAMS\\Flags"] = RecordFieldSchemaEx.ValueOf("CAMS", "CAMS\\Flags", "First Person Camera")!.Value.ToString();
        shot.Scalars["CAMS\\GlobalTimeMultiplier"] = "0.25";
        shot.Scalars["CAMS\\MaxTime"] = "1.5";
        return reader;
    }

    private static readonly RecordCondition Fails = Condition("GetRandomPercent", 0, -1);

    private static RecordCondition Condition(string function, byte flags, float value, int param1 = 0, int param2 = 0, uint runOn = 0) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), ConditionFunctions.Id(function)!.Value, 0, param1, param2, runOn, 0, 0, null, null),
            null, null, null, null);

    private static CameraShot Shot(params RecordCondition[] conditions) =>
        new(Shoot, null, null, CameraShotAction.Shoot, CameraShotObject.Attacker, CameraShotObject.Target, false, false, false, 1, 1, 1, 1, 0, 0, conditions);

    private static CameraPath Path(string key, string? parent, string? previous, params CameraShot[] shots) =>
        new(key, parent, previous, false, false, false, shots, []);

    private static string? Selected(params CameraPath[] paths) =>
        VatsCameraPaths.Select(paths, rows => !rows.Contains(Fails), _ => 0)?.Key;

    [Fact]
    public void TheDeepestPassingPathWinsInSiblingOrder()
    {
        Assert.Equal("second", Selected(
            Path("root", null, null, Shot()),
            Path("second", "root", "first", Shot()),
            Path("first", "root", null, Shot(Fails))));
        Assert.Equal("first", Selected(
            Path("root", null, null, Shot()),
            Path("second", "root", "first", Shot()),
            Path("first", "root", null, Shot())));
        Assert.Equal("root", Selected(
            Path("root", null, null, Shot()),
            Path("first", "root", null, Shot(Fails))));
    }

    [Fact]
    public void APathWithoutShotsCountsOnlyWhenItsFlagAllowsNoCamera()
    {
        Assert.Equal("later", Selected(Path("empty", null, null), Path("later", null, "empty", Shot())));
        Assert.Equal("empty", Selected(
            new CameraPath("empty", null, null, false, false, true, [], []),
            Path("later", null, "empty", Shot())));
        Assert.Null(Selected(new CameraPath("gated", null, null, false, false, false, [Shot()], [Fails])));
    }

    private const byte Equal = 0;
    private const byte Greater = 2 << 5;

    private static bool Passes(VatsCameraFacts facts, List<string> unsupported, params RecordCondition[] rows) =>
        VatsCameraConditions.Passes(rows, facts, (_, name, _) => VatsCameraConditions.Area(name, angle => angle, _ => null), _ => null, unsupported.Add);

    [Fact]
    public void VatsValuesComeFromTheAttackAndAnUnknownOneFailsTheCondition()
    {
        var unsupported = new List<string>();
        var facts = new VatsCameraFacts { Fatal = true, Distance = 500 };

        Assert.True(Passes(facts, unsupported,
            Condition("GetVATSValue", Equal, 1, param1: 11),
            Condition("GetVATSValue", Greater, 400, param1: 4)));
        Assert.False(Passes(facts, unsupported, Condition("GetVATSValue", Equal, 1, param1: 8)));
        Assert.Empty(unsupported);
        Assert.False(Passes(facts, unsupported, Condition("GetVATSValue", Equal, 1, param1: 6)));
        Assert.Equal(["GetVATSValue 6"], unsupported);
    }

    [Fact]
    public void AreaConditionsProbeTheNamedDirection()
    {
        var unsupported = new List<string>();

        Assert.True(Passes(new VatsCameraFacts(), unsupported, Condition("GetVATSBackLeftAreaFree", Equal, 225)));
        Assert.True(Passes(new VatsCameraFacts(), unsupported, Condition("GetVATSRightMinusLeftAreaFree", Equal, -180)));
        Assert.False(Passes(new VatsCameraFacts(), unsupported, Condition("GetVATSFrontTargetVisible", Greater, 0)));
        Assert.Equal(226, VatsCameraConditions.AreaReach([Path("p", null, null, Shot(Condition("GetVATSBackLeftAreaFree", Greater, 225)))]));
    }

    private static CameraShot Timed(CameraShotAction action, double maxTime = 0) =>
        new("shot", null, null, action, CameraShotObject.Attacker, CameraShotObject.Target, false, false, false, 1, 1, 1, maxTime, 0, 0, []);

    private static readonly VatsShotTimings Timings = new(0.5, 1, 0, 1, 0, 0.25);

    [Fact]
    public void AShootShotGivesWayToTheHitShotOnlyOnceTheShotIsFired()
    {
        var timeline = new VatsShotTimeline([Timed(CameraShotAction.Shoot), Timed(CameraShotAction.Hit)], false, Timings, new VatsShotAction(false, true, 1));

        timeline.Advance(0.5);
        Assert.Equal(0, timeline.ShotSeconds);
        timeline.Advance(2);
        Assert.Equal(CameraShotAction.Shoot, timeline.Shot!.Action);
        timeline.Fired();
        timeline.Advance(0.25);
        Assert.Equal(CameraShotAction.Hit, timeline.Shot!.Action);
        Assert.False(timeline.Retired);
        timeline.Advance(1);
        Assert.True(timeline.Retired);
    }

    [Fact]
    public void DynamicTimingDelaysTheShotCutsByTheNextShotAndSkipsFlyShots()
    {
        var timeline = new VatsShotTimeline(
            [Timed(CameraShotAction.Shoot, 0.5), Timed(CameraShotAction.Fly), Timed(CameraShotAction.Hit, -0.5)],
            true, Timings with { CommandIntro = 0 }, new VatsShotAction(false, true, 1));

        timeline.Advance(0.75);
        Assert.False(timeline.MayFire);
        Assert.Equal(CameraShotAction.Shoot, timeline.Shot!.Action);
        timeline.Advance(0.25);
        Assert.Equal(CameraShotAction.Hit, timeline.Shot!.Action);
        timeline.Advance(0.5);
        Assert.True(timeline.MayFire);
        timeline.Advance(0.75);
        Assert.True(timeline.Retired);
    }

    [Fact]
    public void AShotThatSlowsThePlayerGivesTheAttackLonger()
    {
        var shot = Timed(CameraShotAction.Hit) with { PlayerTimeMultiplier = 0.5 };
        var timeline = new VatsShotTimeline([shot], true, Timings with { CommandIntro = 0 }, new VatsShotAction(false, true, 1));

        timeline.Advance(2);
        Assert.False(timeline.Retired);
        timeline.Advance(0.25);
        Assert.True(timeline.Retired);
    }

    [Fact]
    public void CameraPathsAndTheirShotsAreReadFromTheRecords()
    {
        var paths = CameraRecords.ReadPaths(CameraReader());

        var child = paths.Single(path => path.Key == Child);
        Assert.Equal(Root, child.Parent);
        Assert.True(child.DynamicTiming);
        Assert.False(child.RandomChildren);
        var shot = Assert.Single(child.Shots);
        Assert.Equal(CameraShotAction.Fly, shot.Action);
        Assert.Equal(CameraShotObject.Target, shot.Target);
        Assert.True(shot.FirstPerson);
        Assert.False(shot.RotationFollowsTarget);
        Assert.Equal(0.25, shot.GlobalTimeMultiplier);
        Assert.Equal(1.5, shot.MaxTime);
        Assert.Empty(paths.Single(path => path.Key == Root).Shots);
    }
}
}
