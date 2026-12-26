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
    private const uint NoDecalData = 1u;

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

    public DecalLimits Limits => DecalLimits.Read(name => GmstSettings.FloatValue(_reader, name));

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
        if ((FlagsOr(Field(impactKey, "IPCT\\Flags"), 0) & NoDecalData) != 0) return null;
        var txstKey = TextureSetOf(impactKey);
        if (txstKey is null) return null;
        var spec = ForStatic(txstKey);
        if (spec is null) return null;

        float minW = Float(Field(impactKey, "IPCT\\MinWidth"));
        float maxW = Float(Field(impactKey, "IPCT\\MaxWidth"));
        if (minW <= 0 && maxW <= 0) (minW, maxW) = (spec.Width, Float(Field(txstKey, "TXST\\MaxWidth")));
        float minH = Float(Field(impactKey, "IPCT\\MinHeight"));
        float maxH = Float(Field(impactKey, "IPCT\\MaxHeight"));
        if (minH <= 0 && maxH <= 0) (minH, maxH) = (spec.Height, Float(Field(txstKey, "TXST\\MaxHeight")));
        if (minH <= 0 && maxH <= 0) (minH, maxH) = (minW, maxW);
        float depth = Float(Field(impactKey, "IPCT\\Depth"));
        if (depth <= 0) depth = spec.Depth;
        var color = ReadColor(impactKey, "IPCT\\DecalColorRed", "IPCT\\DecalColorGreen", "IPCT\\DecalColorBlue") ?? spec.Color;
        return spec with
        {
            Kind = kind,
            Color = color,
            Depth = depth,
            Shininess = FloatOr(Field(impactKey, "IPCT\\Shininess"), spec.Shininess),
            ParallaxScale = FloatOr(Field(impactKey, "IPCT\\ParallaxScale"), spec.ParallaxScale),
            Range = (minW, maxW, minH, maxH, depth, depth, color, color, 0u),
            Flags = FlagsOr(Field(impactKey, "IPCT\\DecalFlags"), spec.Flags),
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
        float width = At(decal, 0, Float(Field(txstKey, "TXST\\MinWidth")));
        float height = At(decal, 2, Float(Field(txstKey, "TXST\\MinHeight")));
        float depth = At(decal, 4, Float(Field(txstKey, "TXST\\Depth")));
        float shininess = At(decal, 5, Float(Field(txstKey, "TXST\\Shininess")));
        float parallax = Float(Field(txstKey, "TXST\\ParallaxScale"));
        uint flags = FlagsOr(Field(txstKey, "TXST\\DecalFlags"), 0);
        var color = ReadColor(txstKey, "TXST\\DecalColorRed", "TXST\\DecalColorGreen", "TXST\\DecalColorBlue");
        return new DecalSpec(
            txstKey, diffuse, normal, material, DecalKind.Static,
            width, height, depth, shininess, parallax, flags, color, null);
    }

    private (float R, float G, float B)? ReadColor(string id, string red, string green, string blue) =>
        Byte(Field(id, red)) is { } r
        && Byte(Field(id, green)) is { } g
        && Byte(Field(id, blue)) is { } b
            ? (r, g, b)
            : null;

    private static float? Byte(string? text) =>
        byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value / (float)byte.MaxValue : null;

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

    private static float FloatOr(string? text, float fallback) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : fallback;

    private static uint FlagsOr(string? text, uint fallback) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
}
