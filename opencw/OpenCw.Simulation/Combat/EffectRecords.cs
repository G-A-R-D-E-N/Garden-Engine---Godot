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
        var parameters = new EffectShaderParameters(
            Number(reader, effectShaderKey, "BaseColorScale", 1.0),
            Number(reader, effectShaderKey, "FalloffStartAngle", 1.0),
            Number(reader, effectShaderKey, "FalloffStopAngle", 1.0),
            Number(reader, effectShaderKey, "FalloffStartOpacity", 1.0),
            Number(reader, effectShaderKey, "FalloffStopOpacity", 1.0),
            Number(reader, effectShaderKey, "SoftDepth", 0.0),
            Number(reader, effectShaderKey, "EmissiveMultiple", 0.0),
            Integer(reader, effectShaderKey, "Flags", 0u));
        return new EffectShaderPlan(effectShaderKey, parameters, timing.DurationSeconds, timing.FadeInSeconds, timing.FadeOutSeconds, timing.RemoveOnExpire);
    }

    private static double Number(IRecordReader reader, string id, string token, double fallback)
    {
        var path = SchemaPath("EFSH", token);
        return path is not null && double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    }

    private static uint Integer(IRecordReader reader, string id, string token, uint fallback)
    {
        var path = SchemaPath("EFSH", token);
        return path is not null && uint.TryParse(reader.Scalar(id, path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    internal static string? SchemaPath(string signature, string token)
    {
        foreach (var entry in RecordFieldSchemaEx.For(signature))
            if (entry.Path.Contains(token, StringComparison.OrdinalIgnoreCase)) return entry.Path;
        return null;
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

public static class ProjectileEffectRecords
{
    public static ParticleEffectEvent? MuzzleFor(IRecordReader reader, string weaponKey, EngineVector3 position, EngineVector3 direction)
    {
        if (reader.Signature(weaponKey) != "WEAP") return null;
        var projectile = LinkedKey(reader, weaponKey, "Projectile");
        return projectile is not null && reader.Signature(projectile) == "PROJ" ? ModelEvent(reader, projectile, weaponKey, position, direction) : null;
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
