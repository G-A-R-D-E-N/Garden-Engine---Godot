using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Graphics;

namespace OpenCommonwealth.UI.MainMenu;

public partial class ShaderWarmupWorker : Node
{
    private const int InitialDelayFrames = 4;
    private const int PostWarmFrames = 2;

    private readonly List<ShaderWarmupEntry> _entries = new();
    private SubViewport? _viewport;
    private WorldEnvironment? _worldEnv;
    private Godot.Environment? _skyEnv;
    private Godot.Environment? _spatialEnv;
    private Sky? _sky;
    private MeshInstance3D? _mesh;
    private Stopwatch _totalWatch = null!;
    private Stopwatch? _entryWatch;
    private int _index;
    private int _waitFrames = InitialDelayFrames;
    private bool _waitingRender;

    public override void _Ready()
    {
        base._Ready();
        if (DisplayServer.GetName() == "headless" || RenderingServer.GetRenderingDevice() == null)
        {
            EmitLine(ShaderWarmupPlan.FormatWorkerDone(0, 0));
            GetTree()?.Quit(0);
            return;
        }

        _entries.AddRange(ShaderWarmupPlan.FilterExisting(path => ResourceLoader.Exists(path)));
        if (_entries.Count == 0)
        {
            EmitLine(ShaderWarmupPlan.FormatWorkerDone(0, 0));
            GetTree()?.Quit(0);
            return;
        }

        BuildRig();
        _totalWatch = Stopwatch.StartNew();
        EmitLine(ShaderWarmupPlan.FormatWorkerProgress(0, _entries.Count, ShaderName(_entries[0].ResourcePath), 0));
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _entries.Clear();
            _viewport = null;
            _worldEnv = null;
            _skyEnv = null;
            _spatialEnv = null;
            _sky = null;
            _mesh = null;
        }
        base._Notification(what);
    }

    public override void _Process(double delta)
    {
        if (_waitFrames > 0)
        {
            _waitFrames--;
            return;
        }

        if (_waitingRender)
        {
            _waitingRender = false;
            _entryWatch?.Stop();
            long elapsedMs = _entryWatch?.ElapsedMilliseconds ?? 0;
            string doneName = ShaderName(_entries[_index].ResourcePath);
            _index++;
            string nextName = _index < _entries.Count ? ShaderName(_entries[_index].ResourcePath) : doneName;
            EmitLine(ShaderWarmupPlan.FormatWorkerProgress(_index, _entries.Count, nextName, elapsedMs));
            if (_index >= _entries.Count)
            {
                _totalWatch.Stop();
                EmitLine(ShaderWarmupPlan.FormatWorkerDone(_entries.Count, _totalWatch.ElapsedMilliseconds));
                GetTree()?.Quit(0);
                return;
            }
            _waitFrames = 1;
            return;
        }

        if (_index >= _entries.Count)
        {
            _totalWatch.Stop();
            EmitLine(ShaderWarmupPlan.FormatWorkerDone(_entries.Count, _totalWatch.ElapsedMilliseconds));
            GetTree()?.Quit(0);
            return;
        }

        var entry = _entries[_index];
        _entryWatch = Stopwatch.StartNew();
        WarmEntry(entry);
        _waitingRender = true;
        _waitFrames = PostWarmFrames;
    }

    private void BuildRig()
    {
        _viewport = new SubViewport
        {
            Name = "WarmupWorkerViewport",
            Size = new Vector2I(64, 64),
            OwnWorld3D = true,
            PositionalShadowAtlasSize = 0,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
        };
        AddChild(_viewport);

        var cam = new Camera3D { Name = "WarmupCamera", Position = new Vector3(0f, 0f, 2f) };
        _viewport.AddChild(cam);

        var sun = new DirectionalLight3D { Name = "WarmupSun", ShadowEnabled = false };
        sun.RotationDegrees = new Vector3(-45f, 35f, 0f);
        _viewport.AddChild(sun);

        _sky = new Sky
        {
            ProcessMode = Sky.ProcessModeEnum.Incremental,
            RadianceSize = Sky.RadianceSizeEnum.Size32,
        };
        _skyEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = _sky,
        };
        _spatialEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Colors.Black,
        };
        _worldEnv = new WorldEnvironment
        {
            Name = "WarmupWorldEnv",
            Environment = _spatialEnv,
        };
        _viewport.AddChild(_worldEnv);

        _mesh = new MeshInstance3D
        {
            Name = "WarmupMesh",
            Mesh = new BoxMesh { Size = new Vector3(0.25f, 0.25f, 0.25f) },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            GIMode = GeometryInstance3D.GIModeEnum.Disabled,
            Visible = false,
        };
        _viewport.AddChild(_mesh);
    }

    private void WarmEntry(ShaderWarmupEntry entry)
    {
        if (_viewport is null || _worldEnv is null || _mesh is null || _sky is null)
            return;

        var shader = ResourceLoader.Load<Shader>(entry.ResourcePath);
        if (shader is null)
            return;

        var material = new ShaderMaterial { Shader = shader };
        if (entry.Kind == ShaderWarmupKind.Sky)
        {
            _mesh.Visible = false;
            _mesh.MaterialOverride = null;
            _sky.SkyMaterial = material;
            _worldEnv.Environment = _skyEnv;
        }
        else
        {
            _sky.SkyMaterial = null;
            _worldEnv.Environment = _spatialEnv;
            _mesh.MaterialOverride = material;
            _mesh.Visible = true;
        }
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    private static string ShaderName(string path) =>
        System.IO.Path.GetFileNameWithoutExtension(path);

    private static void EmitLine(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }
}
