using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus.Natives.Mcm;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmIniStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _userRoot;
    private readonly string _defaultRoot;

    public McmIniStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mcm_ini_tests_{Guid.NewGuid():N}");
        _userRoot = Path.Combine(_tempRoot, "User");
        _defaultRoot = Path.Combine(_tempRoot, "Data");
        Directory.CreateDirectory(_userRoot);
        Directory.CreateDirectory(_defaultRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void LayersDefaultIniWithUserOverrides_AndWritesUtf8NoBom()
    {
        var defaultIniDir = Path.Combine(_defaultRoot, "MCM", "Config", "MyMod");
        Directory.CreateDirectory(defaultIniDir);
        File.WriteAllText(
            Path.Combine(defaultIniDir, "settings.ini"),
            "[General]\nbEnabled=1\niCount=10\nfScale=1.5\nsLabel=DefaultLabel\n");

        var store = new McmIniStore(_userRoot, _defaultRoot);

        Assert.True(store.GetBool("MyMod", "bEnabled:General"));
        Assert.Equal(10, store.GetInt("MyMod", "iCount:General"));
        Assert.Equal(1.5f, store.GetFloat("MyMod", "fScale:General"), precision: 4);
        Assert.Equal("DefaultLabel", store.GetString("MyMod", "sLabel:General"));

        var events = new List<(string Mod, string Id, string Val)>();
        store.SettingChanged += (m, id, v) => events.Add((m, id, v));

        store.SetInt("MyMod", "iCount:General", 42);
        store.SetBool("MyMod", "bEnabled:General", false);
        store.SetFloat("MyMod", "fScale:General", 2.25f);
        store.SetString("MyMod", "sLabel:General", "Custom");

        Assert.Equal(4, events.Count);
        Assert.Equal(("MyMod", "iCount:General", "42"), events[0]);

        // Verify file has no UTF-8 BOM
        var userIni = store.GetUserIniPath("MyMod");
        Assert.True(File.Exists(userIni));
        var rawBytes = File.ReadAllBytes(userIni);
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        // Reload in a fresh store instance to verify persistence
        var reloaded = new McmIniStore(_userRoot, _defaultRoot);
        Assert.False(reloaded.GetBool("MyMod", "bEnabled:General"));
        Assert.Equal(42, reloaded.GetInt("MyMod", "iCount:General"));
        Assert.Equal(2.25f, reloaded.GetFloat("MyMod", "fScale:General"), precision: 4);
        Assert.Equal("Custom", reloaded.GetString("MyMod", "sLabel:General"));
    }

    [Fact]
    public void ResetSetting_AndResetMod_RevertToDefaults()
    {
        var defaultIniDir = Path.Combine(_defaultRoot, "MCM", "Config", "MyMod");
        Directory.CreateDirectory(defaultIniDir);
        File.WriteAllText(
            Path.Combine(defaultIniDir, "settings.ini"),
            "[Main]\nbFlag=1\niLevel=5\n");

        var store = new McmIniStore(_userRoot, _defaultRoot);
        store.SetBool("MyMod", "bFlag:Main", false);
        store.SetInt("MyMod", "iLevel:Main", 99);

        store.ResetSetting("MyMod", "bFlag:Main");
        Assert.True(store.GetBool("MyMod", "bFlag:Main"));
        Assert.Equal(99, store.GetInt("MyMod", "iLevel:Main"));

        store.ResetMod("MyMod");
        Assert.Equal(5, store.GetInt("MyMod", "iLevel:Main"));
        Assert.False(File.Exists(store.GetUserIniPath("MyMod")));
    }

    [Fact]
    public void Keybinds_PersistAndReloadViaKeybindsJson()
    {
        var store = new McmIniStore(_userRoot);
        store.SetKeybind("TacticalReload", "QuickReload", 42);
        store.SetKeybind("OtherMod", "ToggleHud", 71);

        Assert.Equal(42, store.GetKeybind("TacticalReload", "QuickReload"));
        Assert.True(File.Exists(store.KeybindsFilePath));

        var rawBytes = File.ReadAllBytes(store.KeybindsFilePath);
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        var reloaded = new McmIniStore(_userRoot);
        Assert.Equal(42, reloaded.GetKeybind("TacticalReload", "QuickReload"));
        Assert.Equal(71, reloaded.GetKeybind("OtherMod", "ToggleHud"));

        reloaded.SetKeybind("TacticalReload", "QuickReload", 0);
        Assert.Equal(0, reloaded.GetKeybind("TacticalReload", "QuickReload"));
    }

    [Fact]
    public void SettingCurrent_WiresPapyrusNativeBackend()
    {
        var previousStore = McmIniStore.Current;
        var previousBackend = McmPapyrusNatives.CurrentBackend;
        try
        {
            var store = new McmIniStore(_userRoot);
            McmIniStore.Current = store;

            Assert.Same(store, McmPapyrusNatives.CurrentBackend);
            McmPapyrusNatives.CurrentBackend.SetModSettingInt("BridgeMod", "iVal:Main", 77);
            Assert.Equal(77, store.GetInt("BridgeMod", "iVal:Main"));
        }
        finally
        {
            McmIniStore.Current = previousStore;
            McmPapyrusNatives.CurrentBackend = previousBackend;
        }
    }
}
