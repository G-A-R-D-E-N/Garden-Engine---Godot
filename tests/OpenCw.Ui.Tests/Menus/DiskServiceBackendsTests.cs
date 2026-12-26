using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class DiskServiceBackendsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "opencw-disk-mods-" + Guid.NewGuid().ToString("N"));

    public DiskServiceBackendsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { System.Diagnostics.Trace.TraceWarning("DiskServiceBackendsTests temp cleanup skipped"); }
    }

    private static void WritePlugin(
        string path,
        bool isMaster = false,
        bool isLight = false,
        int recordCount = 15,
        string author = "Author",
        string description = "Desc",
        params string[] masters)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var payload = new MemoryStream();

        void Sub(string tag, byte[] data)
        {
            payload.Write(Encoding.ASCII.GetBytes(tag));
            Span<byte> len = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(len, (ushort)data.Length);
            payload.Write(len);
            payload.Write(data);
        }

        var hedr = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(hedr.AsSpan(0, 4), 1.0f);
        BinaryPrimitives.WriteInt32LittleEndian(hedr.AsSpan(4, 4), recordCount);
        Sub("HEDR", hedr);
        Sub("CNAM", Encoding.UTF8.GetBytes(author + "\0"));
        Sub("SNAM", Encoding.UTF8.GetBytes(description + "\0"));
        foreach (var m in masters) Sub("MAST", Encoding.UTF8.GetBytes(m + "\0"));

        var body = payload.ToArray();
        var header = new byte[24];
        Encoding.ASCII.GetBytes("TES4", header.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), (uint)body.Length);
        uint flags = (isMaster ? 0x0000_0001u : 0u) | (isLight ? 0x0000_0200u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), flags);

        using var fs = File.Create(path);
        fs.Write(header);
        fs.Write(body);
    }

    [Fact]
    public void DiskModLibrary_loads_validates_applies_and_toggles_compat_override()
    {
        var dataDir = Path.Combine(_root, "Data");
        WritePlugin(Path.Combine(dataDir, "Fallout4.esm"), isMaster: true, recordCount: 500, author: "BGS");
        WritePlugin(Path.Combine(dataDir, "MyMod.esp"), isLight: true, recordCount: 25, author: "Nomad", description: "Adds gear", masters: "Fallout4.esm");

        var pluginsTxt = Path.Combine(_root, "plugins.txt");
        File.WriteAllText(pluginsTxt, "*MyMod.esp\n");
        var overridesPath = Path.Combine(_root, "overrides.json");

        var source = new DiskModSource(dataDir, [dataDir], pluginsTxt, overridesPath, Path.Combine(_root, "profiles.json"), Path.Combine(_root, "Converted"));
        var backends = DiskServiceBackends.Create(source);

        var model = new ModManagerModel(backends.Mods);
        Assert.Equal(2, model.Order.Count);
        Assert.Equal("Fallout4.esm", model.Order[0].FileName);
        Assert.True(model.Order[0].Mandatory);
        Assert.Equal("MyMod.esp", model.Order[1].FileName);
        Assert.Equal(ModKind.Light, model.Order[1].Kind);
        Assert.Equal(25, model.Order[1].RecordCount);
        Assert.Single(model.Order[1].Masters, "Fallout4.esm");

        // Disable MyMod.esp and apply -> persists to plugins.txt
        Assert.True(model.Focus("MyMod.esp"));
        Assert.True(model.ToggleSelected());
        Assert.True(model.Apply());

        var saved = PluginListFile.ReadPluginsTxt(pluginsTxt);
        Assert.Single(saved);
        Assert.Equal("MyMod.esp", saved[0].Name);
        Assert.False(saved[0].Active);

        // Toggle compatibility override via SwitchView action -> persists to overrides.json
        Assert.True(model.Focus("MyMod.esp"));
        Assert.True(model.View.Handle(MenuInputAction.SwitchView));
        Assert.True(File.Exists(overridesPath));
        Assert.True(model.Order.Single(e => e.FileName == "MyMod.esp").CompatOverridden);
    }

    [Fact]
    public void DiskContentLibrary_reads_author_description_and_associated_ba2_sizes()
    {
        var dataDir = Path.Combine(_root, "Data");
        WritePlugin(Path.Combine(dataDir, "Fallout4.esm"), isMaster: true);
        WritePlugin(Path.Combine(dataDir, "ccBGSFO4001.esl"), isLight: true, author: "Creation Club", description: "CC pack", masters: "Fallout4.esm");
        File.WriteAllBytes(Path.Combine(dataDir, "ccBGSFO4001 - Main.ba2"), new byte[1024]);

        var source = new DiskModSource(dataDir, [dataDir], Path.Combine(_root, "plugins.txt"), Path.Combine(_root, "ov.json"), Path.Combine(_root, "prof.json"), Path.Combine(_root, "out"));
        var backends = DiskServiceBackends.Create(source);

        var items = backends.Content.Load();
        var cc = items.Single(i => i.FileName == "ccBGSFO4001.esl");
        Assert.Equal(ContentType.CreationClub, cc.Type);
        Assert.Equal("Creation Club", cc.Author);
        Assert.Equal("CC pack", cc.Description);
        Assert.Equal(2, cc.Files.Count);
        Assert.True(cc.AssociatedBytes > 1024);
    }

    [Fact]
    public void DiskProfileStore_and_DiskSetupSteps_work_end_to_end()
    {
        var profilesPath = Path.Combine(_root, "profiles.json");
        var store = new DiskProfileStore(profilesPath);
        var created = store.Create("Hardcore Run");
        Assert.True(created.Ok);
        Assert.True(store.Choose(created.Profile!.Id).Ok);

        // Reload from disk and verify persistence
        var reloaded = new DiskProfileStore(profilesPath);
        Assert.Equal(created.Profile.Id, reloaded.ActiveId);
        Assert.Contains(reloaded.List(), p => p.Name == "Hardcore Run");

        // Setup steps verify Fallout4.esm and converted output
        var dataDir = Path.Combine(_root, "Data");
        WritePlugin(Path.Combine(dataDir, "Fallout4.esm"), isMaster: true);
        var outDir = Path.Combine(_root, "Converted");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "source.json"), "{}");

        var source = new DiskModSource(dataDir, [dataDir], Path.Combine(_root, "plugins.txt"), Path.Combine(_root, "ov.json"), profilesPath, outDir);
        var setup = new DiskSetupSteps(source);
        Assert.True(setup.IsComplete);
        Assert.True(setup.Validate(DiskSetupSteps.DataStep, dataDir).Ok);
        var run = setup.Start(DiskSetupSteps.VerifyStep, string.Empty);
        Assert.NotNull(run);
        while (run!.Advance()) { }
        Assert.True(run.Finished);
        Assert.Contains(run.Results, r => r.Item == "Fallout4.esm" && r.State == SetupItemState.Written);
    }
}
