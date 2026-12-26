using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.VanillaBackport;

public sealed record OpenPbrMaterialSummary(
    string Name,
    float AlbedoR,
    float AlbedoG,
    float AlbedoB,
    float Alpha,
    float Roughness,
    float Metallic,
    bool EmissionEnabled,
    float EmissionR,
    float EmissionG,
    float EmissionB,
    float EmissionEnergy,
    string? DiffusePath,
    string? NormalPath,
    string? RoughnessPath);

public sealed record BgsmBackportSpec(
    string MaterialName,
    float Smoothness,
    float SpecularMult,
    float Alpha,
    bool EmitEnabled,
    float EmitR,
    float EmitG,
    float EmitB,
    float EmissiveMult,
    string DiffuseTexture,
    string NormalTexture,
    string SmoothSpecTexture,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Converts Godot StandardMaterial3D (.tres) / OpenPBR summaries into vanilla Fallout 4
/// BGSM material specifications and applies them through <see cref="MaterialFile"/>.
/// </summary>
public static class OpenPbrToBgsmConverter
{
    private static readonly Regex ExtResourceRegex = new(
        @"\[ext_resource\s+[^\]]*path=""([^""]+)""[^\]]*id=""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ColorAssignRegex = new(
        @"^\s*([a-z0-9_]+)\s*=\s*Color\(\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)(?:\s*,\s*([-+0-9.eE]+))?\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FloatAssignRegex = new(
        @"^\s*([a-z0-9_]+)\s*=\s*([-+0-9.eE]+)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BoolAssignRegex = new(
        @"^\s*([a-z0-9_]+)\s*=\s*(true|false)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ExtRefAssignRegex = new(
        @"^\s*([a-z0-9_]+)\s*=\s*ExtResource\(\s*""([^""]+)""\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ResourceNameRegex = new(
        @"^\s*resource_name\s*=\s*""([^""]*)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions PreviewJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static OpenPbrMaterialSummary ParseGodotTres(string tresText, string fallbackName)
    {
        var name = string.IsNullOrWhiteSpace(fallbackName) ? "Material" : fallbackName.Trim();
        float albedoR = 1.0f;
        float albedoG = 1.0f;
        float albedoB = 1.0f;
        float alpha = 1.0f;
        float roughness = 0.5f;
        float metallic = 0.0f;
        bool emissionEnabled = false;
        float emissionR = 0.0f;
        float emissionG = 0.0f;
        float emissionB = 0.0f;
        float emissionEnergy = 1.0f;
        string? diffusePath = null;
        string? normalPath = null;
        string? roughnessPath = null;

        if (string.IsNullOrEmpty(tresText))
        {
            return new OpenPbrMaterialSummary(
                name, albedoR, albedoG, albedoB, alpha,
                roughness, metallic,
                emissionEnabled, emissionR, emissionG, emissionB, emissionEnergy,
                diffusePath, normalPath, roughnessPath);
        }

        var extResources = new Dictionary<string, string>(StringComparer.Ordinal);
        var normalized = tresText.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var extMatch = ExtResourceRegex.Match(line);
            if (extMatch.Success)
            {
                extResources[extMatch.Groups[2].Value] = extMatch.Groups[1].Value;
                continue;
            }

            var nameMatch = ResourceNameRegex.Match(line);
            if (nameMatch.Success && !string.IsNullOrWhiteSpace(nameMatch.Groups[1].Value))
            {
                name = nameMatch.Groups[1].Value.Trim();
                continue;
            }

            var colorMatch = ColorAssignRegex.Match(line);
            if (colorMatch.Success)
            {
                var key = colorMatch.Groups[1].Value;
                var r = ParseFloat(colorMatch.Groups[2].Value, 0.0f);
                var g = ParseFloat(colorMatch.Groups[3].Value, 0.0f);
                var b = ParseFloat(colorMatch.Groups[4].Value, 0.0f);
                var a = colorMatch.Groups[5].Success ? ParseFloat(colorMatch.Groups[5].Value, 1.0f) : 1.0f;

                if (string.Equals(key, "albedo_color", StringComparison.Ordinal))
                {
                    albedoR = r;
                    albedoG = g;
                    albedoB = b;
                    alpha = a;
                }
                else if (string.Equals(key, "emission", StringComparison.Ordinal))
                {
                    emissionR = r;
                    emissionG = g;
                    emissionB = b;
                }
                continue;
            }

            var boolMatch = BoolAssignRegex.Match(line);
            if (boolMatch.Success)
            {
                var key = boolMatch.Groups[1].Value;
                var value = string.Equals(boolMatch.Groups[2].Value, "true", StringComparison.Ordinal);
                if (string.Equals(key, "emission_enabled", StringComparison.Ordinal))
                {
                    emissionEnabled = value;
                }
                continue;
            }

            var floatMatch = FloatAssignRegex.Match(line);
            if (floatMatch.Success)
            {
                var key = floatMatch.Groups[1].Value;
                var value = ParseFloat(floatMatch.Groups[2].Value, 0.0f);
                if (string.Equals(key, "roughness", StringComparison.Ordinal))
                {
                    roughness = Math.Clamp(value, 0.0f, 1.0f);
                }
                else if (string.Equals(key, "metallic", StringComparison.Ordinal))
                {
                    metallic = Math.Clamp(value, 0.0f, 1.0f);
                }
                else if (string.Equals(key, "emission_energy_multiplier", StringComparison.Ordinal))
                {
                    emissionEnergy = Math.Max(0.0f, value);
                }
                continue;
            }

            var refMatch = ExtRefAssignRegex.Match(line);
            if (refMatch.Success)
            {
                var key = refMatch.Groups[1].Value;
                var id = refMatch.Groups[2].Value;
                if (extResources.TryGetValue(id, out var resPath))
                {
                    if (string.Equals(key, "albedo_texture", StringComparison.Ordinal))
                    {
                        diffusePath = resPath;
                    }
                    else if (string.Equals(key, "normal_texture", StringComparison.Ordinal))
                    {
                        normalPath = resPath;
                    }
                    else if (string.Equals(key, "roughness_texture", StringComparison.Ordinal))
                    {
                        roughnessPath = resPath;
                    }
                }
            }
        }

        return new OpenPbrMaterialSummary(
            name,
            albedoR,
            albedoG,
            albedoB,
            alpha,
            roughness,
            metallic,
            emissionEnabled,
            emissionR,
            emissionG,
            emissionB,
            emissionEnergy,
            diffusePath,
            normalPath,
            roughnessPath);
    }

    public static BgsmBackportSpec Convert(OpenPbrMaterialSummary pbr, string modSlug)
    {
        ArgumentNullException.ThrowIfNull(pbr);

        var slug = SanitizeSlug(modSlug);
        var materialName = string.IsNullOrWhiteSpace(pbr.Name) ? "Material" : pbr.Name.Trim();
        var clampedRoughness = Math.Clamp(pbr.Roughness, 0.0f, 1.0f);
        var clampedMetallic = Math.Clamp(pbr.Metallic, 0.0f, 1.0f);
        var clampedAlpha = Math.Clamp(pbr.Alpha, 0.0f, 1.0f);

        var smoothness = Math.Clamp(1.0f - clampedRoughness, 0.0f, 1.0f);
        var specularMult = 1.0f + (clampedMetallic * 1.5f);
        var warnings = new List<string>();

        if (clampedMetallic > 0.2f)
        {
            warnings.Add(
                $"Metallic value ({clampedMetallic:0.##}) is approximated via specular boost ({specularMult:0.##}) because vanilla Fallout 4 BGSM uses a specular/smoothness workflow instead of true metalness.");
        }

        if (clampedAlpha < 0.999f)
        {
            warnings.Add(
                $"Translucent alpha ({clampedAlpha:0.##}) may require explicit alpha test or blend flags on the target NIF shader property.");
        }

        if (pbr.EmissionEnabled && pbr.EmissionEnergy > 2.0f)
        {
            warnings.Add(
                $"High emission energy ({pbr.EmissionEnergy:0.##}) may bloom differently under vanilla Fallout 4 lighting than in OpenPBR/Godot.");
        }

        var baseStem = SanitizeSlug(materialName);
        var diffuseTex = MapTexturePath(pbr.DiffusePath, slug, baseStem, "_d.dds");
        var normalTex = MapTexturePath(pbr.NormalPath, slug, baseStem, "_n.dds");
        var smoothSpecTex = MapTexturePath(pbr.RoughnessPath, slug, baseStem, "_s.dds");

        if (!string.IsNullOrWhiteSpace(pbr.RoughnessPath))
        {
            warnings.Add(
                "Roughness texture must be inverted into the green/specular-packed _s.dds channel before packing for vanilla Fallout 4.");
        }

        if (!string.IsNullOrWhiteSpace(pbr.DiffusePath) && !pbr.DiffusePath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"Diffuse texture '{pbr.DiffusePath}' must be converted to BC7/DXT DDS at '{diffuseTex}'.");
        }

        if (!string.IsNullOrWhiteSpace(pbr.NormalPath) && !pbr.NormalPath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"Normal texture '{pbr.NormalPath}' must be converted to BC5/ATI2 DDS at '{normalTex}'.");
        }

        return new BgsmBackportSpec(
            MaterialName: materialName,
            Smoothness: smoothness,
            SpecularMult: specularMult,
            Alpha: clampedAlpha,
            EmitEnabled: pbr.EmissionEnabled,
            EmitR: Math.Clamp(pbr.EmissionR, 0.0f, 1.0f),
            EmitG: Math.Clamp(pbr.EmissionG, 0.0f, 1.0f),
            EmitB: Math.Clamp(pbr.EmissionB, 0.0f, 1.0f),
            EmissiveMult: pbr.EmissionEnabled ? Math.Max(0.0f, pbr.EmissionEnergy) : 0.0f,
            DiffuseTexture: diffuseTex,
            NormalTexture: normalTex,
            SmoothSpecTexture: smoothSpecTex,
            Warnings: warnings);
    }

    public static byte[] ApplyToMaterialFile(MaterialFile materialFile, BgsmBackportSpec spec)
    {
        ArgumentNullException.ThrowIfNull(materialFile);
        ArgumentNullException.ThrowIfNull(spec);

        var fieldTypes = new Dictionary<string, MaterialFieldType>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < materialFile.Fields.Count; i++)
        {
            var field = materialFile.Fields[i];
            fieldTypes[field.Name] = field.Type;
        }

        TrySetF32(materialFile, fieldTypes, "Smoothness", spec.Smoothness);
        TrySetF32(materialFile, fieldTypes, "SpecularMult", spec.SpecularMult);
        TrySetF32(materialFile, fieldTypes, "Alpha", spec.Alpha);
        TrySetBool(materialFile, fieldTypes, "EmitEnabled", spec.EmitEnabled);
        TrySetColor(materialFile, fieldTypes, "EmittanceColor", new MaterialColor(spec.EmitR, spec.EmitG, spec.EmitB));
        TrySetF32(materialFile, fieldTypes, "EmittanceMult", spec.EmissiveMult);
        TrySetText(materialFile, fieldTypes, "DiffuseTexture", spec.DiffuseTexture);
        TrySetText(materialFile, fieldTypes, "NormalTexture", spec.NormalTexture);
        TrySetText(materialFile, fieldTypes, "SmoothSpecTexture", spec.SmoothSpecTexture);

        return materialFile.ToBytes();
    }

    public static string ToJsonPreview(BgsmBackportSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return JsonSerializer.Serialize(spec, PreviewJsonOptions);
    }

    internal static string SanitizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "garden_mod";
        }

        var chars = new char[raw.Length];
        var len = 0;
        var lastWasUnderscore = false;

        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                chars[len++] = c;
                lastWasUnderscore = false;
            }
            else if (c >= 'A' && c <= 'Z')
            {
                chars[len++] = (char)(c + 32);
                lastWasUnderscore = false;
            }
            else if (len > 0 && !lastWasUnderscore)
            {
                chars[len++] = '_';
                lastWasUnderscore = true;
            }
        }

        while (len > 0 && chars[len - 1] == '_')
        {
            len--;
        }

        return len == 0 ? "garden_mod" : new string(chars, 0, len);
    }

    private static string MapTexturePath(string? sourcePath, string modSlug, string fallbackStem, string suffix)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return $"textures/{modSlug}/{fallbackStem}{suffix}";
        }

        var fileStem = Path.GetFileNameWithoutExtension(sourcePath.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(fileStem))
        {
            fileStem = fallbackStem;
        }

        if (fileStem.EndsWith("_d", StringComparison.OrdinalIgnoreCase) && string.Equals(suffix, "_d.dds", StringComparison.OrdinalIgnoreCase))
        {
            return $"textures/{modSlug}/{fileStem}.dds";
        }
        if (fileStem.EndsWith("_n", StringComparison.OrdinalIgnoreCase) && string.Equals(suffix, "_n.dds", StringComparison.OrdinalIgnoreCase))
        {
            return $"textures/{modSlug}/{fileStem}.dds";
        }
        if (fileStem.EndsWith("_s", StringComparison.OrdinalIgnoreCase) && string.Equals(suffix, "_s.dds", StringComparison.OrdinalIgnoreCase))
        {
            return $"textures/{modSlug}/{fileStem}.dds";
        }

        return $"textures/{modSlug}/{fileStem}{suffix}";
    }

    private static float ParseFloat(string text, float fallback)
    {
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static void TrySetF32(MaterialFile file, Dictionary<string, MaterialFieldType> fields, string name, float value)
    {
        if (fields.TryGetValue(name, out var type) && type == MaterialFieldType.F32)
        {
            file.SetF32(name, value);
        }
    }

    private static void TrySetBool(MaterialFile file, Dictionary<string, MaterialFieldType> fields, string name, bool value)
    {
        if (fields.TryGetValue(name, out var type) && type == MaterialFieldType.Bool)
        {
            file.SetBool(name, value);
        }
    }

    private static void TrySetColor(MaterialFile file, Dictionary<string, MaterialFieldType> fields, string name, MaterialColor value)
    {
        if (fields.TryGetValue(name, out var type) && type == MaterialFieldType.Color3)
        {
            file.SetColor(name, value);
        }
    }

    private static void TrySetText(MaterialFile file, Dictionary<string, MaterialFieldType> fields, string name, string value)
    {
        if (fields.TryGetValue(name, out var type) && type == MaterialFieldType.String)
        {
            file.SetText(name, value);
        }
    }
}
