using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.UI.Lockpick;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.MainMenu;

public partial class MainMenuLiveScene : SubViewportContainer
{
    private readonly Dictionary<string, Node3D?> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Node3D _world = new() { Name = "World" };
    private readonly Camera3D _camera;
    private double _seconds;

    public MainMenuLiveScene()
    {
        Name = "MainMenuLiveScene";
        Stretch = true;
        MouseFilter = MouseFilterEnum.Ignore;
        var viewport = new SubViewport
        {
            Name = "Viewport",
            TransparentBg = false,
            OwnWorld3D = true,
            HandleInputLocally = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
        };
        GameSettings.BindSubViewportAntiAliasing(viewport);
        AddChild(viewport);
        viewport.AddChild(_world);
        _world.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = Colors.Black,
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(MainMenuLiveStage.AmbientRed, MainMenuLiveStage.AmbientGreen, MainMenuLiveStage.AmbientBlue),
                AmbientLightEnergy = MainMenuLiveStage.AmbientEnergy,
            },
        });
        var reach = (MainMenuLiveStage.RoomMax - MainMenuLiveStage.RoomMin).Length() * WorldScale.Fo4ToGodot;
        _camera = new Camera3D { Name = "Camera", Fov = MainMenuLiveStage.FovDegrees, Near = 0.05f, Far = reach * 4f, Current = true };
        _world.AddChild(_camera);
        foreach (var light in MainMenuLiveStage.Lights)
        {
            _world.AddChild(new OmniLight3D
            {
                LightColor = new Color(light.Red, light.Green, light.Blue),
                LightEnergy = light.Energy,
                OmniRange = light.Range * WorldScale.Fo4ToGodot,
                ShadowEnabled = light.Shadow,
                Position = ToGodot(light.Position),
            });
        }
        Aim();
    }

    public bool AddPiece(MainMenuStagePiece piece)
    {
        Node3D? node;
        if (_loaded.TryGetValue(piece.Nif, out var first))
        {
            node = first is not null && IsInstanceValid(first) ? first.Duplicate() as Node3D : null;
        }
        else
        {
            using var rig = LockpickModelRig.LoadRig(piece.Nif, piece.Name);
            _loaded[piece.Nif] = node = rig?.Root;
        }
        if (node is null)
        {
            GD.PushWarning(piece.Required
                ? $"[MainMenu] The live background needs {piece.Name} ({piece.Nif}) and it could not be loaded."
                : $"[MainMenu] Live background piece {piece.Name} ({piece.Nif}) could not be loaded; skipped.");
            return !piece.Required;
        }
        if (!IsInstanceValid(_world))
        {
            GD.PushWarning($"[MainMenu] Live background world is no longer valid; cannot attach {piece.Name} ({piece.Nif}).");
            node.QueueFree();
            return false;
        }
        node.Name = piece.Name;
        node.Position = ToGodot(piece.Position);
        node.RotationDegrees = new Vector3(0f, piece.YawDegrees, 0f);
        _world.AddChild(node);
        return true;
    }

    public override void _EnterTree() => SetProcess(true);

    public override void _ExitTree() => SetProcess(false);

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
            _loaded.Clear();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        _seconds += Math.Clamp(delta, 0.0, 0.1);
        Aim();
    }

    private void Aim()
    {
        if (!IsInstanceValid(_camera)) return;
        var shot = MainMenuLiveStage.Shot(_seconds);
        _camera.LookAtFromPosition(ToGodot(shot.Eye), ToGodot(shot.Target), Vector3.Up);
    }

    private static Vector3 ToGodot(System.Numerics.Vector3 fo4)
    {
        var v = LockpickRig.ToGodotAxes(fo4, WorldScale.Fo4ToGodot);
        return new Vector3(v.X, v.Y, v.Z);
    }
}
