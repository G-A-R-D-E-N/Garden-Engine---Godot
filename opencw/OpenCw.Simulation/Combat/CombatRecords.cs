namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
public sealed class RadicleObjectMods : IObjectModRecords
{
    private readonly Func<string, IReadOnlyList<OmodPropertyEntry>?> _read;

    public RadicleObjectMods(Func<string, IReadOnlyList<OmodPropertyEntry>?> read)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
    }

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
        var resistLink = _reader.Scalar(effectKey, "MGEF\\ResistActorValue");
        var keywords = _reader.KeywordsOf(effectKey);
        return new MagicEffectInfo(MagicEffectArchetypes.KindOf(code, _schema), flags, tracked, conditions, EditorIdOf(link, tracked),
            string.IsNullOrEmpty(resistLink) ? null : _reader.EditorId(resistLink), keywords.Count > 0 ? keywords : null);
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
        return new ExplosionInfo(damage, force, inner, outer, flags, stagger);
    }

    public static string? Model(IRecordReader reader, string explosionKey) =>
        reader.Signature(explosionKey) == "EXPL" && reader.Scalar(explosionKey, "EXPL\\Model") is { Length: > 0 } model ? model : null;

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
        return new ProjectileInfo(
            projectileKey,
            new ProjectileMotion(speed, gravity, range, lifetime),
            new ProjectilePayload(force, collisionRadius, proximity, timer),
            new ProjectileMine(type, flags, string.IsNullOrEmpty(explosion) ? null : explosion, string.IsNullOrEmpty(model) ? null : model));
    }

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
        return new HazardInfo(radius, lifetime, interval, limit, flags, RecordRows.Link(reader, hazardKey, "HAZD\\Spell"));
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
    using global::Radicle.Interop;

public sealed class RadicleAlchEffects
{
    private readonly RadicleEnvironment _env;

    public RadicleAlchEffects(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
    }

    public IReadOnlyList<ConsumableEffect>? Read(string id) => ReadAs(id, "ALCH");

    public IReadOnlyList<ConsumableEffect>? ReadSpell(string id) => ReadAs(id, "SPEL", "ENCH");

    private IReadOnlyList<ConsumableEffect>? ReadAs(string id, params string[] signatures)
    {
        try
        {
            if (!RecordKey.TryParse(id, out var plugin, out var local) || _env.Winner(new FormKey(plugin, local)) is not { } record) return null;
            if (Array.IndexOf(signatures, _env.Info(record).Signature) < 0) return null;
            return Map(_env.MagicEffects(record));
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<ConsumableEffect>? Map(IReadOnlyList<MagicEffectEntry> entries)
    {
        var effects = new List<ConsumableEffect>(entries.Count);
        foreach (var e in entries)
        {
            if (e.Effect is not { } key || !float.IsFinite(e.Magnitude)) return null;
            effects.Add(new ConsumableEffect(RecordKey.Format(key), e.Magnitude, (int)Math.Min(e.Duration, int.MaxValue), e.Conditional));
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
