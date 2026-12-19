namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public sealed class RecordDecals : IDecalRecords
{
    private readonly IRecordReader _reader;
    private readonly Func<string, TextureSetInfo?>? _textureSet;
    private readonly Dictionary<string, DecalSpec?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public RecordDecals(IRecordReader reader)
        : this(reader, null)
    {
    }

    public RecordDecals(IRecordReader reader, Func<string, TextureSetInfo?>? textureSet)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _textureSet = textureSet;
    }

    public DecalPoolSettings PoolSettings => DecalPoolSettings.Read(name => GmstSettings.FloatValue(_reader, name));

    public string? TextureSetOf(string recordKey)
    {
        if (string.IsNullOrWhiteSpace(recordKey)) return null;
        return Link(recordKey, "IPCT\\TextureSet")
            ?? Link(recordKey, "IPCT\\DecalTextureSet")
            ?? Link(recordKey, "TXST\\TextureSet");
    }

    public DecalSpec? ForImpact(string impactKey) => ForImpact(impactKey, DecalKind.Impact);

    public DecalSpec? ForImpact(string impactKey, DecalKind kind)
    {
        if (string.IsNullOrWhiteSpace(impactKey)) return null;
        if (_reader.Signature(impactKey) != "IPCT") return null;
        var txstKey = TextureSetOf(impactKey);
        if (txstKey is null) return null;
        var spec = ForStatic(txstKey);
        if (spec is null) return null;
        var range = ReadRange(impactKey);
        return spec with
        {
            Kind = kind,
            Range = range ?? spec.Range,
            Flags = FlagsOr(_reader.Scalar(impactKey, "IPCT\\DecalFlags"), spec.Flags),
        };
    }

    public DecalSpec? ForStatic(string txstKey)
    {
        if (string.IsNullOrWhiteSpace(txstKey)) return null;
        if (_cache.TryGetValue(txstKey, out var cached)) return cached;
        var spec = Read(txstKey);
        _cache[txstKey] = spec;
        return spec;
    }

    private DecalSpec? Read(string txstKey)
    {
        if (_reader.Signature(txstKey) != "TXST") return null;
        TextureSetInfo? set = _textureSet?.Invoke(txstKey);
        string? diffuse = Clean(set?.Textures.ElementAtOrDefault(0) ?? Text(txstKey, "TXST\\DiffuseTexture"));
        string? normal = Clean(set?.Textures.ElementAtOrDefault(1) ?? Text(txstKey, "TXST\\NormalTexture"));
        string? material = Clean(set?.Material);
        if (diffuse is null && material is null) return null;
        IReadOnlyList<float> decal = set?.Decal ?? [];
        float width = At(decal, 0, Float(Field(txstKey, "TXST\\DecalWidth")));
        float height = At(decal, 2, Float(Field(txstKey, "TXST\\DecalHeight")));
        float depth = 0f;
        float shininess = 0f;
        float parallax = 0f;
        uint flags = FlagsOr(Field(txstKey, "TXST\\Flags"), 0);
        var color = ReadColor(txstKey, set);
        return new DecalSpec(
            txstKey, diffuse, normal, material, DecalKind.Static,
            width, height, depth, shininess, parallax, flags, color, null);
    }

    private (float MinWidth, float MaxWidth, float MinHeight, float MaxHeight, float MinDepth, float MaxDepth, (float R, float G, float B)? MinColor, (float R, float G, float B)? MaxColor, uint PlacementFlags)? ReadRange(string impactKey)
    {
        float minW = Float(Field(impactKey, "IPCT\\MinWidth"));
        float maxW = Float(Field(impactKey, "IPCT\\MaxWidth"));
        float minH = Float(Field(impactKey, "IPCT\\MinHeight"));
        float maxH = Float(Field(impactKey, "IPCT\\MaxHeight"));
        float depth = Float(Field(impactKey, "IPCT\\Depth"));
        var color = ReadImpactColor(impactKey);
        if (minW <= 0 && maxW <= 0 && minH <= 0 && maxH <= 0 && depth <= 0 && color is null) return null;
        return (minW, maxW, minH, maxH, depth, depth, color, color, 0u);
    }

    private (float R, float G, float B)? ReadImpactColor(string impactKey) =>
        Byte(Field(impactKey, "IPCT\\DecalColorRed")) is { } r
        && Byte(Field(impactKey, "IPCT\\DecalColorGreen")) is { } g
        && Byte(Field(impactKey, "IPCT\\DecalColorBlue")) is { } b
            ? (r, g, b)
            : null;

    private static float? Byte(string? text) =>
        byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value / (float)byte.MaxValue : null;

    private (float R, float G, float B)? ReadColor(string txstKey, TextureSetInfo? set)
    {
        var fromSet = set?.Decal;
        if (fromSet is { Count: >= 8 })
        {
            return ColorAt(fromSet, 5);
        }
        return ReadColorAt(txstKey, "TXST\\DecalColor");
    }

    private (float R, float G, float B)? ReadColorAt(string id, string path)
    {
        string? text = Field(id, path);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length >= 3
            && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
            && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)
            && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
            && float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b))
        {
            return (r, g, b);
        }
        return null;
    }

    private static (float R, float G, float B)? ColorAt(IReadOnlyList<float> values, int index)
    {
        if (values.Count < index + 3) return null;
        float r = values[index];
        float g = values[index + 1];
        float b = values[index + 2];
        return float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b) ? (r, g, b) : null;
    }

    private string? Link(string id, string path) => RecordRows.Format(_reader.Scalar(id, path));

    private string? Field(string id, string path)
    {
        var schemaPath = SchemaPath(_reader.Signature(id) ?? string.Empty, path);
        return _reader.Scalar(id, schemaPath ?? path);
    }

    private string? Text(string id, string path)
    {
        var schemaPath = SchemaPath(_reader.Signature(id) ?? string.Empty, path);
        return _reader.Text(id, schemaPath ?? path) ?? _reader.Scalar(id, schemaPath ?? path);
    }

    private static string? SchemaPath(string signature, string wanted)
    {
        try
        {
            foreach (var entry in RecordFieldSchemaEx.For(signature))
            {
                if (string.Equals(entry.Path, wanted, StringComparison.OrdinalIgnoreCase)) return entry.Path;
            }
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException or DllNotFoundException)
        {
            return null;
        }
        return null;
    }

    private static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var cleaned = path.Trim('\0', ' ', '"');
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static float At(IReadOnlyList<float> values, int index, float fallback) =>
        values.Count > index && float.IsFinite(values[index]) ? values[index] : fallback;

    private static float Float(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : 0f;

    private static uint FlagsOr(string? text, uint fallback) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
}
