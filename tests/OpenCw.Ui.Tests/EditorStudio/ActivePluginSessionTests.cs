using System;
using System.IO;
using OpenCommonwealth.Editor.Studio;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Editor.Tests;

public sealed class ActivePluginSessionTests : IDisposable
{
    private readonly string _tempDir;

    public ActivePluginSessionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"garden-studio-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Theory]
    [InlineData("Fallout4.esm", true)]
    [InlineData("fallout4.esm", true)]
    [InlineData("DLCRobot.esm", true)]
    [InlineData("DLCworkshop01.esm", true)]
    [InlineData("DLCCoast.esm", true)]
    [InlineData("DLCworkshop02.esm", true)]
    [InlineData("DLCworkshop03.esm", true)]
    [InlineData("DLCNukaWorld.esm", true)]
    [InlineData("ccBGSFO4044-HellfirePowerArmor.esl", true)]
    [InlineData("ccBGSSSE001-Fish.esm", true)]
    [InlineData("MyMod.esp", false)]
    [InlineData("MyLightPatch.esl", false)]
    [InlineData("OpenCommonwealth.esp", false)]
    [InlineData("ccNotAPlugin.esp", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsProtectedPlugin_ClassifiesOfficialAndCreationClub(string? fileName, bool expected)
    {
        Assert.Equal(expected, ActivePluginSession.IsProtectedPlugin(fileName));
    }

    [Fact]
    public void SetActivePlugin_RefusesProtectedMaster()
    {
        var session = new ActivePluginSession();
        session.SetEnvironment(_tempDir);

        Assert.Throws<ProtectedPluginException>(() => session.SetActivePlugin("Fallout4.esm"));
        Assert.Throws<ProtectedPluginException>(() => session.SetActivePlugin("ccTest.esl"));
        Assert.False(session.HasActivePlugin);
    }

    [Theory]
    [InlineData("../escape.esp")]
    [InlineData("sub/plugin.esp")]
    [InlineData("sub\\plugin.esp")]
    [InlineData("bad.esm")]
    [InlineData("bad.txt")]
    [InlineData("Fallout4.esm")]
    [InlineData("ccTest.esl")]
    [InlineData("")]
    public void IsValidNewPluginFileName_RejectsUnsafeAndProtectedNames(string fileName)
    {
        Assert.False(ActivePluginSession.IsValidNewPluginFileName(fileName, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void CreateNewPlugin_CreatesEspAndEslAtomicallyAndSetsActive()
    {
        var session = new ActivePluginSession();
        session.SetEnvironment(_tempDir, trustedNewPluginFolder: _tempDir, profileName: "TestProfile");

        var espResult = session.CreateNewPlugin("GardenTest.esp", author: "Nomad", description: "Test ESP");
        Assert.True(espResult.Ok, espResult.Message);
        Assert.Equal("GardenTest.esp", session.ActivePluginName);
        Assert.False(session.IsActiveLight);
        Assert.True(File.Exists(espResult.PluginPath!));
        Assert.NotNull(session.ActiveLastWriteTimeUtc);

        using (var readBack = PluginFile.Read(espResult.PluginPath!))
            Assert.Empty(readBack.Masters);

        var eslResult = session.CreateNewPlugin("GardenLight.esl", author: "Nomad", description: "Test ESL");
        Assert.True(eslResult.Ok, eslResult.Message);
        Assert.Equal("GardenLight.esl", session.ActivePluginName);
        Assert.True(session.IsActiveLight);
        Assert.True(File.Exists(eslResult.PluginPath!));
    }

    [Fact]
    public void CreateNewPlugin_RejectsPathOutsideTrustedFolder()
    {
        var trusted = Path.Combine(_tempDir, "trusted");
        var outside = Path.Combine(_tempDir, "outside");
        Directory.CreateDirectory(trusted);
        Directory.CreateDirectory(outside);

        var session = new ActivePluginSession();
        session.SetEnvironment(_tempDir, trustedNewPluginFolder: trusted);

        var result = session.CreateNewPlugin("Sneaky.esp", targetFolder: outside);
        Assert.Equal(StudioSaveStatus.RefusedInvalidPath, result.Status);
        Assert.False(File.Exists(Path.Combine(outside, "Sneaky.esp")));
    }

    [Fact]
    public void SaveActivePlugin_RefusesWhenExternallyModified()
    {
        var session = new ActivePluginSession();
        session.SetEnvironment(_tempDir, trustedNewPluginFolder: _tempDir);
        var created = session.CreateNewPlugin("GuardTest.esp");
        Assert.True(created.Ok, created.Message);

        var pluginPath = created.PluginPath!;
        // Simulate another tool modifying the file on disk after load.
        File.SetLastWriteTimeUtc(pluginPath, session.ActiveLastWriteTimeUtc!.Value.AddSeconds(5));

        Assert.True(session.HasExternalModification(out _));
        Assert.Throws<ExternalModificationException>(() => session.EnsureNotExternallyModified());

        using var updated = PluginFile.Read(pluginPath);
        updated.SetDescription("Should not overwrite");
        var saveResult = session.SaveActivePlugin(updated);
        Assert.Equal(StudioSaveStatus.RefusedExternalModification, saveResult.Status);
    }

    [Fact]
    public void SaveActivePlugin_UpdatesWriteTimeAndPersistsAtomically()
    {
        var session = new ActivePluginSession();
        session.SetEnvironment(_tempDir, trustedNewPluginFolder: _tempDir);
        var created = session.CreateNewPlugin("AtomicTest.esp");
        Assert.True(created.Ok, created.Message);

        var saveResult = session.SaveActivePlugin(plugin =>
        {
            plugin.SetAuthor("StudioAuthor");
            plugin.SetDescription("Updated atomically");
        });

        Assert.True(saveResult.Ok, saveResult.Message);
        Assert.False(session.HasExternalModification(out _));
        Assert.Empty(Directory.EnumerateFiles(_tempDir, "*.tmp"));
    }
}
