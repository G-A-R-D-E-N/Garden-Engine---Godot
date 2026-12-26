using System;

namespace OpenCommonwealth.Services.Worldspace;

public static class EditorMarkerHiding
{
    private const string MissingMeshFileName = "missing_mesh.res";

    public static bool RunInGame(bool editorHint) => !editorHint;

    public static bool IsMissingMeshPath(string? resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
            return false;
        string trimmed = resourcePath.Trim();
        if (trimmed.Equals(MissingMeshFileName, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!trimmed.EndsWith(MissingMeshFileName, StringComparison.OrdinalIgnoreCase))
            return false;
        char sep = trimmed[trimmed.Length - MissingMeshFileName.Length - 1];
        return sep is '/' or '\\';
    }
}