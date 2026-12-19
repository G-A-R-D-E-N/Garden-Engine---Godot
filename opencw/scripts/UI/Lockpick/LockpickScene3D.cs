using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Lockpick;
using System;

namespace OpenCommonwealth.UI.Lockpick;

public partial class LockpickScene3D : SubViewportContainer
{
    public const string LockModel = "Meshes/Interface/LockPicking/LockPickLock01.nif";
    public const string PinModel = "Meshes/Interface/LockPicking/LockPick01.nif";
    public const string PinNode = "bobbypin";
    public const float FovUnverified = 30f;
    public const float FramingUnverified = 1.35f;
    public const float AmbientEnergyUnverified = 0.6f;
    public static readonly Color AmbientColorUnverified = new(0.75f, 0.78f, 0.82f);
    public static readonly string[] LockNodes = ["lock", "frame", "screwdriver"];

    private readonly LockpickModelRig _lock;
    private readonly LockpickModelRig _pin;
    private readonly LockpickAnimator _animator;
    private LockpickView _view;

    private LockpickScene3D(LockpickModelRig lockRig, LockpickModelRig pinRig)
    {
        _lock = lockRig;
        _pin = pinRig;
        _animator = new LockpickAnimator(
            lockRig.Seconds(LockpickAnimator.IntroName), pinRig.Seconds(LockpickAnimator.IntroName), pinRig.Seconds(LockpickAnimator.DamageName),
            pinRig.Seconds(LockpickAnimator.BreakName), lockRig.Seconds(LockpickAnimator.TurnName));
        Name = "LockpickScene3D";
        Stretch = true;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public static LockpickScene3D? TryCreate()
    {
        LockpickModelRig? lockRig = null;
        LockpickModelRig? pinRig = null;
        LockpickScene3D? scene = null;
        try
        {
            if ((lockRig = LockpickModelRig.LoadRig(LockModel, "Lock", LockNodes)) is null)
                return null;
            if ((pinRig = LockpickModelRig.LoadRig(PinModel, "Pin", PinNode)) is null)
            {
                lockRig.Discard();
                return null;
            }
            scene = new LockpickScene3D(lockRig, pinRig);
            scene.BuildPickScene();
            return scene;
        }
        catch
        {
            if (scene is not null && GodotObject.IsInstanceValid(scene)) scene.Free();
            lockRig?.Discard();
            pinRig?.Discard();
            throw;
        }
    }

    public void Open(LockpickView view)
    {
        _view = view;
        _animator.Open();
        Pose();
    }

    public void BreakPin()
    {
        _animator.Break();
        Pose();
    }

    public bool Advance(double seconds, LockpickView view)
    {
        _view = view;
        var restarted = _animator.Tick(seconds, view.Stressed, view.Condition);
        Pose();
        return restarted;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _lock.Dispose();
            _pin.Dispose();
        }
        base._Notification(what);
    }

    private void BuildPickScene()
    {
        var viewport = new SubViewport
        {
            Name = "Viewport",
            TransparentBg = true,
            OwnWorld3D = true,
            HandleInputLocally = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
        };
        GameSettings.BindSubViewportAntiAliasing(viewport);
        AddChild(viewport);
        var world = new Node3D { Name = "World" };
        viewport.AddChild(world);
        world.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = AmbientColorUnverified,
                AmbientLightEnergy = AmbientEnergyUnverified,
            },
        });
        var size = DisplayServer.WindowGetSize();
        var aspect = size.Y > 0 ? size.X / (double)size.Y : LockpickIni.WideAspect;
        var rig = new Node3D { Name = "Rig", Position = ToGodot(LockpickIni.LockPosition(aspect) + LockpickIni.RotCenterOffset) };
        world.AddChild(rig);
        rig.AddChild(_lock.Root);
        rig.AddChild(_pin.Root);
        FrameRig(world, rig.Position);
    }

    private void Pose()
    {
        _lock.Pose(_animator.LockSequence, _animator.LockTime(_view.TurnAngle), null, 0);
        _pin.Pose(_animator.PinSequence, _animator.PinTime, _animator.PickFollows ? PinNode : null, _view.PickAngle);
    }

    private void FrameRig(Node3D world, Vector3 rigOrigin)
    {
        _lock.Pose(LockpickAnimator.TurnName, 0, null, 0);
        var box = _lock.Bounds();
        var radius = MathF.Max((float)box.Size.Length() * 0.5f, 0.01f);
        var distance = radius / MathF.Sin(Mathf.DegToRad(FovUnverified) * 0.5f) * FramingUnverified;
        var center = rigOrigin + box.GetCenter();
        world.AddChild(new Camera3D { Name = "Camera", Fov = FovUnverified, Near = distance * 0.05f, Far = distance * 4f + LockpickIni.LightRadius * WorldScale.Fo4ToGodot, Current = true, Position = center + new Vector3(0, 0, distance) });
        world.AddChild(new OmniLight3D
        {
            Name = "Key",
            LightColor = new Color(LockpickIni.DiffuseR, LockpickIni.DiffuseG, LockpickIni.DiffuseB),
            LightEnergy = LockpickIni.Brightness,
            OmniRange = LockpickIni.LightRadius * WorldScale.Fo4ToGodot,
            Position = ToGodot(LockpickIni.LightPos),
        });
        _pin.Pose(LockpickAnimator.IntroName, 0, PinNode, 0);
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 nif)
    {
        var v = LockpickRig.ToGodotAxes(nif, WorldScale.Fo4ToGodot);
        return new Vector3(v.X, v.Y, v.Z);
    }
}
