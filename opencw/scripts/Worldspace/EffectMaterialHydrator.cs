using System;
using Godot;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

namespace OpenCommonwealth;

/// <summary>
/// Hydrates pre-baked effect and frosted-glass materials at runtime without requiring
/// a full asset cache reconversion:
/// <list type="bullet">
/// <item>Restores bright self-emission and disables soft depth fade on additive lit
/// signage screens (e.g. Vault terminal text overlays).</item>
/// <item>Disables shadow casting on standalone frosted cryo pod window meshes so
/// already-baked pods do not darken their interior chamber.</item>
/// </list>
/// </summary>
internal static class EffectMaterialHydrator
{
    private const string LitAddShaderToken = "fo4_effect_lit_add";
    private const string SourceMetaKey = SpecularHazeRetroBindPlan.SourceMetaKey;
    private static StringName? _sourceTexParam;
    private static StringName? _baseTexParam;
    private static StringName? _albedoTexParam;
    private static StringName? _softEnabledParam;
    private static StringName? _lightingInfluenceParam;
    private static StringName? _addLitScaleParam;
    private static StringName? _signageMetaKey;
    private static StringName? _sourceMetaKey;

    public static int Hydrate(Node root)
    {
        if (!GodotObject.IsInstanceValid(root))
            return 0;

        int updated = 0;
        Visit(root, ref updated);
        if (updated > 0)
            GD.Print($"[EffectHydrate] updated {updated} effect/frost material(s) in {root.Name}");
        return updated;
    }

    internal static bool IsLitAddEffectShader(string? shaderPath)
        => !string.IsNullOrWhiteSpace(shaderPath)
           && shaderPath.Contains(LitAddShaderToken, StringComparison.OrdinalIgnoreCase);

    internal static bool IsFrostedCryoGlass(string? texturePath, string? materialPath, string? surfaceName)
        => Fo4GlassFilm.IsBrightFrost(texturePath, materialPath)
           || (!string.IsNullOrEmpty(surfaceName)
               && surfaceName.Contains("cryopodfrost", StringComparison.OrdinalIgnoreCase));

    private static void Visit(Node node, ref int updated)
    {
        if (node is CollisionShape3D or Light3D or AudioStreamPlayer3D or MultiMeshInstance3D or OccluderInstance3D or ReflectionProbe or NavigationRegion3D)
            return;

        if (node is MeshInstance3D meshInstance && meshInstance.Mesh != null)
        {
            int surfaces = meshInstance.Mesh.GetSurfaceCount();
            var arrayMesh = meshInstance.Mesh as ArrayMesh;
            string scenePath = ResolveOwnerScenePath(meshInstance);
            string meshKey = Fo4EffectEmitter.MeshKey(scenePath);
            int frostSurfaces = 0;

            for (int s = 0; s < surfaces; s++)
            {
                string surfaceName = arrayMesh != null ? arrayMesh.SurfaceGetName(s) : string.Empty;
                var mat = meshInstance.GetSurfaceOverrideMaterial(s) ?? meshInstance.Mesh.SurfaceGetMaterial(s);
                if (mat is ShaderMaterial shaderMat)
                {
                    if (TryUpgradeSignageEffect(shaderMat, meshKey))
                        updated++;
                    if (IsSurfaceFrostedCryoGlass(shaderMat, surfaceName))
                        frostSurfaces++;
                }
            }

            if (surfaces > 0
                && frostSurfaces == surfaces
                && meshInstance.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off)
            {
                meshInstance.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
                updated++;
            }
        }

        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            Visit(node.GetChild(i), ref updated);
    }

    private static bool TryUpgradeSignageEffect(ShaderMaterial mat, string meshKey)
    {
        var metaKey = _signageMetaKey ??= new StringName("fo4_signage_hydrated");
        if (mat.HasMeta(metaKey))
            return false;

        string? shaderPath = mat.Shader?.ResourcePath;
        if (!IsLitAddEffectShader(shaderPath))
            return false;

        string? sourceTexPath = ReadResourcePath(mat, _sourceTexParam ??= new StringName("source_tex"));
        string texKey = Fo4EffectEmitter.TextureKey(sourceTexPath);
        if (Fo4EffectEmitter.Find(meshKey, texKey, additive: true).Class != Fo4EmitterClass.Signage)
            return false;

        mat.SetShaderParameter(_softEnabledParam ??= new StringName("soft_enabled"), false);
        mat.SetShaderParameter(_lightingInfluenceParam ??= new StringName("lighting_influence"), 0f);
        mat.SetShaderParameter(_addLitScaleParam ??= new StringName("add_lit_scale"), 1f);
        mat.SetMeta(metaKey, true);
        return true;
    }

    private static bool IsSurfaceFrostedCryoGlass(ShaderMaterial mat, string surfaceName)
    {
        string? sourceTex = ReadResourcePath(mat, _sourceTexParam ??= new StringName("source_tex"));
        string? baseTex = ReadResourcePath(mat, _baseTexParam ??= new StringName("base_color_opacity_texture"));
        string? albedoTex = ReadResourcePath(mat, _albedoTexParam ??= new StringName("albedo_tex"));
        string? materialPath = ReadSourceMaterialPath(mat);
        return IsFrostedCryoGlass(sourceTex ?? baseTex ?? albedoTex, materialPath, surfaceName);
    }

    private static string? ReadSourceMaterialPath(ShaderMaterial mat)
    {
        var key = _sourceMetaKey ??= new StringName(SourceMetaKey);
        if (!mat.HasMeta(key))
            return null;
        using var v = mat.GetMeta(key);
        if (v.VariantType != Variant.Type.Dictionary)
            return null;
        var dict = v.AsGodotDictionary();
        return dict.TryGetValue("material", out var m) && m.VariantType == Variant.Type.String
            ? m.AsString()
            : null;
    }

    private static string ResolveOwnerScenePath(Node node)
    {
        Node? cur = node;
        while (cur != null)
        {
            if (!string.IsNullOrEmpty(cur.SceneFilePath))
                return cur.SceneFilePath;
            cur = cur.GetParent();
        }
        return string.Empty;
    }

    private static string? ReadResourcePath(ShaderMaterial mat, StringName param)
    {
        using var v = mat.GetShaderParameter(param);
        return (v.AsGodotObject() as Resource)?.ResourcePath;
    }
}
