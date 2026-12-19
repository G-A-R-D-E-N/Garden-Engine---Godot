using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavCoverNodesTests
{
    private static readonly NavCoverSettings Settings = new(0.25f, 0.45f, 30f, 4f, 2f, float.NaN);

    [Fact]
    public void CoverSettingsReadEveryValueFromGmstRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000001:Fallout4.esm", "GMST", NavCoverSettings.MinFacingDotSetting).Scalars[GmstSettings.FloatPath] = "0.25";
        reader.Add("00000002:Fallout4.esm", "GMST", NavCoverSettings.StandOffSetting).Scalars[GmstSettings.FloatPath] = "0.45";
        reader.Add("00000003:Fallout4.esm", "GMST", NavCoverSettings.MaxSearchSetting).Scalars[GmstSettings.FloatPath] = "30";
        reader.Add("00000004:Fallout4.esm", "GMST", NavCoverSettings.HighBonusSetting).Scalars[GmstSettings.FloatPath] = "4";
        reader.Add("00000005:Fallout4.esm", "GMST", NavCoverSettings.LedgeBonusSetting).Scalars[GmstSettings.FloatPath] = "2";
        reader.Add("00000006:Fallout4.esm", "GMST", NavCoverSettings.ReservedPenaltySetting).Scalars[GmstSettings.FloatPath] = "7";

        Assert.Equal(Settings with { ReservedPenaltyMeters = 7f }, NavCoverSettings.Read(reader));
    }

    [Fact]
    public void CoverSettingsLeaveReservedPenaltyUnsetWhenGmstRecordIsMissing()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000001:Fallout4.esm", "GMST", NavCoverSettings.MinFacingDotSetting).Scalars[GmstSettings.FloatPath] = "0.25";
        reader.Add("00000002:Fallout4.esm", "GMST", NavCoverSettings.StandOffSetting).Scalars[GmstSettings.FloatPath] = "0.45";
        reader.Add("00000003:Fallout4.esm", "GMST", NavCoverSettings.MaxSearchSetting).Scalars[GmstSettings.FloatPath] = "30";
        reader.Add("00000004:Fallout4.esm", "GMST", NavCoverSettings.HighBonusSetting).Scalars[GmstSettings.FloatPath] = "4";
        reader.Add("00000005:Fallout4.esm", "GMST", NavCoverSettings.LedgeBonusSetting).Scalars[GmstSettings.FloatPath] = "2";

        var read = NavCoverSettings.Read(reader);
        Assert.NotNull(read);
        Assert.True(float.IsNaN(read.GetValueOrDefault().ReservedPenaltyMeters));
    }

    [Fact]
    public void CoverSettingsAreUnavailableWhenAGmstRecordIsMissing()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000001:Fallout4.esm", "GMST", NavCoverSettings.MinFacingDotSetting).Scalars[GmstSettings.FloatPath] = "0.25";

        Assert.Null(NavCoverSettings.Read(reader));
    }

    private static NavCoverNode Cover(string navmesh, int triangle, float ax, float ay, float az, float bx, float by, float bz, byte flags) =>
        new(navmesh, triangle, new NavCoverEdge(ax, ay, az, bx, by, bz), flags, NavCoverRules.HeightOf(flags));

    private static NavCoverNode FacingThreat(byte flags = 0) =>
        Cover("00000001", 3, -2f, 0f, 0f, 2f, 0f, 0f, flags);

    [Fact]
    public void HeightOfDecodesLedgeAndHighFlags()
    {
        Assert.Equal(CoverHeight.Ledge, NavCoverRules.HeightOf(NavCoverNode.LedgeFlag));
        Assert.Equal(CoverHeight.High, NavCoverRules.HeightOf(NavCoverNode.HighFlag));
        Assert.Equal(CoverHeight.Low, NavCoverRules.HeightOf(0));
        Assert.Equal(CoverHeight.Ledge, NavCoverRules.HeightOf(0x01 | 0x04));
    }

    [Fact]
    public void FacingDotIsHighWhenEdgeFacesThreatAndLowWhenParallel()
    {
        var cover = FacingThreat();
        Assert.Equal(1f, NavCoverRules.FacingDot(cover, 0f, -10f), 3);
        Assert.True(NavCoverRules.FacingDot(cover, 100f, -10f) < Settings.MinFacingDot);
        Assert.Equal(0f, NavCoverRules.FacingDot(cover, float.NaN, 0f));
        Assert.Equal(0f, NavCoverRules.FacingDot(Cover("n", 0, 1f, 0f, 1f, 1f, 0f, 1f, 0), 0f, -10f));
    }

    private static NavCoverQuery Query(float selfX = 0f, float selfY = 0f, float selfZ = 0f, float threatX = 0f, float threatZ = -10f, NavCoverSettings? settings = null) =>
        new(new NavCoverPoint(selfX, selfY, selfZ), new NavCoverThreat(threatX, threatZ), settings ?? NavCoverSettings.Default);

    private static float Score(NavCoverNode cover, bool reserved = false, NavCoverSettings? settings = null, NavCoverQuery? query = null) =>
        NavCoverRules.Score(cover, new NavCoverScoreInput(query ?? Query(settings: settings), reserved));

    [Fact]
    public void ScorePrefersHighCoverAndPenalizesReservedAndFarCovers()
    {
        var lowNear = Cover("m", 0, -2f, 0f, 5f, 2f, 0f, 5f, 0);
        var highFar = Cover("m", 1, -2f, 0f, 9f, 2f, 0f, 9f, NavCoverNode.HighFlag);
        Assert.True(Score(highFar) < Score(lowNear) + NavCoverRules.HighBonusMeters);
        Assert.Equal(float.PositiveInfinity, Score(lowNear, reserved: true));
        var reservedPenalty = NavCoverSettings.Default with { ReservedPenaltyMeters = 7f };
        Assert.Equal(Score(lowNear, settings: reservedPenalty) + 7f, Score(lowNear, reserved: true, settings: reservedPenalty));
        Assert.Equal(float.PositiveInfinity, Score(lowNear, reserved: true, settings: NavCoverSettings.Default with { ReservedPenaltyMeters = float.MaxValue }));
        Assert.Equal(float.PositiveInfinity, Score(lowNear, reserved: true, settings: NavCoverSettings.Default with { ReservedPenaltyMeters = -1f }));
        Assert.Equal(NavCoverRules.DefaultMaxSearchMeters, NavCoverRules.EffectiveMaxSearchMeters(-1f));
        Assert.Equal(NavCoverRules.DefaultMaxSearchMeters, NavCoverRules.EffectiveMaxSearchMeters(0f));
        Assert.Equal(NavCoverRules.DefaultMaxSearchMeters, NavCoverRules.EffectiveMaxSearchMeters(float.NaN));
        var tight = NavCoverSettings.Default with { MaxSearchMeters = 1f };
        Assert.Equal(float.PositiveInfinity, Score(lowNear, settings: tight));
        Assert.Equal(float.PositiveInfinity, Score(lowNear, query: Query(selfX: float.NaN)));
    }

    [Fact]
    public void BestRejectsPoorlyFacingAndOutOfRangeCovers()
    {
        var parallel = Cover("m", 0, 0f, 0f, -5f, 0f, 0f, 5f, 0);
        var facing = FacingThreat();
        Assert.Null(NavCoverRules.Best(new[] { parallel }, Query()));
        Assert.Equal(facing, NavCoverRules.Best(new[] { parallel, facing }, Query()));
        Assert.Null(NavCoverRules.Best(Array.Empty<NavCoverNode>(), Query()));
    }

    [Fact]
    public void StandPositionIsBehindEdgeAwayFromThreat()
    {
        var cover = FacingThreat();
        var (x, y, z) = cover.StandPosition(0f, -10f, 0.45f);
        Assert.Equal(0f, x, 3);
        Assert.Equal(0f, y, 3);
        Assert.Equal(0.45f, z, 3);
        Assert.Equal(-0.45f, cover.StandPosition(0f, 10f, 0.45f).Z, 3);
    }

    [Fact]
    public void ReservationsPreventStackingAndAllowHolderReReserve()
    {
        var res = new NavCoverReservations();
        var cover = FacingThreat();
        Assert.True(res.TryReserve("actor-a", cover));
        Assert.False(res.TryReserve("actor-b", cover));
        Assert.True(res.IsReservedByOther("actor-b", cover));
        Assert.False(res.IsReservedByOther("actor-a", cover));
        Assert.True(res.TryReserve("actor-a", cover));
        res.Release("actor-a");
        Assert.True(res.TryReserve("actor-b", cover));
        Assert.False(res.TryReserve("", cover));
    }

    [Fact]
    public void ParseTailReadsCoverRowsAndTriangleEdgeMap()
    {
        float[] verts = [0f, 0f, 0f, 2f, 0f, 0f, 0f, 0f, 5f, 2f, 0f, 5f];
        var tail = new List<byte>();
        void U16(int value) => tail.AddRange(BitConverter.GetBytes((ushort)value));
        tail.AddRange(BitConverter.GetBytes(2u));
        U16(0); U16(1); tail.AddRange([NavCoverNode.HighFlag, 0, 0, 0]);
        U16(2); U16(3); tail.AddRange([NavCoverNode.LedgeFlag, 0, 0, 0]);
        tail.AddRange(BitConverter.GetBytes(2u));
        U16((7 * 4) + 2); U16(1);
        U16(9 * 4); U16(99);

        var single = Assert.Single(NavCoverRules.ParseTail("00000001", tail.ToArray(), verts));
        Assert.Equal(7, single.Triangle);
        Assert.Equal((0f, 0f, 5f), (single.Ax, single.Ay, single.Az));
        Assert.Equal((2f, 0f, 5f), (single.Bx, single.By, single.Bz));
        Assert.Equal(CoverHeight.Ledge, single.Height);
        Assert.Empty(NavCoverRules.ParseTail("n", Array.Empty<byte>(), verts));
        Assert.Empty(NavCoverRules.ParseTail("n", tail.ToArray().AsSpan(0, 19), verts));
        Assert.Empty(NavCoverRules.ParseTail("n", tail.ToArray(), Array.Empty<float>()));
    }

    [Fact]
    public void NavCoverMetaRoundTripsBuilderPayloadAndRejectsMalformed()
    {
        var parsed = NavCoverMeta.Parse("00000001|3|-2.000,0.000,0.000|2.000,0.000,0.000|4");
        Assert.NotNull(parsed);
        Assert.Equal(FacingThreat(NavCoverNode.HighFlag), parsed.GetValueOrDefault());
        Assert.Null(NavCoverMeta.Parse(null));
        Assert.Null(NavCoverMeta.Parse(""));
        Assert.Null(NavCoverMeta.Parse("only|three|parts"));
        Assert.Null(NavCoverMeta.Parse("n|3|NaN,0,0|2,0,0|0"));
        Assert.Null(NavCoverMeta.Parse("n|3|-2,0,0|2,0,0|999"));
    }

    [Fact]
    public void ToDataScalesCoverEndpointsIntoMetres()
    {
        var cover = FacingThreat(NavCoverNode.HighFlag);
        var view = new PlainNavView("k", MetresPerUnit: 1f, Vertices: [0f, 0f, 0f], Triangles: [0, 0, 0],
            TriangleClass: [], Links: [], Doors: [], CoverNodes: [cover]);
        var data = NavWalkImport.ToData(view);
        var scaled = Assert.Single(data.CoverNodes!);
        float s = WorldScale.Fo4ToGodot;
        Assert.Equal(cover.Ax * s, scaled.Ax, 4);
        Assert.Equal(cover.Bz * s, scaled.Bz, 4);
        Assert.Equal(CoverHeight.High, scaled.Height);
    }

    private static readonly CombatTunables CoverBrainTunables = new(new CombatAttackTunables(2f, 5f, 1.5f), new CombatTimingTunables(3f, 10f, 2f), new CombatFleeTunables(0.15f, 20f, 20f), new CombatCoverTunables(4f));

    [Fact]
    public void ACoverSeekWindowKeepsAnInRangeThreatUnderFireWhileMovingToCover()
    {
        var brain = new NpcCombatBrain(CoverBrainTunables);
        var victim = new PlayerVitals(100, 100, 100, 100);
        brain.SeekCover();
        var sense = new CombatSense("player", true, true, true, 1f, 1f, CoverAvailable: true);

        var step = brain.Step(0.1f, sense, new PlayerVitalsTarget(victim));

        Assert.True(step.SeekCover);
        Assert.True(step.Hit);
        Assert.Equal(CombatPhase.Attack, step.Phase);
        Assert.Equal(95, victim.Health);
        var expired = brain.Step(10f, sense, new PlayerVitalsTarget(victim));
        Assert.False(expired.SeekCover);
        Assert.True(expired.Hit);
    }

    [Fact]
    public void WithoutACoverWindowOrCoverAvailableABrainNeverSeeksCover()
    {
        var brain = new NpcCombatBrain(CoverBrainTunables);
        brain.SeekCover();
        var noCover = brain.Step(0.1f, new CombatSense("player", true, true, true, 1f, 1f, CoverAvailable: false), new PlayerVitalsTarget(new PlayerVitals(100, 100, 100, 100)));
        Assert.False(noCover.SeekCover);
        Assert.True(noCover.Hit);

        var brain2 = new NpcCombatBrain(CoverBrainTunables);
        var noWindow = brain2.Step(0.1f, new CombatSense("player", true, true, true, 1f, 1f, CoverAvailable: true), new PlayerVitalsTarget(new PlayerVitals(100, 100, 100, 100)));
        Assert.False(noWindow.SeekCover);
        Assert.True(noWindow.Hit);

        brain2.SeekCover(-1f);
        brain2.SeekCover(float.NaN);
        Assert.True(brain2.Step(0.1f, new CombatSense("player", true, true, true, 1f, 1f, CoverAvailable: true), new PlayerVitalsTarget(new PlayerVitals(100, 100, 100, 100))).SeekCover);
    }
}
