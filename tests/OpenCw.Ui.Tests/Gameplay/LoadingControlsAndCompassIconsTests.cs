using System.Linq;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCommonwealth.Services.Ui.Tests;

public class LoadingControlsAndCompassIconsTests
{
    [Fact]
    public void LoadingMotion_pans_within_clamped_bounds_and_toggles_holo_mode()
    {
        var motion = new LoadingMotion(new LoadingLimits(-180f, 180f, -1f, 1f));
        Assert.Equal(0f, motion.PanX);
        Assert.Equal(0f, motion.PanY);
        Assert.False(motion.HoloMode);

        motion.AdjustPan(0.1f, -0.05f);
        Assert.Equal(0.1f, motion.PanX, 5);
        Assert.Equal(-0.05f, motion.PanY, 5);

        motion.AdjustPan(10f, -10f);
        Assert.Equal(LoadingMotion.DefaultPanLimitX, motion.PanX, 5);
        Assert.Equal(-LoadingMotion.DefaultPanLimitY, motion.PanY, 5);

        motion.AdjustPan(float.NaN, float.PositiveInfinity);
        Assert.Equal(LoadingMotion.DefaultPanLimitX, motion.PanX, 5);

        motion.SetPanBounds(-0.2f, 0.2f, -0.1f, 0.1f);
        Assert.Equal(0.2f, motion.PanX, 5);
        Assert.Equal(-0.1f, motion.PanY, 5);

        motion.PanKeys(-1f, 1f, 0.5f);
        Assert.Equal(0.2f - LoadingMotion.KeyPanPerSecond * 0.5f, motion.PanX, 5);
        Assert.Equal(-0.1f + LoadingMotion.KeyPanPerSecond * 0.5f, motion.PanY, 5);

        motion.PanKeys(1f, 1f, 0f);
        motion.PanKeys(1f, 1f, float.NaN);
        Assert.True(motion.ToggleHoloMode());
        Assert.True(motion.HoloMode);
        Assert.False(motion.ToggleHoloMode());
        Assert.False(motion.HoloMode);
    }

    [Fact]
    public void LoadingArt_minimal_mode_hides_card_and_drives_spinner_only()
    {
        var minimal = LoadingArt.BuildMinimal(7);
        Assert.Contains(LoadingArt.Spinner, minimal.Hollow);
        Assert.Single(minimal.Sprites);
        Assert.Equal(SpinnerArt.Template(7), minimal.Sprites[0].Template);
        foreach (var path in LoadingArt.Hidden)
            Assert.Contains(path, minimal.Hide);
        Assert.DoesNotContain(LoadingArt.Black, minimal.Hide);

        var emptyTip = LoadingArt.Build("", 0, 1, 7);
        Assert.Equal(minimal.Signature(), emptyTip.Signature());
    }

    [Fact]
    public void HudCompassArt_maps_location_icons_to_fo4_swf_symbols_with_discovered_frames()
    {
        Assert.Equal("SettlementMarker", HudCompassArt.LocationSymbolOf(13));
        Assert.Equal("VaultMarker", HudCompassArt.LocationSymbolOf(15));
        Assert.Equal("PoliceStationMarker", HudCompassArt.LocationSymbolOf(58));
        Assert.Equal("RailroadMarker", HudCompassArt.LocationSymbolOf(61));
        Assert.Equal("SatelliteMarker", HudCompassArt.LocationSymbolOf(62));
        Assert.Equal(HudCompassArt.LocationSymbol, HudCompassArt.LocationSymbolOf(8));
        Assert.Equal(HudCompassArt.LocationSymbol, HudCompassArt.LocationSymbolOf(-1));
        Assert.Equal(HudCompassArt.LocationSymbol, HudCompassArt.LocationSymbolOf(999));

        var templates = HudCompassArt.Templates().ToDictionary(t => t.Name);
        var policeDiscovered = templates[HudCompassArt.LocationTemplate(58, true)];
        var policeUndiscovered = templates[HudCompassArt.LocationTemplate(58, false)];
        Assert.Equal(("PoliceStationMarker", 0), (policeDiscovered.Symbol, policeDiscovered.Frame));
        Assert.Equal(("PoliceStationMarker", 1), (policeUndiscovered.Symbol, policeUndiscovered.Frame));

        var vaultDiscovered = templates[HudCompassArt.LocationTemplate(15, true)];
        var vaultUndiscovered = templates[HudCompassArt.LocationTemplate(15, false)];
        Assert.Equal(("VaultMarker", 0), (vaultDiscovered.Symbol, vaultDiscovered.Frame));
        Assert.Equal(("VaultMarker", 1), (vaultUndiscovered.Symbol, vaultUndiscovered.Frame));

        Assert.Equal(HudCompassArt.MarkerTemplate(CompassMarkerKind.Location), HudCompassArt.LocationTemplate(8, true));
        Assert.Equal(HudCompassArt.MarkerTemplate(CompassMarkerKind.LocationUndiscovered), HudCompassArt.LocationTemplate(-1, false));
    }

    [Fact]
    public void Compass_projection_and_art_emit_per_location_symbol_templates()
    {
        var locations = new[]
        {
            new MapMarker("police", "Cambridge Police Station", "location", 0, -100, Discovered: true, Icon: 58),
            new MapMarker("vault", "Vault 111", "location", 50, -100, Discovered: false, Icon: 15),
            new MapMarker("fallback", "Unknown", "location", -50, -100, Discovered: true, Icon: -1),
        };
        var markers = CompassMarkerProjection.ProjectLocations(0, 0, locations, 500);
        var model = new CompassModel();
        model.Update(0, markers);

        var bindings = new SwfBindings();
        HudCompassArt.Add(bindings, model);
        var markerTemplates = bindings.Sprites.Where(s => s.Template != HudCompassArt.DirectionTemplate).Select(s => s.Template).ToList();

        Assert.Contains(HudCompassArt.LocationTemplate(58, true), markerTemplates);
        Assert.Contains(HudCompassArt.LocationTemplate(15, false), markerTemplates);
        Assert.Contains(HudCompassArt.MarkerTemplate(CompassMarkerKind.Location), markerTemplates);
    }
}
