using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Interaction;

public sealed record FloraProduce(string Ingredient, string? Sound = null, string? ActivateText = null)
{
    public const string BaseType = "Flora";
    public const string Group = "flora";

    public static bool IsPlant(string? baseType, IEnumerable<string> groups) => baseType == BaseType || groups.Contains(Group);

    public static FloraProduce? Read(IRecordReader reader, string baseKey)
    {
        var signature = reader.Signature(baseKey);
        if (signature is not ("FLOR" or "TREE")) return null;
        if (reader.FormLinks(baseKey, "PFIG").FirstOrDefault() is not { } ingredient || reader.Signature(ingredient) is null) return null;
        var text = signature == "FLOR" ? ActivationTexts.Clean(reader.Text(baseKey, "FLOR\\ActivateText")) : null;
        return new(ingredient, reader.FormLinks(baseKey, "SNAM").FirstOrDefault(), text);
    }
}

public sealed class HarvestedPlants
{
    public const string SectionName = "flora.harvested.json";

    public static HarvestedPlants Current { get; } = new();

    private readonly Dictionary<string, string> _cells = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty => _cells.Count == 0;

    public bool Has(string refKey) => _cells.ContainsKey(refKey);

    public void Mark(string refKey, string cellKey) => _cells[refKey] = cellKey;

    public bool Unmark(string refKey) => _cells.Remove(refKey);

    public void Regrow(string cellKey, Predicate<string>? keeps = null)
    {
        foreach (var refKey in _cells.Where(row => string.Equals(row.Value, cellKey, StringComparison.OrdinalIgnoreCase) && keeps?.Invoke(row.Key) != true).Select(row => row.Key).ToArray())
            _cells.Remove(refKey);
    }

    public void Clear() => _cells.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections() =>
        IsEmpty
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]> { [SectionName] = JsonSerializer.SerializeToUtf8Bytes(_cells) };

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        Dictionary<string, string> rows = [];
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try { rows = JsonSerializer.Deserialize<Dictionary<string, string>>(payload) ?? []; }
            catch (JsonException ex) { throw new FormatException("harvested plant state is malformed: " + ex.Message, ex); }
        }
        if (rows.Any(row => string.IsNullOrWhiteSpace(row.Key) || row.Value is null))
            throw new FormatException("harvested plant row is malformed");
        _cells.Clear();
        foreach (var (refKey, cellKey) in rows) _cells[refKey] = cellKey;
    }
}

public sealed class FloraHarvestHandler(
    HarvestedPlants harvested,
    PlayerItems items,
    Func<ActivationTarget, FloraProduce?> produceOf,
    Func<ActivationTarget, string, IReadOnlyList<InventoryStack>> roll,
    Func<ActivationTarget, bool> ownerAllows,
    CrimeLedger? crimes = null) : IActivationHandler
{
    public Func<ActivationTarget, string>? CellOf { get; init; }

    public Action<ActivationTarget, FloraProduce, IReadOnlyList<InventoryStack>>? Harvested { get; init; }

    public Func<ActivationTarget, double, double>? ScaleHarvestCount { get; init; }

    public static IReadOnlyList<InventoryStack> Roll(
        IRecordReader reader, uint playerLevel, ILeveledSpawnService? leveled, Func<double>? gameHours, string ingredient, string refKey) =>
        new RadicleContainerRecords(reader, playerLevel, null, leveled, gameHours).Expand([new InventoryStack(ingredient, 1)], refKey);

    public bool HandlesTarget(ActivationTarget target) =>
        FloraProduce.IsPlant(target.BaseType, target.Groups) && produceOf(target) is not null;

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        if (harvested.Has(target.RefKey)) return new(ActivationStatus.Handled, "already harvested");
        if (produceOf(target) is not { } produce) return new(ActivationStatus.Unhandled);
        var rolled = roll(target, produce.Ingredient);
        var stacks = ScaleHarvestCount is { } scale
            ? rolled.Select(s => s.Count > 0
                ? s with { Count = Math.Max(1, (int)Math.Round(scale(target, s.Count), MidpointRounding.AwayFromZero)) }
                : s).ToArray()
            : rolled;
        var stolen = target.Owner is { Length: > 0 } && !target.OwnerNoCrime && !ownerAllows(target);
        foreach (var stack in stacks)
        {
            items.Add(stack.Id, stack.Count);
            if (stolen) CrimeReactions.Raise(crimes?.Report(CrimeKind.Theft, target.Owner!, stack.Id, stack.Count, target.RefKey, witnessed: false));
        }
        harvested.Mark(target.RefKey, CellOf?.Invoke(target) ?? "");
        Harvested?.Invoke(target, produce, stacks);
        return new(ActivationStatus.Handled, $"harvested {stacks.Sum(stack => stack.Count)}");
    }
}
