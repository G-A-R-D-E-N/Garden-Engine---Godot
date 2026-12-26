namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;

public sealed class AnimationEmittedEventTests
{
    private const string Ref = "000800:Test.esm";
    private const string Other = "000801:Test.esm";
    private const int Rest = 1;
    private const int Run = 2;

    private static readonly HkbTimeInterval Interval = new(-1, -1, 0, 0);

    private static HkbTransition Row(int eventId, int to) =>
        new(0, -1, eventId, to, -1, -1, 0, 0, Interval, Interval, -1, HkbConditionKind.None, "", "");

    private static ReferenceBehaviourGraph Graph(int enterEvent = 3, int triggerEvent = 2, int changeEvent = -1, string payload = "") => ReferenceBehaviourGraph.From(new HkbGraph
    {
        Name = "lever",
        RootNode = 0,
        Events =
        [
            new HkbEvent("Pull", 0), new HkbEvent("Back", 0), new HkbEvent("Clunk", 0),
            new HkbEvent("Entered", 0), new HkbEvent("Left", 0), new HkbEvent("Late", 0),
        ],
        Variables = [],
        Nodes =
        [
            new HkbNode(0, "hkbStateMachine", "root", HkbNodeKind.StateMachine, 0),
            new HkbNode(1, "hkbClipGenerator", "Rest", HkbNodeKind.Clip, 0),
            new HkbNode(2, "hkbClipGenerator", "Run", HkbNodeKind.Clip, 1),
        ],
        StateMachines = [new HkbStateMachine(0, Rest, changeEvent, -1, -1, -1, -1, -1, 0, 0, 0, 2, 0, 2)],
        States =
        [
            new HkbState(0, "RestState", Rest, 1, true, 1, 0, 0),
            new HkbState(0, "RunState", Run, 1, true, 2, 0, 0),
        ],
        Transitions = [Row(0, Run), Row(1, Rest)],
        Blenders = [],
        BlendChildren = [],
        Clips =
        [
            new HkbClip(1, "Rest.hkt", "", 1, 0u, 0f, 1f, 0f, 0f, 0f, []),
            new HkbClip(2, "Run.hkt", "", 0, 0u, 0f, 1f, 0f, 0f, 0f,
            [
                new HkbClipTrigger(1f, triggerEvent, false, false, false),
                new HkbClipTrigger(-0.5f, 5, true, false, false),
                new HkbClipTrigger(0.25f, 4, false, false, true),
            ]),
        ],
        Bindings = [],
        Edges = [],
        Effects = [],
        Notifies = [new HkbNotify(1, false, enterEvent, payload), new HkbNotify(1, true, 4, "")],
        Diagnostics = [],
    })!;

    private sealed class Lever(ReferenceBehaviourGraph graph) : IAnimationClips
    {
        public bool Actor { get; init; }

        public bool Loaded { get; set; } = true;

        public bool Graphless { get; init; }

        public AnimationKey[] Keys { get; init; } = [];

        public AnimationClip? Find(string refKey, string animation) => animation switch
        {
            "Rest.hkx" => new AnimationClip(animation, 4f, Keys, Loops: true),
            "Run.hkx" => new AnimationClip(animation, 2f, Keys),
            _ => null,
        };

        public ReferenceBehaviourGraph? Graph(string refKey) => graph;

        public bool IsActor(string refKey) => Actor;

        public bool Has3D(string refKey) => Loaded;

        public bool HasGraph(string refKey) => !Graphless;
    }

    private static List<string> Advanced(ReferenceAnimations animations, double seconds) =>
        animations.Advance(seconds).Events.Select(raised => raised.Name).ToList();

    [Fact]
    public void TheGraphKeepsStateNotifiesAndClipTriggersThatAreNotAnnotations()
    {
        var events = Graph().EventsOf(Run)!;

        Assert.Equal(new[] { "Entered" }, events.Enter.Select(notify => notify.Name));
        Assert.Equal(new[] { "Left" }, events.Exit.Select(notify => notify.Name));
        Assert.Equal(new[] { "Clunk", "Late" }, events.Triggers.Select(trigger => trigger.Event));
        Assert.Null(Graph().EventsOf(Rest));
    }

    [Fact]
    public void ATriggerIsHeardAtItsTimeAndAnEnterEventOnceOnEntering()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));

        Assert.Equal(new[] { "Entered" }, Advanced(animations, 0.5));
        Assert.Equal(new[] { "Clunk" }, Advanced(animations, 0.6));
        Assert.Equal(new[] { "Late", ReferenceAnimations.DoneEvent }, Advanced(animations, 1.0));
    }

    [Fact]
    public void AnInterruptedClipNeverRaisesItsLaterTriggers()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));
        Advanced(animations, 0.5);

        Assert.True(animations.Play(Ref, "Back"));

        Assert.Equal(new[] { "Left" }, Advanced(animations, 0.6));
        Assert.Empty(Advanced(animations, 3.0));
    }

    [Fact]
    public void ASentNameTheEnteredStateRaisesIsHeardOnce()
    {
        var animations = new ReferenceAnimations(new Lever(Graph(enterEvent: 0)));
        Assert.True(animations.WaitForEvent(Ref, "Pull", 7));
        Assert.True(animations.SendRequest(Ref, "Pull"));

        Assert.Single(animations.Advance(0.1).Events, raised => raised.Name == "Pull");
    }

    [Fact]
    public void ASentTransitionNameIsNotHeardBeforeTheGraphRaisesAnything()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));

        Assert.True(animations.SendRequest(Ref, "Pull"));

        Assert.Empty(animations.Advance(0.5).Wakes);
        Assert.Contains(new AnimationWake(7, true), animations.Advance(0.6).Wakes);
    }

    [Fact]
    public void ASentNameTheGraphDoesNotKnowIsNotHeard()
    {
        var warnings = new List<string>();
        var animations = new ReferenceAnimations(new Lever(Graph())) { Warn = warnings.Add };
        Assert.True(animations.WaitForEvent(Ref, "Unknown", 7));

        animations.SendRequest(Ref, "Unknown");
        animations.SendRequest(Ref, "Unknown");

        Assert.Empty(animations.Advance(1).Wakes);
        Assert.Single(warnings);
    }

    [Fact]
    public void ASentNameWithNoAuthoredSourceReachesRegistrationsButCompletesNoWait()
    {
        var warnings = new List<string>();
        var animations = new ReferenceAnimations(new Lever(Graph())) { Warn = warnings.Add };
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));
        Assert.True(animations.Play(Ref, "Run.hkx", "Clunk", 8));
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));

        Assert.True(animations.SendRequest(Ref, "Clunk"));
        var step = animations.Advance(0.1);

        Assert.Single(step.Events, raised => raised.Name == "Clunk");
        Assert.Empty(step.Wakes);
        Assert.Single(warnings);
    }

    [Fact]
    public void AWaitOnAReferenceWithNo3DIsNotRegistered()
    {
        var warnings = new List<string>();
        var animations = new ReferenceAnimations(new Lever(Graph()) { Loaded = false }) { Warn = warnings.Add };

        Assert.False(animations.WaitForEvent(Ref, "Clunk", 7));
        Assert.Single(warnings);
    }

    [Fact]
    public void AWaitOnAnActorIsNotRegisteredAndWarnsOnce()
    {
        var warnings = new List<string>();
        var actor = new ReferenceAnimations(new Lever(Graph()) { Actor = true }) { Warn = warnings.Add };
        var lever = new ReferenceAnimations(new Lever(Graph()));

        Assert.False(actor.WaitForEvent(Ref, "Clunk", 7));
        Assert.False(actor.WaitForEvent(Ref, "Clunk", 8));
        Assert.True(lever.WaitForEvent(Ref, "Clunk", 9));
        Assert.Single(warnings);
    }

    [Fact]
    public void AWaitOnAReferenceWithNoGraphIsNotRegistered()
    {
        var warnings = new List<string>();
        var animations = new ReferenceAnimations(new Lever(Graph()) { Graphless = true }) { Warn = warnings.Add };

        Assert.False(animations.WaitForEvent(Ref, "Clunk", 7));
        animations.Clear();

        Assert.Empty(animations.Advance(0.1).Wakes);
        Assert.Single(warnings);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ARegistrationNeeds3DAndAGraph(bool loaded, bool graphless)
    {
        var warnings = new List<string>();
        var animations = new ReferenceAnimations(new Lever(Graph()) { Loaded = loaded, Graphless = graphless }) { Warn = warnings.Add };

        Assert.False(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));
        Assert.False(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));

        Assert.Equal(0, animations.Registered);
        Assert.Single(warnings);
    }

    [Fact]
    public void ARestoredRegistrationDoesNotWaitForTheReferenceToLoad()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Loaded = false });

        Assert.True(animations.RegisterRestored(null!, Ref, "Clunk", PapyrusValue.None));

        Assert.Equal(1, animations.Registered);
    }

    [Fact]
    public void UnloadingAReferenceEndsItsWaitsAsNotReachedAndDropsItsRegistrations()
    {
        var clips = new Lever(Graph());
        var animations = new ReferenceAnimations(clips);
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));
        Assert.Empty(animations.Advance(0.1).Wakes);

        clips.Loaded = false;

        Assert.Equal(new[] { new AnimationWake(7, false) }, animations.Advance(0.1).Wakes);
        Assert.Equal(0, animations.Registered);
        Assert.False(animations.Post(Ref, "", "Clunk"));
    }

    [Fact]
    public void ARestoredRegistrationIsDroppedOnlyAfterItsReferenceHasLoadedAndGone()
    {
        var clips = new Lever(Graph()) { Loaded = false };
        var animations = new ReferenceAnimations(clips);
        Assert.True(animations.RegisterRestored(null!, Ref, "Clunk", PapyrusValue.None));

        animations.Advance(0.1);
        Assert.Equal(1, animations.Registered);
        clips.Loaded = true;
        animations.Advance(0.1);
        clips.Loaded = false;
        animations.Advance(0.1);

        Assert.Equal(0, animations.Registered);
    }

    [Fact]
    public void ARestoredRegistrationIsDroppedWhenItsReferenceLoadsWithoutAGraph()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Graphless = true });
        Assert.True(animations.RegisterRestored(null!, Ref, "Clunk", PapyrusValue.None));

        animations.Advance(0.1);

        Assert.Equal(0, animations.Registered);
    }

    [Fact]
    public void PlayAnimationDoesNothingOnAnActor()
    {
        var actor = new ReferenceAnimations(new Lever(Graph()) { Actor = true });
        var lever = new ReferenceAnimations(new Lever(Graph()));

        Assert.False(actor.PlayFromScript(Ref, "Pull"));
        Assert.True(lever.PlayFromScript(Ref, "Pull"));

        Assert.Equal(0, actor.Playing);
        Assert.Equal(1, lever.Playing);
    }

    [Fact]
    public void WaitingPlayOnAnActorDoesNothingAndWarnsOnce()
    {
        var warnings = new List<string>();
        var actor = new ReferenceAnimations(new Lever(Graph()) { Actor = true }) { Warn = warnings.Add };
        var lever = new ReferenceAnimations(new Lever(Graph()));

        Assert.True(actor.RefusesWaitingPlay(Ref, "Pull"));
        Assert.True(actor.RefusesWaitingPlay(Ref, "Pull"));
        Assert.False(lever.RefusesWaitingPlay(Ref, "Pull"));
        Assert.Equal(0, actor.Playing);
        Assert.Single(warnings);
    }

    [Fact]
    public void ASentNameTheRunningClipStillHasAheadIsHeardOnceAtItsTime()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));
        Advanced(animations, 0.5);
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));

        Assert.True(animations.SendRequest(Ref, "Clunk"));

        Assert.Empty(animations.Advance(0.1).Events);
        Assert.Equal(new[] { new AnimationWake(7, true) }, animations.Advance(0.5).Wakes);
        Assert.True(animations.Play(Ref, "Back"));
        Assert.DoesNotContain("Clunk", Advanced(animations, 0.1));
    }

    [Fact]
    public void ASentNameLeftToAClipThatIsCutIsStillHeardOnceAndCompletesNoWait()
    {
        var animations = new ReferenceAnimations(new Lever(Graph(triggerEvent: 0)));
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Pull"));
        Assert.True(animations.WaitForEvent(Ref, "Pull", 7));
        Assert.True(animations.SendRequest(Ref, "Pull"));

        Assert.True(animations.Play(Ref, "Back"));
        var step = animations.Advance(0.1);

        Assert.Single(step.Events, raised => raised.Name == "Pull");
        Assert.Empty(step.Wakes);
        Assert.DoesNotContain(Advanced(animations, 3.0), name => name == "Pull");
    }

    [Fact]
    public void AQueuedNotifyDoesNotCompleteALaterPlaybackOrALaterWait()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));
        Assert.True(animations.WaitForEvent(Ref, "Entered", 7));
        Assert.True(animations.Play(Ref, "Run.hkx", "Entered", 8));

        var step = animations.Advance(0.1);

        Assert.Single(step.Events, raised => raised.Name == "Entered");
        Assert.DoesNotContain(step.Wakes, wake => wake.Token is 7 or 8);
    }

    [Fact]
    public void PostedAndQueuedNotificationsAreDeliveredInTheOrderTheyWereRaised()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.WaitForEvent(Ref, "Entered", 7));
        Assert.True(animations.Play(Ref, "Pull"));
        Assert.True(animations.Play(Ref, "Back"));
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 8));
        Assert.True(animations.Post(Ref, "", "Clunk"));

        var step = animations.Advance(0.1);

        Assert.Equal(new[] { "Entered", "Left", "Clunk" }, step.Events.Select(raised => raised.Name));
        Assert.Equal(new[] { new AnimationWake(7, true), new AnimationWake(8, true) }, step.Wakes);
    }

    [Fact]
    public void ARepeatedSendLeftToACutClipKeepsEachSendInItsPlace()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Late"));
        foreach (var name in new[] { "Clunk", "Late", "Clunk" }) Assert.True(animations.SendRequest(Ref, name));
        Assert.True(animations.Play(Ref, "Back"));

        Assert.Equal(new[] { "Entered", "Clunk", "Late", "Clunk", "Left" }, Advanced(animations, 0.1));
    }

    [Fact]
    public void ASentNameNobodyHearsIsNotOwedByTheClip()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));
        animations.SendRequest(Ref, "Clunk");
        Assert.True(animations.Play(Ref, "Back"));

        Assert.DoesNotContain("Clunk", Advanced(animations, 0.1));
    }

    [Fact]
    public void SendsOwedByAClipAreBoundedApartFromPostedNotifications()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.Play(Ref, "Pull"));
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Clunk"));
        for (var sent = 0; sent <= ReferenceAnimations.PostCapacity; sent++) animations.SendRequest(Ref, "Clunk");

        Assert.Equal(1, animations.Dropped);
        for (var posted = 0; posted < ReferenceAnimations.PostCapacity; posted++) Assert.True(animations.Post(Ref, "", "Clunk"));
        Assert.False(animations.Post(Ref, "", "Clunk"));
    }

    [Fact]
    public void AClearedWaitIsCompletedAsNotReached()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));

        animations.Clear();
        animations.Clear();

        Assert.Equal(new[] { new AnimationWake(7, false) }, animations.Advance(0.1).Wakes);
    }

    [Theory]
    [InlineData("Clunk", "Clunk", "")]
    [InlineData("clunk.Loud.Far", "clunk", "Loud.Far")]
    [InlineData("Whole.Name", "Whole.Name", "")]
    [InlineData("Nope.Clunk", null, null)]
    [InlineData("Nope", null, null)]
    public void AnAnnotationIsSplitAtTheFirstDotWhenOnlyItsFirstPartIsDeclared(string text, string? name, string? payload)
    {
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Clunk", "Whole.Name" };

        var read = ReferenceAnimationEvent.Read(Ref, "", text, declared.Contains);

        Assert.Equal(name, read?.Name);
        Assert.Equal(payload, read?.Payload);
    }

    [Fact]
    public void AClipAnnotationReachesTheListenersOfItsNameAndAnUndeclaredOneReachesNobody()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(0.1f, "Clunk.Loud"), new AnimationKey(0.1f, "Nope")] });
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));
        Assert.True(animations.WaitForEvent(Ref, "Clunk.Loud", 8));
        Assert.True(animations.Play(Ref, "Pull"));

        var step = animations.Advance(0.2);

        Assert.Equal(new[] { new AnimationWake(7, true) }, step.Wakes);
        Assert.DoesNotContain(step.Events, raised => raised.Name == "Nope");
    }

    [Fact]
    public void WithNoDeclaredListAPostedNameIsHeardByItsFirstPartAndByItsWholeText()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.WaitForEvent(Ref, "SoundPlay", 7));
        Assert.True(animations.WaitForEvent(Ref, "SoundPlay.Creak", 8));

        Assert.True(animations.Post(Ref, "", "SoundPlay.Creak"));

        Assert.Equal(new[] { new AnimationWake(7, true), new AnimationWake(8, true) }, animations.Advance(0.1).Wakes);
    }

    [Theory]
    [InlineData("Clunk", "clunk", 1)]
    [InlineData("Clunk.A", "Clunk.B", 2)]
    [InlineData("Clunk.Enter", "Clunk.Exit", 0)]
    public void EqualEventsOfOneUpdateAreSentOnceAndEnterCancelsExit(string first, string second, int heard)
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(0.1f, first), new AnimationKey(0.1f, second)] });
        Assert.True(animations.Play(Ref, "Run.hkx"));

        Assert.Equal(heard, animations.Advance(0.2).Events.Count);
    }

    [Fact]
    public void AStateChangeRaisesTheMachineEventThenTheEnterEventWithItsPayload()
    {
        var animations = new ReferenceAnimations(new Lever(Graph(changeEvent: 2, payload: "Open")));
        Assert.True(animations.Play(Ref, "Pull"));

        Assert.Equal(new[] { "Clunk", "Entered.Open" }, animations.Advance(0.1).Events.Select(raised => raised.Text));
    }

    [Fact]
    public void AOnceOnlyKeyOfALoopingClipIsHeardOnce()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(1f, "Clunk", Once: true), new AnimationKey(2f, "Late")] });
        Assert.True(animations.Play(Ref, "Rest.hkx"));

        Assert.Equal(new[] { "Clunk", "Late" }, Advanced(animations, 4));
        Assert.Equal(new[] { "Late" }, Advanced(animations, 4));
    }

    [Fact]
    public void AnEventRaisedOnEnteringAStateMovesTheGraphOnAndKeepsTheWait()
    {
        var animations = new ReferenceAnimations(new Lever(Graph(enterEvent: 1)));
        Assert.True(animations.Play(Ref, "Pull", "Left", 8));

        var step = animations.Advance(0.1);

        Assert.Equal("Rest.hkx", animations.ActiveGraphClip(Ref));
        Assert.Equal(new[] { "Back", "Left" }, step.Events.Select(raised => raised.Name));
        Assert.Equal(new[] { new AnimationWake(8, true) }, step.Wakes);
    }

    [Fact]
    public void ASyncedWaitResumesWhenBothAcceptedSendsReachTheirEvent()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.PlaySyncedAndWait(Ref, "Pull", "Clunk", Other, "Pull", "Late", 7));

        Assert.Empty(animations.Advance(1.1).Wakes);

        Assert.Equal(new[] { new AnimationWake(7, true) }, animations.Advance(0.5).Wakes);
        Assert.Empty(animations.Advance(1.0).Wakes);
    }

    [Fact]
    public void ASyncedWaitResumesAsNotReachedWhenOneSendWasCutBeforeTheOtherFinished()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        Assert.True(animations.PlaySyncedAndWait(Ref, "Pull", "Clunk", Other, "Pull", "Late", 7));
        Assert.True(animations.Play(Ref, "Back"));

        Assert.Equal(new[] { new AnimationWake(7, false) }, animations.Advance(1.6).Wakes);
    }

    [Fact]
    public void AWaitIsReleasedByAnEventItsOppositeCancels()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(0.1f, "Clunk.Enter"), new AnimationKey(0.1f, "Clunk.Exit")] });
        Assert.True(animations.WaitForEvent(Ref, "Clunk", 7));
        Assert.True(animations.Play(Ref, "Run.hkx"));

        var step = animations.Advance(0.2);

        Assert.Empty(step.Events);
        Assert.Equal(new[] { new AnimationWake(7, true) }, step.Wakes);
    }

    [Fact]
    public void APostedNameMergedWithItsClipAnnotationStillAnswersToItsWholeText()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(0.1f, "Clunk.Loud")] });
        Assert.True(animations.Register(null!, PapyrusValue.None, Ref, "Clunk.Loud"));
        Assert.True(animations.Play(Ref, "Run.hkx"));
        Assert.True(animations.Post(Ref, "", "Clunk.Loud"));

        Assert.True(Assert.Single(animations.Advance(0.2).Events).Is("Clunk.Loud"));
    }

    [Fact]
    public void TextLentToAnAnnotationByAnEarlierPostDoesNotRunALaterContinuation()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(0.1f, "Clunk.Loud")] });
        var host = TestHosts.Create(HostKind.Radicle, TestHosts.Gate(), TestHosts.Stub("ScriptObject", null));
        var ran = 0;
        try
        {
            Assert.True(animations.WaitForEvent(Ref, "Clunk.Loud", 7));
            Assert.True(animations.Post(Ref, "", "Clunk.Loud"));
            Assert.True(animations.PlayThen(Ref, "Pull", "Clunk.Loud", () => ran++));

            animations.Deliver(host, 0.2);

            Assert.Equal(0, ran);
        }
        finally
        {
            TestHosts.Dispose(host);
        }
    }

    [Fact]
    public void TextLentToAnAnnotationByAPostAfterTheContinuationStillRunsIt()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()) { Keys = [new AnimationKey(0.1f, "Clunk.Loud")] });
        var host = TestHosts.Create(HostKind.Radicle, TestHosts.Gate(), TestHosts.Stub("ScriptObject", null));
        var ran = 0;
        try
        {
            Assert.True(animations.PlayThen(Ref, "Pull", "Clunk.Loud", () => ran++));
            Assert.True(animations.WaitForEvent(Ref, "Clunk.Loud", 7));
            Assert.True(animations.Post(Ref, "", "Clunk.Loud"));

            animations.Deliver(host, 0.2);

            Assert.Equal(1, ran);
        }
        finally
        {
            TestHosts.Dispose(host);
        }
    }

    [Fact]
    public void ASyncedWaitCountsOnlyAcceptedSendsAndRefusesActors()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));
        var actor = new ReferenceAnimations(new Lever(Graph()) { Actor = true });

        Assert.True(animations.PlaySyncedAndWait(Ref, "Pull", "Clunk", Other, "Nothing", "Late", 7));
        Assert.Equal(new[] { new AnimationWake(7, true) }, animations.Advance(1.1).Wakes);
        Assert.False(animations.PlaySyncedAndWait(Ref, "Nothing", "Clunk", Other, "Nothing", "Late", 8));
        Assert.False(actor.PlaySyncedAndWait(Ref, "Pull", "Clunk", Other, "Pull", "Late", 9));
        Assert.Equal(0, actor.Playing);
    }

    [Fact]
    public void WaitsAreNotLimitedByTheRegistrationCapacity()
    {
        var animations = new ReferenceAnimations(new Lever(Graph()));

        for (var token = 1; token <= ReferenceAnimations.RegistrationCapacity + 1; token++)
            Assert.True(animations.WaitForEvent(Ref, "Clunk", token));
    }
}
}
