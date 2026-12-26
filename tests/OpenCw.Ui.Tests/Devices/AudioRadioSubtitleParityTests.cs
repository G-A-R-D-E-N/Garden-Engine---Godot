using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCw.Ui.Tests;
using Xunit;

namespace OpenCw.Ui.Tests.Devices;

public sealed class AudioRadioSubtitleParityTests
{
    private sealed class FixedVariationHost(Func<string, bool>? allows = null) : ISoundVariationHost
    {
        public int PickIndex(int count) => 0;
        public double NextVariationUnit() => 0.0;
        public double FrequencyFactor(int shift) => 1.0;
        public bool Allows(string gate) => allows is null || allows(gate);
    }

    [Fact]
    public void CompoundSndrPicksHighestVolumeAudibleChildAtListenerDistance()
    {
        var closeModel = new OutputModel(true, 1f, new DistanceFade(0f, 0f, default, 0f, 10f, new FadeCurve(1f, 0.66f, 0.33f, 0f)));
        var farModel = new OutputModel(true, 1f, new DistanceFade(0f, 0f, default, 0f, 50f, new FadeCurve(1f, 0.8f, 0.5f, 0f)));
        var closeChild = new SoundShotFacts("close", ["close.wav"], AttenuationDb: 0, Gate: "allow", Output: closeModel);
        var farChild = new SoundShotFacts("far", ["far.wav"], AttenuationDb: 6, Gate: "allow", Output: farModel);
        var deniedChild = new SoundShotFacts("denied", ["denied.wav"], AttenuationDb: 0, Gate: "deny", Output: farModel);
        var compound = new SoundShotFacts("compound", [], Children: [deniedChild, farChild, closeChild]);

        var pool = new SoundVariationPool();
        var host = new FixedVariationHost(g => g == "allow");

        var nearShot = pool.Plan(compound, host, listenerDistanceMeters: 1.0);
        Assert.NotNull(nearShot);
        Assert.Equal("close.wav", nearShot!.Value.File);

        var midShot = pool.Plan(compound, host, listenerDistanceMeters: 15.0);
        Assert.NotNull(midShot);
        Assert.Equal("far.wav", midShot!.Value.File);

        var outOfRangeShot = pool.Plan(compound, host, listenerDistanceMeters: 60.0);
        Assert.Null(outOfRangeShot);
    }

    [Fact]
    public void SoundCategoryMixHonorsFlagsMenuVolumeParentAttenuationAndTimedSnapshots()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("Master", null, StaticVolume: 1.0));
        mix.Define(new SoundCategoryFacts("Sfx", "Master", StaticVolume: 0.8, Flags: SoundCategoryFlags.MuteWhenSubmerged, DefaultMenuVolume: 0.5));
        mix.Define(new SoundCategoryFacts("World", "Sfx", StaticVolume: 1.0, Flags: SoundCategoryFlags.PauseInMenuImmediate));

        Assert.Equal(0.8, mix.Volume("Sfx"), 6);
        mix.SetParentAttenuation("Master", 0.5);
        Assert.Equal(0.4, mix.Volume("Sfx"), 6);

        mix.Submerged = true;
        Assert.Equal(0.0, mix.Volume("Sfx"), 6);
        mix.Submerged = false;

        mix.InMenu = true;
        Assert.Equal(0.2, mix.Volume("Sfx"), 6);
        Assert.Equal(0.0, mix.Volume("World"), 6);
        mix.InMenu = false;

        mix.BeginSnapshotTransition(new Dictionary<string, double> { ["Sfx"] = 0.25 }, durationSeconds: 2.0);
        Assert.True(mix.SnapshotTransitionActive);
        mix.StepSnapshotTransition(1.0);
        Assert.Equal(0.4 * 0.625, mix.Volume("Sfx"), 4);
        mix.StepSnapshotTransition(1.0);
        Assert.False(mix.SnapshotTransitionActive);
        Assert.Equal(0.4 * 0.25, mix.Volume("Sfx"), 6);
    }

    [Fact]
    public void RadioTransmitterRangeAndRepeatersComputeBestSignalAndGateAvailability()
    {
        var station = new RadioStationFacts(
            "tx", "quest", 98.0,
            MinWeakDistance: 100, MaxWeakDistance: 300,
            TransmitterX: 0, TransmitterY: 0,
            Repeaters: [new RadioRepeaterFacts(1000, 0, MinWeakDistance: 50, MaxWeakDistance: 250)]);

        var broadcaster = new RadioBroadcaster();
        broadcaster.Register(station);
        broadcaster.Tune("tx");

        Assert.Equal(1.0, broadcaster.SignalStrengthAt("tx", 50, 0), 6);
        Assert.Equal(0.5, broadcaster.SignalStrengthAt("tx", 200, 0), 6);
        Assert.Equal(0.0, broadcaster.SignalStrengthAt("tx", 500, 0), 6);
        Assert.False(broadcaster.IsAvailableAt("tx", 500, 0));
        Assert.Equal(RadioRoute.OffAir, broadcaster.RouteAtPosition("quest", 500, 0));

        Assert.Equal(0.5, broadcaster.SignalStrengthAt("tx", 1150, 0), 6);
        Assert.True(broadcaster.IsAvailableAt("tx", 1150, 0));
        Assert.True(broadcaster.InRangeAt(98.0, 1150, 0));
        Assert.Equal(RadioRoute.Broadcast, broadcaster.RouteAtPosition("quest", 1150, 0));

        // Inner == outer clamps outer to inner + 1.0 instead of returning unlimited 1.0.
        Assert.Equal(0.0, RadioSignal.Strength(100, 100, false, 105), 6);
        Assert.Equal(0.5, RadioSignal.Strength(100, 100, false, 100.5), 6);
    }

    [Fact]
    public void RadioStationsBuildReadsRepeatersAndFeedsRadioModel()
    {
        var reader = new FakeRecordReader();
        reader.Add("q1", "QUST").Aliases.Add(new AliasDisplay("tx1", "msg1"));
        reader.Add("msg1", "MESG", name: "Diamond City Radio");
        var tx = reader.Add("tx1", "REFR");
        tx.Scalars[RadioStations.FrequencyPath] = "98.0";
        tx.Scalars[RadioStations.MinWeakDistancePath] = "100";
        tx.Scalars[RadioStations.MaxWeakDistancePath] = "200";
        tx.Scalars[RadioStations.TransmitterXPath] = "0";
        tx.Scalars[RadioStations.TransmitterYPath] = "0";
        tx.Links["XLKR"] = ["rep1"];
        var rep = reader.Add("rep1", "REFR");
        rep.Scalars[RadioStations.TransmitterXPath] = "1000";
        rep.Scalars[RadioStations.TransmitterYPath] = "0";
        rep.Scalars[RadioStations.MinWeakDistancePath] = "50";
        rep.Scalars[RadioStations.MaxWeakDistancePath] = "150";

        var station = Assert.Single(RadioStations.Build(reader, ["q1"]));
        Assert.NotNull(station.Repeaters);
        Assert.Single(station.Repeaters!);

        var model = new RadioModel([station]);
        model.Play("tx1");
        model.SetListenerPosition(500, 0);
        Assert.Equal(0.0, model.SignalStrength);
        Assert.False(model.IsStationInRange(station));

        model.SetListenerPosition(1100, 0);
        Assert.Equal(0.5, model.SignalStrength!.Value, 6);
        Assert.True(model.IsStationInRange(station));
        Assert.Equal(0.5, model.BroadcastGain, 6);
        Assert.Equal(0.5, model.StaticGain, 6);
    }

    [Fact]
    public void SubtitlesHonorDialogueVsGeneralTogglesPriorityEvictionAndForceDistanceBypass()
    {
        var queue = new SubtitleQueue(s => s.Length * 10, 400, maxActive: 1) { FadeSeconds = 0, MaxSubtitleDistance = 500 };

        queue.GeneralEnabled = false;
        queue.DialogueEnabled = true;
        queue.Add("Ambient chatter", "Settler", seconds: 2, conversation: false, distance: 100);
        Assert.Empty(queue.Visible);

        queue.Add("Dialogue line", "Codsworth", seconds: 2, conversation: true, distance: 100);
        Assert.Single(queue.Visible);
        Assert.Equal("Codsworth", queue.Visible[0].Speaker);

        queue.Clear();
        queue.GeneralEnabled = true;
        queue.ShowSubtitle(new SubtitleRequest { Text = "Low prio", Speaker = "Guard", Seconds = 5, Priority = SubtitlePriority.Low, Distance = 100 });
        Assert.Equal("Guard", Assert.Single(queue.Visible).Speaker);

        // Priority > 0 evicts priority 0 entries.
        queue.ShowSubtitle(new SubtitleRequest { Text = "Normal ambient", Speaker = "Settler", Seconds = 5, Priority = SubtitlePriority.Ambient, Distance = 100 });
        Assert.Equal("Settler", Assert.Single(queue.Visible).Speaker);
        Assert.Equal(0, queue.PendingCount);

        // Beyond distance cutoff is rejected unless Priority == Force (3).
        queue.Clear();
        queue.ShowSubtitle(new SubtitleRequest { Text = "Too far", Speaker = "FarNpc", Seconds = 2, Priority = SubtitlePriority.SpokenToPlayer, Distance = 1000 });
        Assert.Empty(queue.Visible);
        queue.ShowSubtitle(new SubtitleRequest { Text = "Forced broadcast", Speaker = "Announcer", Seconds = 2, Priority = SubtitlePriority.Force, Distance = 5000 });
        Assert.Equal("Announcer", Assert.Single(queue.Visible).Speaker);

        // During dialogue, ambient speakers not in dialogue are filtered out.
        queue.Clear();
        queue.SetDialogueContext(true, currentSpeaker: "Preston");
        queue.ShowSubtitle(new SubtitleRequest { Text = "Random passerby", Speaker = "Settler", Seconds = 2, Conversation = false, Distance = 100 });
        Assert.Empty(queue.Visible);
        queue.ShowSubtitle(new SubtitleRequest { Text = "Preston speaks", Speaker = "Preston", Seconds = 2, Conversation = true, Distance = 100 });
        Assert.Equal("Preston", Assert.Single(queue.Visible).Speaker);
    }

    [Fact]
    public void CompoundSelectionSkipsHistoryForLosingCandidatesAndPreservesNestedEffectiveVolume()
    {
        var nearFade = new OutputModel(true, 1f, new DistanceFade(0f, 0f, default, 0f, 100f, new FadeCurve(1f, 1f, 1f, 1f)));
        var quietNestedFade = new OutputModel(true, 1f, new DistanceFade(0f, 0f, default, 0f, 100f, new FadeCurve(0.01f, 0.01f, 0.01f, 0.01f)));
        var loudA = new SoundShotFacts("A", ["a0.wav", "a1.wav"], AttenuationDb: 0, Output: nearFade);
        var quieterB = new SoundShotFacts("B", ["b0.wav"], AttenuationDb: 6, Output: nearFade);
        var pool = new SoundVariationPool();
        var host = new FixedVariationHost();

        // First call: A wins with a0.wav -> history for A is 0.
        var first = pool.Plan(new SoundShotFacts("root", [], Children: [loudA, quieterB]), host, listenerDistanceMeters: 1.0);
        Assert.Equal("a0.wav", first!.Value.File);
        Assert.Equal(0, pool.LastIndex("A"));

        // Second call: B wins (louder at this distance) -> A's candidate must NOT advance A's history.
        var loudB = new SoundShotFacts("B", ["b0.wav"], AttenuationDb: 0, Output: nearFade);
        var quieterA = new SoundShotFacts("A", ["a0.wav", "a1.wav"], AttenuationDb: 12, Output: nearFade);
        var second = pool.Plan(new SoundShotFacts("root", [], Children: [quieterA, loudB]), host, listenerDistanceMeters: 1.0);
        Assert.Equal("b0.wav", second!.Value.File);
        Assert.Equal(0, pool.LastIndex("A"));

        // Third call: A wins again -> selects a1.wav (not a0.wav).
        var third = pool.Plan(new SoundShotFacts("root", [], Children: [loudA, quieterB]), host, listenerDistanceMeters: 1.0);
        Assert.Equal("a1.wav", third!.Value.File);
        Assert.Equal(1, pool.LastIndex("A"));

        // Nested compound with 0 dB leaf at 0.01 gain (-40 dB effective) loses to direct leaf at -10 dB (gain 1.0).
        var nestedLeaf = new SoundShotFacts("nestedLeaf", ["nested.wav"], AttenuationDb: 0, Output: quietNestedFade);
        var nestedCompound = new SoundShotFacts("nested", [], Children: [nestedLeaf]);
        var directLeaf = new SoundShotFacts("direct", ["direct.wav"], AttenuationDb: 10, Output: nearFade);
        var winner = pool.Plan(new SoundShotFacts("outer", [], Children: [nestedCompound, directLeaf]), host, listenerDistanceMeters: 10.0);
        Assert.NotNull(winner);
        Assert.Equal("direct.wav", winner!.Value.File);
        Assert.Null(pool.LastIndex("nestedLeaf"));
    }

    [Fact]
    public void SoundCategoryMixSeparatesStartMenuOnlyFromOrdinaryMenus()
    {
        var mix = new SoundCategoryMix();
        mix.Define(new SoundCategoryFacts("PausedInAny", null, StaticVolume: 1.0, Flags: SoundCategoryFlags.PauseInMenuImmediate));
        mix.Define(new SoundCategoryFacts("StartOnly", null, StaticVolume: 1.0, Flags: SoundCategoryFlags.StartMenuOnly));

        mix.InMenu = true;
        mix.InStartMenu = false;
        Assert.Equal(0.0, mix.Volume("PausedInAny"), 6);
        Assert.Equal(1.0, mix.Volume("StartOnly"), 6);

        mix.InStartMenu = true;
        Assert.Equal(0.0, mix.Volume("StartOnly"), 6);
    }

    [Fact]
    public void AllowOutOfRangeLoopsPreservesPersistentLoopingLeavesAndCompoundFallback()
    {
        var shortFade = new OutputModel(true, 1f, new DistanceFade(0f, 0f, default, 0f, 20f, new FadeCurve(1f, 0.5f, 0f, 0f)));
        var oneShot = new SoundShotFacts("shot", ["shot.wav"], Looping: false, Output: shortFade);
        var loop = new SoundShotFacts("loop", ["loop.wav"], Looping: true, Output: shortFade);
        var compound = new SoundShotFacts("compound", [], Children: [oneShot, loop]);
        var pool = new SoundVariationPool();
        var host = new FixedVariationHost();

        Assert.Null(pool.Plan(oneShot, host, listenerDistanceMeters: 50.0, allowOutOfRangeLoops: true));
        Assert.Null(pool.Plan(loop, host, listenerDistanceMeters: 50.0, allowOutOfRangeLoops: false));

        var persistentLeaf = pool.Plan(loop, host, listenerDistanceMeters: 50.0, allowOutOfRangeLoops: true);
        Assert.NotNull(persistentLeaf);
        Assert.Equal("loop.wav", persistentLeaf!.Value.File);

        var persistentCompound = pool.Plan(compound, host, listenerDistanceMeters: 50.0, allowOutOfRangeLoops: true);
        Assert.NotNull(persistentCompound);
        Assert.Equal("loop.wav", persistentCompound!.Value.File);
    }
}
