using Godot;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Worldspace;

/// <summary>
/// POCO + loader for a compiled worldspace's <c>worldspace.json</c> manifest (schema in the
/// worldspace-streaming plan). Everything the streamer needs to stream a worldspace with no live
/// Radicle environment. Loaded through Godot <see cref="FileAccess"/> so <c>res://</c> paths resolve
/// identically in the editor and in an exported build.
///
/// JSON positions/bounds stay in raw absolute FO4 units (the existing CellService convention); grid
/// coordinates are FO4 cell indices. The streamer does the FO4->Godot placement via WorldGrid.
/// </summary>
public sealed class WorldspaceManifest
{
    [JsonProperty("manifestVersion")] public int? ManifestVersion { get; set; }
    [JsonIgnore] public int EffectiveManifestVersion => ManifestVersion ?? ManifestCellStamp.LegacyFormatVersion;

    [JsonProperty("formKey")] public string? FormKey { get; set; }
    [JsonProperty("editorId")] public string? EditorId { get; set; }
    [JsonProperty("name")] public string? Name { get; set; }
    [JsonProperty("parentWorldspace")] public string? ParentWorldspace { get; set; }
    [JsonProperty("parentFlags")] public string[]? ParentFlags { get; set; }
    [JsonProperty("parentManifest")] public string? ParentManifest { get; set; }
    [JsonProperty("parentOffset")] public double[]? ParentOffset { get; set; }
    [JsonProperty("noLandscape")] public bool NoLandscape { get; set; }

    [JsonProperty("defaultLandHeight")] public float DefaultLandHeight { get; set; }
    [JsonProperty("defaultWaterHeight")] public float DefaultWaterHeight { get; set; }

    /// <summary>[minX, minY] in raw FO4 units. May be null on older/partial manifests.</summary>
    [JsonProperty("boundsMin")] public float[]? BoundsMin { get; set; }
    [JsonProperty("boundsMax")] public float[]? BoundsMax { get; set; }

    [JsonProperty("cellSizeFo4")] public float CellSizeFo4 { get; set; } = 4096f;
    [JsonProperty("fo4ToGodot")] public float Fo4ToGodot { get; set; }
    [JsonProperty("persistentBucketSize")] public int PersistentBucketSize { get; set; } = 4;
    [JsonProperty("clutterCapMetres")] public double? ClutterCapMetres { get; set; }
    [JsonProperty("climate")] public string? Climate { get; set; }
    [JsonIgnore] public string? ClimateResPath { get; set; }

    private static readonly HashSet<string> ClimateWarned = new(StringComparer.Ordinal);

    [JsonProperty("cells")] public List<CellEntry> Cells { get; set; } = new();
    [JsonProperty("persistent")] public List<PersistentEntry> Persistent { get; set; } = new();

    [JsonProperty("terrainLod")] public string? TerrainLod { get; set; }
    [JsonProperty("hlod")] public string? Hlod { get; set; }
    [JsonProperty("water")] public string? Water { get; set; }
    [JsonProperty("fullLod")] public string? FullLod { get; set; }
    [JsonProperty("fullLodCompilerVersion")] public int? FullLodCompilerVersion { get; set; }
    [JsonProperty("fullLodCompileStamp")] public string? FullLodCompileStamp { get; set; }
    [JsonProperty("fullLodPluginsFingerprint")] public string? FullLodPluginsFingerprint { get; set; }
    [JsonProperty("objectTreeLod")] public ObjectTreeLodEntry? ObjectTreeLod { get; set; }

    [JsonIgnore]
    public OpenCommonwealth.Services.Hlod.ObjectTreeLodPolicy ObjectTreeLodPolicy => ObjectTreeLod?.ToPolicy() ?? OpenCommonwealth.Services.Hlod.ObjectTreeLodPolicy.Empty;

    public sealed class ObjectTreeLodEntry
    {
        [JsonProperty("objectDistancesFo4")] public double[]? ObjectDistancesFo4 { get; set; }
        [JsonProperty("treeDistancesFo4")] public double[]? TreeDistancesFo4 { get; set; }
        [JsonProperty("fadeWidthFo4")] public double FadeWidthFo4 { get; set; }
        [JsonProperty("fadeFraction")] public double FadeFraction { get; set; } = OpenCommonwealth.Services.Hlod.ObjectTreeLodPolicy.DefaultFadeFraction;
        [JsonProperty("hysteresis")] public double Hysteresis { get; set; } = OpenCommonwealth.Services.Hlod.ObjectTreeLodPolicy.DefaultHysteresis;
        [JsonProperty("cullBeyondLast")] public bool CullBeyondLast { get; set; } = true;

        public OpenCommonwealth.Services.Hlod.ObjectTreeLodPolicy ToPolicy() =>
            new(ObjectDistancesFo4 ?? Array.Empty<double>(), TreeDistancesFo4 ?? Array.Empty<double>(),
                FadeWidthFo4, FadeFraction, Hysteresis, CullBeyondLast);
    }

    [JsonIgnore] public string? TerrainLodResPath { get; set; }
    [JsonIgnore] public string? HlodResPath { get; set; }
    [JsonIgnore] public string? WaterResPath { get; set; }
    [JsonIgnore] public string? FullLodResPath { get; set; }
    [JsonIgnore] public string? ParentManifestResPath { get; set; }

    [JsonIgnore] public bool UsesParentLod => UsesParent(WorldspaceParentFlags.UseLodData);

    [JsonIgnore] public bool UsesParentLand => UsesParent(WorldspaceParentFlags.UseLandData);

    [JsonIgnore] public bool UsesParentWater => UsesParent(WorldspaceParentFlags.UseWaterData);

    [JsonIgnore] public bool UsesParentClimate => UsesParent(WorldspaceParentFlags.UseClimateData);

    [JsonIgnore] public bool UsesParentMap => UsesParent(WorldspaceParentFlags.UseMapData);

    [JsonIgnore] public bool UsesParentSkyCell => UsesParent(WorldspaceParentFlags.UseSkyCell);
    [JsonIgnore] public bool DrawsParentLodOnly => UsesParentLod && !UsesParentLand && NoLandscape;

    [JsonIgnore] public Hlod.ParentFrame Frame => Services.Hlod.ParentFrame.Of(ParentOffset);

    private bool UsesParent(WorldspaceParentFlags use) => ParentManifestResPath != null && WorldspaceParentFlagNames.Has(ParentFlags, use);

    public string? TerrainLodFrom(WorldspaceManifest? parent) =>
        (UsesParentLand || DrawsParentLodOnly) && parent?.TerrainLodResPath != null ? parent.TerrainLodResPath : TerrainLodResPath;

    public string? WaterFrom(WorldspaceManifest? parent) =>
        UsesParentWater && parent?.WaterResPath != null ? parent.WaterResPath : WaterResPath;

    public string? ClimateFrom(WorldspaceManifest? parent) =>
        UsesParentClimate && parent?.ClimateResPath != null ? parent.ClimateResPath : ClimateResPath;

    public string? ParentWorldspaceFrom() =>
        UsesParentSkyCell ? ParentWorldspace : null;

    public string? ParentSkyCellFrom(WorldspaceManifest? parent) =>
        UsesParentSkyCell ? parent?.FormKey : null;

    public (float MinX, float MinY, float MaxX, float MaxY) EffectiveMapBoundsFrom(
        WorldspaceManifest? parent, (float MinX, float MinY, float MaxX, float MaxY) fallback)
    {
        if (!UsesParentMap || parent?.BoundsMin is not { Length: >= 2 } min || parent.BoundsMax is not { Length: >= 2 } max)
            return fallback;
        return (min[0], min[1], max[0], max[1]);
    }

    public string WaterManifestFor(string? store, string ownPath) =>
        store != null && store != WaterResPath && ParentManifestResPath != null ? ParentManifestResPath : ownPath;

    public HashSet<(int X, int Y)> CellsWithScenes()
    {
        var cells = new HashSet<(int X, int Y)>();
        foreach (var (grid, cell) in CellsByGrid)
            if (cell.Scene != null) cells.Add((grid.X, grid.Y));
        return cells;
    }

    /// <summary>
    /// Manifest-relative scene paths, optionally limited to a square cell radius around a centre.
    /// Cells without a compiled scene are skipped; a negative radius lists every compiled cell.
    /// </summary>
    public IEnumerable<string> CellScenePaths(int centerX, int centerY, int radius)
    {
        if (Cells == null)
            yield break;
        foreach (var cell in Cells)
        {
            if (cell == null || cell.Grid is not { Length: >= 2 } || string.IsNullOrEmpty(cell.Scene))
                continue;
            if (radius >= 0 && (Math.Abs(cell.Grid[0] - centerX) > radius || Math.Abs(cell.Grid[1] - centerY) > radius))
                continue;
            yield return cell.Scene;
        }
    }

    // ----- indexes (built after load, not part of the JSON) -----

    /// <summary>Every manifest cell keyed by its FO4 grid point. Includes entries with a null scene.</summary>
    [JsonIgnore] public Dictionary<Vector2I, CellEntry> CellsByGrid { get; } = new();

    /// <summary>Persistent 4x4-cell buckets that actually have a compiled scene.</summary>
    [JsonIgnore] public List<PersistentEntry> PersistentBuckets { get; } = new();

    public static Hlod.StandInStamp? Stamp(double[]? standIns) =>
        standIns is { Length: >= 2 } s ? new Hlod.StandInStamp((int)s[0], s[1]) : null;

    public sealed class CellEntry
    {
        [JsonProperty("grid")] public int[] Grid { get; set; } = new int[2];
        [JsonProperty("formKey")] public string? FormKey { get; set; }
        [JsonProperty("editorId")] public string? EditorId { get; set; }
        /// <summary>Manifest-relative scene path, or null when nothing was compiled for this cell.</summary>
        [JsonProperty("scene")] public string? Scene { get; set; }
        [JsonProperty("hasLand")] public bool HasLand { get; set; }
        [JsonProperty("refCount")] public int RefCount { get; set; }
        [JsonProperty("standIns")] public double[]? StandIns { get; set; }
        [JsonProperty("compilerVersion")] public int? CompilerVersion { get; set; }
        [JsonProperty("hlodSourceHash")] public string? HlodSourceHash { get; set; }
        [JsonProperty("terrainMaterials")] public string? TerrainMaterials { get; set; }
        [JsonProperty("pluginsFingerprint")] public string? PluginsFingerprint { get; set; }
        [JsonProperty("cellPluginsFingerprint")] public string? CellPluginsFingerprint { get; set; }

        /// <summary>Absolute <c>res://</c> scene path, resolved against the manifest directory on load.</summary>
        [JsonIgnore] public string? SceneResPath { get; set; }
        [JsonIgnore] public Vector2I GridCoord => new(Grid.Length > 0 ? Grid[0] : 0, Grid.Length > 1 ? Grid[1] : 0);
    }

    public sealed class PersistentEntry
    {
        [JsonProperty("bucket")] public int[] Bucket { get; set; } = new int[2];
        [JsonProperty("scene")] public string? Scene { get; set; }
        [JsonProperty("standIns")] public double[]? StandIns { get; set; }
        [JsonProperty("compilerVersion")] public int? CompilerVersion { get; set; }
        [JsonProperty("hlodSourceHash")] public string? HlodSourceHash { get; set; }
        [JsonProperty("pluginsFingerprint")] public string? PluginsFingerprint { get; set; }

        [JsonIgnore] public string? SceneResPath { get; set; }
        [JsonIgnore] public Vector2I BucketCoord => new(Bucket.Length > 0 ? Bucket[0] : 0, Bucket.Length > 1 ? Bucket[1] : 0);
    }

    /// <summary>
    /// Loads and indexes a manifest. Returns null (with <paramref name="error"/> set) on any failure so
    /// callers can degrade gracefully instead of throwing during _Process. Uses Godot FileAccess so the
    /// path may be a <c>res://</c> path baked into an export.
    /// </summary>
    public static WorldspaceManifest? Load(string resPath, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(resPath))
        {
            error = "empty manifest path";
            return null;
        }
        if (!Godot.FileAccess.FileExists(resPath))
        {
            error = $"manifest not found: {resPath}";
            return null;
        }

        var text = Godot.FileAccess.GetFileAsString(resPath);
        if (string.IsNullOrEmpty(text))
        {
            error = $"manifest empty or unreadable (FileAccess error {Godot.FileAccess.GetOpenError()}): {resPath}";
            return null;
        }

        try
        {
            var m = Deserialize(text, out var parseError);
            if (m == null)
            {
                error = parseError + $": {resPath}";
                return null;
            }
            m.BuildIndexes(resPath);
            return m;
        }
        catch (Exception ex)
        {
            error = $"failed to parse manifest {resPath}: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Deserializes manifest JSON without touching Godot resources. Returns null (with
    /// <paramref name="error"/> set) when the text is empty or not a manifest.
    /// </summary>
    public static WorldspaceManifest? Parse(string text, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(text))
        {
            error = "manifest is empty";
            return null;
        }
        try
        {
            return Deserialize(text, out error);
        }
        catch (Exception ex)
        {
            error = $"failed to parse manifest: {ex.Message}";
            return null;
        }
    }

    private static WorldspaceManifest? Deserialize(string text, out string? error)
    {
        error = null;
        var token = JToken.Parse(text);
        if (token is JObject root) NormalizeCellPlugins(root);
        var m = token.ToObject<WorldspaceManifest>();
        if (m == null)
        {
            error = "manifest deserialized to null";
            return null;
        }
        return m;
    }

    private static void NormalizeCellPlugins(JObject root)
    {
        if (root["cells"] is not JArray cells) return;
        foreach (var item in cells)
        {
            if (item is not JObject cell) continue;
            var value = cell[ManifestCellStamp.CellPluginsField];
            if (value != null && value.Type is not (JTokenType.String or JTokenType.Null))
                cell[ManifestCellStamp.CellPluginsField] = JValue.CreateNull();
        }
    }

    /// <summary>Resolves scene paths against the manifest's own directory and builds the lookup indexes.</summary>
    public void BuildIndexes(string manifestResPath)
    {
        var baseDir = manifestResPath.GetBaseDir();
        var climate = ClimateLink.Resolve(Climate, baseDir, baseDir.GetFile(), OS.GetUserDataDir(),
            ProjectSettings.GlobalizePath("res://"), AssetCachePaths.Root, path => ResourceLoader.Exists(path));
        ClimateResPath = climate.Path;
        if (climate.Warning is { } warning)
            lock (ClimateWarned)
                if (ClimateWarned.Add(manifestResPath)) GD.PushWarning(warning);

        CellsByGrid.Clear();
        foreach (var c in Cells)
        {
            if (c.Grid == null || c.Grid.Length < 2) continue;
            if (!string.IsNullOrEmpty(c.Scene))
                c.SceneResPath = baseDir.PathJoin(c.Scene);
            // Last write wins if two entries claim one grid (mod conflict is logged upstream at compile).
            CellsByGrid[c.GridCoord] = c;
        }

        TerrainLodResPath = string.IsNullOrEmpty(TerrainLod) ? null : baseDir.PathJoin(TerrainLod);
        HlodResPath = string.IsNullOrEmpty(Hlod) ? null : baseDir.PathJoin(Hlod);
        WaterResPath = string.IsNullOrEmpty(Water) ? null : baseDir.PathJoin(Water);
        FullLodResPath = string.IsNullOrEmpty(FullLod) ? null : baseDir.PathJoin(FullLod);
        ParentManifestResPath = string.IsNullOrEmpty(ParentManifest) ? null : baseDir.PathJoin(ParentManifest).SimplifyPath();

        PersistentBuckets.Clear();
        foreach (var p in Persistent)
        {
            if (p.Bucket == null || p.Bucket.Length < 2) continue;
            if (string.IsNullOrEmpty(p.Scene)) continue;
            p.SceneResPath = baseDir.PathJoin(p.Scene);
            PersistentBuckets.Add(p);
        }
    }
}
