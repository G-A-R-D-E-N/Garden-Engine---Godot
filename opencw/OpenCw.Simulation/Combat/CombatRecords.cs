namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
public sealed class RadicleObjectMods(Func<FormKey, OmodPropertiesRecord?> read) : IObjectModRecords
{
    public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey)
    {
        if (!RecordKey.TryParse(modKey, out var plugin, out var local)) return null;
        OmodPropertiesRecord? record;
        try
        {
            record = read(new FormKey(plugin, local));
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
        return record?.Properties;
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed class RecordMagicEffects(IRecordReader reader) : IMagicEffectRecords
{
    public MagicEffectInfo? Of(string effectKey)
    {
        if (reader.Signature(effectKey) != "MGEF") return null;
        if (!Number(reader.Scalar(effectKey, "MGEF\\Archetype"), out var archetype) || !Number(reader.Scalar(effectKey, "MGEF\\Flags"), out var flags)) return null;
        if (reader.ConditionCount(effectKey) is not { } conditions) return null;
        var link = reader.Scalar(effectKey, "MGEF\\ActorValue");
        return new MagicEffectInfo(archetype, flags, string.IsNullOrEmpty(link) ? null : reader.EditorId(link), conditions);
    }

    public string Label(string effectKey) => reader.Name(effectKey) ?? reader.EditorId(effectKey) ?? effectKey;

    private static bool Number(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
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
        return new ExplosionInfo(damage, force, inner, outer, flags);
    }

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
}
