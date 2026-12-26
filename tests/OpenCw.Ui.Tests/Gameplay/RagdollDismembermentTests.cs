using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Vats;
using Xunit;

namespace OpenCw.Ui.Tests
{
public class RagdollDismembermentTests
{
    const string Npc = "000001:Test.esm";
    const string BptdNpc = "000002:Test.esm";

    static BodyPartData Part(byte flags, byte type = 3, float mult = 2f, byte? segment = 7) =>
        new(type, "LUpperArm1", "Left Arm", mult, flags, 25, segment);

    static DismemberSettings Chances() => new(25, 5, 75, 50, 40, 30, 20);

    static DismemberEvent Hit(byte? part = 3, bool explosion = false, bool bloody = false, bool killed = true,
        int onHit = 0, bool subsegmented = false) =>
        new(part, 10f, explosion, bloody, killed, true, onHit, subsegmented);

    static IReadOnlyList<DismemberHit> Run(BodyPartData[] parts, DismemberEvent hit, double roll, bool crippled = false,
        DismemberSettings? settings = null, byte[]? gone = null) =>
        DismemberRules.Evaluate(parts, hit, settings ?? Chances(), _ => crippled, type => gone?.Contains(type) == true, () => roll);

    static BodyPartData Limb(byte flags, byte type = 3, byte explodeChance = 0, byte dismemberChance = 0, string? actorValue = null) =>
        new(type, "Node" + type, "Part", 1f, flags, 25, type, explodeChance, dismemberChance, actorValue);

    [Fact]
    public void NoSettingsNeverDismember()
    {
        var part = new BodyPartData(1, null, "Head", 1f, BodyPartData.SeverableFlag, 100, null);
        Assert.Empty(DismemberRules.Evaluate([part], new DismemberEvent(1, 50f, false, false, true, true, 0, false),
            DismemberSettings.None, static _ => false, static _ => false, static () => 0.0));
    }

    [Fact]
    public void EffectiveDamageUsesTheBptdMultiplier()
    {
        Assert.Equal(100f, RagdollRules.EffectiveDamage(50f, Part(0)));
        Assert.Equal(50f, RagdollRules.EffectiveDamage(50f, null));
        Assert.Equal(0f, RagdollRules.EffectiveDamage(0f, Part(0)));
    }

    [Fact]
    public void AKillingHitSeversTheStruckLimbWithinTheCombatChance()
    {
        var parts = new[] { Limb(BodyPartData.SeverableFlag), Limb(BodyPartData.SeverableFlag, 4) };
        var severed = Assert.Single(Run(parts, Hit(), 0.24));
        Assert.Equal(DismemberKind.Severed, severed.Kind);
        Assert.Equal(3, severed.PartType);
        Assert.Empty(Run(parts, Hit(), 0.25));
        Assert.Empty(Run(parts, Hit(killed: false), 0));
    }

    [Fact]
    public void APartWithAConditionValueRollsOnlyOnceCrippled()
    {
        var parts = new[] { Limb(BodyPartData.SeverableFlag, actorValue: "000100:Test.esm", dismemberChance: 0) };
        Assert.Empty(Run(parts, Hit(), 0));
        Assert.Single(Run(parts, Hit(), 0, crippled: true));
    }

    [Fact]
    public void TheWeaponsHitBehaviourCanForbidOrForceTheResult()
    {
        var both = (byte)(BodyPartData.SeverableFlag | BodyPartData.ExplodableFlag);
        var parts = new[] { Limb(both, explodeChance: 100, dismemberChance: 100) };
        Assert.Empty(Run(parts, Hit(onHit: DismemberRules.OnHitNeither), 0, crippled: true));
        Assert.Equal(DismemberKind.Exploded, Assert.Single(Run(parts, Hit(), 0, crippled: true)).Kind);
        Assert.Equal(DismemberKind.Severed, Assert.Single(Run(parts, Hit(onHit: DismemberRules.OnHitDismemberOnly), 0, crippled: true)).Kind);
        Assert.Equal(DismemberKind.Exploded, Assert.Single(Run(parts, Hit(onHit: DismemberRules.OnHitExplodeOnly), 0, crippled: true)).Kind);
    }

    [Fact]
    public void TheTorsoIsOnlyConsideredWithTheAbsoluteChanceFlag()
    {
        Assert.Empty(Run([Limb(BodyPartData.SeverableFlag, 0)], Hit(part: 0), 0));
    }

    [Fact]
    public void TheAbsoluteChanceFlagLetsABloodyMessExplodeAnUncrippledTorso()
    {
        var flags = (byte)(BodyPartData.ExplodableFlag | BodyPartData.ExplodableAbsoluteChanceFlag);
        var torso = Assert.Single(Run([Limb(flags, 0)], Hit(part: 0, bloody: true), 0.49));
        Assert.Equal(DismemberKind.Exploded, torso.Kind);
        Assert.Empty(Run([Limb(BodyPartData.ExplodableFlag, 0)], Hit(part: 0, bloody: true), 0.49, crippled: true));
    }

    [Fact]
    public void AnUnseverablePartNeverSevers()
    {
        var parts = new[] { Limb(0, dismemberChance: 100) };
        var certain = new DismemberSettings(100, 100, 100, 100, 100, 100, 100);
        Assert.Empty(Run(parts, Hit(), 0, crippled: true, settings: certain));
        Assert.Empty(Run(parts, Hit(part: null, explosion: true, bloody: true), 0, crippled: true, settings: certain));
    }

    [Fact]
    public void ACrippledExplodablePartExplodesOnlyWithinTheCombatExplodeChance()
    {
        var parts = new[] { Limb(BodyPartData.ExplodableFlag) };
        var blast = Hit(part: null, explosion: true);
        Assert.Equal(DismemberKind.Exploded, Assert.Single(Run(parts, blast, 0.04, crippled: true)).Kind);
        Assert.Empty(Run(parts, blast, 0.05, crippled: true));
        Assert.Empty(Run(parts, blast, 0.04));
    }

    [Fact]
    public void AnExplosionRollsEveryLimbButNotTheTorso()
    {
        var parts = new[]
        {
            Limb(BodyPartData.SeverableFlag, 0), Limb(BodyPartData.SeverableFlag, 3), Limb(BodyPartData.SeverableFlag, 4),
        };
        Assert.Equal(new byte[] { 3, 4 }, Run(parts, Hit(part: null, explosion: true), 0).Select(hit => hit.PartType));
        Assert.Equal(new byte[] { 4 }, Run(parts, Hit(part: null, explosion: true), 0, gone: [3]).Select(hit => hit.PartType));
    }

    [Fact]
    public void ASubsegmentedRaceRollsOnlyMeatCapPartsInAnExplosion()
    {
        var parts = new[]
        {
            Limb(BodyPartData.SeverableFlag, 3), Limb((byte)(BodyPartData.SeverableFlag | BodyPartData.CutMeatCapSeverFlag), 4),
        };
        Assert.Equal(new byte[] { 4 }, Run(parts, Hit(part: null, explosion: true, subsegmented: true), 0).Select(hit => hit.PartType));
    }

    [Fact]
    public void ABloodyMessTorsoExplosionTakesEveryExplodablePart()
    {
        var parts = new[] { Limb(BodyPartData.ExplodableFlag, 0), Limb(BodyPartData.ExplodableFlag, 3), Limb(BodyPartData.SeverableFlag, 4) };
        var hits = Run(parts, Hit(part: 0, explosion: true, bloody: true), 0.49, crippled: true);
        Assert.Equal(new byte[] { 0, 3 }, hits.Select(hit => hit.PartType));
        Assert.All(hits, hit => Assert.Equal(DismemberKind.Exploded, hit.Kind));
    }

    [Fact]
    public void UnreadSettingsNeverDismember()
    {
        var settings = DismemberSettings.Read(_ => null);
        Assert.Empty(Run([Limb(BodyPartData.SeverableFlag)], Hit(), 0, settings: settings));
    }

    [Fact]
    public void DismemberChancesComeFromTheIntegerSettings()
    {
        var reader = new FakeRecordReader();
        reader.Add("000012:Test.esm", "GMST", DismemberSettings.DismemberPartSetting).Scalars[GmstSettings.IntegerPath] = "17";
        reader.Add("000013:Test.esm", "GMST", DismemberSettings.MessIntactExplodeSetting).Scalars[GmstSettings.IntegerPath] = "23";
        var settings = RagdollRecordSettings.Dismember(reader);
        Assert.Equal(17, settings.DismemberPartChance);
        Assert.Equal(23, settings.MessIntactExplodeChance);
    }

    [Fact]
    public void ServiceResolvesPartsByTypeAndNode()
    {
        var rows = new[] { Part(BodyPartData.SeverableFlag), Part(0, 4) };
        var service = new RagdollDismemberService(key => key == Npc ? rows : null);
        Assert.Equal(3, service.PartFor(Npc, 3)!.PartType);
        Assert.Equal("LUpperArm1", service.PartForNode(Npc, "lupperarm1")!.Node);
        Assert.Null(service.PartFor("000099:Test.esm", 3));
    }

    [Fact]
    public void RecordsMapBptdRowsIntoParts()
    {
        var source = new FakeBodyParts();
        source.Rows[BptdNpc] = [new VatsBodyPartData("Left Arm", "LUpperArm1", "Left Arm", 3, 2f, BodyPartData.SeverableFlag, 25, 50, 7)];
        var parts = RagdollRecordSettings.Parts(source, BptdNpc);
        Assert.NotNull(parts);
        Assert.Equal(2f, parts![0].DamageMult);
        Assert.True(parts[0].Severable);
        Assert.Equal((byte)7, parts[0].GeometrySegmentIndex);
    }

    [Fact]
    public void UnavailableServiceHasNoParts()
    {
        var service = RagdollDismemberService.Unavailable;
        Assert.Null(service.PartsFor(Npc));
    }

    [Fact]
    public void ServiceScalesHitDamageByTheBptdMultiplierOnlyForThatPart()
    {
        var rows = new[] { Part(0, 3, 2f), Part(0, 4, 0.5f) };
        var service = new RagdollDismemberService(key => key == Npc ? rows : null);
        Assert.Equal(100f, service.EffectiveDamage(Npc, 3, 50f));
        Assert.Equal(25f, service.EffectiveDamage(Npc, 4, 50f));
        Assert.Equal(50f, service.EffectiveDamage(Npc, 9, 50f));
        Assert.Equal(50f, RagdollDismemberService.Unavailable.EffectiveDamage(Npc, 3, 50f));
    }

    [Fact]
    public void HitPartUsesTheClosestMeasuredPartNotTheFirstSeverableRow()
    {
        var rows = new[] { Part(BodyPartData.SeverableFlag, 3, 2f), Part(BodyPartData.SeverableFlag, 4, 1f) };
        var hit = RagdollRules.HitPart(rows, 4);
        Assert.NotNull(hit);
        Assert.Equal(4, hit!.PartType);
    }

    [Fact]
    public void HitPartReturnsNullWhenHitPartIsUnknownOrMissing()
    {
        var rows = new[] { Part(0, 3), Part(0, 4) };
        Assert.Null(RagdollRules.HitPart(rows, null));
        Assert.Null(RagdollRules.HitPart(rows, 99));
        Assert.Null(RagdollRules.HitPart(null, 3));
        Assert.Null(RagdollRules.HitPart([], 3));
    }

    [Fact]
    public void APartWithNoChanceToHitIsAPlainBodyHit()
    {
        var source = new FakeBodyParts();
        source.Rows[BptdNpc] =
        [
            new VatsBodyPartData("Torso", "Chest", "Torso", 0, 1f, 0, 100, 60, null),
            new VatsBodyPartData("Weapon", "WEAPON", "Weapon", 17, 1f, 0, 100, 0, null),
        ];
        var parts = RagdollRecordSettings.Parts(source, BptdNpc);
        Assert.Equal((byte)0, RagdollRules.HitPart(parts, 0)!.PartType);
        Assert.Null(RagdollRules.HitPart(parts, 17));
    }

    sealed class FakeBodyParts : IBodyPartSource
    {
        public Dictionary<string, IReadOnlyList<VatsBodyPartData>> Rows { get; } = new();
        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey) => Rows.GetValueOrDefault(actorBaseKey);
    }

    [Fact]
    public void NonLethalDismembermentEvaluatesUsingNonLethalChanceOnly()
    {
        var nonLethalArm = new BodyPartData(3, "LArm", "Left Arm", 1f, BodyPartData.SeverableFlag, 25, 3,
            NonLethalDismembermentChance: 40);
        var zeroChanceArm = new BodyPartData(4, "RArm", "Right Arm", 1f, BodyPartData.SeverableFlag, 25, 4,
            NonLethalDismembermentChance: 0);
        var torso = new BodyPartData(0, "Chest", "Torso", 1f, BodyPartData.SeverableFlag, 100, 0,
            NonLethalDismembermentChance: 100);
        var conditionedLeg = new BodyPartData(5, "LLeg", "Left Leg", 1f, BodyPartData.SeverableFlag, 25, 5,
            ActorValue: "000200:Test.esm", NonLethalDismembermentChance: 100);

        Assert.Equal(DismemberKind.Severed, Assert.Single(Run([nonLethalArm], Hit(part: 3, killed: false), 0.39)).Kind);
        Assert.Empty(Run([nonLethalArm], Hit(part: 3, killed: false), 0.40));
        Assert.Empty(Run([nonLethalArm], Hit(part: 3, killed: false, onHit: DismemberRules.OnHitExplodeOnly), 0.0));
        Assert.Empty(Run([nonLethalArm], Hit(part: 3, killed: false, onHit: DismemberRules.OnHitNeither), 0.0));
        Assert.Empty(Run([nonLethalArm], Hit(part: 3, killed: false), 0.0, gone: [3]));
        Assert.Empty(Run([zeroChanceArm], Hit(part: 4, killed: false), 0.0));
        Assert.Empty(Run([torso], Hit(part: 0, killed: false), 0.0));
        Assert.Empty(Run([conditionedLeg], Hit(part: 5, killed: false), 0.0, crippled: false));
        Assert.Single(Run([conditionedLeg], Hit(part: 5, killed: false), 0.0, crippled: true));
        Assert.Equal(new byte[] { 3 }, Run([nonLethalArm, zeroChanceArm, torso], Hit(part: null, explosion: true, killed: false), 0.1).Select(h => h.PartType));
    }

    [Fact]
    public void GoreEffectPlannerHandlesSeveredExplodedTorsoAndRaceSuppressFlags()
    {
        var partGore = new BodyPartGoreData(
            LimbReplacementModel: "meshes/gore/head_chunks.nif",
            LimbReplacementScale: 1.5f,
            SeverableDebrisKey: "000101:Test.esm",
            SeverableDebrisCount: 3,
            SeverableDebrisScale: 1.2f,
            SeverableExplosionKey: "000102:Test.esm",
            SeverableImpactDataSetKey: "000103:Test.esm",
            SeverableDecalCount: 4,
            ExplodableDebrisKey: "000201:Test.esm",
            ExplodableDebrisCount: 6,
            ExplodableDebrisScale: 1.8f,
            ExplodableExplosionKey: "000202:Test.esm",
            ExplodableImpactDataSetKey: "000203:Test.esm",
            ExplodableDecalCount: 5,
            MeatCapTextureSetKey: "000301:Test.esm",
            DismemberBloodArtKey: "000302:Test.esm");
        var raceGore = new RaceGoreData(
            MeatCapTextureSetKey: "000401:Test.esm",
            CollarTextureSetKey: "000402:Test.esm",
            DismemberBloodArtKey: "000403:Test.esm",
            SeverableDebrisKey: "000404:Test.esm",
            SeverableDebrisCount: 2,
            SeverableDebrisScale: 0.9f,
            SeverableImpactDataSetKey: "000405:Test.esm",
            ExplodableDebrisKey: "000406:Test.esm",
            ExplodableDebrisCount: 7,
            ExplodableDebrisScale: 1.1f,
            ExplodableImpactDataSetKey: "000407:Test.esm");

        var severHead = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Severed, BodyPartData.Head1PartType, 2, 10f, partGore), raceGore);
        Assert.True(severHead.SpawnSeveredProp);
        Assert.False(severHead.DiscardIntactLimb);
        Assert.True(severHead.HideSeparateHeadParts);
        Assert.Null(severHead.SpecialDebrisModel);
        Assert.Equal("000101:Test.esm", severHead.DebrisKey);
        Assert.Equal(3, severHead.DebrisCount);
        Assert.Equal("000102:Test.esm", severHead.ExplosionKey);
        Assert.Equal("000103:Test.esm", severHead.ImpactDataSetKey);
        Assert.Equal(4, severHead.DecalCount);
        Assert.Equal("000301:Test.esm", severHead.CapTextureSetKey);
        Assert.Equal("000402:Test.esm", severHead.CollarTextureSetKey);
        Assert.Equal("000302:Test.esm", severHead.BloodArtKey);

        var explodeTorso = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Exploded, BodyPartData.TorsoPartType, 0, 50f, partGore), raceGore);
        Assert.False(explodeTorso.SpawnSeveredProp);
        Assert.True(explodeTorso.DiscardIntactLimb);
        Assert.True(explodeTorso.ExplodeTorso);
        Assert.False(explodeTorso.HideSeparateHeadParts);
        Assert.Equal("meshes/gore/head_chunks.nif", explodeTorso.SpecialDebrisModel);
        Assert.Equal(1.5f, explodeTorso.SpecialDebrisScale);
        Assert.Equal("000201:Test.esm", explodeTorso.DebrisKey);
        Assert.Equal(6, explodeTorso.DebrisCount);
        Assert.Equal("000202:Test.esm", explodeTorso.ExplosionKey);
        Assert.Null(explodeTorso.CollarTextureSetKey);

        var suppressedRace = raceGore with { SuppressBloodSpray = true, SuppressBloodDecal = true };
        var suppressed = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Severed, 3, 3, 10f), suppressedRace);
        Assert.Equal("000404:Test.esm", suppressed.DebrisKey);
        Assert.Equal("000401:Test.esm", suppressed.CapTextureSetKey);
        Assert.Null(suppressed.BloodArtKey);
        Assert.Equal(0, suppressed.DecalCount);
    }

    [Fact]
    public void BodyPartGoreDataFlowsThroughRecordsPipeline()
    {
        var gore = new BodyPartGoreData(
            LimbReplacementModel: "meshes/gore/arm.nif",
            LimbReplacementScale: 1.3f,
            ExplodableExplosionKey: "000500:Test.esm");
        var source = new FakeBodyParts();
        source.Rows[BptdNpc] =
        [
            new VatsBodyPartData("Arm", "LArm", "Arm", 3, 1f, BodyPartData.SeverableFlag, 25, 50, 7,
                NonLethalDismembermentChance: 35, Gore: gore),
        ];

        var parts = RagdollRecordSettings.Parts(source, BptdNpc)!;
        Assert.Equal((byte)35, parts[0].NonLethalDismembermentChance);
        Assert.Equal(gore, parts[0].Gore);

        var hit = Assert.Single(Run(parts.ToArray(), Hit(part: 3, killed: false), 0.1));
        Assert.Equal(gore, hit.Gore);
    }

    [Fact]
    public void GoreEffectPlannerPreservesExplicitZeroCountsAndDefaultsOnlyWhenAbsent()
    {
        var raceWithLinksAndCounts = new RaceGoreData(
            SeverableDebrisKey: "000100:Test.esm",
            SeverableDebrisCount: 3,
            SeverableImpactDataSetKey: "000101:Test.esm",
            ExplodableDebrisKey: "000102:Test.esm",
            ExplodableDebrisCount: 4,
            ExplodableImpactDataSetKey: "000103:Test.esm");

        var explicitZero = new BodyPartGoreData(
            SeverableDebrisKey: "000200:Test.esm",
            SeverableDebrisCount: 0,
            SeverableImpactDataSetKey: "000201:Test.esm",
            SeverableDecalCount: 0,
            ExplodableDebrisKey: "000202:Test.esm",
            ExplodableDebrisCount: 0,
            ExplodableImpactDataSetKey: "000203:Test.esm",
            ExplodableDecalCount: 0);
        Assert.True(explicitZero.HasAnyEffect);

        var severZero = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Severed, 3, 3, 10f, explicitZero), raceWithLinksAndCounts);
        Assert.Equal(0, severZero.DebrisCount);
        Assert.Equal(0, severZero.DecalCount);

        var explodeZero = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Exploded, 3, 3, 10f, explicitZero), raceWithLinksAndCounts);
        Assert.Equal(0, explodeZero.DebrisCount);
        Assert.Equal(0, explodeZero.DecalCount);

        var countOnly = new BodyPartGoreData(SeverableDecalCount: 4);
        Assert.True(countOnly.HasAnyEffect);
        var inheritedWithCount = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Severed, 3, 3, 10f, countOnly), raceWithLinksAndCounts);
        Assert.Equal("000101:Test.esm", inheritedWithCount.ImpactDataSetKey);
        Assert.Equal(4, inheritedWithCount.DecalCount);
        Assert.Equal(3, inheritedWithCount.DebrisCount);

        var raceAbsentCount = new RaceGoreData(
            SeverableDebrisKey: "000300:Test.esm",
            SeverableImpactDataSetKey: "000301:Test.esm");
        var absentPlan = GoreEffectPlanner.Plan(new DismemberHit(DismemberKind.Severed, 3, 3, 10f), raceAbsentCount);
        Assert.Equal(1, absentPlan.DebrisCount);
        Assert.Equal(1, absentPlan.DecalCount);
    }

    [Fact]
    public void BodyPartGoreDataRetainsCountOnlyAndScaleOnlyConfigs()
    {
        Assert.False(new BodyPartGoreData().HasAnyEffect);
        Assert.True(new BodyPartGoreData(SeverableDebrisCount: 2).HasAnyEffect);
        Assert.True(new BodyPartGoreData(SeverableDecalCount: 0).HasAnyEffect);
        Assert.True(new BodyPartGoreData(ExplodableDebrisCount: 3).HasAnyEffect);
        Assert.True(new BodyPartGoreData(ExplodableDecalCount: 5).HasAnyEffect);
        Assert.True(new BodyPartGoreData(SeverableDebrisScale: 1.5f).HasAnyEffect);
        Assert.True(new BodyPartGoreData(ExplodableDebrisScale: 0.5f).HasAnyEffect);
        Assert.True(new BodyPartGoreData(LimbReplacementScale: 2f).HasAnyEffect);
    }
}
}
