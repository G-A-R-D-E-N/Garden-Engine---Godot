namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public static class EffectShaderRecords
{
    public static EffectShaderPlan? Read(IRecordReader reader, string effectShaderKey, EffectShaderTiming timing)
    {
        if (reader.Signature(effectShaderKey) != "EFSH") return null;
        double fillAlphaRaw = NumberOrNull(reader, effectShaderKey, "FillColorKey1Alpha")
            ?? NumberOrNull(reader, effectShaderKey, "FillAlpha")
            ?? 255.0;
        double edgeAlphaRaw = NumberOrNull(reader, effectShaderKey, "EdgeColorAlpha")
            ?? NumberOrNull(reader, effectShaderKey, "EdgeAlpha")
            ?? 255.0;
        double baseAlpha = NumberOrNull(reader, effectShaderKey, "BaseAlpha") ?? 1.0;
        double fillAlpha = NormalizeByteOrUnit(fillAlphaRaw);
        double edgeAlpha = NormalizeByteOrUnit(edgeAlphaRaw);
        double emissiveRed = NormalizeByteOrUnit(Number(reader, effectShaderKey, "EmissiveColorRed", 0.0));
        double emissiveGreen = NormalizeByteOrUnit(Number(reader, effectShaderKey, "EmissiveColorGreen", 0.0));
        double emissiveBlue = NormalizeByteOrUnit(Number(reader, effectShaderKey, "EmissiveColorBlue", 0.0));
        double fadeIn = timing.FadeInSeconds > 0.0 ? timing.FadeInSeconds : Math.Max(0.0, Number(reader, effectShaderKey, "FadeInTime", 0.0));
        double fadeOut = timing.FadeOutSeconds > 0.0 ? timing.FadeOutSeconds : Math.Max(0.0, Number(reader, effectShaderKey, "FadeOutTime", 0.0));
        double duration = double.IsFinite(timing.DurationSeconds) && timing.DurationSeconds > 0.0
            ? timing.DurationSeconds
            : (NumberOrNull(reader, effectShaderKey, "Duration") is { } d && d > 0.0 ? d : timing.DurationSeconds);
        double edgeFalloff = Math.Max(0.01, Number(reader, effectShaderKey, "EdgeEffectFalloff", 1.0));
        double persistentAlpha = Math.Clamp(Number(reader, effectShaderKey, "PersistentAlphaRatio", 1.0), 0.0, 1.0);
        var fillTex = Text(reader, effectShaderKey, "FillTexture");
        var holesTex = Text(reader, effectShaderKey, "HolesTexture");
        double holesThreshold = Math.Clamp(
            NumberOrNull(reader, effectShaderKey, "HolesAlphaTestThreshold")
                ?? NumberOrNull(reader, effectShaderKey, "HolesStartValue")
                ?? 0.0,
            0.0, 1.0);
        var parameters = new EffectShaderParameters(
            Number(reader, effectShaderKey, "BaseColorScale", 1.0),
            Number(reader, effectShaderKey, "FalloffStartAngle", 1.0),
            Number(reader, effectShaderKey, "FalloffStopAngle", 1.0),
            Number(reader, effectShaderKey, "FalloffStartOpacity", 1.0),
            Number(reader, effectShaderKey, "FalloffStopOpacity", 1.0),
            Number(reader, effectShaderKey, "SoftDepth", 0.0),
            Number(reader, effectShaderKey, "EmissiveMultiple", 0.0),
            Integer(reader, effectShaderKey, "Flags", 0u),
            FillRed: Number(reader, effectShaderKey, "FillColorKey1Red", 255.0) / 255.0,
            FillGreen: Number(reader, effectShaderKey, "FillColorKey1Green", 255.0) / 255.0,
            FillBlue: Number(reader, effectShaderKey, "FillColorKey1Blue", 255.0) / 255.0,
            FillAlpha: fillAlpha,
            EdgeRed: Number(reader, effectShaderKey, "EdgeColorRed", 0.0) / 255.0,
            EdgeGreen: Number(reader, effectShaderKey, "EdgeColorGreen", 0.0) / 255.0,
            EdgeBlue: Number(reader, effectShaderKey, "EdgeColorBlue", 0.0) / 255.0,
            EdgeAlpha: edgeAlpha,
            EmissiveRed: emissiveRed,
            EmissiveGreen: emissiveGreen,
            EmissiveBlue: emissiveBlue,
            Alpha: Math.Clamp(baseAlpha, 0.0, 1.0));
        return new EffectShaderPlan(effectShaderKey, parameters, duration, fadeIn, fadeOut, timing.RemoveOnExpire)
        {
            FillTexture = fillTex,
            HolesTexture = holesTex,
            EdgeFalloff = edgeFalloff,
            HolesAlphaTestThreshold = holesThreshold,
            PersistentAlphaRatio = persistentAlpha,
        };
    }

    private static double NormalizeByteOrUnit(double value) =>
        !double.IsFinite(value) ? 1.0 : value > 1.0 ? Math.Clamp(value / 255.0, 0.0, 1.0) : Math.Clamp(value, 0.0, 1.0);

    private static string? Text(IRecordReader reader, string id, string token)
    {
        var path = SchemaPath("EFSH", token);
        var value = path is not null ? reader.Text(id, path) ?? reader.Scalar(id, path) : null;
        if (string.IsNullOrWhiteSpace(value))
        {
            var direct = "EFSH\\" + token;
            if (!string.Equals(path, direct, StringComparison.Ordinal))
                value = reader.Text(id, direct) ?? reader.Scalar(id, direct);
        }
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static double? NumberOrNull(IRecordReader reader, string id, string token)
    {
        var path = SchemaPath("EFSH", token);
        var scalar = path is not null ? reader.Scalar(id, path) : null;
        if (string.IsNullOrWhiteSpace(scalar))
        {
            var direct = "EFSH\\" + token;
            if (!string.Equals(path, direct, StringComparison.Ordinal))
                scalar = reader.Scalar(id, direct);
        }
        return double.TryParse(scalar, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }

    private static double Number(IRecordReader reader, string id, string token, double fallback) =>
        NumberOrNull(reader, id, token) ?? fallback;

    private static uint Integer(IRecordReader reader, string id, string token, uint fallback)
    {
        var path = SchemaPath("EFSH", token);
        var scalar = path is not null ? reader.Scalar(id, path) : null;
        if (string.IsNullOrWhiteSpace(scalar))
        {
            var direct = "EFSH\\" + token;
            if (!string.Equals(path, direct, StringComparison.Ordinal))
                scalar = reader.Scalar(id, direct);
        }
        return uint.TryParse(scalar, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    internal static string? SchemaPath(string signature, string token)
    {
        try
        {
            foreach (var entry in RecordFieldSchemaEx.For(signature))
                if (entry.Path.Contains(token, StringComparison.OrdinalIgnoreCase)) return entry.Path;
            return null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }
}

public sealed record EffectShaderTiming(double DurationSeconds, double FadeInSeconds, double FadeOutSeconds, bool RemoveOnExpire)
{
    public static EffectShaderTiming Held { get; } = new(double.PositiveInfinity, 0.0, 0.0, false);
}

public static class MagicEffectArtRecords
{
    public static IReadOnlyList<MagicEffectDispatchEvent> Plan(IRecordReader reader, MagicEffectArtStage stage, string magicEffectKey, string? sourceRefKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction)
    {
        return reader.Signature(magicEffectKey) != "MGEF"
            ? []
            : [new MagicEffectDispatchEvent(stage, magicEffectKey, sourceRefKey, targetRefKey, position, direction, 0.0, 0.0)];
    }

    public static IReadOnlyList<MagicEffectDispatchEvent> PlanForEffect(IRecordReader reader, string effectKey, string? sourceRefKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction)
    {
        return reader.Signature(effectKey) is "MGEF" or "SPEL" or "ENCH"
            ? [new MagicEffectDispatchEvent(MagicEffectArtStage.Hit, effectKey, sourceRefKey, targetRefKey, position, direction, 0.0, 0.0)]
            : [];
    }

    public static EffectShaderPlan? ShaderFor(IRecordReader reader, string magicEffectKey, EffectShaderTiming timing)
    {
        if (reader.Signature(magicEffectKey) != "MGEF") return null;
        var shader = LinkedShader(reader, magicEffectKey, "Shader", "EffectShader", "VisualEffect");
        return shader is not null ? EffectShaderRecords.Read(reader, shader, timing) : null;
    }

    public static ParticleEffectEvent? ParticlesFor(IRecordReader reader, string magicEffectKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction)
    {
        if (reader.Signature(magicEffectKey) != "MGEF") return null;
        var model = LinkedModel(reader, magicEffectKey);
        return model is not null ? new ParticleEffectEvent(model, magicEffectKey, targetRefKey, position, direction, 0.0) : null;
    }

    private static string? LinkedModel(IRecordReader reader, string magicEffectKey)
    {
        var direct = ModelAt(reader, magicEffectKey);
        if (direct is not null) return direct;
        var artObject = LinkedKey(reader, magicEffectKey, "ArtObject", "HitEffect", "CastingEffect", "EnchantEffect");
        return artObject is not null ? ModelAt(reader, artObject) : null;
    }

    private static string? ModelAt(IRecordReader reader, string id)
    {
        var path = EffectShaderRecords.SchemaPath(reader.Signature(id) ?? string.Empty, "Model");
        return path is not null && reader.Scalar(id, path) is { Length: > 0 } model ? model : null;
    }

    private static string? LinkedShader(IRecordReader reader, string magicEffectKey, params string[] tokens)
    {
        var linked = LinkedKey(reader, magicEffectKey, tokens);
        return linked is not null && reader.Signature(linked) == "EFSH" ? linked : null;
    }

    public static MagicEffectPresentationEvent? PresentationFor(IRecordReader reader, string source, string magicEffectKey, string stage, double durationSeconds)
    {
        if (reader.Signature(magicEffectKey) != "MGEF") return null;
        uint.TryParse(reader.Scalar(magicEffectKey, "MGEF\\Flags"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags);
        var noHitEffect = VitalsEffects.HasNoHitEffect(flags);
        var hitShader = noHitEffect ? null : RecordRows.Link(reader, magicEffectKey, "MGEF\\HitShader");
        var hitArt = noHitEffect ? null : RecordRows.Link(reader, magicEffectKey, "MGEF\\HitEffectArt");
        var castArt = RecordRows.Link(reader, magicEffectKey, "MGEF\\CastingArt");
        var enchantArt = RecordRows.Link(reader, magicEffectKey, "MGEF\\EnchantArt");
        var imad = RecordRows.Link(reader, magicEffectKey, "MGEF\\ImageSpaceModifier");
        var sound = LinkedKey(reader, magicEffectKey, "Sound", "SNDD");
        return new MagicEffectPresentationEvent(
            source,
            magicEffectKey,
            stage,
            durationSeconds,
            hitShader,
            hitArt,
            castArt,
            enchantArt,
            imad,
            sound,
            VitalsEffects.HasFxPersist(flags),
            noHitEffect,
            VitalsEffects.HasGoryVisuals(flags),
            VitalsEffects.IsPainless(flags));
    }

    private static string? LinkedKey(IRecordReader reader, string magicEffectKey, params string[] tokens)
    {
        foreach (var entry in RecordFieldSchemaEx.For("MGEF"))
        {
            if (!tokens.Any(token => entry.Path.Contains(token, StringComparison.OrdinalIgnoreCase))) continue;
            var value = RecordRows.Format(reader.Scalar(magicEffectKey, entry.Path));
            if (value is not null) return value;
        }
        return null;
    }
}

public static class ImpactEffectRecords
{
    public static IReadOnlyList<MagicEffectDispatchEvent> Plan(IRecordReader reader, string? weaponKey, MagicEffectArtStage stage, string? sourceRefKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction)
    {
        if (weaponKey is null || reader.Signature(weaponKey) is not ("WEAP" or "NPC_" or "RACE")) return [];
        var impact = LinkedKey(reader, weaponKey, "ImpactDataSet", "ImpactEffect");
        var model = impact is not null ? ModelAt(reader, impact) : ModelAt(reader, weaponKey);
        return model is null && impact is null
            ? []
            : [new MagicEffectDispatchEvent(stage, impact ?? weaponKey, sourceRefKey, targetRefKey, position, direction, 0.0, 0.0)];
    }

    public static ParticleEffectEvent? ParticlesFor(IRecordReader reader, string? weaponKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction)
    {
        if (weaponKey is null || reader.Signature(weaponKey) is not ("WEAP" or "NPC_" or "RACE")) return null;
        var impact = LinkedKey(reader, weaponKey, "ImpactDataSet", "ImpactEffect");
        var model = impact is not null ? ModelAt(reader, impact) : ModelAt(reader, weaponKey);
        return model is not null ? new ParticleEffectEvent(model, impact ?? weaponKey, targetRefKey, position, direction, 0.0) : null;
    }

    private static string? ModelAt(IRecordReader reader, string id)
    {
        var path = EffectShaderRecords.SchemaPath(reader.Signature(id) ?? string.Empty, "Model");
        return path is not null && reader.Scalar(id, path) is { Length: > 0 } model ? model : null;
    }

    private static string? LinkedKey(IRecordReader reader, string id, params string[] tokens)
    {
        var signature = reader.Signature(id);
        if (signature is null) return null;
        foreach (var entry in RecordFieldSchemaEx.For(signature))
        {
            if (!tokens.Any(token => entry.Path.Contains(token, StringComparison.OrdinalIgnoreCase))) continue;
            var value = RecordRows.Format(reader.Scalar(id, entry.Path));
            if (value is not null) return value;
        }
        return null;
    }
}

public static class AddOnNodeRecords
{
    public static ParticleEffectEvent? ParticlesFor(IRecordReader reader, string addOnKey, string? targetRefKey, EngineVector3 position, EngineVector3 direction, double durationSeconds)
    {
        if (reader.Signature(addOnKey) != "ADDN") return null;
        var path = EffectShaderRecords.SchemaPath("ADDN", "Model");
        return path is not null && reader.Scalar(addOnKey, path) is { Length: > 0 } model
            ? new ParticleEffectEvent(model, addOnKey, targetRefKey, position, direction, durationSeconds)
            : null;
    }
}

public readonly record struct MuzzleLightSpec(float Red, float Green, float Blue, float RadiusUnits, double DurationSeconds);

public static class ProjectileEffectRecords
{
    public static ParticleEffectEvent? MuzzleFor(IRecordReader reader, string weaponKey, EngineVector3 position, EngineVector3 direction, string? projectileOverride = null)
    {
        var projectile = ResolveProjectile(reader, weaponKey, projectileOverride);
        if (projectile is null) return null;
        var model = reader.Scalar(projectile, "PROJ\\MuzzleFlashModel");
        if (string.IsNullOrEmpty(model)) return null;
        var duration = double.TryParse(reader.Scalar(projectile, "PROJ\\MuzzleFlashDuration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && double.IsFinite(seconds) && seconds > 0.0
            ? seconds
            : 0.0;
        return new ParticleEffectEvent(model, weaponKey, null, position, direction, duration);
    }

    public static MuzzleLightSpec? MuzzleLightFor(IRecordReader reader, string weaponKey, string? projectileOverride = null)
    {
        var projectile = ResolveProjectile(reader, weaponKey, projectileOverride);
        if (projectile is null) return null;
        var light = RecordRows.Link(reader, projectile, "PROJ\\MuzzleFlashLight")
            ?? reader.Scalar(projectile, "PROJ\\MuzzleFlashLight");
        if (light is null || reader.Signature(light) != "LIGH") return null;
        if (!byte.TryParse(reader.Scalar(light, LightRows.RedPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(reader.Scalar(light, LightRows.GreenPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(reader.Scalar(light, LightRows.BluePath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
            return null;
        if (!float.TryParse(reader.Scalar(light, LightRows.RadiusPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var radiusUnits)
            || !float.IsFinite(radiusUnits) || radiusUnits <= 0f)
            return null;
        if (!double.TryParse(reader.Scalar(projectile, "PROJ\\MuzzleFlashDuration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration)
            || !double.IsFinite(duration) || duration <= 0.0)
            return null;
        return new MuzzleLightSpec(r / 255f, g / 255f, b / 255f, radiusUnits, duration);
    }

    public static TracerColor? TracerColorFor(IRecordReader reader, string weaponKey, string? projectileOverride = null)
    {
        var projectile = ResolveProjectile(reader, weaponKey, projectileOverride);
        if (projectile is null) return null;
        var light = RecordRows.Link(reader, projectile, "PROJ\\Light")
            ?? reader.Scalar(projectile, "PROJ\\Light")
            ?? RecordRows.Link(reader, projectile, "PROJ\\MuzzleFlashLight")
            ?? reader.Scalar(projectile, "PROJ\\MuzzleFlashLight");
        if (light is null || reader.Signature(light) != "LIGH") return null;
        if (!byte.TryParse(reader.Scalar(light, LightRows.RedPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(reader.Scalar(light, LightRows.GreenPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(reader.Scalar(light, LightRows.BluePath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
            return null;
        return TracerColor.FromLightBytes(r, g, b);
    }

    private static string? ResolveProjectile(IRecordReader reader, string weaponKey, string? projectileOverride)
    {
        if (!string.IsNullOrEmpty(projectileOverride) && reader.Signature(projectileOverride) == "PROJ") return projectileOverride;
        return reader.Signature(weaponKey) == "WEAP" ? ProjectileRecords.ProjectileOfWeapon(reader, weaponKey) : null;
    }

    public static ParticleEffectEvent? ExplosionFor(IRecordReader reader, string explosionKey, EngineVector3 position, EngineVector3 direction)
    {
        return reader.Signature(explosionKey) == "EXPL" ? ModelEvent(reader, explosionKey, explosionKey, position, direction) : null;
    }

    private static ParticleEffectEvent? ModelEvent(IRecordReader reader, string id, string sourceKey, EngineVector3 position, EngineVector3 direction)
    {
        var path = EffectShaderRecords.SchemaPath(reader.Signature(id) ?? string.Empty, "Model");
        return path is not null && reader.Scalar(id, path) is { Length: > 0 } model
            ? new ParticleEffectEvent(model, sourceKey, null, position, direction, 0.0)
            : null;
    }

    private static string? LinkedKey(IRecordReader reader, string id, params string[] tokens)
    {
        var signature = reader.Signature(id);
        if (signature is null) return null;
        foreach (var entry in RecordFieldSchemaEx.For(signature))
        {
            if (!tokens.Any(token => entry.Path.Contains(token, StringComparison.OrdinalIgnoreCase))) continue;
            var value = RecordRows.Format(reader.Scalar(id, entry.Path));
            if (value is not null) return value;
        }
        return null;
    }
}
}
