using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using NpcTemplateSourceResult = Radicle.Interop.NpcTemplateSourceResult;
using RadicleKey = Radicle.Interop.FormKey;
using RadicleNpcInventoryRecords = OpenCommonwealth.Services.Ui.Records.RadicleNpcInventoryRecords;
using ActorTemplateChoices = OpenCommonwealth.Services.Ui.Records.ActorTemplateChoices;

namespace OpenCommonwealth;

internal static class NpcSpawnStats
{
    private static readonly Dictionary<string, ActorLevelResult> LevelCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly NpcSpawnStatCaches StatCaches = new();
    private static readonly Dictionary<string, ActorProtection> ProtectionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, NavProfile> ProfileCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(RadicleKey Npc, ulong Seed, string? Ref), RadicleKey> StatsSourceCache = new();
    private static readonly ActorBaseFlagStore BaseFlagStore = new(ReadFlags, LiveStatesOf);

    internal static Func<RadicleKey, ActorLevelResult> LevelRead { get; set; } = ActorLevel.Read;
    internal static Func<RadicleKey, float?> HealthRead { get; set; } = ActorHealth.Read;
    internal static Func<RadicleKey, float?> ResistanceRead { get; set; } = ActorHealth.ReadResistance;
    internal static Action<string> ResistanceLog { get; set; } = GardenLog.Error;
    internal static Func<RadicleKey, ActorProtection?> ProtectionRead { get; set; } = ActorHealth.ReadProtection;
    internal static Func<RadicleKey, uint?> ConfigurationFlagsRead { get; set; } = ActorHealth.ReadConfigurationFlags;
    internal static Func<RadicleKey, ushort, ulong, NavProfile?> ProfileRead { get; set; } = ReadProfile;
    internal static Func<RadicleKey, string?> DisplayNameRead { get; set; } = ReadDisplayName;
    internal static Func<RadicleKey, ulong, string?, RadicleKey> StatsSourceRead { get; set; } = ReadStatsSource;

    internal const int MaxStatsHops = 8;

    internal static void Reset()
    {
        NpcLeveledResolver.ResetStubs();
        LevelCache.Clear();
        StatCaches.Reset();
        ProtectionCache.Clear();
        ProfileCache.Clear();
        StatsSourceCache.Clear();
    }

    internal static ActorBaseFlagStore BaseFlags => BaseFlagStore;

    internal static void ResetBaseFlags()
    {
        BaseFlagStore.Clear();
        ProtectionCache.Clear();
    }

    private static uint? ReadFlags(string npcKey) =>
        GameLoader.TryParseKey(npcKey, out var key) ? ConfigurationFlagsRead(key) : null;

    private static IEnumerable<ActorState> LiveStatesOf(string npcKey)
    {
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!string.Equals(actor.NpcKey, npcKey, StringComparison.OrdinalIgnoreCase) || !GodotObject.IsInstanceValid(actor.Node)) continue;
            if (ActorCombat.Of(actor.Node) is { } combat) yield return combat.State;
        }
    }

    /* Constraint: level, health and resistance come from the Stats template source; protection stays on the spawned NPC_ own ACBS flags. */
    internal static ActorState BuildState(string npcKey, RadicleKey key, ActorLevelResult level, ulong seed = 0, string? refKey = null)
    {
        var stats = StatsSourceOf(key, seed, refKey);
        string statsKey = npcKey;
        if (!stats.Equals(key))
        {
            statsKey = stats.ToString();
            level = LevelOf(statsKey, stats);
        }
        float? health = level.Unresolved == null ? HealthOf(statsKey, stats) : null;
        return ActorSpawnRules.StateFor(level.Level, level.Unresolved, health, health == null ? null : ProtectionOf(npcKey, key), ResistanceOf(statsKey, stats));
    }

    /* Requires: source is the Stats slot walk of one NPC_ and pick chooses one NPC_ from an LVLN; an undecided walk returns npc so its stats stay refused. */
    internal static RadicleKey StatsSource(RadicleKey npc, Func<RadicleKey, NpcTemplateSourceResult?> source, Func<RadicleKey, RadicleKey?> pick)
    {
        var current = npc;
        for (int hop = 0; hop < MaxStatsHops; hop++)
        {
            if (source(current) is not { } found) return npc;
            if (found.Reason is NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc) return found.Source;
            if (found.Reason != NpcTemplateReason.LeveledList || found.Blocker is not { } list || pick(list) is not { } picked || picked.Equals(current)) return npc;
            current = picked;
        }
        return npc;
    }

    internal static double? ResistanceFor(string npcKey) =>
        GameLoader.TryParseKey(npcKey, out var key) ? ResistanceOf(npcKey, key) : null;

    [ModuleInitializer]
    internal static void RegisterLeveledTemplatePick() =>
        RadicleNpcInventoryRecords.LeveledTemplatePick = (list, refKey) =>
            NpcLeveledResolver.PickTemplate(list, NpcPuppetMeta.SeedFor(refKey), refKey);

    [ModuleInitializer]
    internal static void ForgetStatsSourcesOnLoad() =>
        ActorTemplateChoices.Current.Replaced += StatsSourceCache.Clear;

    [ModuleInitializer]
    internal static void RegisterResistanceReader() =>
        ActorCombat.ResistanceReader = ResistanceFor;

    internal static ActorLevelResult LevelOf(string npcKey, RadicleKey key)
    {
        if (LevelCache.TryGetValue(npcKey, out var level)) return level;
        level = LevelRead(key);
        if (level.Unresolved == null) LevelCache[npcKey] = level;
        return level;
    }

    internal static NavProfile? NavProfileOf(string npcKey, RadicleKey key, ushort level, ulong seed)
    {
        if (ProfileCache.TryGetValue(npcKey, out var cached)) return cached;
        var profile = ProfileRead(key, level, seed);
        if (profile is { } resolved) ProfileCache[npcKey] = resolved;
        return profile;
    }

    internal static string? DisplayNameOf(string npcKey, RadicleKey key) =>
        StatCaches.ResolveDisplayName(npcKey, GameLoader.SessionId, () => DisplayNameRead(key));

    private static float? ResistanceOf(string npcKey, RadicleKey key) =>
        StatCaches.ResolveResistance(npcKey, () => ResistanceRead(key), ResistanceLog);

    private static ActorProtection? ProtectionOf(string npcKey, RadicleKey key)
    {
        if (BaseFlags.OverriddenProtection(npcKey) is { } overridden) return overridden;
        if (ProtectionCache.TryGetValue(npcKey, out var cached)) return cached;
        if (ProtectionRead(key) is not { } protection) return null;
        ProtectionCache[npcKey] = protection;
        return protection;
    }

    /* Invariant: a resolved source is kept per NPC_ and seed until Reset, so a later player level never re-picks the stats of a placed reference. */
    internal static RadicleKey StatsSourceOf(RadicleKey key, ulong seed, string? refKey = null)
    {
        var own = key.ToString();
        var root = ActorTemplateChoices.Current.Root(own, refKey, NpcTemplateSlot.Stats);
        if (root != own && GameLoader.TryParseKey(root, out var legendary)) key = legendary;
        if (StatsSourceCache.TryGetValue((key, seed, refKey), out var cached)) return cached;
        var stats = StatsSourceRead(key, seed, refKey);
        if (!stats.Equals(key)) StatsSourceCache[(key, seed, refKey)] = stats;
        return stats;
    }

    internal static void ForgetStatsSource(string refKey)
    {
        foreach (var stale in StatsSourceCache.Keys.Where(cached => string.Equals(cached.Ref, refKey, StringComparison.OrdinalIgnoreCase)).ToArray())
            StatsSourceCache.Remove(stale);
    }

    private static RadicleKey ReadStatsSource(RadicleKey key, ulong seed, string? refKey)
    {
        try
        {
            return PlayRecordAccess.TryReadRecords(records =>
            {
                var env = records.Environment;
                return StatsSource(key,
                    npc => env.Winner(npc) is { } record ? env.NpcTemplateSource(record, NpcTemplateSlot.Stats) : null,
                    list => NpcLeveledResolver.PickTemplate(list.ToString(), seed, refKey) is { } picked && GameLoader.TryParseKey(picked, out var chosen) ? chosen : null);
            }, out var source) ? source : key;
        }
        catch (Exception) { return key; }
    }

    private static float? HealthOf(string npcKey, RadicleKey key) =>
        StatCaches.ResolveHealth(npcKey, () => ActorSpawnRules.ProvenHealth(HealthRead(key)));

    /* Constraint: null means keep NavProfile.Biped; the race comes from Radicle's visual plan, never from vanilla data. */
    private static NavProfile? ReadProfile(RadicleKey key, ushort level, ulong seed)
    {
        try
        {
            return PlayRecordAccess.TryReadRecords<NavProfile?>(records =>
            {
                var env = records.Environment;
                return env.Winner(key) is { } record ? RadicleNavWalk.Profile(env, env.NpcVisual(record, level, seed).Race) : null;
            }, out var profile) ? profile : null;
        }
        catch (Exception e)
        {
            if (NpcLeveledResolver.MarkStub(key.ToString())) GardenLog.Info($"[NpcSpawn] {key}: nav profile read failed, biped stands in; {e.Message}");
            return null;
        }
    }

    private static string? ReadDisplayName(RadicleKey key) =>
        PlayRecordAccess.TryReadRecords(records => NpcHeadParts.ResolveDisplayName(records.Environment, records.Strings, key), out var name, ex => GardenLog.Warn($"NpcPuppetSpawner.ReadDisplayName record read failed: {ex.Message}")) ? name : null;
}
