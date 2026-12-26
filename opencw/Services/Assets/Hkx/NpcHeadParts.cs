using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

public static class NpcHeadParts
{
    // Constraint: record-named textures stay .dds asset paths; the resolver would also read host paths and materials.
    public static string AssetTexturePath(string path) => RigHairRecordResolver.NormalizeTextureEntry(path);

    public static bool IsSafeEntry(string entry) => RigHairRecordResolver.IsSafeEntry(entry);

    public static string NormalizeMeshEntry(string modelPath) => RigHairRecordResolver.NormalizeMeshEntry(modelPath);

    public static List<string> ResolveEntries(
        RadicleEnvironment env,
        Record npcRecord,
        NpcVisual visual,
        ushort level,
        ulong seed,
        Func<string, bool> entryExists,
        Action<string>? onUnsafeEntry = null) =>
        RigHairRecordResolver.ResolveHeadEntries(
            new HeadEntryRequest(RadicleRigHairRecordDoorway.Create(env), npcRecord, visual, level, seed, entryExists, onUnsafeEntry));

    public static IReadOnlyList<string> ResolveFallbackHeadEntries(
        RadicleEnvironment env,
        Record npcRecord,
        NpcVisual visual,
        ushort level,
        ulong seed) =>
        RigHairRecordResolver.ResolveFallbackHeadEntries(RadicleRigHairRecordDoorway.Create(env), npcRecord, level, seed);

    public static string? ResolveDisplayName(RadicleEnvironment env, StringTables? strings, FormKey key)
    {
        return RigHairRecordResolver.ResolveDisplayName(RadicleRigHairRecordDoorway.Create(env), strings, key);
    }

    public static bool IsInternalNodeName(string? name) => RigHairRecordResolver.IsInternalNodeName(name);

    public static Func<FormKey, TextureSetInfo?> TextureSetReader(RadicleEnvironment env) =>
        RigHairRecordResolver.TextureSetReader(RadicleRigHairRecordDoorway.Create(env));

    public static float[]? ResolveHairTint(ICharGenRecordDoorway doorway, FormKey npcKey) =>
        HairTintFromColorForm(doorway.ReadNpcHairColor(npcKey), doorway.HairRampColour);

    public static float[]? HairTintFromColorForm(ColorForm? color, Func<float, float[]?>? hairRamp) =>
        RigHairRecordResolver.HairTintFromColorForm(color, hairRamp);
}
