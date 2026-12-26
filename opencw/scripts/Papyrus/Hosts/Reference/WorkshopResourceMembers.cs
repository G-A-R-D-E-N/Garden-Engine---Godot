using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed record WorkshopMember(string Ref, string Base);

internal static class WorkshopResourceMembers
{
    private readonly record struct StaticCandidate(string RefKey, string BaseKey, bool LinkedInEsm);
    private sealed record StaticSnapshot(string KeywordKey, IReadOnlyList<StaticCandidate> Candidates);

    private static readonly object CacheLock = new();
    private static int _cacheSessionId = int.MinValue;
    private static readonly Dictionary<string, StaticSnapshot?> StaticCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> InFlight = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<WorkshopMember> Of(string native, string workshop)
    {
        if (!TryGetSnapshot(workshop, allowWarmupOnly: false, out var snapshot))
            throw Refused(native, "the record sources are not loaded", RefusalReason.MissingService);
        if (snapshot is null) throw Refused(native, $"the workshop item links of {workshop} could not be read");
        return BuildLiveMembers(workshop, snapshot);
    }

    public static bool TryOfCached(string native, string workshop, out IReadOnlyList<WorkshopMember> members)
    {
        members = [];
        if (!TryGetSnapshot(workshop, allowWarmupOnly: true, out var snapshot) || snapshot is null)
            return false;
        members = BuildLiveMembers(workshop, snapshot);
        return true;
    }

    public static WorkshopMember One(string native, string refKey)
    {
        if (BuiltObjectLedger.Current.All.FirstOrDefault(built => built.Token == refKey) is { } built) return new WorkshopMember(refKey, built.Base);
        if (refKey.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal)
            && ActorRegistry.Npcs(includeDisabled: true).FirstOrDefault(actor => actor.RefKey == refKey) is { } spawned) return new WorkshopMember(refKey, spawned.NpcKey);
        if (!PlayRecordAccess.TryReadRecords(records => PlacedBase(records, refKey), out var found,
                ex => GD.PushWarning($"[Papyrus] workshop object read failed: {ex.Message}")))
            throw Refused(native, "the record sources are not loaded", RefusalReason.MissingService);
        return found is null ? throw Refused(native, $"the base of {refKey} could not be read") : new WorkshopMember(refKey, found);
    }

    private static bool TryGetSnapshot(string workshop, bool allowWarmupOnly, out StaticSnapshot? snapshot)
    {
        snapshot = null;
        if (!GameLoader.HasLoadOrder) return false;
        int sessionId = GameLoader.SessionId;
        lock (CacheLock)
        {
            if (_cacheSessionId != sessionId)
            {
                _cacheSessionId = sessionId;
                StaticCache.Clear();
                InFlight.Clear();
            }
            if (StaticCache.TryGetValue(workshop, out snapshot))
                return true;
            if (allowWarmupOnly)
            {
                if (InFlight.Add(workshop))
                    _ = Task.Run(() => WarmSnapshot(sessionId, workshop));
                return false;
            }
        }
        if (!PlayRecordAccess.TryReadRecords(records => ReadStaticSnapshot(records, workshop), out snapshot,
                ex => GD.PushWarning($"[Papyrus] workshop link read failed: {ex.Message}")))
            return false;
        StoreSnapshot(sessionId, workshop, snapshot);
        return true;
    }

    private static void WarmSnapshot(int sessionId, string workshop)
    {
        StaticSnapshot? snapshot = null;
        try
        {
            if (GameLoader.SessionId != sessionId) return;
            if (!PlayRecordAccess.TryReadRecords(records => ReadStaticSnapshot(records, workshop), out snapshot,
                    ex => GD.PushWarning($"[Papyrus] workshop link read failed: {ex.Message}")))
                return;
            StoreSnapshot(sessionId, workshop, snapshot);
        }
        finally
        {
            lock (CacheLock)
            {
                if (_cacheSessionId == sessionId)
                    InFlight.Remove(workshop);
            }
        }
    }

    private static void StoreSnapshot(int sessionId, string workshop, StaticSnapshot? snapshot)
    {
        lock (CacheLock)
        {
            if (_cacheSessionId == sessionId)
                StaticCache[workshop] = snapshot;
        }
    }

    private static string? PlacedBase(RecordSource records, string refKey) =>
        GameLoader.TryParseKey(refKey, out var key) && records.Winner(key) is { } record
            && records.Info(record) is { Deleted: false, Signature: "REFR" or "ACHR" }
            && records.Environment.PlacedReference(record).Base is { } basis ? RecordKey.Format(basis) : null;

    private static StaticSnapshot? ReadStaticSnapshot(RecordSource records, string workshop)
    {
        if (records.FindEditorId(WorkshopKeyword.EditorId, "KYWD") is not { } found || !GameLoader.TryParseKey(workshop, out var bench)) return null;
        var keyword = records.Info(found).FormKey;
        var keywordKey = RecordKey.Format(keyword);
        var candidates = new List<StaticCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in records.Environment.ReferencedBy(bench))
        {
            if (records.Winner(hit.Record) is not { } record || records.Info(record) is not { Deleted: false, Signature: "REFR" or "ACHR" }) continue;
            var refKey = RecordKey.Format(hit.Record);
            if (!seen.Add(refKey)) continue;
            var placed = records.Environment.PlacedReference(record);
            if (placed.Base is not { } baseKey) continue;
            bool linkedInEsm = placed.LinkedReferences.Any(link => link.Keyword == keyword && link.Reference == bench);
            candidates.Add(new StaticCandidate(refKey, RecordKey.Format(baseKey), linkedInEsm));
        }
        return new StaticSnapshot(keywordKey, candidates);
    }

    private static IReadOnlyList<WorkshopMember> BuildLiveMembers(string workshop, StaticSnapshot snapshot)
    {
        var overrides = ReferenceOverrides.Current;
        var members = new Dictionary<string, WorkshopMember>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in snapshot.Candidates)
        {
            var linked = overrides.TryGetLink(candidate.RefKey, snapshot.KeywordKey, out var target)
                ? SceneActorLookup.SameForm(target, workshop)
                : candidate.LinkedInEsm;
            if (linked) members[candidate.RefKey] = new WorkshopMember(candidate.RefKey, candidate.BaseKey);
        }
        var extra = overrides.ChildrenOf(workshop, snapshot.KeywordKey);
        if (extra.Count > 0)
        {
            PlayRecordAccess.TryReadRecords(records =>
            {
                foreach (var child in extra)
                {
                    if (!GameLoader.TryParseKey(child, out var childKey)) continue;
                    var canonical = RecordKey.Format(childKey);
                    if (members.ContainsKey(canonical)) continue;
                    if (PlacedBase(records, canonical) is { } baseKey)
                        members[canonical] = new WorkshopMember(canonical, baseKey);
                }
            }, ex => GD.PushWarning($"[Papyrus] workshop override read failed: {ex.Message}"));
        }
        foreach (var built in BuiltObjectLedger.Current.All)
        {
            var target = overrides.TryGetLink(built.Token, snapshot.KeywordKey, out var moved) ? moved : built.Workshop;
            if (target is { Length: > 0 } && SceneActorLookup.SameForm(target, workshop)) members[built.Token] = new WorkshopMember(built.Token, built.Base);
        }
        foreach (var actor in ActorRegistry.Npcs())
            if (actor.RefKey.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal)
                && overrides.TryGetLink(actor.RefKey, snapshot.KeywordKey, out var target) && SceneActorLookup.SameForm(target, workshop))
                members[actor.RefKey] = new WorkshopMember(actor.RefKey, actor.NpcKey);
        return members.Values.Where(member => ActorEnableState.IsEnabled(member.Ref) && !ContainerLedger.Current.IsTaken(member.Ref)).ToArray();
    }
}
