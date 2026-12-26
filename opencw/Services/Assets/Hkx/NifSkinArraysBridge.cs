namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr;
using GodotDict = Godot.Collections.Dictionary;

public sealed record NifSkinArrays(Vector3[] Vertices, int[] Tris, Vector3[]? Normals, float[]? Tangents, Vector2[]? Uvs, Color[]? Colors);

public static class NifSkinArraysBridge
{
    public const string BuildSkinnedPartsMethod = "build_skinned_parts_v1";

    public const string MissingMethodError =
        "GardenTextureBaker.build_skinned_parts_v1 is not available in this Godot binary. " +
        "Update the Godot engine to a build containing it (the C# skinned mesh array builder has been removed).";

    private static readonly Lazy<bool> _hasBuildSkinnedParts =
        new(() => GardenBakerConverterBridge.ProbeBakerMethod(BuildSkinnedPartsMethod));

    public static bool SupportsBuildSkinnedParts() => _hasBuildSkinnedParts.Value;

    public static Dictionary<string, object> BuildPartEntries(PlainNifPart part, float[] positions)
    {
        var dict = new Dictionary<string, object>(6, StringComparer.Ordinal)
        {
            ["positions"] = positions,
            ["indices"] = part.Indices,
        };
        if (part.Normals != null) dict["normals"] = part.Normals;
        if (part.Tangents != null) dict["tangents"] = part.Tangents;
        if (part.Uv0 != null) dict["uv0"] = part.Uv0;
        if (part.Colors != null) dict["colors"] = part.Colors;
        return dict;
    }

    public static Dictionary<string, object> BuildSpecEntries(IReadOnlyList<PlainNifPart> parts, IReadOnlyList<float[]?> positions)
    {
        var entries = new List<Dictionary<string, object>>(parts.Count);
        for (int i = 0; i < parts.Count; i++)
            entries.Add(positions[i] is { } pos ? BuildPartEntries(parts[i], pos) : new Dictionary<string, object>(0));
        return new Dictionary<string, object>(1, StringComparer.Ordinal) { ["parts"] = entries };
    }

    public static NifSkinArrays?[] Build(IReadOnlyList<PlainNifPart> parts, IReadOnlyList<float[]?> positions, Func<bool>? supportsProbe = null)
    {
        if (positions.All(p => p is null)) return new NifSkinArrays?[parts.Count];
        if (!(supportsProbe?.Invoke() ?? SupportsBuildSkinnedParts()))
            throw new NotSupportedException(MissingMethodError);
        var spec = GardenBakerConverterBridge.ToGodotDict(BuildSpecEntries(parts, positions));
        var baker = Engine.GetSingleton(GardenBakerConverterBridge.BakerSingletonName);
        using var raw = baker.Call(BuildSkinnedPartsMethod, spec).AsGodotDictionary();
        return ParseResult(raw, parts.Count);
    }

    internal static NifSkinArrays?[] ParseResult(GodotDict raw, int expectedParts)
    {
        if (!raw.TryGetValue("ok", out var ok) || !ok.AsBool() || !raw.TryGetValue("parts", out var partsVar))
            throw new InvalidDataException("GardenTextureBaker.build_skinned_parts_v1 rejected the NIF part arrays.");
        var built = partsVar.AsGodotArray();
        if (built.Count != expectedParts)
            throw new InvalidDataException($"GardenTextureBaker.build_skinned_parts_v1 returned {built.Count} part(s) for {expectedParts}.");
        var result = new NifSkinArrays?[expectedParts];
        for (int i = 0; i < expectedParts; i++)
        {
            var part = built[i].AsGodotDictionary();
            if (part.Count > 0) result[i] = ParsePart(part);
        }
        return result;
    }

    private static NifSkinArrays ParsePart(GodotDict part) =>
        new(part["vertices"].AsVector3Array(), part["tris"].AsInt32Array(),
            part.TryGetValue("normals", out var normals) ? normals.AsVector3Array() : null,
            part.TryGetValue("tangents", out var tangents) ? tangents.AsFloat32Array() : null,
            part.TryGetValue("uvs", out var uvs) ? uvs.AsVector2Array() : null,
            part.TryGetValue("colors", out var colors) ? colors.AsColorArray() : null);
}
