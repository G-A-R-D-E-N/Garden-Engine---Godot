using System.Buffers.Binary;
using System.Text;
using OpenCommonwealth.Core.Mcm;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Core.Mods.Bridge;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class ModDetectionServiceTests
{
    [Fact]
    public void BuildSnapshot_FiltersMissingAndDuplicateRootsAndPopulatesMetadata()
    {
        using var temp = new TempDir();
        var dataDir = temp.CreateDir("Data");
        var missingDir = Path.Combine(temp.Path, "DoesNotExist");
        var falloutPath = Path.Combine(dataDir, "Fallout4.esm");
        WriteSyntheticTes4Plugin(
            falloutPath,
            isMaster: true,
            isLight: false,
            recordCount: 123,
            author: "Bethesda",
            description: "Base game master",
            masters: Array.Empty<string>());

        var modDir = temp.CreateDir("TextureAndConfigMod");
        File.WriteAllText(Path.Combine(modDir, "meta.ini"), "[General]\nmodid=98765\n");
        File.WriteAllText(Path.Combine(modDir, "settings.ini"), "[Main]\nEnabled=1\n");
        File.WriteAllText(Path.Combine(modDir, "rules.toml"), "enabled = true\n");
        File.WriteAllText(Path.Combine(modDir, "small.json"), "{\"ok\":true}");
        File.WriteAllBytes(Path.Combine(modDir, "huge.json"), new byte[ModDetectionService.MaxConfigJsonBytes + 16]);
        File.WriteAllText(Path.Combine(modDir, "mcm.ini"), "[Ignored]\n");
        File.WriteAllText(Path.Combine(modDir, "ModConfigurationMenu.ini"), "[Ignored]\n");
        var mcmCfgDir = temp.CreateDir(Path.Combine("TextureAndConfigMod", "MCM", "Config", "TextureAndConfigMod"));
        File.WriteAllText(Path.Combine(mcmCfgDir, "config.json"), "{\"modName\":\"TexCfg\"}");
        var texDir = temp.CreateDir(Path.Combine("TextureAndConfigMod", "Textures"));
        File.WriteAllBytes(Path.Combine(texDir, "a.dds"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(texDir, "b.dds"), new byte[] { 4, 5, 6 });
        File.WriteAllBytes(Path.Combine(modDir, "TextureAndConfigMod - Textures.ba2"), new byte[] { 0 });

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { dataDir, missingDir, modDir, modDir + Path.DirectorySeparatorChar },
            pluginPaths: new[] { falloutPath },
            gameDataFolder: dataDir,
            sessionId: 7,
            inspectDlls: false);

        Assert.Equal(7, snapshot.SessionId);
        Assert.Equal(2, snapshot.ExistingDataRoots.Count);
        Assert.Equal(2, snapshot.Mods.Count);

        var vanilla = snapshot.FindByPlugin("Fallout4.esm");
        Assert.NotNull(vanilla);
        Assert.True(vanilla!.IsVanillaDataFolder);
        Assert.Single(vanilla.Plugins);
        Assert.True(vanilla.Plugins[0].IsBaseMaster);
        Assert.Equal(0, vanilla.Plugins[0].LoadOrderIndex);
        Assert.Equal(123, vanilla.Plugins[0].RecordCount);
        Assert.Equal("Bethesda", vanilla.Plugins[0].Author);
        Assert.Equal("Base game master", vanilla.Plugins[0].Description);
        Assert.Equal(ModCompatibilityAction.Allow, vanilla.EffectiveAction);

        var pluginless = snapshot.GetPluginlessMods();
        Assert.Single(pluginless);
        var texMod = snapshot.FindByModName("TextureAndConfigMod");
        Assert.NotNull(texMod);
        Assert.Equal(98765, texMod!.NexusModId);
        Assert.Equal("nexus:98765", texMod.ModId);
        Assert.Equal(2, texMod.Assets.Textures);
        Assert.Equal(1, texMod.Assets.Archives);
        Assert.Equal(3, texMod.Assets.TotalAssets);
        Assert.Contains("1 archive", texMod.Assets.FormatSummary());
        Assert.Contains("2 textures", texMod.Assets.FormatSummary());

        Assert.Contains(texMod.ConfigFiles, c => c.Kind == DetectedConfigKind.McmJson && c.RelativePath.EndsWith("config.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(texMod.ConfigFiles, c => c.Kind == DetectedConfigKind.Ini && c.RelativePath == "settings.ini");
        Assert.Contains(texMod.ConfigFiles, c => c.Kind == DetectedConfigKind.Toml && c.RelativePath == "rules.toml");
        Assert.Contains(texMod.ConfigFiles, c => c.Kind == DetectedConfigKind.Json && c.RelativePath == "small.json");
        Assert.DoesNotContain(texMod.ConfigFiles, c => c.RelativePath.Equals("meta.ini", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(texMod.ConfigFiles, c => c.RelativePath.Equals("mcm.ini", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(texMod.ConfigFiles, c => c.RelativePath.Equals("ModConfigurationMenu.ini", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(texMod.ConfigFiles, c => c.RelativePath.Equals("huge.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildSnapshot_TracksLegacyMcmSuppressionAndMasterDependency()
    {
        using var temp = new TempDir();
        var mcmDir = temp.CreateDir("Mod Configuration Menu");
        var mcmEsp = Path.Combine(mcmDir, "MCM.esp");
        WriteSyntheticTes4Plugin(mcmEsp, isMaster: false, isLight: false, recordCount: 2, author: "MCM", description: "Legacy MCM", masters: new[] { "Fallout4.esm" });
        var f4sePlugins = temp.CreateDir(Path.Combine("Mod Configuration Menu", "F4SE", "Plugins"));
        var mcmDll = Path.Combine(f4sePlugins, "mcm.dll");
        File.WriteAllBytes(mcmDll, new byte[] { 0x4D, 0x5A });

        var legacyReport = LegacyMcmSuppression.Combine(
            suppressedPlugins: Array.Empty<string>(),
            keptForMasterDependency: new[] { "MCM.esp" });

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { mcmDir },
            pluginPaths: new[] { mcmEsp },
            legacyMcm: legacyReport,
            inspectDlls: false);

        var mod = snapshot.FindByDll("mcm.dll");
        Assert.NotNull(mod);
        Assert.True(mod!.IsLegacyMcm);
        Assert.True(mod.KeptForMasterDependency);
        Assert.False(mod.Plugins[0].Suppressed);
        Assert.True(mod.Plugins[0].KeptForMasterDependency);
        Assert.True(mod.F4seDlls[0].Suppressed);
        Assert.Equal("Suppressed", mod.F4seDlls[0].BridgeStatus);
        Assert.Equal(ModCompatibilityAction.SuppressRedundant, mod.EffectiveAction);
        Assert.Single(snapshot.GetSuppressedMods());
    }

    [Fact]
    public void BuildSnapshot_IntegratesF4seBridgeOutcomesAndEmulateBuiltInAction()
    {
        using var temp = new TempDir();
        var pluginModDir = temp.CreateDir("CustomF4seMod");
        var customPlugins = temp.CreateDir(Path.Combine("CustomF4seMod", "F4SE", "Plugins"));
        var loadedDll = Path.Combine(customPlugins, "GoodPlugin.dll");
        var faultedDll = Path.Combine(customPlugins, "BadPlugin.dll");
        File.WriteAllBytes(loadedDll, new byte[] { 0x4D, 0x5A });
        File.WriteAllBytes(faultedDll, new byte[] { 0x4D, 0x5A });

        var robcoDir = temp.CreateDir("RobCo Patcher");
        var robcoPlugins = temp.CreateDir(Path.Combine("RobCo Patcher", "F4SE", "Plugins"));
        var robcoDll = Path.Combine(robcoPlugins, "RobCo_Patcher.dll");
        File.WriteAllBytes(robcoDll, new byte[] { 0x4D, 0x5A });

        var compat = new ModCompatibilityReport(
            SuppressedMods: new[]
            {
                new SuppressedModEntry("RobCo Patcher", robcoDir, "robco-patcher", "RobCo Patcher", "Emulated natively", false, new[] { "dll:RobCo_Patcher.dll" }),
            },
            SuppressedPlugins: Array.Empty<SuppressedPluginEntry>(),
            SuppressedDataRoots: new[] { robcoDir },
            SuppressedScriptPrefixes: Array.Empty<string>(),
            UnsupportedDlls: Array.Empty<UnsupportedDllEntry>(),
            Warnings: Array.Empty<string>());

        var bridgeResults = new[]
        {
            new F4seBridgeLoadResult(F4seBridgeLoadOutcome.Loaded, loadedDll, "GoodPlugin", 1, 0, 0, F4seBridgeStatus.Ok, "Loaded ok"),
            new F4seBridgeLoadResult(F4seBridgeLoadOutcome.QuarantinedSehFault, faultedDll, "BadPlugin", 1, 0, 0xC0000005, F4seBridgeStatus.SehFault, "Access violation"),
        };

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { pluginModDir, robcoDir },
            compatibilityReport: compat,
            bridgeResults: bridgeResults,
            inspectDlls: false);

        Assert.Equal(2, snapshot.GetF4seMods().Count);

        var custom = snapshot.FindByModName("CustomF4seMod");
        Assert.NotNull(custom);
        Assert.Equal(ModCompatibilityAction.WarnUnsupportedDll, custom!.EffectiveAction);
        Assert.Equal("Loaded", custom.F4seDlls.Single(d => d.DllName == "GoodPlugin.dll").BridgeStatus);
        Assert.Equal("QuarantinedSehFault", custom.F4seDlls.Single(d => d.DllName == "BadPlugin.dll").BridgeStatus);

        var robco = snapshot.FindByDll("RobCo_Patcher.dll");
        Assert.NotNull(robco);
        Assert.True(robco!.IsSuppressed);
        Assert.Equal(ModCompatibilityAction.EmulateBuiltIn, robco.EffectiveAction);
        Assert.Equal("Suppressed", robco.F4seDlls[0].BridgeStatus);
    }

    [Fact]
    public void BuildSnapshot_BridgeStatusResolverOverridesDefaultStatus()
    {
        using var temp = new TempDir();
        var modDir = temp.CreateDir("ResolverMod");
        var pluginsDir = temp.CreateDir(Path.Combine("ResolverMod", "F4SE", "Plugins"));
        var dll = Path.Combine(pluginsDir, "MyMod.dll");
        File.WriteAllBytes(dll, new byte[] { 0x4D, 0x5A });

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { modDir },
            bridgeStatusResolver: _ => ("Rejected", "Missing query export"),
            inspectDlls: false);

        var mod = snapshot.FindByDll("MyMod.dll");
        Assert.NotNull(mod);
        Assert.Equal("Rejected", mod!.F4seDlls[0].BridgeStatus);
        Assert.Equal("Missing query export", mod.F4seDlls[0].BridgeDetail);
    }

    [Fact]
    public void BuildSnapshot_VanillaDataWithLegacyMcmKeepsRootAndBaseMasterUnsuppressed()
    {
        using var temp = new TempDir();
        var dataDir = temp.CreateDir("Data");
        var falloutPath = Path.Combine(dataDir, "Fallout4.esm");
        var mcmEsp = Path.Combine(dataDir, "MCM.esp");
        WriteSyntheticTes4Plugin(falloutPath, isMaster: true, isLight: false, recordCount: 100, author: "Bethesda", description: "Base", masters: Array.Empty<string>());
        WriteSyntheticTes4Plugin(mcmEsp, isMaster: false, isLight: false, recordCount: 2, author: "MCM", description: "Legacy", masters: new[] { "Fallout4.esm" });
        var f4sePlugins = temp.CreateDir(Path.Combine("Data", "F4SE", "Plugins"));
        File.WriteAllBytes(Path.Combine(f4sePlugins, "mcm.dll"), new byte[] { 0x4D, 0x5A });

        var legacyReport = LegacyMcmSuppression.Combine(suppressedPlugins: new[] { "MCM.esp" });

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { dataDir },
            pluginPaths: new[] { falloutPath, mcmEsp },
            gameDataFolder: dataDir,
            legacyMcm: legacyReport,
            inspectDlls: false);

        var vanilla = snapshot.FindByPlugin("Fallout4.esm");
        Assert.NotNull(vanilla);
        Assert.True(vanilla!.IsVanillaDataFolder);
        Assert.False(vanilla.IsLegacyMcm);
        Assert.False(vanilla.IsSuppressed);
        Assert.Empty(snapshot.GetSuppressedMods());

        var falloutPlugin = vanilla.Plugins.Single(p => p.FileName == "Fallout4.esm");
        var mcmPlugin = vanilla.Plugins.Single(p => p.FileName == "MCM.esp");
        var mcmDll = vanilla.F4seDlls.Single(d => d.DllName == "mcm.dll");
        Assert.False(falloutPlugin.Suppressed);
        Assert.True(mcmPlugin.Suppressed);
        Assert.True(mcmDll.Suppressed);
        Assert.Equal("Suppressed", mcmDll.BridgeStatus);
    }

    [Fact]
    public void BuildSnapshot_HandlesSpacesUnicodeAndNullOptionalInputs()
    {
        using var temp = new TempDir();
        const string modFolderName = "Café Mod — Visuals (日本語)";
        var modDir = temp.CreateDir(modFolderName);
        File.WriteAllText(Path.Combine(modDir, "settings.ini"), "[General]\nValue=1\n");

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { modDir },
            pluginPaths: null,
            gameDataFolder: null,
            compatibilityReport: null,
            legacyMcm: null,
            bridgeHost: null,
            inspectDlls: false);

        var mod = snapshot.FindByModName(modFolderName);
        Assert.NotNull(mod);
        Assert.False(mod!.IsSuppressed);
        Assert.False(mod.IsVanillaDataFolder);
        Assert.Single(mod.ConfigFiles);
        Assert.Equal(ModCompatibilityAction.Allow, mod.EffectiveAction);
    }

    private static void WriteSyntheticTes4Plugin(
        string path,
        bool isMaster,
        bool isLight,
        int recordCount,
        string author,
        string description,
        IReadOnlyList<string> masters)
    {
        using var payload = new MemoryStream();
        WriteSubrecord(payload, "HEDR", BuildHedr(recordCount));
        if (!string.IsNullOrEmpty(author))
            WriteSubrecord(payload, "CNAM", Encoding.UTF8.GetBytes(author + "\0"));
        if (!string.IsNullOrEmpty(description))
            WriteSubrecord(payload, "SNAM", Encoding.UTF8.GetBytes(description + "\0"));
        foreach (var master in masters)
            WriteSubrecord(payload, "MAST", Encoding.UTF8.GetBytes(master + "\0"));

        var payloadBytes = payload.ToArray();
        var header = new byte[24];
        Encoding.ASCII.GetBytes("TES4").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), (uint)payloadBytes.Length);
        uint flags = 0;
        if (isMaster) flags |= 0x0000_0001u;
        if (isLight) flags |= 0x0000_0200u;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), flags);

        using var fs = File.Create(path);
        fs.Write(header);
        fs.Write(payloadBytes);
    }

    private static byte[] BuildHedr(int recordCount)
    {
        var bytes = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(0, 4), 1.0f);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), recordCount);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), 0x800u);
        return bytes;
    }

    private static void WriteSubrecord(Stream stream, string signature, byte[] data)
    {
        stream.Write(Encoding.ASCII.GetBytes(signature));
        Span<byte> len = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(len, (ushort)data.Length);
        stream.Write(len);
        stream.Write(data);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ge_moddetect_" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public string CreateDir(string relative)
        {
            var full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(full);
            return full;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
