using System;
using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;
using PipBoyTrack = OpenCommonwealth.Services.Ui.PipBoy.RadioBroadcastTrack;

namespace OpenCw.Ui.Tests
{
    public class RadioSignalAndBroadcastTests
    {
        private static RadioStation Station(double? min = 100, double? max = 300, bool ignores = false) =>
            new("0010:Q.esm", "Test Station", new RadioStationPresentation(), new RadioStationBroadcast(new RadioTuning(98.0), new RadioSignalProfile(min, max, ignores)));

        [Theory]
        [InlineData(0, 1.0)]
        [InlineData(100, 1.0)]
        [InlineData(150, 0.75)]
        [InlineData(200, 0.5)]
        [InlineData(300, 0.0)]
        [InlineData(500, 0.0)]
        [InlineData(double.NaN, 1.0)]
        public void Signal_strength_falls_off_linearly_between_the_record_distances(double distance, double expected)
        {
            var station = Station();

            Assert.Equal(expected, station.SignalStrength(distance));
            Assert.Equal(expected, RadioSignal.Strength(100, 300, false, distance));
            Assert.Equal(expected > 0, station.IsAudibleAt(distance));
        }

        [Fact]
        public void Ignores_distance_and_missing_or_degenerate_ranges_are_always_full_strength()
        {
            Assert.Equal(1.0, Station(100, 300, ignores: true).SignalStrength(10_000));
            Assert.Equal(1.0, Station(null, null).SignalStrength(10_000));
            Assert.Equal(1.0, Station(300, 100).SignalStrength(10_000));
            Assert.Equal(1.0, RadioSignal.Strength(100, 300, true, 10_000));
            Assert.Equal(1.0, RadioSignal.Strength(null, 300, false, 10_000));
        }

        [Fact]
        public void The_model_reports_signal_only_with_a_valid_listener_distance()
        {
            var radio = new RadioModel([Station()]);
            radio.Play("0010:Q.esm");

            Assert.Null(radio.SignalStrength);
            Assert.True(radio.IsAudible);

            radio.SetListenerDistance(200);
            Assert.Equal(0.5, radio.SignalStrength);
            Assert.Contains("SIGNAL 50%", radio.NowPlayingLines);

            radio.SetListenerDistance(300);
            Assert.Equal(0.0, radio.SignalStrength);
            Assert.False(radio.IsAudible);

            radio.SetListenerDistance(-1);
            Assert.Null(radio.ListenerDistanceFo4Units);
            radio.SetListenerDistance(double.NaN);
            Assert.Null(radio.ListenerDistanceFo4Units);
        }

        [Fact]
        public void Build_reads_receiver_distances_and_broadcast_tracks_from_the_record_reader()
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
            Assert.Equal(100, station.MinWeakDistance);
            Assert.Equal(300, station.MaxWeakDistance);
            Assert.False(station.IgnoresDistance);
            Assert.Equal(2, station.Tracks!.Count);
            Assert.Equal("0030:Q.esm", station.Tracks[0].TopicId);
            Assert.Equal("0031:Q.esm", station.Tracks[0].InfoId);
            Assert.Equal("0032:Q.esm", station.Tracks[0].SoundId);
            Assert.Equal("A song", station.Tracks[0].Text);
            Assert.True(station.Tracks[0].IsMusicTrack);
            Assert.True(station.Tracks[1].IsDjCommentary);
            Assert.Equal(station.Tracks, RadioStations.BroadcastTracks(records, "0001:Q.esm"));
        }

        [Fact]
        public void Build_falls_back_to_the_scalar_paths_without_a_typed_receiver()
        {
            var records = new FakeRecordReader();
            records.Add("0001:Q.esm", "QUST").Aliases.Add(new AliasDisplay("0010:Q.esm", "0020:Q.esm"));
            var transmitter = records.Add("0010:Q.esm", "REFR");
            transmitter.Scalars[RadioStations.FrequencyPath] = "91.5";
            transmitter.Scalars[RadioStations.MinWeakDistancePath] = "50";
            transmitter.Scalars[RadioStations.MaxWeakDistancePath] = "250";
            records.Add("0020:Q.esm", "MESG", name: "Fallback Station");

            var station = Assert.Single(RadioStations.Build(records, ["0001:Q.esm"]));

            Assert.Equal(91.5, station.Frequency);
            Assert.Equal(50, station.MinWeakDistance);
            Assert.Equal(250, station.MaxWeakDistance);
            Assert.Empty(RadioStations.BroadcastTracks(records, "0001:Q.esm"));
        }

        [Fact]
        public void The_model_exposes_the_playing_stations_broadcast_tracks()
        {
            var tracks = new[]
            {
                new PipBoyTrack("0030:Q.esm", SoundId: "0032:Q.esm", Text: "A song", IsMusicTrack: true),
            };
            var baseStation = Station();
            var radio = new RadioModel([new RadioStation(baseStation.Id, baseStation.Name, baseStation.Presentation, new RadioStationBroadcast(baseStation.Broadcast.Tuning, baseStation.Broadcast.Signal, baseStation.Broadcast.Transmitter, tracks))]);

            Assert.Empty(radio.PlayingTracks);
            radio.Play("0010:Q.esm");
            Assert.Equal(tracks, radio.PlayingTracks);
        }

        [Fact]
        public void World_radio_receiver_counts_as_active_for_its_tuned_quest()
        {
            OpenCommonwealth.Services.Audio.WorldRadioReceivers.Clear();
            try
            {
                var station = new OpenCommonwealth.Services.Audio.RadioStationFacts("0020:Q.esm", "0010:Q.esm", 98.5);
                var receiver = OpenCommonwealth.Services.Audio.WorldRadioReceivers.GetOrAdd("0099:Q.esm", [station]);
                Assert.False(OpenCommonwealth.Services.Audio.WorldRadioReceivers.HasActiveReceiverForQuest("0010:Q.esm"));
                receiver.Tune("0020:Q.esm");
                Assert.False(OpenCommonwealth.Services.Audio.WorldRadioReceivers.HasActiveReceiverForQuest("0010:Q.esm"));
                receiver.SetOn(true);
                Assert.True(OpenCommonwealth.Services.Audio.WorldRadioReceivers.HasActiveReceiverForQuest("0010:Q.esm"));
                Assert.False(OpenCommonwealth.Services.Audio.WorldRadioReceivers.HasActiveReceiverForQuest("0010:Q.esm", _ => false));
                OpenCommonwealth.Services.Audio.WorldRadioReceivers.RememberPlan(
                    "0099:Q.esm",
                    new OpenCommonwealth.Services.Audio.RadioPlayback("0020:Q.esm", 0.0, 0.0, 0.0, null, null));
                Assert.False(OpenCommonwealth.Services.Audio.WorldRadioReceivers.HasActiveReceiverForQuest("0010:Q.esm"));
            }
            finally
            {
                OpenCommonwealth.Services.Audio.WorldRadioReceivers.Clear();
            }
        }

        [Theory]
        [InlineData("RadioDiamondCityMusic01", "RADI", true, false, true, false)]
        [InlineData("RadioDiamondCityDJNews01", "RADI", true, true, false, true)]
        [InlineData("RadioGenericSong", null, true, false, true, false)]
        [InlineData("RadioNeutralTopic", "RADI", true, true, false, true)]
        [InlineData("RadioNeutralTopic", null, true, false, true, false)]
        [InlineData("RadioSilentTopic", null, false, false, false, false)]
        public void ClassifyRadioTrack_distinguishes_music_from_dj_commentary(
            string editorId, string? subtype, bool hasSound, bool hasText, bool expectedMusic, bool expectedDj)
        {
            var (isMusic, isDj) = RadicleRecordReader.ClassifyRadioTrack(editorId, subtype, hasSound, hasText);
            Assert.Equal(expectedMusic, isMusic);
            Assert.Equal(expectedDj, isDj);
        }
    }
}
