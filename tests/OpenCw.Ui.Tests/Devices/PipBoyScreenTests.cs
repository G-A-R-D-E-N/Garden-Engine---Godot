using System.Numerics;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyScreenTests
{
    static readonly PipBoyScreenInset None = new(0, 0, 0, 0);

    [Theory]
    [InlineData("Screen_0", true)]
    [InlineData("screen_0", true)]
    [InlineData("ScreenGlowEffect01_0", false)]
    [InlineData("ScreenStealthBoy_0", false)]
    [InlineData("PipboyBodyLowPlayer_0", false)]
    public void Only_the_worn_pip_boy_screen_shape_takes_the_menu(string name, bool screen) =>
        Assert.Equal(screen, PipBoyScreen.IsScreenShape(name));

    [Theory]
    [InlineData("ScreenGlowEffect01_0", true)]
    [InlineData("Screen_0", false)]
    public void The_glow_over_the_screen_is_recognised(string name, bool glow) =>
        Assert.Equal(glow, PipBoyScreen.IsGlowShape(name));

    [Fact]
    public void A_wide_quad_mapped_to_the_whole_texture_reports_its_physical_aspect()
    {
        Vector3[] positions = [new(0, 0, 0), new(2, 0, 0), new(2, 1, 0), new(0, 1, 0)];
        Vector2[] uvs = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)];
        Assert.Equal(2, PipBoyScreen.TexelAspect(positions, uvs, [0, 1, 2, 0, 2, 3]), 3);
    }

    [Fact]
    public void A_mesh_without_usable_triangles_is_treated_as_square() =>
        Assert.Equal(1, PipBoyScreen.TexelAspect([new(0, 0, 0)], [new(0, 0)], []));

    [Fact]
    public void A_cursor_ray_over_a_tilted_screen_lands_on_the_texture_point_drawn_under_it()
    {
        Vector3[] positions = [new(0, 0, 1), new(2, 0, 2), new(0, 2, 2)];
        Vector2[] uvs = [new(0, 0), new(1, 0), new(0, 1)];
        var uv = PipBoyScreen.UvAlong(Vector3.Zero, new(1f / 3, 1f / 3, 1), positions, uvs, [0, 1, 2]);
        Assert.NotNull(uv);
        Assert.Equal(0.25f, uv.Value.X, 3);
        Assert.Equal(0.25f, uv.Value.Y, 3);
        Assert.Null(PipBoyScreen.UvAlong(Vector3.Zero, new(-1, 0, 1), positions, uvs, [0, 1, 2]));
        Assert.Null(PipBoyScreen.UvAlong(Vector3.Zero, new(-1f / 3, -1f / 3, -1), positions, uvs, [0, 1, 2]));
    }

    [Fact]
    public void A_bezel_over_the_left_quarter_of_the_screen_is_left_out_of_the_glass()
    {
        Vector3[] positions = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)];
        Vector2[] uvs = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        int[] indices = [0, 1, 2, 0, 2, 3];
        Vector3[] rim = [new(0, -1, 0.1f), new(0.25f, -1, 0.1f), new(0.25f, 2, 0.1f), new(0, -1, 0.1f), new(0.25f, 2, 0.1f), new(0, 2, 0.1f)];
        Vector3[] body = [new(0, 0, -1), new(1, 0, -1), new(1, 1, -1), new(0, 0, -1), new(1, 1, -1), new(0, 1, -1)];

        var inset = PipBoyScreen.VisibleInset(positions, uvs, indices, [.. rim, .. body]);

        Assert.Equal(0.25, inset.Left, 2);
        Assert.Equal((0.0, 0.0, 0.0), (inset.Top, inset.Right, inset.Bottom));
        Assert.Equal(default(PipBoyScreenInset), PipBoyScreen.VisibleInset(positions, uvs, indices, body));
    }

    [Fact]
    public void A_square_screen_letterboxes_a_wide_stage_without_cropping()
    {
        var (width, height) = PipBoyScreen.TextureSize(1280, 720, 1920, 1080, 1, None);
        Assert.Equal((1280, 1280), (width, height));
    }

    [Fact]
    public void The_inset_glass_still_holds_the_whole_stage()
    {
        var inset = new PipBoyScreenInset(0.1, 0.1, 0.1, 0.1);
        var (width, height) = PipBoyScreen.TextureSize(1000, 800, 0, 0, 1.25, inset);
        Assert.True(width * inset.Width >= 1000 - 1);
        Assert.True(height * inset.Height >= 800 - 1);
        Assert.Equal(1.25, (double)width / height, 2);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(double.NaN, 700)]
    [InlineData(876, double.PositiveInfinity)]
    public void An_unknown_stage_falls_back_to_the_window_size(double width, double height) =>
        Assert.Equal((1920, 1080), PipBoyScreen.TextureSize(width, height, 1920, 1080, 16.0 / 9.0, None));

    [Fact]
    public void The_texture_never_exceeds_the_size_cap()
    {
        var (width, height) = PipBoyScreen.TextureSize(20000, 100, 0, 0, 1, None);
        Assert.True(width <= 4096 && height <= 4096);
    }
}
