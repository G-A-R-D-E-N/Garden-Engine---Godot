#if TOOLS
using Godot;

namespace OpenCommonwealth;

public static class CellViewerSettings
{
    private const string Path = "user://cell_viewer.cfg";
    private const string Section = "environment";

    public static string Mo2Path { get; set; } = "";
    public static string Profile { get; set; } = "";
    public static string DataFolder { get; set; } = "";
    public static bool AutoCompileOnStartup { get; set; } = true;
    public static bool ShowCollisionShapes { get; set; }

    private static bool _loaded;

    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        var config = new ConfigFile();
        if (config.Load(Path) != Error.Ok) return;
        Mo2Path = (string)config.GetValue(Section, "mo2_path", "");
        Profile = (string)config.GetValue(Section, "profile", "");
        DataFolder = (string)config.GetValue(Section, "data_folder", "");
        AutoCompileOnStartup = (bool)config.GetValue(Section, "auto_compile", true);
        ShowCollisionShapes = (bool)config.GetValue(Section, "show_collision_shapes", false);
    }

    public static void Save()
    {
        var config = new ConfigFile();
        config.SetValue(Section, "mo2_path", Mo2Path);
        config.SetValue(Section, "profile", Profile);
        config.SetValue(Section, "data_folder", DataFolder);
        config.SetValue(Section, "auto_compile", AutoCompileOnStartup);
        config.SetValue(Section, "show_collision_shapes", ShowCollisionShapes);
        config.Save(Path);
    }
}
#endif
