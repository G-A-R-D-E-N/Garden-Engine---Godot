using System;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class KillIdlesTests
{
    private const string Folder = "meshes/actors/character/behaviors";
    private const string Graph = "Actors\\Character\\Behaviors\\RaiderRootBehavior.hkx";
    private const byte Equal = 0;
    private const byte Less = 4 << 5;

    [Theory]
    [InlineData(10, "first")]
    [InlineData(90, "second")]
    public void RandomPercentConditionChoosesAmongKillIdlesInSiblingOrder(double roll, string expected)
    {
        KillIdle[] idles =
        [
            new("kill", "action", null, Graph, null, [Row(KillIdles.ShouldAttackKill, Equal, 1)]),
            new("second", "kill", "first", Graph, "pa_Second", []),
            new("first", "kill", null, Graph, "pa_First", [Row(77, Less, 50)]),
        ];

        var picked = KillIdles.Select(idles, "action", Folder, row => row.Row.Function == 77 ? roll : 1, _ => null, _ => true);

        Assert.Equal(expected, picked?.Key);
    }

    [Fact]
    public void IdlesOutsideAShouldAttackKillBranchOrAnotherRigAreNotKillMoves()
    {
        KillIdle[] idles =
        [
            new("plain", "action", null, Graph, "pa_Plain", []),
            new("creature", "action", "plain", "Actors\\Deathclaw\\Behaviors\\Root.hkx", "pa_Claw", [Row(KillIdles.ShouldAttackKill, Equal, 1)]),
        ];

        Assert.Null(KillIdles.Select(idles, "action", Folder, _ => 1, _ => null, _ => true));
    }

    [Fact]
    public void AnIdleWhoseConditionsCouldNotBeReadIsNotPicked()
    {
        KillIdle[] idles =
        [
            new("kill", "action", null, Graph, null, [Row(KillIdles.ShouldAttackKill, Equal, 1)]),
            new("unread", "kill", null, Graph, "pa_Unread", null),
        ];

        Assert.Null(KillIdles.Select(idles, "action", Folder, _ => 1, _ => null, _ => true));
    }

    [Fact]
    public void KillEventResolvesBothActorsClipsThroughTheStateMachine()
    {
        var graph = PairedGraph("Front_Victim");

        var clips = KillClipResolver.Resolve(graph, "pa_Kill");

        Assert.Equal(("Animations\\Paired\\Attack.hkt", "Animations\\Paired\\Die.hkt"), clips);
        Assert.Equal("meshes/actors/character/animations/paired/die.hkx", KillClipResolver.EntryOf(Folder, clips!.Value.Victim));
        Assert.Null(KillClipResolver.Resolve(PairedGraph("Back_Victim"), "pa_Kill"));
    }

    [Fact]
    public void GetUpClipsAreThePoseMatchingChildrenOfTheGraph()
    {
        var graph = new HkbGraph
        {
            Name = "getup",
            RootNode = 0,
            Events = [],
            Variables = [],
            Nodes =
            [
                new HkbNode(0, "hkbPoseMatchingGenerator", "pose", HkbNodeKind.PoseMatching, 0),
                new HkbNode(1, "hkbClipGenerator", "down", HkbNodeKind.Clip, 0),
                new HkbNode(2, "hkbModifierGenerator", "wrapper", HkbNodeKind.ModifierGenerator, 0),
                new HkbNode(3, "hkbClipGenerator", "up", HkbNodeKind.Clip, 1),
                new HkbNode(4, "hkbClipGenerator", "walk", HkbNodeKind.Clip, 2),
            ],
            StateMachines = [],
            States = [],
            Transitions = [],
            Blenders = [],
            BlendChildren = [],
            Clips = [Clip(1, "Animations\\GetUpFaceDown.hkt"), Clip(3, "Animations\\GetUpFaceUp.hkt"), Clip(4, "Animations\\Walk.hkt")],
            Bindings = [],
            Edges =
            [
                new HkbEdge(0, 1, HkbEdgeRole.BlendChild, 0, 1, true),
                new HkbEdge(0, 2, HkbEdgeRole.BlendChild, 1, 1, true),
                new HkbEdge(2, 3, HkbEdgeRole.Wrapped, 0, 1, false),
            ],
            Effects = [],
            Diagnostics = [],
        };

        Assert.Equal(new[] { "Animations\\GetUpFaceDown.hkt", "Animations\\GetUpFaceUp.hkt" }, GetUpClips.In(graph));
    }

    private static RecordCondition Row(ushort function, byte flags, float value) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), function, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null);

    private static HkbGraph PairedGraph(string victimState) => new()
    {
        Name = "paired",
        RootNode = 0,
        Events = [new HkbEvent("pa_Kill", 0)],
        Variables = [],
        Nodes = [new HkbNode(0, "hkbClipGenerator", "a", HkbNodeKind.Clip, 0), new HkbNode(1, "hkbClipGenerator", "v", HkbNodeKind.Clip, 1)],
        StateMachines = [new HkbStateMachine(0, 0, -1, -1, -1, -1, -1, -1, 0, 0, 0, 2, 0, 1)],
        States = [new HkbState(0, "Front_AttackerLead", 1, 1, true, 0, 0, 0), new HkbState(0, victimState, 2, 1, true, 1, 0, 0)],
        Transitions = [new HkbTransition(0, -1, 0, 1, -1, -1, 0, 0, new HkbTimeInterval(-1, -1, 0, 0), new HkbTimeInterval(-1, -1, 0, 0), -1, default, "", "")],
        Blenders = [],
        BlendChildren = [],
        Clips = [Clip(0, "Animations\\Paired\\Attack.hkt"), Clip(1, "Animations\\Paired\\Die.hkt")],
        Bindings = [],
        Edges = [],
        Effects = [],
        Diagnostics = [],
    };

    private static HkbClip Clip(int node, string animation) => new(node, animation, "", 0, 0, 0, 1, 0, 0, 0, []);
}

}
