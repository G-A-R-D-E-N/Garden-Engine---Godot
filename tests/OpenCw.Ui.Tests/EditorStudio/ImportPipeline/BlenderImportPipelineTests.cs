using System.Text;
using System.Text.Json;
using OpenCommonwealth.Editor.ImportPipeline;
using Xunit;

namespace OpenCw.Editor.Tests.ImportPipeline;

public sealed class BlenderImportPipelineTests
{
    [Theory]
    [InlineData("hero.glb", SourceMeshFormat.Glb, true)]
    [InlineData("HERO.GLTF", SourceMeshFormat.Gltf, true)]
    [InlineData("rifle.fbx", SourceMeshFormat.Fbx, true)]
    [InlineData("crate.obj", SourceMeshFormat.Obj, true)]
    [InlineData("wall.dae", SourceMeshFormat.Dae, true)]
    [InlineData("armor.blend", SourceMeshFormat.Blend, false)]
    [InlineData("readme.txt", SourceMeshFormat.Unknown, false)]
    [InlineData("", SourceMeshFormat.Unknown, false)]
    public void DetectFormat_AndNativeFlag_WorkForAllExtensions(
        string fileName,
        SourceMeshFormat expectedFormat,
        bool expectedNative)
    {
        var actual = BlenderImportPipelineModel.DetectFormat(fileName);
        Assert.Equal(expectedFormat, actual);
        Assert.Equal(expectedNative, BlenderImportPipelineModel.IsGodotNativeFormat(actual));
    }

    [Theory]
    [InlineData(AssetImportCategory.Character, "CharacterBody3D", "characters", "CameraEye")]
    [InlineData(AssetImportCategory.Npc, "CharacterBody3D", "npcs", "WeaponRight")]
    [InlineData(AssetImportCategory.Weapon, "Node3D", "weapons", "Muzzle")]
    [InlineData(AssetImportCategory.Armor, "Node3D", "armor", "AttachBone")]
    [InlineData(AssetImportCategory.Prop, "StaticBody3D", "props", "InteractionMarker")]
    [InlineData(AssetImportCategory.Architecture, "StaticBody3D", "architecture", "SnapPivot")]
    public void CategoryExtensions_ProvideExpectedMetadataAndSockets(
        AssetImportCategory category,
        string expectedRootNode,
        string expectedSubfolder,
        string expectedSocketName)
    {
        Assert.False(string.IsNullOrWhiteSpace(category.DisplayName()));
        Assert.False(string.IsNullOrWhiteSpace(category.Description()));
        Assert.Equal(expectedRootNode, category.RootNodeType());
        Assert.Equal(expectedSubfolder, category.DefaultSubfolder());
        Assert.Contains(category.DefaultSockets(), s => s.Name == expectedSocketName);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("dir/name")]
    [InlineData(@"dir\name")]
    [InlineData("C:weapon")]
    [InlineData("..")]
    [InlineData("")]
    public void BuildPlan_RejectsPathTraversalAndInvalidAssetNames(string badName)
    {
        var settings = new BlenderImportSettings(
            SourceFilePath: @"C:\models\rifle.glb",
            AssetName: badName,
            Category: AssetImportCategory.Weapon,
            TargetModDirectory: @"C:\mods\test_mod");

        var plan = BlenderImportPipelineModel.BuildPlan(settings);

        Assert.False(plan.IsReady);
        Assert.Contains(plan.Findings, f => f.Severity == ImportFindingSeverity.Error && f.Code.StartsWith("asset_name.", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildPlan_ForBlendFile_GeneratesHeadlessBlenderConversionArgs()
    {
        var settings = new BlenderImportSettings(
            SourceFilePath: @"C:\art\combat_rifle.blend",
            AssetName: "Combat Rifle",
            Category: AssetImportCategory.Weapon,
            TargetModDirectory: @"C:\mods\arsenal",
            ConvertZUpToYUp: true);

        var plan = BlenderImportPipelineModel.BuildPlan(settings);

        Assert.True(plan.IsReady);
        Assert.Equal(SourceMeshFormat.Blend, plan.SourceFormat);
        Assert.Equal("combat_rifle", plan.AssetName);
        Assert.NotNull(plan.BlenderConvertArgs);
        Assert.Contains("--background", plan.BlenderConvertArgs);
        Assert.Contains("export_format='GLB'", plan.BlenderConvertArgs);
        Assert.Contains("export_yup=True", plan.BlenderConvertArgs);
        Assert.EndsWith("combat_rifle.glb", plan.CopiedMeshPath);
        Assert.Contains(plan.Findings, f => f.Code == "source.blend_conversion");
    }

    [Fact]
    public void ExecuteImport_WritesTscnTresMeshAndSidecarJson()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"garden_import_test_{Guid.NewGuid():N}");
        string sourceFile = Path.Combine(tempRoot, "ranger_rifle.glb");
        string modDir = Path.Combine(tempRoot, "my_mod");

        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllBytes(sourceFile, [0x67, 0x6C, 0x54, 0x46]);

            var settings = new BlenderImportSettings(
                SourceFilePath: sourceFile,
                AssetName: "ranger_rifle",
                Category: AssetImportCategory.Weapon,
                TargetModDirectory: modDir,
                ScaleMultiplier: 1.0f,
                ConvertZUpToYUp: true,
                GenerateCollision: true,
                GenerateLods: true,
                BindOpenPbrMaterial: true,
                SkeletonPreset: "None",
                Author: "Nomad");

            var plan = BlenderImportPipelineModel.BuildPlan(settings);
            Assert.True(plan.IsReady);

            var result = BlenderImportPipelineModel.ExecuteImport(plan);
            Assert.True(result.Success);
            Assert.True(result.MeshCopied);
            Assert.False(result.BlenderConversionRequired);

            Assert.True(File.Exists(plan.CopiedMeshPath));
            Assert.True(File.Exists(plan.ScenePath));
            Assert.True(File.Exists(plan.MaterialPath));
            Assert.True(File.Exists(plan.MetadataPath));

            string tscn = Encoding.UTF8.GetString(File.ReadAllBytes(plan.ScenePath));
            Assert.Contains("type=\"Node3D\"", tscn);
            Assert.Contains("name=\"Muzzle\" type=\"Marker3D\"", tscn);
            Assert.Contains("name=\"GripRight\" type=\"Marker3D\"", tscn);
            Assert.Contains("name=\"EjectPort\" type=\"Marker3D\"", tscn);

            string tres = Encoding.UTF8.GetString(File.ReadAllBytes(plan.MaterialPath));
            Assert.Contains("StandardMaterial3D", tres);
            Assert.Contains("ranger_rifle_OpenPBR", tres);

            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(File.ReadAllBytes(plan.MetadataPath)).TrimStart('\uFEFF'));
            Assert.Equal("garden.asset.v1", json.RootElement.GetProperty("schema").GetString());
            Assert.Equal("Weapon", json.RootElement.GetProperty("category").GetString());
            Assert.Equal("ranger_rifle", json.RootElement.GetProperty("assetName").GetString());
            Assert.Equal(6, json.RootElement.GetProperty("sockets").GetArrayLength());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ExecuteImport_InvalidPlan_ReturnsFailureWithoutCreatingDirectory()
    {
        string tempMod = Path.Combine(Path.GetTempPath(), $"garden_bad_import_{Guid.NewGuid():N}");
        var plan = BlenderImportPipelineModel.BuildPlan(new BlenderImportSettings(
            SourceFilePath: "bad.exe",
            AssetName: "../escape",
            Category: AssetImportCategory.Prop,
            TargetModDirectory: tempMod));

        Assert.False(plan.IsReady);
        var result = BlenderImportPipelineModel.ExecuteImport(plan);
        Assert.False(result.Success);
        Assert.False(Directory.Exists(tempMod));
    }
}
