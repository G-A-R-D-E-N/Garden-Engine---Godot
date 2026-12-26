using System;
using System.Linq;
using System.Text;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Hkx;

public readonly record struct PlainNifBind(float[] Basis, float[] Origin);

public sealed record PlainNifSkin(string[] BoneNames, PlainNifBind[] InverseBinds, int[] BoneIndices, float[] BoneWeights);

public sealed record PlainNifEffect(float[] BaseColor, float BaseColorScale, float FalloffStartAngle, float FalloffStopAngle,
    float FalloffStartOpacity, float FalloffStopOpacity, float SoftFalloffDepth, float? EnvMapScale);

public sealed record PlainNifAlphaBlend(int Source, int Destination);

public sealed record PlainNifMaterial(string Key, int Kind, int AlphaMode, float AlphaCutoff, string?[] Textures, float[] UvOffset, float[] UvScale,
    float[]? SkinTint, uint ShaderType, uint ShaderFlags1, uint ShaderFlags2, PlainNifEffect? Effect = null, PlainNifAlphaBlend? AlphaBlend = null,
    float SkinTintAlpha = 0f, float? GrayscaleToPaletteScale = null);

public sealed record PlainNifPart(string Name, float[] Positions, float[]? Normals, float[]? Tangents, float[]? Uv0, float[]? Colors, int[] Indices,
    int Material, PlainNifSkin? Skin, string Warning, bool DismemberCap = false, int Block = -1);

public sealed record PlainNifAuditFinding(string Severity, string Rule, int Block, string Message);

public sealed record PlainNifMesh(PlainNifPart[] Parts, PlainNifMaterial[] Materials, PlainNifAuditFinding[]? Audit = null);

public static class RadicleNifMesh
{
    public const int KindLighting = 1;
    public const int KindEffect = 2;

    public const int SlotDiffuse = 0;
    public const int SlotNormal = 1;
    public const int SlotGlow = 2;
    public const int SlotGreyscale = 3;
    public const int SlotCubemap = 4;
    public const int SlotEnvMask = 5;
    public const int SlotSmoothSpec = 6;
    public const int SlotCount = 7;

    public const int AlphaMask = 1;
    public const int AlphaBlend = 2;

    private const int AuditListed = 3;

    public static PlainNifMesh ReadMesh(ReadOnlySpan<byte> nifFile, bool audit = false)
    {
        if (nifFile.IsEmpty) throw new RadicleException(Radicle.Interop.Native.Status.InvalidArgument, "a NIF needs at least a header");
        var mesh = NifMesh.Read(nifFile, WorldScale.Fo4UnitsPerMeter, audit: audit);
        return new PlainNifMesh(mesh.Parts.Select(CopyPart).ToArray(), mesh.Materials.Select(CopyMaterial).ToArray(),
            audit ? mesh.AuditFindings.Select(f => new PlainNifAuditFinding(f.Severity, f.Rule, f.Block, Utf8(f.Message))).ToArray() : null);
    }

    public static string? AuditLine(string nifPath, PlainNifAuditFinding[]? findings, out int errors, out int warnings)
    {
        errors = findings?.Count(f => f.Severity == "error") ?? 0;
        warnings = (findings?.Length ?? 0) - errors;
        if (findings is not { Length: > 0 }) return null;
        var listed = string.Join("; ", findings.OrderBy(f => f.Severity == "error" ? 0 : 1).Take(AuditListed)
            .Select(f => $"{f.Severity} {f.Rule} {(f.Block < 0 ? "whole file" : $"block {f.Block}")}: {f.Message}"));
        return $"{nifPath}: Radicle NIF audit {errors} error(s), {warnings} warning(s): {listed}{(findings.Length > AuditListed ? $"; and {findings.Length - AuditListed} more" : "")}";
    }

    private static PlainNifPart CopyPart(NifMeshPart part) =>
        new(Utf8(part.Name), part.Positions, part.Normals, part.Tangents, part.Uv0, part.Colors, part.Indices.Select(index => checked((int)index)).ToArray(),
            part.Material, part.Skin is { } skin ? CopySkin(skin) : null, Utf8(part.Warning), part.DismemberCap, part.Block);

    private static PlainNifSkin CopySkin(NifMeshSkin skin) =>
        new(skin.BoneNames.Select(Utf8).ToArray(),
            skin.InverseBinds.Select(bind => new PlainNifBind(
                [bind.Column0.X, bind.Column0.Y, bind.Column0.Z, bind.Column1.X, bind.Column1.Y, bind.Column1.Z, bind.Column2.X, bind.Column2.Y, bind.Column2.Z],
                [bind.Origin.X, bind.Origin.Y, bind.Origin.Z])).ToArray(),
            skin.BoneIndices.Select(index => (int)index).ToArray(), skin.BoneWeights);

    private static PlainNifMaterial CopyMaterial(NifMeshMaterial material)
    {
        var textures = new string?[SlotCount];
        textures[SlotDiffuse] = Slot(material.Diffuse);
        textures[SlotNormal] = Slot(material.Normal);
        textures[SlotGlow] = Slot(material.Glow);
        textures[SlotGreyscale] = Slot(material.Greyscale);
        textures[SlotCubemap] = Slot(material.Cubemap);
        textures[SlotEnvMask] = Slot(material.EnvMask);
        textures[SlotSmoothSpec] = Slot(material.SmoothSpec);
        var kind = (int)material.Kind;
        return new PlainNifMaterial(Utf8(material.Key), kind, (int)material.AlphaMode, material.AlphaCutoff, textures,
            [material.UvOffset.X, material.UvOffset.Y], [material.UvScale.X, material.UvScale.Y],
            material.SkinTint is { } tint ? [tint.X, tint.Y, tint.Z] : null, material.ShaderType, material.ShaderFlags1, material.ShaderFlags2,
            kind == KindEffect ? CopyEffect(material) : null,
            material.AlphaProperty.Present ? new PlainNifAlphaBlend(material.AlphaProperty.SourceBlend, material.AlphaProperty.DestinationBlend) : null,
            material.SkinTintAlpha,
            kind == KindLighting && material.Lighting.HasGrayscaleToPaletteScale ? material.Lighting.GrayscaleToPaletteScale : null);
    }

    private static PlainNifEffect CopyEffect(NifMeshMaterial material)
    {
        var effect = material.Effect;
        return new PlainNifEffect([effect.BaseColor.X, effect.BaseColor.Y, effect.BaseColor.Z, effect.BaseColor.W], effect.BaseColorScale,
            effect.FalloffStartAngle, effect.FalloffStopAngle, effect.FalloffStartOpacity, effect.FalloffStopOpacity, effect.SoftFalloffDepth,
            material.HasEnvMap ? material.EnvMapScale : null);
    }

    public static string Utf8(string latin1)
    {
        foreach (var c in latin1)
        {
            if (c >= 0x80) return Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(latin1));
        }
        return latin1;
    }

    private static string? Slot(string path) => Utf8(path) is { Length: > 0 } text ? text : null;
}
