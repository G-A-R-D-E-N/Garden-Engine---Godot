namespace OpenCommonwealth.Services.Papyrus.Lists
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Radicle.Interop;

public enum LeveledListKind
{
    Item,
    Actor,
}

[Flags]
public enum LeveledListFlags : byte
{
    None = 0,
    CalculateFromAllLevels = 0x01,
    CalculateForEach = 0x02,
    UseAll = 0x04,
    SpecialLoot = 0x08,
}

[Flags]
public enum EncounterZoneFlags : byte
{
    None = 0,
    NeverResets = 0x01,
    MatchPcBelowMinimum = 0x02,
    DisableCombatBoundary = 0x04,
    Workshop = 0x08,
}

public enum EncounterDifficultyModifier
{
    None = 0,
    Easy = 1,
    Medium = 2,
    Hard = 3,
    VeryHard = 4,
}

public readonly record struct LeveledKeywordChance(string Keyword, int Chance);

public sealed record LeveledEntryExtraData(string? Owner = null, int Rank = 0, double Condition = 1.0);

public sealed record LeveledListInfo(
    LeveledListKind Kind,
    LeveledListFlags Flags,
    int ChanceNone,
    IReadOnlyList<int> EntryLevels,
    int MaxCount = 0,
    string? ChanceNoneGlobal = null,
    string? EpicLootGlobal = null,
    IReadOnlyList<LeveledKeywordChance>? FilterKeywordChances = null,
    IReadOnlyList<LeveledEntryExtraData?>? EntryExtraData = null,
    IReadOnlyList<string>? EntryForms = null,
    int MaxLevelDifference = 0,
    string? OverrideName = null,
    string? EpicKeyword = null,
    IReadOnlyList<int>? EntryChanceNone = null,
    IReadOnlyList<int>? EntryCounts = null);

public sealed record EncounterZoneInfo(string Key, int MinLevel, int MaxLevel, EncounterZoneFlags Flags);

public readonly record struct LeveledAddedEntry(string Form, int Level, int Count, LeveledEntryExtraData? ExtraData = null);

public readonly record struct LeveledResolvedEntry(
    string Form,
    int Count,
    bool ScriptAdded,
    LeveledEntryExtraData? ExtraData = null,
    string? FilterKeyword = null,
    IReadOnlyList<string>? FilterKeywords = null,
    string? OverrideName = null);

public sealed record LeveledResolution(string ListKey, uint Level, LeveledPickReason Reason, uint DepthUsed, IReadOnlyList<LeveledResolvedEntry> Entries);

// Requires: every answer comes from Radicle (LeveledPickCount for plugin entries; schema fields for LVLF, LVLD, LVLM, LVLG, LVSG/LVLS, LLKC, COED, LVLO levels, ECZN DATA and GMST); Garden never reads LVLI, LVLN or ECZN bytes.
public interface ILeveledListSource
{
    LeveledListInfo? List(string listKey);

    LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags);

    EncounterZoneInfo? Zone(string zoneKey);

    int? HoursToRespawnCell { get; }

    int? HoursToRespawnCellCleared { get; }

    float? LevelScalingMult => null;

    float? RespawnHoursMult => null;

    float? RespawnHoursMultCleared => null;

    int? MaxLevelDifference => null;

    double? GlobalValue(string globalKey) => null;

    float? DifficultyLevelMult(EncounterDifficultyModifier modifier) => null;
}

public sealed class LeveledListRuntime
{
    public const string SectionName = "papyrus.leveledlists.json";
    public const int SectionVersion = 1;
    public const int MaxLists = 4096;
    public const int MaxAddedPerList = 255;
    public const int MaxDepth = 32;

    private readonly ILeveledListSource _source;
    private readonly EncounterZoneRuntime _zones;
    private readonly Dictionary<string, List<LeveledAddedEntry>> _added = new(StringComparer.OrdinalIgnoreCase);

    public LeveledListRuntime(ILeveledListSource source, EncounterZoneRuntime zones)
    {
        _source = source;
        _zones = zones;
    }

    public EncounterZoneRuntime Zones => _zones;

    public int ListsWithAdditions => _added.Count;

    public IReadOnlyList<LeveledAddedEntry> AddedEntries(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key && _added.TryGetValue(key, out var added) ? added.ToArray() : Array.Empty<LeveledAddedEntry>();

    public bool AddForm(string? listKey, LeveledListKind kind, string? form, int level, int count = 1)
    {
        if (RuntimeFormKey.Normalize(listKey) is not { } key || RuntimeFormKey.Normalize(form) is not { } member) return false;
        if (_source.List(key) is not { } info || info.Kind != kind) return false;
        var entry = new LeveledAddedEntry(member, Math.Clamp(level, 1, ushort.MaxValue), kind == LeveledListKind.Actor ? 1 : Math.Clamp(count, 1, short.MaxValue));
        if (!_added.TryGetValue(key, out var added))
        {
            if (_added.Count >= MaxLists) return false;
            _added[key] = added = new List<LeveledAddedEntry>();
        }
        if (added.Count >= MaxAddedPerList) return false;
        added.Add(entry);
        return true;
    }

    public int Revert(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key && _added.Remove(key, out var added) ? added.Count : 0;

    public LeveledResolution Resolve(string listKey, int playerLevel, ulong seed, string? zoneKey = null, EncounterDifficultyModifier difficulty = EncounterDifficultyModifier.None)
    {
        var level = (uint)Math.Clamp(_zones.LevelFor(zoneKey, playerLevel, difficulty), 1, ushort.MaxValue);
        return Resolve(RuntimeFormKey.Normalize(listKey) ?? listKey, level, seed, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase), (uint)Math.Max(1, playerLevel));
    }

    public bool HasCalculateForEach(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key
        && _source.List(key) is { } info
        && info.Flags.HasFlag(LeveledListFlags.CalculateForEach);

    private readonly record struct ResolveContext(string Key, uint Level, ulong Seed, uint Depth, HashSet<string> Path, int? GlobalChance, uint PlayerLevel, bool EpicTriggered);

    private static uint ComputeEpicTargetLevel(uint playerLevel, uint targetLevel, ulong seed)
    {
        var low = Math.Min(playerLevel, targetLevel);
        var high = Math.Max(playerLevel, targetLevel);
        if (high <= low) return Math.Max(1u, high);
        var u = (Roll(seed, 11) % 10000UL) / 10000.0;
        var curved = 1.0 - Math.Pow(1.0 - u, 2.0);
        return (uint)Math.Clamp((int)Math.Round(low + (high - low) * curved), 1, ushort.MaxValue);
    }

    private bool RollEpicGlobal(LeveledListInfo info, ulong seed)
    {
        if (string.IsNullOrWhiteSpace(info.EpicLootGlobal)) return false;
        if (_source.GlobalValue(info.EpicLootGlobal) is not { } epicRaw || !double.IsFinite(epicRaw)) return false;
        var chance = (ulong)Math.Clamp((int)Math.Round(epicRaw), 0, 100);
        return chance >= 100 || (chance > 0 && Roll(seed, 8) % 100 < chance);
    }

    private int MaxLevelDiffFor(LeveledListInfo? info)
    {
        if (info is { MaxLevelDifference: > 0 }) return info.MaxLevelDifference;
        return _source.MaxLevelDifference is { } globalDiff && globalDiff > 0 ? globalDiff : 0;
    }

    private bool IsEntryLevelEligible(LeveledListInfo info, int entryLevel, uint targetLevel, int tier)
    {
        if (entryLevel <= 0 || entryLevel > targetLevel) return false;
        var calcAll = info.Flags.HasFlag(LeveledListFlags.CalculateFromAllLevels);
        var useAll = info.Flags.HasFlag(LeveledListFlags.UseAll);
        if (useAll) return true;
        if (calcAll)
        {
            var maxDiff = MaxLevelDiffFor(info);
            return maxDiff <= 0 || entryLevel >= Math.Max(1, (int)targetLevel - maxDiff);
        }
        return entryLevel == tier;
    }

    private bool ShouldManageEntrySelection(LeveledListInfo info, int? globalChance, bool epicTriggered) =>
        info.EntryForms is { Count: > 0 }
        && (globalChance.HasValue
            || epicTriggered
            || (info.Flags.HasFlag(LeveledListFlags.CalculateFromAllLevels) && MaxLevelDiffFor(info) > 0)
            || info.EntryChanceNone is { Count: > 0 }
            || (info.Flags.HasFlag(LeveledListFlags.UseAll) && info.MaxCount > 0));

    private LeveledResolution ResolveManaged(ResolveContext ctx, LeveledListInfo info, List<LeveledAddedEntry>? added)
    {
        var forms = info.EntryForms!;
        var addedList = added ?? new List<LeveledAddedEntry>();
        var candidateLevels = info.EntryLevels.Concat(addedList.Select(a => a.Level)).Where(l => l > 0 && l <= ctx.Level);
        var tier = candidateLevels.DefaultIfEmpty(0).Max();
        var eligible = new List<(string Form, int Count, bool ScriptAdded, LeveledEntryExtraData? Extra, int ChanceNone)>();
        for (var i = 0; i < forms.Count && i < info.EntryLevels.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(forms[i])) continue;
            if (!IsEntryLevelEligible(info, info.EntryLevels[i], ctx.Level, tier)) continue;
            var count = info.EntryCounts is { } counts && i < counts.Count && counts[i] > 0 ? counts[i] : 1;
            var extra = info.EntryExtraData is { } extras && i < extras.Count ? extras[i] : null;
            var chanceNone = info.EntryChanceNone is { } entryChances && i < entryChances.Count ? Math.Clamp(entryChances[i], 0, 100) : 0;
            eligible.Add((forms[i], count, false, extra, chanceNone));
        }
        foreach (var entry in addedList)
        {
            if (!IsEntryLevelEligible(info, entry.Level, ctx.Level, tier)) continue;
            eligible.Add((entry.Form, entry.Count, true, entry.ExtraData, 0));
        }
        if (eligible.Count == 0)
            return new LeveledResolution(ctx.Key, ctx.Level, LeveledPickReason.NoEntryAtLevel, ctx.Depth, Array.Empty<LeveledResolvedEntry>());

        var useAll = info.Flags.HasFlag(LeveledListFlags.UseAll);
        var results = new List<LeveledResolvedEntry>();
        var deepest = 0u;
        if (useAll)
        {
            for (var i = 0; i < eligible.Count; i++)
            {
                if (info.MaxCount > 0 && results.Count >= info.MaxCount) break;
                var candidate = eligible[i];
                if (candidate.ChanceNone > 0 && (candidate.ChanceNone >= 100 || Roll(ctx.Seed, 20 + (ulong)i) % 100 < (ulong)candidate.ChanceNone))
                    continue;
                var (expanded, used) = ExpandCandidate(candidate.Form, candidate.Count, candidate.ScriptAdded, candidate.Extra, ctx.Level, Roll(ctx.Seed, 2 + (ulong)i), ctx.Depth, ctx.Path, ctx.PlayerLevel);
                foreach (var item in expanded)
                {
                    if (info.MaxCount > 0 && results.Count >= info.MaxCount) break;
                    results.Add(item);
                }
                deepest = Math.Max(deepest, used);
            }
            return new LeveledResolution(ctx.Key, ctx.Level, results.Count > 0 ? LeveledPickReason.Picked : LeveledPickReason.NothingLive, ctx.Depth + deepest, results);
        }

        var slot = (int)(Roll(ctx.Seed, 0) % (ulong)eligible.Count);
        var picked = eligible[slot];
        if (picked.ChanceNone > 0 && (picked.ChanceNone >= 100 || Roll(ctx.Seed, 20) % 100 < (ulong)picked.ChanceNone))
            return new LeveledResolution(ctx.Key, ctx.Level, LeveledPickReason.ChanceNone, ctx.Depth, Array.Empty<LeveledResolvedEntry>());
        var (pickedItems, depthUsed) = ExpandCandidate(picked.Form, picked.Count, picked.ScriptAdded, picked.Extra, ctx.Level, Roll(ctx.Seed, 2), ctx.Depth, ctx.Path, ctx.PlayerLevel);
        return new LeveledResolution(ctx.Key, ctx.Level, pickedItems.Count > 0 ? LeveledPickReason.Picked : LeveledPickReason.NothingLive, ctx.Depth + depthUsed, pickedItems);
    }

    private (IReadOnlyList<LeveledResolvedEntry> Entries, uint Depth) ExpandCandidate(
        string form, int count, bool scriptAdded, LeveledEntryExtraData? extra, uint level, ulong seed, uint depth, HashSet<string> path, uint playerLevel)
    {
        if (_source.List(form) is null)
            return (new[] { new LeveledResolvedEntry(form, Math.Max(1, count), scriptAdded, extra) }, 1);
        if (path.Contains(form)) return (Array.Empty<LeveledResolvedEntry>(), 1);
        var nested = Resolve(form, level, seed, depth + 1, path, playerLevel);
        return (nested.Entries.Select(item => item with
        {
            Count = MultiplyCount(item.Count, count),
            ScriptAdded = item.ScriptAdded || scriptAdded,
            ExtraData = item.ExtraData ?? extra,
        }).ToArray(), nested.DepthUsed - depth);
    }

    private LeveledResolution Resolve(string key, uint level, ulong seed, uint depth, HashSet<string> path, uint playerLevel)
    {
        if (depth >= MaxDepth) return new LeveledResolution(key, level, LeveledPickReason.DepthExceeded, depth, Array.Empty<LeveledResolvedEntry>());
        var info = _source.List(key);
        var globalChance = info is not null ? GlobalChanceNone(info) : null;
        if (globalChance is { } gc)
        {
            if (gc > 0 && (gc >= 100 || Roll(seed, 7) % 100 < (ulong)gc))
                return new LeveledResolution(key, level, LeveledPickReason.ChanceNone, depth, Array.Empty<LeveledResolvedEntry>());
        }
        var epicTriggered = info is not null && RollEpicGlobal(info, seed);
        var effectiveLevel = epicTriggered ? ComputeEpicTargetLevel(playerLevel, level, seed) : level;
        var hasAdded = info is not null && _added.TryGetValue(key, out var addedEntries) && addedEntries.Count > 0;
        var added = hasAdded ? _added[key] : null;
        var manageEntries = info is not null && ShouldManageEntrySelection(info, globalChance, epicTriggered);
        if (manageEntries && !globalChance.HasValue && info!.ChanceNone > 0 && (info.ChanceNone >= 100 || Roll(seed, 1) % 100 < (ulong)info.ChanceNone))
            return new LeveledResolution(key, level, LeveledPickReason.ChanceNone, depth, Array.Empty<LeveledResolvedEntry>());
        var ctx = new ResolveContext(key, effectiveLevel, seed, depth, path, globalChance, playerLevel, epicTriggered);
        if (manageEntries)
        {
            path.Add(key);
            try
            {
                var managed = ResolveManaged(ctx, info!, added);
                return managed with { Entries = ApplyListModifiers(info, managed.Entries, seed, epicTriggered) };
            }
            finally { path.Remove(key); }
        }
        if (info is null || !hasAdded)
        {
            var plain = _source.Pick(key, effectiveLevel, seed, LeveledFlagsOverride.None);
            var entries = ApplyListModifiers(info, Counted(plain, info), seed, epicTriggered);
            return new LeveledResolution(key, effectiveLevel, plain.Reason, depth + plain.DepthUsed, entries);
        }
        path.Add(key);
        try
        {
            var resolved = ResolveWithAdditions(ctx, info, added!);
            return resolved with { Entries = ApplyListModifiers(info, resolved.Entries, seed, epicTriggered) };
        }
        finally { path.Remove(key); }
    }

    private int? GlobalChanceNone(LeveledListInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.ChanceNoneGlobal)) return null;
        if (_source.GlobalValue(info.ChanceNoneGlobal) is not { } raw || !double.IsFinite(raw)) return null;
        return Math.Clamp((int)Math.Round(raw), 0, 100);
    }

    private IReadOnlyList<LeveledResolvedEntry> ApplyListModifiers(LeveledListInfo? info, IReadOnlyList<LeveledResolvedEntry> entries, ulong seed, bool epicTriggered)
    {
        if (info is null || entries.Count == 0) return entries;
        IReadOnlyList<LeveledResolvedEntry> result = entries;
        if (info.MaxCount > 0 && result.Count > info.MaxCount)
            result = result.Take(info.MaxCount).ToArray();
        var keywords = PickFilterKeywords(info, seed, epicTriggered);
        var overrideName = string.IsNullOrWhiteSpace(info.OverrideName) ? null : info.OverrideName;
        if (keywords.Count > 0 || overrideName is not null)
        {
            result = result.Select(entry =>
            {
                var mergedKeywords = MergeKeywords(entry.FilterKeywords, entry.FilterKeyword, keywords);
                var primary = entry.FilterKeyword ?? (mergedKeywords.Count > 0 ? mergedKeywords[0] : null);
                return entry with
                {
                    FilterKeyword = primary,
                    FilterKeywords = mergedKeywords.Count > 0 ? mergedKeywords : null,
                    OverrideName = entry.OverrideName ?? overrideName,
                };
            }).ToArray();
        }
        return result;
    }

    private static IReadOnlyList<string> MergeKeywords(IReadOnlyList<string>? existingList, string? existingSingle, IReadOnlyList<string> added)
    {
        var merged = new List<string>();
        if (existingList is not null)
            foreach (var kw in existingList)
                if (!string.IsNullOrWhiteSpace(kw) && !merged.Contains(kw, StringComparer.OrdinalIgnoreCase)) merged.Add(kw);
        if (!string.IsNullOrWhiteSpace(existingSingle) && !merged.Contains(existingSingle, StringComparer.OrdinalIgnoreCase))
            merged.Add(existingSingle);
        foreach (var kw in added)
            if (!string.IsNullOrWhiteSpace(kw) && !merged.Contains(kw, StringComparer.OrdinalIgnoreCase)) merged.Add(kw);
        return merged;
    }

    private static IReadOnlyList<string> PickFilterKeywords(LeveledListInfo info, ulong seed, bool epicTriggered)
    {
        var matched = new List<string>();
        if (epicTriggered && !string.IsNullOrWhiteSpace(info.EpicKeyword))
            matched.Add(info.EpicKeyword);
        if (info.FilterKeywordChances is not { Count: > 0 } chances) return matched;
        for (var i = 0; i < chances.Count; i++)
        {
            var chance = Math.Clamp(chances[i].Chance, 0, 100);
            if (chance <= 0 || string.IsNullOrWhiteSpace(chances[i].Keyword)) continue;
            if (chance >= 100 || Roll(seed, 30 + (ulong)i) % 100 < (ulong)chance)
            {
                if (!matched.Contains(chances[i].Keyword, StringComparer.OrdinalIgnoreCase))
                    matched.Add(chances[i].Keyword);
            }
        }
        return matched;
    }

    private LeveledResolution ResolveWithAdditions(ResolveContext ctx, LeveledListInfo info, List<LeveledAddedEntry> added)
    {
        var useAll = info.Flags.HasFlag(LeveledListFlags.UseAll);
        var tier = info.EntryLevels.Concat(added.Select(entry => entry.Level)).Where(entry => entry > 0 && entry <= ctx.Level).DefaultIfEmpty(0).Max();
        bool Eligible(int entryLevel) => IsEntryLevelEligible(info, entryLevel, ctx.Level, tier);
        var baseCount = info.EntryLevels.Count(Eligible);
        var addedEligible = added.Where(entry => Eligible(entry.Level)).ToArray();
        if (baseCount + addedEligible.Length == 0)
            return new LeveledResolution(ctx.Key, ctx.Level, LeveledPickReason.NoEntryAtLevel, ctx.Depth, Array.Empty<LeveledResolvedEntry>());
        var basePick = baseCount > 0 ? _source.Pick(ctx.Key, ctx.Level, ctx.Seed, LeveledFlagsOverride.None) : null;
        if (ShouldMissByChance(info, basePick, ctx.GlobalChance, ctx.Seed))
            return new LeveledResolution(ctx.Key, ctx.Level, LeveledPickReason.ChanceNone, ctx.Depth + (basePick?.DepthUsed ?? 0), Array.Empty<LeveledResolvedEntry>());
        if (useAll) return ResolveUseAll(ctx, basePick, addedEligible);
        return ResolveSingle(ctx, baseCount, basePick, addedEligible);
    }

    private static bool ShouldMissByChance(LeveledListInfo info, LeveledPickCountOutcome? basePick, int? globalChance, ulong seed)
    {
        if (globalChance.HasValue)
            return false;
        if (basePick is not null)
            return basePick.Reason == LeveledPickReason.ChanceNone;
        var chanceNone = (ulong)Math.Clamp(info.ChanceNone, 0, 100);
        return chanceNone > 0 && (chanceNone >= 100 || Roll(seed, 1) % 100 < chanceNone);
    }

    private LeveledResolution ResolveUseAll(ResolveContext ctx, LeveledPickCountOutcome? basePick, LeveledAddedEntry[] addedEligible)
    {
        var info = _source.List(ctx.Key);
        var all = new List<LeveledResolvedEntry>();
        var deepest = basePick?.DepthUsed ?? 0;
        var maxCount = info?.MaxCount ?? 0;
        if (basePick is not null)
        {
            foreach (var entry in Counted(basePick, info))
            {
                if (maxCount > 0 && all.Count >= maxCount) break;
                all.Add(entry);
            }
        }
        for (var i = 0; i < addedEligible.Length; i++)
        {
            if (maxCount > 0 && all.Count >= maxCount) break;
            var (entries, used) = Expand(addedEligible[i], ctx.Level, Roll(ctx.Seed, 2 + (ulong)i), ctx.Depth, ctx.Path, ctx.PlayerLevel);
            foreach (var entry in entries)
            {
                if (maxCount > 0 && all.Count >= maxCount) break;
                all.Add(entry);
            }
            deepest = Math.Max(deepest, used);
        }
        return new LeveledResolution(ctx.Key, ctx.Level, all.Count > 0 ? LeveledPickReason.Picked : LeveledPickReason.NothingLive, ctx.Depth + deepest, all);
    }

    private LeveledResolution ResolveSingle(ResolveContext ctx, int baseCount, LeveledPickCountOutcome? basePick, LeveledAddedEntry[] addedEligible)
    {
        var slot = (int)(Roll(ctx.Seed, 0) % (ulong)(baseCount + addedEligible.Length));
        if (slot < baseCount && basePick is not null)
            return new LeveledResolution(ctx.Key, ctx.Level, basePick.Reason, ctx.Depth + basePick.DepthUsed, Counted(basePick, _source.List(ctx.Key)));
        var (picked, depthUsed) = Expand(addedEligible[slot - baseCount], ctx.Level, Roll(ctx.Seed, 2), ctx.Depth, ctx.Path, ctx.PlayerLevel);
        return new LeveledResolution(ctx.Key, ctx.Level, picked.Count > 0 ? LeveledPickReason.Picked : LeveledPickReason.NothingLive, ctx.Depth + depthUsed, picked);
    }

    private (IReadOnlyList<LeveledResolvedEntry> Entries, uint Depth) Expand(LeveledAddedEntry entry, uint level, ulong seed, uint depth, HashSet<string> path, uint playerLevel)
    {
        if (_source.List(entry.Form) is null) return (new[] { new LeveledResolvedEntry(entry.Form, entry.Count, true, entry.ExtraData) }, 1);
        if (path.Contains(entry.Form)) return (Array.Empty<LeveledResolvedEntry>(), 1);
        var nested = Resolve(entry.Form, level, seed, depth + 1, path, playerLevel);
        return (nested.Entries.Select(item => item with { Count = MultiplyCount(item.Count, entry.Count), ScriptAdded = true, ExtraData = item.ExtraData ?? entry.ExtraData }).ToArray(), nested.DepthUsed - depth);
    }

    private static int MultiplyCount(int left, int right)
    {
        if (left <= 0 || right <= 0) return 0;
        var product = (long)left * right;
        return product > int.MaxValue ? int.MaxValue : (int)product;
    }

    private static IReadOnlyList<LeveledResolvedEntry> Counted(LeveledPickCountOutcome pick, LeveledListInfo? info = null)
    {
        var extras = info?.EntryExtraData;
        var entryForms = info?.EntryForms;
        var useAllAligned = extras is { Count: > 0 } && entryForms is { Count: > 0 }
            && info!.Flags.HasFlag(LeveledListFlags.UseAll)
            && pick.Entries.Count == entryForms.Count
            && pick.Entries.Select((f, idx) => string.Equals(entryForms[idx], f.ToString(), StringComparison.OrdinalIgnoreCase)).All(match => match);
        return pick.Entries.Select((form, i) =>
        {
            var formKey = form.ToString();
            LeveledEntryExtraData? extra = null;
            if (extras is { Count: > 0 })
            {
                if (useAllAligned)
                {
                    extra = i < extras.Count ? extras[i] : null;
                }
                else if (entryForms is { Count: > 0 })
                {
                    var found = false;
                    var ambiguous = false;
                    LeveledEntryExtraData? candidate = null;
                    for (var idx = 0; idx < entryForms.Count; idx++)
                    {
                        if (!string.Equals(entryForms[idx], formKey, StringComparison.OrdinalIgnoreCase)) continue;
                        var rowExtra = idx < extras.Count ? extras[idx] : null;
                        if (!found)
                        {
                            found = true;
                            candidate = rowExtra;
                        }
                        else if (!Equals(candidate, rowExtra))
                        {
                            ambiguous = true;
                            break;
                        }
                    }
                    // Radicle's LeveledPickCountOutcome carries only FormKey[] without picked LVLO indices; skip conflicting duplicates instead of guessing row 0.
                    if (found && !ambiguous) extra = candidate;
                }
                else if ((info!.Flags.HasFlag(LeveledListFlags.UseAll) && pick.Entries.Count == extras.Count)
                    || (pick.Entries.Count == 1 && extras.Count == 1))
                {
                    extra = i < extras.Count ? extras[i] : null;
                }
            }
            return new LeveledResolvedEntry(
                formKey,
                (i < pick.EntryCounts.Count ? pick.EntryCounts[i] : 1) * (int)Math.Max(1u, pick.Multiplier),
                false,
                extra);
        }).ToArray();
    }

    private static ulong Roll(ulong seed, ulong stream)
    {
        var z = seed + 0x9E3779B97F4A7C15UL * (stream + 1);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public void Clear() => _added.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_added.Count == 0) return new Dictionary<string, byte[]>();
        var lists = new JsonArray(_added.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => (JsonNode)new JsonObject
        {
            ["list"] = pair.Key,
            ["entries"] = new JsonArray(pair.Value.Select(entry => (JsonNode)new JsonObject { ["form"] = entry.Form, ["level"] = entry.Level, ["count"] = entry.Count }).ToArray()),
        }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = RuntimeFormKey.Bytes(new JsonObject { ["version"] = SectionVersion, ["lists"] = lists }) };
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<LeveledAddedEntry>> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, IReadOnlyList<LeveledAddedEntry>>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        var root = RuntimeFormKey.Root(Encoding.UTF8.GetString(payload), "leveled list additions", SectionVersion);
        foreach (var node in RuntimeFormKey.Items(root, "lists"))
        {
            var list = RuntimeFormKey.Key(node, "list");
            if (held.ContainsKey(list)) throw new FormatException($"the leveled list {list} appears twice");
            var entries = RuntimeFormKey.Items(node, "entries").Select(entry => new LeveledAddedEntry(RuntimeFormKey.Key(entry, "form"),
                Range(RuntimeFormKey.Int(entry, "level"), 1, ushort.MaxValue, "level"), Range(RuntimeFormKey.Int(entry, "count"), 1, short.MaxValue, "count"))).ToArray();
            if (entries.Length > MaxAddedPerList) throw new FormatException($"the leveled list {list} holds {entries.Length} added entries, more than {MaxAddedPerList}");
            held[list] = entries;
        }
        if (held.Count > MaxLists) throw new FormatException($"the save holds {held.Count} changed leveled lists, more than {MaxLists}");
        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        _added.Clear();
        foreach (var (list, entries) in held)
            if (entries.Count > 0) _added[list] = entries.ToList();
    }

    private static int Range(int value, int min, int max, string what) =>
        value >= min && value <= max ? value : throw new FormatException($"a leveled list entry {what} {value} is outside {min}..{max}");
}

public sealed class EncounterZoneRuntime
{
    public const string SectionName = "papyrus.encounterzones.json";
    public const int SectionVersion = 1;
    public const int MaxZones = 8192;
    public const int MaxCells = 16384;

    public sealed record ZoneLock(int Level, double LockedAt);

    public sealed record ZoneTimestamps(double DetachTime = 0, double AttachTime = 0, double ResetTime = 0);

    public sealed record CellVisit(double DetachedAt, bool Cleared, string? Zone, double? AttachedAt = null, double? ResetAt = null);

    private readonly ILeveledListSource _source;
    private readonly Dictionary<string, ZoneLock> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ZoneTimestamps> _timestamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingResets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CellVisit> _cells = new(StringComparer.OrdinalIgnoreCase);

    public ZoneTimestamps? TimestampsOf(string? zoneKey) =>
        RuntimeFormKey.Normalize(zoneKey) is { } key && _timestamps.TryGetValue(key, out var ts) ? ts : null;

    public EncounterZoneRuntime(ILeveledListSource source)
    {
        _source = source;
    }

    public int LockedZones => _locks.Count;

    public int TrackedCells => _cells.Count;

    public ZoneLock? LockOf(string? zoneKey) => RuntimeFormKey.Normalize(zoneKey) is { } key && _locks.TryGetValue(key, out var held) ? held : null;

    public bool IsResetPending(string? zoneKey) => RuntimeFormKey.Normalize(zoneKey) is { } key && _pendingResets.Contains(key);

    public CellVisit? VisitOf(string? cellKey) => RuntimeFormKey.Normalize(cellKey) is { } key && _cells.TryGetValue(key, out var visit) ? visit : null;

    // Can return 0 when the scaled level truncates to nothing; such a level is never stored.
    public static int Clamp(EncounterZoneInfo zone, int playerLevel, float? slope = null)
    {
        var level = Math.Max(1, playerLevel);
        if (level < zone.MinLevel)
        {
            if (!zone.Flags.HasFlag(EncounterZoneFlags.MatchPcBelowMinimum)) level = zone.MinLevel;
        }
        else
        {
            var scaled = (level - zone.MinLevel) * (slope ?? 1f) + zone.MinLevel;
            if (scaled >= 0f && scaled <= ushort.MaxValue) level = (int)scaled;
        }
        if (zone.MaxLevel > 0 && level > zone.MaxLevel) level = zone.MaxLevel;
        return level;
    }

    public static int ApplyDifficultyModifier(int zoneLevel, EncounterDifficultyModifier modifier, float? mult)
    {
        var baseLevel = Math.Max(1, zoneLevel);
        if (modifier == EncounterDifficultyModifier.None) return baseLevel;
        var scale = mult is { } m && float.IsFinite(m) && m > 0f ? m : 1f;
        return Math.Clamp((int)Math.Floor(baseLevel * scale), 1, ushort.MaxValue);
    }

    public int LevelFor(string? zoneKey, int playerLevel, EncounterDifficultyModifier modifier = EncounterDifficultyModifier.None)
    {
        int raw;
        if (RuntimeFormKey.Normalize(zoneKey) is not { } key || _source.Zone(key) is not { } zone)
            raw = Math.Max(1, playerLevel);
        else
            raw = _locks.TryGetValue(key, out var held) ? held.Level : Math.Max(1, Clamp(zone, playerLevel, _source.LevelScalingMult));
        return modifier == EncounterDifficultyModifier.None
            ? raw
            : ApplyDifficultyModifier(raw, modifier, _source.DifficultyLevelMult(modifier));
    }

    public bool Determine(string? zoneKey, int playerLevel, double gameHours = 0)
    {
        if (RuntimeFormKey.Normalize(zoneKey) is not { } key || _source.Zone(key) is not { } zone) return false;
        if (_locks.ContainsKey(key) || _locks.Count >= MaxZones) return false;
        var level = Clamp(zone, playerLevel, _source.LevelScalingMult);
        if (level <= 0) return false;
        var now = double.IsFinite(gameHours) ? Math.Max(0, gameHours) : 0;
        _locks[key] = new ZoneLock(level, now);
        return true;
    }

    public bool NeverResets(string? zoneKey) =>
        RuntimeFormKey.Normalize(zoneKey) is { } key && _source.Zone(key) is { } zone && zone.Flags.HasFlag(EncounterZoneFlags.NeverResets);

    public bool IsWorkshop(string? zoneKey) =>
        RuntimeFormKey.Normalize(zoneKey) is { } key && _source.Zone(key) is { } zone && zone.Flags.HasFlag(EncounterZoneFlags.Workshop);

    public bool Reset(string? zoneKey)
    {
        if (RuntimeFormKey.Normalize(zoneKey) is not { } key || _source.Zone(key) is null) return false;
        if (_pendingResets.Count >= MaxZones && !_pendingResets.Contains(key)) return false;
        _locks.Remove(key);
        _pendingResets.Add(key);
        return true;
    }

    public bool CellDetached(string? cellKey, double gameHours, string? zoneKey = null, bool cleared = false)
    {
        if (RuntimeFormKey.Normalize(cellKey) is not { } key || !double.IsFinite(gameHours) || gameHours < 0) return false;
        if (!_cells.ContainsKey(key) && _cells.Count >= MaxCells) return false;
        var zone = RuntimeFormKey.Normalize(zoneKey);
        var existing = _cells.GetValueOrDefault(key);
        _cells[key] = new CellVisit(gameHours, cleared, zone, existing?.AttachedAt, existing?.ResetAt);
        if (zone is not null && _locks.ContainsKey(zone))
        {
            var prev = _timestamps.GetValueOrDefault(zone) ?? new ZoneTimestamps();
            _timestamps[zone] = prev with { DetachTime = gameHours };
        }
        return true;
    }

    public int? RespawnHours(bool cleared)
    {
        var baseHours = cleared ? _source.HoursToRespawnCellCleared ?? _source.HoursToRespawnCell : _source.HoursToRespawnCell;
        if (baseHours is not { } hours || hours <= 0) return baseHours;
        var mult = cleared ? (_source.RespawnHoursMultCleared ?? _source.RespawnHoursMult) : _source.RespawnHoursMult;
        if (mult is not { } scale || !float.IsFinite(scale) || scale <= 0f) return hours;
        return (int)Math.Clamp(Math.Round(hours * (double)scale), 1, int.MaxValue);
    }

    public static bool RespawnDue(double leftAtHours, double nowHours, int respawnHours) =>
        Math.Floor(nowHours) - Math.Floor(leftAtHours) > respawnHours;

    public bool CellAttached(string? cellKey, double gameHours)
    {
        if (!double.IsFinite(gameHours) || gameHours < 0 || RuntimeFormKey.Normalize(cellKey) is not { } key || !_cells.TryGetValue(key, out var visit)) return false;
        if (visit.Zone is not null)
        {
            var prev = _timestamps.GetValueOrDefault(visit.Zone) ?? new ZoneTimestamps();
            _timestamps[visit.Zone] = prev with { AttachTime = gameHours };
        }
        if (NeverResets(visit.Zone) || IsWorkshop(visit.Zone))
        {
            _cells[key] = visit with { AttachedAt = gameHours };
            return false;
        }
        if (RespawnHours(visit.Cleared) is not { } hours || hours <= 0 || !RespawnDue(visit.DetachedAt, gameHours, hours))
        {
            _cells[key] = visit with { AttachedAt = gameHours };
            return false;
        }
        _cells.Remove(key);
        if (visit.Zone is not null)
        {
            var prev = _timestamps.GetValueOrDefault(visit.Zone) ?? new ZoneTimestamps();
            _timestamps[visit.Zone] = prev with { AttachTime = gameHours, ResetTime = gameHours };
        }
        return true;
    }

    public void Clear()
    {
        _locks.Clear();
        _timestamps.Clear();
        _pendingResets.Clear();
        _cells.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_locks.Count == 0 && _pendingResets.Count == 0 && _cells.Count == 0 && _timestamps.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["version"] = SectionVersion,
            ["zones"] = new JsonArray(_locks.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair =>
                {
                    var node = new JsonObject { ["zone"] = pair.Key, ["level"] = pair.Value.Level, ["lockedAt"] = pair.Value.LockedAt };
                    if (_timestamps.TryGetValue(pair.Key, out var ts))
                    {
                        if (ts.DetachTime > 0) node["detachTime"] = ts.DetachTime;
                        if (ts.AttachTime > 0) node["attachTime"] = ts.AttachTime;
                        if (ts.ResetTime > 0) node["resetTime"] = ts.ResetTime;
                    }
                    return (JsonNode)node;
                }).ToArray()),
            ["timestamps"] = new JsonArray(_timestamps
                .Where(pair => !_locks.ContainsKey(pair.Key) && (pair.Value.DetachTime > 0 || pair.Value.AttachTime > 0 || pair.Value.ResetTime > 0))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair =>
                {
                    var node = new JsonObject { ["zone"] = pair.Key };
                    if (pair.Value.DetachTime > 0) node["detachTime"] = pair.Value.DetachTime;
                    if (pair.Value.AttachTime > 0) node["attachTime"] = pair.Value.AttachTime;
                    if (pair.Value.ResetTime > 0) node["resetTime"] = pair.Value.ResetTime;
                    return (JsonNode)node;
                }).ToArray()),
            ["pendingResets"] = new JsonArray(_pendingResets.OrderBy(zone => zone, StringComparer.OrdinalIgnoreCase).Select(zone => (JsonNode)JsonValue.Create(zone)).ToArray()),
            ["cells"] = new JsonArray(_cells.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair =>
            {
                var node = new JsonObject { ["cell"] = pair.Key, ["detachedAt"] = pair.Value.DetachedAt, ["cleared"] = pair.Value.Cleared };
                if (pair.Value.Zone is { } zone) node["zone"] = zone;
                return (JsonNode)node;
            }).ToArray()),
        };
        return new Dictionary<string, byte[]> { [SectionName] = RuntimeFormKey.Bytes(root) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var (locks, pending, cells) = Parse(sections);
        _locks.Clear();
        _timestamps.Clear();
        _pendingResets.Clear();
        _cells.Clear();
        foreach (var (zone, held) in locks) _locks[zone] = held;
        foreach (var zone in pending) _pendingResets.Add(zone);
        foreach (var (cell, visit) in cells) _cells[cell] = visit;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            var root = RuntimeFormKey.Root(Encoding.UTF8.GetString(payload), "encounter zone states", SectionVersion);
            ReadTimestamps(root, "zones");
            ReadTimestamps(root, "timestamps");
        }
    }

    private void ReadTimestamps(JsonObject root, string arrayName)
    {
        foreach (var node in RuntimeFormKey.Items(root, arrayName))
        {
            var detachTime = node["detachTime"] is null ? 0 : RuntimeFormKey.Hours(node, "detachTime");
            var attachTime = node["attachTime"] is null ? 0 : RuntimeFormKey.Hours(node, "attachTime");
            var resetTime = node["resetTime"] is null ? 0 : RuntimeFormKey.Hours(node, "resetTime");
            if (detachTime > 0 || attachTime > 0 || resetTime > 0)
                _timestamps[RuntimeFormKey.Key(node, "zone")] = new ZoneTimestamps(detachTime, attachTime, resetTime);
        }
    }

    public static (Dictionary<string, ZoneLock> Locks, HashSet<string> Pending, Dictionary<string, CellVisit> Cells) Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var locks = new Dictionary<string, ZoneLock>(StringComparer.OrdinalIgnoreCase);
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cells = new Dictionary<string, CellVisit>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            var root = RuntimeFormKey.Root(Encoding.UTF8.GetString(payload), "encounter zone states", SectionVersion);
            foreach (var node in RuntimeFormKey.Items(root, "zones"))
            {
                var level = RuntimeFormKey.Int(node, "level");
                if (level < 1 || level > ushort.MaxValue) throw new FormatException($"an encounter zone level {level} is outside 1..{ushort.MaxValue}");
                if (!locks.TryAdd(RuntimeFormKey.Key(node, "zone"), new ZoneLock(level, RuntimeFormKey.Hours(node, "lockedAt")))) throw new FormatException("an encounter zone appears twice");
            }
            if (root["pendingResets"] is JsonArray resets)
                foreach (var item in resets)
                    if (item is not JsonValue value || !value.TryGetValue<string>(out var text) || RuntimeFormKey.Normalize(text) is not { } zone || !pending.Add(zone))
                        throw new FormatException("a pending encounter zone reset is not a unique form key");
            foreach (var node in RuntimeFormKey.Items(root, "cells"))
            {
                var cleared = node["cleared"] is JsonValue flag && flag.TryGetValue<bool>(out var isCleared) ? isCleared : throw new FormatException("a cell visit needs a bool 'cleared'");
                var zone = node["zone"] is null ? null : RuntimeFormKey.Key(node, "zone");
                if (!cells.TryAdd(RuntimeFormKey.Key(node, "cell"), new CellVisit(RuntimeFormKey.Hours(node, "detachedAt"), cleared, zone))) throw new FormatException("a cell appears twice");
            }
            if (locks.Count > MaxZones || pending.Count > MaxZones || cells.Count > MaxCells) throw new FormatException("the encounter zone states exceed the table limits");
        }
        return (locks, pending, cells);
    }
}
}
