using System.Linq;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class LocationDiscoveryTests
{
    static FakeRecordReader Locations()
    {
        var reader = new FakeRecordReader();
        var near = reader.Add("L1", "LCTN");
        near.Links[LocationDiscoveryRadii.MarkerSubrecord] = ["M1"];
        near.Scalars[LocationDiscoveryRadii.RadiusPath] = "1500";
        var bad = reader.Add("L2", "LCTN");
        bad.Links[LocationDiscoveryRadii.MarkerSubrecord] = ["M2"];
        bad.Scalars[LocationDiscoveryRadii.RadiusPath] = "0";
        reader.Add("L3", "LCTN").Scalars[LocationDiscoveryRadii.RadiusPath] = "900";
        return reader;
    }

    [Fact]
    public void Each_marker_uses_its_location_radius_and_falls_back_when_the_record_has_none()
    {
        var radii = LocationDiscoveryRadii.Read(Locations(), 4096);

        Assert.Equal(1, radii.Count);
        Assert.Equal(1500, radii.Of("M1"));
        Assert.Equal(4096, radii.Of("M2"));
        Assert.Equal(4096, radii.Of("unknown"));
    }

    [Fact]
    public void Only_undiscovered_markers_inside_their_radius_are_found()
    {
        var markers = new[]
        {
            new MapMarker("M1", "Red Rocket", "location", 1000, 0, Discovered: false),
            new MapMarker("M2", "Far", "location", 5000, 0, Discovered: false),
            new MapMarker("M3", "Known", "location", 10, 0, Discovered: false),
            new MapMarker("M4", "Seen", "location", 10, 0, Discovered: true),
        };

        var found = LocationDiscovery.Nearby(markers, 0, 0, id => id == "M1" ? 1500 : 4096, id => id == "M3");

        var marker = Assert.Single(found);
        Assert.Equal("M1", marker.Id);
        Assert.True(marker.Discovered);
        Assert.Equal("Discovered: Red Rocket", LocationDiscovery.Toast(marker));
    }

    [Fact]
    public void Discovery_xp_comes_from_the_game_setting_and_is_zero_without_it()
    {
        var reader = new FakeRecordReader();
        Assert.Equal(0, LocationDiscovery.XpReward(reader));

        reader.Add("G1", "GMST", LocationDiscovery.XpRewardSettingId).Scalars["GMST\\IntegerValue"] = "20";

        Assert.Equal(20, LocationDiscovery.XpReward(reader));
    }

    [Fact]
    public void Discovery_xp_falls_back_to_the_exe_default()
    {
        var reader = new FakeRecordReader();
        reader.EngineDefaults[LocationDiscovery.XpRewardSettingId] = 15;

        Assert.Equal(15, LocationDiscovery.XpReward(reader));
    }

    [Fact]
    public void An_unknown_player_position_discovers_nothing()
    {
        var markers = new[] { new MapMarker("M1", "", "location", 0, 0, Discovered: false) };

        Assert.Empty(LocationDiscovery.Nearby(markers, double.NaN, 0, _ => 100, _ => false));
        Assert.Equal("Discovered: M1", LocationDiscovery.Toast(markers[0] with { Discovered = true }));
    }
}
