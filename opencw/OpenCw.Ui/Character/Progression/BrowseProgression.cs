using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth.Services.Ui.Character;

public interface IBrowseProgressionSource
{
    IReadOnlyList<SpecialEntry> Special();
    IReadOnlyList<OwnedPerk> Perks();
    PerkSlot? Slot(string perkId) => null;
    RadiclePerkCatalog? PerkCatalog() => null;
}

public static class PermanentSpecial
{
    public static Func<string, double?> Read(IActorStateService? actors, string player, Func<string, string> valueKey, Func<string, double?> record) =>
        id => actors is not null && actors.TryGetActorValue(player, valueKey(id), out var entry) ? entry.BaseValue + entry.PermDelta : record(id);
}

public sealed class BrowseProgression : IProgressionService, IDisposable
{
    private static readonly int[] DefaultAttributes = { 5, 5, 5, 5, 5, 5, 5 };

    private readonly ProgressionCatalog _catalog = new(ProgressionCatalog.DefaultSpecialAttributes(), Array.Empty<ProgressionPerkDef>());
    private readonly IBrowseProgressionSource? _source;
    private int[] _attributes = DefaultAttributes;
    private int _revision;
    private bool _suppressRefresh;

    public BrowseProgression(IBrowseProgressionSource? source = null)
    {
        _source = source;
        PlayerExperience.Current.Changed += OnExperienceChanged;
        PlayerPerks.Current.Changed += OnPerksChanged;
        Refresh();
    }

    public event Action? Changed;

    public ProgressionSnapshot Snapshot { get; private set; } = InvalidSnapshot();

    public ChooseResult TryChoose(string entryId, int rank)
    {
        if (string.IsNullOrEmpty(entryId)) return ChooseResult.Unknown;
        var column = AttributeColumn(entryId);
        if (column >= 0) return ChooseAttribute(column, rank);
        return ChoosePerk(entryId, rank);
    }

    private ChooseResult ChooseAttribute(int column, int rank)
    {
        var max = _catalog.AttributeMaxRank(column);
        var current = _attributes[column];
        if (current >= max) return ChooseResult.AlreadyMax;
        if (rank != current + 1) return ChooseResult.Unknown;
        if (PerkPoints() < 1) return ChooseResult.NoPoints;
        PlayerExperience.Current.SpendAttribute(column);
        return ChooseResult.Ok;
    }

    private ChooseResult ChoosePerk(string entryId, int rank)
    {
        var catalog = _source?.PerkCatalog();
        var def = catalog?.ReadChain(entryId);
        var owned = PlayerPerks.Current.RankOf(def?.Id ?? entryId);
        if (def is null)
        {
            var entry = Snapshot.Chart.Entries.FirstOrDefault(e => e.Id == entryId);
            if (entry is null || entry.Kind != PerkChartKind.Perk) return ChooseResult.Unknown;
            if (owned >= entry.MaxRank) return ChooseResult.AlreadyMax;
            if (rank != owned + 1) return ChooseResult.Unknown;
            if (!entry.Available) return ChooseResult.Locked;
            if (PerkPoints() < 1) return ChooseResult.NoPoints;
            return CommitPerkPurchase(entryId, entry.MaxRank);
        }
        if (owned >= def.Ranks.Count) return ChooseResult.AlreadyMax;
        if (rank != owned + 1) return ChooseResult.Unknown;
        if (!def.IsPlayable || def.IsHidden || def.HeadUnread) return ChooseResult.Locked;
        if (PerkPoints() < 1) return ChooseResult.NoPoints;
        var reqs = catalog!.RequirementsFor(def, owned, Snapshot.Level, _attributes, id => PlayerPerks.Current.RankOf(id));
        if (reqs.Unmet.Count > 0) return ChooseResult.Locked;
        var first = PlayerPerks.Current.IsRepairPending(def.Id) ? 1 : Math.Max(1, owned);
        return RankRecords(catalog!, def, first, owned) is { } records ? CommitPerkPurchase(def.Id, def.Ranks.Count, records) : ChooseResult.Locked;
    }

    private static string[]? RankRecords(RadiclePerkCatalog catalog, RadiclePerkDef def, int first, int last)
    {
        var records = new string[Math.Max(0, last - first + 1)];
        for (var i = 0; i < records.Length; i++)
        {
            if (catalog.ChainIdAt(def, first + i) is not { } record) return null;
            records[i] = record;
        }
        return records;
    }

    private ChooseResult CommitPerkPurchase(string perkId, int maxRank, IEnumerable<string>? rankRecords = null)
    {
        var purchased = false;
        _suppressRefresh = true;
        try
        {
            purchased = PlayerPerks.Current.Increment(perkId, maxRank, rankRecords);
            if (purchased)
                PlayerExperience.Current.SpendPerkPoint();
        }
        finally
        {
            _suppressRefresh = false;
        }
        if (!purchased) return ChooseResult.Locked;
        Refresh();
        return ChooseResult.Ok;
    }

    public void Dispose()
    {
        PlayerExperience.Current.Changed -= OnExperienceChanged;
        PlayerPerks.Current.Changed -= OnPerksChanged;
    }

    private void OnExperienceChanged()
    {
        if (!_suppressRefresh) Refresh();
    }

    private void OnPerksChanged()
    {
        if (!_suppressRefresh) Refresh();
    }

    private void Refresh()
    {
        var exp = PlayerExperience.Current;
        var level = Math.Max(1, exp.Level);
        var perkPoints = PerkPoints();
        var curve = exp.Curve;
        var xpForNext = level >= XpCurve.MaxLevel ? 0.0 : curve.TotalFor(level + 1) - curve.TotalFor(level);
        var xpInto = level >= XpCurve.MaxLevel ? 0.0 : exp.Progress * xpForNext;
        _attributes = EffectiveAttributes();
        _revision++;
        Snapshot = new ProgressionSnapshot(
            new PerkChartSnapshot(_revision, level, perkPoints, _attributes.ToArray(), BuildEntries()),
            xpInto,
            xpForNext);
        Changed?.Invoke();
    }

    private IReadOnlyList<PerkChartEntry> BuildEntries()
    {
        var entries = new List<PerkChartEntry>(ProgressionCatalog.SpecialAttributeCount);
        var canSpend = PerkPoints() > 0;
        for (var column = 0; column < ProgressionCatalog.SpecialAttributeCount; column++)
        {
            var def = _catalog.AttributeAt(column);
            var max = _catalog.AttributeMaxRank(column);
            var current = _attributes[column];
            var ranks = new PerkRankInfo[max];
            for (var i = 0; i < max; i++)
                ranks[i] = new PerkRankInfo(string.Create(CultureInfo.InvariantCulture, $"{def.Name} at {i + 1}."));
            entries.Add(new PerkChartEntry(AttributeId(column), def.Name, PerkChartKind.Attribute, column, current, max, ranks, canSpend && current < max));
        }
        var catalog = _source?.PerkCatalog();
        if (catalog is not null)
        {
            RestoreRankRecords(catalog);
            entries.AddRange(BuildCatalogEntries(catalog));
            entries.AddRange(BuildOrphanOwnedEntries(catalog));
            return entries;
        }
        var owned = _source?.Perks();
        if (owned is { Count: > 0 })
        {
            foreach (var perk in owned)
                entries.Add(OwnedChartEntry(perk.Id, perk.Name, perk.Rank, perk.RankDescriptions, _source!.Slot(perk.Id)));
            return entries;
        }
        foreach (var pair in PlayerPerks.Current.Ranks.OrderBy(row => row.Key, StringComparer.Ordinal))
        {
            var rows = new PerkRankInfo[Math.Max(pair.Value, 1)];
            for (var i = 0; i < rows.Length; i++)
                rows[i] = new PerkRankInfo(string.Create(CultureInfo.InvariantCulture, $"Rank {i + 1}."));
            entries.Add(new PerkChartEntry(pair.Key, pair.Key, PerkChartKind.Perk, null, pair.Value, rows.Length, rows, false));
        }
        return entries;
    }

    private static void RestoreRankRecords(RadiclePerkCatalog catalog)
    {
        var perks = PlayerPerks.Current;
        foreach (var id in perks.PendingRankRepairs)
        {
            if (catalog.ReadChain(id) is not { HeadUnread: false } def) continue;
            var key = id;
            if (!string.Equals(def.Id, id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(catalog.ChainIdAt(def, def.Ranks.Count), def.Id, StringComparison.OrdinalIgnoreCase))
            {
                perks.Rekey(id, def.Id);
                key = def.Id;
            }
            if (!string.Equals(def.Id, key, StringComparison.OrdinalIgnoreCase)) continue;
            var count = Math.Min(perks.RankOf(key), RecordPlayerStatusSource.MaxPerkRanks) - 1;
            if (RankRecords(catalog, def, 1, count) is { } records) perks.Restore(key, records);
        }
    }

    private IReadOnlyList<PerkChartEntry> BuildCatalogEntries(RadiclePerkCatalog catalog)
    {
        var level = Math.Max(1, PlayerExperience.Current.Level);
        var canSpend = PerkPoints() > 0;
        var entries = new List<PerkChartEntry>();
        foreach (var def in catalog.AllPlayable())
        {
            var owned = Math.Clamp(PlayerPerks.Current.RankOf(def.Id), 0, def.Ranks.Count);
            var rows = new List<PerkRankInfo>(def.Ranks.Count);
            var available = false;
            for (var i = 0; i < def.Ranks.Count; i++)
            {
                var reqs = catalog.RequirementsFor(def, i, level, _attributes, id => PlayerPerks.Current.RankOf(id));
                var unmet = reqs.Unmet.ToArray();
                var baseInfo = def.Ranks[i];
                if (i == owned && unmet.Length == 0 && canSpend && owned < def.Ranks.Count) available = true;
                rows.Add(new PerkRankInfo(baseInfo.Description, reqs.RequiredLevel, reqs.RequiredAttribute, unmet, baseInfo.Cost));
            }
            entries.Add(new PerkChartEntry(def.Id, def.Name, PerkChartKind.Perk, def.Column, owned, def.Ranks.Count, rows, available)
            {
                SoundId = def.SoundId,
            });
        }
        return entries;
    }

    private IReadOnlyList<PerkChartEntry> BuildOrphanOwnedEntries(RadiclePerkCatalog catalog)
    {
        var entries = new List<PerkChartEntry>();
        var owned = _source?.Perks();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in catalog.AllPlayable()) seen.Add(def.Id);
        entries.AddRange(BuildOrphanOwnedFromList(catalog, owned, seen));
        if (owned is not null && owned.Count > 0) return entries;
        entries.AddRange(BuildOrphanOwnedFromRanks(catalog, seen));
        return entries;
    }

    private IReadOnlyList<PerkChartEntry> BuildOrphanOwnedFromList(RadiclePerkCatalog catalog, IReadOnlyList<OwnedPerk>? owned, HashSet<string> seen)
    {
        var entries = new List<PerkChartEntry>();
        if (owned is null) return entries;
        foreach (var perk in owned)
        {
            if (CatalogContains(catalog, perk.Id, seen)) continue;
            entries.Add(OwnedChartEntry(perk.Id, perk.Name, perk.Rank, perk.RankDescriptions, _source!.Slot(perk.Id)));
        }
        return entries;
    }

    private IReadOnlyList<PerkChartEntry> BuildOrphanOwnedFromRanks(RadiclePerkCatalog catalog, HashSet<string> seen)
    {
        var entries = new List<PerkChartEntry>();
        foreach (var pair in PlayerPerks.Current.Ranks.OrderBy(row => row.Key, StringComparer.Ordinal))
        {
            if (CatalogContains(catalog, pair.Key, seen)) continue;
            var rows = new PerkRankInfo[Math.Max(pair.Value, 1)];
            for (var i = 0; i < rows.Length; i++)
                rows[i] = new PerkRankInfo(string.Create(CultureInfo.InvariantCulture, $"Rank {i + 1}."));
            entries.Add(new PerkChartEntry(pair.Key, pair.Key, PerkChartKind.Perk, null, pair.Value, rows.Length, rows, false));
        }
        return entries;
    }

    private static bool CatalogContains(RadiclePerkCatalog catalog, string perkId, HashSet<string> seen)
    {
        if (catalog.ResolvePerk(perkId) is { } resolved) return seen.Contains(resolved.Def.Id);
        if (catalog.ReadChain(perkId) is { } def) return seen.Contains(def.Id);
        return false;
    }

    private PerkChartEntry OwnedChartEntry(string id, string name, int rank, IReadOnlyList<string> descriptions, PerkSlot? slot)
    {
        var max = Math.Max(Math.Max(rank, descriptions.Count), 1);
        var rows = new PerkRankInfo[max];
        for (var i = 0; i < max; i++)
        {
            rows[i] = OwnedRankRow(descriptions, slot, i);
        }
        return new PerkChartEntry(id, name, PerkChartKind.Perk, slot?.Column, rank, max, rows, false);
    }

    private static PerkRankInfo OwnedRankRow(IReadOnlyList<string> descriptions, PerkSlot? slot, int i)
    {
        var text = i < descriptions.Count ? descriptions[i] : string.Create(CultureInfo.InvariantCulture, $"Rank {i + 1}.");
        if (i == 0 && slot is { } at) return new PerkRankInfo(text, 0, (at.Column, at.Amount));
        return new PerkRankInfo(text);
    }

    private static int PerkPoints() =>
        ProgressionCurve.UnspentPerkPoints(PlayerExperience.Current.Level, PlayerExperience.Current.Spent, PlayerExperience.Current.SpentOnPerks,
            PlayerExperience.Current.AddedPerkPoints);

    private int[] EffectiveAttributes()
    {
        var read = ReadAttributes();
        var merged = new int[ProgressionCatalog.SpecialAttributeCount];
        for (var column = 0; column < ProgressionCatalog.SpecialAttributeCount; column++)
            merged[column] = Math.Max(1, read[column] + PlayerExperience.Current.Spent[column]);
        return merged;
    }

    private int[] ReadAttributes()
    {
        var rows = _source?.Special();
        return rows is { Count: 7 } ? rows.Select(r => double.IsFinite(r.Value) ? (int)Math.Max(1, Math.Round(r.Value)) : 5).ToArray() : DefaultAttributes;
    }

    private static int AttributeColumn(string entryId) =>
        entryId.Length > 4 && entryId.StartsWith("attr", StringComparison.Ordinal) && int.TryParse(entryId.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var column) && column is >= 0 and < ProgressionCatalog.SpecialAttributeCount ? column : -1;

    private static string AttributeId(int column) => string.Create(CultureInfo.InvariantCulture, $"attr{column}");

    private static ProgressionSnapshot InvalidSnapshot() =>
        new(new PerkChartSnapshot(0, 1, 0, DefaultAttributes, Array.Empty<PerkChartEntry>()), 0, 1);
}