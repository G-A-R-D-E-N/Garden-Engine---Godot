using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.LoadOrder;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using Xunit;

namespace OpenCw.Ui.Tests;

public class ModCompatibilityUiTests
{
    private static ModEntry Entry(
        string name,
        bool enabled = true,
        ModCompatState compatState = ModCompatState.Normal,
        string compatReason = "",
        bool compatOverridden = false,
        ModKind kind = ModKind.Plugin) =>
        new(
            name,
            kind,
            enabled,
            "Data/" + name,
            Array.Empty<string>(),
            10,
            Mandatory: false,
            Missing: false,
            Error: "",
            CompatState: compatState,
            CompatReason: compatReason,
            CompatOverridden: compatOverridden);

    private sealed class OverridableModLibrary : IModLibrary
    {
        private readonly List<ModEntry> _entries;

        public OverridableModLibrary(IEnumerable<ModEntry> entries) => _entries = entries.ToList();

        public IReadOnlyList<ModEntry> Load() => _entries.ToList();

        public IReadOnlyList<ModProblem> Validate(IReadOnlyList<ModEntry> order) => Array.Empty<ModProblem>();

        public ServiceResult Apply(IReadOnlyList<ModEntry> order) => ServiceResult.Success();

        public ServiceResult ToggleCompatOverride(string fileName)
        {
            var idx = _entries.FindIndex(e => string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return ServiceResult.Fail("Mod not found.");
            var current = _entries[idx];
            var next = !current.CompatOverridden;
            _entries[idx] = current with { CompatOverridden = next };
            return ServiceResult.Success(next ? "Override enabled for " + fileName + "." : "Override cleared for " + fileName + ".");
        }
    }

    [Fact]
    public void ModManager_shows_auto_suppressed_tags_and_reasons_for_redundant_f4se_mods()
    {
        var library = new InMemoryModLibrary(new[]
        {
            Entry("Fallout4.esm", enabled: true, kind: ModKind.Master),
            Entry("Addictol.dll", enabled: false, ModCompatState.SuppressedRedundant, "Built-in crash & memory fixes supersede Addictol."),
            Entry("MCM.esp", enabled: false, ModCompatState.SuppressedRedundant, "Built-in Mod Configuration Menu supersedes MCM."),
            Entry("LooksMenu.esp", enabled: false, ModCompatState.SuppressedRedundant, "Built-in character appearance system supersedes LooksMenu."),
        });

        var model = new ModManagerModel(library);

        Assert.Equal("001 [x] Fallout4.esm", model.View.RowText(0));
        Assert.Equal("002 [ ] Addictol.dll (auto-suppressed)", model.View.RowText(1));
        Assert.Equal("003 [ ] MCM.esp (auto-suppressed)", model.View.RowText(2));
        Assert.Equal("004 [ ] LooksMenu.esp (auto-suppressed)", model.View.RowText(3));

        Assert.DoesNotContain("Compatibility:", model.Details(model.Order[0]));

        var addictolDetails = model.Details(model.Order[1]);
        Assert.Contains("Compatibility: Auto-suppressed (redundant)", addictolDetails);
        Assert.Contains("Compatibility note: Built-in crash & memory fixes supersede Addictol.", addictolDetails);

        var mcmDetails = model.Details(model.Order[2]);
        Assert.Contains("Compatibility: Auto-suppressed (redundant)", mcmDetails);
        Assert.Contains("Compatibility note: Built-in Mod Configuration Menu supersedes MCM.", mcmDetails);

        var looksDetails = model.Details(model.Order[3]);
        Assert.Contains("Compatibility: Auto-suppressed (redundant)", looksDetails);
        Assert.Contains("Compatibility note: Built-in character appearance system supersedes LooksMenu.", looksDetails);
    }

    [Fact]
    public void ModManager_shows_emulated_and_unsupported_dll_tags_keeping_unknown_dll_enabled()
    {
        var library = new InMemoryModLibrary(new[]
        {
            Entry("F4SE_Bridge.esp", enabled: true, ModCompatState.EmulatedBuiltIn, "Handled by Garden Engine built-in F4SE shim."),
            Entry("UnknownCustomExt.dll", enabled: true, ModCompatState.UnsupportedDll, "Unknown native F4SE DLL; kept enabled with warning."),
        });

        var model = new ModManagerModel(library);

        Assert.Equal("001 [x] F4SE_Bridge.esp (emulated)", model.View.RowText(0));
        Assert.Equal("002 [x] UnknownCustomExt.dll (unsupported F4SE DLL)", model.View.RowText(1));
        Assert.True(model.Order[1].Enabled);

        var emulatedDetails = model.Details(model.Order[0]);
        Assert.Contains("Compatibility: Emulated (built-in)", emulatedDetails);
        Assert.Contains("Compatibility note: Handled by Garden Engine built-in F4SE shim.", emulatedDetails);

        var dllDetails = model.Details(model.Order[1]);
        Assert.Contains("Compatibility: Unsupported F4SE DLL", dllDetails);
        Assert.Contains("Compatibility note: Unknown native F4SE DLL; kept enabled with warning.", dllDetails);
    }

    [Fact]
    public void ModManager_override_tag_and_library_override_toggle_work()
    {
        var defaultLib = new InMemoryModLibrary(new[]
        {
            Entry("Addictol.dll", enabled: false, ModCompatState.SuppressedRedundant, "Redundant fix."),
        });
        var defaultModel = new ModManagerModel(defaultLib);
        Assert.False(defaultModel.ToggleCompatOverrideSelected());
        Assert.Equal("Overrides not supported.", defaultModel.Status);

        var overridable = new OverridableModLibrary(new[]
        {
            Entry("Addictol.dll", enabled: false, ModCompatState.SuppressedRedundant, "Redundant fix."),
        });
        var model = new ModManagerModel(overridable);

        Assert.True(model.ToggleCompatOverrideSelected());
        Assert.Equal("001 [ ] Addictol.dll (auto-suppressed) (override)", model.View.RowText(0));
        Assert.Contains("Compatibility: Auto-suppressed (redundant) (override)", model.Details(model.Order[0]));
        Assert.Equal("Override enabled for Addictol.dll.", model.Status);
    }

    [Fact]
    public void LoadOrder_renders_suppressed_rows_with_muted_tone_and_distinguishes_header_counts()
    {
        var paths = new[]
        {
            "C:/Games/Fallout 4/Data/Fallout4.esm",
            "C:/Games/Fallout 4/Data/MCM.esp",
            "C:/Games/Fallout 4/Data/MyMod.esp",
        };
        var suppressed = new[]
        {
            "MCM.esp: Built-in MCM active",
            "LooksMenu.esp: Built-in LooksMenu active",
        };
        var skipped = new[]
        {
            "Broken.esp: master Missing.esm is not loaded",
        };

        var rows = LoadOrderRows.Build(paths, skipped, eslFlags: null, suppressed: suppressed);

        Assert.Equal(
            new[]
            {
                "00  Fallout4.esm",
                "01  MyMod.esp",
                "--  MCM.esp (auto-suppressed)",
                "--  LooksMenu.esp (auto-suppressed)",
                "--  Broken.esp (skipped)",
            },
            rows.Select(r => r.Text));

        Assert.Equal(new int?[] { 0, 1, null, null, null }, rows.Select(r => r.Index));
        Assert.Equal(new[] { false, false, true, true, false }, rows.Select(r => r.Suppressed));

        var controller = new LoadOrderController(rows);
        Assert.Equal("2 plugins, 2 auto-suppressed, 1 skipped", controller.Header);

        // Select MCM.esp (auto-suppressed) -> LineTone.Muted
        Assert.True(controller.Handle(MenuInputAction.Down));
        Assert.True(controller.Handle(MenuInputAction.Down));
        var mcmLast = controller.DetailLines[^1];
        Assert.Equal("Built-in MCM active", mcmLast.Text);
        Assert.Equal(LineTone.Muted, mcmLast.Tone);

        // Select Broken.esp (skipped) -> LineTone.Bad
        Assert.True(controller.Handle(MenuInputAction.Down));
        Assert.True(controller.Handle(MenuInputAction.Down));
        var brokenLast = controller.DetailLines[^1];
        Assert.Equal("master Missing.esm is not loaded", brokenLast.Text);
        Assert.Equal(LineTone.Bad, brokenLast.Tone);
    }

    [Fact]
    public void LoadOrder_header_formats_loaded_and_suppressed_without_skipped()
    {
        var rows = LoadOrderRows.Build(
            new[] { "C:/Data/Fallout4.esm" },
            Array.Empty<string>(),
            suppressed: new[] { "Addictol.esp: Built-in crash fix active" });

        var controller = new LoadOrderController(rows);

        Assert.Equal("1 plugin, 1 auto-suppressed", controller.Header);
    }
}
