using System;
using System.Collections.Concurrent;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

/// <summary>
/// Hydrates compiled decal <see cref="StandardMaterial3D"/> resources whose baked
/// <c>.tres</c> omits <c>albedo_texture</c>, loading the real diffuse texture from
/// the game cache or texture archives so decals render as alpha stains instead of
/// opaque white cards.
/// </summary>
internal static class DecalMaterialHydrator
{
    private const string CacheTexturesPrefix = "user://garden/cache/textures/";
    private static int _cacheSession = int.MinValue;
    private static readonly ConcurrentDictionary<string, bool> Attempted = new(StringComparer.OrdinalIgnoreCase);

    public static int Hydrate(Node root)
    {
        if (!GodotObject.IsInstanceValid(root))
            return 0;

        int session = GameLoader.SessionId;
        if (session != _cacheSession)
        {
            _cacheSession = session;
            Attempted.Clear();
        }

        int hydrated = 0;
        Visit(root, ref hydrated);
        if (hydrated > 0)
            GD.Print($"[DecalHydrate] hydrated {hydrated} decal material(s) in {root.Name}");
        return hydrated;
    }

    private static void Visit(Node node, ref int hydrated)
    {
        if (node is CollisionShape3D or Light3D or AudioStreamPlayer3D or MultiMeshInstance3D or OccluderInstance3D or ReflectionProbe or NavigationRegion3D)
            return;

        if (node is MeshInstance3D mesh
            && mesh.GetSurfaceOverrideMaterial(0) is StandardMaterial3D { AlbedoTexture: null } mat
            && TryHydrateMaterial(mat))
        {
            hydrated++;
        }

        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            Visit(node.GetChild(i), ref hydrated);
    }

    private static bool TryHydrateMaterial(StandardMaterial3D mat)
    {
        string resPath = mat.ResourcePath;
        if (string.IsNullOrEmpty(resPath) || Attempted.ContainsKey(resPath))
            return false;

        string? key = DecalMaterialPath.ExtractTextureKey(resPath);
        if (key == null)
            return false;

        Texture2D? texture = null;
        var candidates = DecalMaterialPath.CandidateTextureKeys(key);
        for (int i = 0; i < candidates.Count && texture == null; i++)
            texture = LoadCachedTexture(candidates[i]);

        if (texture == null && GameLoader.HasLoadOrder)
        {
            for (int i = 0; i < candidates.Count && texture == null; i++)
            {
                string ddsRel = $"{candidates[i]}.dds";
                if (TextureService.ResolveDdsPath("", ddsRel, "") != null)
                    texture = NiPSysMaterials.LoadTexture(ddsRel, TextureRole.Albedo);
            }
        }

        if (texture == null && !GameLoader.HasLoadOrder)
            return false;

        Attempted[resPath] = true;
        mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        mat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
        if (texture != null)
        {
            mat.AlbedoTexture = texture;
            mat.AlbedoColor = Colors.White;
            return true;
        }

        GD.PushWarning($"[DecalHydrate] texture '{key}' not found for '{resPath}'; making blank decal transparent.");
        mat.AlbedoColor = new Color(1f, 1f, 1f, 0f);
        return false;
    }

    private static Texture2D? LoadCachedTexture(string key)
    {
        string stexPath = $"{CacheTexturesPrefix}{key}.stex";
        if (ResourceLoader.Exists(stexPath))
            return ResourceLoader.Load<Texture2D>(stexPath);
        return null;
    }
}
