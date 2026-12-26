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
    public void CoverSettingsReadTheCombatCoverGameSettings()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000001:Fallout4.esm", "GMST", NavCoverSettings.MaxSearchSetting).Scalars[GmstSettings.FloatPath] = "700";
        reader.Add("00000002:Fallout4.esm", "GMST", NavCoverSettings.ReservationRadiusSetting).Scalars[GmstSettings.FloatPath] = "140";
        reader.Add("00000003:Fallout4.esm", "GMST", NavCoverSettings.FailedDelayMinSetting).Scalars[GmstSettings.FloatPath] = "1";
        reader.Add("00000004:Fallout4.esm", "GMST", NavCoverSettings.FailedDelayMaxSetting).Scalars[GmstSettings.FloatPath] = "3";

        var read = NavCoverSettings.From(reader);

        Assert.Equal(700f / WorldScale.Fo4UnitsPerMeter, read.MaxSearchMeters);
        Assert.Equal(140f / WorldScale.Fo4UnitsPerMeter, read.ReservationRadiusMeters);
        Assert.Equal(2f, read.FailedDelaySeconds(0.5f));
    }

    [Fact]
    public void CoverSettingsAreUnavailableWhenAGameSettingIsMissing()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000001:Fallout4.esm", "GMST", NavCoverSettings.MaxSearchSetting).Scalars[GmstSettings.FloatPath] = "700";

        Assert.Null(NavCoverSettings.Read(reader));
    }

    [Fact]
    public void ASpotWithinTheReservationRadiusOfAnotherActorIsTaken()
    {
        var res = new NavCoverReservations();
        var held = Cover("00000001", 1, 0f, 0f, 0f, 1f, 0f, 0f, 0);
        var near = Cover("00000001", 2, 1f, 0f, 0f, 2f, 0f, 0f, 0);
        Assert.True(res.TryReserve("actor-a", held));

        Assert.True(res.IsReservedByOther("actor-b", near, 2f));
        Assert.False(res.IsReservedByOther("actor-b", near, 0.5f));
        Assert.False(res.IsReservedByOther("actor-a", near, 2f));
        Assert.False(res.TryReserve("actor-b", near, 2f));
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

    // Detects: the Radicle cover read changing which cover nodes a navmesh yields compared with the old hand-written NVNM tail parse.
    [Fact]
    public void RadicleCoverTableYieldsTheSameNodesAsTheLegacyTailParse()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".esm");
        try
        {
            File.WriteAllBytes(path, CoverPlugin());
            using var env = Radicle.Interop.RadicleEnvironment.Load(new[] { path });
            var record = env.Winner(new Radicle.Interop.FormKey(Path.GetFileName(path), 0x800))!.Value;
            var geom = env.Navmesh(record)!;
            var flat = geom.Vertices.SelectMany(p => new[] { p.X, p.Z, -p.Y }).ToArray();

            var legacy = LegacyParseTail("00000800", geom.OpaqueTail, flat);
            var native = NavCoverRules.FromCovers("00000800", env.NavmeshCovers(record)!, flat);

            Assert.Equal(2, legacy.Length);
            Assert.Equal(legacy, native);
            Assert.Equal(7, native[0].Triangle);
            Assert.Equal((0f, 0f, -5f), (native[0].Ax, native[0].Ay, native[0].Az));
            Assert.Equal(CoverHeight.Ledge, native[0].Height);
            Assert.Equal(3, native[1].Triangle);
            Assert.Equal(CoverHeight.High, native[1].Height);
            Assert.Empty(NavCoverRules.FromCovers("n", env.NavmeshCovers(record)!, Array.Empty<float>()));
        }
        finally { File.Delete(path); }
    }

    // Detects: a navmesh with a malformed NVNM silently yielding covers instead of throwing so the caller can drop them and warn.
    [Fact]
    public void RadicleCoverReadThrowsOnAMalformedNavmeshBody()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".esm");
        try
        {
            var body = CoverBody();
            File.WriteAllBytes(path, CoverPlugin(body.AsSpan(0, body.Length - 30).ToArray()));
            using var env = Radicle.Interop.RadicleEnvironment.Load(new[] { path });
            var record = env.Winner(new Radicle.Interop.FormKey(Path.GetFileName(path), 0x800))!.Value;
            Assert.ThrowsAny<Radicle.Interop.RadicleException>(() => env.NavmeshCovers(record));
        }
        finally { File.Delete(path); }
    }

    private static NavCoverNode[] LegacyParseTail(string navmesh, ReadOnlySpan<byte> tail, ReadOnlySpan<float> vertices)
    {
        static bool Table(ref ReadOnlySpan<byte> t, int stride, out ReadOnlySpan<byte> rows)
        {
            rows = default;
            if (t.Length < 4) return false;
            uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(t);
            if (count > (uint)((t.Length - 4) / stride)) return false;
            rows = t.Slice(4, (int)count * stride);
            t = t[(4 + rows.Length)..];
            return true;
        }
        if (!Table(ref tail, 8, out var covers) || !Table(ref tail, 4, out var map)) return [];
        var nodes = new List<NavCoverNode>();
        for (int i = 0; i < map.Length; i += 4)
        {
            int triangle = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(map[i..]) >> 2;
            int cover = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(map[(i + 2)..]) * 8;
            if (cover >= covers.Length) continue;
            int a = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(covers[cover..]);
            int b = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(covers[(cover + 2)..]);
            if (a == b || a * 3 + 2 >= vertices.Length || b * 3 + 2 >= vertices.Length) continue;
            byte flags = covers[cover + 4];
            var edge = new NavCoverEdge(vertices[a * 3], vertices[a * 3 + 1], vertices[a * 3 + 2], vertices[b * 3], vertices[b * 3 + 1], vertices[b * 3 + 2]);
            nodes.Add(new NavCoverNode(navmesh, triangle, edge, flags, NavCoverRules.HeightOf(flags)));
        }
        return nodes.ToArray();
    }

    private static byte[] CoverBody()
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(15u); w.Write(0x12345678u); w.Write(0u); w.Write(0x811u);
        w.Write(4u);
        foreach (var v in new float[] { 0, 0, 0, 2, 0, 0, 0, 5, 0, 2, 5, 0 }) w.Write(v);
        w.Write(2u);
        foreach (var t in new ushort[][] { [0, 1, 2], [1, 3, 2] })
        {
            foreach (var v in t) w.Write(v);
            w.Write((short)-1); w.Write((short)-1); w.Write((short)-1);
            w.Write(1f); w.Write((byte)0); w.Write(0u);
        }
        w.Write(0u);
        w.Write(0u);
        w.Write(4u);
        void Cover(ushort a, ushort b, byte flags) { w.Write(a); w.Write(b); w.Write(flags); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); }
        Cover(0, 1, NavCoverNode.HighFlag);
        Cover(2, 3, NavCoverNode.LedgeFlag);
        Cover(1, 1, 1);
        Cover(0, 9, 1);
        w.Write(5u);
        foreach (var (key, cover) in new (int, int)[] { (7 * 4 + 2, 1), (9 * 4, 99), (3 * 4, 0), (5 * 4 + 1, 2), (6 * 4, 3) })
        {
            w.Write((ushort)key); w.Write((ushort)cover);
        }
        w.Write(0u);
        w.Write(new byte[36]);
        return stream.ToArray();
    }

    private static byte[] CoverPlugin(byte[]? body = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Record(string signature, uint id, byte[] payload, uint flags = 0)
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes(signature));
            writer.Write((uint)payload.Length);
            writer.Write(flags);
            writer.Write(id);
            writer.Write(0u);
            writer.Write((ushort)131);
            writer.Write((ushort)0);
            writer.Write(payload);
        }
        byte[] Sub(string signature, byte[] data) => System.Text.Encoding.ASCII.GetBytes(signature)
            .Concat(BitConverter.GetBytes((ushort)data.Length)).Concat(data).ToArray();
        Record("TES4", 0, Sub("HEDR", BitConverter.GetBytes(1f).Concat(BitConverter.GetBytes(0u)).Concat(BitConverter.GetBytes(0x900u)).ToArray()), 1);
        var navm = new MemoryStream();
        using (var inner = new BinaryWriter(navm, System.Text.Encoding.ASCII, true))
        {
            var sub = Sub("NVNM", body ?? CoverBody());
            inner.Write(System.Text.Encoding.ASCII.GetBytes("NAVM"));
            inner.Write((uint)sub.Length);
            inner.Write(0u);
            inner.Write(0x800u);
            inner.Write(0u);
            inner.Write((ushort)131);
            inner.Write((ushort)0);
            inner.Write(sub);
        }
        writer.Write(System.Text.Encoding.ASCII.GetBytes("GRUP"));
        writer.Write((uint)(24 + navm.Length));
        writer.Write(System.Text.Encoding.ASCII.GetBytes("NAVM"));
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(navm.ToArray());
        return stream.ToArray();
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
