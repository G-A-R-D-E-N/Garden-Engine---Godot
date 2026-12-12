using System;
using System.Collections.Generic;
using System.IO;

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
        var names = new List<string>();
        HashSet<string>? sceneStems = null;
        foreach (var f in fileNames)
        {
            ReadOnlySpan<char> ext = Path.GetExtension(f.AsSpan()).TrimStart('.');
            if (!IsBrowsableSpan(ext)) continue;
            names.Add(f);
            if (IsSceneExt(ext))
            {
                sceneStems ??= new HashSet<string>(StringComparer.Ordinal);
                sceneStems.Add(Path.GetFileNameWithoutExtension(f));
            }
        }
        if (sceneStems is null) return names;
        var filtered = new List<string>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string f = names[i];
            ReadOnlySpan<char> ext = Path.GetExtension(f.AsSpan()).TrimStart('.');
            if (!IsResourceExt(ext) || !sceneStems.Contains(Path.GetFileNameWithoutExtension(f)))
                filtered.Add(f);
        }
        return filtered;
    }

    public static bool ProbesType(string extension)
    {
        ReadOnlySpan<char> ext = extension.AsSpan().TrimStart('.');
        return IsSceneExt(ext) || IsResourceExt(ext);
    }

    public static bool RendersThumbnail(string extension)
    {
        ReadOnlySpan<char> ext = extension.AsSpan().TrimStart('.');
        return IsSceneExt(ext) || IsResourceExt(ext) || IsGltfExt(ext);
    }

    public static AssetOpenKind OpenKindFor(string extension, string type)
    {
        ReadOnlySpan<char> ext = extension.AsSpan().TrimStart('.');
        if (IsSceneExt(ext) || IsGltfExt(ext)) return AssetOpenKind.Scene;
        if (ext.Equals("gd", StringComparison.OrdinalIgnoreCase) || ext.Equals("cs", StringComparison.OrdinalIgnoreCase))
            return AssetOpenKind.Script;
        if (IsResourceExt(ext) && type.Contains("PackedScene", StringComparison.Ordinal))
            return AssetOpenKind.Scene;
        return AssetOpenKind.Resource;
    }

    private static bool IsSceneExt(ReadOnlySpan<char> ext) =>
        ext.Equals("scn", StringComparison.OrdinalIgnoreCase) || ext.Equals("tscn", StringComparison.OrdinalIgnoreCase);

    private static bool IsResourceExt(ReadOnlySpan<char> ext) =>
        ext.Equals("res", StringComparison.OrdinalIgnoreCase) || ext.Equals("tres", StringComparison.OrdinalIgnoreCase);

    private static bool IsGltfExt(ReadOnlySpan<char> ext) =>
        ext.Equals("glb", StringComparison.OrdinalIgnoreCase) || ext.Equals("gltf", StringComparison.OrdinalIgnoreCase);

    private static bool IsBrowsableSpan(ReadOnlySpan<char> ext) =>
        IsSceneExt(ext) || IsResourceExt(ext) || IsGltfExt(ext)
        || ext.Equals("png", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("jpg", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("jpeg", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("webp", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("obj", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("gd", StringComparison.OrdinalIgnoreCase)
        || ext.Equals("cs", StringComparison.OrdinalIgnoreCase);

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
