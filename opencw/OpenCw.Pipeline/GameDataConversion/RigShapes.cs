using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class RigShapes
{
    public static Fo4MaterialDef?[] Defs(PlainNifMesh mesh, string nifPath, ResolvedHeadPartTextures? textureSet = null,
        IReadOnlyDictionary<string, float[]>? nifHairTints = null, float? hairRemap = null)
    {
        var defs = new Fo4MaterialDef?[mesh.Parts.Length];
        for (int i = 0; i < mesh.Parts.Length; i++)
        {
            var part = mesh.Parts[i];
            if (part.Positions.Length == 0 || part.Indices.Length == 0 || part.Name.Contains("EditorMarker", StringComparison.OrdinalIgnoreCase))
                continue;
            var material = part.Material >= 0 && part.Material < mesh.Materials.Length ? mesh.Materials[part.Material] : null;
            var shape = MaterialResolver.ShapeMetadataFromPlain(part, material);
            if (nifHairTints != null) RigFaceRules.ApplyNifHairTint(shape, nifHairTints);
            RigFaceRules.ApplyHairRemap(shape, hairRemap);
            var def = MaterialResolver.Resolve(shape, nifPath);
            if (material?.Kind == RadicleNifMesh.KindLighting && Fo4HiddenShapeRules.DrawsNothing(def)) continue;
            if (textureSet != null) RigFaceRules.ApplyTextureSet(def, textureSet);
            RigFaceRules.ClampHeadHair(def);
            defs[i] = def;
        }
        return defs;
    }

    public static GardenBakerNpcShapeSpec[] Specs(PlainNifPart[] parts, IReadOnlyList<Dictionary<string, object?>?> materials, IReadOnlyList<Fo4MaterialDef?>? defs = null,
        IReadOnlyDictionary<int, BodySegmentTable>? segments = null) =>
        parts.Select((part, i) => new GardenBakerNpcShapeSpec
        {
            Hidden = materials[i] == null,
            DismemberCap = part.DismemberCap,
            Material = materials[i],
            NodeMetadata = Metadata(defs?[i], segments?.GetValueOrDefault(part.Block)),
        }).ToArray();

    private static Dictionary<string, object?>? Metadata(Fo4MaterialDef? def, BodySegmentTable? segments)
    {
        var metadata = new Dictionary<string, object?>();
        if (def != null && RigFaceRules.HeadHairLayer(def) is { } layer) metadata[RigFaceRules.HeadHairLayerMeta] = layer;
        if (segments != null) metadata[BodySegmentTable.MetaKey] = segments.ToFlat();
        return metadata.Count > 0 ? metadata : null;
    }
}
