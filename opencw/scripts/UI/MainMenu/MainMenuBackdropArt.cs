using Godot;
using System;

namespace OpenCommonwealth.UI.MainMenu;

internal static class MainMenuBackdropArt
{
    public static TextureRect MakeAnchoredGlow(
        Texture2D texture,
        CanvasItemMaterial material,
        float left,
        float top,
        float right,
        float bottom,
        Color tint)
    {
        return new TextureRect
        {
            Texture = texture,
            Material = material,
            SelfModulate = tint,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorLeft = left,
            AnchorTop = top,
            AnchorRight = right,
            AnchorBottom = bottom,
            OffsetLeft = 0f,
            OffsetTop = 0f,
            OffsetRight = 0f,
            OffsetBottom = 0f,
        };
    }

    public static GpuParticles2D CreateDustParticles(Texture2D moteTexture, CanvasItemMaterial addMaterial)
    {
        var ramp = new Gradient();
        ramp.Offsets = new[] { 0.0f, 0.18f, 0.76f, 1.0f };
        ramp.Colors = new[]
        {
            new Color(1.0f, 0.84f, 0.52f, 0.0f),
            new Color(1.0f, 0.86f, 0.56f, 0.55f),
            new Color(1.0f, 0.78f, 0.44f, 0.42f),
            new Color(1.0f, 0.74f, 0.40f, 0.0f),
        };
        var colorRamp = new GradientTexture1D { Gradient = ramp, Width = 64 };

        var mat = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(460f, 200f, 0f),
            Direction = new Vector3(-0.78f, 0.62f, 0f),
            Spread = 18f,
            InitialVelocityMin = 14f,
            InitialVelocityMax = 34f,
            Gravity = new Vector3(-4f, 3f, 0f),
            ScaleMin = 0.14f,
            ScaleMax = 0.42f,
            ColorRamp = colorRamp,
        };

        return new GpuParticles2D
        {
            Name = "SunlitDustMotes",
            Texture = moteTexture,
            Material = addMaterial,
            ProcessMaterial = mat,
            Amount = 48,
            Lifetime = 9.5,
            Preprocess = 6.0,
            Randomness = 0.35f,
            Emitting = true,
            VisibilityRect = new Rect2(-1400f, -600f, 2800f, 1600f),
        };
    }

    public static Texture2D? LoadArtworkTexture(string resourcePath)
    {
        if (ResourceLoader.Exists(resourcePath))
        {
            var loaded = ResourceLoader.Load<Texture2D>(resourcePath);
            if (loaded is not null)
                return loaded;
        }

        if (Godot.FileAccess.FileExists(resourcePath))
        {
            var bytes = Godot.FileAccess.GetFileAsBytes(resourcePath);
            if (bytes is { Length: > 0 })
            {
                using var image = new Image();
                if (image.LoadWebpFromBuffer(bytes) == Error.Ok)
                    return ImageTexture.CreateFromImage(image);
            }
        }

        GD.PushWarning($"[MainMenuBackdrop] Artwork not found at {resourcePath}");
        return null;
    }

    public static GradientTexture2D CreateReadabilityGradient()
    {
        var gradient = new Gradient();
        gradient.Offsets = new[] { 0.0f, 0.24f, 0.42f, 0.58f, 1.0f };
        gradient.Colors = new[]
        {
            new Color(0.02f, 0.032f, 0.028f, 0.88f),
            new Color(0.02f, 0.032f, 0.028f, 0.70f),
            new Color(0.02f, 0.03f, 0.026f, 0.30f),
            new Color(0.02f, 0.03f, 0.026f, 0.04f),
            new Color(0.02f, 0.03f, 0.026f, 0.00f),
        };
        return new GradientTexture2D
        {
            Width = 256,
            Height = 8,
            Fill = GradientTexture2D.FillEnum.Linear,
            FillFrom = new Vector2(0f, 0.5f),
            FillTo = new Vector2(1f, 0.5f),
            Gradient = gradient,
        };
    }

    public static GradientTexture2D CreateVignetteTexture()
    {
        var gradient = new Gradient();
        gradient.Offsets = new[] { 0.0f, 0.58f, 0.85f, 1.0f };
        gradient.Colors = new[]
        {
            new Color(0.01f, 0.015f, 0.013f, 0.00f),
            new Color(0.01f, 0.015f, 0.013f, 0.05f),
            new Color(0.01f, 0.015f, 0.013f, 0.28f),
            new Color(0.01f, 0.015f, 0.013f, 0.56f),
        };
        return new GradientTexture2D
        {
            Width = 256,
            Height = 256,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.56f, 0.50f),
            FillTo = new Vector2(1.08f, 1.08f),
            Gradient = gradient,
        };
    }

    public static ImageTexture BuildRadialGlowTexture(int size)
    {
        using var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var center = (size - 1) * 0.5f;
        var invRadius = 1f / center;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = (x - center) * invRadius;
                var dy = (y - center) * invRadius;
                var dist = MathF.Sqrt(dx * dx + dy * dy);
                var falloff = Math.Clamp(1f - dist, 0f, 1f);
                var alpha = falloff * falloff * falloff;
                image.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        return ImageTexture.CreateFromImage(image);
    }

    public static ImageTexture BuildSoftBeamTexture(int width, int height)
    {
        using var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        for (var y = 0; y < height; y++)
        {
            var v = y / (float)(height - 1);
            var lengthFade = MathF.Pow(1f - v, 1.45f) * Math.Clamp(v * 7f, 0f, 1f);
            var centerU = 0.84f - v * 0.56f;
            var halfWidth = 0.14f + v * 0.24f;
            for (var x = 0; x < width; x++)
            {
                var u = x / (float)(width - 1);
                var dist = MathF.Abs(u - centerU) / halfWidth;
                var crossFade = Math.Clamp(1f - dist, 0f, 1f);
                crossFade *= crossFade;
                image.SetPixel(x, y, new Color(1f, 1f, 1f, crossFade * lengthFade));
            }
        }
        return ImageTexture.CreateFromImage(image);
    }
}
