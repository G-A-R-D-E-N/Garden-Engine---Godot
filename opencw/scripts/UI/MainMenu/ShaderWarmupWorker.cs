using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Graphics;

namespace OpenCommonwealth.UI.MainMenu;

public partial class ShaderWarmupWorker : Node
{
    private const int InitialDelayFrames = 2;
    private const int PostWarmFrames = 1;

    private sealed class SpatialLane
    {
        public MeshInstance3D Mesh = null!;
        public MeshInstance3D ColorUv2Mesh = null!;
        public MultiMeshInstance3D MultiMesh = null!;
        public Skeleton3D Skeleton = null!;
        public MeshInstance3D SkinnedMesh = null!;
    }

    private sealed class SkyLane
    {
        public SubViewport Viewport = null!;
        public Sky Sky = null!;
    }

    private readonly List<ShaderWarmupEntry> _entries = new();
    private readonly List<SpatialLane> _lanes = new();
    private readonly List<SkyLane> _skyLanes = new();
    private SubViewport? _viewport;
    private WorldEnvironment? _worldEnv;
    private Godot.Environment? _skyEnv;
    private Godot.Environment? _spatialEnv;
    private Godot.Environment? _spatialNoSsgiEnv;
    private Godot.Environment? _fogEnv;
    private Sky? _sky;
    private MeshInstance3D? _subsurfaceMesh;
    private FogVolume? _fogVolume;
    private GpuParticles3D? _particles;
    private int _maxSpatialLanes = 1;
    private int _groupCount;
    private int _spatialPass; // 0 = sss+exterior env, 1 = sss+CharGen/no-ssgi env
    private Stopwatch _totalWatch = null!;
    private Stopwatch? _groupWatch;
    private int _index;
    private int _waitFrames = InitialDelayFrames;
    private bool _waitingRender;

    public override void _Ready()
    {
        base._Ready();
        if (DisplayServer.GetName() == "headless" || RenderingServer.GetRenderingDevice() == null)
        {
            EmitLine(ShaderWarmupPlan.FormatWorkerDone(0, 0));
            ExitFast(0);
            return;
        }

        var all = ShaderWarmupPlan.FilterExisting(path => ResourceLoader.Exists(path));
        string? rawIndices = System.Environment.GetEnvironmentVariable(ShaderWarmupPlan.WorkerIndicesEnvVar);
        if (!string.IsNullOrWhiteSpace(rawIndices))
        {
            int[] indices = ShaderWarmupPlan.ParseIndices(rawIndices, all.Count);
            foreach (int idx in indices)
                _entries.Add(all[idx]);
        }
        else
        {
            int start = ParseEnvInt("GARDEN_WARMUP_START", 0);
            int count = ParseEnvInt("GARDEN_WARMUP_COUNT", all.Count);
            int clampedStart = Math.Clamp(start, 0, all.Count);
            int take = Math.Clamp(count, 0, all.Count - clampedStart);
            for (int i = 0; i < take; i++)
                _entries.Add(all[clampedStart + i]);
        }

        if (_entries.Count == 0)
        {
            EmitLine(ShaderWarmupPlan.FormatWorkerDone(0, 0));
            ExitFast(0);
            return;
        }

        _maxSpatialLanes = ShaderWarmupPlan.InProcessSpatialLanes(System.Environment.ProcessorCount);
        BuildRig();
        if (!AddSubsurfaceTrigger())
        {
            // No done line and a non-zero exit, so the overlay does not save the warmup stamp.
            GD.PushError($"[ShaderWarmup] Cannot load {ShaderWarmupPlan.SubsurfaceTriggerShader}.");
            SetProcess(false);
            ExitFast(1);
            return;
        }
        _totalWatch = Stopwatch.StartNew();
    }

    private static int ParseEnvInt(string name, int fallback) =>
        int.TryParse(System.Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _entries.Clear();
            _lanes.Clear();
            _skyLanes.Clear();
            _viewport = null;
            _worldEnv = null;
            _skyEnv = null;
            _spatialEnv = null;
            _spatialNoSsgiEnv = null;
            _fogEnv = null;
            _sky = null;
            _subsurfaceMesh = null;
            _fogVolume = null;
            _particles = null;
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
            if (_entries[_index].Kind == ShaderWarmupKind.Spatial && _spatialPass < 1)
            {
                _spatialPass++;
                WarmCurrentGroup();
                _waitingRender = true;
                _waitFrames = PostWarmFrames;
                return;
            }
            _spatialPass = 0;
            _groupWatch?.Stop();
            long elapsedMs = _groupWatch?.ElapsedMilliseconds ?? 0;
            long perShaderMs = _groupCount > 1 ? elapsedMs / _groupCount : elapsedMs;
            for (int i = 0; i < _groupCount; i++)
            {
                string doneName = ShaderName(_entries[_index + i].ResourcePath);
                EmitLine(ShaderWarmupPlan.FormatWorkerProgress(_index + i + 1, _entries.Count, doneName, perShaderMs));
            }
            _index += _groupCount;
            if (_index >= _entries.Count)
            {
                FinishBatch();
                return;
            }
            StartNextGroup();
            return;
        }

        if (_index >= _entries.Count)
        {
            FinishBatch();
            return;
        }

        StartNextGroup();
    }

    private void StartNextGroup()
    {
        _spatialPass = 0;
        _groupCount = ComputeGroupSize(_index);
        _groupWatch = Stopwatch.StartNew();
        WarmCurrentGroup();
        _waitingRender = true;
        _waitFrames = PostWarmFrames;
    }

    private int ComputeGroupSize(int start)
    {
        var first = _entries[start];
        if (first.Kind == ShaderWarmupKind.Sky)
        {
            int skyCount = 1;
            while (skyCount < _maxSpatialLanes && start + skyCount < _entries.Count
                && _entries[start + skyCount].Kind == ShaderWarmupKind.Sky)
            {
                skyCount++;
            }
            return skyCount;
        }
        if (first.Kind != ShaderWarmupKind.Spatial)
            return 1;
        int maxLanes = first.Heavy ? Math.Min(_maxSpatialLanes, 3) : _maxSpatialLanes;
        int count = 1;
        while (count < maxLanes && start + count < _entries.Count)
        {
            var next = _entries[start + count];
            if (next.Kind != ShaderWarmupKind.Spatial || next.Heavy != first.Heavy)
                break;
            count++;
        }
        return count;
    }

    private void EnsureSkyLanes(int needed)
    {
        while (_skyLanes.Count < needed)
        {
            int idx = _skyLanes.Count;
            var vp = new SubViewport
            {
                Name = $"WarmupSkyViewport_{idx}",
                Size = new Vector2I(64, 64),
                OwnWorld3D = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                RenderTargetClearMode = SubViewport.ClearMode.Always,
            };
            AddChild(vp);
            vp.AddChild(new Camera3D { Name = $"WarmupSkyCam_{idx}", Position = new Vector3(0f, 0f, 2f) });
            var sky = new Sky
            {
                ProcessMode = Sky.ProcessModeEnum.Incremental,
                RadianceSize = Sky.RadianceSizeEnum.Size32,
            };
            var env = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = sky,
            };
            vp.AddChild(new WorldEnvironment { Name = $"WarmupSkyEnv_{idx}", Environment = env });
            _skyLanes.Add(new SkyLane { Viewport = vp, Sky = sky });
        }
    }

    private void FinishBatch()
    {
        RenderingServer.ForceSync();
        _totalWatch.Stop();
        EmitLine(ShaderWarmupPlan.FormatWorkerDone(_entries.Count, _totalWatch.ElapsedMilliseconds));
        ExitFast(0);
    }

    private static void ExitFast(int code)
    {
        try
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
        catch (Exception)
        {
            // Ignore stream flush errors during fast worker exit.
        }
        System.Environment.Exit(code);
    }

    private void BuildRig()
    {
        _viewport = new SubViewport
        {
            Name = "WarmupWorkerViewport",
            Size = new Vector2I(64, 64),
            OwnWorld3D = true,
            PositionalShadowAtlasSize = 1024,
            UseTaa = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
        };
        AddChild(_viewport);

        var cam = new Camera3D { Name = "WarmupCamera", Position = new Vector3(0f, 0f, 2f) };
        _viewport.AddChild(cam);

        var sun = new DirectionalLight3D { Name = "WarmupSun", ShadowEnabled = true };
        sun.RotationDegrees = new Vector3(-45f, 35f, 0f);
        _viewport.AddChild(sun);

        // DualParaboloid shadow mode compiles DEPTH_PASS_DP (v1/v11) alongside sun's v0.
        var omni = new OmniLight3D
        {
            Name = "WarmupOmni",
            Position = new Vector3(1f, 1f, 1.5f),
            OmniRange = 8f,
            ShadowEnabled = true,
            OmniShadowMode = OmniLight3D.ShadowMode.DualParaboloid,
        };
        _viewport.AddChild(omni);

        BuildEnvironments();
        BuildSpatialLanes();

        _fogVolume = new FogVolume
        {
            Name = "WarmupFogVolume",
            Size = new Vector3(2f, 2f, 2f),
            Visible = false,
        };
        _viewport.AddChild(_fogVolume);

        _particles = new GpuParticles3D
        {
            Name = "WarmupParticles",
            Amount = 1,
            DrawPass1 = new BoxMesh { Size = new Vector3(0.1f, 0.1f, 0.1f) },
            Emitting = false,
            Visible = false,
        };
        _viewport.AddChild(_particles);
    }

    private void BuildEnvironments()
    {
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
            SsgiEnabled = true,
            GlowEnabled = true,
            FogEnabled = true,
        };
        LightingQuality.ApplyEnvironment(_spatialEnv);
        _spatialEnv.FogEnabled = true;

        // Matches CharGen and interior suppression (AO preserved; SSGI/SSR/fog disabled).
        _spatialNoSsgiEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Colors.Black,
            SsgiEnabled = false,
            GlowEnabled = true,
        };
        LightingQuality.ApplyEnvironment(_spatialNoSsgiEnv);
        _spatialNoSsgiEnv.Set("ssil_enabled", false);
        _spatialNoSsgiEnv.SsgiEnabled = false;
        _spatialNoSsgiEnv.SsrEnabled = false;
        _spatialNoSsgiEnv.FogEnabled = false;
        _spatialNoSsgiEnv.VolumetricFogEnabled = false;
        _fogEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Colors.Black,
            VolumetricFogEnabled = true,
        };
        _worldEnv = new WorldEnvironment
        {
            Name = "WarmupWorldEnv",
            Environment = _spatialEnv,
        };
        _viewport!.AddChild(_worldEnv);
    }

    private void BuildSpatialLanes()
    {
        var sharedBox = new BoxMesh { Size = new Vector3(0.18f, 0.18f, 0.18f) };
        var sharedColorUv2 = BuildColorUv2Quad();
        var sharedSkinned = BuildSkinnedQuad();
        var sharedMmBox = new BoxMesh { Size = new Vector3(0.12f, 0.12f, 0.12f) };

        for (int laneIdx = 0; laneIdx < _maxSpatialLanes; laneIdx++)
        {
            float zOff = -laneIdx * 0.05f;
            var lane = new SpatialLane();

            lane.Mesh = new MeshInstance3D
            {
                Name = $"WarmupMesh_{laneIdx}",
                Mesh = sharedBox,
                Position = new Vector3(-0.25f, 0f, zOff),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                Visible = false,
            };
            _viewport!.AddChild(lane.Mesh);

            lane.ColorUv2Mesh = new MeshInstance3D
            {
                Name = $"WarmupColorUv2Mesh_{laneIdx}",
                Mesh = sharedColorUv2,
                Position = new Vector3(0.25f, 0f, zOff),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                Visible = false,
            };
            _viewport.AddChild(lane.ColorUv2Mesh);

            var mm = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true,
                UseCustomData = true,
                Mesh = sharedMmBox,
                InstanceCount = 2,
            };
            mm.SetInstanceTransform(0, new Transform3D(Basis.Identity, new Vector3(-0.35f, -0.25f, zOff)));
            mm.SetInstanceTransform(1, new Transform3D(Basis.Identity, new Vector3(0.35f, -0.25f, zOff)));
            mm.SetInstanceColor(0, Colors.White);
            mm.SetInstanceColor(1, Colors.White);
            mm.SetInstanceCustomData(0, new Color(1f, 0f, 0f, 1f));
            mm.SetInstanceCustomData(1, new Color(0f, 1f, 0f, 1f));
            lane.MultiMesh = new MultiMeshInstance3D
            {
                Name = $"WarmupMultiMesh_{laneIdx}",
                Multimesh = mm,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                Visible = false,
            };
            _viewport.AddChild(lane.MultiMesh);

            lane.Skeleton = new Skeleton3D { Name = $"WarmupSkeleton_{laneIdx}" };
            lane.Skeleton.AddBone("root");
            lane.Skeleton.SetBoneRest(0, Transform3D.Identity);
            _viewport.AddChild(lane.Skeleton);

            lane.SkinnedMesh = new MeshInstance3D
            {
                Name = $"WarmupSkinnedMesh_{laneIdx}",
                Mesh = sharedSkinned,
                Position = new Vector3(0f, 0.25f, zOff),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.On,
                GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                Visible = false,
            };
            lane.Skeleton.AddChild(lane.SkinnedMesh);

            _lanes.Add(lane);
        }
    }

    private bool AddSubsurfaceTrigger()
    {
        var trigger = ResourceLoader.Load<Shader>(ShaderWarmupPlan.SubsurfaceTriggerShader);
        if (trigger is null)
            return false;
        _subsurfaceMesh = new MeshInstance3D
        {
            Name = "WarmupSubsurfaceMesh",
            Mesh = BuildColorUv2Quad(),
            MaterialOverride = new ShaderMaterial { Shader = trigger },
            Position = new Vector3(0f, -0.5f, 0f),
            GIMode = GeometryInstance3D.GIModeEnum.Disabled,
            Visible = false,
        };
        _viewport!.AddChild(_subsurfaceMesh);
        return true;
    }

    private static ArrayMesh BuildSkinnedQuad()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
        {
            new(-0.12f, -0.12f, 0f), new(0.12f, -0.12f, 0f), new(0.12f, 0.12f, 0f),
            new(-0.12f, -0.12f, 0f), new(0.12f, 0.12f, 0f), new(-0.12f, 0.12f, 0f),
        };
        arrays[(int)Mesh.ArrayType.Normal] = new Vector3[]
        {
            Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back,
        };
        arrays[(int)Mesh.ArrayType.Tangent] = new float[]
        {
            1,0,0,1, 1,0,0,1, 1,0,0,1, 1,0,0,1, 1,0,0,1, 1,0,0,1,
        };
        arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[]
        {
            new(0, 0), new(1, 0), new(1, 1), new(0, 0), new(1, 1), new(0, 1),
        };
        arrays[(int)Mesh.ArrayType.Bones] = new int[]
        {
            0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0,
        };
        arrays[(int)Mesh.ArrayType.Weights] = new float[]
        {
            1,0,0,0, 1,0,0,0, 1,0,0,0, 1,0,0,0, 1,0,0,0, 1,0,0,0,
        };
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static ArrayMesh BuildColorUv2Quad()
    {
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[]
        {
            new(-0.15f, -0.15f, 0f), new(0.15f, -0.15f, 0f), new(0.15f, 0.15f, 0f),
            new(-0.15f, -0.15f, 0f), new(0.15f, 0.15f, 0f), new(-0.15f, 0.15f, 0f),
        };
        arrays[(int)Mesh.ArrayType.Normal] = new Vector3[]
        {
            Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back, Vector3.Back,
        };
        arrays[(int)Mesh.ArrayType.Tangent] = new float[]
        {
            1,0,0,1, 1,0,0,1, 1,0,0,1, 1,0,0,1, 1,0,0,1, 1,0,0,1,
        };
        arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[]
        {
            new(0, 0), new(1, 0), new(1, 1), new(0, 0), new(1, 1), new(0, 1),
        };
        arrays[(int)Mesh.ArrayType.TexUV2] = new Vector2[]
        {
            new(0, 0), new(1, 0), new(1, 1), new(0, 0), new(1, 1), new(0, 1),
        };
        arrays[(int)Mesh.ArrayType.Color] = new Color[]
        {
            Colors.White, Colors.White, Colors.White, Colors.White, Colors.White, Colors.White,
        };
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void HideAllRigNodes()
    {
        for (int i = 0; i < _lanes.Count; i++)
        {
            var lane = _lanes[i];
            lane.Mesh.Visible = false;
            lane.Mesh.MaterialOverride = null;
            lane.ColorUv2Mesh.Visible = false;
            lane.ColorUv2Mesh.MaterialOverride = null;
            lane.MultiMesh.Visible = false;
            lane.MultiMesh.MaterialOverride = null;
            lane.SkinnedMesh.Visible = false;
            lane.SkinnedMesh.MaterialOverride = null;
        }
        if (_subsurfaceMesh is not null)
            _subsurfaceMesh.Visible = false;
        if (_fogVolume is not null)
        {
            _fogVolume.Visible = false;
            _fogVolume.Material = null;
        }
        if (_particles is not null)
        {
            _particles.Emitting = false;
            _particles.Visible = false;
            _particles.ProcessMaterial = null;
        }
        _sky!.SkyMaterial = null;
        for (int i = 0; i < _skyLanes.Count; i++)
            _skyLanes[i].Sky.SkyMaterial = null;
    }

    private void WarmCurrentGroup()
    {
        if (_viewport is null || _worldEnv is null || _sky is null || _lanes.Count == 0)
            return;

        HideAllRigNodes();
        var first = _entries[_index];

        switch (first.Kind)
        {
            case ShaderWarmupKind.Sky:
                if (!WarmSkyGroup(first))
                    return;
                break;

            case ShaderWarmupKind.Fog:
                if (!WarmFogGroup(first))
                    return;
                break;

            case ShaderWarmupKind.Particles:
                if (!WarmParticlesGroup(first))
                    return;
                break;

            default:
                WarmSpatialGroup();
                break;
        }

        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    private bool WarmSkyGroup(ShaderWarmupEntry first)
    {
        if (_groupCount > 1)
        {
            EnsureSkyLanes(_groupCount);
            for (int i = 0; i < _groupCount && i < _skyLanes.Count; i++)
            {
                var skyShader = ResourceLoader.Load<Shader>(_entries[_index + i].ResourcePath);
                if (skyShader is null)
                    continue;
                _skyLanes[i].Sky.SkyMaterial = new ShaderMaterial { Shader = skyShader };
                _skyLanes[i].Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            }
            return false;
        }
        var shader = ResourceLoader.Load<Shader>(first.ResourcePath);
        if (shader is null)
            return false;
        _sky!.SkyMaterial = new ShaderMaterial { Shader = shader };
        _worldEnv!.Environment = _skyEnv;
        return true;
    }

    private bool WarmFogGroup(ShaderWarmupEntry first)
    {
        var shader = ResourceLoader.Load<Shader>(first.ResourcePath);
        if (shader is null)
            return false;
        _worldEnv!.Environment = _fogEnv;
        if (_fogVolume is not null)
        {
            _fogVolume.Material = new ShaderMaterial { Shader = shader };
            _fogVolume.Visible = true;
        }
        return true;
    }

    private bool WarmParticlesGroup(ShaderWarmupEntry first)
    {
        var shader = ResourceLoader.Load<Shader>(first.ResourcePath);
        if (shader is null)
            return false;
        _worldEnv!.Environment = _spatialNoSsgiEnv;
        if (_particles is not null)
        {
            _particles.ProcessMaterial = new ShaderMaterial { Shader = shader };
            _particles.Visible = true;
            _particles.Emitting = true;
        }
        return true;
    }

    private void WarmSpatialGroup()
    {
        _worldEnv!.Environment = _spatialPass == 1 ? _spatialNoSsgiEnv : _spatialEnv;
        for (int i = 0; i < _groupCount && i < _lanes.Count; i++)
        {
            var entry = _entries[_index + i];
            var shader = LoadWarmupShader(entry);
            if (shader is null)
                continue;
            var material = new ShaderMaterial { Shader = shader };
            var lane = _lanes[i];
            lane.Mesh.MaterialOverride = material;
            lane.Mesh.Visible = true;
            lane.ColorUv2Mesh.MaterialOverride = material;
            lane.ColorUv2Mesh.Visible = true;
            if (entry.Meshes.HasFlag(ShaderWarmupMeshes.MultiMesh))
            {
                lane.MultiMesh.MaterialOverride = material;
                lane.MultiMesh.Visible = true;
            }
            if (entry.Meshes.HasFlag(ShaderWarmupMeshes.Skinned))
            {
                lane.SkinnedMesh.MaterialOverride = material;
                lane.SkinnedMesh.Visible = true;
            }
        }
        if (_subsurfaceMesh is not null)
            _subsurfaceMesh.Visible = true;
    }

    private static Shader? LoadWarmupShader(ShaderWarmupEntry entry)
    {
        var shader = ResourceLoader.Load<Shader>(entry.ResourcePath);
        if (shader is null || string.IsNullOrEmpty(entry.DefinePrefix))
            return shader;
        return new Shader { Code = ShaderWarmupPlan.ApplyDefinePrefix(shader.Code, entry.DefinePrefix) };
    }

    private static string ShaderName(string path) =>
        System.IO.Path.GetFileNameWithoutExtension(path);

    private static void EmitLine(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }
}
