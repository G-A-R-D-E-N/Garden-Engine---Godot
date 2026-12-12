#if TOOLS
using Godot;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth.Editor;

internal static class EditorThumbnailEnvironment
{
    public static void Attach(SubViewport viewport)
    {
        var worldEnv = new WorldEnvironment { CameraAttributes = LightingUnits.StorageAttributes() };
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 1.0f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Filmic,
        };
        LightingUnits.ApplyClassicSceneEnvironment(env, 1.0);
        var sky = new Sky { SkyMaterial = LightingUnits.ClassicProceduralSky() };
        env.Sky = sky;
        worldEnv.Environment = env;
        viewport.AddChild(worldEnv);

        var sun = new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-45.0f, 45.0f, 0.0f),
            ShadowEnabled = false,
        };
        LightingUnits.ApplyClassicSceneSun(sun, 1.0);
        viewport.AddChild(sun);
    }
}
#endif
