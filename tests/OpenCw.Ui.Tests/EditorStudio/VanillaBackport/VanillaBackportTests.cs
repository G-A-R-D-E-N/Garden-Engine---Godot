using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using OpenCommonwealth.Editor.VanillaBackport;
using Xunit;

namespace OpenCw.Ui.Tests.EditorStudio.VanillaBackport;

public sealed class VanillaBackportTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _tempRoot;

    public VanillaBackportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"garden_vanilla_backport_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races.
        }
    }

    [Fact]
    public void SocketMapper_MapsExpectedSocketsCaseInsensitively()
    {
        var all = VanillaSocketMapper.AllMappings();
        Assert.Equal(11, all.Count);

        Assert.Equal("ProjectileNode", VanillaSocketMapper.MapSocket("Muzzle")?.VanillaNifNode);
        Assert.Equal("ProjectileNode", VanillaSocketMapper.MapSocket("muzzle")?.VanillaNifNode);
        Assert.Equal("WeaponGrip", VanillaSocketMapper.MapSocket("GripRight")?.VanillaNifNode);
        Assert.Equal("LeftHandIK", VanillaSocketMapper.MapSocket("GripLeft")?.VanillaNifNode);
        Assert.Equal("P-Scope", VanillaSocketMapper.MapSocket("OpticMount")?.VanillaNifNode);
        Assert.Equal("P-Mag", VanillaSocketMapper.MapSocket("MagSocket")?.VanillaNifNode);
        Assert.Equal("WeaponCasing", VanillaSocketMapper.MapSocket("EjectPort")?.VanillaNifNode);
        Assert.Equal("HEAD", VanillaSocketMapper.MapSocket("Head")?.VanillaNifNode);
        Assert.Equal("WEAPON", VanillaSocketMapper.MapSocket("WeaponRight")?.VanillaNifNode);
        Assert.Equal("Camera1st", VanillaSocketMapper.MapSocket("CameraEye")?.VanillaNifNode);
        Assert.Equal("NPC Root [Root]", VanillaSocketMapper.MapSocket("Root")?.VanillaNifNode);
        Assert.Equal("BSFadeNode", VanillaSocketMapper.MapSocket("Origin")?.VanillaNifNode);
        Assert.Null(VanillaSocketMapper.MapSocket("DoesNotExist"));
    }

    [Fact]
    public void OpenPbrConverter_ParsesTresAndConvertsRoughnessToSmoothness()
    {
        const string tres = """
            [gd_resource type="StandardMaterial3D" format=3]

            [ext_resource type="Texture2D" path="res://assets/rifle_albedo.png" id="1_d"]
            [ext_resource type="Texture2D" path="res://assets/rifle_normal.png" id="2_n"]
            [ext_resource type="Texture2D" path="res://assets/rifle_rough.png" id="3_r"]

            [resource]
            resource_name = "RifleMetal"
            albedo_color = Color(0.8, 0.75, 0.7, 0.9)
            albedo_texture = ExtResource("1_d")
            metallic = 0.85
            roughness = 0.25
            roughness_texture = ExtResource("3_r")
            normal_texture = ExtResource("2_n")
            emission_enabled = true
            emission = Color(0.2, 0.9, 1.0, 1.0)
            emission_energy_multiplier = 3.5
            """;

        var pbr = OpenPbrToBgsmConverter.ParseGodotTres(tres, "Fallback");
        Assert.Equal("RifleMetal", pbr.Name);
        Assert.Equal(0.25f, pbr.Roughness, 3);
        Assert.Equal(0.85f, pbr.Metallic, 3);
        Assert.True(pbr.EmissionEnabled);
        Assert.Equal(3.5f, pbr.EmissionEnergy, 3);
        Assert.Equal("res://assets/rifle_albedo.png", pbr.DiffusePath);
        Assert.Equal("res://assets/rifle_normal.png", pbr.NormalPath);
        Assert.Equal("res://assets/rifle_rough.png", pbr.RoughnessPath);

        var spec = OpenPbrToBgsmConverter.Convert(pbr, "My Rifle Mod");
        Assert.Equal(0.75f, spec.Smoothness, 3);
        Assert.True(spec.SpecularMult > 2.0f);
        Assert.Equal("textures/my_rifle_mod/rifle_albedo_d.dds", spec.DiffuseTexture);
        Assert.Equal("textures/my_rifle_mod/rifle_normal_n.dds", spec.NormalTexture);
        Assert.Equal("textures/my_rifle_mod/rifle_rough_s.dds", spec.SmoothSpecTexture);
        Assert.Contains(spec.Warnings, w => w.Contains("Metallic", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(spec.Warnings, w => w.Contains("DDS", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(spec.Warnings, w => w.Contains("emission", StringComparison.OrdinalIgnoreCase));

        var preview = OpenPbrToBgsmConverter.ToJsonPreview(spec);
        Assert.Contains("RifleMetal", preview, StringComparison.Ordinal);
        Assert.Contains("textures/my_rifle_mod/rifle_albedo_d.dds", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildPlan_BlocksProtectedMaster()
    {
        var pluginPath = Path.Combine(_tempRoot, "Fallout4.esm");
        File.WriteAllBytes(pluginPath, [1, 2, 3]);

        var plan = VanillaBackportModel.BuildPlan(new VanillaBackportSettings(
            ModName: "BadMasterTest",
            ActivePluginPath: pluginPath,
            ModRootDirectory: null,
            OutputDirectory: Path.Combine(_tempRoot, "out")));

        Assert.False(plan.IsReady);
        Assert.True(plan.BlockerCount >= 1);
        Assert.Contains(plan.Checks, c => c.Code == "PLUGIN_PROTECTED" && c.Severity == BackportCheckSeverity.Blocker);
    }

    [Fact]
    public void BuildPlan_WarnsOnGardenOnlyFeatures()
    {
        var modRoot = Path.Combine(_tempRoot, "garden_mod");
        Directory.CreateDirectory(modRoot);
        WriteUtf8NoBom(Path.Combine(modRoot, "gardenmod.json"), """
            {
              "schemaVersion": 1,
              "id": "demo.garden",
              "name": "Demo Garden Mod",
              "version": "1.0.0",
              "entryAssembly": "bin/DemoMod.dll",
              "dataPatchDirs": ["patches/weapons"]
            }
            """);

        var plan = VanillaBackportModel.BuildPlan(new VanillaBackportSettings(
            ModName: "DemoGardenMod",
            ActivePluginPath: null,
            ModRootDirectory: modRoot,
            OutputDirectory: Path.Combine(_tempRoot, "out"),
            FlagGardenOnlyFeatures: true));

        Assert.True(plan.IsReady);
        Assert.Contains(plan.Checks, c => c.Code == "GARDEN_ENTRY_ASSEMBLY" && c.Severity == BackportCheckSeverity.Warning);
        Assert.Contains(plan.Checks, c => c.Code == "GARDEN_DATA_PATCH_DIRS" && c.Severity == BackportCheckSeverity.Warning);
    }

    [Fact]
    public void ExecuteBackport_ProducesInstallableZipArchive()
    {
        var modRoot = Path.Combine(_tempRoot, "clean_mod");
        var scriptsDir = Path.Combine(modRoot, "Scripts");
        var outDir = Path.Combine(_tempRoot, "export");
        Directory.CreateDirectory(scriptsDir);

        var pluginPath = Path.Combine(_tempRoot, "MyCustomMod.esp");
        File.WriteAllBytes(pluginPath, [0x54, 0x45, 0x53, 0x34]);

        WriteUtf8NoBom(Path.Combine(modRoot, "steel.tres"), """
            [gd_resource type="StandardMaterial3D" format=3]
            [resource]
            resource_name = "BrushedSteel"
            roughness = 0.4
            metallic = 0.1
            """);
        WriteUtf8NoBom(Path.Combine(scriptsDir, "MyQuestScript.psc"), "Scriptname MyQuestScript extends Quest\n");

        var plan = VanillaBackportModel.BuildPlan(new VanillaBackportSettings(
            ModName: "My Custom Mod",
            ActivePluginPath: pluginPath,
            ModRootDirectory: modRoot,
            OutputDirectory: outDir));

        Assert.True(plan.IsReady);
        Assert.Equal(0, plan.BlockerCount);
        Assert.Single(plan.ConvertedMaterials);

        var result = VanillaBackportModel.ExecuteBackport(plan);
        Assert.True(result.Ok);
        Assert.NotNull(result.OutputZipPath);
        Assert.True(File.Exists(result.OutputZipPath));

        using var archive = ZipFile.OpenRead(result.OutputZipPath!);
        var entries = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("Data/MyCustomMod.esp", entries);
        Assert.Contains("Data/Materials/my_custom_mod/brushedsteel.bgsm.json", entries);
        Assert.Contains("Data/Scripts/MyQuestScript.psc", entries);
        Assert.Contains("vanilla_backport_report.json", entries);
        Assert.Contains("INSTALL_VANILLA_FO4.txt", entries);

        var reportEntry = archive.GetEntry("vanilla_backport_report.json");
        Assert.NotNull(reportEntry);
        using var reader = new StreamReader(reportEntry!.Open(), Encoding.UTF8);
        var reportText = reader.ReadToEnd();
        Assert.Contains("ProjectileNode", reportText, StringComparison.Ordinal);
        Assert.Contains("BrushedSteel", reportText, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildAndExecute_StagesNativeVanillaAssetsAndPreservesNamespacedScripts()
    {
        var modRoot = Path.Combine(_tempRoot, "vanilla_assets_mod");
        var meshesDir = Path.Combine(modRoot, "Meshes", "Weapons");
        var previsDir = Path.Combine(modRoot, "Vis");
        var nsScriptDir = Path.Combine(modRoot, "MyNamespace");
        var outDir = Path.Combine(_tempRoot, "export_native");
        Directory.CreateDirectory(meshesDir);
        Directory.CreateDirectory(previsDir);
        Directory.CreateDirectory(nsScriptDir);

        File.WriteAllBytes(Path.Combine(meshesDir, "rifle.nif"), [0x4E, 0x49, 0x46]);
        File.WriteAllBytes(Path.Combine(previsDir, "cell.uvd"), [0x01, 0x02]);
        WriteUtf8NoBom(Path.Combine(nsScriptDir, "Helper.psc"), "Scriptname MyNamespace:Helper extends Quest\n");

        var plan = VanillaBackportModel.BuildPlan(new VanillaBackportSettings(
            ModName: "NativeAssetsMod",
            ActivePluginPath: null,
            ModRootDirectory: modRoot,
            OutputDirectory: outDir));

        Assert.True(plan.IsReady);
        Assert.Contains(plan.Checks, c => c.Code == "VANILLA_ASSETS_STAGED");
        Assert.Contains(plan.Checks, c => c.Code == "PREVIS_EXCLUDED");

        var result = VanillaBackportModel.ExecuteBackport(plan);
        Assert.True(result.Ok);

        using var archive = ZipFile.OpenRead(result.OutputZipPath!);
        var entries = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("Data/Meshes/Weapons/rifle.nif", entries);
        Assert.Contains("Data/Scripts/Source/User/MyNamespace/Helper.psc", entries);
        Assert.DoesNotContain(entries, e => e.Contains("cell.uvd", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExecuteBackport_FailsWhenPlannedPluginDisappears()
    {
        var pluginPath = Path.Combine(_tempRoot, "Vanishing.esp");
        File.WriteAllBytes(pluginPath, [0x54, 0x45, 0x53, 0x34]);

        var plan = VanillaBackportModel.BuildPlan(new VanillaBackportSettings(
            ModName: "VanishingTest",
            ActivePluginPath: pluginPath,
            ModRootDirectory: null,
            OutputDirectory: Path.Combine(_tempRoot, "out_missing")));

        Assert.True(plan.IsReady);
        File.Delete(pluginPath);

        var result = VanillaBackportModel.ExecuteBackport(plan);
        Assert.False(result.Ok);
        Assert.Null(result.OutputZipPath);
    }

    private static void WriteUtf8NoBom(string path, string content)
    {
        File.WriteAllBytes(path, Utf8NoBom.GetBytes(content));
    }
}
