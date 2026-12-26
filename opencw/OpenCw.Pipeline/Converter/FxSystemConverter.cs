using System;
using System.Collections.Generic;
using System.Text.Json;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public sealed record FxEmitterSpec(
    int Block,
    string Type,
    string Name,
    bool Active,
    double Speed,
    double SpeedVariation,
    double Declination,
    double DeclinationVariation,
    double PlanarAngle,
    double PlanarAngleVariation,
    double[] InitialColor,
    double InitialRadius,
    double RadiusVariation,
    double LifeSpan,
    double LifeSpanVariation,
    double[] Dimensions);

public sealed record FxModifierSpec(
    int Block,
    string Type,
    string Name,
    double Order,
    bool Active,
    IReadOnlyDictionary<string, double[]> Parameters);

public sealed record FxSystemSpec(
    int Block,
    string Type,
    string Name,
    bool WorldSpace,
    int MaxVertices,
    int ActiveCount,
    double[] Translation,
    double Scale,
    IReadOnlyList<FxEmitterSpec> Emitters,
    IReadOnlyList<FxModifierSpec> Modifiers,
    IReadOnlyList<int> MasterChildSystems,
    int ShaderProperty = -1,
    int AlphaProperty = -1,
    double NearBegin = 0,
    double NearEnd = 0,
    double FarBegin = 0,
    double FarEnd = 0,
    double[]? SubtextureOffsets = null);

public sealed record FxNifConversionResult(
    string SourcePath,
    int RawBlockCount,
    IReadOnlyList<FxSystemSpec> Systems,
    IReadOnlyList<FxModifierSpec> StandaloneModifiers);

public sealed record FxAddOnHostSpec(
    uint? NodeIndex,
    FormKey? Light,
    string? ModelPath,
    ushort? MasterParticleCap,
    ushort? Flags,
    FxNifConversionResult? Particles);

public sealed record FxEffectHostSpec(
    string Signature,
    string EditorId,
    string? ModelPath,
    IReadOnlyDictionary<string, double[]> Fields,
    IReadOnlyList<EffectLinkEntry> Links,
    IReadOnlyDictionary<string, string> Texts);

public static class FxSystemConverter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> SystemTypes = new(StringComparer.Ordinal)
    {
        "NiParticleSystem",
        "BSStripParticleSystem",
        "NiMeshParticleSystem",
        "BSMasterParticleSystem",
    };

    private static readonly HashSet<string> EmitterTypes = new(StringComparer.Ordinal)
    {
        "NiPSysBoxEmitter",
        "NiPSysCylinderEmitter",
        "NiPSysSphereEmitter",
        "NiPSysMeshEmitter",
        "NiPSysVolumeEmitter",
    };

    public static FxNifConversionResult ConvertNif(ReadOnlySpan<byte> nifBytes, string sourcePath)
    {
        var blocks = NifParticles.Read(nifBytes);
        return ConvertBlocks(blocks, sourcePath);
    }

    public static FxNifConversionResult ConvertBlocks(IReadOnlyList<NifParticleBlockInfo> blocks, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        var byBlock = new Dictionary<int, NifParticleBlockInfo>(blocks.Count);
        for (int i = 0; i < blocks.Count; i++)
            byBlock.Add(blocks[i].Block, blocks[i]);
        var attached = new HashSet<int>();
        var systems = new List<FxSystemSpec>();

        foreach (var block in blocks)
        {
            if (!SystemTypes.Contains(block.Type)) continue;
            attached.Add(block.Block);
            systems.Add(BuildSystem(block, byBlock, attached));
        }

        var standalone = new List<FxModifierSpec>();
        foreach (var block in blocks)
        {
            if (attached.Contains(block.Block) || !block.Fields.ContainsKey("order")) continue;
            standalone.Add(BuildModifier(block));
        }

        return new FxNifConversionResult(sourcePath, blocks.Count, systems, standalone);
    }

    public static FxAddOnHostSpec ConvertAddOnNode(
        RadicleEnvironment env,
        Record record,
        Func<string, byte[]?>? readNifBytes = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        var info = env.AddOnNode(record);
        FxNifConversionResult? particles = null;
        if (readNifBytes != null && !string.IsNullOrWhiteSpace(info.Model))
        {
            var nifBytes = readNifBytes(info.Model);
            if (nifBytes is { Length: > 0 })
                particles = ConvertNif(nifBytes, info.Model);
        }
        return new FxAddOnHostSpec(info.NodeIndex, info.Light, info.Model, info.MasterParticleCap, info.Flags, particles);
    }

    public static FxEffectHostSpec ConvertEffectRecord(RadicleEnvironment env, Record record)
    {
        ArgumentNullException.ThrowIfNull(env);
        var decoded = env.DecodeEffectRecord(record);
        var modelPath = decoded.Texts.TryGetValue("model", out var model) ? model : null;
        return new FxEffectHostSpec(decoded.Signature, decoded.EditorId, modelPath, decoded.Fields, decoded.Links, decoded.Texts);
    }

    public static string Serialize(FxNifConversionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    public static FxNifConversionResult Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<FxNifConversionResult>(json, JsonOptions)
            ?? throw new InvalidOperationException("Failed to deserialize FxNifConversionResult.");
    }

    private static FxSystemSpec BuildSystem(
        NifParticleBlockInfo block,
        IReadOnlyDictionary<int, NifParticleBlockInfo> byBlock,
        HashSet<int> attached)
    {
        var maxVertices = 0;
        var activeCount = 0;
        double[]? subtextureOffsets = null;
        var dataRef = IntVal(block, "data", -1);
        if (dataRef >= 0 && byBlock.TryGetValue(dataRef, out var dataBlock))
        {
            attached.Add(dataBlock.Block);
            maxVertices = IntVal(dataBlock, "max_vertices", 0);
            activeCount = IntVal(dataBlock, "active_count", 0);
            subtextureOffsets = Vec(dataBlock, "subtexture_offsets");
        }

        var emitters = new List<FxEmitterSpec>();
        var modifiers = new List<FxModifierSpec>();
        foreach (var modIndex in Vec(block, "modifiers"))
        {
            var modId = checked((int)modIndex);
            if (modId < 0 || !byBlock.TryGetValue(modId, out var modBlock)) continue;
            attached.Add(modId);
            if (EmitterTypes.Contains(modBlock.Type))
                emitters.Add(BuildEmitter(modBlock));
            else
                modifiers.Add(BuildModifier(modBlock));
        }

        modifiers.Sort((a, b) => a.Order.CompareTo(b.Order));

        var childSystems = new List<int>();
        foreach (var childIndex in Vec(block, "particle_systems"))
            childSystems.Add(checked((int)childIndex));

        return new FxSystemSpec(
            block.Block,
            block.Type,
            block.Name,
            Num(block, "world_space", 0) != 0,
            maxVertices,
            activeCount,
            Vec(block, "translation"),
            Num(block, "scale", 1.0),
            emitters,
            modifiers,
            childSystems,
            IntVal(block, "shader_property", -1),
            IntVal(block, "alpha_property", -1),
            Num(block, "near_begin", 0),
            Num(block, "near_end", 0),
            Num(block, "far_begin", 0),
            Num(block, "far_end", 0),
            subtextureOffsets);
    }

    private static FxEmitterSpec BuildEmitter(NifParticleBlockInfo block)
    {
        var dims = block.Type switch
        {
            "NiPSysBoxEmitter" => new[] { Num(block, "width", 0), Num(block, "height", 0), Num(block, "depth", 0) },
            "NiPSysCylinderEmitter" => new[] { Num(block, "radius", 0), Num(block, "height", 0) },
            "NiPSysSphereEmitter" => new[] { Num(block, "radius", 0) },
            _ => Array.Empty<double>(),
        };

        return new FxEmitterSpec(
            block.Block,
            block.Type,
            block.Name,
            Num(block, "active", 1) != 0,
            Num(block, "speed", 0),
            Num(block, "speed_variation", 0),
            Num(block, "declination", 0),
            Num(block, "declination_variation", 0),
            Num(block, "planar_angle", 0),
            Num(block, "planar_angle_variation", 0),
            Vec(block, "initial_color"),
            Num(block, "initial_radius", 1),
            Num(block, "radius_variation", 0),
            Num(block, "life_span", 1),
            Num(block, "life_span_variation", 0),
            dims);
    }

    private static FxModifierSpec BuildModifier(NifParticleBlockInfo block)
    {
        var parameters = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var (key, values) in block.Fields)
        {
            if (key is "order" or "target" or "active") continue;
            parameters[key] = CopyValues(values);
        }
        return new FxModifierSpec(
            block.Block,
            block.Type,
            block.Name,
            Num(block, "order", 0),
            Num(block, "active", 1) != 0,
            parameters);
    }

    private static double Num(NifParticleBlockInfo block, string name, double fallback) =>
        block.Fields.TryGetValue(name, out var values) && values.Length > 0 ? values[0] : fallback;

    private static int IntVal(NifParticleBlockInfo block, string name, int fallback) =>
        block.Fields.TryGetValue(name, out var values) && values.Length > 0 ? checked((int)values[0]) : fallback;

    private static double[] Vec(NifParticleBlockInfo block, string name) =>
        block.Fields.TryGetValue(name, out var values) ? CopyValues(values) : Array.Empty<double>();

    private static double[] CopyValues(double[] values) =>
        values.Length == 0 ? Array.Empty<double>() : (double[])values.Clone();
}
