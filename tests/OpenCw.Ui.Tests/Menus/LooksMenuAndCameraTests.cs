using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Looks;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public sealed class LooksMenuAndCameraTests
    {
        [Fact]
        public void Head_drag_uses_the_games_scale_and_stops_at_its_limits()
        {
            var (yaw, pitch) = CharGenCamera.DragHead(0f, 0f, 100f, -100f);
            Assert.Equal(11.0, yaw, 3);
            Assert.Equal(11.0, pitch, 3);
            Assert.Equal((60f, 30f), CharGenCamera.DragHead(yaw, pitch, 10000f, -10000f));
            Assert.Equal((-60f, -30f), CharGenCamera.DragHead(yaw, pitch, -10000f, 10000f));
            Assert.Equal((yaw, pitch), CharGenCamera.DragHead(yaw, pitch, float.NaN, 0f));
        }

        [Fact]
        public void ComputeFocusedFrame_centers_camera_on_live_head_bone_across_sex_poses()
        {
            var spec = CharGenCamera.ZoomSpec(CharGenZoomMode.CloseUp);

            var maleFrame = CharGenCamera.ComputeFocusedFrame(
                originX: 10f, originY: 0f, originZ: 5f,
                focusX: 9.82f, focusY: 1.72f, focusZ: 4.88f,
                hasFocusBone: true,
                playerYaw: 0f, orbitYaw: 0f,
                spec: spec,
                lateralOffset: 0f);

            var femaleFrame = CharGenCamera.ComputeFocusedFrame(
                originX: 10f, originY: 0f, originZ: 5f,
                focusX: 10.14f, focusY: 1.61f, focusZ: 5.05f,
                hasFocusBone: true,
                playerYaw: 0f, orbitYaw: 0f,
                spec: spec,
                lateralOffset: 0f);

            Assert.Equal(9.82f, maleFrame.TargetX, precision: 4);
            Assert.Equal(4.88f, maleFrame.TargetZ, precision: 4);
            Assert.Equal(10.14f, femaleFrame.TargetX, precision: 4);
            Assert.Equal(5.05f, femaleFrame.TargetZ, precision: 4);
            Assert.True(maleFrame.TargetY > femaleFrame.TargetY);
        }

        [Fact]
        public void ZoomSpecs_use_portrait_lens_framing_and_clamp_fov_independently_of_gameplay_fov()
        {
            var closeUp = CharGenCamera.ZoomSpec(CharGenZoomMode.CloseUp);
            var portrait = CharGenCamera.ZoomSpec(CharGenZoomMode.Medium);
            var body = CharGenCamera.ZoomSpec(CharGenZoomMode.Body);

            Assert.True(closeUp.Fov < portrait.Fov);
            Assert.True(portrait.Fov < body.Fov);
            Assert.True(closeUp.Distance < portrait.Distance);
            Assert.True(portrait.Distance < body.Distance);
            Assert.InRange(portrait.Fov, 22f, 32f);
            Assert.InRange(portrait.Distance, 0.80f, 1.05f);

            float verticalSpanAtSubject = 2f * portrait.Distance * MathF.Tan(portrait.Fov * 0.5f * (MathF.PI / 180f));
            Assert.InRange(verticalSpanAtSubject, 0.35f, 0.55f);

            Assert.Equal(portrait.Fov, CharGenCamera.ResolvePortraitFov(portrait.Fov), precision: 4);
            Assert.Equal(CharGenCamera.DefaultFov, CharGenCamera.ResolvePortraitFov(float.NaN), precision: 4);
            Assert.Equal(CharGenCamera.MinPortraitFov, CharGenCamera.ResolvePortraitFov(5f), precision: 4);
            Assert.Equal(CharGenCamera.MaxPortraitFov, CharGenCamera.ResolvePortraitFov(120f), precision: 4);
        }

        [Fact]
        public void ComputeFocusedFrame_keeps_body_framing_horizontally_centered_without_head_vertical_shift()
        {
            var bodySpec = CharGenCamera.ZoomSpec(CharGenZoomMode.Body);
            var frame = CharGenCamera.ComputeFocusedFrame(
                originX: 2f, originY: 1f, originZ: -3f,
                focusX: 2.18f, focusY: 1.95f, focusZ: -2.90f,
                hasFocusBone: true,
                playerYaw: 0f, orbitYaw: 0f,
                spec: bodySpec,
                lateralOffset: 0f);

            Assert.Equal(2.18f, frame.TargetX, precision: 4);
            Assert.Equal(-2.90f, frame.TargetZ, precision: 4);
            Assert.Equal(1f + bodySpec.TargetHeight, frame.TargetY, precision: 4);
        }

        [Fact]
        public void ComputeFocusedFrame_ignores_implausible_or_non_finite_bone_positions()
        {
            var spec = CharGenCamera.ZoomSpec(CharGenZoomMode.Medium);
            var farFrame = CharGenCamera.ComputeFocusedFrame(
                originX: 0f, originY: 0f, originZ: 0f,
                focusX: 5f, focusY: 1.7f, focusZ: 0f,
                hasFocusBone: true,
                playerYaw: 0f, orbitYaw: 0f,
                spec: spec);

            Assert.Equal(0f, farFrame.TargetX, precision: 4);
            Assert.Equal(0f, farFrame.TargetZ, precision: 4);

            var nanFrame = CharGenCamera.ComputeFocusedFrame(
                originX: 1f, originY: 2f, originZ: 3f,
                focusX: float.NaN, focusY: 3.6f, focusZ: 3f,
                hasFocusBone: true,
                playerYaw: 0f, orbitYaw: 0f,
                spec: spec);

            Assert.Equal(1f, nanFrame.TargetX, precision: 4);
            Assert.Equal(3f, nanFrame.TargetZ, precision: 4);
            Assert.Equal(2f + spec.TargetHeight, nanFrame.TargetY, precision: 4);
        }

        [Fact]
        public void ClearSexPan_immediately_recenters_lateral_pan_offset()
        {
            var cam = new CharGenCameraState();
            cam.SetMenuActive(true);
            cam.TriggerSexPan(1f);
            Assert.NotEqual(0f, cam.LateralPanOffset);

            cam.ClearSexPan();
            Assert.Equal(0f, cam.LateralPanOffset);

            cam.Tick(0.1f);
            Assert.Equal(0f, cam.LateralPanOffset);
        }

        [Fact]
        public void Mirror_sequence_runs_when_seated_or_when_the_open_menu_was_given_a_spouse()
        {
            var cam = new CharGenCameraState();
            Assert.False(cam.RunsMirrorSequence(seated: true, hasSpouse: true));

            cam.SetPapyrusActive(true);
            Assert.True(cam.RunsMirrorSequence(seated: true, hasSpouse: false));
            Assert.False(cam.RunsMirrorSequence(seated: false, hasSpouse: true));

            cam.SetMenuActive(true);
            Assert.True(cam.RunsMirrorSequence(seated: false, hasSpouse: true));
            Assert.False(cam.RunsMirrorSequence(seated: false, hasSpouse: false));
        }

        [Fact]
        public void BodyScaleCalculator_returns_unit_scales_for_balanced_weights_and_differentiates_extremes()
        {
            var balanced = BodyScaleCalculator.ComputeBoneScales(BodyWeights.Balanced)
                .ToDictionary(s => s.BoneName);
            Assert.True(BodyScaleCalculator.IsBalanced(BodyWeights.Balanced));
            Assert.All(balanced.Values, bone =>
            {
                Assert.Equal(1f, bone.X, precision: 3);
                Assert.Equal(1f, bone.Y, precision: 2);
                Assert.Equal(1f, bone.Z, precision: 2);
            });

            var thin = BodyScaleCalculator.ComputeBoneScales(BodyWeights.PureThin).ToDictionary(s => s.BoneName);
            var muscular = BodyScaleCalculator.ComputeBoneScales(BodyWeights.PureMuscular).ToDictionary(s => s.BoneName);
            var large = BodyScaleCalculator.ComputeBoneScales(BodyWeights.PureLarge).ToDictionary(s => s.BoneName);

            Assert.True(thin["Spine1"].Y < 0.9f);
            Assert.True(large["Spine1"].Y > 1.2f);
            Assert.True(muscular["LArm_UpperArm"].Y > thin["LArm_UpperArm"].Y);
            Assert.True(muscular["Chest"].Y * muscular["Spine1"].Y > large["Chest"].Y * large["Spine1"].Y * 0.8f);

            Assert.Equal(1f, muscular["Spine1"].Y * muscular["Chest"].Y * muscular["Neck"].Y, precision: 3);
            Assert.Equal(1f, muscular["LArm_UpperArm"].Y * muscular["LArm_Hand"].Y, precision: 3);
            Assert.Equal(1f, large["Pelvis"].Y * large["LLeg_Foot"].Y, precision: 3);
        }

        [Fact]
        public void CharacterCreatorController_tracks_skin_tone_presets_and_explicit_none_flags()
        {
            var catalog = new CharGenCatalog(
                MalePresets: new[]
                {
                    new CharGenPreset("preset_m1", "Preset 1", "Test preset")
                    {
                        Appearance = new CharGenPresetAppearance(
                            SkinToneFormKey: "000100:Test.esm",
                            HairFormKey: "000200:Test.esm",
                            EyebrowFormKey: "000300:Test.esm",
                            FacialHairFormKey: "000400:Test.esm",
                            HairColorFormKey: "000500:Test.esm",
                            BodyWeights: BodyWeights.PureMuscular,
                            Extras: new[] { new CharGenExtraLayer("extra_1", CharGenExtraCategory.Scars, "000600:Test.esm", 0.75f) }),
                    },
                },
                FemalePresets: Array.Empty<CharGenPreset>(),
                Hairstyles: new[] { new CharGenHeadPartOption("000200:Test.esm", "Pompadour", 3, true, true, @"Actors\Hair.nif") },
                Eyebrows: new[] { new CharGenHeadPartOption("000300:Test.esm", "Thick", 6, true, true, @"Actors\Brows.nif") },
                FacialHair: new[] { new CharGenHeadPartOption("000400:Test.esm", "Stubble", 4, true, false, @"Actors\Beard.nif") },
                HairColors: new[] { new CharGenColorSwatch("000500:Test.esm", "Auburn", 0.5f, 0.2f, 0.1f) },
                TintColors: new[] { new CharGenColorSwatch("000600:Test.esm", "Scar Tint", 0.8f, 0.3f, 0.3f) },
                Extras: new[] { new CharGenExtraOption("extra_1", "Brow Scar", CharGenExtraCategory.Scars, 1, @"Actors\Scar.dds", 1, 9) },
                FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>())
            {
                SkinTones = new[]
                {
                    new CharGenColorSwatch("000100:Test.esm", "Warm", 0.82f, 0.65f, 0.55f),
                    new CharGenColorSwatch("000101:Test.esm", "Deep", 0.45f, 0.30f, 0.22f),
                },
            };

            CharGenAppearanceState? lastPreview = null;
            var creator = new CharacterCreatorController(catalog: catalog, onPreview: s => lastPreview = s);

            Assert.True(creator.SelectPreset("preset_m1"));
            Assert.NotNull(lastPreview);
            Assert.Equal("000100:Test.esm", creator.SelectedSkinToneFormKey);
            Assert.Equal("000200:Test.esm", creator.SelectedHairFormKey);
            Assert.Equal("000500:Test.esm", creator.SelectedHairColorFormKey);
            Assert.False(creator.IsHairCleared);
            Assert.Single(creator.State.Extras);

            creator.SelectSkinTone("000101:Test.esm");
            Assert.Equal("000101:Test.esm", creator.State.SkinToneFormKey);

            creator.SelectHair(null);
            creator.SelectEyebrows(null);
            creator.SelectFacialHair(null);
            Assert.True(creator.IsHairCleared);
            Assert.True(creator.AreEyebrowsCleared);
            Assert.True(creator.IsFacialHairCleared);

            var sections = PlayerBodySave.AppearanceSections(creator.State);
            var restored = PlayerBodySave.ReadAppearance(sections);
            Assert.NotNull(restored);
            Assert.Equal("000101:Test.esm", restored!.SkinToneFormKey);
            Assert.True(restored.HairCleared);
            Assert.True(restored.EyebrowsCleared);
            Assert.True(restored.FacialHairCleared);
            Assert.Equal("000500:Test.esm", restored.HairColorFormKey);
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(3, 3)]
        [InlineData(4, 2)]
        [InlineData(5, 3)]
        [InlineData(6, 3)]
        public void LooksMenuTabLayout_balances_tab_columns_without_orphan_rows(int tabCount, int expectedColumns)
        {
            Assert.Equal(expectedColumns, LooksMenuTabLayout.ColumnsFor(tabCount));
        }

        [Fact]
        public void Preset_switch_clears_stale_headparts_colors_extras_and_manual_face_morphs()
        {
            var bearded = new CharGenPreset("preset_bearded", "Bearded", "Has beard and extras")
            {
                Appearance = new CharGenPresetAppearance(
                    SkinToneFormKey: "skin_1",
                    HairFormKey: "hair_1",
                    EyebrowFormKey: "brow_1",
                    FacialHairFormKey: "beard_1",
                    HairColorFormKey: "hcol_1",
                    FacialHairColorFormKey: "bcol_1",
                    EyeFormKey: "eye_1",
                    BodyWeights: BodyWeights.PureMuscular,
                    Extras: new[] { new CharGenExtraLayer("scar_1", CharGenExtraCategory.Scars, "col_1", 0.8f) }),
            };
            var cleanShaven = new CharGenPreset("preset_clean", "Clean", "Clean-shaven with MorphWeights only")
            {
                Appearance = new CharGenPresetAppearance(
                    MorphWeights: new[] { new FaceMorphWeight("NoseBridgeHigh", 0.5f) }),
            };
            var catalog = new CharGenCatalog(
                MalePresets: new[] { bearded, cleanShaven },
                FemalePresets: Array.Empty<CharGenPreset>(),
                Hairstyles: Array.Empty<CharGenHeadPartOption>(),
                Eyebrows: Array.Empty<CharGenHeadPartOption>(),
                FacialHair: Array.Empty<CharGenHeadPartOption>(),
                HairColors: Array.Empty<CharGenColorSwatch>(),
                TintColors: Array.Empty<CharGenColorSwatch>(),
                Extras: Array.Empty<CharGenExtraOption>(),
                FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>())
            {
                FaceRegionMorphs = new Dictionary<FaceMorphRegion, IReadOnlyList<string>>
                {
                    [FaceMorphRegion.Nose] = new[] { "NoseBridgeHigh" },
                },
            };

            var creator = new CharacterCreatorController(catalog);
            Assert.True(creator.SelectPreset("preset_bearded"));
            creator.SetFaceMorph(FaceMorphRegion.Nose, 0, 0.7f, 0.3f, -0.2f);
            Assert.Equal("beard_1", creator.SelectedFacialHairFormKey);
            Assert.Single(creator.State.Extras);

            Assert.True(creator.SelectPreset("preset_clean"));
            Assert.Null(creator.SelectedSkinToneFormKey);
            Assert.Null(creator.SelectedHairFormKey);
            Assert.False(creator.IsHairCleared);
            Assert.Null(creator.SelectedEyebrowFormKey);
            Assert.False(creator.AreEyebrowsCleared);
            Assert.Null(creator.SelectedFacialHairFormKey);
            Assert.Null(creator.SelectedFacialHairColorFormKey);
            Assert.True(creator.IsFacialHairCleared);
            Assert.Null(creator.SelectedHairColorFormKey);
            Assert.Null(creator.SelectedEyeFormKey);
            Assert.False(creator.AreEyesCleared);
            Assert.Equal(BodyWeights.Balanced, creator.BodyWeights);
            Assert.Empty(creator.State.Extras);
            Assert.False(creator.GetFaceMorph(FaceMorphRegion.Nose).HasSculpt);
            var resolved = Assert.Single(FaceMorphWeights.Resolve(creator.State, catalog));
            Assert.Equal("NoseBridgeHigh", resolved.Name);
            Assert.Equal(0.5f, resolved.Weight, 4);
        }

        [Fact]
        public void Cancel_invokes_onSexSwapped_only_when_sex_changed()
        {
            var swaps = new List<string>();
            var creator = new CharacterCreatorController(allowSexSwap: true, onSexSwapped: swaps.Add);
            Assert.True(creator.SetSex(CharGenDefaults.Female));
            Assert.Equal(new[] { CharGenDefaults.Female }, swaps);
            creator.Cancel();
            Assert.Equal(new[] { CharGenDefaults.Female, CharGenDefaults.Male }, swaps);

            var sameSexSwaps = new List<string>();
            var unchanged = new CharacterCreatorController(allowSexSwap: true, onSexSwapped: sameSexSwaps.Add);
            unchanged.SelectHair("hair_1");
            unchanged.Cancel();
            Assert.Empty(sameSexSwaps);
        }

        [Fact]
        public void SetExtraLayer_stacks_multiple_layers_within_same_category_and_persists()
        {
            var catalog = new CharGenCatalog(
                MalePresets: Array.Empty<CharGenPreset>(),
                FemalePresets: Array.Empty<CharGenPreset>(),
                Hairstyles: Array.Empty<CharGenHeadPartOption>(),
                Eyebrows: Array.Empty<CharGenHeadPartOption>(),
                FacialHair: Array.Empty<CharGenHeadPartOption>(),
                HairColors: Array.Empty<CharGenColorSwatch>(),
                TintColors: Array.Empty<CharGenColorSwatch>(),
                Extras: new[]
                {
                    new CharGenExtraOption("lipstick", "Lipstick", CharGenExtraCategory.Makeup, 1),
                    new CharGenExtraOption("eyeliner", "Eyeliner", CharGenExtraCategory.Makeup, 2),
                    new CharGenExtraOption("blush", "Blush", CharGenExtraCategory.Makeup, 3),
                },
                FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>());

            var creator = new CharacterCreatorController(catalog);
            creator.SetExtraLayer(CharGenExtraCategory.Makeup, "lipstick", "red", 0.8f);
            creator.SetExtraLayer(CharGenExtraCategory.Makeup, "eyeliner", "black", 0.9f);
            var makeup = creator.GetExtras(CharGenExtraCategory.Makeup);
            Assert.Equal(new[] { "lipstick", "eyeliner" }, makeup.Select(l => l.Id));
            Assert.Equal("red", creator.GetExtraLayer(CharGenExtraCategory.Makeup, "lipstick")?.ColorFormKey);
            Assert.Equal("black", creator.GetExtraLayer(CharGenExtraCategory.Makeup, "eyeliner")?.ColorFormKey);

            creator.SetExtraLayer(CharGenExtraCategory.Makeup, "lipstick", "plum", 0.5f);
            Assert.Equal(2, creator.GetExtras(CharGenExtraCategory.Makeup).Count);
            Assert.Equal(0.5f, creator.GetExtraLayer(CharGenExtraCategory.Makeup, "lipstick")!.Opacity, 4);
            Assert.Equal("black", creator.GetExtraLayer(CharGenExtraCategory.Makeup, "eyeliner")!.ColorFormKey);

            var sections = PlayerBodySave.AppearanceSections(creator.State);
            var restored = PlayerBodySave.ReadAppearance(sections)!;
            Assert.Equal(new[] { "lipstick", "eyeliner" }, restored.Extras.Select(l => l.Id));

            creator.SetExtraLayer(CharGenExtraCategory.Makeup, "lipstick", null, 0f);
            Assert.Equal(new[] { "eyeliner" }, creator.GetExtras(CharGenExtraCategory.Makeup).Select(l => l.Id));
            Assert.True(creator.Undo());
            Assert.Equal(new[] { "lipstick", "eyeliner" }, creator.GetExtras(CharGenExtraCategory.Makeup).Select(l => l.Id));
            creator.ClearExtraCategory(CharGenExtraCategory.Makeup);
            Assert.Empty(creator.GetExtras(CharGenExtraCategory.Makeup));
        }

        [Fact]
        public void First_sex_swap_initializes_other_sex_to_opening_look_without_leaking_skin_hair_or_morphs()
        {
            var male1 = new CharGenPreset("preset_m1", "Preset 1", "Default male")
            {
                Appearance = new CharGenPresetAppearance(SkinToneFormKey: "skin_fair", HairFormKey: "hair_m1", HairColorFormKey: "hcol_brown"),
            };
            var male2 = new CharGenPreset("preset_m2", "Preset 2", "Dark male")
            {
                Appearance = new CharGenPresetAppearance(
                    SkinToneFormKey: "skin_dark",
                    HairFormKey: "hair_m2",
                    HairColorFormKey: "hcol_black",
                    EyebrowFormKey: "brow_m2",
                    FacialHairFormKey: "beard_m2",
                    EyeFormKey: "eye_m2",
                    BodyWeights: BodyWeights.PureMuscular,
                    Extras: new[] { new CharGenExtraLayer("scar_m", CharGenExtraCategory.Scars, "col_m", 0.9f) }),
            };
            var female1 = new CharGenPreset("preset_f1", "Preset 1", "Default female")
            {
                Appearance = new CharGenPresetAppearance(SkinToneFormKey: "skin_f_fair", HairFormKey: "hair_f_long", HairColorFormKey: "hcol_auburn"),
            };
            var catalog = new CharGenCatalog(
                MalePresets: new[] { male1, male2 },
                FemalePresets: new[] { female1 },
                Hairstyles: new[]
                {
                    new CharGenHeadPartOption("hair_f_sparse", "Sparse", 3u, false, true, "f_sparse.nif"),
                    new CharGenHeadPartOption("hair_f_long", "Long", 3u, false, true, "f_long.nif"),
                    new CharGenHeadPartOption("hair_m2", "Male2", 3u, true, false, "m2.nif"),
                },
                Eyebrows: new[]
                {
                    new CharGenHeadPartOption("brow_f_0", "FemaleBrow", 6u, false, true, "fbrow.nif"),
                    new CharGenHeadPartOption("brow_m2", "MaleBrow", 6u, true, false, "mbrow.nif"),
                },
                FacialHair: Array.Empty<CharGenHeadPartOption>(),
                HairColors: Array.Empty<CharGenColorSwatch>(),
                TintColors: Array.Empty<CharGenColorSwatch>(),
                Extras: Array.Empty<CharGenExtraOption>(),
                FaceRegionTypes: new Dictionary<FaceMorphRegion, IReadOnlyList<string>>())
            {
                Eyes = new[]
                {
                    new CharGenHeadPartOption("eye_f_0", "FemaleEye", 2u, false, true, "feye.nif"),
                    new CharGenHeadPartOption("eye_m2", "MaleEye", 2u, true, false, "meye.nif"),
                },
            };

            var creator = new CharacterCreatorController(catalog, allowSexSwap: true);
            Assert.True(creator.SelectPreset("preset_m2"));
            creator.SetFaceMorph(FaceMorphRegion.Nose, 0, 0.7f, -0.4f, 0.3f);

            Assert.True(creator.SetSex(CharGenDefaults.Female));
            Assert.Equal("preset_f1", creator.SelectedPresetId);
            Assert.Null(creator.SelectedSkinToneFormKey);
            Assert.Null(creator.SelectedHairFormKey);
            Assert.Null(creator.SelectedHairColorFormKey);
            Assert.Null(creator.SelectedEyebrowFormKey);
            Assert.Null(creator.SelectedFacialHairFormKey);
            Assert.Null(creator.SelectedEyeFormKey);
            Assert.False(creator.IsHairCleared);
            Assert.False(creator.AreEyebrowsCleared);
            Assert.False(creator.IsFacialHairCleared);
            Assert.False(creator.AreEyesCleared);
            Assert.Equal(BodyWeights.Balanced, creator.BodyWeights);
            Assert.False(creator.GetFaceMorph(FaceMorphRegion.Nose).HasSculpt);
            Assert.Empty(creator.State.Extras);

            Assert.True(creator.SetSex(CharGenDefaults.Male));
            Assert.Equal("preset_m2", creator.SelectedPresetId);
            Assert.Equal("skin_dark", creator.SelectedSkinToneFormKey);
            Assert.Equal("hair_m2", creator.SelectedHairFormKey);
            Assert.Equal("hcol_black", creator.SelectedHairColorFormKey);
            Assert.Equal(BodyWeights.PureMuscular, creator.BodyWeights);
            Assert.True(creator.GetFaceMorph(FaceMorphRegion.Nose).HasSculpt);
            Assert.Single(creator.State.Extras);
        }
    }
}
