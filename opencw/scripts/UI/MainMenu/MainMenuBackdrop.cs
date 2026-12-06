using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.MainMenu;
using System;

namespace OpenCommonwealth.UI.MainMenu;

public partial class MainMenuBackdrop : Control
{
    public const string DefaultArtworkPath = "res://assets/UI/main_menu_bg.webp";

    private const float ParallaxStrength = 0.58f;
    private const float ParallaxFollowSpeed = 3.4f;
    private const float BreathCycleSeconds = 12.0f;
    private const float BreathZoomAmount = 0.006f;
    private const float BreathDriftX = 0.14f;
    private const float BreathDriftY = 0.10f;

    private TextureRect _artRect = null!;
    private TextureRect _videoView = null!;
    private Control _godRayHost = null!;
    private TextureRect _rayPrimary = null!;
    private TextureRect _raySecondary = null!;
    private TextureRect _lampRightGlow = null!;
    private TextureRect _lampMidGlow = null!;
    private TextureRect _windowBloom = null!;
    private TextureRect _crtRightGlow = null!;
    private TextureRect _crtMidGlow = null!;
    private GpuParticles2D _dustParticles = null!;
    private TextureRect _readabilityScrim = null!;
    private TextureRect _vignette = null!;

    private Texture2D? _artTexture;
    private LoopingBinkPlaybackDriver? _videoDriver;
    private Image? _videoImage;
    private ImageTexture? _videoTexture;
    private Vector2 _parallaxOffset = Vector2.Zero;
    private Vector2 _lastViewport = Vector2.Zero;
    private Vector2 _lastArtPos = Vector2.Zero;
    private Vector2 _lastArtSize = Vector2.Zero;
    private bool _artLayoutInitialized;
    private float _time;
    private bool _videoActive;
    private MainMenuLiveScene? _liveScene;
    private MainMenuLiveScene? _pendingLiveScene;
    private ulong _liveBuild;

    public bool IsVideoActive => _videoActive;

    public bool IsLiveSceneActive => _liveScene is not null;

    public bool HasArtwork => _artTexture is not null;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;

        var fallbackFill = new ColorRect
        {
            Name = "FallbackFill",
            Color = new Color(0.025f, 0.032f, 0.028f, 1f),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(fallbackFill);
        fallbackFill.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _artTexture = LoadArtworkTexture(DefaultArtworkPath);
        _artRect = new TextureRect
        {
            Name = "GarageBackdrop",
            Texture = _artTexture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = _artTexture is not null,
        };
        AddChild(_artRect);

        var addMaterial = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
        var radialGlow = BuildRadialGlowTexture(64);
        var rayTexture = BuildSoftBeamTexture(128, 128);

        _godRayHost = new Control { Name = "GodRays", MouseFilter = MouseFilterEnum.Ignore };
        _artRect.AddChild(_godRayHost);
        _godRayHost.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _rayPrimary = MakeAnchoredGlow(rayTexture, addMaterial, 0.44f, -0.06f, 1.04f, 0.84f, new Color(1.0f, 0.80f, 0.46f, 0.09f));
        _raySecondary = MakeAnchoredGlow(rayTexture, addMaterial, 0.30f, 0.02f, 0.84f, 0.78f, new Color(1.0f, 0.84f, 0.52f, 0.06f));
        _godRayHost.AddChild(_rayPrimary);
        _godRayHost.AddChild(_raySecondary);

        _windowBloom = MakeAnchoredGlow(radialGlow, addMaterial, 0.74f, -0.10f, 1.08f, 0.36f, new Color(1.0f, 0.85f, 0.54f, 0.14f));
        _lampRightGlow = MakeAnchoredGlow(radialGlow, addMaterial, 0.85f, 0.38f, 1.04f, 0.65f, new Color(1.0f, 0.68f, 0.28f, 0.24f));
        _lampMidGlow = MakeAnchoredGlow(radialGlow, addMaterial, 0.54f, 0.41f, 0.68f, 0.60f, new Color(1.0f, 0.78f, 0.42f, 0.16f));
        _crtRightGlow = MakeAnchoredGlow(radialGlow, addMaterial, 0.81f, 0.52f, 0.93f, 0.69f, new Color(0.28f, 0.95f, 0.68f, 0.14f));
        _crtMidGlow = MakeAnchoredGlow(radialGlow, addMaterial, 0.53f, 0.50f, 0.61f, 0.63f, new Color(0.28f, 0.95f, 0.68f, 0.10f));

        _artRect.AddChild(_windowBloom);
        _artRect.AddChild(_lampRightGlow);
        _artRect.AddChild(_lampMidGlow);
        _artRect.AddChild(_crtRightGlow);
        _artRect.AddChild(_crtMidGlow);

        _videoView = new TextureRect
        {
            Name = "MainMenuVideo",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        AddChild(_videoView);
        _videoView.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _dustParticles = CreateDustParticles(BuildRadialGlowTexture(32), addMaterial);
        AddChild(_dustParticles);

        _readabilityScrim = new TextureRect
        {
            Name = "LeftReadabilityGradient",
            Texture = CreateReadabilityGradient(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_readabilityScrim);
        _readabilityScrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _vignette = new TextureRect
        {
            Name = "CinematicVignette",
            Texture = CreateVignetteTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_vignette);
        _vignette.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        UpdateArtworkLayout(0f);
        StartBackdrop(MainMenuBackdropOrder.First);
    }

    private void StartBackdrop(MainMenuBackdropSource source)
    {
        if (source == MainMenuBackdropSource.Live)
        {
            BuildLiveScene(++_liveBuild);
        }
        else if (source == MainMenuBackdropSource.Video
            && !TryStartBinkVideo(NewGameRuntimeService.LocateMainMenuLoopMedia(), NewGameRuntimeService.BinkDecoderFactory))
        {
            StartBackdrop(MainMenuBackdropOrder.After(source));
        }
    }

    private async void BuildLiveScene(ulong build)
    {
        try
        {
            var tree = GetTree();
            for (var frame = 0; frame < 2; frame++)
            {
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (build != _liveBuild)
                    return;
            }

            var clock = new System.Diagnostics.Stopwatch();
            var scene = _pendingLiveScene = new MainMenuLiveScene();
            foreach (var piece in MainMenuLiveStage.Pieces)
            {
                clock.Start();
                var usable = scene.AddPiece(piece);
                clock.Stop();
                if (!usable)
                {
                    GD.Print("[MainMenu] The live background could not be built from the game data; falling back to MainMenuLoop.bk2.");
                    StopLiveScene();
                    StartBackdrop(MainMenuBackdropOrder.After(MainMenuBackdropSource.Live));
                    return;
                }
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (build != _liveBuild)
                    return;
            }

            _pendingLiveScene = null;
            _liveScene = scene;
            AddChild(scene);
            MoveChild(scene, _videoView.GetIndex());
            scene.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            RefreshFlatBackdrop();
            GD.Print($"[MainMenu] Drawing the live background scene ({clock.ElapsedMilliseconds} ms of loading over {MainMenuLiveStage.Pieces.Length} frames).");
        }
        catch (Exception e)
        {
            GD.PushWarning($"[MainMenu] live background unavailable: {e}");
            if (build != _liveBuild)
                return;
            StopLiveScene();
            StartBackdrop(MainMenuBackdropOrder.After(MainMenuBackdropSource.Live));
        }
    }

    public void StopLiveScene()
    {
        _liveBuild++;
        var pending = _pendingLiveScene;
        _pendingLiveScene = null;
        if (pending is not null && IsInstanceValid(pending))
            pending.Free();
        var scene = _liveScene;
        _liveScene = null;
        if (scene is not null && IsInstanceValid(scene))
            scene.QueueFree();
        RefreshFlatBackdrop();
    }

    private void RefreshFlatBackdrop()
    {
        var shown = MainMenuBackdropOrder.FlatArtShown(_liveScene is not null, _videoActive);
        if (_artRect is not null && IsInstanceValid(_artRect))
            _artRect.Visible = shown && _artTexture is not null;
        if (_dustParticles is not null && IsInstanceValid(_dustParticles))
        {
            _dustParticles.Visible = shown;
            _dustParticles.Emitting = shown;
        }
        if (_vignette is not null && IsInstanceValid(_vignette))
            _vignette.Visible = shown;
    }

    public bool TryStartBinkVideo(BinkMediaPaths media, IBinkVideoDecoderFactory factory)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(factory);

        StopVideo();

        if (string.IsNullOrWhiteSpace(media.VideoPath))
        {
            GD.Print("[MainMenu] MainMenuLoop.bk2 not found; falling back to static main_menu_bg.webp backdrop.");
            return false;
        }

        var driver = new LoopingBinkPlaybackDriver();
        if (!driver.TryStart(factory, media.VideoPath, media.LibraryPath))
        {
            GD.PushWarning($"[MainMenu] MainMenuLoop.bk2 decoder unavailable ({driver.StartFailure ?? "unknown error"}); falling back to static main_menu_bg.webp backdrop.");
            driver.Dispose();
            return false;
        }

        var info = driver.Info;
        var image = Image.CreateEmpty((int)info.Width, (int)info.Height, false, Image.Format.Rgba8);
        var initialStep = driver.Step(0d);
        if (!initialStep.FrameDecoded)
        {
            GD.PushWarning($"[MainMenu] MainMenuLoop.bk2 failed to decode first frame ({initialStep.FailureReason ?? "unknown error"}); falling back to static main_menu_bg.webp backdrop.");
            driver.Dispose();
            return false;
        }

        image.SetData((int)info.Width, (int)info.Height, false, Image.Format.Rgba8, driver.RgbaFrameBuffer);
        var texture = ImageTexture.CreateFromImage(image);

        _videoDriver = driver;
        _videoImage = image;
        _videoTexture = texture;
        _videoView.Texture = texture;
        _videoView.Visible = true;
        _videoActive = true;

        StopLiveScene();

        GD.Print($"[MainMenu] Playing real MainMenuLoop.bk2 ({info.Width}x{info.Height} @ {info.FramesPerSecond:0.##} fps) from {media.VideoPath}");
        return true;
    }

    public void StopVideo()
    {
        var driver = _videoDriver;
        _videoDriver = null;
        driver?.Dispose();

        _videoImage = null;
        _videoTexture = null;
        _videoActive = false;

        if (_videoView is not null && IsInstanceValid(_videoView))
        {
            _videoView.Texture = null;
            _videoView.Visible = false;
        }
        RefreshFlatBackdrop();
    }

    public void ClearVideo() => StopVideo();

    public override void _ExitTree()
    {
        StopLiveScene();
        StopVideo();
    }

    public override void _Process(double delta)
    {
        if (_videoActive && _videoDriver is not null)
        {
            var step = _videoDriver.Step(delta);
            if (step.FrameDecoded && _videoImage is not null && _videoTexture is not null)
            {
                _videoImage.SetData(
                    (int)_videoDriver.Info.Width,
                    (int)_videoDriver.Info.Height,
                    false,
                    Image.Format.Rgba8,
                    _videoDriver.RgbaFrameBuffer);
                _videoTexture.Update(_videoImage);
            }
            else if (step.Stopped)
            {
                GD.PushWarning($"[MainMenu] MainMenuLoop.bk2 playback stopped ({step.FailureReason ?? "unknown error"}); falling back to static main_menu_bg.webp backdrop.");
                StopVideo();
            }
            return;
        }

        if (_liveScene is not null)
            return;

        var dt = (float)Math.Clamp(delta, 0.0, 0.1);
        _time += dt;

        UpdateArtworkLayout(dt);
        UpdateAmbientPulses();
    }

    private void UpdateArtworkLayout(float dt)
    {
        var viewport = Size;
        if (viewport.X <= 1.0 || viewport.Y <= 1.0)
            viewport = GetViewportRect().Size;

        if (!viewport.IsEqualApprox(_lastViewport))
        {
            _lastViewport = viewport;
            PositionDustEmitter(viewport);
        }

        if (_artTexture is null || _videoActive)
            return;

        var mouse = GetLocalMousePosition();
        var (nx, ny) = MainMenuBackdropMath.NormalizePointer((float)mouse.X, (float)mouse.Y, (float)viewport.X, (float)viewport.Y);

        var targetX = -nx * ParallaxStrength;
        var targetY = -ny * ParallaxStrength;
        _parallaxOffset.X = MainMenuMotion.Approach((float)_parallaxOffset.X, targetX, ParallaxFollowSpeed, dt);
        _parallaxOffset.Y = MainMenuMotion.Approach((float)_parallaxOffset.Y, targetY, ParallaxFollowSpeed, dt);

        var phase = (_time / BreathCycleSeconds) * MathF.Tau;
        var idleX = MathF.Sin(phase) * BreathDriftX + MathF.Sin(phase * 0.53f + 1.1f) * (BreathDriftX * 0.4f);
        var idleY = MathF.Cos(phase * 0.77f) * BreathDriftY;
        var extraZoom = 1f + (0.5f + 0.5f * MathF.Sin(phase * 0.65f)) * BreathZoomAmount;

        var combinedX = Math.Clamp((float)_parallaxOffset.X + idleX, -1f, 1f);
        var combinedY = Math.Clamp((float)_parallaxOffset.Y + idleY, -1f, 1f);

        var texSize = _artTexture.GetSize();
        var rect = MainMenuBackdropMath.ComputeCoverRect(
            (float)viewport.X,
            (float)viewport.Y,
            (float)texSize.X,
            (float)texSize.Y,
            MainMenuBackdropMath.DefaultOverscale,
            combinedX,
            combinedY,
            extraZoom);

        var newPos = new Vector2(rect.X, rect.Y);
        var newSize = new Vector2(rect.Width, rect.Height);
        if (!_artLayoutInitialized || MathF.Abs((float)(newPos.X - _lastArtPos.X)) > 0.05f || MathF.Abs((float)(newPos.Y - _lastArtPos.Y)) > 0.05f)
        {
            _artRect.Position = newPos;
            _lastArtPos = newPos;
        }
        if (!_artLayoutInitialized || MathF.Abs((float)(newSize.X - _lastArtSize.X)) > 0.05f || MathF.Abs((float)(newSize.Y - _lastArtSize.Y)) > 0.05f)
        {
            _artRect.Size = newSize;
            _lastArtSize = newSize;
        }
        _artLayoutInitialized = true;
    }

    private void UpdateAmbientPulses()
    {
        if (_videoActive)
            return;

        var rayPulseA = 0.075f + 0.025f * MathF.Sin(_time * 0.42f);
        var rayPulseB = 0.052f + 0.018f * MathF.Sin(_time * 0.31f + 1.7f);
        _rayPrimary.SelfModulate = new Color(1.0f, 0.80f, 0.46f, rayPulseA);
        _raySecondary.SelfModulate = new Color(1.0f, 0.84f, 0.52f, rayPulseB);

        var tungsten = 0.92f + 0.05f * MathF.Sin(_time * 2.1f) + 0.03f * MathF.Sin(_time * 6.7f);
        _lampRightGlow.SelfModulate = new Color(1.0f, 0.68f, 0.28f, 0.24f * tungsten);
        _lampMidGlow.SelfModulate = new Color(1.0f, 0.78f, 0.42f, 0.16f * tungsten);
        _windowBloom.SelfModulate = new Color(1.0f, 0.85f, 0.54f, 0.12f + 0.03f * MathF.Sin(_time * 0.45f));

        var crt = 0.86f + 0.14f * MathF.Sin(_time * 3.6f);
        _crtRightGlow.SelfModulate = new Color(0.28f, 0.95f, 0.68f, 0.14f * crt);
        _crtMidGlow.SelfModulate = new Color(0.28f, 0.95f, 0.68f, 0.10f * crt);
    }

    private void PositionDustEmitter(Vector2 viewport)
    {
        _dustParticles.Position = new Vector2((float)viewport.X * 0.74f, (float)viewport.Y * 0.22f);
        if (_dustParticles.ProcessMaterial is ParticleProcessMaterial mat)
            mat.EmissionBoxExtents = new Vector3((float)viewport.X * 0.36f, (float)viewport.Y * 0.26f, 0f);
    }

    private static TextureRect MakeAnchoredGlow(
        Texture2D texture,
        CanvasItemMaterial material,
        float left,
        float top,
        float right,
        float bottom,
        Color tint)
    {
        var rect = new TextureRect
        {
            Texture = texture,
            Material = material,
            SelfModulate = tint,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            AnchorLeft = left,
            AnchorTop = top,
            AnchorRight = right,
            AnchorBottom = bottom,
            OffsetLeft = 0f,
            OffsetTop = 0f,
            OffsetRight = 0f,
            OffsetBottom = 0f,
        };
        return rect;
    }

    private static GpuParticles2D CreateDustParticles(Texture2D moteTexture, CanvasItemMaterial addMaterial)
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

    private static Texture2D? LoadArtworkTexture(string resourcePath)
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
                var image = new Image();
                if (image.LoadWebpFromBuffer(bytes) == Error.Ok)
                    return ImageTexture.CreateFromImage(image);
            }
        }

        GD.PushWarning($"[MainMenuBackdrop] Artwork not found at {resourcePath}");
        return null;
    }

    private static GradientTexture2D CreateReadabilityGradient()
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

    private static GradientTexture2D CreateVignetteTexture()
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

    private static ImageTexture BuildRadialGlowTexture(int size)
    {
        var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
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

    private static ImageTexture BuildSoftBeamTexture(int width, int height)
    {
        var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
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
