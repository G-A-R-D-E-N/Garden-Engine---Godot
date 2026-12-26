using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyWearableTests
{
    [Fact]
    public void Forearm_bone_resolution_follows_priority_and_preserves_skeleton_casing()
    {
        var pipboy = PipBoyWearableRules.ResolveForearmBone(["Root", "LArm_Hand", "LArm_ForeArm3", "PipboyBone"]);
        Assert.Equal((3, "PipboyBone"), pipboy);

        var preferred = PipBoyWearableRules.ResolveForearmBone(["Root", "LArm_Hand", "LArm_ForeArm2", "LArm_ForeArm3"]);
        Assert.Equal((3, "LArm_ForeArm3"), preferred);

        var second = PipBoyWearableRules.ResolveForearmBone(["Root", "LArm_Hand", "LArm_Forearm2"]);
        Assert.Equal((2, "LArm_Forearm2"), second);

        var hand = PipBoyWearableRules.ResolveForearmBone(["Root", "LArm_Hand"]);
        Assert.Equal((1, "LArm_Hand"), hand);

        Assert.Null(PipBoyWearableRules.ResolveForearmBone(["Root", "RArm_ForeArm3", "HEAD"]));
        Assert.Null(PipBoyWearableRules.ResolveForearmBone([]));
        Assert.Null(PipBoyWearableRules.ResolveForearmBone(null));
    }

    [Theory]
    [InlineData("Screen_0", true)]
    [InlineData("Screen:0", true)]
    [InlineData("screen_0", true)]
    [InlineData("Screen", true)]
    [InlineData("PipboyScreen", true)]
    [InlineData("PipBoyScreen", true)]
    [InlineData("PipboyScreen_0", true)]
    [InlineData("PipboyScreen:0", true)]
    [InlineData("ScreenMesh", true)]
    [InlineData("ScreenGlowEffect01_0", false)]
    [InlineData("ScreenStealthBoy_0", false)]
    [InlineData("PipboyBodyLowPlayer_0", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void Screen_surface_matching_accepts_lcd_meshes_and_rejects_glow_or_body(string? name, bool expected) =>
        Assert.Equal(expected, PipBoyWearableRules.IsScreenSurfaceName(name));

    private const string PipBoyKey = "021B3B:Test.esm";

    [Fact]
    public void Model_path_resolves_through_dfob_armo_and_arma_for_1p_and_3p()
    {
        var reader = new FakeRecordReader();
        var dfob = reader.Add("021B3A:Test.esm", "DFOB", PipBoyAccess.ItemDefaultObject);
        dfob.Scalars["DFOB\\Object"] = PipBoyKey;

        var armo = reader.Add(PipBoyKey, "ARMO", "Pipboy");
        armo.Links["MODL"] = ["021B3C:Test.esm"];

        var arma = reader.Add("021B3C:Test.esm", "ARMA", "PipboyAA");
        arma.Scalars["ARMA\\FirstPersonMaleModel"] = "AnimObjects\\PipBoy\\PipBoy01_1stPerson.nif";
        arma.Scalars["ARMA\\FirstPersonFemaleModel"] = "AnimObjects\\PipBoy\\PipBoy01_1stPersonF.nif";
        arma.Scalars["ARMA\\BipedMaleModel"] = "meshes\\AnimObjects\\PipBoy\\PipBoy01.nif";

        Assert.Equal(PipBoyKey, PipBoyWearableRules.ResolvePipBoyArmorId(reader));
        Assert.Equal("meshes/AnimObjects/PipBoy/PipBoy01_1stPerson.nif", PipBoyWearableRules.ResolveModelPath(reader, female: false, firstPerson: true));
        Assert.Equal("meshes/AnimObjects/PipBoy/PipBoy01_1stPersonF.nif", PipBoyWearableRules.ResolveModelPath(reader, female: true, firstPerson: true));
        Assert.Equal("meshes/AnimObjects/PipBoy/PipBoy01.nif", PipBoyWearableRules.ResolveModelPath(reader, female: false, firstPerson: false));
        Assert.Equal("meshes/AnimObjects/PipBoy/PipBoy01.nif", PipBoyWearableRules.ResolveModelPath(reader, female: true, firstPerson: false));
    }

    [Fact]
    public void Model_path_falls_back_through_template_and_world_model()
    {
        var noDfob = new FakeRecordReader();
        noDfob.Add(PipBoyKey, "ARMO", "Pipboy");
        Assert.Null(PipBoyWearableRules.ResolvePipBoyArmorId(noDfob));

        var reader = new FakeRecordReader();
        var dfob = reader.Add("021B3A:Test.esm", "DFOB", PipBoyAccess.ItemDefaultObject);
        dfob.Scalars["DFOB\\Object"] = PipBoyKey;
        var armo = reader.Add(PipBoyKey, "ARMO", "Pipboy");
        armo.Links["TNAM"] = ["099999:Test.esm"];
        var template = reader.Add("099999:Test.esm", "ARMO", "PipboyTemplate");
        template.Links["MODL"] = ["09999A:Test.esm"];
        var arma = reader.Add("09999A:Test.esm", "ARMA", "PipboyTemplateAA");
        arma.Scalars["ARMA\\BipedMaleModel"] = "/AnimObjects\\PipBoy\\Template.nif";

        Assert.Equal("meshes/AnimObjects/PipBoy/Template.nif", PipBoyWearableRules.ResolveModelPath(reader, female: false, firstPerson: true));

        var worldOnly = new FakeRecordReader();
        var worldDfob = worldOnly.Add("021B3A:Test.esm", "DFOB", PipBoyAccess.ItemDefaultObject);
        worldDfob.Scalars["DFOB\\Object"] = PipBoyKey;
        var worldArmo = worldOnly.Add(PipBoyKey, "ARMO", "Pipboy");
        worldArmo.Scalars["ARMO\\MaleWorldModel"] = "Props\\PipBoyWorld.nif";
        Assert.Equal("meshes/Props/PipBoyWorld.nif", PipBoyWearableRules.ResolveModelPath(worldOnly, female: false, firstPerson: true));
        Assert.Null(PipBoyWearableRules.ResolveModelPath(null, female: false, firstPerson: true));
    }

    [Theory]
    [InlineData(false, 1.0f, true, true, PipBoyProjectionMode.Hidden)]
    [InlineData(true, 1.0f, true, true, PipBoyProjectionMode.Projected3D)]
    [InlineData(true, 0.0f, true, true, PipBoyProjectionMode.Projected3D)]
    [InlineData(true, 0.0f, true, false, PipBoyProjectionMode.Projected3D)]
    [InlineData(true, 1.0f, false, true, PipBoyProjectionMode.Overlay2D)]
    [InlineData(true, float.NaN, true, true, PipBoyProjectionMode.Projected3D)]
    public void Projection_mode_gates_on_open_raise_blend_and_screen_visibility(
        bool isOpen,
        float blend,
        bool hasVisibleScreen,
        bool requireRaise,
        PipBoyProjectionMode expected) =>
        Assert.Equal(expected, PipBoyWearableRules.EvaluateProjectionMode(isOpen, blend, hasVisibleScreen, requireRaise));

    [Fact]
    public void Stage_viewport_size_defaults_to_876x700_when_stage_is_unknown()
    {
        Assert.Equal((876, 700), PipBoyWearableRules.StageViewportSize(0, 0));
        Assert.Equal((876, 700), PipBoyWearableRules.StageViewportSize(double.NaN, 700));
        Assert.Equal((1024, 768), PipBoyWearableRules.StageViewportSize(1024, 768));
    }

    [Fact]
    public void Pipboy_fov_converts_horizontal_fo4_fov_to_clamped_vertical_fov()
    {
        float fov16x9 = PipBoyWearableRules.ResolvePipBoyVerticalFov(47.0, 16.0 / 9.0);
        Assert.InRange(fov16x9, 27.0f, 29.0f);
        Assert.Equal(fov16x9, PipBoyWearableRules.ResolvePipBoyVerticalFov(null, 16.0 / 9.0), 3);
        Assert.Equal((float)PipBoyWearableRules.MinPipBoyVerticalFov, PipBoyWearableRules.ResolvePipBoyVerticalFov(15.0, 21.0 / 9.0), 3);
        Assert.Equal((float)PipBoyWearableRules.MaxPipBoyVerticalFov, PipBoyWearableRules.ResolvePipBoyVerticalFov(120.0, 4.0 / 3.0), 3);
    }
}
