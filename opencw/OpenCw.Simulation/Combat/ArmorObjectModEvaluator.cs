using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;

namespace OpenCommonwealth.Services.Combat;

public sealed record ArmorInstanceState(
    double Rating,
    double Weight,
    double Value,
    double Health,
    DamageResistanceProfile Resistances)
{
    public IReadOnlyList<string> Enchantments { get; init; } = [];
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<string> MaterialSwaps { get; init; } = [];
    public IReadOnlyList<(string ActorValue, double Amount)> ActorValues { get; init; } = [];
    public string? BlockBashImpactData { get; init; }
    public string? BlockBashMaterial { get; init; }
    public int? AddonIndex { get; init; }
    public float? ColorRemappingIndex { get; init; }
}

public static class ArmorObjectModEvaluator
{
    private const string ArmorHealthPath = "ARMO\\Health";
    private const string ArmorWeightPath = "ARMO\\Weight";
    private const string ArmorValuePath = "ARMO\\Value";
    private const string ArmorRatingPath = "ARMO\\ArmorRating";
    private const string ArmorIndexPath = "ARMO\\BaseAddonIndex";
    private const string ArmorColorRemapPath = "ARMO\\WorldModelColorRemappingIndex";

    public static ArmorInstanceState Evaluate(
        IRecordReader reader,
        string armorKey,
        IEnumerable<string>? modKeys = null,
        IReadOnlyDictionary<string, int>? ranks = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var baseResist = DamageResistanceRecords.OfArmor(reader, armorKey);
        var baseRating = Number(reader, armorKey, ArmorRatingPath) ?? baseResist.Ballistic;
        var baseWeight = Number(reader, armorKey, ArmorWeightPath) ?? 0;
        var baseValue = Number(reader, armorKey, ArmorValuePath) ?? 0;
        var baseHealth = Number(reader, armorKey, ArmorHealthPath) ?? 0;
        var baseIndex = int.TryParse(reader.Scalar(armorKey, ArmorIndexPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) ? idx : (int?)null;
        var baseColor = float.TryParse(reader.Scalar(armorKey, ArmorColorRemapPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var color) && float.IsFinite(color) ? color : (float?)null;
        var baseState = new ArmorInstanceState(baseRating, baseWeight, baseValue, baseHealth, baseResist)
        {
            Keywords = reader.KeywordsOf(armorKey).ToArray(),
            AddonIndex = baseIndex,
            ColorRemappingIndex = baseColor,
        };
        if (modKeys is null) return baseState;

        var ordered = ObjectModMath.SortByPriority(modKeys, mod => DamageResistanceRecords.ReadOmodPriority(reader, mod));
        var rows = new List<RankedOmodRow>();
        foreach (var mod in ordered)
        {
            if (string.IsNullOrWhiteSpace(mod) || reader.Signature(mod) != "OMOD") continue;
            if (!DamageResistanceRecords.ModTargets(reader, mod, ObjectModMath.ArmorFormType)) continue;
            var rank = ranks is not null && ranks.TryGetValue(mod, out var r) && r > 0 ? r : 1;
            foreach (var row in reader.OmodProperties(mod) ?? [])
                rows.Add(new RankedOmodRow(row, rank));
        }
        return Apply(baseState, rows, key => WeaponDamageChannels.TypeOf(reader, key));
    }

    public static ArmorInstanceState Apply(
        ArmorInstanceState basis,
        IEnumerable<OmodPropertyEntry> rows,
        Func<string, DamageType?>? resolveDamageType = null,
        int rank = 1) =>
        Apply(basis, rows.Select(row => new RankedOmodRow(row, rank)), resolveDamageType);

    public static ArmorInstanceState Apply(
        ArmorInstanceState basis,
        IEnumerable<RankedOmodRow> rows,
        Func<string, DamageType?>? resolveDamageType = null)
    {
        var current = basis;
        var baseAv = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var avs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var avOrder = new List<string>();
        foreach (var (av, amount) in basis.ActorValues)
        {
            if (!avs.ContainsKey(av)) avOrder.Add(av);
            baseAv[av] = baseAv.GetValueOrDefault(av) + amount;
            avs[av] = avs.GetValueOrDefault(av) + amount;
        }

        foreach (var entry in rows)
        {
            var row = entry.Row;
            var rank = entry.Rank;
            if (row.Property == ArmorProperty.Rating)
            {
                var nextRating = ObjectModMath.ApplyNumeric(current.Rating, basis.Rating, row, rank);
                var nextBallistic = ObjectModMath.ApplyNumeric(current.Resistances.Ballistic, basis.Resistances.Ballistic, row, rank);
                current = current with { Rating = nextRating, Resistances = current.Resistances with { Ballistic = nextBallistic } };
            }
            else if (row.Property == ArmorProperty.Weight)
            {
                current = current with { Weight = ObjectModMath.ApplyNumeric(current.Weight, basis.Weight, row, rank) };
            }
            else if (row.Property == ArmorProperty.Value)
            {
                current = current with { Value = ObjectModMath.ApplyNumeric(current.Value, basis.Value, row, rank) };
            }
            else if (row.Property == ArmorProperty.Health)
            {
                current = current with { Health = ObjectModMath.ApplyNumeric(current.Health, basis.Health, row, rank) };
            }
            else if (row.Property == ArmorProperty.AddonIndex)
            {
                var next = ObjectModMath.ApplyNumeric(current.AddonIndex ?? 0, basis.AddonIndex ?? 0, row, rank);
                current = current with { AddonIndex = (int)Math.Round(next, MidpointRounding.AwayFromZero) };
            }
            else if (row.Property == ArmorProperty.ColorRemappingIndex)
            {
                var next = ObjectModMath.ApplyNumeric(current.ColorRemappingIndex ?? 0, basis.ColorRemappingIndex ?? 0, row, rank);
                current = current with { ColorRemappingIndex = double.IsFinite(next) ? (float)next : current.ColorRemappingIndex };
            }
            else if (row.Property == ArmorProperty.Enchantments)
            {
                current = current with { Enchantments = ObjectModMath.ApplyFormList(current.Enchantments, row) };
            }
            else if (row.Property == ArmorProperty.Keywords)
            {
                current = current with { Keywords = ObjectModMath.ApplyFormList(current.Keywords, row) };
            }
            else if (row.Property == ArmorProperty.MaterialSwaps)
            {
                current = current with { MaterialSwaps = ObjectModMath.ApplyFormList(current.MaterialSwaps, row) };
            }
            else if (row.Property == ArmorProperty.BlockBashImpactData && row.FunctionType == 0 && row.Form is { } impact)
            {
                current = current with { BlockBashImpactData = impact.ToString() };
            }
            else if (row.Property == ArmorProperty.BlockBashMaterial && row.FunctionType == 0 && row.Form is { } material)
            {
                current = current with { BlockBashMaterial = material.ToString() };
            }
            else if (row.Property == ArmorProperty.ActorValues && row.Form is { } actorValue)
            {
                var key = actorValue.ToString();
                if (!avs.ContainsKey(key)) avOrder.Add(key);
                avs[key] = ObjectModMath.ApplySignedNumeric(avs.GetValueOrDefault(key), baseAv.GetValueOrDefault(key), row, rank);
            }
            else if (row.Property == ArmorProperty.DamageTypeValues && row.Value1Form is { } dmgt && resolveDamageType is not null)
            {
                var type = resolveDamageType(dmgt.ToString());
                current = current with { Resistances = AdjustResist(current.Resistances, basis.Resistances, type, row, rank) };
            }
        }

        if (avOrder.Count > 0)
        {
            var merged = new List<(string, double)>(avOrder.Count);
            foreach (var key in avOrder)
                merged.Add((key, avs[key]));
            current = current with { ActorValues = merged };
        }
        return current;
    }

    private static DamageResistanceProfile AdjustResist(
        DamageResistanceProfile current,
        DamageResistanceProfile basis,
        DamageType? type,
        OmodPropertyEntry row,
        int rank)
    {
        if (type == DamageType.Ballistic) return current with { Ballistic = ObjectModMath.ApplyNumeric(current.Ballistic, basis.Ballistic, row, rank) };
        if (type == DamageType.Energy) return current with { Energy = ObjectModMath.ApplyNumeric(current.Energy, basis.Energy, row, rank) };
        if (type == DamageType.Radiation) return current with { Radiation = ObjectModMath.ApplyNumeric(current.Radiation, basis.Radiation, row, rank) };
        if (type == DamageType.Poison) return current with { Poison = ObjectModMath.ApplyNumeric(current.Poison, basis.Poison, row, rank) };
        if (type == DamageType.Fire) return current with { Fire = ObjectModMath.ApplyNumeric(current.Fire, basis.Fire, row, rank) };
        if (type == DamageType.Frost) return current with { Frost = ObjectModMath.ApplyNumeric(current.Frost, basis.Frost, row, rank) };
        if (type == DamageType.Electric) return current with { Electric = ObjectModMath.ApplyNumeric(current.Electric, basis.Electric, row, rank) };
        return current;
    }

    private static double? Number(IRecordReader reader, string id, string path) =>
        double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;
}
