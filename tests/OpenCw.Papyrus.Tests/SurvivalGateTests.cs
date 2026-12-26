using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

[CollectionDefinition(nameof(SurvivalGateTests), DisableParallelization = true)]
[Collection(nameof(SurvivalGateTests))]
public sealed class SurvivalGateTests : IDisposable
{
    public SurvivalGateTests() { ConfigureDifficulty(); GameDifficulty.Set("normal"); SurvivalGate.Reset(); }
    public void Dispose() { ConfigureDifficulty(); GameDifficulty.Set("normal"); SurvivalGate.Reset(); }

    private static void ConfigureDifficulty() => GameDifficulty.Configure(
        new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", 5);

    [Theory]
    [InlineData("very_easy", 0), InlineData("easy", 1), InlineData("normal", 2)]
    [InlineData("hard", 3), InlineData("very_hard", 4), InlineData("survival", 5)]
    public void ChoiceMapsToTheFo4DifficultyIndex(string choice, int expected)
    {
        ConfigureDifficulty();
        Assert.Equal(5, GameDifficulty.SurvivalIndex);
        Assert.Equal(5, GameDifficulty.FromChoice("survival"));
        Assert.Equal(expected, GameDifficulty.FromChoice(choice));
        GameDifficulty.Set(choice);
        Assert.Equal(expected, GameDifficulty.Current);
        Assert.Equal(expected == 5, GameDifficulty.IsSurvival);
        GameDifficulty.Set("normal");
    }

    [Fact]
    public void SetIndexClampsOutOfRangeAndSurvivalRefusalsTrackDifficultyAndBed()
    {
        ConfigureDifficulty();
        SurvivalGate.Reset();
        GameDifficulty.Set("normal");
        var seen = new List<int>();
        void Handler(int d) => seen.Add(d);
        GameDifficulty.Changed += Handler;
        try { GameDifficulty.SetIndex(5); GameDifficulty.SetIndex(5); GameDifficulty.SetIndex(99); GameDifficulty.SetIndex(-3); }
        finally { GameDifficulty.Changed -= Handler; }
        Assert.Equal(new[] { 5, 2 }, seen);
        Assert.Equal(GameDifficulty.DefaultIndex, GameDifficulty.Current);
        Assert.Equal(2, GameDifficulty.DefaultIndex);

        GameDifficulty.Set("survival");
        Assert.False(SurvivalGate.AtBed);
        Assert.NotNull(SurvivalGate.SaveRefusal(bedSave: false));
        Assert.Null(SurvivalGate.SaveRefusal(bedSave: true));
        Assert.NotNull(SurvivalGate.AutosaveRefusal());
        Assert.NotNull(SurvivalGate.FastTravelRefusal());
        Assert.NotNull(SaveGate.SurvivalSaveRefusal(bedSave: false));
        Assert.Null(SaveGate.SurvivalSaveRefusal(bedSave: true));
        Assert.NotNull(SaveGate.SurvivalAutosaveRefusal());

        SurvivalGate.SetAtBed(true);
        Assert.True(SurvivalGate.AtBed);
        Assert.Null(SurvivalGate.SaveRefusal(bedSave: false));
        Assert.Null(SaveGate.SurvivalSaveRefusal(bedSave: false));
        SurvivalGate.NoteBedSleepCompleted(8492.25);
        Assert.False(SurvivalGate.AtBed);
        Assert.Equal(8492.25, SurvivalGate.LastBedSleepStopDays);
        Assert.NotNull(SurvivalGate.SaveRefusal(bedSave: false));
        Assert.Null(SurvivalGate.SaveRefusal(bedSave: true));
        SurvivalGate.NoteBedSleepCompleted(double.NaN);
        Assert.Equal(8492.25, SurvivalGate.LastBedSleepStopDays);
        Assert.False(SurvivalGate.AtBed);

        GameDifficulty.Set("normal");
        Assert.False(SurvivalGate.AtBed);
        Assert.Null(SurvivalGate.SaveRefusal(bedSave: false));
        Assert.Null(SurvivalGate.AutosaveRefusal());
        Assert.Null(SurvivalGate.FastTravelRefusal());
    }

    [Fact]
    public void FastTravelServicesEnforceSurvivalGate()
    {
        GameDifficulty.Set("survival");
        Assert.Contains("bed", SurvivalGate.SaveRefusal(bedSave: false)!);
        Assert.Null(SurvivalGate.SaveRefusal(bedSave: true));

        var ft = new FastTravelState(_ => new MapMarkerState(true, true));
        Assert.True(ft.SurvivalBlocked);
        Assert.False(ft.EffectiveEnabled);
        var query = new WorldQueryService();
        Assert.True(query.RegisterMapMarker("000001:Fallout4.esm", visible: true, canTravel: true));
        Assert.False(query.CanFastTravelToMarker("000001:Fallout4.esm"));
        Assert.False(query.RequestLiveFastTravel("000001:Fallout4.esm"));
        var input = new InputLayerService();
        Assert.False(input.IsFastTravelEnabled());
        Assert.True(input.SetFastTravelEnabled(true));
        Assert.False(input.IsFastTravelEnabled());
        Assert.True(input.SetFastTravelEnabled(false));

        GameDifficulty.Set("normal");
        Assert.Null(SurvivalGate.SaveRefusal(bedSave: false));
        Assert.True(ft.EffectiveEnabled);
        Assert.True(input.SetFastTravelEnabled(true));
        Assert.True(input.IsFastTravelEnabled());
    }

    [Fact]
    public void ConfigureWithoutExplicitSurvivalIndexPreservesSurvivalGate()
    {
        GameDifficulty.Configure(
            new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", survivalIndex: null);
        Assert.Equal(5, GameDifficulty.SurvivalIndex);
        GameDifficulty.Set("survival");
        Assert.True(GameDifficulty.IsSurvival);
        GameDifficulty.Set("normal");
    }
}

[Collection(nameof(SurvivalGateTests))]
public sealed class SurvivalTimeSkipTests : HostFixture
{
    private static void ConfigureDifficulty() => GameDifficulty.Configure(
        new[] { "very_easy", "easy", "normal", "hard", "very_hard", "survival" }, "normal", 5);

    private readonly List<(double Start, double End)> _spans = new();

    private (IScriptHost Host, EventRegistrations Registrations) Build(List<string> seen)
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForPlayerSleep() native", "Function RegisterForPlayerWait() native",
                "Function UnregisterForPlayerWait() native",
                "Event OnPlayerSleepStart(float afSleepStartTime, float afDesiredSleepEndTime, ObjectReference akBed)\nEndEvent",
                "Event OnPlayerSleepStop(bool abInterrupted, ObjectReference akBed)\nEndEvent",
                "Event OnPlayerWaitStart(float afWaitStartTime, float afDesiredWaitEndTime)\nEndEvent",
                "Event OnPlayerWaitStop(bool abInterrupted)\nEndEvent"),
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Probe", null,
                "Function Span(string asWhat, float afStart, float afEnd) global native",
                "Function Stop(string asWhat, bool abInterrupted, ObjectReference akBed) global native"),
            new ScriptSpec("Sleeper",
                "Scriptname Sleeper extends ScriptObject\nEvent OnInit()\nRegisterForPlayerWait()\nRegisterForPlayerSleep()\nEndEvent\n" +
                "Event OnPlayerSleepStart(float s, float e, ObjectReference b)\nProbe.Span(\"sleep start\", s, e)\nEndEvent\n" +
                "Event OnPlayerSleepStop(bool i, ObjectReference b)\nProbe.Stop(\"sleep stop\", i, b)\nEndEvent\n" +
                "Event OnPlayerWaitStart(float s, float e)\nProbe.Span(\"wait start\", s, e)\nEndEvent\n" +
                "Event OnPlayerWaitStop(bool i)\nProbe.Stop(\"wait stop\", i, None)\nEndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Span"), a => { seen.Add($"{a[0].Text}"); _spans.Add((a[1].Real, a[2].Real)); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Probe", "Stop"), a => { seen.Add($"{a[0].Text} {(a[1].Flag ? "interrupted" : "done")}"); return PapyrusValue.None; });
        var regs = new EventRegistrations();
        Assert.Equal(14, new EventRegistrationNativeAdapters(host, gate, regs).Bind().Bound);
        var listener = host.Attach("Sleeper");
        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        return (host, regs);
    }

    [Fact]
    public void SurvivalAllowsWaitRefusesBedlessSleepAndQueuesBedSaveOnlyWhenUninterrupted()
    {
        ConfigureDifficulty();
        GameDifficulty.Set("normal"); SurvivalGate.Reset();
        var seen = new List<string>();
        var (host, regs) = Build(seen);
        var bedSaves = 0;
        var skip = new TimeSkip(new GameCalendar(new DateOnly(2287, 10, 23), 22.0, 20.0), regs, host, bedRefusal: LiveTimeSkip.SurvivalRefusal, bedSaveRequested: () => bedSaves++);
        GameDifficulty.Set("survival");
        try
        {
            Assert.Null(skip.Begin(TimeSkipKind.Wait, 2));
            Assert.True(skip.Step(10));
            Assert.Equal(0, bedSaves);
            Assert.NotNull(skip.Begin(TimeSkipKind.Sleep, 2));
            var bed = PapyrusValue.FromObject(new EngineObjectReference("0A7D33:Fallout4.esm") { ScriptType = "ObjectReference" });
            Assert.Null(skip.Begin(TimeSkipKind.Sleep, 1, bed));
            Assert.True(skip.Step(10));
            Assert.Equal(1, bedSaves);
            Assert.Contains("sleep stop done", seen);
            Assert.Null(skip.Begin(TimeSkipKind.Sleep, 8, bed));
            Assert.True(skip.Interrupt());
            Assert.Equal(1, bedSaves);
            Assert.Contains("sleep stop interrupted", seen);
        }
        finally { GameDifficulty.Set("normal"); SurvivalGate.Reset(); }
    }

    [Fact]
    public void ADialogSleepRaisesTheSleepEventsAroundTheSkippedHours()
    {
        var seen = new List<string>();
        var (host, regs) = Build(seen);
        LiveTimeSkip.Pass(regs, host, TimeSkipKind.Sleep, 1, 8, PapyrusValue.None, () => seen.Add("hours passed"));
        Assert.Equal(new[] { "sleep start", "hours passed", "sleep stop done" }, seen);
        var span = Assert.Single(_spans);
        Assert.Equal(1.0, span.Start, 4);
        Assert.Equal(1.0 + 8 / 24.0, span.End, 4);
    }

    [Fact]
    public void ADialogWaitRaisesTheWaitEventsAroundTheSkippedHours()
    {
        var seen = new List<string>();
        var (host, regs) = Build(seen);
        LiveTimeSkip.Pass(regs, host, TimeSkipKind.Wait, 1, 8, PapyrusValue.None, () => seen.Add("hours passed"));
        Assert.Equal(new[] { "wait start", "hours passed", "wait stop done" }, seen);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(double.NaN)]
    public void ADialogSleepOutsideTheMenuHoursRaisesNoEventsAndPassesNoTime(double hours)
    {
        var seen = new List<string>();
        var (host, regs) = Build(seen);
        LiveTimeSkip.Pass(regs, host, TimeSkipKind.Sleep, 1, hours, PapyrusValue.None, () => seen.Add("hours passed"));
        Assert.Empty(seen);
    }

    [Fact]
    public void ASurvivalDialogSleepWithoutABedRaisesNoEventsAndPassesNoTime()
    {
        ConfigureDifficulty();
        GameDifficulty.Set("survival");
        SurvivalGate.Reset();
        try
        {
            var seen = new List<string>();
            var (host, regs) = Build(seen);
            LiveTimeSkip.Pass(regs, host, TimeSkipKind.Sleep, 1, 8, PapyrusValue.None, () => seen.Add("hours passed"));
            Assert.Empty(seen);
        }
        finally { GameDifficulty.Set("normal"); SurvivalGate.Reset(); }
    }

    [Fact]
    public void BedSleepAdvancesCalendarBeforeBedSaveRuns()
    {
        ConfigureDifficulty();
        GameDifficulty.Set("survival");
        SurvivalGate.Reset();
        try
        {
            var seen = new List<string>();
            var (host, regs) = Build(seen);
            var calendar = new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 20.0);
            var order = new List<string>();
            calendar.Moved += _ => order.Add($"clock:{calendar.TotalHours:0}");
            var skip = LiveTimeSkip.Create(calendar, regs, host, null, slot =>
            {
                order.Add($"save:{slot}:{calendar.TotalHours:0}");
                return true;
            });
            var bed = PapyrusValue.FromObject(new EngineObjectReference("0A7D33:Fallout4.esm") { ScriptType = "ObjectReference" });
            Assert.Null(LiveTimeSkip.BeginAndComplete(skip, TimeSkipKind.Sleep, 4, bed, null));
            Assert.Equal(new[] { "clock:14", "save:bed:14" }, order);
        }
        finally { GameDifficulty.Set("normal"); SurvivalGate.Reset(); }
    }

    [Fact]
    public void MapMarkerStoreCachesBaseReadsIncludingNullsWithoutPollutingSaveEntries()
    {
        int calls = 0;
        var store = new MapMarkerStore(key =>
        {
            calls++;
            return key.Equals("000001:Fallout4.esm", StringComparison.OrdinalIgnoreCase)
                ? new MapMarkerState(false, false, false)
                : null;
        });

        Assert.Equal(new MapMarkerState(false, false, false), store.Marker("000001:Fallout4.esm"));
        Assert.Equal(new MapMarkerState(false, false, false), store.Marker("000001:fallout4.esm"));
        Assert.Null(store.Marker("000002:Fallout4.esm"));
        Assert.Null(store.Marker("000002:fallout4.esm"));
        Assert.Equal(2, calls);
        Assert.Empty(store.Entries);

        Assert.True(store.Discover("000001:Fallout4.esm"));
        Assert.Equal(new MapMarkerState(true, false, true), store.Marker("000001:Fallout4.esm"));
        Assert.Single(store.Entries);
        Assert.Equal(2, calls);

        store.Clear();
        Assert.Empty(store.Entries);
        Assert.Equal(new MapMarkerState(false, false, false), store.Marker("000001:Fallout4.esm"));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void MapMarkerStoreDoesNotCacheTransientReadFailures()
    {
        int calls = 0;
        var store = new MapMarkerStore(key =>
        {
            calls++;
            return calls == 1
                ? (false, null)
                : (true, new MapMarkerState(true, true, false));
        });

        Assert.Null(store.Marker("000003:Fallout4.esm"));
        Assert.Equal(new MapMarkerState(true, true, false), store.Marker("000003:Fallout4.esm"));
        Assert.Equal(new MapMarkerState(true, true, false), store.Marker("000003:Fallout4.esm"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void SurvivalWhitelistAllowsDestinationAndDisablingMarkerRevokesIt()
    {
        ConfigureDifficulty();
        SurvivalGate.Reset();
        GameDifficulty.Set("survival");
        try
        {
            const string whitelisted = "000100:Fallout4.esm";
            const string blocked = "000200:Fallout4.esm";
            var ft = new FastTravelState(_ => new MapMarkerState(true, true));
            ft.SetSurvivalFastTravelAllowed(whitelisted, true);

            Assert.Null(SurvivalGate.FastTravelRefusal(whitelisted));
            Assert.NotNull(SurvivalGate.FastTravelRefusal(blocked));

            var query = new WorldQueryService();
            Assert.True(query.RegisterMapMarker(whitelisted, visible: true, canTravel: true));
            Assert.True(query.RegisterMapMarker(blocked, visible: true, canTravel: true));
            Assert.True(query.CanFastTravelToMarker(whitelisted));
            Assert.False(query.CanFastTravelToMarker(blocked));

            Assert.True(ft.SetMarkerTravel(whitelisted, false));
            Assert.NotNull(SurvivalGate.FastTravelRefusal(whitelisted));
            Assert.False(query.CanFastTravelToMarker(whitelisted));
        }
        finally
        {
            GameDifficulty.Set("normal");
            SurvivalGate.Reset();
        }
    }

    [Fact]
    public void LiveActorValueServiceReportsClampedDamageRestoreAndPermanentDeltas()
    {
        var seen = new List<(string Actor, string Value, ActorValueModifierKind Kind, double Delta)>();
        var overlay = new ActorValueOverlay();
        var runtime = new OpenCommonwealth.Services.Papyrus.LiveServices.LiveActorRuntime(
            new ActorRuntimeOverlay(),
            ActorValueModified: (actor, value, kind, delta) => seen.Add((actor, value, kind, delta)));
        var service = new OpenCommonwealth.Services.Papyrus.LiveServices.LiveActorValueService(
            new ActorStateService(),
            overlay,
            new ActiveMagicEffects(),
            (string _, string _, out string reason) => { reason = ""; return 0.0; },
            new OpenCommonwealth.Services.Papyrus.LiveServices.LiveActorHosts(Runtime: runtime),
            value => string.Equals(value, "Fatigue", StringComparison.OrdinalIgnoreCase));

        Assert.True(service.DamageActorValue("000014:Fallout4.esm", "Fatigue", 12));
        Assert.True(service.RestoreActorValue("000014:Fallout4.esm", "Fatigue", 5));
        Assert.True(service.RestoreActorValue("000014:Fallout4.esm", "Fatigue", 50));
        Assert.True(service.RestoreActorValue("000014:Fallout4.esm", "Fatigue", 10));
        Assert.True(service.ModifyActorValue("000014:Fallout4.esm", "Fatigue", ActorValueModifierKind.Permanent, 3));

        Assert.Equal(
            new[]
            {
                ("000014:Fallout4.esm", "Fatigue", ActorValueModifierKind.Damage, -12.0),
                ("000014:Fallout4.esm", "Fatigue", ActorValueModifierKind.Damage, 5.0),
                ("000014:Fallout4.esm", "Fatigue", ActorValueModifierKind.Damage, 7.0),
                ("000014:Fallout4.esm", "Fatigue", ActorValueModifierKind.Permanent, 3.0),
            },
            seen);
    }
}
