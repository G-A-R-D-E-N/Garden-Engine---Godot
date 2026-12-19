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

    static RagdollGmsts Gmsts(double sever = 0.25, double explode = 0.5, double death = 40, double blast = 60) =>
        new(death, blast, sever, explode);

    [Fact]
    public void EffectiveDamageUsesTheBptdMultiplier()
    {
        Assert.Equal(100f, RagdollRules.EffectiveDamage(50f, Part(0)));
        Assert.Equal(50f, RagdollRules.EffectiveDamage(50f, null));
        Assert.Equal(0f, RagdollRules.EffectiveDamage(0f, Part(0)));
    }

    [Fact]
    public void ASeverablePartSeversOnlyOnALethalHitWithinChance()
    {
        var part = Part(BodyPartData.SeverableFlag);
        Assert.Equal(DismemberKind.Severed, RagdollRules.Evaluate(10f, part, true, false, Gmsts(), 0.1).Kind);
        Assert.Equal(DismemberKind.None, RagdollRules.Evaluate(10f, part, false, false, Gmsts(), 0.1).Kind);
        Assert.Equal(DismemberKind.None, RagdollRules.Evaluate(10f, part, true, false, Gmsts(), 0.9).Kind);
    }

    [Fact]
    public void AnUnseverablePartNeverSevers()
    {
        Assert.Equal(DismemberKind.None, RagdollRules.Evaluate(10f, Part(0), true, false, Gmsts(sever: 1), 0).Kind);
    }

    [Fact]
    public void AnExplodablePartExplodesOnlyOnAnExplosiveHitWithinChance()
    {
        var part = Part(BodyPartData.ExplodableFlag);
        Assert.Equal(DismemberKind.Exploded, RagdollRules.Evaluate(10f, part, false, true, Gmsts(), 0.1).Kind);
        Assert.Equal(DismemberKind.None, RagdollRules.Evaluate(10f, part, true, false, Gmsts(), 0.1).Kind);
        Assert.Equal(DismemberKind.None, RagdollRules.Evaluate(10f, part, false, true, Gmsts(), 0.9).Kind);
    }

    [Fact]
    public void AnAbsoluteExplodablePartAlwaysExplodes()
    {
        var part = Part((byte)(BodyPartData.ExplodableFlag | BodyPartData.ExplodableAbsoluteChanceFlag));
        Assert.Equal(DismemberKind.Exploded, RagdollRules.Evaluate(10f, part, false, true, Gmsts(explode: 0), 0.99).Kind);
    }

    [Fact]
    public void MissingGmstsFailClosed()
    {
        var gmsts = RagdollGmsts.Read(_ => null);
        Assert.Equal(DismemberKind.None, RagdollRules.Evaluate(10f, Part(BodyPartData.SeverableFlag), true, false, gmsts, 0).Kind);
        Assert.Equal(0, RagdollRules.ImpulseFor(true, false, gmsts, 0).Magnitude);
    }

    [Fact]
    public void GmstsAreReadThroughTheSingleFloatPath()
    {
        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "GMST", RagdollGmsts.DeathImpulseSetting).Scalars[GmstSettings.FloatPath] = "41";
        reader.Add("000011:Test.esm", "GMST", RagdollGmsts.ExplosionImpulseSetting).Scalars[GmstSettings.FloatPath] = "61";
        reader.Add("000012:Test.esm", "GMST", RagdollGmsts.SeverChanceSetting).Scalars[GmstSettings.FloatPath] = "0.3";
        reader.Add("000013:Test.esm", "GMST", RagdollGmsts.ExplodeChanceSetting).Scalars[GmstSettings.FloatPath] = "0.4";
        var gmsts = RagdollRecordSettings.Read(reader);
        Assert.Equal(41, gmsts.DeathImpulse);
        Assert.Equal(61, gmsts.ExplosionImpulse);
        Assert.Equal(0.3, gmsts.SeverChance);
        Assert.Equal(0.4, gmsts.ExplodeChance);
    }

    [Fact]
    public void ImpulseComesFromGmstsOnly()
    {
        Assert.Equal(40, RagdollRules.ImpulseFor(true, false, Gmsts(), 0).Magnitude);
        Assert.Equal(65, RagdollRules.ImpulseFor(false, true, Gmsts(), 5).Magnitude);
        Assert.Equal(0, RagdollRules.ImpulseFor(false, false, Gmsts(), 5).Magnitude);
    }

    [Fact]
    public void ServiceResolvesPartsByTypeAndNode()
    {
        var rows = new[] { Part(BodyPartData.SeverableFlag), Part(0, 4) };
        var service = new RagdollDismemberService(key => key == Npc ? rows : null, Gmsts());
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
    public void UnavailableServiceNeverDismembers()
    {
        var service = RagdollDismemberService.Unavailable;
        Assert.Equal(DismemberKind.None, service.EvaluateHit(Npc, 3, 10f, true, true, 0).Kind);
        Assert.Equal(0, service.Impulse(true, true, 100).Magnitude);
    }

    [Fact]
    public void ServiceScalesHitDamageByTheBptdMultiplierOnlyForThatPart()
    {
        var rows = new[] { Part(0, 3, 2f), Part(0, 4, 0.5f) };
        var service = new RagdollDismemberService(key => key == Npc ? rows : null, Gmsts());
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

    sealed class FakeBodyParts : IBodyPartSource
    {
        public Dictionary<string, IReadOnlyList<VatsBodyPartData>> Rows { get; } = new();
        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey) => Rows.GetValueOrDefault(actorBaseKey);
    }
}
}
