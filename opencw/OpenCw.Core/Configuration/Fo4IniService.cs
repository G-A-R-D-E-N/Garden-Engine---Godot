using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.Core;

public sealed class Fo4IniService : IFo4IniService
{
    public static Fo4IniService Instance { get; } = new();

    public (string Ini, string Custom, string Prefs) ResolveLayerPaths(string directory)
    {
        var paths = Fo4IniPaths.InDirectory(directory);
        return (paths.Ini, paths.Custom, paths.Prefs);
    }

    public bool TryLoad(string path, out Fo4IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(path);
        document = Fo4IniDocument.Empty;
        try
        {
            if (Directory.Exists(path)) return false;
            if (!File.Exists(path)) return true;
            document = Fo4IniDocument.Parse(File.ReadAllText(path));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public Fo4IniDocument Load(string path)
    {
        TryLoad(path, out var document);
        return document;
    }

    public bool TryLoadLayered(string directory, out Fo4IniDocument document) =>
        TryLoadLayered(directory, Fo4IniPaths.ResolveWritePrefsPath(null), out document);

    public bool TryLoadLayered(string directory, string? gardenPrefsPath, out Fo4IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(directory);
        var paths = Fo4IniPaths.InDirectory(directory);
        var ok = true;
        var layers = new List<Fo4IniDocument>();
        foreach (var layerPath in paths.OrderedLowToHighFor(gardenPrefsPath))
        {
            if (TryLoad(layerPath, out var layer)) layers.Add(layer);
            else ok = false;
        }
        document = Fo4IniDocument.Merge(layers);
        return ok;
    }

    public string Language(string? directory)
    {
        if (directory is null) return "en";
        var main = Fo4IniDocument.Merge(Fo4IniPaths.InDirectory(directory).MainCollection.Select(path => TryLoad(path, out var layer) ? layer : throw new IOException($"Cannot read {path}")).ToArray());
        return main.TryGetString("General", "sLanguage", out var language) && language.Length > 0 && language.All(char.IsAsciiLetterOrDigit) ? language : "en";
    }

    public Fo4IniDocument LoadLayered(string directory)
    {
        TryLoadLayered(directory, out var document);
        return document;
    }

    public Fo4IniDocument LoadLayered(string directory, string? gardenPrefsPath)
    {
        TryLoadLayered(directory, gardenPrefsPath, out var document);
        return document;
    }

    public Fo4IniDocument SaveSetting(string prefsPath, string section, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(prefsPath);
        if (!TryLoad(prefsPath, out var document)) throw new IOException($"Prefs file could not be read: {prefsPath}");
        document.Set(section, key, value);
        Save(prefsPath, document);
        return document;
    }

    public void Save(string path, Fo4IniDocument document)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(document);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        File.WriteAllText(temp, document.Format());
        File.Move(temp, path, overwrite: true);
    }
}
