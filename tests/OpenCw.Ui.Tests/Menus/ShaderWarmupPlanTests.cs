using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;

namespace OpenCw.Ui.Tests;

public class ShaderWarmupPlanTests
{
    [Fact]
    public void CandidatesCoverSkySpatialFogAndParticlesWithNoDuplicates()
    {
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Sky && e.ResourcePath.EndsWith("/atmosphere_sky.gdshader"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Sky && e.ResourcePath.EndsWith("/atmosphere_sky_shaped.gdshader"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/interior_portal_shaped.gdshader"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/openpbr_cloth.gdshader"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/strand_shell.gdshader"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/openpbr_alpha_clip_double_sided_emissive.gdshader"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/terrain_detail.gdshader") && e.Meshes.HasFlag(ShaderWarmupMeshes.MultiMesh));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/terrain_detail_maps.gdshader") && e.Meshes.HasFlag(ShaderWarmupMeshes.MultiMesh));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/hlod.gdshader") && e.DefinePrefix == ShaderWarmupPlan.HlodBlueNoiseDefine);
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial && e.ResourcePath.EndsWith("/hlod_overlay.gdshader") && e.DefinePrefix == ShaderWarmupPlan.HlodBlueNoiseDefine);
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Fog);
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Particles);

        var distinct = new HashSet<(string, string)>(
            ShaderWarmupPlan.Candidates.Select(e => (e.ResourcePath.ToLowerInvariant(), e.DefinePrefix ?? string.Empty)));
        Assert.Equal(ShaderWarmupPlan.Candidates.Length, distinct.Count);
    }

    [Fact]
    public void ApplyDefinePrefixInsertsBeforeInclude()
    {
        const string source = "shader_type spatial;\n#include \"res://shaders/hlod_common.gdshaderinc\"\n";
        string result = ShaderWarmupPlan.ApplyDefinePrefix(source, ShaderWarmupPlan.HlodBlueNoiseDefine);
        Assert.Equal("shader_type spatial;\n#define HLOD_BLUE_NOISE\n#include \"res://shaders/hlod_common.gdshaderinc\"\n", result);
        Assert.Equal(source, ShaderWarmupPlan.ApplyDefinePrefix(source, null));
    }

    [Fact]
    public void FilterExistingKeepsOrderAndSkipsMissingEntries()
    {
        var filtered = ShaderWarmupPlan.FilterExisting(path =>
            path.EndsWith("/atmosphere_sky.gdshader") || path.EndsWith("/openpbr.gdshader"));
        Assert.Equal(2, filtered.Count);
        Assert.Equal("res://shaders/openpbr/openpbr.gdshader", filtered[0].ResourcePath);
        Assert.Equal("res://shaders/lighting/atmosphere_sky.gdshader", filtered[1].ResourcePath);
    }

    [Fact]
    public void BuildBatchesPacksLightShadersAndGroupsHeavyShaders()
    {
        var entries = new[]
        {
            new ShaderWarmupEntry("res://shaders/a.gdshader", ShaderWarmupKind.Spatial),
            new ShaderWarmupEntry("res://shaders/heavy1.gdshader", ShaderWarmupKind.Spatial, Heavy: true),
            new ShaderWarmupEntry("res://shaders/b.gdshader", ShaderWarmupKind.Spatial),
            new ShaderWarmupEntry("res://shaders/c.gdshader", ShaderWarmupKind.Spatial),
            new ShaderWarmupEntry("res://shaders/sky1.gdshader", ShaderWarmupKind.Sky, Heavy: true),
            new ShaderWarmupEntry("res://shaders/d.gdshader", ShaderWarmupKind.Spatial),
            new ShaderWarmupEntry("res://shaders/sky2.gdshader", ShaderWarmupKind.Sky, Heavy: true),
        };

        var batches = ShaderWarmupPlan.BuildBatches(entries, maxBatchSize: 2);
        Assert.Equal(4, batches.Count);
        Assert.Equal(new[] { 0, 2 }, batches[0]);
        Assert.Equal(new[] { 3, 5 }, batches[1]);
        Assert.Equal(new[] { 1 }, batches[2]);
        Assert.Equal(new[] { 4, 6 }, batches[3]);

        var allIndices = batches.SelectMany(b => b).OrderBy(i => i).ToArray();
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, allIndices);
    }

    [Fact]
    public void FormatAndParseIndicesRoundTripAndDropInvalidEntries()
    {
        string formatted = ShaderWarmupPlan.FormatIndices(new[] { 0, 5, 12 });
        Assert.Equal("0,5,12", formatted);
        Assert.Equal(new[] { 0, 5, 12 }, ShaderWarmupPlan.ParseIndices(formatted, 20));
        Assert.Equal(new[] { 2, 4 }, ShaderWarmupPlan.ParseIndices(" -1, 2, 2, 99, bad, 4 ", 10));
        Assert.Empty(ShaderWarmupPlan.ParseIndices("", 10));
    }

    [Fact]
    public void StripRenderDocLayerRemovesOnlyRenderDoc()
    {
        Assert.Equal(string.Empty, ShaderWarmupPlan.StripRenderDocLayer("VK_LAYER_RENDERDOC_Capture", ';'));
        Assert.Equal("VK_LAYER_KHRONOS_validation", ShaderWarmupPlan.StripRenderDocLayer("VK_LAYER_RENDERDOC_Capture;VK_LAYER_KHRONOS_validation", ';'));
        Assert.Equal("A:B", ShaderWarmupPlan.StripRenderDocLayer("A:VK_LAYER_RENDERDOC_Capture:B", ':'));
    }

    [Fact]
    public void InProcessSpatialLanesScalesWithCoreCount()
    {
        Assert.Equal(1, ShaderWarmupPlan.InProcessSpatialLanes(2));
        Assert.Equal(2, ShaderWarmupPlan.InProcessSpatialLanes(4));
        Assert.Equal(3, ShaderWarmupPlan.InProcessSpatialLanes(6));
        Assert.Equal(6, ShaderWarmupPlan.InProcessSpatialLanes(12));
        Assert.Equal(8, ShaderWarmupPlan.InProcessSpatialLanes(16));
        Assert.Equal(8, ShaderWarmupPlan.InProcessSpatialLanes(32));
    }

    [Fact]
    public void WorkerProgressAndDoneLinesRoundTripCleanly()
    {
        string progress = ShaderWarmupPlan.FormatWorkerProgress(3, 16, "fo4_terrain", 145);
        Assert.True(ShaderWarmupPlan.TryParseWorkerProgress(progress, out int done, out int total, out long elapsedMs, out string name));
        Assert.Equal(3, done);
        Assert.Equal(16, total);
        Assert.Equal(145, elapsedMs);
        Assert.Equal("fo4_terrain", name);

        string doneLine = ShaderWarmupPlan.FormatWorkerDone(16, 4200);
        Assert.True(ShaderWarmupPlan.TryParseWorkerDone(doneLine, out int doneTotal, out long totalMs));
        Assert.Equal(16, doneTotal);
        Assert.Equal(4200, totalMs);

        Assert.False(ShaderWarmupPlan.TryParseWorkerProgress("random log line", out _, out _, out _, out _));
        Assert.False(ShaderWarmupPlan.TryParseWorkerDone("random log line", out _, out _));
    }

    [Fact]
    public void ComputeStampChangesWithEngineGpuMethodTierAndCount()
    {
        var baseline = ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16);
        Assert.Equal(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.1", "RTX 4070", "forward_plus", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 5090", "forward_plus", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "mobile", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 4, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 15));
    }

    [Fact]
    public void StampSavedBeforeSubsurfaceWarmupIsStale()
    {
        const string before = "b109cbe2918bd722a475dc8de3b6f2dec188fa1331aa4acc93899140a2092ff0";
        var now = ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16);
        Assert.True(ShaderWarmupPlan.NeedsWarmup(before, now, force: false));
    }

    [Fact]
    public void NeedsWarmupSkipsMatchingSavedStampUnlessForced()
    {
        var stamp = ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16);
        Assert.True(ShaderWarmupPlan.NeedsWarmup(null, stamp, force: false));
        Assert.True(ShaderWarmupPlan.NeedsWarmup("   ", stamp, force: false));
        Assert.True(ShaderWarmupPlan.NeedsWarmup("stale", stamp, force: false));
        Assert.False(ShaderWarmupPlan.NeedsWarmup(stamp, stamp, force: false));
        Assert.False(ShaderWarmupPlan.NeedsWarmup($" {stamp}\n", stamp, force: false));
        Assert.True(ShaderWarmupPlan.NeedsWarmup(stamp, stamp, force: true));
    }

    [Fact]
    public void MainMenuModelDisablesEntriesAndShowsNoticeWhileBlocked()
    {
        const string notice = "COMPILING SHADERS FOR YOUR GPU. MENU WILL UNLOCK WHEN FINISHED.";
        var model = new MainMenuModel(new InMemorySaveStore());
        Assert.True(model.Entries.Any(e => e.Enabled));

        model.SetInteractionBlocked(true, notice);
        Assert.True(model.InteractionBlocked);
        Assert.Equal(notice, model.Notice);
        Assert.All(model.Entries, entry =>
        {
            Assert.False(entry.Enabled);
            Assert.Equal(notice, entry.DisabledReason);
        });
        Assert.Null(model.Activate());
        Assert.False(model.Select(MainMenuAction.NewGame));

        model.Refresh();
        Assert.Equal(notice, model.Notice);
        Assert.All(model.Entries, entry => Assert.False(entry.Enabled));

        model.SetInteractionBlocked(false);
        Assert.False(model.InteractionBlocked);
        Assert.Equal(string.Empty, model.Notice);
        Assert.True(model.Select(MainMenuAction.NewGame));
        Assert.Equal(MainMenuAction.NewGame, model.Activate()?.Action);
    }

    [Fact]
    public void ComputeShaderSourcesHashDetectsShaderAndIncludeEdits()
    {
        var dir = Path.Combine(Path.GetTempPath(), "opencw-warmup-hash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var shaderPath = Path.Combine(dir, "test.gdshader");
            var incPath = Path.Combine(dir, "common.gdshaderinc");
            File.WriteAllText(shaderPath, "shader_type spatial;\n");
            File.WriteAllText(incPath, "float f() { return 1.0; }\n");

            var hash1 = ShaderWarmupPlan.ComputeShaderSourcesHash(dir);
            Assert.False(string.IsNullOrEmpty(hash1));
            var stamp1 = ShaderWarmupPlan.ComputeStamp("4.9", "RTX", "forward_plus", 1, 68, hash1);

            File.WriteAllText(incPath, "float f() { return 2.0; }\n");
            var hash2 = ShaderWarmupPlan.ComputeShaderSourcesHash(dir);
            var stamp2 = ShaderWarmupPlan.ComputeStamp("4.9", "RTX", "forward_plus", 1, 68, hash2);

            Assert.NotEqual(hash1, hash2);
            Assert.NotEqual(stamp1, stamp2);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FilterForLightingTierExcludesBaselineOnlyShadersOnStandardAndHigher(int lightingTier)
    {
        var filtered = ShaderWarmupPlan.FilterForLightingTier(ShaderWarmupPlan.Candidates, lightingTier);

        Assert.DoesNotContain(filtered, e => e.ResourcePath.Contains("openpbr_baseline", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_surface.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_simple.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_simple_ihp_shadowed_alpha_blend.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_ihp_shadowed.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_strand.gdshader", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FilterForLightingTierIncludesBaselineAndSkipsUnreachableShadersOnBaseline()
    {
        var filtered = ShaderWarmupPlan.FilterForLightingTier(ShaderWarmupPlan.Candidates, lightingTier: 0);

        int baselineCount = filtered.Count(e => e.ResourcePath.Contains("openpbr_baseline", System.StringComparison.OrdinalIgnoreCase));
        Assert.Equal(8, baselineCount);

        // Optics water shaders are disabled on Baseline (WaterFastBaseline == true), while base water stays active.
        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/water_surface.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/water_shore_spray.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_far.gdshader", System.StringComparison.OrdinalIgnoreCase));

        // Non-alpha-blend openpbr_simple* are intercepted by BaselinePbrShaderMap first; alpha_blend remains reachable.
        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/openpbr_simple.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/openpbr_simple_ihp_shadowed_alpha_clip.gdshader", System.StringComparison.OrdinalIgnoreCase));
        int simpleAlphaBlendCount = filtered.Count(e =>
            e.ResourcePath.Contains("openpbr_simple", System.StringComparison.OrdinalIgnoreCase)
            && e.ResourcePath.Contains("_alpha_blend", System.StringComparison.OrdinalIgnoreCase));
        Assert.Equal(12, simpleAlphaBlendCount);

        // Dynamic/character OpenPBR shaders remain active on Baseline.
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_layered.gdshader", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildInterleavedBatchesBalancesHeavyAndFamilyShadersAcrossWorkers()
    {
        var standardEntries = ShaderWarmupPlan.FilterForLightingTier(ShaderWarmupPlan.Candidates, lightingTier: 1);
        var batches = ShaderWarmupPlan.BuildInterleavedBatches(standardEntries, workerCount: 6);

        Assert.Equal(6, batches.Count);

        // Every index 0..N-1 appears exactly once.
        var allIndices = batches.SelectMany(b => b).OrderBy(i => i).ToArray();
        Assert.Equal(Enumerable.Range(0, standardEntries.Count).ToArray(), allIndices);

        // Overall batch sizes are balanced (max - min <= 1).
        int minSize = batches.Min(b => b.Length);
        int maxSize = batches.Max(b => b.Length);
        Assert.InRange(maxSize - minSize, 0, 1);

        // Heavy shaders and heavy openpbr_ihp_shadowed* shaders are evenly spread across workers.
        int[] heavyPerWorker = batches.Select(b => b.Count(idx => standardEntries[idx].Heavy)).ToArray();
        Assert.InRange(heavyPerWorker.Max() - heavyPerWorker.Min(), 0, 1);

        int[] ihpShadowedPerWorker = batches.Select(b =>
            b.Count(idx => standardEntries[idx].ResourcePath.Contains("openpbr_ihp_shadowed", System.StringComparison.OrdinalIgnoreCase))).ToArray();
        Assert.InRange(ihpShadowedPerWorker.Max() - ihpShadowedPerWorker.Min(), 0, 1);
    }

    [Fact]
    public void BuildInterleavedBatchesHandlesEdgeCases()
    {
        Assert.Empty(ShaderWarmupPlan.BuildInterleavedBatches(System.Array.Empty<ShaderWarmupEntry>(), workerCount: 4));

        var small = new[]
        {
            new ShaderWarmupEntry("res://shaders/a.gdshader", ShaderWarmupKind.Spatial),
            new ShaderWarmupEntry("res://shaders/b.gdshader", ShaderWarmupKind.Spatial),
        };

        // workerCount > entries.Count produces only non-empty buckets.
        var capped = ShaderWarmupPlan.BuildInterleavedBatches(small, workerCount: 8);
        Assert.Equal(2, capped.Count);
        Assert.Equal(new[] { 0, 1 }, capped.SelectMany(b => b).OrderBy(i => i).ToArray());

        // workerCount <= 0 clamps to 1 bucket containing all entries.
        var clamped = ShaderWarmupPlan.BuildInterleavedBatches(small, workerCount: 0);
        Assert.Single(clamped);
        Assert.Equal(new[] { 0, 1 }, clamped[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void MapEntryIndicesPreservesDistinctDefineVariants(int lightingTier)
    {
        var all = ShaderWarmupPlan.Candidates;
        var filtered = ShaderWarmupPlan.FilterForLightingTier(all, lightingTier);
        int[] mapped = ShaderWarmupPlan.MapEntryIndices(all, filtered);

        Assert.Equal(filtered.Count, mapped.Length);
        Assert.Equal(mapped.Length, mapped.Distinct().Count());
        for (int i = 0; i < filtered.Count; i++)
            Assert.Equal(filtered[i], all[mapped[i]]);

        foreach (string hlodPath in new[]
        {
            "res://shaders/hlod.gdshader",
            "res://shaders/hlod_billboard.gdshader",
            "res://shaders/hlod_overlay.gdshader",
        })
        {
            int plainIdx = -1;
            int blueNoiseIdx = -1;
            for (int i = 0; i < filtered.Count; i++)
            {
                if (!string.Equals(filtered[i].ResourcePath, hlodPath, System.StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrEmpty(filtered[i].DefinePrefix))
                    plainIdx = mapped[i];
                else if (filtered[i].DefinePrefix == ShaderWarmupPlan.HlodBlueNoiseDefine)
                    blueNoiseIdx = mapped[i];
            }
            Assert.True(plainIdx >= 0, $"Plain variant missing for {hlodPath}");
            Assert.True(blueNoiseIdx >= 0, $"Blue-noise variant missing for {hlodPath}");
            Assert.NotEqual(plainIdx, blueNoiseIdx);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void FilterForLightingTierIncludesNewRuntimeAndStandardPlusShaders(int lightingTier)
    {
        var filtered = ShaderWarmupPlan.FilterForLightingTier(ShaderWarmupPlan.Candidates, lightingTier);

        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/terrain_ray_ground.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_surface_temporal_shadowed.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_particles.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_spray_sprites.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_fall.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/weather_rain_sheet.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/weather_lightning_bolt_core.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/interior_sun_cap.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_alpha_clip_foliage_leaf_double_sided_wind.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_wind.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_layered_emissive.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_ihp.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/fo4_lit_cull.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/fo4_effect_opaque.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/spark.gdshader", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FilterForLightingTierSkipsStandardPlusWaterOnBaselineWhileKeepingCommonEffectsAndTerrainRayGround()
    {
        var filtered = ShaderWarmupPlan.FilterForLightingTier(ShaderWarmupPlan.Candidates, lightingTier: 0);

        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/water_surface_temporal_shadowed.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/water_particles.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(filtered, e => e.ResourcePath.EndsWith("/water_spray_sprites.gdshader", System.StringComparison.OrdinalIgnoreCase));

        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/terrain_ray_ground.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_fall.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_mist.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/water_spray.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/weather_rain_sheet.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/interior_sun_cap.gdshader", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(filtered, e => e.ResourcePath.EndsWith("/openpbr_alpha_clip_foliage.gdshader", System.StringComparison.OrdinalIgnoreCase));
    }
}
