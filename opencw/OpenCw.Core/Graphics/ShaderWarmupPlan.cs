using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services.Graphics;

public enum ShaderWarmupKind
{
    Sky,
    Spatial,
    Fog,
    Particles,
}

[Flags]
public enum ShaderWarmupMeshes
{
    Static = 1,
    MultiMesh = 2,
    Skinned = 4,
    StaticAndMultiMesh = Static | MultiMesh,
    StaticAndSkinned = Static | Skinned,
    All = Static | MultiMesh | Skinned,
}

public sealed record ShaderWarmupEntry(
    string ResourcePath,
    ShaderWarmupKind Kind,
    bool Heavy = false,
    ShaderWarmupMeshes Meshes = ShaderWarmupMeshes.All,
    string? DefinePrefix = null);

public static class ShaderWarmupPlan
{
    public const string WorkerEnvVar = "GARDEN_WARMUP_WORKER";
    public const string WorkerIndicesEnvVar = "GARDEN_WARMUP_INDICES";
    public const string WorkerProgressPrefix = "WARMUP_PROGRESS ";
    public const string WorkerDonePrefix = "WARMUP_DONE ";

    // Must write SSS_STRENGTH and SSS_RADIUS: it switches the pass to the variants skin needs.
    public const string SubsurfaceTriggerShader = "res://shaders/openpbr/openpbr_layered.gdshader";

    // Bump when the worker warms more variants, so installs with a saved stamp warm again.
    public const string HlodBlueNoiseDefine = "#define HLOD_BLUE_NOISE\n";

    private const int Revision = 7;

    public static string ApplyDefinePrefix(string code, string? definePrefix)
    {
        if (string.IsNullOrEmpty(definePrefix))
            return code;
        return code.Insert(Math.Max(0, code.IndexOf("#include", StringComparison.Ordinal)), definePrefix);
    }

    public static readonly ShaderWarmupEntry[] Candidates =
    {
        // Terrain & HLOD
        new("res://shaders/fo4_terrain.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/fo4_terrain_maps.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/terrain_detail.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/terrain_detail_maps.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/terrain_lod.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/terrain_ray_ground.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/hlod.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/hlod.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh, DefinePrefix: HlodBlueNoiseDefine),
        new("res://shaders/hlod_billboard.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/hlod_billboard.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh, DefinePrefix: HlodBlueNoiseDefine),
        new("res://shaders/hlod_overlay.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/hlod_overlay.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh, DefinePrefix: HlodBlueNoiseDefine),

        // FO4 legacy lit & effects
        new("res://shaders/fo4_lit.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_lit_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_lit_blend.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_lit_blend_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_add.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_add_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_opaque.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_opaque_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_scissor.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_scissor_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_add.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_add_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_opaque.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_opaque_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_scissor.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/fo4_effect_lit_scissor_cull.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/effects/nipsys_particle.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/effects/nipsys_particle_add.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/effects/spark.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/effects/water_drop.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/effects/fo4_effect_rad_glint_add.gdshader", ShaderWarmupKind.Spatial),

        // Cloth, hair, glass shadow twin (verified active in Sanctuary Prewar / CharGen)
        new("res://shaders/cloth/openpbr_cloth.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndSkinned),
        new("res://shaders/cloth/openpbr_cloth_alpha_clip.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndSkinned),
        new("res://shaders/hair/strands/render/strand_shell.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndSkinned),
        new("res://shaders/hair/strands/render/strand_scalp_tint.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndSkinned),
        new("res://shaders/openpbr/openpbr_strand.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndSkinned),
        new("res://shaders/glass_shadow_twin.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),

        // Water (spatial + GPU particles)
        new("res://shaders/water.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water_no_depth.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water_far.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water_far_no_depth.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_surface.gdshader", ShaderWarmupKind.Spatial, Heavy: true, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_surface_temporal.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_surface_temporal_shadowed.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_fall.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_mist.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_particles.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/water/water_spray.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/water/water_spray_sprites.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/water/water_spray_medium.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_splash_draw.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_whitewater_droplets.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_whitewater_vol.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/water/water_particles_process.gdshader", ShaderWarmupKind.Particles),
        new("res://shaders/water/water_shore_spray.gdshader", ShaderWarmupKind.Particles),

        // OpenPBR runtime variants (verified active in Sanctuary Prewar / CharGen / Commonwealth)
        new("res://shaders/openpbr/openpbr.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_layered.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_layered_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_blend.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_blend_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_blend_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_blend_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_layered_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_layered_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_layered_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_macro_roughness.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_macro_roughness_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_macro_roughness_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_macro_roughness_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_depth_offset.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_foliage.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_foliage_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_foliage_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_foliage_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_leaf.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_leaf_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_leaf_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_foliage_leaf_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_leaf.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_leaf_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_leaf_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_leaf_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_transmission.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_transmission_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_transmission_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_flakes.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_alpha_clip_flakes.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_clip.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_blend.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_blend_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_blend_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_alpha_blend_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_clip.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_clip_double_sided_wind.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_blend.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_blend_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_blend_double_sided.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_alpha_blend_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_flakes.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_ihp_shadowed_hex.gdshader", ShaderWarmupKind.Spatial),
        new("res://shaders/openpbr/openpbr_simple.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_clip.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_blend.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_blend_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_blend_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_alpha_blend_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_clip.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_blend.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_blend_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_blend_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_alpha_blend_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_clip.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_blend.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_blend_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_blend_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_simple_ihp_shadowed_alpha_blend_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_alpha_clip.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_alpha_clip_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_alpha_clip_double_sided.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_baseline_alpha_clip_double_sided_emissive.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/openpbr/openpbr_eye.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndSkinned),
        new(SubsurfaceTriggerShader, ShaderWarmupKind.Spatial),

        // Lighting, portals, fog, sky
        new("res://shaders/lighting/interior_portal.gdshader", ShaderWarmupKind.Spatial, Heavy: true, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/interior_portal_shaped.gdshader", ShaderWarmupKind.Spatial, Heavy: true, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/interior_portal_light.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/doorway_portal.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/interior_sun_cap.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/interior_sun_patch.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/interior_sun_patch_alpha.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/weather_rain_sheet.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/lighting/weather_rain_streak.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/lighting/weather_snow_flake.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/lighting/weather_snow_veil.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.StaticAndMultiMesh),
        new("res://shaders/lighting/weather_lightning_bolt_blend.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/weather_lightning_bolt_core.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/weather_meteorological_fog.gdshader", ShaderWarmupKind.Fog),
        new("res://shaders/lighting/atmosphere_sky.gdshader", ShaderWarmupKind.Sky, Heavy: true),
        new("res://shaders/lighting/atmosphere_sky_shaped.gdshader", ShaderWarmupKind.Sky, Heavy: true),
        new("res://shaders/lighting/vanilla_sky.gdshader", ShaderWarmupKind.Sky, Heavy: true),
        new("res://shaders/lighting/vanilla_sky_layer.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/vanilla_sky_body.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
        new("res://shaders/lighting/vanilla_sky_fog.gdshader", ShaderWarmupKind.Spatial, Meshes: ShaderWarmupMeshes.Static),
    };

    // Optics water shaders are loaded only when WaterWorldBridge is active (WaterFastBaseline == false, tier >= 1).
    private static readonly HashSet<string> StandardPlusWaterOpticsShaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "water_surface.gdshader",
        "water_surface_temporal.gdshader",
        "water_surface_temporal_shadowed.gdshader",
        "water_particles.gdshader",
        "water_spray_sprites.gdshader",
        "water_spray_medium.gdshader",
        "water_splash_draw.gdshader",
        "water_whitewater_droplets.gdshader",
        "water_whitewater_vol.gdshader",
        "water_particles_process.gdshader",
        "water_shore_spray.gdshader",
    };

    public static IReadOnlyList<ShaderWarmupEntry> FilterExisting(Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        var list = new List<ShaderWarmupEntry>(Candidates.Length);
        foreach (var entry in Candidates)
        {
            if (exists(entry.ResourcePath))
                list.Add(entry);
        }
        return list;
    }

    // Filters warmup entries to shaders reachable on the active LightingTier (0=Baseline, 1=Standard, 2=High, 3=Reference).
    // Never excludes any shader that can be used on the active tier:
    // - openpbr_baseline* is only used when FastBaselinePbr == true (tier == 0).
    // - On Baseline (tier == 0), WaterFastBaseline disables WaterWorldBridge optics shaders, and
    //   SimplifyBaselinePbrMaterials intercepts non-alpha-blend openpbr* before SimpleLightShaderMap runs.
    public static IReadOnlyList<ShaderWarmupEntry> FilterForLightingTier(
        IReadOnlyList<ShaderWarmupEntry> entries,
        int lightingTier)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = new List<ShaderWarmupEntry>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (IsActiveForLightingTier(entry, lightingTier))
                list.Add(entry);
        }
        return list;
    }

    public static int[] MapEntryIndices(
        IReadOnlyList<ShaderWarmupEntry> allEntries,
        IReadOnlyList<ShaderWarmupEntry> filteredEntries)
    {
        ArgumentNullException.ThrowIfNull(allEntries);
        ArgumentNullException.ThrowIfNull(filteredEntries);
        var indexByKey = new Dictionary<(string Path, string DefinePrefix), int>(allEntries.Count);
        for (int i = 0; i < allEntries.Count; i++)
        {
            var entry = allEntries[i];
            indexByKey.TryAdd((entry.ResourcePath.ToLowerInvariant(), entry.DefinePrefix ?? string.Empty), i);
        }

        var mapped = new int[filteredEntries.Count];
        for (int i = 0; i < filteredEntries.Count; i++)
        {
            var entry = filteredEntries[i];
            var key = (entry.ResourcePath.ToLowerInvariant(), entry.DefinePrefix ?? string.Empty);
            mapped[i] = indexByKey.TryGetValue(key, out int allIdx) ? allIdx : i;
        }
        return mapped;
    }

    private static bool IsActiveForLightingTier(ShaderWarmupEntry entry, int lightingTier)
    {
        string fileName = Path.GetFileName(entry.ResourcePath);
        bool isBaselineTier = lightingTier <= 0;

        if (fileName.StartsWith("openpbr_baseline", StringComparison.OrdinalIgnoreCase))
            return isBaselineTier;

        if (isBaselineTier)
        {
            if (StandardPlusWaterOpticsShaders.Contains(fileName))
                return false;
            if (fileName.StartsWith("openpbr_simple", StringComparison.OrdinalIgnoreCase)
                && !fileName.Contains("_alpha_blend", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    public static int InProcessSpatialLanes(int processorCount) =>
        Math.Clamp(processorCount / 2, 1, 8);

    // Produces up to workerCount disjoint index batches for parallel worker processes.
    // Heavy sky, heavy spatial, regular spatial (including OpenPBR/IHP/water families), and
    // fog/particle entries are dealt round-robin across buckets so expensive shaders are
    // balanced evenly across parallel workers while keeping same-kind entries contiguous
    // inside each worker for in-process lane batching.
    public static IReadOnlyList<int[]> BuildInterleavedBatches(
        IReadOnlyList<ShaderWarmupEntry> entries,
        int workerCount)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            return Array.Empty<int[]>();

        int bucketCount = Math.Min(Math.Max(1, workerCount), entries.Count);
        var buckets = new List<int>[bucketCount];
        int perBucketEstimate = (entries.Count + bucketCount - 1) / bucketCount;
        for (int b = 0; b < bucketCount; b++)
            buckets[b] = new List<int>(perBucketEstimate);

        var heavySky = new List<int>();
        var heavySpatial = new List<int>();
        var regularSpatial = new List<int>(entries.Count);
        var other = new List<int>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Kind == ShaderWarmupKind.Sky)
                heavySky.Add(i);
            else if (entry.Kind == ShaderWarmupKind.Spatial && entry.Heavy)
                heavySpatial.Add(i);
            else if (entry.Kind == ShaderWarmupKind.Spatial)
                regularSpatial.Add(i);
            else
                other.Add(i);
        }

        int cursor = 0;
        DealRoundRobin(heavySky, buckets, ref cursor);
        DealRoundRobin(heavySpatial, buckets, ref cursor);
        DealRoundRobin(regularSpatial, buckets, ref cursor);
        DealRoundRobin(other, buckets, ref cursor);

        var result = new List<int[]>(bucketCount);
        for (int b = 0; b < bucketCount; b++)
        {
            if (buckets[b].Count > 0)
                result.Add(buckets[b].ToArray());
        }
        return result;
    }

    private static void DealRoundRobin(List<int> indices, List<int>[] buckets, ref int cursor)
    {
        int count = buckets.Length;
        for (int i = 0; i < indices.Count; i++)
        {
            buckets[cursor].Add(indices[i]);
            cursor = (cursor + 1) % count;
        }
    }

    // Produces disjoint index batches for sequential worker processes. Light shaders are
    // packed first into full batches of maxBatchSize to minimize Vulkan device-init hitches
    // and process-boot overhead; heavy shaders are grouped into compact trailing batches of
    // at most 2 so peak compiler RAM stays bounded while avoiding 1-shader spawn churn.
    public static IReadOnlyList<int[]> BuildBatches(IReadOnlyList<ShaderWarmupEntry> entries, int maxBatchSize)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int cap = Math.Max(1, maxBatchSize);
        if (entries.Count == 0)
            return Array.Empty<int[]>();

        var light = new List<int>(entries.Count);
        var heavySpatial = new List<int>();
        var heavySky = new List<int>();
        for (int i = 0; i < entries.Count; i++)
        {
            if (!entries[i].Heavy)
                light.Add(i);
            else if (entries[i].Kind == ShaderWarmupKind.Sky)
                heavySky.Add(i);
            else
                heavySpatial.Add(i);
        }

        var result = new List<int[]>();
        for (int i = 0; i < light.Count; i += cap)
        {
            int take = Math.Min(cap, light.Count - i);
            var batch = new int[take];
            for (int j = 0; j < take; j++)
                batch[j] = light[i + j];
            result.Add(batch);
        }

        const int heavySpatialBatchCap = 3;
        for (int i = 0; i < heavySpatial.Count; i += heavySpatialBatchCap)
        {
            int take = Math.Min(heavySpatialBatchCap, heavySpatial.Count - i);
            var batch = new int[take];
            for (int j = 0; j < take; j++)
                batch[j] = heavySpatial[i + j];
            result.Add(batch);
        }

        const int heavySkyBatchCap = 4;
        for (int i = 0; i < heavySky.Count; i += heavySkyBatchCap)
        {
            int take = Math.Min(heavySkyBatchCap, heavySky.Count - i);
            var batch = new int[take];
            for (int j = 0; j < take; j++)
                batch[j] = heavySky[i + j];
            result.Add(batch);
        }

        return result;
    }

    public static string FormatIndices(ReadOnlySpan<int> indices)
    {
        if (indices.IsEmpty)
            return string.Empty;
        var sb = new StringBuilder(indices.Length * 4);
        for (int i = 0; i < indices.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append(indices[i].ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    public static int[] ParseIndices(string? raw, int totalCount)
    {
        if (string.IsNullOrWhiteSpace(raw) || totalCount <= 0)
            return Array.Empty<int>();
        var seen = new HashSet<int>();
        var list = new List<int>();
        var span = raw.AsSpan();
        while (!span.IsEmpty)
        {
            int comma = span.IndexOf(',');
            var tok = (comma < 0 ? span : span.Slice(0, comma)).Trim();
            if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                && idx >= 0 && idx < totalCount && seen.Add(idx))
            {
                list.Add(idx);
            }
            if (comma < 0)
                break;
            span = span.Slice(comma + 1);
        }
        return list.ToArray();
    }

    public static string StripRenderDocLayer(string? instanceLayers, char separator)
    {
        if (string.IsNullOrWhiteSpace(instanceLayers))
            return string.Empty;
        var sb = new StringBuilder(instanceLayers.Length);
        var span = instanceLayers.AsSpan();
        while (!span.IsEmpty)
        {
            int sep = span.IndexOf(separator);
            var tok = (sep < 0 ? span : span.Slice(0, sep)).Trim();
            if (!tok.IsEmpty && !tok.Equals("VK_LAYER_RENDERDOC_Capture", StringComparison.OrdinalIgnoreCase))
            {
                if (sb.Length > 0)
                    sb.Append(separator);
                sb.Append(tok);
            }
            if (sep < 0)
                break;
            span = span.Slice(sep + 1);
        }
        return sb.ToString();
    }

    public static string ComputeShaderSourcesHash(string? shaderRootDir)
    {
        if (string.IsNullOrWhiteSpace(shaderRootDir) || !Directory.Exists(shaderRootDir))
            return string.Empty;
        var files = new List<string>();
        foreach (var path in Directory.EnumerateFiles(shaderRootDir, "*.gdshader*", SearchOption.AllDirectories))
        {
            if (path.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".gdshaderinc", StringComparison.OrdinalIgnoreCase))
                files.Add(path);
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] nl = [(byte)'\n'];
        foreach (var path in files)
        {
            string rel = Path.GetRelativePath(shaderRootDir, path).Replace('\\', '/');
            hasher.AppendData(Encoding.UTF8.GetBytes(rel));
            hasher.AppendData(nl);
            hasher.AppendData(File.ReadAllBytes(path));
            hasher.AppendData(nl);
        }
        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    public static string ComputeStamp(
        string? engineVersion,
        string? gpuName,
        string? renderingMethod,
        int lightingTier,
        int shaderCount,
        string? shaderSourcesHash = null)
    {
        var payload = string.Create(
            CultureInfo.InvariantCulture,
            $"{engineVersion ?? ""}\n{gpuName ?? ""}\n{renderingMethod ?? ""}\n{lightingTier}\n{shaderCount}\n{Revision}\n{shaderSourcesHash ?? ""}\n");
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(payload), hash);
        return Convert.ToHexStringLower(hash);
    }

    public static bool NeedsWarmup(string? savedStamp, string currentStamp, bool force) =>
        force || string.IsNullOrWhiteSpace(savedStamp) || !savedStamp.AsSpan().Trim().SequenceEqual(currentStamp);

    public static string FormatWorkerProgress(int done, int total, string shaderName, long elapsedMs) =>
        string.Create(CultureInfo.InvariantCulture, $"{WorkerProgressPrefix}{done} {total} {elapsedMs} {shaderName}");

    public static string FormatWorkerDone(int total, long totalMs) =>
        string.Create(CultureInfo.InvariantCulture, $"{WorkerDonePrefix}{total} {totalMs}");

    public static bool TryParseWorkerProgress(string? line, out int done, out int total, out long elapsedMs, out string shaderName)
    {
        done = 0;
        total = 0;
        elapsedMs = 0;
        shaderName = string.Empty;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith(WorkerProgressPrefix, StringComparison.Ordinal))
            return false;

        var rest = line.AsSpan(WorkerProgressPrefix.Length);
        if (!TryNextSpaceToken(ref rest, out var doneTok)
            || !TryNextSpaceToken(ref rest, out var totalTok)
            || !TryNextSpaceToken(ref rest, out var elapsedTok))
            return false;
        rest = rest.TrimStart(' ');
        if (rest.IsEmpty)
            return false;
        if (!int.TryParse(doneTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out done)
            || !int.TryParse(totalTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out total)
            || !long.TryParse(elapsedTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out elapsedMs))
            return false;

        shaderName = rest.Trim().ToString();
        return true;
    }

    public static bool TryParseWorkerDone(string? line, out int total, out long totalMs)
    {
        total = 0;
        totalMs = 0;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith(WorkerDonePrefix, StringComparison.Ordinal))
            return false;

        var rest = line.AsSpan(WorkerDonePrefix.Length);
        if (!TryNextSpaceToken(ref rest, out var totalTok)
            || !TryNextSpaceToken(ref rest, out var totalMsTok))
            return false;
        return int.TryParse(totalTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out total)
            && long.TryParse(totalMsTok, NumberStyles.Integer, CultureInfo.InvariantCulture, out totalMs);
    }

    private static bool TryNextSpaceToken(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> token)
    {
        rest = rest.TrimStart(' ');
        if (rest.IsEmpty)
        {
            token = default;
            return false;
        }
        int sep = rest.IndexOf(' ');
        if (sep < 0)
        {
            token = rest;
            rest = ReadOnlySpan<char>.Empty;
            return true;
        }
        token = rest.Slice(0, sep);
        rest = rest.Slice(sep + 1);
        return true;
    }
}
