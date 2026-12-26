using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Mods;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class F4seWave4UiTests
{
    [Fact]
    public void RawMouseInputPolicy_ScalesAndClampsVerticalRatio()
    {
        var policy = new RawMouseInputPolicy();
        Assert.True(policy.Enabled);
        Assert.Equal(1.0f, policy.VerticalSensitivityScale);

        policy.VerticalSensitivityScale = 1.5f;
        var (x, y) = policy.ScaleDelta(10f, 8f);
        Assert.Equal(10f, x);
        Assert.Equal(12f, y);

        policy.VerticalSensitivityScale = 99f;
        Assert.Equal(RawMouseInputPolicy.MaxXyRatio, policy.VerticalSensitivityScale);

        policy.VerticalSensitivityScale = -3f;
        Assert.Equal(RawMouseInputPolicy.MinXyRatio, policy.VerticalSensitivityScale);

        policy.VerticalSensitivityScale = float.NaN;
        Assert.Equal(RawMouseInputPolicy.DefaultXyRatio, policy.VerticalSensitivityScale);

        var (nx, ny) = policy.ScaleDelta(float.NaN, float.PositiveInfinity);
        Assert.Equal(0f, nx);
        Assert.Equal(0f, ny);
    }

    [Fact]
    public void CustomNameRegistry_SetsResolvesClearsAndSnapshots()
    {
        var reg = new CustomNameRegistry();
        Assert.True(reg.SetName("0001d162:Fallout4.esm", "  Dogmeat Mk II  "));
        Assert.Equal("Dogmeat Mk II", reg.GetName("0001D162:fallout4.esm"));
        Assert.Equal("Dogmeat Mk II", reg.ResolveName("0001d162:Fallout4.esm", "Dogmeat"));
        Assert.Equal("Preston Garvey", reg.ResolveName("0001a4d7:Fallout4.esm", "Preston Garvey"));

        var snap = reg.ExportSnapshot();
        Assert.Single(snap);

        Assert.True(reg.ClearName("0001d162:Fallout4.esm"));
        Assert.Null(reg.GetName("0001d162:Fallout4.esm"));
        Assert.Equal("Dogmeat", reg.ResolveName("0001d162:Fallout4.esm", "Dogmeat"));

        reg.ImportSnapshot(snap);
        Assert.Equal("Dogmeat Mk II", reg.GetName("0001d162:Fallout4.esm"));

        Assert.False(reg.SetName("0001d162:Fallout4.esm", "   "));
    }

    [Fact]
    public void GameConsoleHost_RenameSetNameAndClearName_UpdateCustomNameRegistry()
    {
        CustomNameRegistry.Current.ClearAll();
        try
        {
            var host = new GameConsoleHost(new InMemoryConsoleHost(), new StubConsoleWorld());
            var target = new ConsoleTarget("0001d162:Fallout4.esm", "Dogmeat");

            var r1 = host.Execute("rename \"Good Boy\"", target);
            Assert.All(r1.Lines, l => Assert.NotEqual(ConsoleSeverity.Error, l.Severity));
            Assert.Equal("Good Boy", CustomNameRegistry.Current.GetName(target.Id));

            var r2 = host.Execute("setname Sanctuary Scout", target);
            Assert.All(r2.Lines, l => Assert.NotEqual(ConsoleSeverity.Error, l.Severity));
            Assert.Equal("Sanctuary Scout", CustomNameRegistry.Current.GetName(target.Id));

            var r3 = host.Execute("clearname", target);
            Assert.All(r3.Lines, l => Assert.NotEqual(ConsoleSeverity.Error, l.Severity));
            Assert.Null(CustomNameRegistry.Current.GetName(target.Id));
        }
        finally
        {
            CustomNameRegistry.Current.ClearAll();
        }
    }

    [Fact]
    public void Wave4Settings_AreRegisteredAndMappedInSettingsEffects()
    {
        var ids = DefaultSettingDefs.All.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(RawMouseInputPolicy.RawInputSettingId, ids);
        Assert.Contains(RawMouseInputPolicy.XyRatioSettingId, ids);

        Assert.NotEmpty(SettingsEffects.Map(RawMouseInputPolicy.RawInputSettingId, SettingValue.Toggle(true)));
        Assert.NotEmpty(SettingsEffects.Map(RawMouseInputPolicy.XyRatioSettingId, SettingValue.Slider(1.25)));
    }

    [Fact]
    public void ModCatalog_IncludesWave4EmulatedRules()
    {
        var catalogPath = FindCatalogPath();
        var catalog = catalogPath is not null
            ? ModCompatibilityCatalog.LoadFromFile(catalogPath)
            : ModCompatibilityCatalog.BuiltIn();

        foreach (var id in new[] { "raw-input", "rename-anything", "quickloot-re", "fallui-inventory" })
        {
            var rule = catalog.Rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(rule);
            Assert.Equal(ModCompatibilityAction.EmulateBuiltIn, rule!.Action);
        }
    }

    [Fact]
    public void EngineModsRegistry_IncludesWave4F4seEntriesAndBindsLivePolicy()
    {
        RawMouseInputPolicy.Current.ResetDefaults();
        try
        {
            var registry = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
            {
                IncludeSharedExtensions = false,
            });
            var rawEntry = registry.Entries.FirstOrDefault(e => e.Id == F4seNativeModsProvider.RawInputEntryId);
            var renameEntry = registry.Entries.FirstOrDefault(e => e.Id == F4seNativeModsProvider.RenameAnythingEntryId);

            Assert.NotNull(rawEntry);
            Assert.NotNull(renameEntry);
            Assert.Equal(EngineModCategory.F4se, rawEntry!.Category);

            var ratioSetting = rawEntry.Settings.First(s => s.Id == RawMouseInputPolicy.XyRatioSettingId);
            ratioSetting.SetValue(EngineModValue.FromNumber(1.35));
            Assert.Equal(1.35f, RawMouseInputPolicy.Current.VerticalSensitivityScale, precision: 2);
        }
        finally
        {
            RawMouseInputPolicy.Current.ResetDefaults();
        }
    }

    private static string? FindCatalogPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "data", "mod_compat_catalog.json");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private sealed class StubConsoleWorld : IConsoleWorld
    {
        public IEngineServices? Services => null;
        public string PlayerKey => "00000014:Fallout4.esm";
        public IRecordReader? Records => null;
        public string? Resolve(string name) => name;
        public string Describe(string key) => key;
        public bool MoveTo(string mover, string target) => false;
        public (bool Applied, string Message) CenterOnCell(string cell) => (false, "");
        public (bool Applied, string Message) CenterOnExterior(string worldspace, int x, int y) => (false, "");
        public (bool Applied, string Message) ToggleGodMode() => (false, "");
        public (bool Applied, string Message) ToggleNoClip() => (false, "");
        public bool IsLockable(string key) => false;
        public ConsoleTarget? Pick(double x, double y) => null;
        public double? ClockGlobal(string editorId) => null;
        public bool? SetClockGlobal(string editorId, double value) => null;
        public IReadOnlyList<string> HostileActors() => [];
        public IReadOnlyList<(string Label, string Key)> QuestTargets() => [];
        public bool SetPosition(string key, int axis, double value) => false;
        public double? Heading(string key) => null;
        public bool SetHeading(string key, double degrees) => false;
        public (bool Applied, string Message) SetWeather(string key, bool instant) => (false, "");
        public (bool Applied, string Message) ToggleImmortal() => (false, "");
        public (bool Applied, string Message) ToggleFreeCamera() => (false, "");
        public (bool Applied, string Message) ToggleHud() => (false, "");
        public (bool Applied, string Message) SetFieldOfView(double degrees) => (false, "");
    }
}
