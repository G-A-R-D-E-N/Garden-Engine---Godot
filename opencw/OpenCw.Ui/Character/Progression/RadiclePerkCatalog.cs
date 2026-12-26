using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed record PerkRequirementSet(int RequiredLevel, (int Column, int Amount)? RequiredAttribute, string? RequiredPerkId, IReadOnlyList<UnmetRequirement> Unmet);

public sealed record RadiclePerkDef(string Id, string Name, string? ColumnKey, int? Column,
    IReadOnlyList<PerkRankInfo> Ranks, int CurrentRank, bool IsHidden, bool IsPlayable)
{
    public bool HeadUnread { get; init; }
    public string? SoundId { get; init; }
}

public sealed class RadiclePerkCatalog
{
    public const string HiddenPath = "PERK\\Hidden";
    public const string PlayablePath = "PERK\\Playable";
    public const string DescriptionPath = RecordPlayerStatusSource.DescriptionPath;
    public const string NextPerkPath = RecordPlayerStatusSource.NextPerkPath;
    public const string LevelPath = "PERK\\Level";
    public const string SoundPath = "PERK\\Sound";

    private static readonly ushort? GetLevelFn = RadicleConditionFunctions.Id("GetLevel");
    private static readonly ushort? HasPerkFn = RadicleConditionFunctions.Id("HasPerk");
    private static readonly ushort?[] SpecialFns = new[] { "GetBaseValue", "GetPermanentValue" }.Select(n => RadicleConditionFunctions.Id(n)).ToArray();

    private readonly IRecordReader _reader;
    private readonly string?[] _specialKeys;
    private readonly Dictionary<string, RadiclePerkDef> _cache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string>? _roots;

    public RadiclePerkCatalog(IRecordReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _specialKeys = PlayerSpecialRows.Ids.Select(name => reader.FindEditorId(name, "AVIF")).ToArray();
    }

    public IReadOnlyList<RadiclePerkDef> AllPlayable()
    {
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defs = new List<RadiclePerkDef>();
        _roots ??= _reader.Winners("PERK").Where(id => _reader.Signature(id) == "PERK").ToArray();
        foreach (var id in _roots)
        {
            if (!TryPlayableRoot(id, seenRoots, defs)) continue;
        }
        return defs.OrderBy(d => d.Column ?? int.MaxValue).ThenBy(d => d.Name, StringComparer.Ordinal).ToArray();
    }

    private bool TryPlayableRoot(string id, HashSet<string> seenRoots, List<RadiclePerkDef> defs)
    {
        var def = ReadChain(id);
        if (def is null) return false;
        if (!IsPlayableVisible(def)) return false;
        if (!ChainRoots(def).Contains(id, StringComparer.OrdinalIgnoreCase)) return false;
        if (!seenRoots.Add(def.Id)) return false;
        defs.Add(def);
        return true;
    }

    private static bool IsPlayableVisible(RadiclePerkDef def) => def.IsPlayable && !def.IsHidden;

    public RadiclePerkDef? ReadChain(string rootId)
    {
        if (!string.IsNullOrEmpty(rootId) && _cache.TryGetValue(rootId, out var hit)) return hit;
        var root = Resolve(rootId);
        if (root is null || _reader.Signature(root) != "PERK") return null;
        if (!ReferenceEquals(root, rootId) && _cache.TryGetValue(root, out var cached)) return cached;
        root = Head(root, out var headUnread);
        var ranks = new List<PerkRankInfo>();
        var chainIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (string? step = root; step is not null && seen.Add(step) && chainIds.Count < RecordPlayerStatusSource.MaxPerkRanks;)
        {
            chainIds.Add(step);
            var slot = PerkGridSlot.Read(_reader, step);
            var text = _reader.Text(step, DescriptionPath) ?? string.Empty;
            ranks.Add(new PerkRankInfo(text, 0, slot is { } at ? (at.Column, at.Amount) : null));
            step = Next(step);
        }
        var first = chainIds[0];
        var (isHidden, isPlayable) = (Flag(first, HiddenPath) ?? false, Flag(first, PlayablePath) ?? true);
        var firstSlot = ranks.Count > 0 ? ranks[0].RequiredAttribute : null;
        var def = new RadiclePerkDef(first, _reader.Name(first) ?? _reader.EditorId(first) ?? first,
            _reader.EditorId(first), firstSlot is { } attr ? attr.Column : (int?)null,
            ranks, PlayerPerks.Current.RankOf(first), isHidden, isPlayable)
        {
            HeadUnread = headUnread,
            SoundId = SoundOf(first),
        };
        if (headUnread && LevelOf(first) is not null) return def;
        _cache[root] = def;
        foreach (var step in chainIds) _cache[step] = def;
        return def;
    }

    public PerkRequirementSet RequirementsFor(RadiclePerkDef def, int rankIndex, int level, IReadOnlyList<int> attributes, Func<string, int> ownedRank)
    {
        var state = new RequirementState(def, rankIndex, level, attributes, ownedRank);
        var chainId = ChainIdAt(def, rankIndex);
        state.ChainId = chainId;
        if (chainId is not null && _reader.Conditions(chainId) is { } rows)
        {
            foreach (var row in rows)
            {
                ApplyRule(row, state);
            }
        }
        if (chainId is not null) ApplyLevelRequirement(chainId, state);
        state.RequiredAttribute ??= SlotAttribute(def, rankIndex);
        return new PerkRequirementSet(state.RequiredLevel, state.RequiredAttribute, state.RequiredPerk, state.Unmet);
    }

    private void ApplyRule(RecordCondition row, RequirementState state)
    {
        if (IsLevelRow(row))
        {
            ApplyLevelRule(row, state);
            return;
        }
        if (IsPerkRow(row))
        {
            ApplyPerkRule(row, state);
            return;
        }
        if (IsAttributeRow(row))
        {
            ApplyAttributeRule(row, state);
        }
    }

    private static bool IsLevelRow(RecordCondition row) => row.Row.Function == GetLevelFn && Comparison(row) is not null && IsGreaterOrEqual(row);

    private static bool IsPerkRow(RecordCondition row) => row.Row.Function == HasPerkFn && row.Param1 is not null;

    private bool IsAttributeRow(RecordCondition row) =>
        Array.IndexOf(SpecialFns, (ushort?)row.Row.Function) >= 0 && row.Param1 is not null && IsGreaterOrEqual(row) && AttributeColumn(row).HasValue;

    private static bool IsGreaterOrEqual(RecordCondition row) => row.Row.CompareOperator is ConditionCompare.GreaterThan or ConditionCompare.GreaterThanOrEqualTo;

    private int? AttributeColumn(RecordCondition row) => row.Param1 is { } special ? ColumnOf(RecordKey.Format(special)) : null;

    private static void ApplyLevelRule(RecordCondition row, RequirementState state) =>
        state.RequiredLevel = Math.Max(state.RequiredLevel, (int)Math.Round(Comparison(row) ?? 0));

    private void ApplyLevelRequirement(string chainId, RequirementState state)
    {
        state.RequiredLevel = Math.Max(state.RequiredLevel, LevelOf(chainId) ?? 0);
        if (state.Level < state.RequiredLevel)
            state.Unmet.Insert(0, new UnmetRequirement(UnmetKind.Level, state.RequiredLevel, state.Level, "Level"));
    }

    private void ApplyPerkRule(RecordCondition row, RequirementState state)
    {
        if (row.Param1 is not { } perk) return;
        var perkKey = RecordKey.Format(perk);
        if (string.Equals(perkKey, state.ChainId, StringComparison.OrdinalIgnoreCase))
        {
            ApplySelfPerkRule(state);
            return;
        }
        if (ResolvePerk(perkKey) is { } resolved)
        {
            ApplyResolvedPerkRule(resolved, state);
            return;
        }
        ApplyUnknownPerkRule(row, perkKey, state);
    }

    private void ApplySelfPerkRule(RequirementState state)
    {
        if (state.RankIndex <= 0) return;
        var have = state.OwnedRank(state.Def.Id);
        if (have < state.RankIndex)
            state.Unmet.Add(new UnmetRequirement(UnmetKind.Perk, state.RankIndex, have, state.Def.Name));
    }

    private void ApplyResolvedPerkRule((RadiclePerkDef Def, int RankIndex) resolved, RequirementState state)
    {
        state.RequiredPerk = resolved.Def.Id;
        var needed = Math.Max(1, resolved.RankIndex + 1);
        var have = state.OwnedRank(resolved.Def.Id);
        if (have < needed)
            state.Unmet.Add(new UnmetRequirement(UnmetKind.Perk, needed, have, resolved.Def.Name));
    }

    private void ApplyUnknownPerkRule(RecordCondition row, string perkKey, RequirementState state)
    {
        state.RequiredPerk = perkKey;
        var needed = Math.Max(1, (int)Math.Round(Comparison(row) ?? 1));
        var have = state.OwnedRank(perkKey);
        if (have < needed)
            state.Unmet.Add(new UnmetRequirement(UnmetKind.Perk, needed, have, NameOf(perkKey)));
    }

    private void ApplyAttributeRule(RecordCondition row, RequirementState state)
    {
        if (AttributeColumn(row) is not { } col) return;
        var amount = (int)Math.Round(Comparison(row) ?? 0);
        state.RequiredAttribute = (col, amount);
        var have = ColumnValue(state.Attributes, col);
        if (have < amount)
            state.Unmet.Add(new UnmetRequirement(UnmetKind.Attribute, amount, have, PlayerSpecialRows.Ids[col]));
    }

    private static int ColumnValue(IReadOnlyList<int> attributes, int col) => col < attributes.Count ? attributes[col] : 0;

    private static (int Column, int Amount)? SlotAttribute(RadiclePerkDef def, int rankIndex) =>
        def.Ranks.Count > rankIndex ? def.Ranks[rankIndex].RequiredAttribute : null;

    private sealed class RequirementState
    {
        public RadiclePerkDef Def { get; }
        public int RankIndex { get; }
        public int Level { get; }
        public IReadOnlyList<int> Attributes { get; }
        public Func<string, int> OwnedRank { get; }
        public string? ChainId { get; set; }
        public int RequiredLevel { get; set; }
        public (int Column, int Amount)? RequiredAttribute { get; set; }
        public string? RequiredPerk { get; set; }
        public List<UnmetRequirement> Unmet { get; } = new();

        public RequirementState(RadiclePerkDef def, int rankIndex, int level, IReadOnlyList<int> attributes, Func<string, int> ownedRank)
        {
            Def = def;
            RankIndex = rankIndex;
            Level = level;
            Attributes = attributes;
            OwnedRank = ownedRank;
        }
    }

    public string? ChainIdAt(RadiclePerkDef def, int rankIndex)
    {
        var step = def.Id;
        for (var i = 0; i < rankIndex && step is not null; i++) step = Next(step);
        return step;
    }

    private IReadOnlyList<string> ChainRoots(RadiclePerkDef def)
    {
        var roots = new List<string>();
        foreach (var id in _roots ?? [])
            if (ReadChain(id) is { } found && string.Equals(found.Id, def.Id, StringComparison.OrdinalIgnoreCase))
                roots.Add(id);
        return roots;
    }

    private int? LevelOf(string id) =>
        int.TryParse(_reader.Scalar(id, LevelPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var level) ? level : null;

    private string Head(string id, out bool unread)
    {
        var head = id;
        var missing = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? step = id;
        for (; step is not null && seen.Count < RecordPlayerStatusSource.MaxPerkRanks && seen.Add(step); step = Next(step))
        {
            var level = LevelOf(step);
            missing |= level is null;
            if ((level ?? int.MaxValue) < (LevelOf(head) ?? int.MaxValue)) head = step;
        }
        unread = step is not null && missing;
        return head;
    }

    public (RadiclePerkDef Def, int RankIndex)? ResolvePerk(string perkId)
    {
        if (string.IsNullOrEmpty(perkId)) return null;
        var def = ReadChain(perkId);
        if (def is null) return null;
        var step = def.Id;
        for (var i = 0; i < def.Ranks.Count && step is not null; i++, step = Next(step))
            if (string.Equals(step, perkId, StringComparison.OrdinalIgnoreCase))
                return (def, i);
        return null;
    }

    private string? Resolve(string id)
    {
        if (RecordKey.TryParse(id, out _, out _)) return _reader.Signature(id) == "PERK" ? id : null;
        return _reader.FindEditorId(id, "PERK");
    }

    private string? Next(string id) =>
        RecordKey.TryParse(_reader.Scalar(id, NextPerkPath), out var plugin, out var local) && local != 0
            ? RecordKey.Format(plugin, local) : null;

    private string? SoundOf(string id) =>
        RecordKey.TryParse(_reader.Scalar(id, SoundPath), out var plugin, out var local) && local != 0
            ? RecordKey.Format(plugin, local) : null;

    private bool? Flag(string id, string path) =>
        uint.TryParse(_reader.Scalar(id, path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value != 0 : null;

    private static float? Comparison(RecordCondition row)
    {
        var value = row.Row.ComparisonFloat;
        return float.IsFinite(value) ? value : null;
    }

    private int? ColumnOf(string specialKey)
    {
        var idx = Array.FindIndex(_specialKeys, known => string.Equals(known, specialKey, StringComparison.OrdinalIgnoreCase));
        return idx >= 0 ? idx : null;
    }

    private string NameOf(string perkKey) => _reader.Name(perkKey) ?? _reader.EditorId(perkKey) ?? perkKey;
}
