using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace OpenCommonwealth.UI.PipBoy;

public sealed record MapTerrainRead(Image Heights, MapBounds Rect, Image Water, Vector4 WaterArea, MapGroundLayout? Ground, MapTerrainGrid Grid);

public sealed record MapTerrainTexture(ImageTexture Heights, MapBounds Rect, ImageTexture Water, Vector4 WaterArea, MapGroundTiles? Ground, MapTerrainGrid Grid,
    Task<MapFeatureShapes?>? Features = null);

public sealed record MapFeatureShapes(MapBounds Rect, Vector2[] Points, Vector2[] Kinds);

public sealed class MapGroundTiles(MapGroundLayout layout)
{
    public const int Kept = 64;

    private readonly Dictionary<MapGroundLayout.Block, ImageTexture?> _tiles = new();
    private readonly Queue<MapGroundLayout.Block> _order = new();
    private IReadOnlyList<MapGroundLayout.Block> _wanted = [];
    private bool _loading;

    public event Action? TilesLoaded;

    public MapGroundLayout Layout => layout;

    public int Held => _tiles.Count(tile => tile.Value is not null);

    public bool Busy => _loading;

    public void Want(IReadOnlyList<MapGroundLayout.Block> wanted)
    {
        _wanted = wanted;
        NextTile();
    }

    public List<(MapGroundLayout.Block Block, ImageTexture Texture)> Shown()
    {
        var shown = new List<(MapGroundLayout.Block, ImageTexture)>();
        foreach (var block in _wanted)
            if (_tiles.GetValueOrDefault(block) is { } texture)
                shown.Add((block, texture));
        return shown;
    }

    private void NextTile()
    {
        if (_loading)
            return;
        foreach (var block in _wanted)
        {
            if (_tiles.ContainsKey(block))
                continue;
            _loading = true;
            Task.Run(() => ReadGroundTile(layout.File(block))).ContinueWith(read => Callable.From(() => StoreTile(block, read)).CallDeferred());
            return;
        }
    }

    private void StoreTile(MapGroundLayout.Block block, Task<Image?> read)
    {
        _loading = false;
        if (read.IsFaulted)
            GD.PushWarning($"[UI] world map ground {layout.File(block)} is unavailable: {read.Exception?.GetBaseException().Message}");
        using var image = read.IsCompletedSuccessfully ? read.Result : null;
        _tiles[block] = image is not null && !image.IsEmpty() ? ImageTexture.CreateFromImage(image) : null;
        _order.Enqueue(block);
        for (var left = _order.Count; _tiles.Count > Kept && left > 0; left--)
        {
            var old = _order.Dequeue();
            if (_wanted.Contains(old))
                _order.Enqueue(old);
            else
                _tiles.Remove(old);
        }
        TilesLoaded?.Invoke();
        NextTile();
    }

    private static Image? ReadGroundTile(string file)
    {
        if (TextureService.FindDataFile(file) is not { } found)
            return null;
        var bytes = found.Read();
        if (!LodTextureDds.TryParse(bytes, out var info))
            return null;
        var mips = LodTextureDds.FullMipCount(info.Width, info.Height);
        var whole = info.Mips >= mips;
        var length = LodTextureDds.ChainBytes(info.Width, info.Height, whole ? mips : 1, info.Format);
        return Image.CreateFromData(info.Width, info.Height, whole, info.Format == LodTextureFormat.Bc1 ? Image.Format.Dxt1 : Image.Format.Dxt5,
            bytes.AsSpan(info.DataOffset, length).ToArray());
    }
}
