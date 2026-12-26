namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
public sealed class RadicleObjectMods : IObjectModRecords
{
    private readonly Func<string, IReadOnlyList<OmodPropertyEntry>?> _read;

    private readonly Func<string, double?>? _ammoDamage;

    private readonly Func<string, string?>? _formType;

    public RadicleObjectMods(Func<string, IReadOnlyList<OmodPropertyEntry>?> read, Func<string, double?>? ammoDamage = null)
        : this(read, ammoDamage, null)
    {
    }

    private readonly Func<string, float?>? _zoomFov;

    private readonly Func<string, byte>? _priority;

    private readonly Func<string, WeaponAimModelData?>? _aimModel;

    public RadicleObjectMods(Func<string, IReadOnlyList<OmodPropertyEntry>?> read, Func<string, double?>? ammoDamage, Func<string, string?>? formType,
        Func<string, float?>? zoomFov = null, Func<string, byte>? priority = null, Func<string, WeaponAimModelData?>? aimModel = null)
    {
        _zoomFov = zoomFov;
        _priority = priority;
        _aimModel = aimModel;
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _ammoDamage = ammoDamage;
        _formType = formType;
    }

    public double? AmmoDamage(string ammoKey) => _ammoDamage?.Invoke(ammoKey);

    public float? ZoomFovMultiplier(string zoomKey) => _zoomFov?.Invoke(zoomKey);

    public WeaponAimModelData? AimModelData(string aimModelKey) => _aimModel?.Invoke(aimModelKey);

    public byte Priority(string modKey) => ReadPriority(modKey);

    public OmodModProperties? Mod(string modKey) =>
        Properties(modKey) is { } rows ? new OmodModProperties(ReadFormType(modKey), rows, ReadPriority(modKey)) : null;

    public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey)
    {
        try
        {
            return _read(modKey);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private string? ReadFormType(string modKey)
    {
        if (_formType is null) return null;
        try
        {
            return _formType(modKey);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private byte ReadPriority(string modKey)
    {
        if (_priority is null) return 0;
        try
        {
            return _priority(modKey);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return 0;
        }
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public sealed class RadicleArchetypeSchema : IArchetypeSchema
{
    public static readonly RadicleArchetypeSchema Instance = new();

    public IReadOnlyList<(string Name, uint Value)> Members(string signature, string path)
    {
        var values = RecordFieldSchemaEx.Values(signature, path);
        if (values is null) return [];
        var list = new List<(string Name, uint Value)>(values.Count);
        foreach (var entry in values)
            if (entry.Value >= 0 && entry.Value <= uint.MaxValue)
                list.Add((entry.Name, (uint)entry.Value));
        return list;
    }
}

public sealed class RecordMagicEffects : IMagicEffectRecords
{
    private readonly IRecordReader _reader;
    private readonly IArchetypeSchema _schema;

    public RecordMagicEffects(IRecordReader reader, IArchetypeSchema? schema = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _schema = schema ?? MagicEffectArchetypes.Schema ?? RadicleArchetypeSchema.Instance;
    }

    public MagicEffectInfo? Of(string effectKey)
    {
        if (_reader.Signature(effectKey) != "MGEF") return null;
        if (!Number(_reader.Scalar(effectKey, "MGEF\\Archetype"), out var code) || !Number(_reader.Scalar(effectKey, "MGEF\\Flags"), out var flags)) return null;
        if (_reader.ConditionCount(effectKey) is not { } conditions) return null;
        var link = _reader.Scalar(effectKey, "MGEF\\ActorValue");
        if (string.IsNullOrEmpty(link)) link = _reader.FormLinks(effectKey, "AVIF").FirstOrDefault();
        var tracked = TrackedOf(link);
        var failures = _reader.FailureCount;
        var resistLink = _reader.Scalar(effectKey, "MGEF\\ResistValue");
        var resist = string.IsNullOrEmpty(resistLink) ? null : _reader.EditorId(resistLink);
        if (_reader.FailureCount != failures) return null;
        var secondAvLink = _reader.Scalar(effectKey, "MGEF\\SecondActorValue");
        var secondAv = string.IsNullOrEmpty(secondAvLink) ? null : _reader.EditorId(secondAvLink);
        var secondAvWeight = float.TryParse(_reader.Scalar(effectKey, "MGEF\\SecondAVWeight"), NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && float.IsFinite(w) ? w : 1f;
        var assocItem = RecordRows.Link(_reader, effectKey, "MGEF\\AssociatedItem");
        var hitShader = RecordRows.Link(_reader, effectKey, "MGEF\\HitShader");
        var hitEffectArt = RecordRows.Link(_reader, effectKey, "MGEF\\HitEffectArt");
        var castingArt = RecordRows.Link(_reader, effectKey, "MGEF\\CastingArt");
        var enchantArt = RecordRows.Link(_reader, effectKey, "MGEF\\EnchantArt");
        var imad = RecordRows.Link(_reader, effectKey, "MGEF\\ImageSpaceModifier");
        var (soundCast, soundRelease, soundHit, soundLoop, soundExpire) = ReadSounds(_reader, effectKey);
        var keywords = _reader.KeywordsOf(effectKey);
        return new MagicEffectInfo(MagicEffectArchetypes.KindOf(code, _schema), flags, tracked, conditions, EditorIdOf(link, tracked),
            resist, keywords.Count > 0 ? keywords : null)
        {
            ActorValueKey = link,
            SecondActorValueEditorId = secondAv,
            SecondActorValueWeight = secondAvWeight,
            AssociatedItemKey = assocItem,
            HitShaderKey = hitShader,
            HitEffectArtKey = hitEffectArt,
            CastingArtKey = castingArt,
            EnchantArtKey = enchantArt,
            ImageSpaceModifierKey = imad,
            SoundCastKey = soundCast,
            SoundReleaseKey = soundRelease,
            SoundHitKey = soundHit,
            SoundLoopKey = soundLoop,
            SoundExpireKey = soundExpire,
        };
    }

    private static (string? Cast, string? Release, string? Hit, string? Loop, string? Expire) ReadSounds(IRecordReader reader, string effectKey)
    {
        var types = reader.List(effectKey, "MGEF\\SoundType");
        var sounds = reader.List(effectKey, "MGEF\\Sound");
        if (types is null || sounds is null) return default;
        string? cast = null, release = null, hit = null, loop = null, expire = null;
        var count = Math.Min(types.Count, sounds.Count);
        for (var i = 0; i < count; i++)
        {
            var key = RecordRows.Format(sounds[i]);
            if (key is null) continue;
            if (!uint.TryParse(types[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kind)) continue;
            if (kind == 0) expire ??= key;
            else if (kind is 1 or 2) cast ??= key;
            else if (kind == 3) release ??= key;
            else if (kind == 4) loop ??= key;
            else if (kind == 5) hit ??= key;
        }
        return (cast, release, hit, loop, expire);
    }

    private TrackedActorValue TrackedOf(string? avifKey)
    {
        if (avifKey is null) return TrackedActorValue.None;
        var editorId = _reader.EditorId(avifKey);
        if (Enum.TryParse<TrackedActorValue>(editorId, ignoreCase: true, out var parsed)
            && parsed is not (TrackedActorValue.None or TrackedActorValue.Untracked))
            return parsed;
        return TrackedActorValue.Untracked;
    }

    private string? EditorIdOf(string? avifKey, TrackedActorValue tracked) =>
        avifKey is null ? null : _reader.EditorId(avifKey) ?? (tracked is TrackedActorValue.None or TrackedActorValue.Untracked ? null : tracked.ToString());

    public string Label(string effectKey) => _reader.Name(effectKey) ?? _reader.EditorId(effectKey) ?? effectKey;

    private static bool Number(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}

public enum SpellTypeKind
{
    Other,
    Standard,
    Attack,
    Alteration,
    Conjuration,
    Illusion,
    Restoration,
    BrainRot,
    Disease,
    Harmful,
    Power,
    Addiction,
    LesserPower,
}

public static class SpellTypeDecoder
{
    public static SpellTypeKind Of(string? text) => uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ? KindOf(code) : SpellTypeKind.Other;

    private static SpellTypeKind KindOf(uint code) => code switch
    {
        0 => SpellTypeKind.Standard,
        1 => SpellTypeKind.Attack,
        2 => SpellTypeKind.Alteration,
        3 => SpellTypeKind.Conjuration,
        4 => SpellTypeKind.Illusion,
        5 => SpellTypeKind.Restoration,
        6 => SpellTypeKind.BrainRot,
        7 => SpellTypeKind.Disease,
        8 => SpellTypeKind.Harmful,
        9 => SpellTypeKind.Power,
        10 => SpellTypeKind.Addiction,
        11 => SpellTypeKind.LesserPower,
        _ => SpellTypeKind.Other,
    };
}

internal static class EffectRecordFields
{
    public static EffectRecord? Decode(IRecordReader reader, string key, string signature) =>
        reader.DecodeEffectRecord(key) is { } decoded && decoded.Signature == signature ? decoded : null;

    public static bool Float(EffectRecord decoded, string name, out float value)
    {
        if (decoded.Fields.TryGetValue(name, out var values) && values.Length > 0 && double.IsFinite(values[0]))
        {
            var cast = (float)values[0];
            if (float.IsFinite(cast))
            {
                value = cast;
                return true;
            }
        }
        value = 0f;
        return false;
    }

    public static bool Unsigned(EffectRecord decoded, string name, out uint value)
    {
        if (decoded.Fields.TryGetValue(name, out var values) && values.Length > 0 && double.IsFinite(values[0])
            && values[0] >= 0 && values[0] <= uint.MaxValue)
        {
            value = (uint)values[0];
            return true;
        }
        value = 0u;
        return false;
    }

    public static bool Int(EffectRecord decoded, string name, out int value)
    {
        if (decoded.Fields.TryGetValue(name, out var values) && values.Length > 0 && double.IsFinite(values[0])
            && values[0] >= int.MinValue && values[0] <= int.MaxValue)
        {
            value = (int)values[0];
            return true;
        }
        value = 0;
        return false;
    }

    public static string? Link(EffectRecord decoded, string name) =>
        decoded.Link(name) is { } key ? RecordKey.FormatNonZero(RecordKey.Format(key)) : null;
}

public static class ExplosionRecords
{
    public static ExplosionInfo? Read(IRecordReader reader, string explosionKey)
    {
        if (EffectRecordFields.Decode(reader, explosionKey, "EXPL") is { } decoded)
        {
            if (!EffectRecordFields.Float(decoded, "damage", out var dDamage)
                || !EffectRecordFields.Float(decoded, "force", out var dForce)
                || !EffectRecordFields.Float(decoded, "inner_radius", out var dInner)
                || !EffectRecordFields.Float(decoded, "outer_radius", out var dOuter)
                || !EffectRecordFields.Unsigned(decoded, "flags", out var dFlags)) return null;
            var dStagger = EffectRecordFields.Int(decoded, "stagger_magnitude", out var dMagnitude)
                ? StaggerMagnitudeRules.Clamp(dMagnitude) : 0;
            var dFailures = reader.FailureCount;
            var dHasIsRadius = decoded.Fields.TryGetValue("image_space_radius", out var dIsVals) && dIsVals.Length > 0;
            var dIsRaw = 0f;
            var dRadiusUsable = !dHasIsRadius || EffectRecordFields.Float(decoded, "image_space_radius", out dIsRaw);
            var dRadius = dRadiusUsable && dIsRaw > 0 ? dIsRaw : 0f;
            // DecodeEffectRecord does not expose ImageSpaceModifier or Enchantment links.
            var dImad = reader.FailureCount == dFailures && dRadiusUsable
                ? RecordRows.Link(reader, explosionKey, "EXPL\\ImageSpaceModifier")
                : null;
            return new ExplosionInfo(new ExplosionBlast(dDamage, dForce, dFlags, dStagger), new ExplosionRadii(dInner, dOuter), new ExplosionImageSpace(dRadius, dImad))
            {
                ObjectEffect = RecordRows.Link(reader, explosionKey, "EXPL\\Enchantment"),
                FlagMasks = ExplosionFlagNames.Masks(),
            };
        }

        if (reader.Signature(explosionKey) != "EXPL") return null;
        if (!Float(reader.Scalar(explosionKey, "EXPL\\Damage"), out var damage)
            || !Float(reader.Scalar(explosionKey, "EXPL\\Force"), out var force)
            || !Float(reader.Scalar(explosionKey, "EXPL\\InnerRadius"), out var inner)
            || !Float(reader.Scalar(explosionKey, "EXPL\\OuterRadius"), out var outer)
            || !Unsigned(reader.Scalar(explosionKey, "EXPL\\Flags"), out var flags)) return null;
        var stagger = int.TryParse(reader.Scalar(explosionKey, "EXPL\\StaggerMagnitude"), global::System.Globalization.NumberStyles.Integer, global::System.Globalization.CultureInfo.InvariantCulture, out var magnitude)
            ? StaggerMagnitudeRules.Clamp(magnitude) : 0;
        var failures = reader.FailureCount;
        var radiusText = reader.Scalar(explosionKey, "EXPL\\ImageSpaceRadius");
        var radius = 0f;
        var radiusUsable = reader.FailureCount == failures && (string.IsNullOrEmpty(radiusText) || Float(radiusText, out radius));
        var isRadius = radiusUsable && radius > 0 ? radius : 0f;
        var imad = radiusUsable ? RecordRows.Link(reader, explosionKey, "EXPL\\ImageSpaceModifier") : null;
        return new ExplosionInfo(new ExplosionBlast(damage, force, flags, stagger), new ExplosionRadii(inner, outer), new ExplosionImageSpace(isRadius, imad))
        {
            ObjectEffect = RecordRows.Link(reader, explosionKey, "EXPL\\Enchantment"),
            FlagMasks = ExplosionFlagNames.Masks(),
        };
    }

    public static string? Model(IRecordReader reader, string explosionKey) =>
        reader.Signature(explosionKey) == "EXPL" && reader.Scalar(explosionKey, "EXPL\\Model") is { Length: > 0 } model ? model : null;

    public static string? PlacedObjectLink(IRecordReader reader, string explosionKey) =>
        EffectRecordFields.Decode(reader, explosionKey, "EXPL") is { } decoded
            ? EffectRecordFields.Link(decoded, "impact_placed_object")
            : reader.Signature(explosionKey) == "EXPL" ? RecordRows.Link(reader, explosionKey, "EXPL\\PlacedObject") : null;

    public static string? PlacedHazard(IRecordReader reader, Func<string, string?> placedObject, string explosionKey)
    {
        if (reader.Signature(explosionKey) != "EXPL") return null;
        return placedObject(explosionKey) is { } key && reader.Signature(key) == "HAZD" ? key : null;
    }

    private static bool Float(string? text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private static bool Unsigned(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}

internal static class SchemaRecordFlags
{
    public static uint MaskOf(string signature, string path, string name)
    {
        try
        {
            return Radicle.Interop.RecordFieldSchemaEx.ValueOf(signature, path, name) is { } mask
                ? unchecked((uint)mask)
                : 0u;
        }
        catch (DllNotFoundException)
        {
            return 0u;
        }
    }
}

internal static class ExplosionFlagNames
{
    public const string Table = "explosionFlags";
    public const string IgnoreLineOfSight = "Ignore line of sight";
    public const string KnockDownAlways = "Knock down always";
    public const string KnockDownByFormula = "Knock down by formula";

    public static ExplosionFlagMasks Masks()
    {
        try
        {
            var table = Radicle.Interop.EditorSchemas.FlagTable(Table) ?? [];
            uint Of(string label)
            {
                foreach (var entry in table)
                    if (entry.Label == label)
                        return entry.Bit;
                return 0u;
            }

            return new ExplosionFlagMasks(Of(IgnoreLineOfSight), Of(KnockDownAlways), Of(KnockDownByFormula));
        }
        catch (DllNotFoundException ex)
        {
            global::System.Diagnostics.Trace.TraceWarning($"ExplosionFlagNames.Masks: Radicle library not found, explosion flags ignored: {ex.Message}");
            return default;
        }
    }
}

internal static class ProjectileFlagNames
{
    public const string Path = "PROJ\\Flags";
    public const string Gravity = "Gravity";
    public const string Proximity = "Proximity";
    public const string Mine = "Mine";
    public const string Timer = "Timer";
    public const string Explosive = "Explosive";
    public const string CanBePickedUp = "Can Be Picked Up";

    public static uint MaskOf(string name) => SchemaRecordFlags.MaskOf("PROJ", Path, name);
}

public static class ProjectileRecords
{
    public static ProjectileInfo? Read(IRecordReader reader, string projectileKey)
    {
        if (EffectRecordFields.Decode(reader, projectileKey, "PROJ") is { } decoded)
        {
            if (!EffectRecordFields.Float(decoded, "speed", out var dSpeed)
                || !EffectRecordFields.Float(decoded, "gravity", out var dGravity)
                || !EffectRecordFields.Float(decoded, "range", out var dRange)
                || !EffectRecordFields.Float(decoded, "lifetime", out var dLifetime)
                || !EffectRecordFields.Float(decoded, "force", out var dForce)
                || !EffectRecordFields.Float(decoded, "collision_radius", out var dCollisionRadius)
                || !EffectRecordFields.Float(decoded, "explosion_proximity", out var dProximity)
                || !EffectRecordFields.Float(decoded, "explosion_timer", out var dTimer)
                || !EffectRecordFields.Unsigned(decoded, "type", out var dType)
                || !EffectRecordFields.Unsigned(decoded, "flags", out var dFlags)) return null;
            var dExplosion = EffectRecordFields.Link(decoded, "explosion_type");
            // DecodeEffectRecord does not expose PROJ\Model (only muzzle_flash_model) or PROJ\ArmDelay.
            var dModel = reader.Scalar(projectileKey, "PROJ\\Model");
            _ = Float(reader.Scalar(projectileKey, "PROJ\\ArmDelay"), out var dArmDelay);
            _ = EffectRecordFields.Float(decoded, "cone_spread", out var dConeSpread);
            return WithThrowableFlags(new ProjectileInfo(
                projectileKey,
                new ProjectileMotion(dSpeed, dGravity, dRange, dLifetime),
                new ProjectilePayload(dForce, dCollisionRadius, dProximity, dTimer),
                new ProjectileMine(dType, dFlags, dExplosion, string.IsNullOrEmpty(dModel) ? null : dModel))
                {
                    ConeSpread = float.IsFinite(dConeSpread) && dConeSpread > 0f ? dConeSpread : 0f,
                },
                dFlags, dArmDelay);
        }

        if (reader.Signature(projectileKey) != "PROJ") return null;
        if (!Float(reader.Scalar(projectileKey, "PROJ\\Speed"), out var speed)
            || !Float(reader.Scalar(projectileKey, "PROJ\\Gravity"), out var gravity)
            || !Float(reader.Scalar(projectileKey, "PROJ\\Range"), out var range)
            || !Float(reader.Scalar(projectileKey, "PROJ\\Lifetime"), out var lifetime)
            || !Float(reader.Scalar(projectileKey, "PROJ\\Force"), out var force)
            || !Float(reader.Scalar(projectileKey, "PROJ\\CollisionRadius"), out var collisionRadius)
            || !Float(reader.Scalar(projectileKey, "PROJ\\ExplosionProximity"), out var proximity)
            || !Float(reader.Scalar(projectileKey, "PROJ\\ExplosionTimer"), out var timer)
            || !Unsigned(reader.Scalar(projectileKey, "PROJ\\Type"), out var type)
            || !Unsigned(reader.Scalar(projectileKey, "PROJ\\Flags"), out var flags)) return null;
        var explosion = reader.Scalar(projectileKey, "PROJ\\ExplosionType");
        var model = reader.Scalar(projectileKey, "PROJ\\Model");
        _ = Float(reader.Scalar(projectileKey, "PROJ\\ArmDelay"), out var armDelay);
        _ = Float(reader.Scalar(projectileKey, "PROJ\\ConeSpread"), out var coneSpread);
        return WithThrowableFlags(new ProjectileInfo(
            projectileKey,
            new ProjectileMotion(speed, gravity, range, lifetime),
            new ProjectilePayload(force, collisionRadius, proximity, timer),
            new ProjectileMine(type, flags, string.IsNullOrEmpty(explosion) ? null : explosion, string.IsNullOrEmpty(model) ? null : model))
            {
                ConeSpread = float.IsFinite(coneSpread) && coneSpread > 0f ? coneSpread : 0f,
            },
            flags, armDelay);
    }

    public static ProjectileInfo? ReadThrowable(IRecordReader reader, string projectileKey)
    {
        var scale = (float)WorldScale.Fo4ToGodot;
        const float gravityMetersPerSecondSquared = 9.81f;
        if (EffectRecordFields.Decode(reader, projectileKey, "PROJ") is { } decoded)
        {
            if (!EffectRecordFields.Float(decoded, "speed", out var dSpeed)
                || !EffectRecordFields.Unsigned(decoded, "flags", out var dFlags)) return null;
            _ = EffectRecordFields.Float(decoded, "gravity", out var dGravity);
            _ = EffectRecordFields.Float(decoded, "range", out var dRange);
            _ = EffectRecordFields.Float(decoded, "explosion_timer", out var dTimer);
            _ = EffectRecordFields.Float(decoded, "explosion_proximity", out var dProximity);
            _ = EffectRecordFields.Unsigned(decoded, "type", out var dType);
            // DecodeEffectRecord does not expose PROJ\Model or PROJ\ArmDelay.
            _ = Float(reader.Scalar(projectileKey, "PROJ\\ArmDelay"), out var dArmDelay);
            var dExplosion = EffectRecordFields.Link(decoded, "explosion_type");
            var dModel = reader.Scalar(projectileKey, "PROJ\\Model") is { Length: > 0 } dText ? dText : null;
            return WithThrowableFlags(new ProjectileInfo(
                projectileKey,
                new ProjectileMotion(dSpeed * scale, dGravity * gravityMetersPerSecondSquared, dRange * scale, 0f),
                new ProjectilePayload(0f, 0f, dProximity * scale, dTimer),
                new ProjectileMine(dType, dFlags, dExplosion, dModel)),
                dFlags, dArmDelay);
        }

        if (reader.Signature(projectileKey) != "PROJ") return null;
        if (!Float(reader.Scalar(projectileKey, "PROJ\\Speed"), out var speed)
            || !Unsigned(reader.Scalar(projectileKey, "PROJ\\Flags"), out var flags)) return null;
        _ = Float(reader.Scalar(projectileKey, "PROJ\\Gravity"), out var gravity);
        _ = Float(reader.Scalar(projectileKey, "PROJ\\Range"), out var range);
        _ = Float(reader.Scalar(projectileKey, "PROJ\\Timer"), out var timer);
        if (timer == 0) _ = Float(reader.Scalar(projectileKey, "PROJ\\ExplosionTimer"), out timer);
        _ = Float(reader.Scalar(projectileKey, "PROJ\\ProximityRadius"), out var proximity);
        if (proximity == 0) _ = Float(reader.Scalar(projectileKey, "PROJ\\ExplosionProximity"), out proximity);
        _ = Float(reader.Scalar(projectileKey, "PROJ\\ArmDelay"), out var armDelay);
        _ = Unsigned(reader.Scalar(projectileKey, "PROJ\\Type"), out var type);
        var explosion = RecordRows.Link(reader, projectileKey, "PROJ\\Explosion")
            ?? (reader.Scalar(projectileKey, "PROJ\\ExplosionType") is { Length: > 0 } expType ? expType : null);
        var model = reader.Scalar(projectileKey, "PROJ\\Model") is { Length: > 0 } text ? text : null;
        return WithThrowableFlags(new ProjectileInfo(
            projectileKey,
            new ProjectileMotion(speed * scale, gravity * gravityMetersPerSecondSquared, range * scale, 0f),
            new ProjectilePayload(0f, 0f, proximity * scale, timer),
            new ProjectileMine(type, flags, explosion, model)),
            flags, armDelay);
    }

    private static ProjectileInfo WithThrowableFlags(ProjectileInfo info, uint flags, double armDelay)
    {
        var masks = Masks();
        var hasProximity = masks.Proximity != 0 ? ProjectileFlagMasks.Has(flags, masks.Proximity) : info.ExplosionProximity > 0f;
        return info with
        {
            ArmDelaySeconds = armDelay,
            IsMine = masks.Mine != 0 ? ProjectileFlagMasks.Has(flags, masks.Mine) : hasProximity,
            HasGravity = masks.Gravity != 0 ? ProjectileFlagMasks.Has(flags, masks.Gravity) : info.Gravity > 0f,
            HasProximity = hasProximity,
            HasTimer = masks.Timer != 0 ? ProjectileFlagMasks.Has(flags, masks.Timer) : info.ExplosionTimer > 0f,
            HasExplosionFlag = masks.Explosive != 0 ? ProjectileFlagMasks.Has(flags, masks.Explosive) : !string.IsNullOrEmpty(info.ExplosionKey),
            CanBePickedUp = masks.CanBePickedUp != 0 ? ProjectileFlagMasks.Has(flags, masks.CanBePickedUp) : hasProximity,
        };
    }

    private static ProjectileFlagMasks Masks() => new(
        ProjectileFlagNames.MaskOf(ProjectileFlagNames.Gravity),
        ProjectileFlagNames.MaskOf(ProjectileFlagNames.Proximity),
        ProjectileFlagNames.MaskOf(ProjectileFlagNames.Timer),
        ProjectileFlagNames.MaskOf(ProjectileFlagNames.Explosive),
        ProjectileFlagNames.MaskOf(ProjectileFlagNames.Mine),
        ProjectileFlagNames.MaskOf(ProjectileFlagNames.CanBePickedUp));

    public static string? ExplosionLink(IRecordReader reader, string projectileKey) =>
        EffectRecordFields.Decode(reader, projectileKey, "PROJ") is { } decoded
            ? EffectRecordFields.Link(decoded, "explosion_type")
            : reader.Signature(projectileKey) == "PROJ" ? RecordRows.Link(reader, projectileKey, "PROJ\\Explosion") : null;

    public static string? Model(IRecordReader reader, string projectileKey) =>
        reader.Signature(projectileKey) == "PROJ" && reader.Scalar(projectileKey, "PROJ\\Model") is { Length: > 0 } model ? model : null;

    public static string? ExplosionKey(IRecordReader reader, string projectileKey)
    {
        var key = EffectRecordFields.Decode(reader, projectileKey, "PROJ") is { } decoded
            ? EffectRecordFields.Link(decoded, "explosion_type")
            : reader.Signature(projectileKey) == "PROJ" ? reader.Scalar(projectileKey, "PROJ\\ExplosionType") : null;
        return string.IsNullOrEmpty(key) || reader.Signature(key) != "EXPL" ? null : key;
    }

    public static string? ProjectileOfLinks(IRecordReader reader, string? overrideProjectileKey, string? ammoKey)
    {
        if (!string.IsNullOrEmpty(overrideProjectileKey) && reader.Signature(overrideProjectileKey) == "PROJ")
            return overrideProjectileKey;
        if (string.IsNullOrEmpty(ammoKey) || reader.Signature(ammoKey) != "AMMO") return null;
        var proj = reader.Scalar(ammoKey, "AMMO\\Projectile");
        return string.IsNullOrEmpty(proj) || reader.Signature(proj) != "PROJ" ? null : proj;
    }

    public static ProjectileInfo? ReadForLinks(IRecordReader reader, string? overrideProjectileKey, string? ammoKey) =>
        ProjectileOfLinks(reader, overrideProjectileKey, ammoKey) is { } proj ? Read(reader, proj) : null;

    public static string? ProjectileOfWeapon(IRecordReader reader, string weaponKey) =>
        ProjectileOfLinks(reader, reader.Scalar(weaponKey, "WEAP\\OverrideProjectile"), reader.Scalar(weaponKey, "WEAP\\Ammo"));

    public static ProjectileInfo? ReadForWeapon(IRecordReader reader, string weaponKey) =>
        ProjectileOfWeapon(reader, weaponKey) is { } proj ? Read(reader, proj) : null;

    private static bool Float(string? text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private static bool Unsigned(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}

public static class KnockbackRecordSettings
{
    public static KnockbackSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return KnockbackSettings.Read(editorId => reader.FindEditorId(editorId, "GMST") is { } id ? SafeScalar(reader, id) : null);
    }

    private static string? SafeScalar(IRecordReader reader, string id) => reader.Scalar(id, GmstSettings.FloatPath);
}

public static class DeathForceRecordSettings
{
    public static DeathForceSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return DeathForceSettings.Read(editorId => GmstSettings.FloatValue(reader, editorId));
    }
}

public static class HazardRecords
{
    public static HazardInfo? Read(IRecordReader reader, string hazardKey)
    {
        if (reader.Signature(hazardKey) != "HAZD") return null;
        if (!Float(reader.Scalar(hazardKey, "HAZD\\Radius"), out var radius)
            || !Float(reader.Scalar(hazardKey, "HAZD\\Lifetime"), out var lifetime)
            || !Float(reader.Scalar(hazardKey, "HAZD\\TargetInterval"), out var interval)
            || !Unsigned(reader.Scalar(hazardKey, "HAZD\\Limit"), out var limit)
            || !Unsigned(reader.Scalar(hazardKey, "HAZD\\Flags"), out var flags)) return null;
        var affectsPlayerOnly = SchemaRecordFlags.MaskOf("HAZD", "HAZD\\Flags", "Affects Player Only") is var mask && mask != 0 && (flags & mask) != 0;
        return new HazardInfo(radius, lifetime, interval, limit, affectsPlayerOnly, RecordRows.Link(reader, hazardKey, "HAZD\\Spell"));
    }

    public static HazardDetails? ReadDetails(IRecordReader reader, string hazardKey)
    {
        if (reader.Signature(hazardKey) != "HAZD") return null;
        if (!Unsigned(reader.Scalar(hazardKey, "HAZD\\Flags"), out var rawFlags)) return null;
        uint normalized = 0;
        normalized |= FlagBit(rawFlags, "Inherit Duration From Spawn Spell", HazardFlags.InheritDurationFromSpawnSpell);
        normalized |= FlagBit(rawFlags, "Align To Impact Normal", HazardFlags.AlignToImpactNormal);
        normalized |= FlagBit(rawFlags, "Inherit Radius From Spawn Spell", HazardFlags.InheritRadiusFromSpawnSpell);
        normalized |= FlagBit(rawFlags, "Drop To Ground", HazardFlags.DropToGround);
        normalized |= FlagBit(rawFlags, "Affects Player Only", HazardFlags.AffectsPlayerOnly);
        normalized |= FlagBit(rawFlags, "Taper Effectiveness By Proximity", HazardFlags.TaperEffectivenessByProximity);
        var model = reader.Scalar(hazardKey, "HAZD\\Model");
        var sound = RecordRows.Link(reader, hazardKey, "HAZD\\Sound");
        var light = RecordRows.Link(reader, hazardKey, "HAZD\\Light");
        var imad = RecordRows.Link(reader, hazardKey, "HAZD\\ImageSpaceModifier");
        Float(reader.Scalar(hazardKey, "HAZD\\FullEffectRadius"), out var taperFull);
        Float(reader.Scalar(hazardKey, "HAZD\\TaperWeight"), out var taperWeight);
        Float(reader.Scalar(hazardKey, "HAZD\\TaperCurve"), out var taperCurve);
        return new HazardDetails(
            normalized,
            string.IsNullOrWhiteSpace(model) ? null : model,
            sound,
            light,
            imad,
            taperFull,
            taperWeight,
            taperCurve);
    }

    private static uint FlagBit(uint rawFlags, string schemaName, HazardFlags fallback)
    {
        var mask = SchemaRecordFlags.MaskOf("HAZD", "HAZD\\Flags", schemaName);
        return mask != 0 && (rawFlags & mask) != 0 ? (uint)fallback : 0u;
    }

    private static bool Float(string? text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private static bool Unsigned(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Globalization;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Combat;
    using global::OpenCommonwealth.Services.Ui.PipBoy;

public sealed class RecordAlchEffects
{
    private readonly IRecordReader _reader;

    public RecordAlchEffects(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public IReadOnlyList<ConsumableEffect>? Read(string id) => ReadAs(id, "ALCH");

    public IReadOnlyList<ConsumableEffect>? ReadSpell(string id) => ReadAs(id, "SPEL", "ENCH");

    private IReadOnlyList<ConsumableEffect>? ReadAs(string id, params string[] signatures)
    {
        var beforeRead = _reader.FailureCount;
        if (Array.IndexOf(signatures, _reader.Signature(id)) < 0) return null;
        var effects = Map(_reader.MagicEffectRows(id));
        return _reader.FailureCount == beforeRead ? effects : null;
    }

    internal static IReadOnlyList<ConsumableEffect>? Map(IReadOnlyList<MagicEffectRow>? rows)
    {
        if (rows is null) return null;
        var effects = new List<ConsumableEffect>(rows.Count);
        foreach (var row in rows)
        {
            if (string.IsNullOrEmpty(row.EffectId) || !float.IsFinite(row.Magnitude)) return null;
            effects.Add(new ConsumableEffect(row.EffectId, row.Magnitude, (int)Math.Min(row.Duration, int.MaxValue), row.Conditional));
        }
        return effects;
    }
}

public sealed class RecordChemRecords(IRecordReader reader, IMagicEffectRecords magic,
    Func<string, IReadOnlyList<ConsumableEffect>?>? spellEffects = null) : IChemRecords
{
    public const string AddictionChancePath = "ALCH\\AddictionChance";
    public const string AddictionLinkPath = "ALCH\\Addiction";
    public const string SpellTypePath = "SPEL\\Type";
    public const string AddictionChanceGmst = "fAddictionUsageMonitorThreshold";
    public const double DefaultMonitorThreshold = 25.0;

    private readonly Dictionary<string, ChemDefinition?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ChemDefinition? Of(string itemId)
    {
        if (_cache.TryGetValue(itemId, out var cached)) return cached;
        var failuresBefore = reader.FailureCount;
        var definition = Read(itemId);
        if (reader.FailureCount == failuresBefore) _cache[itemId] = definition;
        return definition;
    }

    private ChemDefinition? Read(string itemId)
    {
        if (reader.Signature(itemId) != "ALCH") return null;
        var chance = Chance(itemId);
        var spell = AddictionSpell(itemId);
        var cures = HasCureEffect(itemId) || (spell is not null && HasCureEffect(spell));
        if (spell is null && chance <= 0 && !cures) return null;
        var group = spell ?? itemId;
        return new ChemDefinition(itemId, group, chance, spell is not null ? Withdrawal(spell, group) : [], cures, spell,
            GmstSettings.FloatOrNull(reader, AddictionChanceGmst) ?? DefaultMonitorThreshold);
    }

    private double Chance(string itemId) =>
        double.TryParse(reader.Scalar(itemId, AddictionChancePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var chance)
            && double.IsFinite(chance) ? chance : 0;

    private string? AddictionSpell(string itemId)
    {
        var link = RecordRows.Format(reader.Scalar(itemId, AddictionLinkPath));
        if (link is null || reader.Signature(link) != "SPEL") return null;
        return SpellTypeDecoder.Of(reader.Scalar(link, SpellTypePath)) == SpellTypeKind.Addiction ? link : null;
    }

    private bool HasCureEffect(string ownerKey) =>
        spellEffects?.Invoke(ownerKey) is { } effects
        && effects.Any(effect => !effect.Conditional
            && magic.Of(effect.EffectId) is { Archetype: MagicEffectKind.CureAddiction, Conditions: 0 });

    private IReadOnlyList<ChemWithdrawal> Withdrawal(string spellKey, string group)
    {
        if (spellEffects?.Invoke(spellKey) is not { } effects) return [];
        var rows = new List<ChemWithdrawal>();
        foreach (var effect in effects)
        {
            if (effect.Conditional || magic.Of(effect.EffectId) is not { } info) continue;
            var detrimental = (info.Flags & VitalsEffects.DetrimentalFlag) != 0;
            var held = info.Archetype == MagicEffectKind.PeakValueModifier
                || (info.Archetype == MagicEffectKind.ValueModifier && detrimental && (info.Flags & VitalsEffects.RecoverFlag) != 0);
            if (!held || info.Conditions != 0) continue;
            var actorValue = info.ActorValueName;
            if (actorValue is null || actorValue.Length == 0) continue;
            if (!double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) continue;
            rows.Add(new ChemWithdrawal(group, actorValue, detrimental ? -effect.Magnitude : effect.Magnitude));
        }
        return rows;
    }
}
}
