using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr;
using GodotArray = Godot.Collections.Array;
using GodotDict = Godot.Collections.Dictionary;

namespace OpenCommonwealth;

public sealed record NpcRigPartSpec(
    string NifPath,
    byte[]? NifBytes = null,
    string? MaterialPath = null,
    string? BgsmOverride = null,
    bool IsHeadPart = false,
    float BodyWeight = 0f);

public sealed record NpcRigBatchSpec(
    string NpcKey,
    string OutputPath,
    string SkeletonPath,
    IReadOnlyList<NpcRigPartSpec> Parts,
    string Race,
    bool Female,
    float Scale = 1.0f,
    IReadOnlyList<Dictionary<string, object>>? SkeletonBones = null,
    float[]? SkinTint = null,
    float[]? HairTint = null,
    string? GodotScenePath = null,
    IReadOnlyDictionary<string, object>? NodeMetadata = null,
    Radicle.Interop.FormKey? FormKey = null);

public readonly record struct NpcRigBatchResult(
    int Baked,
    int Skipped,
    int Unbakeable,
    int ShapeSplitWarnings,
    string[] Errors,
    long ElapsedMs,
    string[]? BakedKeys = null,
    bool HasBakedKeys = false);

public static class NpcRigBatchBridge
{
    public const string BakerSingletonName = GardenBakerConverterBridge.BakerSingletonName;
    public const string BakeNpcRigsBatchMethod = "bake_npc_rigs_batch";

    public const string MissingMethodError =
        "GardenTextureBaker.bake_npc_rigs_batch is not available in this Godot binary. " +
        "Update the Godot engine to a build containing multi-threaded C++ GardenTextureBaker.bake_npc_rigs_batch " +
        "(single-threaded C# NPC rig baking fallback has been removed).";

    private static readonly Lazy<bool> _hasNpcRigBatch =
        new(() => GardenBakerConverterBridge.ProbeBakerMethod(BakeNpcRigsBatchMethod));

    public static bool SupportsNpcRigBatch() => _hasNpcRigBatch.Value;

    public static void EnsureSupported(Func<bool>? supportsProbe = null)
    {
        bool supported = supportsProbe != null ? supportsProbe() : SupportsNpcRigBatch();
        if (!supported)
            throw new NotSupportedException(MissingMethodError);
    }

    public static List<Dictionary<string, object>> BuildSkeletonBoneEntries(PlainSkeleton plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        var resolved = plain.ResolveBones();
        var bones = new List<Dictionary<string, object>>(resolved.Length);
        for (int i = 0; i < resolved.Length; i++)
        {
            var entry = resolved[i];
            bones.Add(new Dictionary<string, object>(3, StringComparer.Ordinal)
            {
                ["name"] = entry.Name,
                ["parent"] = entry.Parent,
                ["rest_transform"] = entry.RestTransform,
            });
        }
        return bones;
    }

    public static Dictionary<string, object> BuildPartEntries(NpcRigPartSpec part)
    {
        var dict = new Dictionary<string, object>(6, StringComparer.Ordinal)
        {
            ["nif_bytes"] = part.NifBytes is { Length: > 0 } ? part.NifBytes
                : GardenBakerConverterBridge.ReadBakerBytes(part.NifPath, nif: true),
            ["is_head_part"] = part.IsHeadPart,
            ["body_weight"] = part.BodyWeight,
        };
        if (!string.IsNullOrWhiteSpace(part.MaterialPath))
            dict["material_path"] = part.MaterialPath!;
        if (!string.IsNullOrWhiteSpace(part.BgsmOverride))
            dict["bgsm_override"] = part.BgsmOverride!;
        return dict;
    }

    public static Dictionary<string, object> BuildSpecEntries(NpcRigBatchSpec spec)
    {
        var parts = new List<Dictionary<string, object>>(spec.Parts.Count);
        for (int i = 0; i < spec.Parts.Count; i++)
            parts.Add(BuildPartEntries(spec.Parts[i]));

        var bones = new List<Dictionary<string, object>>(spec.SkeletonBones?.Count ?? 0);
        if (spec.SkeletonBones != null)
        {
            for (int i = 0; i < spec.SkeletonBones.Count; i++)
                bones.Add(spec.SkeletonBones[i]);
        }

        var dict = new Dictionary<string, object>(10, StringComparer.Ordinal)
        {
            ["npc_key"] = spec.NpcKey,
            ["output_path"] = spec.OutputPath,
            ["skeleton_path"] = spec.SkeletonPath,
            ["skeleton_bones"] = bones,
            ["parts"] = parts,
            ["race"] = spec.Race,
            ["female"] = spec.Female,
            ["scale"] = spec.Scale,
        };
        if (spec.SkinTint is { Length: >= 3 })
            dict["skin_tint"] = spec.SkinTint;
        if (spec.HairTint is { Length: >= 3 })
            dict["hair_tint"] = spec.HairTint;
        if (spec.NodeMetadata is { Count: > 0 })
            dict["node_metadata"] = new Dictionary<string, object>(spec.NodeMetadata, StringComparer.Ordinal);
        return dict;
    }

    public static NpcRigBatchResult ParseBatchResult(IReadOnlyDictionary<string, object> dict)
    {
        int baked = GardenBakerConverterBridge.ReadInt(dict, "baked");
        int skipped = GardenBakerConverterBridge.ReadInt(dict, "skipped");
        int unbakeable = GardenBakerConverterBridge.ReadInt(dict, "unbakeable");
        int shapeSplitWarnings = GardenBakerConverterBridge.ReadInt(dict, "shape_split_warnings");
        long elapsedMs = ReadLong(dict, "elapsed_ms");
        string[] errors = ReadStringArray(dict, "errors");
        bool hasBakedKeys = dict.ContainsKey("baked_keys");
        string[] bakedKeys = hasBakedKeys ? ReadStringArray(dict, "baked_keys") : Array.Empty<string>();
        return new NpcRigBatchResult(baked, skipped, unbakeable, shapeSplitWarnings, errors, elapsedMs, bakedKeys, hasBakedKeys);
    }

    public static NpcRigBatchResult BakeBatch(
        string radicleLibPath,
        IReadOnlyList<NpcRigBatchSpec> specs,
        int workers,
        Func<bool>? supportsProbe = null,
        Func<string, IReadOnlyList<Dictionary<string, object>>, int, IReadOnlyDictionary<string, object>>? invoker = null)
    {
        EnsureSupported(supportsProbe);
        if (string.IsNullOrWhiteSpace(radicleLibPath))
            throw new InvalidOperationException("Radicle native library path could not be resolved for C++ NPC rig baking.");
        if (specs.Count == 0)
            return new NpcRigBatchResult(0, 0, 0, 0, Array.Empty<string>(), 0);

        int maxThreads = Math.Max(0, workers);
        var entries = new List<Dictionary<string, object>>(specs.Count);
        for (int i = 0; i < specs.Count; i++)
            entries.Add(BuildSpecEntries(specs[i]));

        if (invoker != null)
            return ParseBatchResult(invoker(radicleLibPath, entries, maxThreads));

        var godotSpecs = new GodotArray();
        for (int i = 0; i < entries.Count; i++)
            godotSpecs.Add(GardenBakerConverterBridge.ToGodotDict(entries[i]));

        var baker = Engine.GetSingleton(BakerSingletonName);
        if (baker == null || !baker.HasMethod(BakeNpcRigsBatchMethod))
            throw new NotSupportedException(MissingMethodError);

        var raw = baker.Call(BakeNpcRigsBatchMethod, radicleLibPath, godotSpecs, maxThreads).AsGodotDictionary();
        return ParseBatchResult(ConvertGodotResult(raw));
    }

    private static Dictionary<string, object> ConvertGodotResult(GodotDict raw)
    {
        var result = new Dictionary<string, object>(raw.Count, StringComparer.Ordinal);
        foreach (var key in raw.Keys)
        {
            string k = key.AsString();
            var v = raw[key];
            result[k] = v.VariantType switch
            {
                Variant.Type.Int => v.AsInt64(),
                Variant.Type.Float => v.AsDouble(),
                Variant.Type.Bool => v.AsBool(),
                Variant.Type.String => v.AsString(),
                Variant.Type.PackedStringArray => v.AsStringArray(),
                Variant.Type.Array => ConvertStringArray(v.AsGodotArray()),
                _ => v.ToString(),
            };
        }
        return result;
    }

    private static string[] ConvertStringArray(GodotArray arr)
    {
        var list = new string[arr.Count];
        for (int i = 0; i < arr.Count; i++)
            list[i] = arr[i].AsString();
        return list;
    }

    private static long ReadLong(IReadOnlyDictionary<string, object> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val == null)
            return 0;
        return val switch
        {
            long l => l,
            int i => i,
            double d => (long)d,
            float f => (long)f,
            _ => 0,
        };
    }

    private static string[] ReadStringArray(IReadOnlyDictionary<string, object> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val == null)
            return Array.Empty<string>();
        if (val is string[] arr)
            return arr;
        if (val is IReadOnlyList<string> list)
        {
            var copy = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
                copy[i] = list[i];
            return copy;
        }
        return Array.Empty<string>();
    }
}
