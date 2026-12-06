namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Radicle.Interop;
using AliasKind = Radicle.Interop.Native.QuestAliasKind;
using FillType = Radicle.Interop.Native.QuestFillType;

internal static class RadicleSceneAliasReader
{
    private const uint OptionalAliasFlag = 1u << 1;

    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<FormKey, IReadOnlyList<AliasFillDef>>> s_aliasFills = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<FormKey, IReadOnlyDictionary<int, FormKey>>> s_locationAliases = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<FormKey, Lazy<IReadOnlyDictionary<FormKey, FormKey>>>> s_locationRefTypes = new();
    private static readonly ConditionalWeakTable<RadicleEnvironment, ConcurrentDictionary<FormKey, Lazy<IReadOnlyDictionary<int, FormKey>>>> s_aliasDisplayNames = new();

    internal static IReadOnlyList<AliasFillDef> ReadAliasFills(RadicleEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return Array.Empty<AliasFillDef>();
        var cache = s_aliasFills.GetOrCreateValue(env);
        if (cache.TryGetValue(form, out var cached)) return cached;
        return ReadAliasFills(env, form, questKey, cache, new HashSet<FormKey>(), new Dictionary<FormKey, IReadOnlyList<AliasFillDef>>(), out _);
    }

    private static IReadOnlyList<AliasFillDef> ReadAliasFills(
        RadicleEnvironment env,
        FormKey form,
        string questKey,
        ConcurrentDictionary<FormKey, IReadOnlyList<AliasFillDef>> cache,
        HashSet<FormKey> inProgress,
        Dictionary<FormKey, IReadOnlyList<AliasFillDef>> local,
        out bool hitCycle)
    {
        hitCycle = false;
        if (cache.TryGetValue(form, out var cached)) return cached;
        if (local.TryGetValue(form, out var localCached)) return localCached;
        if (!inProgress.Add(form))
        {
            hitCycle = true;
            return Array.Empty<AliasFillDef>();
        }
        try
        {
            if (QuestStructure.ReadEnv(env, form) is not { } read)
            {
                cache[form] = Array.Empty<AliasFillDef>();
                return Array.Empty<AliasFillDef>();
            }
            var aliases = read.Structure.Aliases;
            var fills = new Dictionary<int, AliasFillDef>();
            var locations = new Dictionary<int, FormKey>();
            foreach (var alias in aliases)
            {
                if (alias.Kind != AliasKind.Reference || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
                var id = (int)rawId;
                if (alias.Fill.Target is { } target && alias.Fill.Type is FillType.SpecificReference or FillType.UniqueActor)
                    fills[id] = new AliasFillDef(questKey, id, alias.Fill.Type == FillType.SpecificReference, target.ToString());
            }
            foreach (var alias in aliases)
            {
                if (alias.Kind != AliasKind.Location || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
                var id = (int)rawId;
                if (alias.Fill.Type == FillType.SpecificLocation && alias.Fill.Target is { } locTarget)
                    locations[id] = locTarget;
            }
            foreach (var alias in aliases)
            {
                if (alias.Kind != AliasKind.Reference || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
                var id = (int)rawId;
                if (fills.ContainsKey(id) || alias.Fill.Type != FillType.ExternalAliasReference) continue;
                if (alias.Fill.Target is not { } extQuest || alias.Fill.Alias is not { } extAliasId) continue;
                var extFills = ReadAliasFills(env, extQuest, extQuest.ToString(), cache, inProgress, local, out var childCycle);
                if (childCycle) hitCycle = true;
                if (extFills.FirstOrDefault(fill => fill.AliasId == extAliasId) is { } matched)
                    fills[id] = new AliasFillDef(questKey, id, matched.Specific, matched.Target, extQuest.ToString(), (int)extAliasId);
            }
            foreach (var alias in aliases)
            {
                if (alias.Kind != AliasKind.Location || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
                var id = (int)rawId;
                if (locations.ContainsKey(id)) continue;
                if (alias.Fill.Type == FillType.ReferenceAliasLocation && alias.Fill.Alias is { } refAliasId
                    && fills.TryGetValue(refAliasId, out var refFill) && refFill.Specific
                    && FormKeyComparer.TryParseKey(refFill.Target, out var refKey) && env.Winner(refKey) is { } refRecord
                    && env.Info(refRecord).Signature is "REFR" or "ACHR"
                    && env.PlacedReference(refRecord).LocationReference is { } refLoc)
                    locations[id] = refLoc;
                else if (alias.Fill.Type == FillType.ExternalAliasLocation && alias.Fill.Target is { } extQuest && alias.Fill.Alias is { } extLocAlias
                    && ResolveLocationAlias(env, extQuest, extLocAlias, new HashSet<FormKey> { form }) is { } extLoc)
                    locations[id] = extLoc;
            }
            foreach (var alias in aliases)
            {
                if (alias.Kind != AliasKind.Reference || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
                var id = (int)rawId;
                if (fills.ContainsKey(id)) continue;
                if (alias.Fill.Type == FillType.LocationAliasReference && alias.Fill.Alias is { } locAliasId && alias.Fill.SecondaryTarget is { } refTypeKey
                    && locations.TryGetValue(locAliasId, out var locKey)
                    && FindLocationRefTypeTarget(env, locKey, refTypeKey) is { } foundRef)
                    fills[id] = new AliasFillDef(questKey, id, true, foundRef.ToString());
            }
            var results = new List<AliasFillDef>(fills.Values);
            local[form] = results;
            if (!hitCycle) cache[form] = results;
            return results;
        }
        finally
        {
            inProgress.Remove(form);
        }
    }

    internal static IReadOnlyList<string> EmptyReferenceAliases(RadicleEnvironment env, string questKey, QuestAliasResolver resolver)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form) || QuestStructure.ReadEnv(env, form) is not { } read)
            return Array.Empty<string>();
        var failures = ReadAliasFillsReport(env, questKey).Failures.ToDictionary(failure => failure.AliasId);
        return read.Structure.Aliases
            .Where(alias => alias.Kind == AliasKind.Reference && alias.Id.HasValue)
            .Where(alias => string.IsNullOrWhiteSpace(resolver.Inspect(questKey, (int)alias.Id!.Value)))
            .Select(alias => failures.TryGetValue((int)alias.Id!.Value, out var failure)
                ? $"{questKey} alias {alias.Id}: {failure.Reason}"
                : $"{questKey} alias {alias.Id}: no live reference")
            .ToArray();
    }

    internal static AliasFillReport ReadAliasFillsReport(RadicleEnvironment env, string questKey)
    {
        var fills = ReadAliasFills(env, questKey);
        if (!FormKeyComparer.TryParseKey(questKey, out var form) || QuestStructure.ReadEnv(env, form) is not { } read)
            return new AliasFillReport(fills, Array.Empty<AliasFillFailure>());
        var filled = new HashSet<int>(fills.Select(fill => fill.AliasId));
        var failures = new List<AliasFillFailure>();
        foreach (var alias in read.Structure.Aliases)
        {
            if (alias.Kind != AliasKind.Reference || alias.Id is not { } rawId) continue;
            var id = (int)rawId;
            var required = ((alias.Flags ?? 0) & OptionalAliasFlag) == 0;
            if (!alias.Fill.Supported)
            {
                failures.Add(new AliasFillFailure(questKey, id, alias.Fill.Type.ToString(), required, "the alias fill could not be decoded"));
                continue;
            }
            if (alias.Fill.Type == FillType.None || filled.Contains(id)) continue;
            var reason = alias.Fill.Type switch
            {
                FillType.SpecificReference => "the specific reference target is missing",
                FillType.UniqueActor => "the unique actor target is missing",
                FillType.LocationAliasReference => "the location reference type did not resolve",
                FillType.ExternalAliasReference => "the external alias did not resolve",
                FillType.SpecificLocation or FillType.ReferenceAliasLocation or FillType.ExternalAliasLocation
                    => "the fill type fills a location alias, not a reference alias",
                _ => $"the alias fill type {alias.Fill.Type} is not implemented"
            };
            failures.Add(new AliasFillFailure(questKey, id, alias.Fill.Type.ToString(), required, reason));
        }
        return new AliasFillReport(fills, failures);
    }

    internal static bool TryReadLocationAlias(RadicleEnvironment env, string questKey, int aliasId, out FormKey? location)
    {
        location = null;
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return false;
        location = ResolveLocationAlias(env, form, aliasId, new HashSet<FormKey>());
        if (location is not null) return true;
        if (QuestStructure.ReadEnv(env, form) is not { } read) return false;
        var aliases = read.Structure.Aliases;
        var index = Enumerable.Range(0, aliases.Count).FirstOrDefault(i => aliases[i].Kind == AliasKind.Location && aliases[i].Id == (uint)aliasId, -1);
        return index >= 0 && aliases[index].Fill is { Supported: true, Type: FillType.None }
            && !read.Structure.ConditionLists.Any(list => list.Scope == Radicle.Interop.Native.QuestScope.Alias && list.Primary == (nuint)index && (!list.Supported || list.Conditions.Count > 0));
    }

    private static FormKey? ResolveLocationAlias(RadicleEnvironment env, FormKey questForm, int aliasId, HashSet<FormKey> inProgress)
    {
        var cache = s_locationAliases.GetOrCreateValue(env);
        if (cache.TryGetValue(questForm, out var cachedMap))
            return cachedMap.TryGetValue(aliasId, out var found) ? found : null;
        if (!inProgress.Add(questForm)) return null;
        try
        {
            if (QuestStructure.ReadEnv(env, questForm) is not { } read)
            {
                cache[questForm] = new Dictionary<int, FormKey>();
                return null;
            }
            var map = new Dictionary<int, FormKey>();
            var hitCycle = false;
            foreach (var item in read.Structure.Aliases)
            {
                if (item.Kind != AliasKind.Location || item.Id is not { } rawId || !item.Fill.Supported) continue;
                var id = (int)rawId;
                if (item.Fill.Type == FillType.SpecificLocation && item.Fill.Target is { } locTarget)
                    map[id] = locTarget;
                else if (item.Fill.Type == FillType.ExternalAliasLocation && item.Fill.Target is { } extQuest && item.Fill.Alias is { } extAlias)
                {
                    if (inProgress.Contains(extQuest)) hitCycle = true;
                    else if (ResolveLocationAlias(env, extQuest, extAlias, inProgress) is { } extLoc) map[id] = extLoc;
                }
            }
            if (!hitCycle) cache[questForm] = map;
            return map.TryGetValue(aliasId, out var resolved) ? resolved : null;
        }
        finally
        {
            inProgress.Remove(questForm);
        }
    }

    internal static FormKey? FindLocationRefTypeTarget(RadicleEnvironment env, FormKey locationKey, FormKey refTypeKey)
    {
        var cache = s_locationRefTypes.GetOrCreateValue(env);
        var map = cache.GetOrAdd(locationKey, key => new Lazy<IReadOnlyDictionary<FormKey, FormKey>>(() => ReadLocationRefTypeMap(env, key))).Value;
        return map.TryGetValue(refTypeKey, out var resolved) ? resolved : null;
    }

    private static IReadOnlyDictionary<FormKey, FormKey> ReadLocationRefTypeMap(RadicleEnvironment env, FormKey key)
    {
        try { return BuildLocationRefTypeMap(env, key); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[Scene] Failed to read location {key}: {error.Message}");
            return new Dictionary<FormKey, FormKey>();
        }
    }

    private static IReadOnlyDictionary<FormKey, FormKey> BuildLocationRefTypeMap(RadicleEnvironment env, FormKey locationKey)
    {
        if (env.Winner(locationKey) is not { } record || env.Info(record).Signature != "LCTN")
            return new Dictionary<FormKey, FormKey>();
        var refs = env.LocationRefTypes(record);
        var map = new Dictionary<FormKey, FormKey>();
        foreach (var entry in refs.SpecialRefs)
            if (!entry.Removed && !map.ContainsKey(entry.RefType))
                map[entry.RefType] = entry.Reference;
        return map;
    }

    internal static IReadOnlyDictionary<int, FormKey> ReadAliasDisplayNames(RadicleEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return new Dictionary<int, FormKey>();
        var cache = s_aliasDisplayNames.GetOrCreateValue(env);
        return cache.GetOrAdd(form, key => new Lazy<IReadOnlyDictionary<int, FormKey>>(() => ReadAliasDisplayNames(env, key))).Value;
    }

    private static IReadOnlyDictionary<int, FormKey> ReadAliasDisplayNames(RadicleEnvironment env, FormKey key)
    {
        try { return BuildAliasDisplayNames(env, key); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[Scene] Failed to read alias display names for {key}: {error.Message}");
            return new Dictionary<int, FormKey>();
        }
    }

    private static IReadOnlyDictionary<int, FormKey> BuildAliasDisplayNames(RadicleEnvironment env, FormKey form)
    {
        if (env.Winner(form) is not { } record || env.Info(record).Signature != "QUST")
            return new Dictionary<int, FormKey>();
        var result = new Dictionary<int, FormKey>();
        var read = QuestStructure.ReadEnv(env, form);
        if (read is null)
            throw new InvalidOperationException("Quest structure was not found");
        if (!read.Structure.AliasesSupported)
        {
            var reasons = read.Structure.Unsupported.Where(item => item.Scope == Radicle.Interop.Native.QuestScope.Aliases)
                .Select(item => item.Reason);
            throw new InvalidOperationException($"Quest aliases could not be decoded: {string.Join("; ", reasons)}");
        }
        foreach (var alias in read.Structure.Aliases)
            if (alias.Kind == AliasKind.Reference && alias.Id is { } id && alias.DisplayName is { } name)
                result[unchecked((int)id)] = name;
        return result;
    }
}
}
