using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Radicle.Interop;
using BodyPartType = Radicle.Interop.Native.BodyPartType;
using OpenCommonwealth.Services.Papyrus.Owners;

internal static class LimbRecordKey
{
    public static string Format(FormKey key) =>
        string.Create(CultureInfo.InvariantCulture, $"{key.LocalId:X6}:{key.Plugin}");

    public static string? FormatNonZero(string? text) =>
        TryParse(text, out var plugin, out var local) && local != 0 ? $"{local:X6}:{plugin}" : null;

    public static string? FormatActorValue(FormKey? key) =>
        key is { LocalId: not 0 } value ? Format(value) : null;

    public static bool TryParse(string? id, out string plugin, out uint localId)
    {
        plugin = string.Empty;
        localId = 0;
        if (id is null) return false;
        var colon = id.IndexOf(':');
        if (colon <= 0 || colon == id.Length - 1
            || !uint.TryParse(id.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out localId))
            return false;
        plugin = id[(colon + 1)..];
        return true;
    }
}

namespace OpenCommonwealth.Services.Papyrus.Actors
{

public sealed class RadicleActorBodyPartSource : IActorBodyPartSource
{
    private const string NpcRacePath = "NPC_\\Race";
    private const string NpcTemplateFlagsPath = "NPC_\\TemplateFlags";
    private const string RaceBodyPartDataPath = "RACE\\BodyPartData";

    private readonly RadicleEnvironment _env;
    private readonly StringTables? _strings;
    private readonly Func<StringTables?>? _stringsProvider;
    private readonly Dictionary<string, IReadOnlyList<ActorBodyPartRule>?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public RadicleActorBodyPartSource(RadicleEnvironment env, StringTables? strings = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
        _strings = strings;
    }

    public RadicleActorBodyPartSource(RadicleEnvironment env, Func<StringTables?> stringsProvider)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(stringsProvider);
        _env = env;
        _stringsProvider = stringsProvider;
    }

    public IReadOnlyList<ActorBodyPartRule>? Rules(PapyrusOwnerId actor)
    {
        ActorBodyPartRule[]? Map(IReadOnlyList<BodyPartRecord> parts) => parts
            .Select(part => part.Node is { } node && MapPart(node.PartType) is { } mapped
                ? new ActorBodyPartRule(mapped, node.DamageMult, node.HealthPercent / 100f,
                    LimbRecordKey.FormatActorValue(node.ActorValue))
                : null)
            .OfType<ActorBodyPartRule>()
            .Where(rule => rule.HealthShare > 0f)
            .GroupBy(rule => rule.Part)
            .Select(group => group.Last())
            .OrderBy(rule => rule.Part)
            .ToArray();

        try
        {
            var baseKey = actor.BaseFormKey;
            if (_cache.TryGetValue(baseKey, out var cached)) return cached;
            var rules = BodyPartDataFor(baseKey) is { } parts ? Map(parts) : null;
            if (rules is { Length: 0 }) rules = null;
            _cache[baseKey] = rules;
            return rules;
        }
        catch (Exception error) when (error is RadicleException or ArgumentException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    public IReadOnlyList<BodyPartRecord>? BodyPartDataFor(string actorBaseKey)
    {
        if (string.IsNullOrWhiteSpace(actorBaseKey)) return null;
        if (Winner(actorBaseKey) is not { } npc || _env.Info(npc).Signature != "NPC_") return null;
        var raceKey = RaceOf(actorBaseKey);
        if (raceKey is null) return null;
        if (Winner(raceKey) is not { } race || _env.Info(race).Signature != "RACE") return null;
        var bptdKey = Link(race, RaceBodyPartDataPath);
        if (bptdKey is null) return null;
        if (Winner(bptdKey) is not { } bptd || _env.Info(bptd).Signature != "BPTD") return null;
        return _env.BodyPartData(bptd, _stringsProvider is not null ? _stringsProvider() : _strings).Parts;
    }

    public FormKey? ActorValueOf(PapyrusOwnerId actor, ActorBodyPart part) =>
        Rules(actor)?.FirstOrDefault(rule => rule.Part == part)?.ActorValue is { } key
            && LimbRecordKey.TryParse(key, out var plugin, out var local)
            ? new FormKey(plugin, local)
            : null;

    private string? RaceOf(string npcKey)
    {
        var flags = uint.TryParse(Scalar(npcKey, NpcTemplateFlagsPath), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : uint.MaxValue;
        var owner = npcKey;
        if ((flags & 1u) != 0)
        {
            if (Winner(npcKey) is not { } npc) return null;
            var source = _env.NpcTemplateSource(npc, Radicle.Interop.Native.NpcTemplateSlot.Traits);
            if (source.Reason is not (Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc))
                return null;
            owner = LimbRecordKey.Format(source.Source);
        }
        return Link(Winner(owner), NpcRacePath);
    }

    private string? Scalar(string key, string path) =>
        Winner(key) is { } record ? _env.GetField(record, path) : null;

    private string? Link(Record? record, string path)
    {
        if (record is null) return null;
        var text = _env.GetField(record.Value, path);
        return LimbRecordKey.FormatNonZero(text);
    }

    private Record? Winner(string key) =>
        LimbRecordKey.TryParse(key, out var plugin, out var local) ? _env.Winner(new FormKey(plugin, local)) : null;

    public static ActorBodyPart? MapPart(BodyPartType type) => type switch
    {
        BodyPartType.Torso => ActorBodyPart.Torso,
        BodyPartType.Head1 or BodyPartType.Head2 => ActorBodyPart.Head,
        BodyPartType.LeftArm1 or BodyPartType.LeftArm2 => ActorBodyPart.LeftArm,
        BodyPartType.RightArm1 or BodyPartType.RightArm2 => ActorBodyPart.RightArm,
        BodyPartType.LeftLeg1 or BodyPartType.LeftLeg2 or BodyPartType.LeftLeg3 => ActorBodyPart.LeftLeg,
        BodyPartType.RightLeg1 or BodyPartType.RightLeg2 or BodyPartType.RightLeg3 => ActorBodyPart.RightLeg,
        _ => null,
    };
}

public static class LimbGameSettings
{
    public const string CrippleLimitSetting = "fCrippleLimit";
    public const string FloatPath = "GMST\\FloatValue";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RadicleEnvironment, object> CrippleCache = new();

    public static float CrippleFraction(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (CrippleCache.TryGetValue(env, out var cached) && cached is float value)
            return value;
        try
        {
            if (env.FindEditorId(CrippleLimitSetting, "GMST") is not { } gmst)
            {
                CrippleCache.AddOrUpdate(env, 0f);
                return 0f;
            }
            var text = env.GetField(gmst, FloatPath);
            float resolved = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && float.IsFinite(parsed)
                ? Math.Clamp(parsed / 100f, 0f, 1f)
                : 0f;
            CrippleCache.AddOrUpdate(env, resolved);
            return resolved;
        }
        catch (Exception error) when (error is RadicleException or ArgumentException or InvalidOperationException or ObjectDisposedException)
        {
            return 0f;
        }
    }
}
}
