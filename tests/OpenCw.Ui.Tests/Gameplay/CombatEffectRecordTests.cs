using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CombatEffectRecordTests
{
    private const string ExplKey = "000100:Test.esm";
    private const string ProjKey = "000200:Test.esm";
    private const string ImadKey = "000300:Test.esm";
    private const string EnchKey = "000400:Test.esm";
    private const string PlacedKey = "000500:Test.esm";

    [Fact]
    public void ExplosionRecords_PrefersDecodeEffectRecord_AndKeepsUnexposedFieldsOnReader()
    {
        var decoded = new EffectRecord(
            "EXPL",
            "TestExplosion",
            new Dictionary<string, double[]>
            {
                ["damage"] = [120.5],
                ["force"] = [450.0],
                ["inner_radius"] = [80.0],
                ["outer_radius"] = [320.0],
                ["flags"] = [7.0],
                ["stagger_magnitude"] = [3.0],
                ["image_space_radius"] = [512.0],
            },
            [new EffectLinkEntry("impact_placed_object", new FormKey("Test.esm", 0x00000500))],
            new Dictionary<string, string> { ["name"] = "Boom" });

        var reader = new EffectStubReader(
            ExplKey,
            "EXPL",
            decoded,
            scalars: new Dictionary<string, string>
            {
                ["EXPL\\ImageSpaceModifier"] = ImadKey,
                ["EXPL\\Enchantment"] = EnchKey,
                ["EXPL\\Model"] = "Effects\\Explosion.nif",
                // Deliberately different values to prove DecodeEffectRecord won.
                ["EXPL\\Damage"] = "999",
                ["EXPL\\Force"] = "999",
            });

        var info = ExplosionRecords.Read(reader, ExplKey);
        Assert.NotNull(info);
        Assert.Equal(120.5f, info!.Blast.Damage);
        Assert.Equal(450f, info.Blast.Force);
        Assert.Equal(7u, info.Blast.Flags);
        Assert.Equal(3, info.Blast.StaggerMagnitude);
        Assert.Equal(80f, info.Radii.InnerRadius);
        Assert.Equal(320f, info.Radii.OuterRadius);
        Assert.Equal(512f, info.ImageSpace!.Value.Radius);
        Assert.Equal(ImadKey, info.ImageSpace.Value.Modifier);
        Assert.Equal(EnchKey, info.ObjectEffect);
        Assert.Equal(PlacedKey, ExplosionRecords.PlacedObjectLink(reader, ExplKey));
        Assert.Equal("Effects\\Explosion.nif", ExplosionRecords.Model(reader, ExplKey));
    }

    [Theory]
    [InlineData(double.NaN, true, 0f, false)]
    [InlineData(double.PositiveInfinity, true, 0f, false)]
    [InlineData(0.0, true, 0f, true)]
    [InlineData(-5.0, true, 0f, true)]
    [InlineData(0.0, false, 0f, true)]
    public void ExplosionRecords_DecodeEffectRecord_ImageSpaceModifierFollowsRadiusValidity(
        double rawRadius, bool includeField, float expectedRadius, bool expectModifier)
    {
        var fields = new Dictionary<string, double[]>
        {
            ["damage"] = [100.0],
            ["force"] = [100.0],
            ["inner_radius"] = [50.0],
            ["outer_radius"] = [200.0],
            ["flags"] = [0.0],
        };
        if (includeField)
            fields["image_space_radius"] = [rawRadius];

        var decoded = new EffectRecord("EXPL", "TestExplosion", fields, [], new Dictionary<string, string>());
        var reader = new EffectStubReader(
            ExplKey,
            "EXPL",
            decoded,
            scalars: new Dictionary<string, string> { ["EXPL\\ImageSpaceModifier"] = ImadKey });

        var info = ExplosionRecords.Read(reader, ExplKey);
        Assert.NotNull(info);
        Assert.Equal(expectedRadius, info!.ImageSpace!.Value.Radius);
        Assert.Equal(expectModifier ? ImadKey : null, info.ImageSpace.Value.Modifier);
    }

    [Fact]
    public void ProjectileRecords_PrefersDecodeEffectRecord_AndKeepsModelAndArmDelayOnReader()
    {
        var decoded = new EffectRecord(
            "PROJ",
            "TestProjectile",
            new Dictionary<string, double[]>
            {
                ["speed"] = [1000.0],
                ["gravity"] = [1.5],
                ["range"] = [2000.0],
                ["lifetime"] = [5.0],
                ["force"] = [25.0],
                ["collision_radius"] = [4.0],
                ["explosion_proximity"] = [64.0],
                ["explosion_timer"] = [2.5],
                ["type"] = [2.0],
                ["flags"] = [0x01u],
                ["cone_spread"] = [3.5],
            },
            [new EffectLinkEntry("explosion_type", new FormKey("Test.esm", 0x00000100))],
            new Dictionary<string, string> { ["name"] = "Frag" });

        var reader = new EffectStubReader(
            ProjKey,
            "PROJ",
            decoded,
            scalars: new Dictionary<string, string>
            {
                ["PROJ\\Model"] = "Weapons\\Grenade.nif",
                ["PROJ\\ArmDelay"] = "1.25",
                ["PROJ\\Speed"] = "99999",
            },
            signatures: new Dictionary<string, string> { [ExplKey] = "EXPL" });

        var info = ProjectileRecords.Read(reader, ProjKey);
        Assert.NotNull(info);
        Assert.Equal(1000f, info!.Speed);
        Assert.Equal(1.5f, info.Gravity);
        Assert.Equal(2000f, info.Range);
        Assert.Equal(5f, info.Lifetime);
        Assert.Equal(25f, info.Force);
        Assert.Equal(4f, info.CollisionRadius);
        Assert.Equal(64f, info.ExplosionProximity);
        Assert.Equal(2.5f, info.ExplosionTimer);
        Assert.Equal(2u, info.Type);
        Assert.Equal(1u, info.Flags);
        Assert.Equal(3.5f, info.ConeSpread);
        Assert.Equal(ExplKey, info.ExplosionKey);
        Assert.Equal("Weapons\\Grenade.nif", info.Model);
        Assert.Equal(1.25, info.ArmDelaySeconds);
        Assert.Equal(ExplKey, ProjectileRecords.ExplosionLink(reader, ProjKey));
        Assert.Equal(ExplKey, ProjectileRecords.ExplosionKey(reader, ProjKey));

        var throwable = ProjectileRecords.ReadThrowable(reader, ProjKey);
        Assert.NotNull(throwable);
        Assert.Equal(ExplKey, throwable!.ExplosionKey);
        Assert.Equal("Weapons\\Grenade.nif", throwable.Model);
        Assert.Equal(1.25, throwable.ArmDelaySeconds);
    }

    private sealed class EffectStubReader(
        string key,
        string signature,
        EffectRecord decoded,
        IReadOnlyDictionary<string, string> scalars,
        IReadOnlyDictionary<string, string>? signatures = null) : IRecordReader
    {
        public long FailureCount => 0;
        public string? Signature(string id) => id == key ? signature : signatures?.GetValueOrDefault(id);
        public string? EditorId(string id) => null;
        public string? Name(string id) => null;
        public string? Scalar(string id, string path) => id == key ? scalars.GetValueOrDefault(path) : null;
        public string? Text(string id, string path) => null;
        public string? Description(string id) => null;
        public IReadOnlyList<string>? List(string id, string path) => null;
        public string? ResolveFormId(string id, uint rawFormId) => null;
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => [];
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => null;
        public IReadOnlyList<RecordCondition>? Conditions(string id) => null;
        public int? ConditionCount(string id) => null;
        public LockData? Lock(string id) => null;
        public IReadOnlyList<string> Winners(string sig) => [];
        public string? FindEditorId(string editorId, string? sig = null) => null;
        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => [];
        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => [];
        public int? BenchTypeOf(string id) => null;
        public bool IsPowerArmorFrame(string id) => false;
        public IReadOnlyList<string> KeywordsOf(string id) => [];
        public RadioReceiverFacts? RadioReceiver(string transmitterId) => null;
        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => null;
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => null;
        public EffectRecord? DecodeEffectRecord(string id) => id == key ? decoded : null;
    }
}
