using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyLifecycleMapRadioTests
{
    [Fact]
    public void Lifecycle_suspends_and_restores_pipboy_light_but_keeps_power_armor_headlamp()
    {
        var calls = new List<bool>();
        var life = new PipBoyLifecycle();

        Assert.True(life.OnOpen(isPipBoyLightOn: true, inPowerArmor: false, calls.Add));
        Assert.Equal([false], calls);
        Assert.True(life.WasPipBoyLightActive);
        Assert.True(life.OnClose(calls.Add));
        Assert.Equal([false, true], calls);
        Assert.False(life.OnClose(calls.Add));
        Assert.Equal([false, true], calls);

        calls.Clear();
        Assert.False(life.OnOpen(isPipBoyLightOn: true, inPowerArmor: true, calls.Add));
        Assert.Empty(calls);
        Assert.False(life.OnClose(calls.Add));
        Assert.Empty(calls);
    }

    [Fact]
    public void Lifecycle_fades_hum_and_toggles_examine_mode_only_when_projected()
    {
        var life = new PipBoyLifecycle();
        life.OnOpen(false, false, null);

        Assert.Equal(PipBoyLifecycle.HumSilentDb, life.StepHumVolumeDb(0, -6.0, 0.5), 6);
        Assert.Equal(-23.0, life.StepHumVolumeDb(0.25, -6.0, 0.5), 6);
        Assert.Equal(-6.0, life.StepHumVolumeDb(0.25, -6.0, 0.5), 6);
        Assert.False(life.HumFadedOut);

        Assert.False(life.ToggleExamineMode(projected: false));
        Assert.False(life.ExamineMode);
        Assert.True(life.ToggleExamineMode(projected: true));
        Assert.True(life.ExamineMode);
        Assert.True(life.ToggleExamineMode(projected: true));
        Assert.False(life.ExamineMode);

        Assert.True(life.ToggleExamineMode(projected: true));
        life.BeginClose();
        Assert.False(life.ExamineMode);
        Assert.Equal(PipBoyLifecycle.HumSilentDb, life.StepHumVolumeDb(0.5, -6.0, 0.5), 6);
        Assert.True(life.HumFadedOut);
    }

    [Fact]
    public void Map_allows_custom_markers_on_world_and_local_interior_and_blocks_power_armor_fast_travel()
    {
        var bounds = new MapBounds(0, 0, 100, 100);
        Assert.True(MapTravelStructure.CanPlaceCustomMarker(MapView.World, bounds, 50, 50));
        Assert.True(MapTravelStructure.CanPlaceCustomMarker(MapView.Local, bounds, 50, 50));
        Assert.False(MapTravelStructure.CanPlaceCustomMarker(MapView.Local, bounds, 150, 50));
        Assert.False(MapTravelStructure.CanPlaceCustomMarker(MapView.World, bounds, double.NaN, 50));
        Assert.True(MapMarkerKinds.IsNeverTravelTarget("powerarmor"));
        Assert.False(MapTravelStructure.CanTarget(MapView.World, new MapMarker(LocalMap.PowerArmorId, "Power Armor", "powerarmor", 10, 10, true, true)));

        var local = new MapModel(bounds, 100, 100, [new MapMarker("d1", "Exit", "door", 20, 20)]);
        var flow = new MapTravelFlow();
        flow.SetSources(null, new MapSource(local, "local"));
        flow.Accept((25, 35));
        Assert.Equal(new MapWaypoint("local", 25, 35), flow.Waypoint);
        flow.Accept((60, 70));
        Assert.True(flow.Choose(0));
        Assert.Equal(new MapWaypoint("local", 60, 70), flow.Waypoint);
    }

    [Fact]
    public void Power_armor_marker_tracks_last_worn_parked_frame_and_roundtrips_save()
    {
        var items = new PlayerItems();
        var session = new PowerArmorSession(_ => true, _ => false, items);
        var frame = session.Frame("pa:1", "T-45");
        Assert.Equal(PowerArmorRefusal.None, session.Enter(frame));
        Assert.Same(frame, session.LastWorn);
        Assert.Null(session.LastParked);

        Assert.Equal(PowerArmorRefusal.None, session.Exit());
        frame.Placement = new PowerArmorPlacement("cell:sanctuary", 10, 2, 20, 0.5);
        Assert.Same(frame, session.LastParked);

        var save = session.Capture()!;
        Assert.Equal("pa:1", save.LastWorn);
        var restored = new PowerArmorSession(_ => true, _ => false, items);
        restored.Restore(save);
        Assert.Equal("pa:1", restored.LastParked?.RefKey);

        var bounds = new MapBounds(0, 0, 100, 100);
        var slab = new LocalMapSlab(5, 6);
        var marker = LocalMap.PowerArmorMarker(new PowerArmorMapPoint("pa:1", 10, 20, 2), slab, bounds);
        Assert.NotNull(marker);
        Assert.Equal(LocalMap.PowerArmorName, marker!.Name);
        Assert.Equal(MapGlyph.PowerArmor, MapGlyphs.Of(marker));
        Assert.Null(LocalMap.PowerArmorMarker(new PowerArmorMapPoint("pa:1", 10, 20, 12), slab, bounds));
        Assert.NotNull(LocalMap.WorldPowerArmorMarker(new PowerArmorMapPoint("pa:1", 10, 20, 12, "T-45"), bounds));
    }

    [Fact]
    public void Radio_wave_switches_on_live_in_range_signal_strength()
    {
        var station = new RadioStation(
            "tx:1",
            "Signal",
            new RadioStationPresentation(),
            new RadioStationBroadcast(
                new RadioTuning(98.5),
                new RadioSignalProfile(100, 500, false),
                new RadioTransmitterPosition(0, 0)));
        var radio = new RadioModel([station]);
        var view = new RadioListView(radio);

        Assert.False(radio.InRange);
        var off = PipboyDataArt.Radio(view);
        Assert.Contains("RadioWave_mc", off.Hide);
        Assert.Contains("DeadWave_mc", off.Show);

        radio.Play("tx:1");
        radio.SetListenerPosition(0, 200);
        Assert.True(radio.InRange);
        Assert.True(radio.IsStationInRange(station));
        var inRange = PipboyDataArt.Radio(view);
        Assert.Contains("RadioWave_mc", inRange.Show);
        Assert.Contains("DeadWave_mc", inRange.Hide);

        radio.SetListenerPosition(0, 600);
        Assert.False(radio.InRange);
        Assert.False(radio.IsStationInRange(station));
        var outOfRange = PipboyDataArt.Radio(view);
        Assert.Contains("RadioWave_mc", outOfRange.Hide);
        Assert.Contains("DeadWave_mc", outOfRange.Show);
    }
}
