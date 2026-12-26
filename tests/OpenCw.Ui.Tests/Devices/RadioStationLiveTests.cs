using System;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;
using PipBoyTrack = OpenCommonwealth.Services.Ui.PipBoy.RadioBroadcastTrack;
using RadioBroadcastTrack = OpenCommonwealth.Services.Audio.RadioBroadcastTrack;

namespace OpenCw.Ui.Tests
{
    public class RadioStationLiveTests
    {
        private static RadioStationFacts Facts(double frequency = 98.0) =>
            new("0010:Q.esm", "0001:Q.esm", frequency, 100, 300, false,
                [
                    new RadioBroadcastTrack("0030:Q.esm", SoundId: "0032:Q.esm", Text: "A song", IsMusicTrack: true),
                    new RadioBroadcastTrack("0040:Q.esm", SoundId: "0042:Q.esm", Text: "News", IsDjCommentary: true),
                ]);

        private static RadioStation PipBoyStation() =>
            new("0010:Q.esm", "Test Station", new RadioStationPresentation(), new RadioStationBroadcast(new RadioTuning(98.0), new RadioSignalProfile(100, 300)));

        [Fact]
        public void Signal_crossfade_between_broadcast_and_static()
        {
            var at150 = RadioPlaybackPlanner.PlanPipBoy(Facts(), 150, false, 0);
            var at300 = RadioPlaybackPlanner.PlanPipBoy(Facts(), 300, false, 0);
            var muted = RadioPlaybackPlanner.PlanPipBoy(Facts(), 150, true, 0);

            Assert.NotNull(at150);
            Assert.Equal(0.75, at150!.SignalStrength);
            Assert.Equal(0.75, at150.BroadcastGain);
            Assert.Equal(0.25, at150.StaticGain);
            Assert.Equal("0032:Q.esm", at150.SoundId);
            Assert.True(at150.IsAudible);
            Assert.Equal(0.0, at300!.BroadcastGain);
            Assert.Equal(1.0, at300.StaticGain);
            Assert.False(at300.IsAudible);
            Assert.Equal(0.0, muted!.BroadcastGain);
            Assert.Equal(0.0, muted.StaticGain);
        }

        [Fact]
        public void Tuning_by_frequency_switches_tracks()
        {
            var radio = new RadioBroadcaster();
            radio.Register(Facts(98.0));
            radio.Register(new RadioStationFacts("0011:Q.esm", "0002:Q.esm", 91.5, 50, 250, false));

            Assert.True(radio.TuneFrequency(91.52));
            Assert.Equal("0011:Q.esm", radio.Tuned);
            Assert.Equal(91.5, radio.TunedFrequency);
            Assert.False(radio.TuneFrequency(77));
            Assert.Equal("0011:Q.esm", radio.Tuned);

            var world = new WorldRadioReceiver("0099:Q.esm", [Facts(98.0)]);
            world.SetOn(true);
            Assert.True(world.TuneFrequency(98.0));
            var plan = world.Plan(200, 1);
            Assert.NotNull(plan);
            Assert.Equal("0042:Q.esm", plan!.SoundId);
            Assert.True(plan.Track!.IsDjCommentary);
        }

        [Fact]
        public void World_receiver_toggle_and_spatial_attenuation()
        {
            var receiver = new WorldRadioReceiver("0099:Q.esm", [Facts()]);
            Assert.False(receiver.IsOn);
            Assert.True(receiver.Toggle());
            Assert.True(receiver.IsOn);
            Assert.True(receiver.Tune("0010:Q.esm"));

            var near = receiver.Plan(100, 0);
            var far = receiver.Plan(300, 0);
            Assert.NotNull(near);
            Assert.NotNull(far);
            Assert.Equal(1.0, near!.BroadcastGain);
            Assert.Equal(0.0, far!.BroadcastGain);
            Assert.Equal(1.0, far.StaticGain);
            Assert.True(receiver.Toggle());
            Assert.False(receiver.IsOn);
            var off = receiver.Plan(100, 0);
            Assert.NotNull(off);
            Assert.Equal(0.0, off!.BroadcastGain);
            Assert.Equal(0.0, off.StaticGain);

            double spatial = RadioPlaybackPlanner.SpatialGain(100, 0.01);
            Assert.InRange(spatial, 0.36, 0.37);
            Assert.Equal(0.5 * spatial, RadioPlaybackPlanner.EffectiveStrength(0.5, 100, 0.01));
            Assert.Equal(RadioPlaybackPlanner.SilentDb, RadioPlaybackPlanner.GainDb(0));
            Assert.Equal(0f, RadioPlaybackPlanner.GainDb(1));
        }

        [Fact]
        public void PipBoy_model_reports_static_and_broadcast_gains()
        {
            var model = new RadioModel([PipBoyStation()]);
            model.Play("0010:Q.esm");
            model.SetListenerDistance(200);
            Assert.Equal(0.5, model.BroadcastGain);
            Assert.Equal(0.5, model.StaticGain);
            Assert.True(model.IsAudible);
            Assert.Contains("BROADCAST 50%", model.NowPlayingLines);
            model.SetListenerDistance(300);
            Assert.Equal(0.0, model.BroadcastGain);
            Assert.Equal(1.0, model.StaticGain);
            Assert.False(model.IsAudible);
            Assert.Contains("STATIC", model.NowPlayingLines);
            model.SetMuted(true);
            Assert.False(model.IsAudible);
            Assert.Equal(0.0, model.StaticGain);
        }

        [Fact]
        public void Missing_records_degrade_to_no_station_and_no_plan()
        {
            var records = new FakeRecordReader();
            Assert.Empty(RadioStations.Build(records, ["9999:Q.esm"]));
            Assert.Null(RadioPlaybackPlanner.PlanPipBoy(null, 100, false, 0));
            Assert.Null(RadioPlaybackPlanner.PlanWorld(null, true, 1, 0));
            var empty = new WorldRadioReceiver("0099:Q.esm", []);
            Assert.False(empty.TuneFrequency(98));
            Assert.Null(empty.Plan(100, 0));
            var model = new RadioModel([]);
            Assert.Null(model.Play("0010:Q.esm"));
            Assert.Empty(model.PlayingTracks);
        }

        [Fact]
        public void Receivers_join_a_station_part_way_through_its_current_line()
        {
            var air = new RadioTimeline<string>();
            air.Publish("QuestA", "line one", "song", 10, false);
            air.Advance(4);

            var joined = air.Current("questa");
            Assert.NotNull(joined);
            Assert.Equal("song", joined!.Clip);
            Assert.Equal(4.0, joined.Offset);
            Assert.False(joined.IsVoice);
            Assert.Equal(joined.Serial, air.Current("QuestA")!.Serial);

            air.Stop("QuestA", "another line");
            Assert.NotNull(air.Current("QuestA"));
            air.Advance(6);
            Assert.Null(air.Current("QuestA"));

            air.Publish("QuestA", "line two", "news", 3, true);
            Assert.NotEqual(joined.Serial, air.Current("QuestA")!.Serial);
            air.Stop("QuestA", "line two");
            Assert.Null(air.Current("QuestA"));
            Assert.Null(air.Current(null));
        }

        [Fact]
        public void A_missing_response_leaves_another_scenes_line_on_air()
        {
            var air = new RadioTimeline<string>();
            air.Publish("QuestA", "scene one", "news", 10, true);
            var serial = air.Current("QuestA")!.Serial;

            air.Publish("QuestA", "scene two", null, 10, true);
            Assert.Equal(serial, air.Current("QuestA")?.Serial);
            Assert.Null(air.Stop("QuestA", "scene two"));

            air.Publish("QuestA", "scene one", null, 10, true);
            Assert.Null(air.Current("QuestA"));

            air.Publish("QuestA", "scene one", "weather", 10, true);
            Assert.Equal(air.Current("QuestA")!.Serial, air.Stop("QuestA", "scene one"));
        }

        [Fact]
        public void Build_uses_record_receiver_and_broadcast_tracks()
        {
            var records = new FakeRecordReader();
            records.Add("0001:Q.esm", "QUST").Aliases.Add(new AliasDisplay("0010:Q.esm", "0020:Q.esm"));
            records.Records["0001:Q.esm"].Broadcasts =
            [
                new RadioBroadcastFacts("0030:Q.esm", "0031:Q.esm", "0032:Q.esm", "A song", true, false),
                new RadioBroadcastFacts("0040:Q.esm", null, null, "News", false, true),
            ];
            records.Add("0010:Q.esm", "REFR").Receiver = new RadioReceiverFacts("0010:Q.esm", 98.0, 100, 300, false);
            records.Add("0020:Q.esm", "MESG", name: "Test Station");

            var station = Assert.Single(RadioStations.Build(records, ["0001:Q.esm"]));
            Assert.Equal(98.0, station.Frequency);
            Assert.Equal(2, station.Tracks!.Count);
            Assert.Equal(new PipBoyTrack("0030:Q.esm", "0031:Q.esm", "0032:Q.esm", "A song", true, false), station.Tracks[0]);
        }

        [Theory]
        [InlineData(-1.0, double.NaN, null, null)]
        [InlineData(double.PositiveInfinity, 250.0, null, 250.0)]
        [InlineData(120.0, double.NegativeInfinity, 120.0, null)]
        [InlineData(100.0, 300.0, 100.0, 300.0)]
        public void Build_normalizes_negative_and_non_finite_weak_distances(double minWeak, double maxWeak, double? expectedMin, double? expectedMax)
        {
            var records = new FakeRecordReader();
            records.Add("0001:Q.esm", "QUST").Aliases.Add(new AliasDisplay("0010:Q.esm", "0020:Q.esm"));
            records.Add("0010:Q.esm", "REFR").Receiver = new RadioReceiverFacts("0010:Q.esm", 98.0, minWeak, maxWeak, false);
            records.Add("0020:Q.esm", "MESG", name: "Test Station");

            var station = Assert.Single(RadioStations.Build(records, ["0001:Q.esm"]));
            Assert.Equal(expectedMin, station.MinWeakDistance);
            Assert.Equal(expectedMax, station.MaxWeakDistance);
        }
    }
}
