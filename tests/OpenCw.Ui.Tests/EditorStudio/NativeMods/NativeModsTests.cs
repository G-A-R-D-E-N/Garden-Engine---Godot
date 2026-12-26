using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OpenCommonwealth.Editor.NativeMods;
using Xunit;

namespace OpenCw.Editor.Tests.NativeMods;

public sealed class NativeModsTests : IDisposable
{
    private readonly string _tempDir;

    public NativeModsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "open-cw-native-mods-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Theory]
    [InlineData(GardenModTemplate.BlankMod)]
    [InlineData(GardenModTemplate.GameplayCSharpMod)]
    [InlineData(GardenModTemplate.GodotSceneAssetMod)]
    [InlineData(GardenModTemplate.OpenPbrMaterialPack)]
    [InlineData(GardenModTemplate.DataPatcherMod)]
    [InlineData(GardenModTemplate.QuestAndScriptMod)]
    public void CreateFromTemplate_AllSixTemplates_ScaffoldAndRoundTrip(GardenModTemplate template)
    {
        string modId = $"com.test.{template.ToString().ToLowerInvariant()}";
        string modName = $"Test {template.DisplayName()}";

        var created = GardenModProjectModel.CreateFromTemplate(_tempDir, modId, modName, "Nomad", template);

        Assert.True(File.Exists(created.ManifestPath));
        Assert.True(File.Exists(Path.Combine(created.RootDirectory, "README.md")));
        Assert.True(Directory.Exists(Path.Combine(created.RootDirectory, "scenes")));
        Assert.True(Directory.Exists(Path.Combine(created.RootDirectory, "materials")));
        Assert.True(Directory.Exists(Path.Combine(created.RootDirectory, "patches")));
        Assert.True(Directory.Exists(Path.Combine(created.RootDirectory, "Scripts")));
        Assert.Empty(created.Manifest.Validate());
        Assert.NotEmpty(template.Description());

        var loaded = GardenModProjectModel.LoadFromDirectory(created.RootDirectory);
        Assert.Equal(1, loaded.Manifest.SchemaVersion);
        Assert.Equal(modId, loaded.Manifest.Id);
        Assert.Equal(modName, loaded.Manifest.Name);
        Assert.Equal("0.1.0", loaded.Manifest.Version);
        Assert.Equal("Nomad", loaded.Manifest.Author);
        Assert.Empty(loaded.Manifest.Validate());
        Assert.Contains(loaded.Files, f => f.RelativePath.Equals("gardenmod.json", StringComparison.OrdinalIgnoreCase));

        if (template == GardenModTemplate.GameplayCSharpMod)
        {
            Assert.NotNull(loaded.Manifest.EntryAssembly);
            Assert.Contains(loaded.Files, f => f.Kind == NativeModAssetKind.CSharpScript);
        }
        else if (template == GardenModTemplate.GodotSceneAssetMod)
        {
            Assert.Contains(loaded.Files, f => f.Kind == NativeModAssetKind.Scene);
        }
        else if (template == GardenModTemplate.OpenPbrMaterialPack)
        {
            Assert.Contains(loaded.Files, f => f.Kind == NativeModAssetKind.Material);
        }
        else if (template == GardenModTemplate.DataPatcherMod)
        {
            Assert.Contains("patches", loaded.Manifest.DataPatchDirs);
            Assert.Contains(loaded.Files, f => f.Kind == NativeModAssetKind.DataPatch);
        }
        else if (template == GardenModTemplate.QuestAndScriptMod)
        {
            Assert.NotEmpty(loaded.Manifest.PapyrusScripts);
            Assert.Contains(loaded.Files, f => f.Kind == NativeModAssetKind.PapyrusScript);
        }
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("bad/id")]
    [InlineData("bad\\id")]
    [InlineData("..")]
    [InlineData("")]
    public void CreateFromTemplate_RejectsPathTraversalAndInvalidIds(string badId)
    {
        Assert.Throws<ArgumentException>(() =>
            GardenModProjectModel.CreateFromTemplate(_tempDir, badId, "Bad Mod", "Nomad", GardenModTemplate.BlankMod));
    }

    [Fact]
    public void ManifestDto_Validate_CatchesInvalidSchemaIdVersionAndSelfDependency()
    {
        var invalid = new GardenModManifestDto
        {
            SchemaVersion = 2,
            Id = "self.mod",
            Name = "",
            Version = "not-semver",
            MinEngineVersion = "bad",
            Dependencies = ["SELF.MOD", "  "],
        };

        var errors = invalid.Validate();

        Assert.Contains(errors, e => e.Contains("schemaVersion", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("'name'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("'version'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("'minEngineVersion'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("cannot depend on itself", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("blank entry", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ManifestDto_JsonMatchesSchemaV1CamelCase()
    {
        var dto = new GardenModManifestDto
        {
            SchemaVersion = 1,
            Id = "com.example.better-ui",
            Name = "Better UI",
            Version = "1.2.3-beta.1",
            Author = "Nomad",
            MinEngineVersion = "0.9.0",
            Dependencies = ["com.example.core"],
            EntryAssembly = "BetterUi.dll",
            PapyrusScripts = ["Scripts/BetterUi.pex"],
            DataPatchDirs = ["patches/ui"],
            ReplacesF4sePlugins = ["BetterUi.dll"],
        };

        string json = dto.ToJson();
        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains("\"minEngineVersion\": \"0.9.0\"", json);
        Assert.Contains("\"entryAssembly\": \"BetterUi.dll\"", json);
        Assert.Contains("\"papyrusScripts\"", json);
        Assert.Contains("\"dataPatchDirs\"", json);
        Assert.Contains("\"replacesF4sePlugins\"", json);

        var parsed = GardenModManifestDto.FromJson(json);
        Assert.Empty(parsed.Validate());
        Assert.Equal("com.example.better-ui", parsed.Id);
        Assert.Equal(["com.example.core"], parsed.Dependencies);
    }

    [Fact]
    public void SaveManifest_UpdatesManifestAtomically()
    {
        var project = GardenModProjectModel.CreateFromTemplate(
            _tempDir, "com.test.save", "Initial Name", "Nomad", GardenModTemplate.BlankMod);

        project.Manifest.Name = "Updated Name";
        project.Manifest.Version = "1.2.0";
        project.SaveManifest();

        var reloaded = GardenModProjectModel.LoadFromDirectory(project.RootDirectory);
        Assert.Equal("Updated Name", reloaded.Manifest.Name);
        Assert.Equal("1.2.0", reloaded.Manifest.Version);
    }

    [Fact]
    public void DiscoverMods_FindsValidAndFlagsInvalid()
    {
        GardenModProjectModel.CreateFromTemplate(
            _tempDir, "com.test.one", "Mod One", "Nomad", GardenModTemplate.GodotSceneAssetMod);
        GardenModProjectModel.CreateFromTemplate(
            _tempDir, "com.test.two", "Mod Two", "Nomad", GardenModTemplate.OpenPbrMaterialPack);

        string brokenDir = Path.Combine(_tempDir, "broken-mod");
        Directory.CreateDirectory(brokenDir);
        File.WriteAllText(Path.Combine(brokenDir, "gardenmod.json"), "{ not valid json");

        string emptyDir = Path.Combine(_tempDir, "not-a-mod");
        Directory.CreateDirectory(emptyDir);

        var discovered = GardenModProjectModel.DiscoverMods(_tempDir);
        Assert.Equal(3, discovered.Count);
        Assert.Equal(2, discovered.Count(m => m.IsValid));
        Assert.Single(discovered, m => !m.IsValid && m.ModId == "broken-mod");
    }

    [Fact]
    public void BuildExportPlan_And_ExportToZip_ProducesValidInstallableZip()
    {
        var project = GardenModProjectModel.CreateFromTemplate(
            _tempDir, "com.test.pack", "Packable Mod", "Nomad", GardenModTemplate.GodotSceneAssetMod);

        string outDir = Path.Combine(_tempDir, "dist");
        var plan = GodotLiveModBridgeModel.BuildExportPlan(project, outDir);

        Assert.True(plan.IsReady);
        Assert.DoesNotContain(plan.Findings, f => f.Severity == NativeModExportFindingSeverity.Error);

        string zipPath = GodotLiveModBridgeModel.ExportToZip(plan);
        Assert.True(File.Exists(zipPath));

        using var archive = ZipFile.OpenRead(zipPath);
        var entryNames = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("gardenmod.json", entryNames);
        Assert.Contains("scenes/MainProp.tscn", entryNames);
        Assert.Contains("README.md", entryNames);
    }

    [Fact]
    public void BuildExportPlan_RejectsInvalidManifest()
    {
        var project = GardenModProjectModel.CreateFromTemplate(
            _tempDir, "com.test.badpack", "Bad Pack", "Nomad", GardenModTemplate.BlankMod);

        project.Manifest.Version = "invalid";
        var plan = GodotLiveModBridgeModel.BuildExportPlan(project, Path.Combine(_tempDir, "dist"));

        Assert.False(plan.IsReady);
        Assert.Throws<InvalidOperationException>(() => GodotLiveModBridgeModel.ExportToZip(plan));
    }

    [Fact]
    public void LiveNodeActionSummary_FormatsFriendlyMessages()
    {
        Assert.Equal("Add PointLight3D 'Lamp' to scene", LiveNodeActionSummary.FormatAddNode("PointLight3D", "Lamp"));
        Assert.Equal("Snap to Grid 'Crate'", LiveNodeActionSummary.FormatTransform("Snap to Grid", "Crate"));
        Assert.Equal("Update material on 'Wall' (roughness=0.4)", LiveNodeActionSummary.FormatMaterialTweak("Wall", "roughness=0.4"));
        Assert.Equal("Export 'DoorRig' to 'scenes/door.tscn'", LiveNodeActionSummary.FormatExportBranch("DoorRig", "scenes/door.tscn"));
    }

    [Fact]
    public void StudioWelcomeModel_ReturnsSixQuickActionsAndAllWorkspaceTips()
    {
        var actions = StudioWelcomeModel.DefaultQuickActions();
        Assert.Equal(6, actions.Count);
        Assert.Contains(actions, a => a.Title == "Create Native Garden Mod");
        Assert.Contains(actions, a => a.Title == "Live Godot 3D Tools");
        Assert.Contains(actions, a => a.Title == "Browse & Edit FO4 Records");
        Assert.Contains(actions, a => a.Title == "Build a Quest or Dialogue");
        Assert.Contains(actions, a => a.Title == "Visual Blueprint Scripting");
        Assert.Contains(actions, a => a.Title == "Pack & Validate Release");

        var expectedWorkspaces = new[]
        {
            "LevelDesign", "GardenMods", "FormsAndData", "QuestAndNarrative",
            "Scripting", "Worldbuilding", "AssetsAndPackaging",
        };
        var tips = StudioWelcomeModel.DefaultWorkspaceTips();
        foreach (string ws in expectedWorkspaces)
        {
            Assert.Contains(tips, t => t.WorkspaceId == ws && !string.IsNullOrWhiteSpace(t.FriendlyHint));
            Assert.False(string.IsNullOrWhiteSpace(StudioWelcomeModel.GetTipForWorkspace(ws).Headline));
        }
    }
}
