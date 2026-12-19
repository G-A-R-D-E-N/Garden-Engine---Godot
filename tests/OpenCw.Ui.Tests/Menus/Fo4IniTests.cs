using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Hud;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class Fo4IniDocumentTests
{
    private const string Sample = "; header comment\r\n[Display]\r\nfFOV=75\r\nbBorderless=1\r\n\r\n[Interface]\r\niHUDColorR=200\r\niHUDColorG=100\r\niHUDColorB=50\r\n";

    [Fact]
    public void Parse_is_case_insensitive_for_section_and_key()
    {
        var doc = Fo4IniDocument.Parse(Sample);
        Assert.True(doc.TryGetInt("display", "FFOV", out var fov));
        Assert.Equal(75, fov);
        Assert.True(doc.TryGetInt("INTERFACE", "ihudcolorr", out var r));
        Assert.Equal(200, r);
        Assert.True(doc.Contains("Display", "fFOV"));
        Assert.False(doc.Contains("Display", "missing"));
    }

    [Fact]
    public void Typed_getters_parse_int_float_bool_string()
    {
        var doc = Fo4IniDocument.Parse("[Audio]\nfMasterVolume=0.75\nbMute=0\n[Display]\niVSync=1\nsName=  hello world  \n");
        Assert.True(doc.TryGetDouble("Audio", "fMasterVolume", out var volume));
        Assert.Equal(0.75, volume, 9);
        Assert.True(doc.TryGetFloat("Audio", "fMasterVolume", out var floatVolume));
        Assert.Equal(0.75f, floatVolume, 4);
        Assert.True(doc.TryGetBool("Audio", "bMute", out var mute));
        Assert.False(mute);
        Assert.True(doc.TryGetBool("Display", "iVSync", out var vsync));
        Assert.True(vsync);
        Assert.True(doc.TryGetString("Display", "sName", out var name));
        Assert.Equal("hello world", name);
        Assert.Equal(0.75, doc.GetDouble("Audio", "fMasterVolume", -1), 9);
        Assert.Equal("fallback", doc.GetString("Display", "nope", "fallback"));
        Assert.Equal(7, doc.GetInt("Display", "nope", 7));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("true", true)]
    [InlineData("FALSE", false)]
    [InlineData("yes", true)]
    [InlineData("Off", false)]
    [InlineData("on", true)]
    [InlineData("no", false)]
    public void Bool_parser_accepts_common_ini_forms(string raw, bool expected)
    {
        var doc = Fo4IniDocument.Parse("[S]\nk=" + raw + "\n");
        Assert.True(doc.TryGetBool("S", "k", out var value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Typed_getters_fail_cleanly_on_malformed_values()
    {
        var doc = Fo4IniDocument.Parse("[S]\nbadInt=abc\nbadFloat=1.2.3\nbadBool=maybe\nempty=\n");
        Assert.False(doc.TryGetInt("S", "badInt", out _));
        Assert.False(doc.TryGetFloat("S", "badFloat", out _));
        Assert.False(doc.TryGetBool("S", "badBool", out _));
        Assert.False(doc.TryGetInt("S", "empty", out _));
        Assert.True(doc.TryGetString("S", "badInt", out var raw));
        Assert.Equal("abc", raw);
    }

    [Fact]
    public void Malformed_lines_are_preserved_but_not_indexed()
    {
        var text = "no section key=1\r\n[Display\r\n=orphan\r\n[Display]\r\nno_equals\r\n=fov\r\nfFOV=80\r\n[Broken\r\nkey=2\r\n";
        var doc = Fo4IniDocument.Parse(text);
        Assert.True(doc.TryGetInt("Display", "fFOV", out var fov));
        Assert.Equal(80, fov);
        Assert.False(doc.TryGetInt("Display", "key", out _));
        Assert.Contains("[Broken", doc.Format());
        Assert.Contains("no_equals", doc.Format());
        Assert.Contains("=orphan", doc.Format());
    }

    [Fact]
    public void Format_preserves_comments_blanks_and_order_on_round_trip()
    {
        var doc = Fo4IniDocument.Parse(Sample);
        var formatted = doc.Format();
        Assert.Contains("; header comment", formatted);
        Assert.Contains("[Display]", formatted);
        Assert.Contains("[Interface]", formatted);
        Assert.True(formatted.IndexOf("[Display]", StringComparison.Ordinal) < formatted.IndexOf("[Interface]", StringComparison.Ordinal));
        var reparsed = Fo4IniDocument.Parse(formatted);
        Assert.Equal(doc.Sections, reparsed.Sections);
        Assert.Equal(doc.Format(), reparsed.Format());
    }

    [Fact]
    public void Set_existing_key_replaces_in_place_and_preserves_surroundings()
    {
        var doc = Fo4IniDocument.Parse(Sample);
        doc.Set("interface", "IHUDCOLORG", 42);
        Assert.True(doc.TryGetInt("Interface", "iHUDColorG", out var g));
        Assert.Equal(42, g);
        Assert.Contains("; header comment", doc.Format());
        var lines = doc.Format().Split(new[] { "\r\n" }, StringSplitOptions.None);
        Assert.Contains("iHUDColorG=42", lines);
        Assert.Single(lines.Where(l => l.StartsWith("iHUDColorG", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Set_typed_values_round_trip_through_format_and_parse()
    {
        var doc = Fo4IniDocument.Empty;
        doc.Set("Display", "fFOV", 90.5);
        doc.Set("Display", "iVSync", true);
        doc.Set("Audio", "fMasterVolume", 0.25f);
        doc.Set("General", "sName", "test");
        var reparsed = Fo4IniDocument.Parse(doc.Format());
        Assert.True(reparsed.TryGetDouble("Display", "fFOV", out var fov));
        Assert.Equal(90.5, fov, 9);
        Assert.True(reparsed.TryGetBool("Display", "iVSync", out var vsync));
        Assert.True(vsync);
        Assert.True(reparsed.TryGetFloat("Audio", "fMasterVolume", out var volume));
        Assert.Equal(0.25f, volume, 4);
        Assert.Equal("test", reparsed.GetString("General", "sName", ""));
    }

    [Fact]
    public void Set_new_key_appends_inside_existing_section_else_creates_it()
    {
        var doc = Fo4IniDocument.Parse("[Display]\nfFOV=75\n[Audio]\nfMasterVolume=1\n");
        doc.Set("Display", "iVSync", 1);
        doc.Set("Interface", "iHUDColorR", 10);
        var formatted = doc.Format();
        Assert.True(formatted.IndexOf("iVSync=1", StringComparison.Ordinal) < formatted.IndexOf("[Audio]", StringComparison.Ordinal));
        Assert.Contains("[Interface]", formatted);
        Assert.Contains("iHUDColorR=10", formatted);
    }

    [Fact]
    public void Duplicate_keys_last_value_wins_and_set_collapses_value_in_place()
    {
        var doc = Fo4IniDocument.Parse("[S]\nk=1\nk=2\n");
        Assert.True(doc.TryGetInt("S", "k", out var value));
        Assert.Equal(2, value);
        doc.Set("S", "k", 3);
        Assert.True(doc.TryGetInt("S", "k", out var after));
        Assert.Equal(3, after);
        Assert.Single(doc.Format().Split("\r\n").Where(l => l.StartsWith("k=", StringComparison.Ordinal)));
    }

    [Fact]
    public void Remove_deletes_all_occurrences_of_a_key()
    {
        var doc = Fo4IniDocument.Parse("[S]\nk=1\nother=2\nk=3\n");
        Assert.True(doc.Remove("s", "K"));
        Assert.False(doc.Contains("S", "k"));
        Assert.True(doc.Contains("S", "other"));
        Assert.False(doc.Remove("S", "k"));
    }

    [Fact]
    public void Empty_and_null_input_parse_to_empty_document()
    {
        Assert.Empty(Fo4IniDocument.Parse(null).Sections);
        Assert.Empty(Fo4IniDocument.Parse("").Sections);
        Assert.Equal("", Fo4IniDocument.Parse(null).Format());
        Assert.Equal("", Fo4IniDocument.Empty.Format());
    }

    [Theory]
    [InlineData("fr", "fr")]
    [InlineData("", "en")]
    [InlineData("fr ; French", "en")]
    [InlineData(null, "de")]
    public void The_language_comes_from_the_main_collection_and_never_from_prefs(string? custom, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("opencw-language-").FullName;
        try
        {
            var paths = Fo4IniPaths.InDirectory(directory);
            File.WriteAllText(paths.Ini, "[General]\nsLanguage=de\n");
            if (custom is not null) File.WriteAllText(paths.Custom, $"[General]\nsLanguage={custom}\n");
            File.WriteAllText(paths.Prefs, "[General]\nsLanguage=ru\n");

            Assert.Equal(expected, Fo4IniService.Instance.Language(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void An_unreadable_main_file_fails_the_language_lookup()
    {
        var directory = Directory.CreateTempSubdirectory("opencw-language-").FullName;
        try
        {
            Directory.CreateDirectory(Fo4IniPaths.InDirectory(directory).Custom);

            Assert.Throws<IOException>(() => Fo4IniService.Instance.Language(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Values_may_contain_equals_signs()
    {
        var doc = Fo4IniDocument.Parse("[S]\npath=a=b=c\n");
        Assert.Equal("a=b=c", doc.GetString("S", "path", ""));
        doc.Set("S", "path", "x=y");
        Assert.Equal("x=y", Fo4IniDocument.Parse(doc.Format()).GetString("S", "path", ""));
    }

    [Fact]
    public void Bom_and_mixed_line_endings_are_normalised()
    {
        var doc = Fo4IniDocument.Parse("\uFEFF[Display]\nfFOV=70\r\nbBorderless=1\r[Audio]\nfMasterVolume=0.5\n");
        Assert.Equal(70, doc.GetInt("Display", "fFOV", 0));
        Assert.True(doc.TryGetBool("Display", "bBorderless", out var borderless));
        Assert.True(borderless);
        Assert.Equal(0.5, doc.GetDouble("Audio", "fMasterVolume", 0), 9);
    }

    [Fact]
    public void Sections_and_keys_are_listed_once_in_order()
    {
        var doc = Fo4IniDocument.Parse("[B]\ny=2\nx=1\n[A]\nz=3\n[B]\nw=4\n");
        Assert.Equal(new[] { "B", "A" }, doc.Sections);
        Assert.Equal(new[] { "y", "x", "w" }, doc.Keys("b"));
    }

    [Fact]
    public void Invalid_section_or_key_names_throw()
    {
        var doc = Fo4IniDocument.Empty;
        Assert.Throws<ArgumentException>(() => doc.Set("", "k", "v"));
        Assert.Throws<ArgumentException>(() => doc.Set("S", "", "v"));
        Assert.Throws<ArgumentException>(() => doc.Set("S", "a=b", "v"));
        Assert.Throws<ArgumentNullException>(() => doc.Set("S", "k", (string)null!));
    }
}

public sealed class Fo4IniLayeredTests
{
    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ge-fo4ini-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string GardenPath(string dir) => Path.Combine(dir, Fo4IniPaths.GardenPrefsFileName);

    [Fact]
    public void Layered_precedence_is_prefs_over_custom_over_ini()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "Fallout4.ini"), "[Display]\nfFOV=70\niVSync=0\n[Interface]\niHUDColorR=1\n");
            File.WriteAllText(Path.Combine(dir, "Fallout4Custom.ini"), "[Display]\nfFOV=80\n");
            File.WriteAllText(Path.Combine(dir, "Fallout4Prefs.ini"), "[Display]\nfFOV=90\n");
            var merged = Fo4IniService.Instance.LoadLayered(dir, GardenPath(dir));
            Assert.Equal(90, merged.GetInt("Display", "fFOV", 0));
            Assert.Equal(0, merged.GetInt("Display", "iVSync", -1));
            Assert.Equal(1, merged.GetInt("Interface", "iHUDColorR", -1));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Layered_custom_beats_ini_when_prefs_missing_the_key()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "Fallout4.ini"), "[Display]\nfFOV=70\n");
            File.WriteAllText(Path.Combine(dir, "Fallout4Custom.ini"), "[Display]\nfFOV=85\n");
            var merged = Fo4IniService.Instance.LoadLayered(dir, GardenPath(dir));
            Assert.Equal(85, merged.GetInt("Display", "fFOV", 0));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Overlay_and_merge_apply_low_to_high()
    {
        var low = Fo4IniDocument.Parse("[S]\na=1\nb=1\n");
        var mid = Fo4IniDocument.Parse("[S]\nb=2\nc=2\n");
        var high = Fo4IniDocument.Parse("[S]\nc=3\n");
        var merged = Fo4IniDocument.Merge(new List<Fo4IniDocument> { low, mid, high });
        Assert.Equal(1, merged.GetInt("S", "a", 0));
        Assert.Equal(2, merged.GetInt("S", "b", 0));
        Assert.Equal(3, merged.GetInt("S", "c", 0));
        var overlaid = low.Overlay(mid, high);
        Assert.Equal(3, overlaid.GetInt("S", "c", 0));
        Assert.Equal(1, low.GetInt("S", "a", 0));
        Assert.Equal(1, low.GetInt("S", "b", 0));
    }

    [Fact]
    public void Save_then_load_round_trips_and_preserves_comments()
    {
        var dir = NewTempDir();
        try
        {
            var prefs = Path.Combine(dir, "sub", "Fallout4Prefs.ini");
            var doc = Fo4IniDocument.Parse("; keep me\n[Interface]\niHUDColorR=10\n");
            doc.Set("Interface", "iHUDColorR", 99);
            doc.Set("Display", "fFOV", 88);
            Fo4IniService.Instance.Save(prefs, doc);
            var loaded = Fo4IniService.Instance.Load(prefs);
            Assert.Equal(99, loaded.GetInt("Interface", "iHUDColorR", 0));
            Assert.Equal(88, loaded.GetInt("Display", "fFOV", 0));
            Assert.Contains("; keep me", loaded.Format());
            Assert.False(File.Exists(prefs + ".tmp"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SaveSetting_updates_only_the_prefs_file_and_keeps_other_keys()
    {
        var dir = NewTempDir();
        try
        {
            var prefs = Path.Combine(dir, "Fallout4Prefs.ini");
            File.WriteAllText(prefs, "[Interface]\niHUDColorR=1\niHUDColorG=2\n");
            Fo4IniService.Instance.SaveSetting(prefs, "Interface", "iHUDColorG", "77");
            var loaded = Fo4IniService.Instance.Load(prefs);
            Assert.Equal(1, loaded.GetInt("Interface", "iHUDColorR", 0));
            Assert.Equal(77, loaded.GetInt("Interface", "iHUDColorG", 0));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Missing_files_load_as_empty_and_layered_load_tolerates_absent_dir_files()
    {
        var dir = NewTempDir();
        try
        {
            Assert.Empty(Fo4IniService.Instance.Load(Path.Combine(dir, "nope.ini")).Sections);
            Assert.Empty(Fo4IniService.Instance.LoadLayered(dir, GardenPath(dir)).Sections);
            var (ini, custom, prefs) = Fo4IniService.Instance.ResolveLayerPaths(dir);
            Assert.Equal(Path.Combine(dir, "Fallout4.ini"), ini);
            Assert.Equal(Path.Combine(dir, "Fallout4Custom.ini"), custom);
            Assert.Equal(Path.Combine(dir, "Fallout4Prefs.ini"), prefs);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public sealed class Fo4IniPrefsWiringTests
{
    private static string GardenPath(string dir) => Path.Combine(dir, Fo4IniPaths.GardenPrefsFileName);
    [Fact]
    public void HudPrefs_parse_uses_general_parser_and_keeps_clamping()
    {
        var color = HudPrefs.Parse("[Interface]\niHUDColorR=200\niHUDColorG=999\niHUDColorB=-5\n[Other]\niHUDColorR=1\n");
        Assert.Equal(200 / 255.0, color.R, 6);
        Assert.Equal(1.0, color.G, 6);
        Assert.Equal(HudColor.Min, color.B, 9);
        Assert.Equal(HudColor.Default, HudPrefs.Parse(null));
        Assert.Equal(HudColor.Default.R, HudPrefs.Parse("[interface]\r\nIHUDCOLORG=abc\r\n").R);
    }

    [Fact]
    public void HudPrefs_save_load_round_trips_through_prefs_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "ge-hudprefs-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            File.WriteAllText(path, "; mine\n[Interface]\nbShowCompass=1\niHUDColorR=1\n");
            Assert.True(HudPrefs.Save(new HudColor(10 / 255.0, 20 / 255.0, 30 / 255.0), path));
            var text = Fo4IniService.Instance.Load(path).Format();
            Assert.Contains("; mine", text);
            Assert.Contains("bShowCompass=1", text);
            var loaded = HudPrefs.Load(path);
            Assert.Equal(10 / 255.0, loaded.R, 6);
            Assert.Equal(20 / 255.0, loaded.G, 6);
            Assert.Equal(30 / 255.0, loaded.B, 6);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void HudPrefs_layered_load_honours_custom_over_ini()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ge-hudlayer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Fallout4.ini"), "[Interface]\niHUDColorR=11\niHUDColorG=22\niHUDColorB=33\n");
            File.WriteAllText(Path.Combine(dir, "Fallout4Custom.ini"), "[Interface]\niHUDColorR=44\n");
            var color = HudPrefs.LoadLayered(dir, GardenPath(dir));
            Assert.Equal(44 / 255.0, color.R, 6);
            Assert.Equal(22 / 255.0, color.G, 6);
            Assert.Equal(33 / 255.0, color.B, 6);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Prefs_mapping_reads_and_writes_display_and_audio_keys()
    {
        var doc = Fo4IniDocument.Parse("[Display]\nfDefaultWorldFOV=95\nbFull Screen=1\niPresentInterval=1\n[Controls]\nbInvertYValues=1\n[AudioMenu]\nfAudioMasterVolume=0.4\n");
        var values = Fo4IniPrefsMapping.ReadGameSettings(doc);
        Assert.Equal(95, values["fov_horizontal"]);
        Assert.Equal(2, values["window_mode"]);
        Assert.Equal(1, values["vsync"]);
        Assert.Equal(0.4, values["master_volume"], 9);
        Assert.Equal(1, values["invert_y"]);

        var written = Fo4IniDocument.Empty;
        Fo4IniPrefsMapping.ApplyGameSettings(written, new Dictionary<string, double>
        {
            ["fov_horizontal"] = 80,
            ["window_mode"] = 1,
            ["vsync"] = 0,
            ["master_volume"] = 0.75,
            ["hud_color_r"] = 12,
            ["invert_y"] = 0,
        });
        Assert.Equal(80, written.GetInt("Display", "fDefaultWorldFOV", 0));
        Assert.True(written.TryGetBool("Display", "bBorderless", out var borderless));
        Assert.True(borderless);
        Assert.False(written.TryGetBool("Display", "bFull Screen", out var fullscreen) && fullscreen);
        Assert.Equal(0, written.GetInt("Display", "iPresentInterval", -1));
        Assert.Equal(0.75, written.GetDouble("AudioMenu", "fAudioMasterVolume", 0), 9);
        Assert.Equal(12, written.GetInt("Interface", "iHUDColorR", 0));
        Assert.Equal(0, written.GetInt("Controls", "bInvertYValues", -1));
    }

    [Fact]
    public void Prefs_mapping_ignores_unknown_ids_and_non_finite_values()
    {
        var doc = Fo4IniDocument.Empty;
        Fo4IniPrefsMapping.ApplyOne(doc, "unknown_setting", 1);
        Fo4IniPrefsMapping.ApplyOne(doc, "fov_horizontal", double.NaN);
        Assert.Empty(doc.Sections);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    public void Prefs_mapping_writes_present_interval_as_the_games_on_off_switch(int menu, int ini)
    {
        var written = Fo4IniDocument.Empty;
        Fo4IniPrefsMapping.ApplyOne(written, "vsync", menu);
        Assert.Equal(ini, written.GetInt("Display", "iPresentInterval", -1));
        Assert.Equal(ini, Fo4IniPrefsMapping.ReadGameSettings(written)["vsync"]);
        var shipped = Fo4IniDocument.Parse($"[Display]\niPresentInterval={menu}\n");
        Assert.Equal(ini, Fo4IniPrefsMapping.ReadGameSettings(shipped)["vsync"]);
    }

    [Fact]
    public void TryLoad_reports_failure_instead_of_returning_empty()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ge-fo4locked-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var lockedPath = Path.Combine(dir, "Fallout4Prefs.ini");
        try
        {
            File.WriteAllText(lockedPath, "[Display]\nfFOV=99\n");
            using var stream = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.False(Fo4IniService.Instance.TryLoad(lockedPath, out var document));
            Assert.Empty(document.Sections);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TryLoad_reports_failure_for_a_directory_path()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ge-fo4dir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(Fo4IniService.Instance.TryLoad(dir, out var document));
            Assert.Empty(document.Sections);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ResolveWritePrefsPath_defaults_to_garden_file_not_real_prefs()
    {
        var garden = Fo4IniPaths.ResolveWritePrefsPath(null);
        Assert.NotNull(garden);
        Assert.EndsWith(Fo4IniPaths.GardenPrefsFileName, garden);
        Assert.False(string.Equals(garden, Fo4IniPaths.DefaultPrefsPath(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(garden, Fo4IniPaths.ResolveWritePrefsPath(null));
    }

    [Fact]
    public void ResolveWritePrefsPath_honours_explicit_path()
    {
        var explicitPath = Path.Combine(Path.GetTempPath(), "ge-explicit-prefs.ini");
        Assert.Equal(explicitPath, Fo4IniPaths.ResolveWritePrefsPath(explicitPath));
        Assert.True(Fo4IniPaths.IsExplicitPrefsPath(explicitPath));
    }

    [Fact]
    public void HudPrefs_default_load_uses_layered_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ge-huddefault-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Fallout4.ini"), "[Interface]\niHUDColorR=11\niHUDColorG=22\niHUDColorB=33\n");
            File.WriteAllText(Path.Combine(dir, "Fallout4Custom.ini"), "[Interface]\niHUDColorR=44\n");
            var color = HudPrefs.LoadLayered(dir, GardenPath(dir));
            Assert.Equal(44 / 255.0, color.R, 6);
            Assert.Equal(22 / 255.0, color.G, 6);
            Assert.Equal(33 / 255.0, color.B, 6);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TryLoadLayered_includes_garden_override_on_top()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ge-layer-garden-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var gardenPath = GardenPath(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Fallout4.ini"), "[Display]\nfFOV=70\n");
            File.WriteAllText(Path.Combine(dir, "Fallout4Prefs.ini"), "[Display]\nfFOV=90\n");
            File.WriteAllText(gardenPath, "[Display]\nfFOV=55\n");
            var merged = Fo4IniService.Instance.LoadLayered(dir, gardenPath);
            Assert.Equal(55, merged.GetInt("Display", "fFOV", 0));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
