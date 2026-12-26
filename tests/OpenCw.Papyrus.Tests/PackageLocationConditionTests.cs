using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using PackageInputValueKind = Radicle.Interop.Native.PackageInputValueKind;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageLocationConditionTests
{
    private const byte Input = 12;

    private static PackageProcedureNode Node(string name, PackageBranchType type, float? within, params nuint[] children) =>
        new(type == PackageBranchType.Procedure, name, within is null ? 0u : 1u, (uint)children.Length, null, 0, 0, children, type,
            null, null, Array.Empty<byte>(), within is not { } wanted ? Array.Empty<BehaviorCondition>() : new[]
            {
                new BehaviorCondition(0, BitConverter.SingleToUInt32Bits(wanted), ConditionFunctions.GetWithinPackageLocation, 0,
                    Input, 0, (uint)ConditionRunOn.Reference, 0x14, -1, null, null),
            });

    [Theory]
    [InlineData(30, 90f, 0f, "Travel")]
    [InlineData(30, 101f, 0f, "Sit")]
    [InlineData(30, 0f, 101f, "Sit")]
    [InlineData(150, 120f, 0f, "Travel")]
    [InlineData(30, 101f, 0f, "Travel", PackageLocationType.NearPackageStart)]
    public void TheBranchFollowsWhetherTheReferenceIsInsideThePackageDataLocation(int radius, float flat, float height, string expected,
        PackageLocationType type = PackageLocationType.NearReference)
    {
        var nodes = new[]
        {
            Node("Stacked", PackageBranchType.Stacked, null, 1, 2),
            Node("Travel", PackageBranchType.Procedure, 1f),
            Node("Sit", PackageBranchType.Procedure, 0f),
        };
        var location = new PackageLocation(0, (int)type, 0, radius, null, null);
        var input = new PackageProcedureInput("Location", 0, 0, Input, "", 0, PackageInputValueKind.Location, false, 0, 0, 0f,
            null, null, null, location, null, null, false);
        var tree = new PackageProcedureTree(true, 0, 0, null, new[] { input }, nodes, 3, null, false);

        var (_, leaf) = PackageTreeConditions.SelectLeaf(tree, forced: false, conditions =>
        {
            var rows = conditions.Select(ConditionFunctions.ToRadicle).ToArray();
            var rules = rows.Select(r => new ConditionRule(r.FlagsByte, r.ComparisonRaw, r.Function, r.RunOn, r.Reference)).ToArray();
            var inputs = rows.Select(_ => PackageConditionValues.Unknown).ToArray();
            PackageLocationConditions.Fill(tree, rows, rules, inputs, (_, _) => (flat, height));
            return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict;
        });

        Assert.Equal(expected, leaf?.Name);
    }

    [Theory]
    [InlineData(ConditionRunOn.PackageData, Input, true)]
    [InlineData(ConditionRunOn.PackageData, Input + 1, false)]
    [InlineData(ConditionRunOn.PackageData, -1, false)]
    [InlineData(ConditionRunOn.Reference, Input, false)]
    public void ARunOnPackageDataRowRunsOnTheReferenceItsThirdParameterNames(ConditionRunOn runOn, int index, bool found)
    {
        var player = new PackageTarget(0, (int)PackageTargetType.SpecificReference, 0, 0, Place(0x14));
        var inputs = new[] { Flag(false) with { Target = player }, Flag(false) with { Index = Input + 1 } };
        var tree = new PackageProcedureTree(true, 0, 0, null, inputs, Array.Empty<PackageProcedureNode>(), 3, null, false);
        var row = new RadicleCondition(0, 0, ConditionFunctions.GetWithinPackageLocation, 0, Input, 0, (uint)runOn, 0, index, null, null);

        Assert.Equal(found ? player : null, PackageLocationConditions.DataSubject(tree, row));
    }

    [Theory]
    [InlineData(true, "Travel")]
    [InlineData(false, "Sit")]
    public void TheBranchFollowsWhetherTheSceneIsPlaying(bool playing, string expected) =>
        Assert.Equal(expected, Pick(ConditionFunctions.IsScenePlaying, Flag(false), playing));

    [Theory]
    [InlineData(true, "Travel")]
    [InlineData(false, "Sit")]
    public void AScenePackageStillFollowsItsBranchConditions(bool playing, string expected) =>
        Assert.Equal(expected, Pick(ConditionFunctions.IsScenePlaying, Flag(false), playing, forced: true));

    [Theory]
    [InlineData(true, "Travel")]
    [InlineData(false, "Sit")]
    public void TheBranchFollowsThePackageDataFlag(bool flag, string expected) =>
        Assert.Equal(expected, Pick(ConditionFunctions.GetNumericPackageData, Flag(flag), null));

    private sealed class OpenDoor : IRefLocks
    {
        public bool? Locked(string refKey) => false;

        public int? Level(string refKey) => 0;
    }

    internal static bool EvaluationAnswers(ushort function)
    {
        var data = Flag(true) with { Location = new PackageLocation(0, (int)PackageLocationType.NearReference, 0, 1, null, null) };
        var tree = new PackageProcedureTree(true, 0, 0, null, new[] { data }, Array.Empty<PackageProcedureNode>(), 3, null, false);
        RadicleCondition[] rows = [new(0, 0, function, 0, Input, 0, 0, 0, -1, null, null)];
        ConditionRule[] rules = [new(0, 0, function, 0, 0)];
        ConditionInput[] inputs = [PackageConditionValues.Unknown];
        PackageLocationConditions.Fill(tree, rows, rules, inputs, (_, _) => (0f, 0f));
        PackageStateConditions.Fill(tree, rows, rules, inputs, _ => true);
        CurrentLocationConditions.Fill(rules, inputs, _ => (Place(1), Place(2)), (_, _) => true);
        CombatStateConditions.Fill(rules, inputs, _ => 0);
        LockConditions.Fill(rules, inputs, new OpenDoor(), _ => "000001:Test.esm", _ => null);
        return inputs[0].Known;
    }

    [Fact]
    public void ACellIsInItsOwnWorldspaceAndAnInteriorIsInNone()
    {
        var directory = Directory.CreateTempSubdirectory("opencw-worldspace-");
        try
        {
            var path = Path.Combine(directory.FullName, "Places.esp");
            FormKey here, there, outside, inside;
            using (var plugin = PluginFile.Create("Places.esp"))
            {
                here = plugin.CreateRawRecord("WRLD", 131);
                there = plugin.CreateRawRecord("WRLD", 131);
                outside = plugin.CreateExteriorCell(here, 0, 0);
                inside = plugin.CreateInteriorCell("Room");
                File.WriteAllBytes(path, plugin.ToBytes());
            }
            using var env = RadicleEnvironment.Load(new[] { path });

            Assert.True(CurrentLocationConditions.Answers(ConditionFunctions.GetInWorldspace));
            Assert.True(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), outside, here));
            Assert.False(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), outside, there));
            Assert.False(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), inside, here));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(CombatPhase.Idle, 0)]
    [InlineData(CombatPhase.Alert, 0)]
    [InlineData(CombatPhase.Search, 2)]
    [InlineData(CombatPhase.Pursue, 1)]
    [InlineData(CombatPhase.Attack, 1)]
    [InlineData(CombatPhase.Flee, 1)]
    public void ACombatPhaseReadsAsNoCombatFightingOrSearching(CombatPhase phase, int expected) =>
        Assert.Equal(expected, NpcCombatBrain.ConditionState(phase));

    [Fact]
    public void AFightThatStartsAfterAnActorsFactsWereReadShowsInThoseFacts()
    {
        var store = new LiveStateStore();
        store.PutActor("npc", new ActorFacts(null, null, null, null, null, false, CombatState: 0));

        store.PutCombatState("npc", 1);

        Assert.Equal(1, store.Actor("npc")?.CombatState);
        Assert.Equal(1, store.CombatState("npc"));
    }

    [Fact]
    public void AnActorThatLeavesCombatIsNoLongerStored()
    {
        var store = new LiveStateStore();
        store.PutActor("npc", new ActorFacts(null, null, null, null, null, false));
        store.PutCombatState("npc", 2);

        store.PutCombatState("npc", 0);

        Assert.Equal(0, store.ActorsInCombat);
        Assert.Equal(0, store.CombatState("npc"));
        Assert.Equal(0, store.Actor("npc")?.CombatState);
    }

    private static FormKey Place(uint id) => new("Fallout4.esm", id);

    [Theory]
    [InlineData(1u, true)]
    [InlineData(2u, true)]
    [InlineData(3u, true)]
    [InlineData(9u, false)]
    public void ALocationIsInItselfAndInEveryParent(uint wanted, bool expected)
    {
        var parents = new Dictionary<FormKey, FormKey?> { [Place(1)] = Place(2), [Place(2)] = Place(3) };

        Assert.Equal(expected, CellLocations.IsIn(Place(1), Place(wanted), at => parents.GetValueOrDefault(at)));
    }

    [Fact]
    public void AParentLoopEndsTheWalkWithNoMatch()
    {
        var parents = new Dictionary<FormKey, FormKey?> { [Place(1)] = Place(2), [Place(2)] = Place(1) };

        Assert.False(CellLocations.IsIn(Place(1), Place(9), at => parents.GetValueOrDefault(at)));
    }

    [Fact]
    public void ACellIsInItsRecordLocationAndEveryParentReadFromRecords()
    {
        const string Plugin = "CellPlaces.esp";
        var directory = Directory.CreateTempSubdirectory("garden-cell-location-");
        try
        {
            var path = Path.Combine(directory.FullName, Plugin);
            FormKey root, mid, leaf, stray, placed, bare;
            using (var file = PluginFile.Create(Plugin))
            {
                root = file.CreateRecord("LCTN", "RootPlace");
                mid = file.CreateRecord("LCTN", "MidPlace");
                leaf = file.CreateRecord("LCTN", "LeafPlace");
                stray = file.CreateRecord("LCTN", "StrayPlace");
                Assert.True(file.SetSubrecordBytes(mid, "PNAM", BitConverter.GetBytes(root.LocalId)));
                Assert.True(file.SetSubrecordBytes(leaf, "PNAM", BitConverter.GetBytes(mid.LocalId)));
                placed = file.CreateInteriorCell("PlacedCell");
                bare = file.CreateInteriorCell("BareCell");
                Assert.True(file.SetSubrecordBytes(placed, "XLCN", BitConverter.GetBytes(leaf.LocalId)));
                file.Write(path);
            }
            using var env = RadicleEnvironment.Load(new[] { path });

            Assert.True(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), placed, leaf));
            Assert.True(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), placed, mid));
            Assert.True(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), placed, root));
            Assert.False(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), placed, stray));
            Assert.Null(CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), bare, root));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(true, RuleVerdict.True)]
    [InlineData(false, RuleVerdict.False)]
    [InlineData(null, RuleVerdict.Unevaluable)]
    public void TheRowFollowsWhetherTheSubjectCellIsInTheLocation(bool? inside, RuleVerdict expected)
    {
        ConditionRule[] rules = [new(0, BitConverter.SingleToUInt32Bits(1f), CurrentLocationConditions.Function, 0, 0)];
        ConditionInput[] inputs = [PackageConditionValues.Unknown];
        var asked = new List<(FormKey, FormKey)>();

        CurrentLocationConditions.Fill(rules, inputs, _ => (Place(1), Place(2)), (cell, location) => { asked.Add((cell, location)); return inside; });

        Assert.Equal((Place(1), Place(2)), Assert.Single(asked));
        Assert.Equal(expected, RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict);
    }

    [Fact]
    public void ARowWithoutASubjectCellStaysUnknownAndOtherFunctionsAreLeftAlone()
    {
        ConditionRule[] rules =
        [
            new(0, BitConverter.SingleToUInt32Bits(1f), CurrentLocationConditions.Function, 0, 0),
            new(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.GetLevel, 0, 0),
        ];
        ConditionInput[] inputs = [PackageConditionValues.Unknown, PackageConditionValues.Unknown];
        var asked = 0;

        CurrentLocationConditions.Fill(rules, inputs, i => i == 0 ? null : (Place(1), Place(2)), (_, _) => { asked++; return true; });

        Assert.Equal(0, asked);
        Assert.False(inputs[0].Known);
        Assert.False(inputs[1].Known);
    }

    [Theory]
    [InlineData(true, "Travel")]
    [InlineData(false, "Sit")]
    public void TheBranchFollowsWhetherTheSubjectIsInTheCurrentLocation(bool inside, string expected) =>
        Assert.Equal(expected, Pick(CurrentLocationConditions.Function, Flag(false), null, inLocation: inside));

    private static PackageProcedureInput Flag(bool value) =>
        new("Bool", 0, 0, Input, "", 0, PackageInputValueKind.Boolean, value, 0, 0, 0f,
            null, null, null, null, null, null, false);

    private static string? Pick(ushort function, PackageProcedureInput data, bool? scenePlaying, bool forced = false, bool? inLocation = null)
    {
        var nodes = new[]
            {
                Node("Stacked", PackageBranchType.Stacked, null, 1, 2),
                Node("Travel", PackageBranchType.Procedure, 1f),
                Node("Sit", PackageBranchType.Procedure, 0f),
            }
            .Select(node => node with { Conditions = node.Conditions.Select(c => c with { Function = function }).ToArray() }).ToArray();
        var tree = new PackageProcedureTree(true, 0, 0, null, new[] { data }, nodes, 3, null, false);

        return PackageTreeConditions.SelectLeaf(tree, forced, conditions =>
        {
            var rows = conditions.Select(ConditionFunctions.ToRadicle).ToArray();
            var rules = rows.Select(r => new ConditionRule(r.FlagsByte, r.ComparisonRaw, r.Function, r.RunOn, r.Reference)).ToArray();
            var inputs = rows.Select(_ => PackageConditionValues.Unknown).ToArray();
            PackageStateConditions.Fill(tree, rows, rules, inputs, _ => scenePlaying);
            CurrentLocationConditions.Fill(rules, inputs, _ => (Place(1), Place(2)), (_, _) => inLocation);
            return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict;
        }).Leaf?.Name;
    }
}
