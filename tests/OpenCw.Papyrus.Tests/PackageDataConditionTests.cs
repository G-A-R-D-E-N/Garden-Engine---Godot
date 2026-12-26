using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using PackageInputValueKind = Radicle.Interop.Native.PackageInputValueKind;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageDataConditionTests
{
    private const string Actor = "000ABC:Fallout4.esm";
    private const byte UsePackData = 0x08;

    private static PackageProcedureInput Input(byte index, PackageTarget? target) =>
        new("SingleRef", 0, 0, index, "PTDA", 0, PackageInputValueKind.Target, false, 0, 0, 0f, "", null, null, null, target, null, false);

    private static RadicleCondition Row(ushort function, ConditionRunOn runOn = ConditionRunOn.PackageData, int param1 = 0) =>
        new(UsePackData, 0, function, 0, param1, 0, (uint)runOn, 0, 4, null, null);

    [Theory]
    [InlineData(4, PackageTargetType.SpecificReference, "00000014:Fallout4.esm", "000014:Fallout4.esm")]
    [InlineData(4, PackageTargetType.Self, null, Actor)]
    [InlineData(4, PackageTargetType.ObjectType, null, null)]
    [InlineData(5, PackageTargetType.SpecificReference, "00000014:Fallout4.esm", null)]
    public void ADataInputNamesTheReferenceARowRunsOn(int asked, PackageTargetType type, string? found, string? expected)
    {
        var inputs = new[] { Input(4, new PackageTarget(0, (int)type, 0, 0, null)) };
        var tree = new PackageProcedureTree(true, 0, 0, null, inputs, Array.Empty<PackageProcedureNode>(), 3, null, false);

        Assert.Equal(expected, PackageDataConditions.SubjectKey(tree, asked, Actor, _ => found));
    }

    [Fact]
    public void ThePackageSubjectsAnswerARunOnPackageDataRowFromItsDataInput()
    {
        var subjects = StoreLiveState.PackageSubjects(Actor, _ => null, index => index == 4 ? "000014:Fallout4.esm" : null);

        Assert.Equal(LiveStateStore.PlayerKey, subjects(new LiveSubject((uint)ConditionRunOn.PackageData, null, 0, 4)));
        Assert.Null(subjects(new LiveSubject((uint)ConditionRunOn.PackageData, null, 0, 5)));
    }

    [Fact]
    public void ThePackDataFlagIsDroppedOnlyWhereThereIsNoReferenceParameter()
    {
        var rows = PackageDataConditions.Readable(new[]
        {
            Row(ConditionFunctions.GetDead), Row(ConditionFunctions.IsActor), Row(ConditionFunctions.HasLinkedRef),
            Row(ConditionFunctions.GetIsID), Row(ConditionFunctions.GetDead, ConditionRunOn.Subject),
        });

        Assert.Equal(new byte[] { 0, 0, 0, UsePackData, UsePackData }, rows.Select(row => row.FlagsByte).ToArray());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(null, null, false)]
    public void ActorAndLinkedRefRowsAreAnsweredOnlyWhenTheReferenceIsKnown(bool? actor, bool? linked, bool known)
    {
        var rows = PackageDataConditions.Readable(new[]
        {
            Row(ConditionFunctions.IsActor), Row(ConditionFunctions.HasLinkedRef), Row(ConditionFunctions.HasLinkedRef, param1: 7),
        });
        var rules = rows.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var inputs = rows.Select(_ => PackageConditionValues.Unknown).ToArray();

        PackageDataConditions.Fill(rows, rules, inputs, _ => actor, _ => linked);

        Assert.Equal(new[] { known, known, false }, inputs.Select(input => input.Known).ToArray());
    }
}
