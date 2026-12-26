using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Hkx;

namespace OpenCommonwealth.Services.Materials;

public static partial class MaterialResolver
{
    public static void UseResolvedMaterial(PlainNifMesh mesh, string nifPath)
    {
        foreach (var part in mesh.Parts)
        {
            if (part.Material < 0 || part.Material >= mesh.Materials.Length) continue;
            var material = mesh.Materials[part.Material];
            var def = Resolve(ShapeMetadataFromPlain(part, material), nifPath);
            material.Textures[RadicleNifMesh.SlotDiffuse] = def.AlbedoPath;
            def.UvOffset.CopyTo(material.UvOffset, 0);
            def.UvScale.CopyTo(material.UvScale, 0);
        }
    }

    public static JObject ShapeFromPlain(PlainNifPart part, PlainNifMaterial? material)
    {
        var shape = ShapeMetadataFromPlain(part, material);
        shape["verts"] = Json(part.Positions);
        shape["tris"] = Json(part.Indices);
        shape["uvs"] = Json(part.Uv0 ?? System.Array.Empty<float>());
        if (part.Colors != null) shape["vertexColors"] = Json(part.Colors);
        return shape;
    }

    public static JObject ShapeMetadataFromPlain(PlainNifPart part, PlainNifMaterial? material)
    {
        var shape = new JObject
        {
            ["name"] = part.Name,
            ["effectShader"] = material?.Kind == RadicleNifMesh.KindEffect,
        };
        if (part.Skin != null) shape["skinned"] = true;
        if (part.Colors != null && part.Colors.Length > 0 && part.Colors.Length == part.Positions.Length / 3 * 4)
        {
            float min = 1f, max = 0f;
            for (int i = 0; i < part.Colors.Length; i += 4)
            {
                float r = part.Colors[i];
                if (r < min) min = r;
                if (r > max) max = r;
            }
            shape["_vertexRedMin"] = min;
            shape["_vertexRedMax"] = max;
        }
        if (material == null) return shape;

        var textures = new JArray();
        AddTexture(textures, SlotAlbedo, material.Textures[RadicleNifMesh.SlotDiffuse]);
        AddTexture(textures, SlotNormal, material.Textures[RadicleNifMesh.SlotNormal]);
        AddTexture(textures, SlotGlow, material.Textures[RadicleNifMesh.SlotGlow]);
        AddTexture(textures, SlotGreyscale, material.Textures[RadicleNifMesh.SlotGreyscale]);
        AddTexture(textures, SlotCube, material.Textures[RadicleNifMesh.SlotCubemap]);
        AddTexture(textures, SlotEnvMask, material.Textures[RadicleNifMesh.SlotEnvMask]);
        AddTexture(textures, SlotSmoothSpec, material.Textures[RadicleNifMesh.SlotSmoothSpec]);
        shape["textures"] = textures;

        var alpha = new JObject
        {
            ["blend"] = material.AlphaMode == RadicleNifMesh.AlphaBlend,
            ["test"] = material.AlphaMode == RadicleNifMesh.AlphaMask,
        };
        if (material.AlphaMode == RadicleNifMesh.AlphaMask) alpha["threshold"] = (int)MathF.Round(material.AlphaCutoff * 255f);
        if (material.Kind == RadicleNifMesh.KindEffect && material.AlphaBlend is { } blend)
        {
            alpha["srcBlend"] = blend.Source;
            alpha["dstBlend"] = blend.Destination;
        }
        shape["alpha"] = alpha;

        if (material.Kind == RadicleNifMesh.KindEffect)
        {
            var effect = new JObject
            {
                ["shaderFlags1"] = material.ShaderFlags1,
                ["shaderFlags2"] = material.ShaderFlags2,
                ["uvOffset"] = Json(material.UvOffset),
                ["uvScale"] = Json(material.UvScale),
                ["materialName"] = material.Key,
            };
            if (material.Effect is { } values)
            {
                effect["baseColor"] = Json(values.BaseColor);
                effect["baseColorScale"] = values.BaseColorScale;
                effect["falloffStartAngle"] = values.FalloffStartAngle;
                effect["falloffStopAngle"] = values.FalloffStopAngle;
                effect["falloffStartOpacity"] = values.FalloffStartOpacity;
                effect["falloffStopOpacity"] = values.FalloffStopOpacity;
                effect["softFalloffDepth"] = values.SoftFalloffDepth;
                if (values.EnvMapScale is { } envMapScale) effect["envMapScale"] = envMapScale;
            }
            shape["effect"] = effect;
        }
        else if (material.Kind == RadicleNifMesh.KindLighting)
        {
            bool ownBgsm = material.Key.EndsWith(".bgsm", StringComparison.OrdinalIgnoreCase);
            var lighting = new JObject
            {
                ["shaderType"] = (int)material.ShaderType,
                ["shaderFlags1"] = material.ShaderFlags1,
                ["shaderFlags2"] = material.ShaderFlags2,
                ["uvOffset"] = Json(material.UvOffset),
                ["uvScale"] = Json(material.UvScale),
            };
            if (material.SkinTint != null) lighting["skinTintColor"] = Json(material.SkinTint);
            if (material.SkinTintAlpha > 0f) lighting["skinTintAlpha"] = material.SkinTintAlpha;
            if (material.GrayscaleToPaletteScale is { } paletteScale) lighting["grayscaleToPaletteScale"] = paletteScale;
            shape["lighting"] = lighting;
            shape["materialPath"] = ownBgsm ? material.Key : "";
            if (ownBgsm) shape["bgsmPath"] = material.Key;
        }
        return shape;
    }

    public static JObject StaticGeometry(PlainNifMesh mesh)
    {
        var shapes = new JArray();
        foreach (var part in mesh.Parts)
            shapes.Add(StaticShapeFromPlain(part, part.Material >= 0 ? mesh.Materials[part.Material] : null));
        return new JObject { ["shapes"] = shapes };
    }

    public static JObject StaticShapeFromPlain(PlainNifPart part, PlainNifMaterial? material)
    {
        var shape = ShapeFromPlain(part, material);
        if (part.Skin != null) shape["skinned"] = true;
        shape["verts"] = Json(NifFrame(part.Positions, WorldScale.Fo4UnitsPerMeter));
        if (part.Normals != null) shape["normals"] = Json(NifFrame(part.Normals, 1f));
        if (part.Normals != null && part.Tangents != null)
        {
            int count = part.Tangents.Length / 4;
            var tangents = new float[count * 3];
            var bitangents = new float[count * 3];
            for (int i = 0; i < count; i++)
            {
                float tx = part.Tangents[i * 4], ty = part.Tangents[i * 4 + 1], tz = part.Tangents[i * 4 + 2], w = part.Tangents[i * 4 + 3];
                float nx = part.Normals[i * 3], ny = part.Normals[i * 3 + 1], nz = part.Normals[i * 3 + 2];
                tangents[i * 3] = tx; tangents[i * 3 + 1] = ty; tangents[i * 3 + 2] = tz;
                bitangents[i * 3] = w * (ny * tz - nz * ty);
                bitangents[i * 3 + 1] = w * (nz * tx - nx * tz);
                bitangents[i * 3 + 2] = w * (nx * ty - ny * tx);
            }
            shape["tangents"] = Json(NifFrame(tangents, 1f));
            shape["bitangents"] = Json(NifFrame(bitangents, 1f));
        }
        return shape;
    }

    public static float[] NifFrame(float[] engine, float scale)
    {
        var nif = new float[engine.Length];
        for (int i = 0; i + 2 < engine.Length; i += 3)
        {
            nif[i] = engine[i] * scale;
            nif[i + 1] = -engine[i + 2] * scale;
            nif[i + 2] = engine[i + 1] * scale;
        }
        return nif;
    }

    public static float[] EngineFrame(float[] nif, float scale)
    {
        var engine = new float[nif.Length];
        for (int i = 0; i + 2 < nif.Length; i += 3)
        {
            engine[i] = nif[i] * scale;
            engine[i + 1] = nif[i + 2] * scale;
            engine[i + 2] = -nif[i + 1] * scale;
        }
        return engine;
    }

    private static void AddTexture(JArray textures, int slot, string? path)
    {
        if (path != null) textures.Add(new JObject { ["slot"] = slot, ["path"] = path });
    }

    private static JArray Json<T>(IEnumerable<T> values) => new(values.Select(v => (object)v!));
}
