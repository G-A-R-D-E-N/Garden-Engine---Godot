namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using Xunit;

public sealed class LiftHandoverTests
{
    private sealed class Lift : IAnimationClips, IAnimationSink
    {
        public readonly List<string> Log = [];

        public AnimationClip? Find(string refKey, string animation) => animation switch
        {
            "DelayStage" => new AnimationClip(animation, 10f, [new AnimationKey(6.57f, "AnimFinish"), new AnimationKey(6.58f, "SameFrame"), new AnimationKey(10f, "end")]),
            "stage8" => new AnimationClip(animation, 18.67f, [new AnimationKey(7.53f, "FadeToBlack")]),
            _ => null,
        };

        public ReferenceBehaviourGraph? Graph(string refKey) => new(6,
            new Dictionary<int, string> { [8] = "DelayStage", [7] = "stage8" },
            [new(6, "DelayStage", 8), new(8, "AnimFinish", 7)]);

        public void Started(string refKey, AnimationClip clip) => Log.Add("start " + clip.Name);

        public void Ended(string refKey, AnimationClip clip, bool completed) => Log.Add((completed ? "end " : "cut ") + clip.Name);
    }

    [Fact]
    public void TheDescentStartsAtTheHandoverKeyNotWhenTheWaitClipEnds()
    {
        var lift = new Lift();
        var animations = new ReferenceAnimations(lift, lift);
        Assert.True(animations.Play("lift", "DelayStage"));

        var handover = animations.Advance(6.6);
        Assert.Equal(["start DelayStage", "end DelayStage", "start stage8"], lift.Log);
        Assert.Contains(handover.Events, raised => raised.Name == "SameFrame");
        Assert.DoesNotContain(handover.Events, raised => raised.Name == "end");

        var step = animations.Advance(8);
        Assert.Contains(step.Events, raised => raised.Name == "FadeToBlack");
        Assert.Equal(3, lift.Log.Count);
    }

    [Fact]
    public void ALongStepPastTheClipEndDoesNotRaiseTheEndKeyOfTheHandedOverClip()
    {
        var animations = new ReferenceAnimations(new Lift());
        Assert.True(animations.Play("lift", "DelayStage"));

        var names = animations.Advance(10).Events.Select(raised => raised.Name).ToList();

        Assert.Contains("SameFrame", names);
        Assert.DoesNotContain("end", names);
    }
}
}
