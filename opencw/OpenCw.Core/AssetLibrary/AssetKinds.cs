using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.Services.AssetLibrary;

public enum AssetOpenKind { Scene, Script, Resource }

public static class AssetKinds
{
    private static readonly HashSet<string> Browsable = new(StringComparer.OrdinalIgnoreCase)
    {
        "scn", "tscn", "res", "tres", "png", "jpg", "jpeg", "webp", "glb", "gltf", "obj", "gd", "cs",
    };

    public static bool IsBrowsable(string extension) => Browsable.Contains(extension.TrimStart('.'));

    public static List<string> BrowsableIn(IEnumerable<string> fileNames)
    {
        var names = fileNames.Where(f => IsBrowsable(Path.GetExtension(f))).ToList();
        var sceneStems = names.Where(f => Path.GetExtension(f).TrimStart('.').ToLowerInvariant() is "scn" or "tscn")
            .Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet();
        return names.Where(f => Path.GetExtension(f).TrimStart('.').ToLowerInvariant() is not ("res" or "tres")
            || !sceneStems.Contains(Path.GetFileNameWithoutExtension(f))).ToList();
    }

    public static bool ProbesType(string extension)
    {
        string ext = extension.TrimStart('.').ToLowerInvariant();
        return ext is "scn" or "tscn" or "res" or "tres";
    }

    public static bool RendersThumbnail(string extension)
    {
        string ext = extension.TrimStart('.').ToLowerInvariant();
        return ext is "scn" or "tscn" or "res" or "tres" or "glb" or "gltf";
    }

    public static AssetOpenKind OpenKindFor(string extension, string type)
    {
        string ext = extension.TrimStart('.').ToLowerInvariant();
        if (ext is "scn" or "tscn" or "glb" or "gltf") return AssetOpenKind.Scene;
        if (ext is "gd" or "cs") return AssetOpenKind.Script;
        if ((ext is "res" or "tres") && type.Contains("PackedScene", StringComparison.Ordinal)) return AssetOpenKind.Scene;
        return AssetOpenKind.Resource;
    }

    public static string CategoryFor(string type, string ext)
    {
        if (type.Contains("Scene") || ext == "scn" || ext == "tscn")
        {
            return "Scene";
        }
        if (type.Contains("Mesh") || ext == "obj" || ext == "glb" || ext == "gltf")
        {
            return "Mesh";
        }
        if (type.Contains("Texture") || type.Contains("Image") || ext == "png" || ext == "jpg" || ext == "jpeg" || ext == "webp")
        {
            return "Texture";
        }
        if (type.Contains("Material") || type.Contains("Shader"))
        {
            return "Material";
        }
        if (type.Contains("Animation"))
        {
            return "Animation";
        }
        if (type.Contains("Script") || type.Contains("GDScript") || type.Contains("CSharp") || ext == "gd" || ext == "cs")
        {
            return "Script";
        }
        return "Other";
    }
}
