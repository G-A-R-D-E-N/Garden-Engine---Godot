using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Editor.Studio;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Worldbuilding;

public enum TerrainBrushMode
{
    Raise,
    Lower,
    Smooth,
    Flatten,
    Noise,
    PaintTexture,
    VertexColor,
}

public sealed record TerrainQuadrantValidation(
    bool IsValid,
    IReadOnlyList<int> LayerCountsByQuadrant,
    IReadOnlyList<string> Warnings);

public sealed record TerrainVertexDelta(
    int Index,
    float OldHeight,
    float NewHeight,
    byte OldR,
    byte OldG,
    byte OldB,
    byte NewR,
    byte NewG,
    byte NewB);

public sealed record TerrainLayerDelta(
    int Quadrant,
    FormKey TextureKey,
    bool Added);

/// <summary>
/// Undoable command representing a single landscape sculpt, paint, or vertex-color stroke.
/// </summary>
public sealed class TerrainStrokeCommand : IStudioEditCommand
{
    private readonly TerrainCellGrid _grid;
    private readonly IReadOnlyList<TerrainVertexDelta> _vertexDeltas;
    private readonly IReadOnlyList<TerrainLayerDelta> _layerDeltas;

    public string Description { get; }

    public TerrainStrokeCommand(
        TerrainCellGrid grid,
        string description,
        IReadOnlyList<TerrainVertexDelta> vertexDeltas,
        IReadOnlyList<TerrainLayerDelta> layerDeltas)
    {
        _grid = grid ?? throw new ArgumentNullException(nameof(grid));
        Description = string.IsNullOrWhiteSpace(description) ? "Terrain stroke" : description;
        _vertexDeltas = vertexDeltas ?? Array.Empty<TerrainVertexDelta>();
        _layerDeltas = layerDeltas ?? Array.Empty<TerrainLayerDelta>();
    }

    public int AffectedVertexCount => _vertexDeltas.Count;
    public int AffectedLayerCount => _layerDeltas.Count;

    public void Apply()
    {
        foreach (var delta in _vertexDeltas)
        {
            _grid.SetHeightRaw(delta.Index, delta.NewHeight);
            _grid.SetColorRaw(delta.Index, delta.NewR, delta.NewG, delta.NewB);
        }
        foreach (var layer in _layerDeltas)
        {
            if (layer.Added)
                _grid.AddTextureLayerRaw(layer.Quadrant, layer.TextureKey);
            else
                _grid.RemoveTextureLayerRaw(layer.Quadrant, layer.TextureKey);
        }
    }

    public void Undo()
    {
        for (int i = _layerDeltas.Count - 1; i >= 0; i--)
        {
            var layer = _layerDeltas[i];
            if (layer.Added)
                _grid.RemoveTextureLayerRaw(layer.Quadrant, layer.TextureKey);
            else
                _grid.AddTextureLayerRaw(layer.Quadrant, layer.TextureKey);
        }
        foreach (var delta in _vertexDeltas)
        {
            _grid.SetHeightRaw(delta.Index, delta.OldHeight);
            _grid.SetColorRaw(delta.Index, delta.OldR, delta.OldG, delta.OldB);
        }
    }
}

/// <summary>
/// 33x33 LAND cell grid storing vertex heights, RGB vertex colors, and per-quadrant texture layers.
/// </summary>
public sealed class TerrainCellGrid
{
    public const int GridSize = 33;
    public const int VertexCount = GridSize * GridSize;
    public const int QuadrantCount = 4;
    public const int MaxTextureLayersPerQuadrant = 6;

    private readonly float[] _heights = new float[VertexCount];
    private readonly byte[] _colors = new byte[VertexCount * 3];
    private readonly List<FormKey>[] _quadrantLayers;

    public event Action? Changed;

    public TerrainCellGrid()
    {
        _quadrantLayers = new List<FormKey>[QuadrantCount];
        for (int q = 0; q < QuadrantCount; q++)
            _quadrantLayers[q] = new List<FormKey>();
        Array.Fill(_colors, (byte)255);
    }

    public static int IndexOf(int x, int y) => y * GridSize + x;

    public static int QuadrantOf(int x, int y)
    {
        int qx = x >= 16 ? 1 : 0;
        int qy = y >= 16 ? 1 : 0;
        return qy * 2 + qx;
    }

    public float GetHeight(int x, int y)
    {
        ValidateCoord(x, y);
        return _heights[IndexOf(x, y)];
    }

    public void SetHeight(int x, int y, float height)
    {
        ValidateCoord(x, y);
        _heights[IndexOf(x, y)] = height;
        Changed?.Invoke();
    }

    public (byte R, byte G, byte B) GetColor(int x, int y)
    {
        ValidateCoord(x, y);
        int c = IndexOf(x, y) * 3;
        return (_colors[c], _colors[c + 1], _colors[c + 2]);
    }

    public void SetColor(int x, int y, byte r, byte g, byte b)
    {
        ValidateCoord(x, y);
        int c = IndexOf(x, y) * 3;
        _colors[c] = r;
        _colors[c + 1] = g;
        _colors[c + 2] = b;
        Changed?.Invoke();
    }

    public IReadOnlyList<FormKey> GetQuadrantTextures(int quadrant)
    {
        ValidateQuadrant(quadrant);
        return _quadrantLayers[quadrant];
    }

    public bool TryAddQuadrantTexture(int quadrant, FormKey textureKey)
    {
        ValidateQuadrant(quadrant);
        if (_quadrantLayers[quadrant].Contains(textureKey))
            return false;
        _quadrantLayers[quadrant].Add(textureKey);
        Changed?.Invoke();
        return true;
    }

    public TerrainQuadrantValidation ValidateQuadrantTextures()
    {
        var counts = new int[QuadrantCount];
        var warnings = new List<string>();
        for (int q = 0; q < QuadrantCount; q++)
        {
            counts[q] = _quadrantLayers[q].Count;
            if (counts[q] > MaxTextureLayersPerQuadrant)
            {
                warnings.Add(
                    $"Quadrant {q} has {counts[q]} texture layers (exceeds budget of {MaxTextureLayersPerQuadrant}).");
            }
        }
        return new TerrainQuadrantValidation(warnings.Count == 0, counts, warnings);
    }

    public TerrainStrokeCommand CreateStroke(int centerX, int centerY, TerrainBrushModel brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        ValidateCoord(centerX, centerY);

        var vertexDeltas = new List<TerrainVertexDelta>();
        var layerDeltas = new List<TerrainLayerDelta>();
        var touchedQuadrants = new HashSet<int>();

        float radius = MathF.Max(0.5f, brush.Radius);
        float radiusSq = radius * radius;
        int minX = Math.Max(0, (int)MathF.Floor(centerX - radius));
        int maxX = Math.Min(GridSize - 1, (int)MathF.Ceiling(centerX + radius));
        int minY = Math.Max(0, (int)MathF.Floor(centerY - radius));
        int maxY = Math.Min(GridSize - 1, (int)MathF.Ceiling(centerY + radius));

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                float dx = x - centerX;
                float dy = y - centerY;
                float distSq = dx * dx + dy * dy;
                if (distSq > radiusSq)
                    continue;

                float t = MathF.Sqrt(distSq) / radius;
                float weight = ComputeFalloffWeight(t, brush.Falloff) * brush.Strength;
                int idx = IndexOf(x, y);
                float oldH = _heights[idx];
                float newH = oldH;
                int c = idx * 3;
                byte oldR = _colors[c];
                byte oldG = _colors[c + 1];
                byte oldB = _colors[c + 2];
                byte newR = oldR;
                byte newG = oldG;
                byte newB = oldB;

                if (brush.Mode == TerrainBrushMode.Raise)
                {
                    newH = oldH + weight * 16f;
                }
                else if (brush.Mode == TerrainBrushMode.Lower)
                {
                    newH = oldH - weight * 16f;
                }
                else if (brush.Mode == TerrainBrushMode.Flatten)
                {
                    newH = oldH + (brush.FlattenTargetHeight - oldH) * Math.Clamp(weight, 0f, 1f);
                }
                else if (brush.Mode == TerrainBrushMode.Smooth)
                {
                    float avg = SampleNeighborAverage(x, y);
                    newH = oldH + (avg - oldH) * Math.Clamp(weight, 0f, 1f);
                }
                else if (brush.Mode == TerrainBrushMode.Noise)
                {
                    float n = MathF.Sin(x * 12.9898f + y * 78.233f) * 43758.5453f;
                    float frac = n - MathF.Floor(n);
                    newH = oldH + (frac - 0.5f) * 2f * weight * 16f;
                }
                else if (brush.Mode == TerrainBrushMode.VertexColor)
                {
                    float alpha = Math.Clamp(weight, 0f, 1f);
                    newR = LerpByte(oldR, brush.VertexColorR, alpha);
                    newG = LerpByte(oldG, brush.VertexColorG, alpha);
                    newB = LerpByte(oldB, brush.VertexColorB, alpha);
                }
                else if (brush.Mode == TerrainBrushMode.PaintTexture)
                {
                    touchedQuadrants.Add(QuadrantOf(x, y));
                }

                if (brush.Mode != TerrainBrushMode.PaintTexture &&
                    (MathF.Abs(newH - oldH) > 1e-5f || newR != oldR || newG != oldG || newB != oldB))
                {
                    vertexDeltas.Add(new TerrainVertexDelta(idx, oldH, newH, oldR, oldG, oldB, newR, newG, newB));
                }
            }
        }

        if (brush.Mode == TerrainBrushMode.PaintTexture && brush.SelectedTextureFormKey.HasValue)
        {
            var texKey = brush.SelectedTextureFormKey.Value;
            foreach (int q in touchedQuadrants.OrderBy(static x => x))
            {
                if (!_quadrantLayers[q].Contains(texKey))
                    layerDeltas.Add(new TerrainLayerDelta(q, texKey, Added: true));
            }
        }

        return new TerrainStrokeCommand(this, $"{brush.Mode} at ({centerX},{centerY})", vertexDeltas, layerDeltas);
    }

    internal void SetHeightRaw(int index, float height)
    {
        _heights[index] = height;
    }

    internal void SetColorRaw(int index, byte r, byte g, byte b)
    {
        int c = index * 3;
        _colors[c] = r;
        _colors[c + 1] = g;
        _colors[c + 2] = b;
    }

    internal void AddTextureLayerRaw(int quadrant, FormKey textureKey)
    {
        if (!_quadrantLayers[quadrant].Contains(textureKey))
            _quadrantLayers[quadrant].Add(textureKey);
    }

    internal void RemoveTextureLayerRaw(int quadrant, FormKey textureKey)
    {
        _quadrantLayers[quadrant].Remove(textureKey);
    }

    private float SampleNeighborAverage(int x, int y)
    {
        float sum = 0f;
        int count = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx;
                int ny = y + dy;
                if (nx >= 0 && nx < GridSize && ny >= 0 && ny < GridSize)
                {
                    sum += _heights[IndexOf(nx, ny)];
                    count++;
                }
            }
        }
        return count > 0 ? sum / count : _heights[IndexOf(x, y)];
    }

    private static float ComputeFalloffWeight(float normalizedDistance, float falloff)
    {
        float t = Math.Clamp(normalizedDistance, 0f, 1f);
        float p = Math.Clamp(falloff, 0.1f, 4f);
        return MathF.Pow(1f - t, p);
    }

    private static byte LerpByte(byte a, byte b, float t) =>
        (byte)Math.Clamp((int)MathF.Round(a + (b - a) * t), 0, 255);

    private static void ValidateCoord(int x, int y)
    {
        if (x < 0 || x >= GridSize)
            throw new ArgumentOutOfRangeException(nameof(x), x, $"X must be in [0, {GridSize - 1}].");
        if (y < 0 || y >= GridSize)
            throw new ArgumentOutOfRangeException(nameof(y), y, $"Y must be in [0, {GridSize - 1}].");
    }

    private static void ValidateQuadrant(int quadrant)
    {
        if (quadrant < 0 || quadrant >= QuadrantCount)
            throw new ArgumentOutOfRangeException(nameof(quadrant), quadrant, $"Quadrant must be in [0, {QuadrantCount - 1}].");
    }
}

/// <summary>
/// Pure C# landscape sculpt and texture-paint brush state.
/// </summary>
public sealed class TerrainBrushModel
{
    public TerrainBrushMode Mode { get; set; } = TerrainBrushMode.Raise;
    public float Radius { get; set; } = 3f;
    public float Strength { get; set; } = 0.5f;
    public float Falloff { get; set; } = 1.0f;
    public float FlattenTargetHeight { get; set; }
    public FormKey? SelectedTextureFormKey { get; set; }
    public byte VertexColorR { get; set; } = 255;
    public byte VertexColorG { get; set; } = 255;
    public byte VertexColorB { get; set; } = 255;

    public TerrainCellGrid Grid { get; } = new();

    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    public TerrainStrokeCommand ApplyStroke(int centerX, int centerY, EditJournal? journal = null)
    {
        var command = Grid.CreateStroke(centerX, centerY, this);
        if (journal != null)
            journal.Execute(command);
        else
            command.Apply();
        Changed?.Invoke();
        return command;
    }
}
