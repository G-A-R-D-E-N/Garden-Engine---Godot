using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class FurnitureClipSource
{
    private const string FurnitureBaseMeta = "fo4_base_form_key";
    private static (IFurnitureRecords Records, IReadOnlyList<IReadOnlyList<RadicleKey>> Rules)? _syncRules;
    private static readonly ConcurrentDictionary<(int Session, string Skeleton, string Entry, bool Loop), bool> PreparedClips = new();
    private static readonly ConcurrentDictionary<(int Session, string Skeleton, string Key), Task<bool>> InflightPrep = new();
    private static int _prepSession = -1;

    private static void ResetCacheIfNewSession(int session)
    {
        if (Interlocked.Exchange(ref _prepSession, session) == session) return;
        PreparedClips.Clear();
        InflightPrep.Clear();
    }

    private sealed record ResolvedClipPlan(FurnitureClips Clips, (string Entry, bool Loop)[] Entries, string Skeleton, int Session);

    public static FurnitureClips? Prepare(Node3D puppet, Node3D furniture, (string Npc, string Ref)? identity = null, int? slot = null)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(furniture)) return null;
        try
        {
            if (!PlayRecordAccess.TryReadRecords(records => ResolvePlanIn(records, puppet, furniture, identity, slot), out var plan) || plan is null)
                return null;
            if (IsPlanPrepared(plan)) return plan.Clips;
            if (!PreparePlanOnCurrentThread(plan)) return Stub(puppet, "the Fallout 4 install was not found");
            return plan.Clips;
        }
        catch (Exception ex)
        {
            GD.Print($"[Package] stub, no furniture clips for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.");
            return null;
        }
    }

    // Invariant: all Godot Node3D/metadata reads happen on the caller thread; only BA2/HKX conversion runs inside Task.Run.
    public static void PrepareAsync(Node3D puppet, Node3D furniture, Action<FurnitureClips?> onReady, (string Npc, string Ref)? identity = null, int? slot = null)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(furniture))
        {
            onReady(null);
            return;
        }
        ResolvedClipPlan? plan;
        try
        {
            if (!PlayRecordAccess.TryReadRecords(records => ResolvePlanIn(records, puppet, furniture, identity, slot), out plan) || plan is null)
            {
                onReady(null);
                return;
            }
        }
        catch (Exception ex)
        {
            GD.Print($"[Package] stub, no furniture clips for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.");
            onReady(null);
            return;
        }
        if (IsPlanPrepared(plan))
        {
            onReady(plan.Clips);
            return;
        }
        var task = StartBackgroundPrep(plan);
        _ = task.ContinueWith(completed =>
        {
            bool ok = completed.Status == TaskStatus.RanToCompletion && completed.Result;
            Callable.From(() =>
            {
                bool ready = ok && MarkPreparedIfExisting(plan);
                onReady(ready ? plan.Clips : null);
            }).CallDeferred();
        }, TaskScheduler.Default);
    }

    private static bool IsPlanPrepared(ResolvedClipPlan plan)
    {
        ResetCacheIfNewSession(plan.Session);
        for (int i = 0; i < plan.Entries.Length; i++)
        {
            var item = plan.Entries[i];
            if (PreparedClips.ContainsKey((plan.Session, plan.Skeleton, item.Entry, item.Loop))) continue;
            if (!ResourceLoader.Exists(NpcIdle.ClipPath(item.Entry))) return false;
            PreparedClips[(plan.Session, plan.Skeleton, item.Entry, item.Loop)] = true;
        }
        return true;
    }

    private static bool PreparePlanOnCurrentThread(ResolvedClipPlan plan)
    {
        ResetCacheIfNewSession(plan.Session);
        bool ok = NpcIdle.PrepareClips(plan.Entries, plan.Skeleton);
        return ok && MarkPreparedIfExisting(plan);
    }

    private static Task<bool> StartBackgroundPrep(ResolvedClipPlan plan)
    {
        ResetCacheIfNewSession(plan.Session);
        var key = (plan.Session, plan.Skeleton, string.Join('|', plan.Entries.Select(static e => e.Entry)));
        var task = InflightPrep.GetOrAdd(key, _ => Task.Run(() =>
        {
            try
            {
                return NpcIdle.PrepareClips(plan.Entries, plan.Skeleton);
            }
            catch (Exception ex)
            {
                GD.Print($"[Package] stub, async furniture clip extraction failed: {ex.Message}.");
                return false;
            }
        }));
        _ = task.ContinueWith(completed =>
        {
            InflightPrep.TryRemove(KeyValuePair.Create(key, completed));
        }, TaskScheduler.Default);
        return task;
    }

    // Main-thread only: verifies each primary output file exists before reporting ready; optional sync clips are cached when present without rejecting the plan.
    private static bool MarkPreparedIfExisting(ResolvedClipPlan plan)
    {
        ResetCacheIfNewSession(plan.Session);
        string? sync = plan.Clips.Sync;
        bool primaryReady = true;
        for (int i = 0; i < plan.Entries.Length; i++)
        {
            var item = plan.Entries[i];
            if (ResourceLoader.Exists(NpcIdle.ClipPath(item.Entry)))
                PreparedClips[(plan.Session, plan.Skeleton, item.Entry, item.Loop)] = true;
            else if (sync is null || !string.Equals(item.Entry, sync, StringComparison.Ordinal))
                primaryReady = false;
        }
        return primaryReady;
    }

    internal static IReadOnlyCollection<RadicleKey>? ActorKeywords(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        try
        {
            string failure = string.Empty;
            if (!PlayRecordAccess.TryReadRecords(records => Resolve(RadicleFurnitureRecords.For(records), puppet, null, out failure), out var actor, ex => GD.Print($"[Package] stub, no keywords for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.")))
                return null;
            if (actor is null)
                GD.Print($"[Package] stub, no keywords for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {failure}; keyword seats are skipped.");
            return actor?.Keywords;
        }
        catch (Exception ex)
        {
            GD.Print($"[Package] stub, no keywords for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.");
            return null;
        }
    }

    internal static (string Skeleton, RadicleKey Race, HashSet<RadicleKey> Keywords)? Resolve(RecordSource records, Node3D puppet, (string Npc, string Ref)? identity, out string failure) =>
        Resolve(RadicleFurnitureRecords.For(records), puppet, identity, out failure);

    internal static (string Skeleton, RadicleKey Race, HashSet<RadicleKey> Keywords)? Resolve(IFurnitureRecords records, Node3D puppet, (string Npc, string Ref)? identity, out string failure)
    {
        if (!GodotObject.IsInstanceValid(puppet))
        {
            failure = "the NPC puppet is no longer valid";
            return null;
        }
        string npcText = identity?.Npc ?? (puppet.HasMeta(NpcPuppetMeta.ResolvedMeta)
            ? ReadStringMeta(puppet, NpcPuppetMeta.ResolvedMeta)
            : ReadStringMeta(puppet, NpcPuppetMeta.BaseKeyMeta));
        ulong seed = NpcPuppetMeta.SeedFor(identity?.Ref ?? ReadRefKeyMeta(puppet));
        bool playerFemale = puppet is IPlayerBody player && string.Equals(player.BodySex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);
        var actor = FurnitureQueries.Actor(records, npcText, LevelOf(npcText), seed, playerFemale, out failure);
        if (actor is null || !NpcIdle.IsSafeSkeleton(actor.Value.Skeleton))
        {
            if (actor is not null) failure = "the NPC has no usable skeleton";
            return null;
        }
        actor.Value.Keywords.UnionWith(NpcInjuries.KeywordsOf(puppet));
        return actor;
    }

    private static ushort LevelOf(string npcText) =>
        RecordKey.TryParse(npcText, out var plugin, out var local)
            ? (ushort)Math.Clamp((int)NpcSpawnStats.LevelOf(npcText, new RadicleKey(plugin, local)).Level, 0, ushort.MaxValue)
            : (ushort)0;

    private static ResolvedClipPlan? ResolvePlanIn(RecordSource source, Node3D puppet, Node3D furniture, (string Npc, string Ref)? identity, int? slot)
    {
        var records = RadicleFurnitureRecords.For(source);
        if (Resolve(records, puppet, identity, out var failure) is not { } actor)
        {
            Stub(puppet, failure);
            return null;
        }
        var (skeleton, race, actorKeywords) = actor;

        if (!furniture.HasMeta(FurnitureBaseMeta) || !GameLoader.TryParseKey(ReadStringMeta(furniture, FurnitureBaseMeta), out RadicleKey furnitureKey) || records.FurnitureKeywords(furnitureKey) is not { } furnitureKeywords)
        {
            Stub(puppet, "the furniture base does not resolve");
            return null;
        }
        var clips = FurnitureRaceClipLookup.Pick(
            records,
            puppet,
            furniture,
            race,
            furnitureKeywords,
            actorKeywords,
            slot);
        if (!clips.Entries().Any())
        {
            Stub(puppet, "no clip for the furniture's directories");
            return null;
        }
        if (clips.Sync is not null && !FurnitureSyncIdle.Matches(SyncRules(records), furnitureKeywords)) clips = clips with { Sync = null };

        var entries = (clips.Sync is { } sync ? clips.Entries().Append((sync, false)) : clips.Entries()).ToArray();
        return new ResolvedClipPlan(clips, entries, skeleton, GameLoader.SessionId);
    }

    private static IReadOnlyList<IReadOnlyList<RadicleKey>> SyncRules(IFurnitureRecords records)
    {
        if (_syncRules is { } cached && cached.Records == records) return cached.Rules;
        var rules = FurnitureQueries.SyncRules(records);
        _syncRules = (records, rules);
        return rules;
    }

    private static string ReadRefKeyMeta(Node3D puppet)
    {
        if (!puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
        {
            GD.PushWarning($"[FurnitureClipSource] {puppet.Name}: missing {NpcPuppetMeta.RefKeyMeta} metadata; falling back to empty seed.");
            return "";
        }
        return ReadStringMeta(puppet, NpcPuppetMeta.RefKeyMeta);
    }

    private static string ReadStringMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }

    private static FurnitureClips? Stub(Node3D puppet, string reason)
    {
        GD.Print($"[Package] stub, no furniture clips for {puppet.Name}: {reason}.");
        return null;
    }
}
