using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using System;
using System.Threading;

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

    private const int VideoRingSize = 16;

    private Texture2D? _artTexture;
    private LoopingBinkPlaybackDriver? _videoDriver;
    private readonly object _videoRingLock = new();
    private byte[][]? _videoRing;
    private int _videoReadIdx;
    private int _videoWriteIdx;
    private int _videoCount;
    private bool _videoStoppedByThread;
    private string? _videoStopReason;
    private volatile bool _videoStopRequested;
    private Thread? _videoDecodeThread;
    private double _videoFrameDuration = 1.0 / 30.0;
    private double _videoAccumulator;
    private int _videoHitchLogCount;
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
        base._Ready();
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

        _artTexture = MainMenuBackdropArt.LoadArtworkTexture(DefaultArtworkPath);
        _artRect = new TextureRect
        {
            Name = "GarageBackdrop",
            Texture = _artTexture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        AddChild(_artRect);

        var addMaterial = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
        var radialGlow = MainMenuBackdropArt.BuildRadialGlowTexture(64);
        var rayTexture = MainMenuBackdropArt.BuildSoftBeamTexture(128, 128);

        _godRayHost = new Control { Name = "GodRays", MouseFilter = MouseFilterEnum.Ignore };
        _artRect.AddChild(_godRayHost);
        _godRayHost.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _rayPrimary = MainMenuBackdropArt.MakeAnchoredGlow(rayTexture, addMaterial, 0.44f, -0.06f, 1.04f, 0.84f, new Color(1.0f, 0.80f, 0.46f, 0.09f));
        _raySecondary = MainMenuBackdropArt.MakeAnchoredGlow(rayTexture, addMaterial, 0.30f, 0.02f, 0.84f, 0.78f, new Color(1.0f, 0.84f, 0.52f, 0.06f));
        _godRayHost.AddChild(_rayPrimary);
        _godRayHost.AddChild(_raySecondary);

        _windowBloom = MainMenuBackdropArt.MakeAnchoredGlow(radialGlow, addMaterial, 0.74f, -0.10f, 1.08f, 0.36f, new Color(1.0f, 0.85f, 0.54f, 0.14f));
        _lampRightGlow = MainMenuBackdropArt.MakeAnchoredGlow(radialGlow, addMaterial, 0.85f, 0.38f, 1.04f, 0.65f, new Color(1.0f, 0.68f, 0.28f, 0.24f));
        _lampMidGlow = MainMenuBackdropArt.MakeAnchoredGlow(radialGlow, addMaterial, 0.54f, 0.41f, 0.68f, 0.60f, new Color(1.0f, 0.78f, 0.42f, 0.16f));
        _crtRightGlow = MainMenuBackdropArt.MakeAnchoredGlow(radialGlow, addMaterial, 0.81f, 0.52f, 0.93f, 0.69f, new Color(0.28f, 0.95f, 0.68f, 0.14f));
        _crtMidGlow = MainMenuBackdropArt.MakeAnchoredGlow(radialGlow, addMaterial, 0.53f, 0.50f, 0.61f, 0.63f, new Color(0.28f, 0.95f, 0.68f, 0.10f));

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

        _dustParticles = MainMenuBackdropArt.CreateDustParticles(MainMenuBackdropArt.BuildRadialGlowTexture(32), addMaterial);
        AddChild(_dustParticles);

        _readabilityScrim = new TextureRect
        {
            Name = "LeftReadabilityGradient",
            Texture = MainMenuBackdropArt.CreateReadabilityGradient(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        AddChild(_readabilityScrim);
        _readabilityScrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _vignette = new TextureRect
        {
            Name = "CinematicVignette",
            Texture = MainMenuBackdropArt.CreateVignetteTexture(),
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
            if (tree is null)
                return;
            for (var frame = 0; frame < 2; frame++)
            {
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (!IsInstanceValid(this) || !IsInsideTree() || build != _liveBuild)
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
                if (!IsInstanceValid(this) || !IsInsideTree() || build != _liveBuild)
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
        var initialStep = driver.Step(0d);
        if (!initialStep.FrameDecoded)
        {
            GD.PushWarning($"[MainMenu] MainMenuLoop.bk2 failed to decode first frame ({initialStep.FailureReason ?? "unknown error"}); falling back to static main_menu_bg.webp backdrop.");
            driver.Dispose();
            return false;
        }

        var image = Image.CreateEmpty((int)info.Width, (int)info.Height, false, Image.Format.Rgba8);
        image.SetData((int)info.Width, (int)info.Height, false, Image.Format.Rgba8, driver.RgbaFrameBuffer);
        var texture = ImageTexture.CreateFromImage(image);

        _videoDriver = driver;
        _videoImage = image;
        _videoTexture = texture;
        _videoView.Texture = texture;
        _videoView.Visible = true;
        _videoActive = true;
        if (_dustParticles is not null && IsInstanceValid(_dustParticles))
        {
            _dustParticles.Emitting = false;
            _dustParticles.Visible = false;
        }
        _videoFrameDuration = 1.0 / (info.FramesPerSecond > 0d ? info.FramesPerSecond : 30.0);
        _videoAccumulator = 0.0;

        int rgbaBytes = info.RgbaFrameByteCount;
        var ring = new byte[VideoRingSize][];
        for (int i = 0; i < VideoRingSize; i++)
            ring[i] = new byte[rgbaBytes];
        lock (_videoRingLock)
        {
            _videoRing = ring;
            _videoReadIdx = 0;
            _videoWriteIdx = 0;
            _videoCount = 0;
            _videoStoppedByThread = false;
            _videoStopReason = null;
        }
        _videoStopRequested = false;
        var capturedDriver = driver;
        var capturedRing = ring;
        double capturedFrameDuration = _videoFrameDuration;
        _videoDecodeThread = new Thread(() => VideoDecodeLoop(capturedDriver, capturedRing, capturedFrameDuration))
        {
            IsBackground = true,
            Name = "MainMenuBinkDecoder",
        };
        _videoDecodeThread.Start();

        StopLiveScene();

        GD.Print($"[MainMenu] Playing real MainMenuLoop.bk2 ({info.Width}x{info.Height} @ {info.FramesPerSecond:0.##} fps) from {media.VideoPath}");
        return true;
    }

    private void VideoDecodeLoop(LoopingBinkPlaybackDriver driver, byte[][] ring, double frameDuration)
    {
        try
        {
            while (!_videoStopRequested)
            {
                lock (_videoRingLock)
                {
                    while (!_videoStopRequested && _videoCount >= VideoRingSize)
                        Monitor.Wait(_videoRingLock, 50);
                    if (_videoStopRequested) return;
                }

                var step = driver.Step(frameDuration);
                if (_videoStopRequested) return;

                lock (_videoRingLock)
                {
                    if (step.FrameDecoded)
                    {
                        driver.RgbaFrame.CopyTo(ring[_videoWriteIdx]);
                        _videoWriteIdx = (_videoWriteIdx + 1) % VideoRingSize;
                        _videoCount++;
                    }
                    else if (step.Stopped)
                    {
                        _videoStoppedByThread = true;
                        _videoStopReason = step.FailureReason;
                        Monitor.PulseAll(_videoRingLock);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            lock (_videoRingLock)
            {
                _videoStoppedByThread = true;
                _videoStopReason = ex.Message;
                Monitor.PulseAll(_videoRingLock);
            }
        }
        finally
        {
            driver.Dispose();
        }
    }

    public void StopVideo()
    {
        _videoStopRequested = true;
        lock (_videoRingLock)
            Monitor.PulseAll(_videoRingLock);
        var thread = _videoDecodeThread;
        _videoDecodeThread = null;
        var driver = _videoDriver;
        _videoDriver = null;
        if (thread is null)
            driver?.Dispose();

        lock (_videoRingLock)
        {
            _videoRing = null;
            _videoCount = 0;
            _videoReadIdx = 0;
            _videoWriteIdx = 0;
            _videoStoppedByThread = false;
            _videoStopReason = null;
        }

        _videoActive = false;

        if (_videoView is not null && IsInstanceValid(_videoView))
        {
            _videoView.Texture = null;
            _videoView.Visible = false;
        }
        _videoImage?.Dispose();
        _videoImage = null;
        _videoTexture?.Dispose();
        _videoTexture = null;
        RefreshFlatBackdrop();
    }

    public void ClearVideo() => StopVideo();

    public override void _ExitTree()
    {
        StopLiveScene();
        StopVideo();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            StopLiveScene();
            StopVideo();
        }
        base._Notification(what);
    }

    public override void _Process(double delta)
    {
        if (_videoActive && _videoDriver is not null)
        {
            _videoAccumulator = Math.Min(_videoAccumulator + Math.Max(delta, 0.0), _videoFrameDuration * 2.0);
            if (_videoAccumulator >= _videoFrameDuration)
            {
                byte[]? rgba = null;
                bool stopped = false;
                string? failure = null;
                lock (_videoRingLock)
                {
                    if (_videoCount > 0 && _videoRing is not null)
                    {
                        rgba = _videoRing[_videoReadIdx];
                    }
                    else if (_videoStoppedByThread)
                    {
                        stopped = true;
                        failure = _videoStopReason;
                    }
                }

                if (rgba is not null)
                {
                    _videoAccumulator -= _videoFrameDuration;
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    long t1 = t0;
                    if (_videoImage is not null && _videoTexture is not null)
                    {
                        _videoImage.SetData(
                            (int)_videoDriver.Info.Width,
                            (int)_videoDriver.Info.Height,
                            false,
                            Image.Format.Rgba8,
                            rgba);
                        t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                        _videoTexture.Update(_videoImage);
                    }
                    long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                    int remaining;
                    lock (_videoRingLock)
                    {
                        _videoReadIdx = (_videoReadIdx + 1) % VideoRingSize;
                        _videoCount--;
                        remaining = _videoCount;
                        Monitor.Pulse(_videoRingLock);
                    }
                    if (delta >= 0.025 && _videoHitchLogCount < 12)
                    {
                        _videoHitchLogCount++;
                        double inv = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        GD.Print($"[MainMenuVideo] hitch delta={delta * 1000.0:F1}ms setData={(t1 - t0) * inv:F1}ms texUpdate={(t2 - t1) * inv:F1}ms ring={remaining} gc=({GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)})");
                    }
                }
                else if (stopped)
                {
                    GD.PushWarning($"[MainMenu] MainMenuLoop.bk2 playback stopped ({failure ?? "unknown error"}); falling back to static main_menu_bg.webp backdrop.");
                    StopVideo();
                }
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
}
