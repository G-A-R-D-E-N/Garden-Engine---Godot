using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;
using TextureSetInfo = Radicle.Interop.TextureSetInfo;

namespace OpenCw.Ui.Tests
{
[Collection("EngineSettingSource")]
public class DecalTests
{
    const string Txst = "000A01:Test.esm";
    const string Ipct = "000A02:Test.esm";

    static DecalSpec Spec(DecalKind kind = DecalKind.Impact, float width = 10f, float height = 20f, string? diffuse = "effects\\bullet.dds") =>
        new(Txst, diffuse, null, null, kind, width, height, 2f, 0f, 0f, 0u, null, null);

    static FakeRecordReader Feed()
    {
        var reader = new FakeRecordReader();
        var txst = reader.Add(Txst, "TXST", "BulletHoleDecal");
        txst.Scalars["TXST\\MinWidth"] = "12";
        txst.Scalars["TXST\\MinHeight"] = "18";
        var ipct = reader.Add(Ipct, "IPCT", "BulletHoleImpact");
        ipct.Scalars["IPCT\\TextureSet"] = Txst;
        ipct.Scalars["IPCT\\MinWidth"] = "4";
        ipct.Scalars["IPCT\\MaxWidth"] = "16";
        ipct.Scalars["IPCT\\MinHeight"] = "6";
        ipct.Scalars["IPCT\\MaxHeight"] = "24";
        ipct.Scalars["IPCT\\Depth"] = "32";
        ipct.Scalars["IPCT\\DecalColorRed"] = "255";
        ipct.Scalars["IPCT\\DecalColorGreen"] = "51";
        ipct.Scalars["IPCT\\DecalColorBlue"] = "0";
        return reader;
    }

    static TextureSetInfo Set() =>
        new(["effects\\bullet.dds", "effects\\bullet_n.dds"], null, 0, new float[] { 12f, 0f, 18f });

    [Theory]
    [InlineData(0f, 1f, 0f, 0f)]
    [InlineData(0f, -1f, 0f, 1.3f)]
    [InlineData(1f, 0f, 0f, 0f)]
    [InlineData(0f, 0f, -1f, 2.5f)]
    [InlineData(0.6f, 0.8f, 0f, 4f)]
    public void DecalAxesProjectIntoTheSurface(float nx, float ny, float nz, float turn)
    {
        var (x, y, z) = DecalProjection.Axes((nx, ny, nz), turn);

        AssertNear((nx, ny, nz), y);
        Assert.Equal(1f, Dot(x, x), 4);
        Assert.Equal(1f, Dot(z, z), 4);
        Assert.Equal(0f, Dot(x, y), 4);
        Assert.Equal(0f, Dot(z, y), 4);
        AssertNear(z, (x.Y * y.Z - x.Z * y.Y, x.Z * y.X - x.X * y.Z, x.X * y.Y - x.Y * y.X));
    }

    [Fact]
    public void DecalTurnRotatesTheFootprintAboutTheNormal()
    {
        var still = DecalProjection.Axes((0f, 1f, 0f), 0f);
        var quarter = DecalProjection.Axes((0f, 1f, 0f), DecalProjection.Turn(0.25f));

        Assert.Equal(0f, Dot(still.X, quarter.X), 4);
        AssertNear(still.Y, quarter.Y);
    }

    [Fact]
    public void DecalSizeKeepsDepthOnTheProjectionAxis()
    {
        Assert.Equal((4f, 32f, 6f), DecalProjection.Size(4f, 6f, 32f));
        Assert.Equal((4f, 4f, 6f), DecalProjection.Size(4f, 6f, 0f));
    }

    static float Dot((float X, float Y, float Z) a, (float X, float Y, float Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    static void AssertNear((float X, float Y, float Z) expected, (float X, float Y, float Z) actual)
    {
        Assert.Equal(expected.X, actual.X, 4);
        Assert.Equal(expected.Y, actual.Y, 4);
        Assert.Equal(expected.Z, actual.Z, 4);
    }

    [Fact]
    public void TxstDecalArrayCarriesWidthAndHeightWithTexture()
    {
        var decals = new RecordDecals(Feed(), _ => Set());
        var spec = decals.ForStatic(Txst);
        Assert.NotNull(spec);
        Assert.Equal(12f, spec!.Width);
        Assert.Equal(18f, spec.Height);
        Assert.Equal("effects\\bullet.dds", spec.Diffuse);
        Assert.True(spec.HasSize);
        Assert.True(spec.HasTexture);
    }

    [Fact]
    public void TxstWithoutTextureOrSizeIsNotPlaceable()
    {
        var reader = Feed();
        var missing = new RecordDecals(new FakeRecordReader(), _ => Set());
        Assert.Null(missing.ForStatic(Txst));
        var pool = new DecalPool(new DecalPoolSettings(4, 0));
        Assert.Null(pool.Place(Spec(width: 0f), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.Null(pool.Place(Spec(diffuse: null), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.Equal(0, pool.Count);
    }

    [Fact]
    public void IpctLinksToTxstAndRangesOverrideStaticSize()
    {
        var decals = new RecordDecals(Feed(), _ => Set());
        var spec = decals.ForImpact(Ipct);
        Assert.NotNull(spec);
        Assert.Equal(DecalKind.Impact, spec!.Kind);
        Assert.NotNull(spec.Range);
        Assert.Equal((4f, 16f), (spec.Range!.Value.MinWidth, spec.Range.Value.MaxWidth));
        Assert.Equal((6f, 24f), (spec.Range.Value.MinHeight, spec.Range.Value.MaxHeight));
        Assert.Equal((10f, 15f, 32f), spec.SizeAt(0.5f));
        Assert.Equal((16f, 24f, 32f), spec.SizeAt(1f));
        Assert.Equal((1f, 0.2f, 0f), spec.Range.Value.MinColor);
        Assert.True(spec.HasSize);
    }

    [Fact]
    public void ColourOnlyImpactKeepsItsTintAndTheTextureSetSize()
    {
        var reader = Feed();
        foreach (var path in new[] { "IPCT\\MinWidth", "IPCT\\MaxWidth", "IPCT\\MinHeight", "IPCT\\MaxHeight", "IPCT\\Depth" })
            reader.Records[Ipct].Scalars.Remove(path);

        var spec = new RecordDecals(reader, _ => Set()).ForImpact(Ipct)!;

        Assert.Equal((1f, 0.2f, 0f), spec.Range!.Value.MinColor);
        Assert.Equal((12f, 18f, 0f), spec.SizeAt(0.5f));
    }

    [Fact]
    public void ImpactFlaggedWithoutDecalDataLeavesNoDecal()
    {
        var reader = Feed();
        reader.Records[Ipct].Scalars["IPCT\\Flags"] = "1";

        Assert.Null(new RecordDecals(reader, _ => Set()).ForImpact(Ipct));
    }

    [Fact]
    public void TextureSetColourAndDecalFlagsComeFromTheDecalBlock()
    {
        var reader = Feed();
        reader.Records[Txst].Scalars["TXST\\Flags"] = "1";
        reader.Records[Txst].Scalars["TXST\\DecalFlags"] = "8";
        reader.Records[Txst].Scalars["TXST\\DecalColorRed"] = "0";
        reader.Records[Txst].Scalars["TXST\\DecalColorGreen"] = "255";
        reader.Records[Txst].Scalars["TXST\\DecalColorBlue"] = "0";

        var spec = new RecordDecals(reader, _ => Set()).ForStatic(Txst)!;

        Assert.Equal(8u, spec.Flags);
        Assert.Equal((0f, 1f, 0f), spec.Color);
        Assert.False(spec.UsesSubImages);
    }

    [Fact]
    public void SubImagesCoverTheFourQuartersOfTheAtlas()
    {
        Assert.Equal((0, 0, 64, 32), DecalSpec.SubImageRegion(0, 128, 64));
        Assert.Equal((64, 0, 64, 32), DecalSpec.SubImageRegion(1, 128, 64));
        Assert.Equal((0, 32, 64, 32), DecalSpec.SubImageRegion(2, 128, 64));
        Assert.Equal((64, 32, 64, 32), DecalSpec.SubImageRegion(3, 128, 64));
        Assert.Equal((0, 0, 1, 1), DecalSpec.SubImageRegion(3, 1, 1));
    }

    [Fact]
    public void ImpactDecalsPreserveCallerKindAndRejectMissingOrWrongSignature()
    {
        var reader = Feed();
        reader.Add("000A03:Test.esm", "IPCT", "BloodSplatterImpact");
        reader.Records["000A03:Test.esm"].Scalars["IPCT\\TextureSet"] = Txst;
        reader.Add("000A04:Test.esm", "IPCT", "ExplosionScorchImpact");
        reader.Records["000A04:Test.esm"].Scalars["IPCT\\TextureSet"] = Txst;
        var decals = new RecordDecals(reader, _ => Set());
        Assert.Equal(DecalKind.Impact, decals.ForImpact("000A03:Test.esm")!.Kind);
        Assert.Equal(DecalKind.Blood, decals.ForImpact("000A03:Test.esm", DecalKind.Blood)!.Kind);
        Assert.Equal(DecalKind.Explosion, decals.ForImpact("000A04:Test.esm", DecalKind.Explosion)!.Kind);
        Assert.Null(decals.ForImpact("000A99:Test.esm"));
        Assert.Null(decals.ForImpact(Txst));
    }

    [Fact]
    public void PoolEvictsOldestDynamicDecalFifoAndKeepsStatic()
    {
        var pool = new DecalPool(new DecalPoolSettings(2, 0));
        var first = Spec();
        var second = Spec(width: 11f);
        var third = Spec(width: 12f);
        Assert.NotNull(pool.Place(first, (1f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.NotNull(pool.Place(second, (2f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.NotNull(pool.Place(third, (3f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.Equal(2, pool.Count);
        Assert.Equal(new float[] { 11f, 12f }, pool.Live.Select(p => p.Width).ToArray());
        var statik = Spec(DecalKind.Static, width: 30f);
        Assert.NotNull(pool.Place(statik, (9f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.Equal(3, pool.Count);
        pool.ClearDynamic();
        Assert.Single(pool.Live);
        Assert.True(pool.Live[0].Persistent);
        Assert.Equal(30f, pool.Live[0].Width);
    }

    [Fact]
    public void PoolNormalizesNormalAndRejectsNonFinitePlacement()
    {
        var pool = new DecalPool(new DecalPoolSettings(4, 0));
        var placed = pool.Place(Spec(), (1f, 2f, 3f), (0f, 3f, 4f), 0f, 0.5f);
        Assert.NotNull(placed);
        Assert.Equal((0f, 0.6f, 0.8f), placed!.Normal);
        Assert.Null(pool.Place(Spec(), (float.NaN, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.Null(pool.Place(Spec(), (0f, 0f, 0f), (0f, float.PositiveInfinity, 0f), 0f, 0.5f));
        var flat = pool.Place(Spec(), (0f, 0f, 0f), (0f, 0f, 0f), float.NaN, 2f);
        Assert.NotNull(flat);
        Assert.Equal((0f, 1f, 0f), flat!.Normal);
        Assert.Equal(0f, flat.YawRadians);
    }

    [Fact]
    public void PoolExpiresDynamicDecalsAndKeepsStatic()
    {
        var pool = new DecalPool(new DecalPoolSettings(4, 10));
        Assert.NotNull(pool.Place(Spec(), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        pool.Advance(9);
        Assert.Single(pool.Live);
        pool.Advance(1);
        Assert.Empty(pool.Live);
        Assert.NotNull(pool.Place(Spec(DecalKind.Static), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        pool.Advance(100);
        Assert.Single(pool.Live);
    }

    [Fact]
    public void PoolSettingsReadGameIniNamesWithSafeFallbacks()
    {
        var settings = DecalPoolSettings.Read(name => name switch
        {
            "uMaxDecals:Decals" => 3,
            "fDecalLifetime:Display" => 10,
            _ => null,
        });
        Assert.Equal(3, settings.Capacity);
        Assert.Equal(10d, settings.LifetimeSeconds);
        var fallback = new RecordDecals(new FakeRecordReader()).PoolSettings;
        Assert.Equal(256, fallback.Capacity);
        Assert.Equal(0d, fallback.LifetimeSeconds);
    }

    [Fact]
    public void PoolSettingsReadSupportedExeSettingsThroughRecordDecals()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name switch
        {
            "uMaxDecals:Decals" => (object)3L,
            "fDecalLifetime:Display" => 10d,
            _ => previous?.Invoke(name),
        };
        try
        {
            var settings = new RecordDecals(new FakeRecordReader()).PoolSettings;
            Assert.Equal(3, settings.Capacity);
            Assert.Equal(10d, settings.LifetimeSeconds);
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void DecalLimitsReadTheGameIniNamesAndGatePlacement()
    {
        var limits = DecalLimits.Read(name => name switch
        {
            "bDecals:Decals" => 1,
            "fDecalLOD0:Display" => 100,
            "iMaxDecalsPerFrame:Display" => 2,
            _ => null,
        });
        var budget = new DecalFrameBudget();
        Assert.False(budget.Take(limits, 101, 1));
        Assert.True(budget.Take(limits, 100, 1));
        Assert.True(budget.Take(limits, 0, 1));
        Assert.False(budget.Take(limits, 0, 1));
        Assert.True(budget.Take(limits, 0, 2));
        Assert.False(budget.Take(DecalLimits.Read(name => name == "bDecals:Decals" ? 0 : null), 0, 3));
        Assert.Equal(DecalLimits.Unlimited, DecalLimits.Read(_ => null));
    }

    private sealed class FakeTexture(bool alive = true)
    {
        public bool Alive { get; set; } = alive;
    }

    [Fact]
    public void TextureCacheEvictsDisposedEntryAndReloads()
    {
        int loads = 0;
        var cache = new DecalTextureCache<FakeTexture>(t => t.Alive, _ => { loads++; return new FakeTexture(); });
        var first = cache.Get("textures/decal.dds");
        Assert.NotNull(first);
        Assert.Same(first, cache.Get("TEXTURES/DECAL.DDS"));
        Assert.Equal(1, loads);

        first!.Alive = false;
        var reloaded = cache.Get("textures/decal.dds");
        Assert.NotNull(reloaded);
        Assert.NotSame(first, reloaded);
        Assert.Equal(2, loads);

        cache.Clear();
        Assert.NotSame(reloaded, cache.Get("textures/decal.dds"));
        Assert.Equal(3, loads);
    }

    [Fact]
    public void TextureCacheRejectsAlreadyDisposedLoadedTexture()
    {
        var cache = new DecalTextureCache<FakeTexture>(t => t.Alive, _ => new FakeTexture(alive: false));
        Assert.Null(cache.Get("textures/bad.dds"));
        Assert.Null(cache.Get(""));
    }

    [Fact]
    public void PoolRevisionAdvancesOnlyOnStructuralChanges()
    {
        var pool = new DecalPool(new DecalPoolSettings(4, 10));
        Assert.Equal(0, pool.Revision);
        pool.Clear();
        pool.ClearDynamic();
        Assert.Equal(0, pool.Revision);

        Assert.NotNull(pool.Place(Spec(), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        Assert.Equal(1, pool.Revision);
        pool.Advance(5);
        Assert.Equal(1, pool.Revision);
        pool.Advance(5);
        Assert.Equal(2, pool.Revision);

        var permanent = new DecalPool(new DecalPoolSettings(4, 0));
        var placed = permanent.Place(Spec(), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f);
        permanent.Advance(100);
        Assert.Equal(1, permanent.Revision);
        Assert.Same(placed, permanent.Live[0]);
    }

    [Fact]
    public void DecalPlacementFadeAlphaRampsDownInsideFadeWindow()
    {
        var pool = new DecalPool(new DecalPoolSettings(4, 10));
        var placed = pool.Place(Spec(), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        Assert.Equal(1f, placed.FadeAlpha(2.0), 3);

        var mid = placed with { AgeSeconds = 9.0 };
        Assert.Equal(0.5f, mid.FadeAlpha(2.0), 3);

        var ended = placed with { AgeSeconds = 10.0 };
        Assert.Equal(0f, ended.FadeAlpha(2.0), 3);

        var persistent = placed with { Persistent = true, AgeSeconds = 999.0 };
        Assert.Equal(1f, persistent.FadeAlpha(2.0), 3);
    }

    [Fact]
    public void PoolReusesEvictedDynamicSlotIndexWithoutShiftingSurvivors()
    {
        var pool = new DecalPool(new DecalPoolSettings(2, 0));
        var first = pool.Place(Spec(width: 10f), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        var second = pool.Place(Spec(width: 11f), (1f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        var third = pool.Place(Spec(width: 12f), (2f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;

        Assert.Equal(0, first.SlotIndex);
        Assert.Equal(1, second.SlotIndex);
        Assert.Equal(first.SlotIndex, third.SlotIndex);
        Assert.Equal(new[] { 1, 0 }, pool.Live.Select(p => p.SlotIndex).ToArray());
    }

    [Fact]
    public void PoolAllocatesUnusedDynamicSlotAfterExpiry()
    {
        var pool = new DecalPool(new DecalPoolSettings(3, 10));
        var a = pool.Place(Spec(width: 10f), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        pool.Advance(2);
        var b = pool.Place(Spec(width: 11f), (1f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        pool.Advance(2);
        var c = pool.Place(Spec(width: 12f), (2f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        var d = pool.Place(Spec(width: 13f), (3f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        Assert.Equal(0, a.SlotIndex);
        Assert.Equal(0, d.SlotIndex);
        pool.Advance(8);
        Assert.Equal(2, pool.Live.Count);
        var e = pool.Place(Spec(width: 14f), (4f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f)!;
        Assert.Equal(b.SlotIndex, e.SlotIndex);
        Assert.DoesNotContain(pool.Live.Where(p => !ReferenceEquals(p, e)), p => p.SlotIndex == e.SlotIndex);
        Assert.Equal(pool.Live.Count, pool.Live.Select(p => p.SlotIndex).Distinct().Count());
    }
}
}
