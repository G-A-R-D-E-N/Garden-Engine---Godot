namespace OpenCommonwealth.Services;

public static class CompiledCellFormat
{
    public const string CellFormKeyMetadata = "fo4_cell_form_key";
    public const string LayerFormKeyMetadata = "fo4_layer_form_key";
    public const string FormatMetadata = "oc_scene_format";
    public const string WorldspaceFormKeyMetadata = "fo4_worldspace_form_key";
    public const string ClimateMetadata = "fo4_climate";
    public const string ImageSpaceGradeMetadata = "fo4_imagespace_grade";
    public const string ImageSpaceLutMetadata = "fo4_imagespace_lut";
    public const string EditorMarkerGroup = "editor_markers";
    public const string MissingMeshesMetadata = "oc_missing_meshes";
    public const string TempSceneSuffix = ".tmp.tscn";
    public const string SharedFolder = "_shared";
    public const string TerrainFolder = "_terrain";

    public const int SceneFormat = 16;
    public const int WorldspaceCompilerVersion = 21;

    public readonly record struct CompiledCell(string Path, string? CellFormKey, int Format, string? WorldspaceFormKey = null);

    public static bool IsStale(CompiledCell cell) => cell.CellFormKey != null && cell.Format < SceneFormat;

    public static void RequireScriptResource(string? resPath, string label, Func<string, bool> resExists)
    {
        if (string.IsNullOrWhiteSpace(resPath))
            throw new InvalidOperationException($"{label} script path is not configured.");
        if (!resExists(resPath))
            throw new FileNotFoundException($"{label} script does not exist at '{resPath}'.", resPath);
    }

    public static CompiledCell ReadCompiledCell(string tscnPath) => ReadCompiledCell(tscnPath, File.ReadLines(tscnPath));

    public static CompiledCell ReadCompiledCell(string tscnPath, IEnumerable<string> lines)
    {
        string? cellKey = null;
        string? worldspaceKey = null;
        int format = 0;
        var pastRoot = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("[node ", StringComparison.Ordinal))
            {
                if (pastRoot) break;
                pastRoot = true;
                continue;
            }
            if (line.StartsWith($"metadata/{CellFormKeyMetadata} = ", StringComparison.Ordinal))
                cellKey = line.Split('"').ElementAtOrDefault(1);
            else if (line.StartsWith($"metadata/{WorldspaceFormKeyMetadata} = ", StringComparison.Ordinal))
                worldspaceKey = line.Split('"').ElementAtOrDefault(1);
            else if (line.StartsWith($"metadata/{FormatMetadata} = ", StringComparison.Ordinal)
                     && int.TryParse(line[(line.IndexOf('=') + 1)..].Trim(), out var n))
                format = n;
        }
        return new CompiledCell(tscnPath, cellKey, format, worldspaceKey);
    }

    public static bool IsWorkFile(string path) =>
        Path.GetFileName(path).StartsWith('.') || IsTempSceneFile(path);

    public static bool IsTempSceneFile(string path) =>
        Path.GetFileName(path).EndsWith(TempSceneSuffix, StringComparison.OrdinalIgnoreCase);

}
