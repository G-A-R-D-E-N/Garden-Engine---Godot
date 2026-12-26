using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class TerrainTextureStore
{
    private const string Folder = "terrain_textures";

    private readonly LandscapeTextureCatalog _catalog;
    private readonly BakedTextureFolder _textures;
    private readonly bool _force;
    private readonly Action<string> _log;
    private readonly Dictionary<string, string?> _byLayer = new(StringComparer.OrdinalIgnoreCase);

    public TerrainTextureStore(LandscapeTextureCatalog catalog, WorldspaceTerrainContext world)
    {
        _catalog = catalog;
        _textures = new BakedTextureFolder(
            Path.Combine(WorldspacePackLayout.FolderPath(world.CacheRootAbs), CompiledCellFormat.SharedFolder, Folder),
            $"{WorldspaceCellSpecBuilder.DefaultMeshesDirRes}/{WorldspacePackLayout.Folder}/{CompiledCellFormat.SharedFolder}/{Folder}",
            world.Options.ReadAsset, world.Options.BakeTexture);
        _force = world.Force;
        _log = world.Log ?? Console.Error.WriteLine;
    }

    public int Missing { get; private set; }

    public string? Resolve(string layer)
    {
        if (_byLayer.TryGetValue(layer, out var known)) return known;
        string? path = null;
        string problem = "no diffuse texture";
        try
        {
            if (_catalog.Get(layer)?.Diffuse is { } diffuse)
                (path, problem) = _textures.Bake(diffuse, _force);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = ex.Message;
        }
        if (path == null)
        {
            Missing++;
            _log($"  terrain texture of landscape layer {layer} is missing: {problem}");
        }
        return _byLayer[layer] = path;
    }
}

public sealed class BakedTextureFolder(
    string dirAbs,
    string dirRes,
    Func<string, byte[]?> readAsset,
    Func<byte[], string, (byte[]? Stex, string Error)> bakeTexture)
{
    private readonly string _root = System.IO.Path.GetFullPath(dirAbs) + System.IO.Path.DirectorySeparatorChar;
    private readonly TextureBakeCache _cache = new(System.IO.Path.Combine(dirAbs, "bake.json"));

    public (string? Path, string Problem) Bake(string diffuse, bool force = false)
    {
        string key = TextureBakeCache.Key(diffuse);
        if (!key.StartsWith("textures/", StringComparison.Ordinal)) key = "textures/" + key;
        string abs = System.IO.Path.GetFullPath(System.IO.Path.Combine(_root, key + ".stex"));
        if (!abs.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
            return (null, $"'{diffuse}' leaves the texture folder");
        var operation = new Operation(readAsset, bakeTexture, key, abs);
        return _cache.Ensure(key, force, operation) ? ($"{dirRes}/{key}.stex", "") : (null, operation.Problem);
    }

    public string MaterialKey(string path) => System.IO.Path.ChangeExtension(path[$"{dirRes}/textures/".Length..], null);

    public static (byte[]? Stex, string Error) BakeStex(byte[] dds, string virtualPath)
    {
        var result = GardenBakerMeshesInterop.BakeDdsBatchV1(new GardenBakerDdsBatchRequest
        {
            Specs = [new GardenBakerDdsSpec { DdsBytesBase64 = Convert.ToBase64String(dds), VirtualPath = virtualPath, Srgb = true, ZstdLevel = 3, NeedThumbnail = false }],
            ZstdLevel = 3,
        }).Result;
        if (result.Results.Length == 0) return (null, result.EffectiveError);
        var item = result.Results[0];
        return item.Ok && item.StexBytesBase64.Length > 0
            ? (Convert.FromBase64String(item.StexBytesBase64), "")
            : (null, string.IsNullOrEmpty(item.Error) ? "the baker returned no texture" : item.Error);
    }

    private sealed class Operation(
        Func<string, byte[]?> readAsset,
        Func<byte[], string, (byte[]? Stex, string Error)> bakeTexture,
        string key,
        string abs) : ITextureBakeOperation
    {
        private byte[]? _source;

        public string Problem { get; private set; } = "the texture could not be baked";

        public byte[]? ReadSource()
        {
            _source = readAsset(key + ".dds");
            if (_source == null) Problem = $"'{key}.dds' is not in the game data";
            return _source;
        }

        public bool OutputIntact() => File.Exists(abs) && new FileInfo(abs).Length > 0;

        public bool Bake()
        {
            var (stex, error) = bakeTexture(_source!, key + ".stex");
            if (stex is not { Length: > 0 })
            {
                Problem = error;
                return false;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(abs)!);
            ProcessTemp.WriteThenMove(abs, temp => File.WriteAllBytes(temp, stex));
            return true;
        }
    }
}
