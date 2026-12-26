namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class PapyrusVmSaveTests : HostFixture
{
    private static readonly PapyrusOwnerId OwnerA = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000A1:Test.esm");
    private static readonly PapyrusOwnerId OwnerB = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000B2:Test.esm");
    private static readonly PapyrusOwnerId SenderOwner = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000C3:Test.esm");

    private sealed class Clips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => new("Idle", 2f, Array.Empty<AnimationKey>());
    }

    private IScriptHost NewHost() => Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
        TestHosts.Stub("ScriptObject", null),
        new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\n")));

    private static ScriptInstance Attach(IScriptHost host, PapyrusOwnerId? owner) => host.Attach("Plain", null, owner);

    private static (ReferenceAnimations Animations, ScriptUpdateQueue Updates) Tables() =>
        (new ReferenceAnimations(new Clips()), new ScriptUpdateQueue());

    [Fact]
    public void AnimationAndSingleUpdateRegistrationsRoundTripOntoTheLiveInstance()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (beforeAnimations, beforeUpdates) = Tables();
        var sender = PapyrusValue.FromObject(new EngineObjectReference(SenderOwner));
        Assert.True(beforeAnimations.Register(instance, sender, "0000C3:Test.esm", "Latch"));
        Assert.True(beforeUpdates.Register(instance));
        Assert.True(beforeUpdates.RegisterGameTime(instance));
        var sections = PapyrusVmSave.Sections(beforeAnimations, beforeUpdates);
        Assert.Contains(PapyrusVmSave.SectionName, sections.Keys);

        var snapshot = PapyrusVmSave.Read(sections);
        Assert.NotNull(snapshot);
        Assert.Equal(OwnerA.Key, snapshot!.Animations[0].Owner);
        Assert.Equal("Plain", snapshot.Animations[0].Script);
        Assert.Equal("0000C3:Test.esm", snapshot.Animations[0].SourceKey);
        Assert.Equal("Latch", snapshot.Animations[0].EventName);
        Assert.Equal(SenderOwner.Key, snapshot.Animations[0].SenderIdentity);
        Assert.Equal(2, snapshot.Updates.Count);
        Assert.Contains(snapshot.Updates, update => !update.GameTime);
        Assert.Contains(snapshot.Updates, update => update.GameTime);

        var (afterAnimations, afterUpdates) = Tables();
        Assert.Equal(0, PapyrusVmSave.Restore(snapshot, host.Instances, afterAnimations, afterUpdates));
        var restored = Assert.Single(afterAnimations.AnimationRegistrations);
        Assert.Same(instance, restored.Instance);
        Assert.Equal("0000C3:Test.esm", restored.SourceKey);
        Assert.Equal("Latch", restored.EventName);
        Assert.Equal(SenderOwner.Key, restored.SenderIdentity);
        Assert.Equal(new[] { instance }, afterUpdates.Pending);
        Assert.Equal(new[] { instance }, afterUpdates.PendingGameTime);
        Assert.Equal(sections[PapyrusVmSave.SectionName], PapyrusVmSave.Sections(afterAnimations, afterUpdates)[PapyrusVmSave.SectionName]);
    }

    [Fact]
    public void APlainRefSenderIdentityRoundTripsWithoutAnOwner()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (animations, updates) = Tables();
        Assert.True(animations.Register(instance, PapyrusValue.FromObject(new EngineObjectReference("0000D4:Test.esm")), "0000D4:Test.esm", "Done"));
        var snapshot = PapyrusVmSave.Capture(animations, updates);
        Assert.Equal("0000D4:Test.esm", Assert.Single(snapshot.Animations).SenderIdentity);

        var (restoredAnimations, restoredUpdates) = Tables();
        Assert.Equal(0, PapyrusVmSave.Restore(PapyrusVmSave.Deserialize(PapyrusVmSave.Serialize(snapshot)), host.Instances, restoredAnimations, restoredUpdates));
        Assert.Equal("0000D4:Test.esm", Assert.Single(restoredAnimations.AnimationRegistrations).SenderIdentity);
    }

    [Fact]
    public void AnEmptySenderIdentityRoundTripsAsTheSourceKey()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (animations, updates) = Tables();
        Assert.True(animations.Register(instance, PapyrusValue.None, "0000E5:Test.esm", "Done"));
        var snapshot = PapyrusVmSave.Capture(animations, updates);
        Assert.Equal("", Assert.Single(snapshot.Animations).SenderIdentity);

        var (restoredAnimations, restoredUpdates) = Tables();
        Assert.Equal(0, PapyrusVmSave.Restore(snapshot, host.Instances, restoredAnimations, restoredUpdates));
        Assert.Equal("0000E5:Test.esm", Assert.Single(restoredAnimations.AnimationRegistrations).SenderIdentity);
    }

    [Fact]
    public void TheFirstSenderForASourceAndEventIsTheOneThatSurvivesARoundTrip()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (animations, updates) = Tables();
        Assert.True(animations.Register(instance, PapyrusValue.FromObject(new EngineObjectReference(SenderOwner)), "0000C3:Test.esm", "Latch"));
        Assert.True(animations.Register(instance, PapyrusValue.FromObject(new EngineObjectReference(OwnerB)), "0000C3:Test.esm", "Latch"));
        var snapshot = PapyrusVmSave.Capture(animations, updates);
        Assert.Equal(1, snapshot.Animations.Count);
        Assert.Equal(SenderOwner.Key, snapshot.Animations[0].SenderIdentity);

        var (restoredAnimations, restoredUpdates) = Tables();
        Assert.Equal(0, PapyrusVmSave.Restore(snapshot, host.Instances, restoredAnimations, restoredUpdates));
        Assert.Equal(SenderOwner.Key, Assert.Single(restoredAnimations.AnimationRegistrations).SenderIdentity);
    }

    [Fact]
    public void ARegistrationWhoseScriptIsNotLiveIsDroppedAndCounted()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (beforeAnimations, beforeUpdates) = Tables();
        Assert.True(beforeAnimations.Register(instance, PapyrusValue.None, "sender", "Latch"));
        Assert.True(beforeUpdates.Register(instance));
        var snapshot = PapyrusVmSave.Capture(beforeAnimations, beforeUpdates);

        var otherHost = NewHost();
        Attach(otherHost, OwnerB);
        var (afterAnimations, afterUpdates) = Tables();
        Assert.Equal(2, PapyrusVmSave.Restore(snapshot, otherHost.Instances, afterAnimations, afterUpdates));
        Assert.Equal(0, afterAnimations.Registered);
        Assert.Empty(afterUpdates.Pending);
    }

    [Fact]
    public void ARegistrationOnADetachedInstanceIsNotSaved()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (animations, updates) = Tables();
        Assert.True(animations.Register(instance, PapyrusValue.None, "sender", "Latch"));
        Assert.True(updates.Register(instance));
        instance.Detached = true;

        var snapshot = PapyrusVmSave.Capture(animations, updates);

        Assert.Empty(snapshot.Animations);
        Assert.Empty(snapshot.Updates);
        Assert.Empty(animations.AnimationRegistrations);
        Assert.Empty(updates.Pending);
    }

    [Fact]
    public void AScriptWithNoOwnerCannotBeNamedSoItIsNotSaved()
    {
        var host = NewHost();
        var instance = Attach(host, null);
        var (animations, updates) = Tables();
        Assert.True(animations.Register(instance, PapyrusValue.None, "sender", "Latch"));
        Assert.True(updates.Register(instance));

        var snapshot = PapyrusVmSave.Capture(animations, updates);

        Assert.Empty(snapshot.Animations);
        Assert.Empty(snapshot.Updates);
    }

    [Fact]
    public void RestoringReplacesThePreviousRegistrations()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var (animations, updates) = Tables();
        Assert.True(animations.Register(instance, PapyrusValue.None, "sender", "Latch"));
        Assert.True(updates.Register(instance));
        Assert.True(updates.RegisterGameTime(instance));

        Assert.Equal(0, PapyrusVmSave.Restore(PapyrusVmSnapshot.Empty, host.Instances, animations, updates));

        Assert.Equal(0, animations.Registered);
        Assert.Empty(updates.Pending);
        Assert.Empty(updates.PendingGameTime);
    }

    [Fact]
    public void AnEmptySaveStillWritesTheSectionSoALoadCanTellItFromAnOlderSave()
    {
        var (animations, updates) = Tables();

        Assert.Contains(PapyrusVmSave.SectionName, PapyrusVmSave.Sections(animations, updates).Keys);
        Assert.Null(PapyrusVmSave.Read(new Dictionary<string, byte[]>()));
        Assert.True(PapyrusVmSave.Deserialize(PapyrusVmSave.Serialize(PapyrusVmSnapshot.Empty)).IsEmpty);
    }

    [Fact]
    public void DuplicateEntriesAndOverCapacitySectionsAreRejected()
    {
        const string animation = "{\"owner\":\"o\",\"script\":\"s\",\"source\":\"src\",\"event\":\"E\",\"sender\":\"\"}";
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize($"{{\"version\":1,\"animations\":[{animation},{animation}],\"updates\":[]}}"));
        const string update = "{\"owner\":\"o\",\"script\":\"s\",\"gameTime\":false}";
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize($"{{\"version\":1,\"animations\":[],\"updates\":[{update},{update}]}}"));
        var entries = string.Join(",", Enumerable.Range(0, ReferenceAnimations.RegistrationCapacity + 1)
            .Select(i => $"{{\"owner\":\"o{i}\",\"script\":\"s\",\"source\":\"src\",\"event\":\"E\",\"sender\":\"\"}}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize($"{{\"version\":1,\"animations\":[{entries}],\"updates\":[]}}"));
        var updates = string.Join(",", Enumerable.Range(0, ScriptUpdateQueue.Capacity * 2 + 1)
            .Select(i => $"{{\"owner\":\"u{i}\",\"script\":\"s\",\"gameTime\":false}}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize($"{{\"version\":1,\"animations\":[],\"updates\":[{updates}]}}"));
    }

    [Fact]
    public void MalformedSectionsAreRejected()
    {
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("not json"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":2,\"animations\":[],\"updates\":[]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[{\"owner\":\"o\",\"script\":\"s\",\"source\":\"src\",\"sender\":\"\"}],\"updates\":[]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[{\"owner\":\"o\",\"script\":\"s\",\"source\":\"src\",\"event\":\"\",\"sender\":\"\"}],\"updates\":[]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[{\"owner\":\"o\",\"script\":\"s\",\"source\":\"src\",\"event\":\"E\"}],\"updates\":[]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[],\"updates\":[{\"owner\":\"o\",\"script\":\"s\",\"gameTime\":1}]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[],\"updates\":[{\"owner\":\"\",\"script\":\"s\",\"gameTime\":false}]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[]}"));
        Assert.Throws<FormatException>(() => PapyrusVmSave.Deserialize("{\"version\":1,\"version\":1,\"animations\":[],\"updates\":[]}"));
    }

    [Fact]
    public void TheSameUpdateInBothClockDomainsIsNotADuplicate()
    {
        var snapshot = PapyrusVmSave.Deserialize("{\"version\":1,\"animations\":[],\"updates\":[{\"owner\":\"o\",\"script\":\"s\",\"gameTime\":false},{\"owner\":\"o\",\"script\":\"s\",\"gameTime\":true}]}");

        Assert.Equal(2, snapshot.Updates.Count);
    }

    [Fact]
    public void UndoActorsStageClearRoundTripsAnimationsAndUpdates()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var customEvents = new CustomEventRegistry();
        var (animations, updates) = Tables();
        var attackTiming = new AttackTiming();
        var tables = new RestoredStateTables(timers, gameTimers, registrations, customEvents, animations, attackTiming) { Updates = updates };
        var sender = PapyrusValue.FromObject(new EngineObjectReference(SenderOwner));
        Assert.True(animations.Register(instance, sender, "0000C3:Test.esm", "Latch"));
        Assert.True(updates.Register(instance, 2.5));
        Assert.True(updates.RegisterGameTime(instance, 1.5));

        var captured = RestoredStateOperations.CaptureScriptEvents(tables, animations, updates);
        animations.Clear();
        updates.Clear();

        RestoredStateOperations.UndoActorsStageClear(new UndoActorsStageClearContext(captured, host.Instances, tables));

        var restored = Assert.Single(animations.AnimationRegistrations);
        Assert.Same(instance, restored.Instance);
        Assert.Equal(SenderOwner.Key, restored.SenderIdentity);
        var pending = Assert.Single(updates.Scheduled);
        Assert.Same(instance, pending.Instance);
        Assert.Equal(2.5, pending.Remaining, 3);
        var pendingGame = Assert.Single(updates.ScheduledGameTime);
        Assert.Same(instance, pendingGame.Instance);
        Assert.Equal(1.5, pendingGame.Remaining, 3);
    }

    [Fact]
    public void ScriptUpdateQueueDrainDeliversDueUpdatesAndDropsMissingHandlers()
    {
        var host = Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
            TestHosts.Stub("ScriptObject", null),
            TestHosts.Stub("Probe", null, "Function Fired(int value) global native"),
            new ScriptSpec("Ticker", "Scriptname Ticker extends ScriptObject\nEvent OnUpdate()\n    Probe.Fired(1)\nEndEvent\n"),
            new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\n")));
        var fired = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Fired"), args => { fired.Add(args[0].Integer); return PapyrusValue.None; });
        var ticker = host.Attach("Ticker", null, OwnerA);
        var plain = host.Attach("Plain", null, OwnerB);
        Assert.True(host.Initialize(ticker).Completed);
        Assert.True(host.Initialize(plain).Completed);
        var updates = new ScriptUpdateQueue();
        Assert.True(updates.Register(ticker, 1.0));
        Assert.True(updates.Register(plain, 1.0));

        Assert.Equal(0, updates.Drain(host, 0.5, 0.0));
        Assert.Equal(2, updates.Pending.Count);

        Assert.Equal(1, updates.Drain(host, 0.6, 0.0));
        Assert.Equal(new long[] { 1 }, fired);
        Assert.Empty(updates.Pending);
    }

    [Fact]
    public void AGameTimeSingleUpdateIsCountedInGameHours()
    {
        var host = Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
            TestHosts.Stub("ScriptObject", null),
            TestHosts.Stub("Probe", null, "Function Fired(int value) global native"),
            new ScriptSpec("Sleeper", "Scriptname Sleeper extends ScriptObject\nEvent OnUpdateGameTime()\n    Probe.Fired(1)\nEndEvent\n")));
        var fired = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Fired"), args => { fired.Add(args[0].Integer); return PapyrusValue.None; });
        var sleeper = host.Attach("Sleeper", null, OwnerA);
        Assert.True(host.Initialize(sleeper).Completed);
        var updates = new ScriptUpdateQueue();
        Assert.True(updates.RegisterGameTime(sleeper, 1.0));

        Assert.Equal(0, updates.Drain(host, 3600, 0.5));
        Assert.Equal(0.5, Assert.Single(updates.ScheduledGameTime).Remaining, 3);

        Assert.Equal(1, updates.Drain(host, 0, 0.6));
        Assert.Equal(new long[] { 1 }, fired);
        Assert.Empty(updates.PendingGameTime);
    }
}
}
