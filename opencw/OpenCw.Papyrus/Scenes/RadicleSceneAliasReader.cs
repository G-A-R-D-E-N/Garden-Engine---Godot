namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using AliasKind = Radicle.Interop.Native.QuestAliasKind;
using FillType = Radicle.Interop.Native.QuestFillType;
using LinkKind = Radicle.Interop.Native.QuestAliasLinkKind;

internal static class RadicleSceneAliasReader
{
    private const uint OptionalAliasFlag = 1u << 1;
    private const uint EssentialAliasFlag = 1u << 6;
    private const uint ProtectedAliasFlag = 1u << 10;
    private const uint InitiallyDisabledAliasFlag = 1u << 15;
    private const ushort CreateInsideMode = 0x8000;
    private const int PlayerAliasId = -2;

    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, IReadOnlyList<AliasFillDef>>> s_aliasFills = new();
    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, IReadOnlyDictionary<int, FormKey>>> s_locationAliases = new();
    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, Lazy<IReadOnlyDictionary<FormKey, FormKey>>>> s_locationRefTypes = new();
    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, Lazy<IReadOnlyDictionary<int, FormKey>>>> s_aliasDisplayNames = new();
    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, Lazy<IReadOnlyDictionary<int, FormKey>>>> s_aliasVoiceTypes = new();

    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, IReadOnlyList<AliasLinks>>> s_aliasLinks = new();
    private static readonly ConditionalWeakTable<IRecordEnvironment, ConcurrentDictionary<FormKey, IReadOnlyList<ProtectedAlias>>> s_protectedAliases = new();

    internal static IReadOnlyList<ProtectedAlias> ReadProtectedAliases(IRecordEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return Array.Empty<ProtectedAlias>();
        return s_protectedAliases.GetOrCreateValue(env).GetOrAdd(form, key => StructureOf(env, key) is { } structure
            ? ProtectedAliases(structure.Aliases)
            : Array.Empty<ProtectedAlias>());
    }

    internal static IReadOnlyList<ProtectedAlias> ProtectedAliases(IEnumerable<QuestStoredAlias> aliases) =>
        aliases.Where(alias => alias.Kind != AliasKind.Location && alias.Id is not null && ((alias.Flags ?? 0) & (EssentialAliasFlag | ProtectedAliasFlag)) != 0)
            .Select(alias => new ProtectedAlias((int)alias.Id!.Value, ((alias.Flags ?? 0) & EssentialAliasFlag) != 0))
            .ToArray();

    private static QuestStoredStructure? StructureOf(IRecordEnvironment env, FormKey form) =>
        env.ReadQuestStructure(form)?.Structure;

    internal static IReadOnlyList<AliasLinks> ReadAliasLinks(IRecordEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return Array.Empty<AliasLinks>();
        return s_aliasLinks.GetOrCreateValue(env).GetOrAdd(form, key => AliasLinksOf(StructureOf(env, key)?.Aliases ?? []));
    }

    internal static IReadOnlyList<AliasLinks> AliasLinksOf(IEnumerable<QuestStoredAlias> aliases) => aliases
        .Where(alias => alias.Kind == AliasKind.Reference && alias.Id is not null)
        .Select(alias => new AliasLinks((int)alias.Id!.Value, (alias.Links ?? [])
            .Where(link => link.Form is not null && link.Kind is LinkKind.Keyword or LinkKind.Item or LinkKind.Spell or LinkKind.Faction)
            .Select(link => new AliasLink(link.Kind, link.Form!.Value.ToString(), link.Value)).ToArray()))
        .Where(alias => alias.Links.Count > 0).ToArray();

    internal static IReadOnlyDictionary<int, FormKey> ReadAliasVoiceTypes(IRecordEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return new Dictionary<int, FormKey>();
        return s_aliasVoiceTypes.GetOrCreateValue(env).GetOrAdd(form, key => new Lazy<IReadOnlyDictionary<int, FormKey>>(() =>
        {
            try { return BuildAliasVoiceTypes(env, key); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"[Scene] Failed to read alias voice types for {key}: {error.Message}");
                return new Dictionary<int, FormKey>();
            }
        })).Value;
    }

    private static IReadOnlyDictionary<int, FormKey> BuildAliasVoiceTypes(IRecordEnvironment env, FormKey form)
    {
        var map = new Dictionary<int, FormKey>();
        if (StructureOf(env, form) is not { } structure) return map;
        foreach (var alias in structure.Aliases)
        {
            if (alias.Kind != AliasKind.Reference || alias.Id is not { } id) continue;
            var link = alias.Links?.LastOrDefault(item => item.Kind == LinkKind.VoiceTypes);
            if (link?.Form is { } voice && env.Winner(voice) is { } record && env.Info(record).Signature == "VTYP")
                map[unchecked((int)id)] = voice;
        }
        return map;
    }

    private sealed record AliasFillWalk(
        IRecordEnvironment Env,
        FormKey Form,
        string QuestKey,
        ConcurrentDictionary<FormKey, IReadOnlyList<AliasFillDef>> Cache,
        HashSet<FormKey> InProgress,
        Dictionary<FormKey, IReadOnlyList<AliasFillDef>> Local);

    internal static IReadOnlyList<AliasFillDef> ReadAliasFills(IRecordEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return Array.Empty<AliasFillDef>();
        var cache = s_aliasFills.GetOrCreateValue(env);
        if (cache.TryGetValue(form, out var cached)) return cached;
        var walk = new AliasFillWalk(env, form, questKey, cache, new HashSet<FormKey>(), new Dictionary<FormKey, IReadOnlyList<AliasFillDef>>());
        return ReadAliasFills(walk, out _);
    }

    private static IReadOnlyList<AliasFillDef> ReadAliasFills(AliasFillWalk walk, out bool hitCycle)
    {
        hitCycle = false;
        if (walk.Cache.TryGetValue(walk.Form, out var cached)) return cached;
        if (walk.Local.TryGetValue(walk.Form, out var localCached)) return localCached;
        if (!walk.InProgress.Add(walk.Form))
        {
            hitCycle = true;
            return Array.Empty<AliasFillDef>();
        }
        try
        {
            if (StructureOf(walk.Env, walk.Form) is not { } structure)
            {
                walk.Cache[walk.Form] = Array.Empty<AliasFillDef>();
                return Array.Empty<AliasFillDef>();
            }
            var aliases = structure.Aliases;
            var fills = new Dictionary<int, AliasFillDef>();
            var locations = new Dictionary<int, FormKey>();
            CollectDirectReferenceFills(aliases, walk.QuestKey, fills);
            CollectSpecificLocations(aliases, locations);
            ResolveExternalReferenceFills(walk, aliases, fills, ref hitCycle);
            ResolveDerivedLocations(walk.Env, walk.Form, aliases, fills, locations);
            ResolveLocationReferenceFills(walk.Env, walk.QuestKey, aliases, locations, fills);
            var results = new List<AliasFillDef>(fills.Values);
            walk.Local[walk.Form] = results;
            if (!hitCycle) walk.Cache[walk.Form] = results;
            return results;
        }
        finally
        {
            walk.InProgress.Remove(walk.Form);
        }
    }

    private static void CollectDirectReferenceFills(IReadOnlyList<QuestStoredAlias> aliases, string questKey, Dictionary<int, AliasFillDef> fills)
    {
        foreach (var alias in aliases)
        {
            if (alias.Kind != AliasKind.Reference || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
            if (alias.Fill.Target is { } target && alias.Fill.Type is FillType.SpecificReference or FillType.UniqueActor)
                fills[(int)rawId] = new AliasFillDef(questKey, (int)rawId, alias.Fill.Type == FillType.SpecificReference, target.ToString());
        }
    }

    private static void CollectSpecificLocations(IReadOnlyList<QuestStoredAlias> aliases, Dictionary<int, FormKey> locations)
    {
        foreach (var alias in aliases)
        {
            if (alias.Kind != AliasKind.Location || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
            if (alias.Fill.Type == FillType.SpecificLocation && alias.Fill.Target is { } locTarget)
                locations[(int)rawId] = locTarget;
        }
    }

    private static void ResolveExternalReferenceFills(AliasFillWalk walk, IReadOnlyList<QuestStoredAlias> aliases, Dictionary<int, AliasFillDef> fills, ref bool hitCycle)
    {
        foreach (var alias in aliases)
        {
            if (alias.Kind != AliasKind.Reference || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
            var id = (int)rawId;
            if (fills.ContainsKey(id) || alias.Fill.Type != FillType.ExternalAliasReference) continue;
            if (alias.Fill.Target is not { } extQuest || alias.Fill.Alias is not { } extAliasId) continue;
            if (extAliasId == PlayerAliasId)
            {
                fills[id] = new AliasFillDef(walk.QuestKey, id, false, SceneRuntime.PlayerBaseKey);
                continue;
            }
            var extFills = ReadAliasFills(walk with { Form = extQuest, QuestKey = extQuest.ToString() }, out var childCycle);
            if (childCycle) hitCycle = true;
            if (extFills.FirstOrDefault(fill => fill.AliasId == extAliasId) is { } matched)
                fills[id] = new AliasFillDef(walk.QuestKey, id, matched.Specific, matched.Target, extQuest.ToString(), (int)extAliasId);
            else if (HasReferenceAlias(walk.Env, extQuest, extAliasId))
                fills[id] = new AliasFillDef(walk.QuestKey, id, true, string.Empty, extQuest.ToString(), (int)extAliasId);
        }
    }

    private static void ResolveDerivedLocations(
        IRecordEnvironment env,
        FormKey form,
        IReadOnlyList<QuestStoredAlias> aliases,
        Dictionary<int, AliasFillDef> fills,
        Dictionary<int, FormKey> locations)
    {
        foreach (var alias in aliases)
        {
            if (alias.Kind != AliasKind.Location || alias.Id is not { } rawId || !alias.Fill.Supported) continue;
            var id = (int)rawId;
            if (locations.ContainsKey(id)) continue;
            if (TryResolveReferenceAliasLocation(env, alias, fills) is { } refLoc)
                locations[id] = refLoc;
            else if (alias.Fill.Type == FillType.ExternalAliasLocation && alias.Fill.Target is { } extQuest && alias.Fill.Alias is { } extLocAlias
                && ResolveLocationAlias(env, extQuest, extLocAlias, new HashSet<FormKey> { form }) is { } extLoc)
                locations[id] = extLoc;
        }
    }

    private static FormKey? TryResolveReferenceAliasLocation(IRecordEnvironment env, QuestStoredAlias alias, Dictionary<int, AliasFillDef> fills)
    {
        if (alias.Fill.Type != FillType.ReferenceAliasLocation || alias.Fill.Alias is not { } refAliasId) return null;
        if (!fills.TryGetValue(refAliasId, out var refFill) || !refFill.Specific) return null;
        if (!FormKeyComparer.TryParseKey(refFill.Target, out var refKey) || env.Winner(refKey) is not { } refRecord) return null;
        return env.Info(refRecord).Signature is "REFR" or "ACHR" ? env.PlacedReference(refRecord).LocationReference : null;
    }

    private static void ResolveLocationReferenceFills(
        IRecordEnvironment env,
        string questKey,
        IReadOnlyList<QuestStoredAlias> aliases,
        Dictionary<int, FormKey> locations,
        Dictionary<int, AliasFillDef> fills)
    {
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
    }

    private static bool HasReferenceAlias(IRecordEnvironment env, FormKey quest, int aliasId) =>
        StructureOf(env, quest) is { } structure && structure.Aliases.Any(alias => alias.Kind == AliasKind.Reference && alias.Id == (uint)aliasId);

    internal static IReadOnlyList<AliasCreateDef> ReadAliasCreates(IRecordEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form) || StructureOf(env, form) is not { } structure) return Array.Empty<AliasCreateDef>();
        var aliases = structure.Aliases;
        var creates = new List<AliasCreateDef>();
        for (var index = 0; index < aliases.Count; index++)
        {
            var alias = aliases[index];
            if (alias.Kind != AliasKind.Reference || alias.Id is not { } id || alias.Fill is not { Supported: true, Type: FillType.CreateReference } fill
                || fill.Target is not { } created || fill.Alias is not { } at) continue;
            var position = index;
            var conditioned = structure.ConditionLists.Any(list => list.Scope == Radicle.Interop.Native.QuestScope.Alias && list.Primary == (nuint)position && (!list.Supported || list.Conditions.Count > 0));
            creates.Add(new AliasCreateDef(questKey, (int)id, created.ToString(), at, fill.CreateMode == CreateInsideMode, conditioned, ((alias.Flags ?? 0) & InitiallyDisabledAliasFlag) != 0));
        }
        return creates;
    }

    internal static IReadOnlyList<string> EmptyReferenceAliases(IRecordEnvironment env, string questKey, QuestAliasResolver resolver)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form) || StructureOf(env, form) is not { } structure)
            return Array.Empty<string>();
        var failures = ReadAliasFillsReport(env, questKey).Failures.ToDictionary(failure => failure.AliasId);
        return structure.Aliases
            .Where(alias => alias.Kind == AliasKind.Reference && alias.Id.HasValue)
            .Where(alias => string.IsNullOrWhiteSpace(resolver.Inspect(questKey, (int)alias.Id!.Value)))
            .Select(alias => failures.TryGetValue((int)alias.Id!.Value, out var failure)
                ? $"{questKey} alias {alias.Id}: {failure.Reason}"
                : $"{questKey} alias {alias.Id}: no live reference")
            .ToArray();
    }

    internal static AliasFillReport ReadAliasFillsReport(IRecordEnvironment env, string questKey)
    {
        var fills = ReadAliasFills(env, questKey);
        if (!FormKeyComparer.TryParseKey(questKey, out var form) || StructureOf(env, form) is not { } structure)
            return new AliasFillReport(fills, Array.Empty<AliasFillFailure>());
        var filled = new HashSet<int>(fills.Where(fill => fill.Target.Length > 0).Select(fill => fill.AliasId));
        var failures = new List<AliasFillFailure>();
        foreach (var alias in structure.Aliases)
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

    internal static bool TryReadLocationAlias(IRecordEnvironment env, string questKey, int aliasId, out FormKey? location)
    {
        location = null;
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return false;
        location = ResolveLocationAlias(env, form, aliasId, new HashSet<FormKey>());
        if (location is not null) return true;
        if (StructureOf(env, form) is not { } structure) return false;
        var aliases = structure.Aliases;
        var index = Enumerable.Range(0, aliases.Count).FirstOrDefault(i => aliases[i].Kind == AliasKind.Location && aliases[i].Id == (uint)aliasId, -1);
        return index >= 0 && aliases[index].Fill is { Supported: true, Type: FillType.None }
            && !structure.ConditionLists.Any(list => list.Scope == Radicle.Interop.Native.QuestScope.Alias && list.Primary == (nuint)index && (!list.Supported || list.Conditions.Count > 0));
    }

    private static FormKey? ResolveLocationAlias(IRecordEnvironment env, FormKey questForm, int aliasId, HashSet<FormKey> inProgress)
    {
        var cache = s_locationAliases.GetOrCreateValue(env);
        if (cache.TryGetValue(questForm, out var cachedMap))
            return cachedMap.TryGetValue(aliasId, out var found) ? found : null;
        if (!inProgress.Add(questForm)) return null;
        try
        {
            if (StructureOf(env, questForm) is not { } structure)
            {
                cache[questForm] = new Dictionary<int, FormKey>();
                return null;
            }
            var map = new Dictionary<int, FormKey>();
            var hitCycle = false;
            foreach (var item in structure.Aliases)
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

    internal static FormKey? FindLocationRefTypeTarget(IRecordEnvironment env, FormKey locationKey, FormKey refTypeKey)
    {
        var cache = s_locationRefTypes.GetOrCreateValue(env);
        var map = cache.GetOrAdd(locationKey, key => new Lazy<IReadOnlyDictionary<FormKey, FormKey>>(() => ReadLocationRefTypeMap(env, key))).Value;
        return map.TryGetValue(refTypeKey, out var resolved) ? resolved : null;
    }

    private static IReadOnlyDictionary<FormKey, FormKey> ReadLocationRefTypeMap(IRecordEnvironment env, FormKey key)
    {
        try { return BuildLocationRefTypeMap(env, key); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[Scene] Failed to read location {key}: {error.Message}");
            return new Dictionary<FormKey, FormKey>();
        }
    }

    private static IReadOnlyDictionary<FormKey, FormKey> BuildLocationRefTypeMap(IRecordEnvironment env, FormKey locationKey)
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

    internal static IReadOnlyDictionary<int, FormKey> ReadAliasDisplayNames(IRecordEnvironment env, string questKey)
    {
        if (!FormKeyComparer.TryParseKey(questKey, out var form)) return new Dictionary<int, FormKey>();
        var cache = s_aliasDisplayNames.GetOrCreateValue(env);
        return cache.GetOrAdd(form, key => new Lazy<IReadOnlyDictionary<int, FormKey>>(() => ReadAliasDisplayNames(env, key))).Value;
    }

    private static IReadOnlyDictionary<int, FormKey> ReadAliasDisplayNames(IRecordEnvironment env, FormKey key)
    {
        try { return BuildAliasDisplayNames(env, key); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[Scene] Failed to read alias display names for {key}: {error.Message}");
            return new Dictionary<int, FormKey>();
        }
    }

    private static IReadOnlyDictionary<int, FormKey> BuildAliasDisplayNames(IRecordEnvironment env, FormKey form)
    {
        if (env.Winner(form) is not { } record || env.Info(record).Signature != "QUST")
            return new Dictionary<int, FormKey>();
        var result = new Dictionary<int, FormKey>();
        var structure = StructureOf(env, form);
        if (structure is null)
            throw new InvalidOperationException("Quest structure was not found");
        if (!structure.AliasesSupported)
        {
            var reasons = structure.Unsupported.Where(item => item.Scope == Radicle.Interop.Native.QuestScope.Aliases)
                .Select(item => item.Reason);
            throw new InvalidOperationException($"Quest aliases could not be decoded: {string.Join("; ", reasons)}");
        }
        foreach (var alias in structure.Aliases)
            if (alias.Kind == AliasKind.Reference && alias.Id is { } id && alias.DisplayName is { } name)
                result[unchecked((int)id)] = name;
        return result;
    }
}
}
