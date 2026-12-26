#if TOOLS
namespace OpenCommonwealth.Editor;

internal static class EditorAssetCache
{
    public static string Root => AssetCachePaths.Root;

    public static string Resolve(string relativePath) => AssetCachePaths.Resolve(relativePath);

    public static string Localize(string absolutePath) => AssetCachePaths.Localize(absolutePath);

    public static string OpenSceneInEditor(string scenePath) => AssetCachePaths.OpenSceneInEditor(scenePath);
}
#endif
