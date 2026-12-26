using System.Linq;
using OpenCommonwealth.Editor.Assets;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Editor.Tests.Assets;

public sealed class AssetsAndPackagingTests
{
    [Fact]
    public void AssetDrawerModel_FiltersByFuzzyQueryCategoryAndLoose()
    {
        var model = new AssetDrawerModel();
        model.AddVirtualAsset(@"meshes\props\crate_01.nif", "Main.ba2", 2048);
        model.AddVirtualAsset(@"materials\props\crate_01.bgsm", "", 512);
        model.AddVirtualAsset(@"textures\props\crate_01_d.dds", "Textures.ba2", 8192);
        model.AddVirtualAsset(@"sound\fx\door_open.wav", "", 4096);
        model.AddVirtualAsset(@"animations\walk_fwd.hkx", "Main.ba2", 1024);
        model.AddVirtualAsset(@"interface\hud_menu.swf", "Main.ba2", 3072);

        Assert.Equal(6, model.Entries.Count);
        Assert.Equal(18944UL, model.TotalSizeBytes);

        // Fuzzy match across filename
        var fuzzy = model.Filter("crt01");
        Assert.Equal(3, fuzzy.Count);
        Assert.Contains(fuzzy, e => e.Kind == AssetKind.Mesh);

        // Category filter
        var meshes = model.Filter(kindFilter: AssetKind.Mesh);
        Assert.Single(meshes);
        Assert.Equal("Meshes", meshes[0].Category);
        Assert.Equal("application/x-garden-mesh", meshes[0].ToDragPayload().MimeType);

        // Loose-only filter
        var loose = model.Filter(looseOnly: true);
        Assert.Equal(2, loose.Count);
        Assert.All(loose, e => Assert.True(e.IsLoose));

        // Archive filter
        var fromTextures = model.Filter(archiveFilter: "Textures.ba2");
        Assert.Single(fromTextures);
        Assert.Equal(AssetKind.Texture, fromTextures[0].Kind);
    }

    [Fact]
    public void NifMaterialStudioModel_EditsMaterialAuditsAndAutoFixes()
    {
        var model = new NifMaterialStudioModel();
        var nodes = new[]
        {
            new NifNodeSummary(0, "", "NiNode", -1, 0, 0, false, ""),
            new NifNodeSummary(1, "Body", "BSTriShape", 0, 120, 40, false, @"materials\props\body.bgsm"),
        };
        var collisions = new[]
        {
            new NifCollisionSummary(2, "bhkPhysicsSystem", 0, 1, 256, "Body"),
        };
        var material = new MaterialParameterSet
        {
            MaterialPath = "materials/props/body.bgsm",
            Format = MaterialFormat.Bgsm,
            DiffusePath = @"textures\props\body_d.dds",
            NormalPath = @"textures\props\body_n.dds",
            SpecularPath = @"textures\props\body_s.dds",
            Alpha = 1.4f,
            Roughness = -0.2f,
        };

        model.LoadMesh(@"meshes\props\body.nif", nodes, collisions, material);

        Assert.Equal("meshes/props/body.nif", model.MeshPath);
        Assert.Equal(120, model.TotalVertices);
        Assert.Equal(40, model.TotalTriangles);
        Assert.Contains(model.AuditIssues, i => i.Code == "NIF_UNNAMED_NODE");
        Assert.Contains(model.AuditIssues, i => i.Code == "MAT_ALPHA_RANGE");
        Assert.Contains(model.AuditIssues, i => i.Code == "MAT_ROUGHNESS_RANGE");
        Assert.Contains(model.AuditIssues, i => i.Code == "MAT_DIFFUSE_SLASH");

        int fixedCount = model.AutoFixAll();
        Assert.True(fixedCount >= 6);
        Assert.Equal(1.0f, model.Material.Alpha);
        Assert.Equal(0.0f, model.Material.Roughness);
        Assert.Equal("textures/props/body_d.dds", model.Material.DiffusePath);
        Assert.Equal("Node_0", model.Nodes[0].Name);
        Assert.True(model.Material.IsDirty);
        Assert.Empty(model.AuditIssues);
    }

    [Fact]
    public void MediaPipelineModel_ValidatesBa2PlansAndQueriesHkxEvents()
    {
        var clip = new HkxClipSummary(
            "Walk",
            1.2f,
            2,
            36,
            [
                new HkxEventMarker(0.3f, "FootLeft", "Events"),
                new HkxEventMarker(0.9f, "FootRight", "Events"),
            ],
            ["Root", "Pelvis"]);

        Assert.Single(clip.EventsNear(0.32f, 0.05f));
        Assert.Equal("FootLeft", clip.EventsNear(0.32f, 0.05f)[0].Text);
        Assert.Equal(AudioFormat.Fuz, AudioAssetItem.DetectFormat("voice/line01.fuz"));
        Assert.Equal(AudioFormat.Xwma, AudioAssetItem.DetectFormat("sound/music.xwm"));

        var media = new MediaPipelineModel();
        media.SetTimelineCursor(5.0f, clip);
        Assert.Equal(1.2f, media.TimelineCursorSec);

        // Textures (DX10) rejects non-DDS and duplicate entries
        var plan = media.PackPlan;
        plan.ArchiveName = "MyMod - Textures.ba2";
        plan.Format = Ba2ArchiveFormat.Textures;
        plan.AddEntry(@"textures\a.dds", "src/a.dds", 1024);
        plan.AddEntry(@"textures\a.dds", "src/a.dds", 1024);
        plan.AddEntry(@"meshes\b.nif", "src/b.nif", 2048);

        var bad = plan.Validate();
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Errors, e => e.Contains("Duplicate"));
        Assert.Contains(bad.Errors, e => e.Contains(".dds"));

        plan.Entries.Clear();
        plan.AddEntry(@"textures\a.dds", "src/a.dds", 1024);
        var ok = plan.Validate();
        Assert.True(ok.IsValid);
        Assert.Empty(ok.Errors);
    }

    [Fact]
    public void SaveCleanerAndPackager_BuildsCleanPlanAndValidatesPreflight()
    {
        var report = new SaveInspectReport
        {
            SaveName = "Quicksave01.fos",
            PlayerName = "VaultDweller",
            Level = 12,
            ScriptInstanceCount = 42,
            OrphanedScriptCount = 2,
            UnattachedInstances =
            [
                new OrphanScriptInstance(1001, "MissingQuestScript", "0x000123", "Plugin removed"),
                new OrphanScriptInstance(1002, "TempEffectScript", "0x000456", "Parent deleted"),
                new OrphanScriptInstance(1001, "MissingQuestScript", "0x000123", "Duplicate id"),
            ],
        };

        var cleanPlan = report.CleanPlan(createBackup: true);
        Assert.Equal(2, cleanPlan.InstancesToRemove.Count);
        Assert.True(cleanPlan.RequiresBackup);
        Assert.Equal(256UL, cleanPlan.EstimatedBytesSaved);

        var release = new ModReleasePlan
        {
            ModName = "",
            Version = "1.0.0",
            ActivePluginPath = "bad.txt",
        };
        Assert.False(release.ValidateReady());
        Assert.Contains(release.Findings, f => f.Code == "REL_NO_NAME");
        Assert.Contains(release.Findings, f => f.Code == "REL_BAD_PLUGIN_EXT");

        release.ModName = "TestMod";
        release.ActivePluginPath = "TestMod.esp";
        release.IncludedBa2Paths.Add("TestMod - Main.ba2");
        release.ReadmeIncluded = true;

        Assert.True(release.ValidateReady());
        Assert.True(release.PreflightPassed);
        Assert.DoesNotContain(release.Findings, f => f.Severity == ReleaseFindingSeverity.Error);
    }
}
