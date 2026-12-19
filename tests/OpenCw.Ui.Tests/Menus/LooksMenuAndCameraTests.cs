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
    }
}
