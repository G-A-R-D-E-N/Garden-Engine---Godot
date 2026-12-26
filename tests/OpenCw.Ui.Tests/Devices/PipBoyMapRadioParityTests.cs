using System;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public class PipBoyMapRadioParityTests
    {
        private static MapMarker Marker(bool discovered = true, bool canTravel = true) =>
            new("m1", "Town", "location", 300, 400, discovered, canTravel);

        private static FastTravelParitySettings Settings(double enemyCheck = 500, double speed = 10, double far = 2) =>
            new(speed, enemyCheck, far);

        private static FakeRecordReader GmstReader()
        {
            var records = new FakeRecordReader();
            var speed = records.Add("a", "GMST", FastTravelParitySettings.SpeedSetting);
            speed.Scalars[GmstSettings.FloatPath] = "12.5";
            var check = records.Add("b", "GMST", FastTravelParitySettings.EnemyCheckSetting);
            check.Scalars[GmstSettings.FloatPath] = "750";
            var far = records.Add("c", "GMST", FastTravelParitySettings.FarTravelSetting);
            far.Scalars[GmstSettings.FloatPath] = "0.25";
            return records;
        }

        [Fact]
        public void Gmst_settings_are_read_from_records_not_hardcoded()
        {
            var settings = FastTravelParitySettings.Read(GmstReader());
            Assert.Equal(12.5, settings.SpeedMult);
            Assert.Equal(750, settings.EnemyCheckDistance);
            Assert.Equal(0.25, settings.FarTravelSpeed);
            Assert.Equal(10, settings.TravelHours(12500, 100));
            Assert.Equal(4, settings.FarTravelHours(100));
        }

        [Fact]
        public void Carry_capacity_reads_the_vanilla_setting_names()
        {
            var records = new FakeRecordReader();
            records.Add("a", "GMST", "fAVDCarryWeightBase").Scalars[GmstSettings.FloatPath] = "200";
            records.Add("b", "GMST", "fAVDCarryWeightMult").Scalars[GmstSettings.FloatPath] = "10";
            Assert.Equal(250, CarryCapacitySettings.Read(records).Capacity(5));
        }

        [Fact]
        public void Carry_capacity_keeps_a_zero_strength_multiplier()
        {
            var records = new FakeRecordReader();
            records.Add("a", "GMST", "fAVDCarryWeightBase").Scalars[GmstSettings.FloatPath] = "200";
            records.Add("b", "GMST", "fAVDCarryWeightMult").Scalars[GmstSettings.FloatPath] = "0";
            Assert.Equal(200, CarryCapacitySettings.Read(records).Capacity(5));
        }

        [Fact]
        public void Missing_gmst_values_stay_unknown()
        {
            var settings = FastTravelParitySettings.Read(new FakeRecordReader());
            Assert.Null(settings.SpeedMult);
            Assert.Null(settings.EnemyCheckDistance);
            Assert.Null(settings.TravelHours(100, 100));
            Assert.True(FastTravelEvaluator.Decide(Marker(), new FastTravelParityContext(NearestEnemyDistance: 0), settings).Allowed);
        }

        [Theory]
        [InlineData("survival")]
        public void Survival_gate_refuses_with_message(string choice)
        {
            GameDifficulty.Configure(["very_easy", "easy", "normal", "hard", "very_hard", "survival"], "normal");
            Assert.Equal(5, GameDifficulty.FromChoice(choice));
            var verdict = FastTravelEvaluator.Decide(Marker(), new FastTravelParityContext(Survival: true), Settings());
            Assert.False(verdict.Allowed);
            Assert.Equal(FastTravelEvaluator.SurvivalReason, verdict.Reason);
        }

        [Fact]
        public void Interior_combat_and_undiscovered_gates_refuse()
        {
            Assert.Equal(FastTravelEvaluator.CellReason,
                FastTravelEvaluator.Decide(Marker(), new FastTravelParityContext(CellForbids: true), Settings()).Reason);
            Assert.Equal(FastTravelEvaluator.CombatReason,
                FastTravelEvaluator.Decide(Marker(), new FastTravelParityContext(InCombat: true), Settings()).Reason);
            Assert.Equal(FastTravelEvaluator.UndiscoveredReason,
                FastTravelEvaluator.Decide(Marker(discovered: false), new FastTravelParityContext(), Settings()).Reason);
            Assert.False(FastTravelEvaluator.Decide(Marker(canTravel: false), new FastTravelParityContext(), Settings()).Allowed);
        }

        [Fact]
        public void Enemy_proximity_uses_gmst_check_distance()
        {
            var near = FastTravelEvaluator.Decide(Marker(), new FastTravelParityContext(NearestEnemyDistance: 500), Settings());
            var far = FastTravelEvaluator.Decide(Marker(), new FastTravelParityContext(NearestEnemyDistance: 501), Settings());
            Assert.False(near.Allowed);
            Assert.Equal(FastTravelEvaluator.EnemyReason, near.Reason);
            Assert.True(far.Allowed);
        }

        [Fact]
        public void Overencumbered_gate_needs_both_weight_and_capacity()
        {
            var over = new FastTravelParityContext(CarryWeight: 201, CarryCapacity: 200);
            var exact = new FastTravelParityContext(CarryWeight: 200, CarryCapacity: 200);
            var unknown = new FastTravelParityContext(CarryWeight: 9999);
            Assert.True(FastTravelEvaluator.IsOverEncumbered(over));
            Assert.False(FastTravelEvaluator.IsOverEncumbered(exact));
            Assert.False(FastTravelEvaluator.IsOverEncumbered(unknown));
            Assert.True(FastTravelEvaluator.IsOverEncumbered(new FastTravelParityContext(CarryWeight: 1, CarryCapacity: 0)));
            Assert.False(FastTravelEvaluator.IsOverEncumbered(new FastTravelParityContext(CarryWeight: 1, CarryCapacity: -5)));
            Assert.Equal(FastTravelEvaluator.OverEncumberedReason,
                FastTravelEvaluator.Decide(Marker(), over, Settings()).Reason);
        }

        [Fact]
        public void Carry_capacity_reads_the_games_setting_names()
        {
            var records = new FakeRecordReader();
            records.Add("a", "GMST", "fAVDCarryWeightBase").Scalars[GmstSettings.FloatPath] = "200";
            records.Add("b", "GMST", "fAVDCarryWeightMult").Scalars[GmstSettings.FloatPath] = "10";
            Assert.Equal(250, CarryCapacitySettings.Read(records).Capacity(5));
        }

        [Fact]
        public void Only_a_flagged_cell_forbids_fast_travel()
        {
            var records = new FakeRecordReader();
            records.Add("open", "CELL", "Open").Scalars[MapTerrainFacts.CellFlagsPath] = "1";
            records.Add("shut", "CELL", "Shut").Scalars[MapTerrainFacts.CellFlagsPath] = "5";
            Assert.False(MapTerrainFacts.CellForbidsFastTravel(records, "open"));
            Assert.True(MapTerrainFacts.CellForbidsFastTravel(records, "shut"));
        }

        [Fact]
        public void Overencumbered_refusal_is_skipped_only_when_the_gmst_is_explicit_zero()
        {
            var context = new FastTravelParityContext(CarryWeight: 201, CarryCapacity: 200);
            var allowed = new FakeRecordReader();
            allowed.Add("d", "GMST", FastTravelSettings.DisableWhenOverencumberedSetting).Scalars[GmstSettings.IntegerPath] = "0";
            Assert.True(FastTravelEvaluator.Decide(Marker(), context, FastTravelParitySettings.Read(allowed)).Allowed);
            Assert.Equal(FastTravelEvaluator.OverEncumberedReason,
                FastTravelEvaluator.Decide(Marker(), context, FastTravelParitySettings.Read(new FakeRecordReader())).Reason);
        }

        [Fact]
        public void Parity_rules_delegate_to_evaluator()
        {
            var rules = new ParityMapTravelRules(() => new FastTravelParityContext(InCombat: true), () => Settings());
            Assert.False(rules.CanFastTravel(Marker()).Allowed);
            var open = new ParityMapTravelRules(() => new FastTravelParityContext(), () => Settings());
            Assert.True(open.CanFastTravel(Marker()).Allowed);
        }

        [Fact]
        public void Travel_time_scales_with_distance_and_speed()
        {
            Assert.Equal(2.5, Settings(speed: 20).TravelHours(5000, 100));
            Assert.Null(Settings(speed: 0).TravelHours(100, 100));
            Assert.Null(Settings().TravelHours(-1, 100));
            Assert.Null(Settings().TravelHours(100, 0));
            Assert.Equal(500, FastTravelEvaluator.DistanceFo4(0, 0, 300, 400));
        }

        [Fact]
        public void Discovery_marks_nearby_markers_once()
        {
            var tracker = new MarkerDiscoveryTracker();
            var markers = new[]
            {
                new MapMarker("near", "Near", "location", 100, 0, Discovered: false),
                new MapMarker("far", "Far", "location", 5000, 0, Discovered: false),
                new MapMarker("known", "Known", "location", 10, 0, Discovered: true),
            };
            var fresh = tracker.Advance(markers, 0, 0, 4096);
            Assert.Single(fresh);
            Assert.Equal("near", fresh[0].Id);
            Assert.True(fresh[0].Discovered);
            Assert.True(tracker.Contains("near"));
            Assert.False(tracker.Contains("far"));
            Assert.Empty(tracker.Advance(markers, 0, 0, 4096));
            Assert.True(tracker.Apply(markers[0]).Discovered);
        }

        [Fact]
        public void Radio_distance_and_tuning_use_transmitter_position()
        {
            var station = new RadioStation("tx", "Station", new RadioStationPresentation(), new RadioStationBroadcast(new RadioTuning(98.0), new RadioSignalProfile(100, 300), new RadioTransmitterPosition(300, 400)));
            var radio = new RadioModel([station]);
            radio.Play("tx");
            radio.SetListenerPosition(0, 0);
            Assert.Equal(500, radio.ListenerDistanceFo4Units);
            Assert.Equal(0, radio.SignalStrength);
            Assert.False(radio.IsAudible);
            radio.SetListenerPosition(300, 200);
            Assert.Equal(200, radio.ListenerDistanceFo4Units);
            Assert.Equal(0.5, radio.SignalStrength);
            Assert.Equal(500, station.DistanceFo4(0, 0));
        }

        [Fact]
        public void Tuning_another_station_recalculates_the_listener_distance()
        {
            static RadioStation At(string id, double x) => new(id, id, new RadioStationPresentation(), new RadioStationBroadcast(new RadioTuning(98.0), new RadioSignalProfile(100, 300), new RadioTransmitterPosition(x, 0)));
            var radio = new RadioModel([At("near", 50), At("far", 5000)]);
            radio.SetListenerPosition(0, 0);
            Assert.True(radio.SyncTuned("near"));
            Assert.Equal(50, radio.ListenerDistanceFo4Units);
            Assert.True(radio.SyncTuned("far"));
            Assert.Equal(5000, radio.ListenerDistanceFo4Units);
            Assert.False(radio.IsAudible);
        }

        [Fact]
        public void Radio_tune_by_frequency_and_broadcaster_sync()
        {
            var near = new RadioStation("a", "A", Frequency: 98.0);
            var other = new RadioStation("b", "B", Frequency: 104.0);
            var radio = new RadioModel([near, other]);
            var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
            broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("a", "qa", 98.0));
            broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("b", "qb", 104.0));
            Assert.True(broadcaster.TuneFrequency(98.04));
            Assert.Equal("a", broadcaster.Tuned);
            Assert.True(radio.SyncTuned(broadcaster.Tuned));
            Assert.Equal("a", radio.PlayingId);
            Assert.False(broadcaster.TuneFrequency(90));
            Assert.True(radio.SyncTuned("b"));
            Assert.Equal("b", radio.PlayingId);
            Assert.True(radio.SyncTuned(null));
            Assert.Null(radio.PlayingId);
        }

        [Fact]
        public void Radio_stations_carry_refr_transmitter_position_from_reader()
        {
            var records = new FakeRecordReader();
            records.Add("q", "QUST").Aliases.Add(new OpenCommonwealth.Services.Ui.Records.AliasDisplay("tx", "msg"));
            var tx = records.Add("tx", "REFR");
            tx.Scalars[RadioStations.FrequencyPath] = "91.5";
            tx.Scalars[RadioStations.TransmitterXPath] = "1000";
            tx.Scalars[RadioStations.TransmitterYPath] = "2000";
            records.Add("msg", "MESG", name: "Signal");
            var station = Assert.Single(RadioStations.Build(records, ["q"]));
            Assert.Equal(1000, station.TransmitterX);
            Assert.Equal(2000, station.TransmitterY);
            Assert.Equal(Math.Sqrt(1000 * 1000 + 2000 * 2000), station.DistanceFo4(0, 0));
        }
    }
}
