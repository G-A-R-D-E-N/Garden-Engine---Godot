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

    public RadicleObjectMods(Func<string, IReadOnlyList<OmodPropertyEntry>?> read, Func<string, double?>? ammoDamage = null)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _ammoDamage = ammoDamage;
    }

    public double? AmmoDamage(string ammoKey) => _ammoDamage?.Invoke(ammoKey);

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
        var resistLink = _reader.Scalar(effectKey, "MGEF\\ResistValue");
        var keywords = _reader.KeywordsOf(effectKey);
        return new MagicEffectInfo(MagicEffectArchetypes.KindOf(code, _schema), flags, tracked, conditions, EditorIdOf(link, tracked),
            string.IsNullOrEmpty(resistLink) ? null : _reader.EditorId(resistLink), keywords.Count > 0 ? keywords : null) { ActorValueKey = link };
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

public static class ExplosionRecords
{
    public static ExplosionInfo? Read(IRecordReader reader, string explosionKey)
    {
        if (reader.Signature(explosionKey) != "EXPL") return null;
        if (!Float(reader.Scalar(explosionKey, "EXPL\\Damage"), out var damage)
            || !Float(reader.Scalar(explosionKey, "EXPL\\Force"), out var force)
            || !Float(reader.Scalar(explosionKey, "EXPL\\InnerRadius"), out var inner)
            || !Float(reader.Scalar(explosionKey, "EXPL\\OuterRadius"), out var outer)
            || !Unsigned(reader.Scalar(explosionKey, "EXPL\\Flags"), out var flags)) return null;
        var stagger = int.TryParse(reader.Scalar(explosionKey, "EXPL\\StaggerMagnitude"), global::System.Globalization.NumberStyles.Integer, global::System.Globalization.CultureInfo.InvariantCulture, out var magnitude)
            ? StaggerMagnitudeRules.Clamp(magnitude) : 0;
        var isRadius = Float(reader.Scalar(explosionKey, "EXPL\\ISRadius"), out var radius) && radius > 0 ? radius : 0f;
        var imad = RecordRows.Link(reader, explosionKey, "EXPL\\ImageSpaceModifier");
        return new ExplosionInfo(new ExplosionBlast(damage, force, flags, stagger), new ExplosionRadii(inner, outer), new ExplosionImageSpace(isRadius, imad));
    }

    public static string? Model(IRecordReader reader, string explosionKey) =>
        reader.Signature(explosionKey) == "EXPL" && reader.Scalar(explosionKey, "EXPL\\Model") is { Length: > 0 } model ? model : null;

    public static string? PlacedObjectLink(IRecordReader reader, string explosionKey) =>
        reader.Signature(explosionKey) == "EXPL" ? RecordRows.Link(reader, explosionKey, "EXPL\\PlacedObject") : null;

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
        return WithThrowableFlags(new ProjectileInfo(
            projectileKey,
            new ProjectileMotion(speed, gravity, range, lifetime),
            new ProjectilePayload(force, collisionRadius, proximity, timer),
            new ProjectileMine(type, flags, string.IsNullOrEmpty(explosion) ? null : explosion, string.IsNullOrEmpty(model) ? null : model)),
            flags, armDelay);
    }

    public static ProjectileInfo? ReadThrowable(IRecordReader reader, string projectileKey)
    {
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
        var scale = (float)WorldScale.Fo4ToGodot;
        const float gravityMetersPerSecondSquared = 9.81f;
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
        reader.Signature(projectileKey) == "PROJ" ? RecordRows.Link(reader, projectileKey, "PROJ\\Explosion") : null;

    public static string? Model(IRecordReader reader, string projectileKey) =>
        reader.Signature(projectileKey) == "PROJ" && reader.Scalar(projectileKey, "PROJ\\Model") is { Length: > 0 } model ? model : null;

    public static string? ExplosionKey(IRecordReader reader, string projectileKey)
    {
        if (reader.Signature(projectileKey) != "PROJ") return null;
        var key = reader.Scalar(projectileKey, "PROJ\\ExplosionType");
        return string.IsNullOrEmpty(key) || reader.Signature(key) != "EXPL" ? null : key;
    }

    public static string? ProjectileOfWeapon(IRecordReader reader, string weaponKey)
    {
        var overrideProj = reader.Scalar(weaponKey, "WEAP\\OverrideProjectile");
        if (!string.IsNullOrEmpty(overrideProj) && reader.Signature(overrideProj) == "PROJ") return overrideProj;
        var ammo = reader.Scalar(weaponKey, "WEAP\\Ammo");
        if (string.IsNullOrEmpty(ammo) || reader.Signature(ammo) != "AMMO") return null;
        var proj = reader.Scalar(ammo, "AMMO\\Projectile");
        return string.IsNullOrEmpty(proj) || reader.Signature(proj) != "PROJ" ? null : proj;
    }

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
        return DeathForceSettings.Read(editorId => reader.FindEditorId(editorId, "GMST") is { } id ? reader.Scalar(id, GmstSettings.FloatPath) : null);
    }

    public static double DismemberChance(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return DeathForceSettings.DismemberChance(editorId => reader.FindEditorId(editorId, "GMST") is { } id ? reader.Scalar(id, GmstSettings.IntegerPath) : null);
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

    private readonly Dictionary<string, ChemDefinition?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ChemDefinition? Of(string itemId)
    {
        if (_cache.TryGetValue(itemId, out var cached)) return cached;
        var definition = Read(itemId);
        _cache[itemId] = definition;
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
        return new ChemDefinition(itemId, group, chance, spell is not null ? Withdrawal(spell, group) : [], cures, spell);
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
            if (info.Archetype != MagicEffectKind.PeakValueModifier || info.Conditions != 0) continue;
            var actorValue = info.ActorValueName;
            if (actorValue is null || actorValue.Length == 0) continue;
            if (!double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) continue;
            var detrimental = (info.Flags & VitalsEffects.DetrimentalFlag) != 0;
            rows.Add(new ChemWithdrawal(group, actorValue, detrimental ? -effect.Magnitude : effect.Magnitude));
        }
        return rows;
    }
}
}
