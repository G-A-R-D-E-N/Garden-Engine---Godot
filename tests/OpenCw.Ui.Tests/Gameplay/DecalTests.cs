using OpenCommonwealth.Services.Combat;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{
public class DecalTests
{
    const string Txst = "000A01:Test.esm";
    const string Ipct = "000A02:Test.esm";
    const string GmstCapacity = "000A10:Test.esm";
    const string GmstLifetime = "000A11:Test.esm";
    const string GmstFade = "000A12:Test.esm";

    static DecalSpec Spec(DecalKind kind = DecalKind.Impact, float width = 10f, float height = 20f, string? diffuse = "effects\\bullet.dds") =>
        new(Txst, diffuse, null, null, kind, width, height, 2f, 0f, 0f, 0u, null, null);

    static FakeRecordReader Feed()
    {
        var reader = new FakeRecordReader();
        var txst = reader.Add(Txst, "TXST", "BulletHoleDecal");
        txst.Scalars["TXST\\DecalWidth"] = "12";
        txst.Scalars["TXST\\DecalHeight"] = "18";
        var ipct = reader.Add(Ipct, "IPCT", "BulletHoleImpact");
        ipct.Scalars["IPCT\\TextureSet"] = Txst;
        ipct.Scalars["IPCT\\DecalMinWidth"] = "4";
        ipct.Scalars["IPCT\\DecalMaxWidth"] = "16";
        ipct.Scalars["IPCT\\DecalMinHeight"] = "6";
        ipct.Scalars["IPCT\\DecalMaxHeight"] = "24";
        var capacity = reader.Add(GmstCapacity, "GMST", "iMaxDecalCount");
        capacity.Scalars["GMST\\IntegerValue"] = "3";
        var lifetime = reader.Add(GmstLifetime, "GMST", "fDecalLifetime");
        lifetime.Scalars["GMST\\FloatValue"] = "10";
        var fade = reader.Add(GmstFade, "GMST", "fDecalFadeTime");
        fade.Scalars["GMST\\FloatValue"] = "2";
        return reader;
    }

    static TextureSetInfo Set() =>
        new(["effects\\bullet.dds", "effects\\bullet_n.dds"], null, 0, new float[] { 12f, 0f, 18f });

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
        var pool = new DecalPool(new DecalPoolSettings(4, 0, 0));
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
        Assert.Equal((10f, 15f, 0f), spec.SizeAt(0.5f));
        Assert.True(spec.HasSize);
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
        var pool = new DecalPool(new DecalPoolSettings(2, 0, 0));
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
        var pool = new DecalPool(new DecalPoolSettings(4, 0, 0));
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
    public void PoolFadesOutAndExpiresDynamicDecals()
    {
        var pool = new DecalPool(new DecalPoolSettings(4, 10, 2));
        Assert.NotNull(pool.Place(Spec(), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        pool.Advance(8);
        Assert.Single(pool.Live);
        Assert.Equal(1f, pool.Live[0].Alpha);
        pool.Advance(1);
        Assert.Equal(0.5f, pool.Live[0].Alpha, 3);
        pool.Advance(1);
        Assert.Empty(pool.Live);
        Assert.NotNull(pool.Place(Spec(DecalKind.Static), (0f, 0f, 0f), (0f, 1f, 0f), 0f, 0.5f));
        pool.Advance(100);
        Assert.Single(pool.Live);
        Assert.Equal(1f, pool.Live[0].Alpha);
    }

    [Fact]
    public void PoolSettingsReadGmstsWithSafeFallbacks()
    {
        var settings = new RecordDecals(Feed()).PoolSettings;
        Assert.Equal(3, settings.Capacity);
        Assert.Equal(10d, settings.LifetimeSeconds);
        Assert.Equal(2d, settings.FadeSeconds);
        var fallback = new RecordDecals(new FakeRecordReader()).PoolSettings;
        Assert.Equal(256, fallback.Capacity);
        Assert.Equal(0d, fallback.LifetimeSeconds);
        Assert.Equal(0d, fallback.FadeSeconds);
    }
}
}
