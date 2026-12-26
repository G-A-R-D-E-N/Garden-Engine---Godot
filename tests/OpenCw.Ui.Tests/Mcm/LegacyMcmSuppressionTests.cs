using System.Buffers.Binary;
using System.Text;
using OpenCommonwealth.Core.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class LegacyMcmSuppressionTests
{
    [Theory]
    [InlineData("MCM.esp", true)]
    [InlineData("mcm.esp", true)]
    [InlineData("MCM.ESL", true)]
    [InlineData("ModConfigurationMenu.esp", true)]
    [InlineData(@"C:\Games\Fallout4\Data\MCM.esp", true)]
    [InlineData("/data/ModConfigurationMenu.esp", true)]
    [InlineData("Fallout4.esm", false)]
    [InlineData("MyMcmAddon.esp", false)]
    [InlineData("MCM.ba2", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsLegacyMcmPlugin_DetectsExpectedPluginsCaseInsensitively(string? input, bool expected)
    {
        Assert.Equal(expected, LegacyMcmSuppression.IsLegacyMcmPlugin(input));
    }

    [Theory]
    [InlineData("MCM.ba2", true)]
    [InlineData("mcm.BA2", true)]
    [InlineData("MCM - Main.ba2", true)]
    [InlineData("mcm - textures.ba2", true)]
    [InlineData("ModConfigurationMenu.ba2", true)]
    [InlineData("ModConfigurationMenu - Main.ba2", true)]
    [InlineData(@"C:\Games\Fallout4\Data\MCM - Main.ba2", true)]
    [InlineData("Fallout4 - Main.ba2", false)]
    [InlineData("MCMHelper - Main.ba2", false)]
    [InlineData("MCM.esp", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsLegacyMcmArchive_DetectsExpectedArchivesCaseInsensitively(string? input, bool expected)
    {
        Assert.Equal(expected, LegacyMcmSuppression.IsLegacyMcmArchive(input));
    }

    [Fact]
    public void ReadPluginMasters_ParsesBinaryTes4MastSubrecords()
    {
        using var temp = new TempDir();
        var plugin = Path.Combine(temp.Path, "DependentMod.esp");
        WriteSyntheticTes4Plugin(plugin, new[] { "Fallout4.esm", "MCM.esp", "DLCCoast.esm" });

        var masters = LegacyMcmSuppression.ReadPluginMasters(plugin);

        Assert.Equal(new[] { "Fallout4.esm", "MCM.esp", "DLCCoast.esm" }, masters);
    }

    [Fact]
    public void ReadPluginMasters_ReturnsEmptyForMissingOrInvalidFiles()
    {
        using var temp = new TempDir();
        var bad = Path.Combine(temp.Path, "Corrupt.esp");
        File.WriteAllBytes(bad, Encoding.ASCII.GetBytes("NOT_TES4_HEADER_BYTES_1234567890"));

        Assert.Empty(LegacyMcmSuppression.ReadPluginMasters(Path.Combine(temp.Path, "Missing.esp")));
        Assert.Empty(LegacyMcmSuppression.ReadPluginMasters(bad));
    }

    [Fact]
    public void FilterPlugins_StripsUnreferencedLegacyMcmAndRecordsSkippedReason()
    {
        using var temp = new TempDir();
        var fallout = Path.Combine(temp.Path, "Fallout4.esm");
        var mcm = Path.Combine(temp.Path, "MCM.esp");
        var mod = Path.Combine(temp.Path, "SomeMod.esp");
        WriteSyntheticTes4Plugin(fallout, Array.Empty<string>());
        WriteSyntheticTes4Plugin(mcm, new[] { "Fallout4.esm" });
        WriteSyntheticTes4Plugin(mod, new[] { "Fallout4.esm" });

        var skipped = new List<string>();
        var result = LegacyMcmSuppression.FilterPlugins(new[] { fallout, mcm, mod }, skipped);

        Assert.Equal(new[] { fallout, mod }, result.KeptPlugins);
        Assert.Equal(new[] { "MCM.esp" }, result.SuppressedPlugins);
        Assert.Empty(result.KeptForMasterDependency);
        var skipEntry = Assert.Single(skipped);
        Assert.Contains("MCM.esp", skipEntry, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LegacyMcmSuppression.SuppressionReason, skipEntry, StringComparison.Ordinal);
    }

    [Fact]
    public void FilterPlugins_KeepsLegacyMcmWhenAnotherPluginListsItAsMaster()
    {
        using var temp = new TempDir();
        var fallout = Path.Combine(temp.Path, "Fallout4.esm");
        var mcmEsp = Path.Combine(temp.Path, "MCM.esp");
        var mcmEsl = Path.Combine(temp.Path, "MCM.esl");
        var dependent = Path.Combine(temp.Path, "UsesMcmAsMaster.esp");
        WriteSyntheticTes4Plugin(fallout, Array.Empty<string>());
        WriteSyntheticTes4Plugin(mcmEsp, new[] { "Fallout4.esm" });
        WriteSyntheticTes4Plugin(mcmEsl, new[] { "Fallout4.esm" });
        WriteSyntheticTes4Plugin(dependent, new[] { "Fallout4.esm", "mcm.esp" });

        var skipped = new List<string>();
        var result = LegacyMcmSuppression.FilterPlugins(new[] { fallout, mcmEsp, mcmEsl, dependent }, skipped);

        Assert.Equal(new[] { fallout, mcmEsp, dependent }, result.KeptPlugins);
        Assert.Equal(new[] { "MCM.esp" }, result.KeptForMasterDependency);
        Assert.Equal(new[] { "MCM.esl" }, result.SuppressedPlugins);
        Assert.Single(skipped);
        Assert.StartsWith("MCM.esl:", skipped[0], StringComparison.Ordinal);
    }

    [Fact]
    public void FilterArchives_ExcludesLegacyMcmArchivesAndTracksSuppressed()
    {
        var input = new[]
        {
            @"C:\Data\Fallout4 - Main.ba2",
            @"C:\Data\MCM.ba2",
            @"C:\Data\MCM - Textures.ba2",
            @"C:\Data\MyMod - Main.ba2",
        };
        var suppressed = new List<string>();

        var kept = LegacyMcmSuppression.FilterArchives(input, suppressed);

        Assert.Equal(new[] { @"C:\Data\Fallout4 - Main.ba2", @"C:\Data\MyMod - Main.ba2" }, kept);
        Assert.Equal(new[] { @"C:\Data\MCM.ba2", @"C:\Data\MCM - Textures.ba2" }, suppressed);
    }

    [Fact]
    public void ScanLooseFilesAndArchives_FindsLegacyFilesCaseInsensitivelyAcrossDataRoots()
    {
        using var root1 = new TempDir();
        using var root2 = new TempDir();

        var dllPath = Path.Combine(root1.Path, "f4se", "plugins", "MCM.DLL");
        Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
        File.WriteAllBytes(dllPath, new byte[] { 0x4D, 0x5A });

        var swfPath = Path.Combine(root2.Path, "INTERFACE", "modconfigmenu.swf");
        Directory.CreateDirectory(Path.GetDirectoryName(swfPath)!);
        File.WriteAllBytes(swfPath, new byte[] { 0x46, 0x57, 0x53 });

        var pexPath = Path.Combine(root2.Path, "Scripts", "MCM.pex");
        Directory.CreateDirectory(Path.GetDirectoryName(pexPath)!);
        File.WriteAllBytes(pexPath, new byte[] { 0xFA, 0x57, 0xC0, 0xDE });

        var ba2Path = Path.Combine(root1.Path, "MCM - Main.ba2");
        File.WriteAllBytes(ba2Path, Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(root1.Path, "Fallout4 - Main.ba2"), Array.Empty<byte>());

        var loose = LegacyMcmSuppression.ScanLooseFiles(new[] { root1.Path, root2.Path });
        var archives = LegacyMcmSuppression.ScanLegacyArchives(new[] { root1.Path, root2.Path });

        Assert.Equal(3, loose.Count);
        Assert.Contains(loose, p => p.EndsWith("MCM.DLL", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(loose, p => p.EndsWith("modconfigmenu.swf", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(loose, p => p.EndsWith("MCM.pex", StringComparison.OrdinalIgnoreCase));
        var archive = Assert.Single(archives);
        Assert.EndsWith("MCM - Main.ba2", archive, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CombineAndMerge_BuildExpectedReportAndUserGuidance()
    {
        Assert.False(LegacyMcmReport.None.Detected);
        Assert.Equal(string.Empty, LegacyMcmReport.None.UserGuidance);

        var suppressedReport = LegacyMcmSuppression.Combine(
            suppressedPlugins: new[] { "MCM.esp" },
            suppressedArchives: new[] { "MCM.ba2" },
            detectedLooseFiles: new[] { @"C:\Data\F4SE\Plugins\mcm.dll" });

        Assert.True(suppressedReport.Detected);
        Assert.False(suppressedReport.HasMasterDependentLegacyPlugin);
        Assert.Contains("built-in Mod Configuration Menu", suppressedReport.UserGuidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mod manager", suppressedReport.UserGuidance, StringComparison.OrdinalIgnoreCase);

        var merged = LegacyMcmSuppression.Merge(
            suppressedReport,
            keptForMasterDependency: new[] { "MCM.esl" });

        Assert.True(merged.Detected);
        Assert.True(merged.HasMasterDependentLegacyPlugin);
        Assert.Contains("MCM.esl", merged.UserGuidance, StringComparison.Ordinal);
        Assert.Contains("master", merged.UserGuidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DisableInPluginsTxt_CommentsOutLegacyMcmAndPreservesCrlfAndBom()
    {
        using var temp = new TempDir();
        var pluginsTxt = Path.Combine(temp.Path, "plugins.txt");
        var original = "# Fallout 4 load order\r\n*Fallout4.esm\r\n*MCM.esp\r\n*mcm.esl\r\n*CoolMod.esp\r\n";
        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(pluginsTxt, original, utf8Bom);

        var result = LegacyMcmSuppression.DisableInPluginsTxt(pluginsTxt);

        Assert.True(result.Updated);
        Assert.False(result.ManagedExternally);
        Assert.Equal(new[] { "MCM.esp", "mcm.esl" }, result.DisabledPlugins);

        var rawBytes = File.ReadAllBytes(pluginsTxt);
        Assert.True(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        var updatedText = utf8Bom.GetString(rawBytes.AsSpan(3));
        Assert.Equal("# Fallout 4 load order\r\n*Fallout4.esm\r\n# MCM.esp\r\n# mcm.esl\r\n*CoolMod.esp\r\n", updatedText);
    }

    [Fact]
    public void DisableInPluginsTxt_PreservesLfLineEndingsWithoutTrailingNewline()
    {
        using var temp = new TempDir();
        var pluginsTxt = Path.Combine(temp.Path, "plugins.txt");
        File.WriteAllText(pluginsTxt, "*Fallout4.esm\n*ModConfigurationMenu.esp", new UTF8Encoding(false));

        var result = LegacyMcmSuppression.DisableInPluginsTxt(pluginsTxt);

        Assert.True(result.Updated);
        Assert.Equal(new[] { "ModConfigurationMenu.esp" }, result.DisabledPlugins);
        Assert.Equal("*Fallout4.esm\n# ModConfigurationMenu.esp", Encoding.UTF8.GetString(File.ReadAllBytes(pluginsTxt)));
    }

    [Fact]
    public void DisableInPluginsTxt_SkipsPluginsInKeepList()
    {
        using var temp = new TempDir();
        var pluginsTxt = Path.Combine(temp.Path, "plugins.txt");
        File.WriteAllText(pluginsTxt, "*Fallout4.esm\n*MCM.esp\n*MCM.esl\n*CoolMod.esp\n");

        var result = LegacyMcmSuppression.DisableInPluginsTxt(pluginsTxt, keepPlugins: new[] { "mcm.esp" });

        Assert.True(result.Updated);
        Assert.False(result.ManagedExternally);
        Assert.Equal(new[] { "MCM.esl" }, result.DisabledPlugins);
        Assert.Equal("*Fallout4.esm\n*MCM.esp\n# MCM.esl\n*CoolMod.esp\n", Encoding.UTF8.GetString(File.ReadAllBytes(pluginsTxt)));
    }

    [Fact]
    public void DisableInPluginsTxt_DetectsMo2ProfileAndDoesNotModifyFile()
    {
        using var temp = new TempDir();
        var profileDir = Path.Combine(temp.Path, "profiles", "Default");
        Directory.CreateDirectory(profileDir);
        File.WriteAllText(Path.Combine(profileDir, "modlist.txt"), "+MCM\r\n");
        var pluginsTxt = Path.Combine(profileDir, "plugins.txt");
        const string original = "*Fallout4.esm\r\n*MCM.esp\r\n";
        File.WriteAllText(pluginsTxt, original);

        var result = LegacyMcmSuppression.DisableInPluginsTxt(pluginsTxt);

        Assert.False(result.Updated);
        Assert.True(result.ManagedExternally);
        Assert.Empty(result.DisabledPlugins);
        Assert.Contains("Mod Organizer 2", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, Encoding.UTF8.GetString(File.ReadAllBytes(pluginsTxt)));
    }

    [Fact]
    public void DisableInPluginsTxt_DetectsReadOnlyFileAndDoesNotModify()
    {
        using var temp = new TempDir();
        var pluginsTxt = Path.Combine(temp.Path, "plugins.txt");
        File.WriteAllText(pluginsTxt, "*Fallout4.esm\n*MCM.esp\n");
        File.SetAttributes(pluginsTxt, File.GetAttributes(pluginsTxt) | FileAttributes.ReadOnly);
        try
        {
            var result = LegacyMcmSuppression.DisableInPluginsTxt(pluginsTxt);

            Assert.False(result.Updated);
            Assert.True(result.ManagedExternally);
            Assert.Contains("read-only", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.SetAttributes(pluginsTxt, FileAttributes.Normal);
        }
    }

    private static void WriteSyntheticTes4Plugin(string path, IReadOnlyList<string> masters)
    {
        using var subrecords = new MemoryStream();
        // Minimal HEDR subrecord (12 bytes)
        WriteSubrecord(subrecords, "HEDR", new byte[12]);
        foreach (var master in masters)
        {
            var nameBytes = Encoding.UTF8.GetBytes(master + "\0");
            WriteSubrecord(subrecords, "MAST", nameBytes);
            WriteSubrecord(subrecords, "DATA", new byte[8]);
        }

        var payload = subrecords.ToArray();
        var header = new byte[24];
        Encoding.ASCII.GetBytes("TES4", header.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), (uint)payload.Length);

        using var file = File.Create(path);
        file.Write(header);
        file.Write(payload);
    }

    private static void WriteSubrecord(Stream stream, string signature, byte[] data)
    {
        Span<byte> prefix = stackalloc byte[6];
        Encoding.ASCII.GetBytes(signature, prefix[..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(prefix[4..6], (ushort)data.Length);
        stream.Write(prefix);
        stream.Write(data);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "LegacyMcmSuppressionTests_" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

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
