using OpenCommonwealth;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;

namespace OpenCw.Papyrus.Tests;

public sealed class PowerArmorPackageTests
{
    private static readonly FormKey Perk = new("Test.esm", 0x800);

    [Fact]
    public void AFrameHoldsOneActorAndAnActorWearsOneFrame()
    {
        var wearers = new PowerArmorWearers();

        Assert.True(wearers.Enter("first", "frame"));
        Assert.False(wearers.Enter("second", "frame"));
        Assert.False(wearers.Enter("first", "spare"));
        Assert.True(wearers.IsTakenFrom("FRAME", "second"));
        Assert.False(wearers.IsTakenFrom("frame", "first"));
        Assert.Equal("frame", wearers.Exit("first"));
        Assert.Null(wearers.Exit("first"));
        Assert.True(wearers.Enter("second", "frame"));
    }

    [Fact]
    public void WhoIsInWhichSuitIsSavedAndReplacedByTheNextLoad()
    {
        var saved = new ContainerLedger();
        saved.Wearers.Enter("soldier", "frame");
        saved.Wearers.StepOut("guard");
        var sections = ContainerStateSave.Sections(saved, new PlayerItems());

        var loaded = new ContainerLedger();
        loaded.Wearers.Enter("stranger", "spare");
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());

        Assert.Equal("frame", loaded.Wearers.FrameOf("soldier"));
        Assert.Null(loaded.Wearers.FrameOf("stranger"));
        Assert.False(loaded.Wearers.Wears("guard", spawnsInSuit: true));

        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), loaded, new PlayerItems());
        Assert.True(loaded.Wearers.IsEmpty);
    }

    [Fact]
    public void ThePlayersSessionFillsTheSameTable()
    {
        var wearers = new PowerArmorWearers();
        wearers.Enter("player", "left over from the last game");
        var session = new PowerArmorSession(_ => true, _ => false, new PlayerItems());
        wearers.Track(session, "player");

        session.Enter(session.Frame("frame"));
        Assert.Equal("frame", wearers.FrameOf("player"));
        session.Exit();
        Assert.Null(wearers.FrameOf("player"));
    }

    [Fact]
    public void AParkedSuitSomeoneElseIsWearingIsNotThePlayersLastParked()
    {
        var wearers = new PowerArmorWearers();
        var session = new PowerArmorSession(_ => true, _ => false, new PlayerItems());
        wearers.Track(session, "player");
        var frame = session.Frame("frame");
        session.Enter(frame);
        session.Exit();
        frame.Placement = new PowerArmorPlacement("cell", 0, 0, 0, 0);
        Assert.Same(frame, session.LastParked);

        wearers.Enter("raider", "frame");
        Assert.Null(session.LastParked);
        wearers.Exit("raider");
        Assert.Null(session.LastParked);
    }

    [Fact]
    public void AFailedFusionCoreLookupIsRetriedOnTheNextEntry()
    {
        var items = new PlayerItems();
        items.Add("core", 2);
        var readable = false;
        var session = new PowerArmorSession(_ => true, _ => readable, items);
        Assert.Equal(0, session.FusionCoreCount());

        readable = true;
        session.Enter(session.Frame("frame"));
        Assert.Equal(2, session.FusionCoreCount());
    }

    [Fact]
    public void AFailedFusionCoreLookupIsNotCachedAsNotACore()
    {
        var items = new PlayerItems();
        items.Add("core", 2);
        bool? answer = null;
        var session = new PowerArmorSession(_ => true, _ => answer, items);
        session.Enter(session.Frame("frame"));
        Assert.Equal(0, session.FusionCoreCount());

        answer = true;
        Assert.Equal(2, session.FusionCoreCount());
        items.Add("core", 1);
        Assert.Equal(3, session.FusionCoreCount());
    }

    [Fact]
    public void TheHudReadsItsInterfaceSettingsFromTheGameIni()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name switch
        {
            "fPAEmergencyLightBlinkPercent:Interface" => 0.4,
            "uPAEmergencyLIghtBlinkTimer:Interface" => 250L,
            _ => null,
        };
        try
        {
            var settings = PowerArmorHudSettings.Read(new ObjectModStackTests.FakeNames());
            Assert.Equal(0.4, settings.LowCoreThreshold, 6);
            Assert.Equal(250, settings.EmergencyLightBlinkTimerMs);
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void AnActorThatSpawnsInASuitWearsItUntilItStepsOut()
    {
        var wearers = new PowerArmorWearers();

        Assert.True(wearers.Wears("soldier", spawnsInSuit: true));
        Assert.False(wearers.Wears("settler", spawnsInSuit: false));

        wearers.Exit("soldier");
        wearers.StepOut("soldier");
        Assert.False(wearers.Wears("SOLDIER", spawnsInSuit: true));

        wearers.Enter("soldier", "frame");
        Assert.True(wearers.Wears("soldier", spawnsInSuit: true));

        wearers.Exit("soldier");
        Assert.True(wearers.Wears("soldier", spawnsInSuit: true));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, null)]
    public void OnlyAnActorWithAFrameIsKnownNotToWearTheSuit(bool wearing, bool hasFrame, bool? expected) =>
        Assert.Equal(expected, PowerArmorConditions.Answer(Perk, new HashSet<FormKey> { Perk }, wearing, hasFrame));

    [Fact]
    public void AFormTheSuitDoesNotCarryStaysUnanswered() =>
        Assert.Null(PowerArmorConditions.Answer(new FormKey("Test.esm", 0x801), new HashSet<FormKey> { Perk }, true, true));

    [Theory]
    [InlineData(0u, true)]
    [InlineData(1u, false)]
    public void OnlyARowAboutTheActorItselfIsAnswered(uint runOn, bool known)
    {
        var function = ConditionFunctions.HasPerk;
        RadicleCondition[] rows = [new(0, 0, function, 0, 0x800, 0, runOn, 0, -1, null, null)];
        ConditionRule[] rules = [new(0, 0, function, runOn, 0)];
        ConditionInput[] inputs = [PackageConditionValues.Unknown];

        PackageStateConditions.Fill(Tree(), rows, rules, inputs, _ => null, _ => true);

        Assert.Equal(known, inputs[0].Known);
    }

    [Fact]
    public void ATravelInASequenceLeadsIntoItsActivate()
    {
        var tree = Tree(
            Node("Stacked", PackageBranchType.Stacked, 1, 4),
            Node("Sequence", PackageBranchType.Sequence, 2, 3),
            Node("Travel", PackageBranchType.Procedure),
            Node("Activate", PackageBranchType.Procedure),
            Node("Travel", PackageBranchType.Procedure));

        Assert.Equal("Travel", PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True).Leaf?.Name);
        Assert.Same(tree.Nodes[3], PackageTreeConditions.StepAfter(tree, tree.Nodes[2], _ => RuleVerdict.True));
        Assert.Null(PackageTreeConditions.StepAfter(tree, tree.Nodes[4], _ => RuleVerdict.True));
    }

    [Fact]
    public void AnActivateStepIsRunOnItsOwn()
    {
        var tree = Tree(Node("Stacked", PackageBranchType.Stacked, 1), Node("Activate", PackageBranchType.Procedure));

        Assert.Equal("Activate", PackageTreeConditions.SelectLeaf(tree, forced: false, _ => RuleVerdict.True).Leaf?.Name);
    }

    [Theory]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 5)]
    [InlineData(true, true, 6)]
    [InlineData(false, false, 6)]
    public void ThePowerArmorTravelTreePicksItsBranchFromWantedAndWorn(bool wanted, bool spawnsInSuit, int expected)
    {
        var tree = Tree(
            Node("Stacked", PackageBranchType.Stacked, 1, 4, 6),
            Gated(1, 2, 3),
            Node("Travel", PackageBranchType.Procedure),
            Node("Activate", PackageBranchType.Procedure),
            Gated(2, 5),
            Node("Sit", PackageBranchType.Procedure),
            Node("Travel", PackageBranchType.Procedure));
        var worn = new PowerArmorWearers().Wears("soldier", spawnsInSuit);
        bool Passes(int rows) => rows == 1 ? !wanted && worn : wanted && !worn;

        var leaf = PackageTreeConditions.SelectLeaf(tree, forced: false, rows => Passes(rows.Count) ? RuleVerdict.True : RuleVerdict.False).Leaf;

        Assert.Same(tree.Nodes[expected], leaf);
    }

    private static PackageProcedureNode Node(string name, PackageBranchType type, params nuint[] children) =>
        new(type == PackageBranchType.Procedure, name, 0, (uint)children.Length, null, 0, 0, children, type,
            null, null, Array.Empty<byte>(), Array.Empty<BehaviorCondition>());

    private static PackageProcedureNode Gated(int rows, params nuint[] children) =>
        new(false, "Sequence", 0, (uint)children.Length, null, 0, 0, children, PackageBranchType.Sequence,
            null, null, Array.Empty<byte>(), Enumerable.Repeat(new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null), rows).ToArray());

    private static PackageProcedureTree Tree(params PackageProcedureNode[] nodes) =>
        new(true, 0, 0, null, Array.Empty<PackageProcedureInput>(), nodes, 3, null, false);
}
