using Godot;

namespace OpenCommonwealth.Services;

public sealed class CellCompileResult
{
    public bool Compiled;
    public bool Skipped;
    public bool Failed;
    public bool SourceReadFailed;
    public bool RetryMarkerFailed;
    public bool GroundAoBaked;
    public bool MetadataUnknown;
    public string? Error;
    public bool HasLand;
    public int RefCount;
    public int? MissingMeshes;
    public string? Plugins;
}

public sealed class CellManifestEntry
{
    public Vector2I Grid;
    public string FormKey = "";
    public string? EditorId;
    public string? Scene;
    public bool HasLand;
    public int RefCount;
    public int? MissingMeshes;
    public bool PreservePrevious;
    public bool SourceReadFailed;
    public bool InvalidateStamp;
}

public sealed class PersistentManifestEntry
{
    public Vector2I Bucket;
    public string Scene = "";
}
