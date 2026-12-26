using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

internal static class RadicleClothVisuals
{
    internal static NpcVisual? TryVisual(Func<Record, ushort, ulong, NpcVisual> visualFor, Record npc, ushort level, ulong seed, out NpcVisual visual)
    {
        try { visual = visualFor(npc, level, seed); return visual; }
        catch (Exception e) when (RadicleClothHairLog.IsRadicleFailure(e)) { RadicleClothHairLog.LogLoadFailure("visual", e); visual = default!; return null; }
    }

    internal static ClothAssetPart? FirstClothPart(NpcVisual visual)
    {
        foreach (var part in ClothParts(visual)) return part;
        return null;
    }

    internal static IEnumerable<ClothAssetPart> ClothParts(NpcVisual visual) =>
        ClothParts(visual.Parts.Select(part => part.MeshEntry));

    internal static IEnumerable<ClothAssetPart> ClothParts(IEnumerable<string?> meshEntries)
    {
        foreach (var entry in meshEntries)
        {
            string mesh = entry ?? string.Empty;
            if (!ClothAssetSourceBase.IsSafeEntry(mesh)) continue;
            var classification = ClothMaterialClassifier.ClassifyOutfitSurface(mesh, null, null);
            if (!classification.IsCloth) continue;
            yield return new ClothAssetPart(mesh, null, null, classification);
        }
    }
}
