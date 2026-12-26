using System;
using System.Collections.Concurrent;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

/// <summary>
/// Upgrades pre-fix compiled falloff window and door glass materials baked with
/// <c>openpbr_alpha_blend*.gdshader</c> and an opaque near-black utility texture
/// into clear thin-walled OpenPBR transmission at runtime without requiring a
/// full asset cache reconversion.
/// </summary>
internal static class GlassMaterialHydrator
{
    private static readonly ConcurrentDictionary<string, Shader?> TransmissionShaders = new(StringComparer.Ordinal);
    private static StringName? _cubeMetaKey;
    private static StringName? _glassMetaKey;
    private static StringName? _useBaseTexParam;
    private static StringName? _baseTexParam;
    private static StringName? _baseColorParam;
    private static StringName? _baseTintParam;
    private static StringName? _useTransTexParam;
    private static StringName? _transTexParam;
    private static StringName? _transWeightParam;
    private static StringName? _transColorParam;
    private static StringName? _thinWalledParam;
    private static StringName? _opacityParam;
    private static StringName? _roughnessParam;
    private static StringName? _iorParam;
    private static StringName? _specWeightParam;
    private static StringName? _specColorParam;
    private static StringName? _indirectSpecParam;
    private static StringName? _specAddsDiffuseParam;
    private static StringName? _useVertexAlphaParam;

    public static int Hydrate(Node root)
    {
        if (!GodotObject.IsInstanceValid(root))
            return 0;

        int upgraded = 0;
        Visit(root, ref upgraded);
        if (upgraded > 0)
            GD.Print($"[GlassHydrate] upgraded {upgraded} pre-fix glass material(s) in {root.Name}");
        return upgraded;
    }

    private static void Visit(Node node, ref int upgraded)
    {
        if (node is CollisionShape3D or Light3D or AudioStreamPlayer3D or MultiMeshInstance3D or OccluderInstance3D or ReflectionProbe or NavigationRegion3D)
            return;

        if (node is MeshInstance3D meshInstance && meshInstance.Mesh != null)
        {
            int surfaces = meshInstance.Mesh.GetSurfaceCount();
            var arrayMesh = meshInstance.Mesh as ArrayMesh;
            string scenePath = ResolveOwnerScenePath(meshInstance);
            for (int s = 0; s < surfaces; s++)
            {
                string surfaceName = arrayMesh != null ? arrayMesh.SurfaceGetName(s) : string.Empty;
                if (meshInstance.GetSurfaceOverrideMaterial(s) is ShaderMaterial overrideMat
                    && TryUpgradeMaterial(overrideMat, surfaceName, scenePath))
                {
                    upgraded++;
                }
                else if (meshInstance.Mesh.SurfaceGetMaterial(s) is ShaderMaterial surfaceMat
                    && TryUpgradeMaterial(surfaceMat, surfaceName, scenePath))
                {
                    upgraded++;
                }
            }
        }

        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            Visit(node.GetChild(i), ref upgraded);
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

    private static bool TryUpgradeMaterial(ShaderMaterial mat, string surfaceName, string scenePath)
    {
        var glassKey = _glassMetaKey ??= new StringName(Fo4Glass.MetaKey);
        if (mat.HasMeta(glassKey))
            return false;

        string? shaderPath = mat.Shader?.ResourcePath;
        if (!PreFixGlassMaterial.IsAlphaBlendShader(shaderPath))
            return false;

        bool usesBaseTex = ReadBool(mat, _useBaseTexParam ??= new StringName("use_base_color_opacity_texture"));
        string? baseTexPath = usesBaseTex
            ? ReadResourcePath(mat, _baseTexParam ??= new StringName("base_color_opacity_texture"))
            : null;

        var cubeKey = _cubeMetaKey ??= new StringName(PreFixGlassMaterial.CubeTextureMetaKey);
        string? cubePath = ReadMetaString(mat, cubeKey);
        float opacity = ReadFloat(mat, _opacityParam ??= new StringName("geometry_opacity"), 1f);
        bool useVertexAlpha = ReadBool(mat, _useVertexAlphaParam ??= new StringName("use_vertex_alpha"));

        if (PreFixGlassMaterial.IsOpaqueWindowGlowBlocker(
                shaderPath, usesBaseTex, useVertexAlpha, opacity, cubePath, surfaceName, scenePath))
        {
            mat.SetShaderParameter(_opacityParam!, 0f);
            mat.SetMeta(glassKey, true);
            return true;
        }

        if (!PreFixGlassMaterial.IsPreFixFalloffGlass(
                shaderPath, usesBaseTex, baseTexPath, cubePath, opacity, useVertexAlpha, alreadyGlass: false))
        {
            return false;
        }

        string? targetShaderPath = PreFixGlassMaterial.TransmissionShaderPathFor(shaderPath);
        if (targetShaderPath == null)
            return false;

        var shader = TransmissionShaders.GetOrAdd(targetShaderPath, static path => ResourceLoader.Load<Shader>(path));
        if (shader == null)
            return false;

        mat.Shader = shader;
        mat.SetShaderParameter(_useBaseTexParam!, false);
        mat.SetShaderParameter(_baseTexParam!, default);
        mat.SetShaderParameter(_baseColorParam ??= new StringName("base_color"), Colors.White);
        mat.SetShaderParameter(_baseTintParam ??= new StringName("base_color_texture_tint"), Colors.White);
        mat.SetShaderParameter(_useTransTexParam ??= new StringName("use_transmission_color_weight_texture"), false);
        mat.SetShaderParameter(_transTexParam ??= new StringName("transmission_color_weight_texture"), default);
        mat.SetShaderParameter(_transWeightParam ??= new StringName("transmission_weight"), PreFixGlassMaterial.DefaultClearTransmissionWeight);
        mat.SetShaderParameter(_transColorParam ??= new StringName("transmission_color"), Colors.White);
        mat.SetShaderParameter(_thinWalledParam ??= new StringName("geometry_thin_walled"), true);
        mat.SetShaderParameter(_opacityParam!, 1f);
        mat.SetShaderParameter(_roughnessParam ??= new StringName("specular_roughness"), 0f);
        mat.SetShaderParameter(_iorParam ??= new StringName("specular_ior"), PreFixGlassMaterial.DefaultIor);
        mat.SetShaderParameter(_specWeightParam ??= new StringName("specular_weight"), 1f);
        mat.SetShaderParameter(_specColorParam ??= new StringName("specular_color"), Colors.White);
        mat.SetShaderParameter(_indirectSpecParam ??= new StringName("indirect_specular_enabled"), true);
        mat.SetShaderParameter(_specAddsDiffuseParam ??= new StringName("specular_adds_to_diffuse"), false);
        mat.SetMeta(glassKey, true);
        return true;
    }

    private static bool ReadBool(ShaderMaterial mat, StringName param)
    {
        using var v = mat.GetShaderParameter(param);
        return v.VariantType == Variant.Type.Bool && v.AsBool();
    }

    private static float ReadFloat(ShaderMaterial mat, StringName param, float fallback)
    {
        using var v = mat.GetShaderParameter(param);
        return v.VariantType switch
        {
            Variant.Type.Float => (float)v.AsDouble(),
            Variant.Type.Int => v.AsInt32(),
            _ => fallback,
        };
    }

    private static string? ReadResourcePath(ShaderMaterial mat, StringName param)
    {
        using var v = mat.GetShaderParameter(param);
        return (v.AsGodotObject() as Resource)?.ResourcePath;
    }

    private static string? ReadMetaString(GodotObject obj, StringName key)
    {
        if (!obj.HasMeta(key))
            return null;
        using var v = obj.GetMeta(key);
        return v.VariantType == Variant.Type.String ? v.AsString() : null;
    }
}
