using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Tests;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class WorkshopAndCharGenGuardsTests
{
    [Fact]
    public void WorkshopBuild_FavouritesCross_and_LoadingMotion_guard_untrack_and_non_finite()
    {
        var catalog = FakeCatalog.Sample();
        var world = new FakeWorld();
        var ctrl = new WorkshopBuildController(catalog, world);
        var intents = new List<TrackRequested>();
        ctrl.IntentRaised += intent => { if (intent is TrackRequested tr) intents.Add(tr); };
        ctrl.Handle(MenuInputAction.Accept);
        world.Aim = WorkshopAim.Ghost;
        ctrl.Handle(MenuInputAction.Down);
        Assert.True(ctrl.Handle(MenuInputAction.TabPrev));
        Assert.True(intents[^1].Tracked);
        catalog.Stock["wood"] = 20;
        Assert.Contains(ctrl.Hints, hint => hint.Label == "Stop tracking");
        Assert.True(ctrl.Handle(MenuInputAction.TabPrev));
        Assert.False(intents[^1].Tracked);

        var lines = new List<MenuTextLine>();
        var infWorld = new FakeWorld { Settlement = new WorkshopSettlement { BuildSize = double.PositiveInfinity } };
        WorkshopBuildDetails.AddStrip(lines, infWorld);
        Assert.Contains(lines, l => l.Text == "Build size: 0%");

        var slots = new FavoriteEntry?[FavouritesCrossModel.SlotCount];
        slots[0] = new FavoriteEntry("Pistol");
        var cross = FavouritesCrossModel.TryOpen(CrossMode.Quick, slots, anotherModalOpen: false, treePaused: false)!;
        Assert.Null(CrossLayout.Hit(cross, 0, 0, double.NaN, 10));
        Assert.Null(CrossLayout.Hit(cross, 0, 0, 10, double.PositiveInfinity));

        var motion = new LoadingMotion(new LoadingLimits(-180f, 180f, -1f, 1f));
        motion.Tick(0f);
        motion.Tick(1f);
        float afterFirst = motion.Angle;
        Assert.True(afterFirst < 0f);
        motion.Tick(float.NaN);
        motion.Drag(float.NaN, float.PositiveInfinity);
        Assert.Equal(afterFirst, motion.Angle);
        Assert.Equal(0f, motion.Zoom);
    }

    [Fact]
    public void CharGen_Favourites_MessageBox_and_SettingsEffects_guard_state_and_bounds()
    {
        var morphMap = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
        {
            [FaceMorphRegion.Nose] = new[] { "Nose1", "Nose2" },
            [FaceMorphRegion.Jaw] = new[] { "Jaw1", "Jaw2" },
        };
        var catalog = new CharGenCatalog([], [], [], [], [], [], [], [], morphMap);
        var start = CharGenAppearanceState.Default("male", "Nate", "m1") with
        {
            Extras = new[] { new CharGenExtraLayer("scar1", CharGenExtraCategory.Blemishes, "", float.NaN) },
        };
        var store = new CharacterCreatorStateStore(catalog, start);
        Assert.Equal(0f, store.CaptureState("Nate").Extras[0].Opacity);
        store.SetFaceMorph(catalog, new FaceMorphRegionState(FaceMorphRegion.Nose, 1, 0.5f, 0.5f, 0.5f), FaceMorphLimits.VanillaAxis);
        var preset = new CharGenPresetAppearance(
            Extras: new[] { new CharGenExtraLayer("scar2", CharGenExtraCategory.Blemishes, "", float.PositiveInfinity) },
            FaceMorphs: new Dictionary<FaceMorphRegion, FaceMorphRegionState>
            {
                [FaceMorphRegion.Jaw] = new(FaceMorphRegion.Jaw, 1, 0.2f, 0f, 0f),
            });
        store.ApplyPresetAppearance(preset, catalog);
        Assert.Equal(0f, store.CaptureState("Nate").Extras[0].Opacity);
        Assert.Equal(FaceMorphRegionState.Default(FaceMorphRegion.Nose), store.CaptureState("Nate").FaceMorphs[FaceMorphRegion.Nose]);

        var box = MessageBoxModel.FromText("Prompt", new[] { "Yes", "No" });
        box.Move(1);
        box.ShowAsHelp("Help body");
        Assert.Single(box.Choices);
        Assert.Equal(0, box.SelectedIndex);

        Assert.Equal(SettingsEffects.SilenceDb, SettingsEffects.LinearToDb(double.PositiveInfinity));
        var sens = Assert.IsType<SetMouseSensitivity>(Assert.Single(SettingsEffects.Map("controls.mouse_sensitivity", SettingValue.Slider(-50))));
        Assert.Equal(1.0 / SettingsEffects.MouseSensitivityBaseline, sens.Scale, 6);
        var deadzone = Assert.IsType<SetStickDeadzone>(Assert.Single(SettingsEffects.Map("controls.stick_deadzone", SettingValue.Slider(99))));
        Assert.Equal(40.0 / SettingsEffects.StickDeadzoneBaseline, deadzone.Scale, 6);
        var scale = Assert.IsType<SetHudScale>(Assert.Single(SettingsEffects.Map("access.text_scale", SettingValue.Slider(99))));
        Assert.Equal(1.6, scale.Scale, 6);

        var favs = new PlayerFavourites();
        var sA = new ItemState(Array.Empty<string>(), 0, 0, "Sniper");
        var sB = new ItemState(Array.Empty<string>(), 0, 0, "Shotgun");
        favs.Assign(1, "gun", sA);
        favs.Assign(2, "gun", sB);
        var adapter = new PlayerFavouritesStoreAdapter(favs);
        adapter.Save(new[] { "3:gun", "2:gun" });
        Assert.Equal("Sniper", favs.At(3)?.State.CustomName);
        Assert.Equal("Shotgun", favs.At(2)?.State.CustomName);
    }
}
