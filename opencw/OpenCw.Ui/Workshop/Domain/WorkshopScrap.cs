namespace OpenCommonwealth.Services.Ui.Workshop
{


public static class WorkshopObjectFacts
{
    public static CommandTarget? Of(string objectId, bool workObjectKeyword, bool bed, bool allowAssignment = true, bool workshopItem = false, SettlerJob job = SettlerJob.Other, double workRating = 0) =>
        workObjectKeyword || bed || workshopItem ? new CommandTarget(objectId, allowAssignment, workObjectKeyword, bed, job, workRating) : null;
}
}

namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using OpenCommonwealth.Services.Ui.Trade;

public static class WorkshopScrapRelease
{
    public static void Release(string objectId, bool built, Action removeTarget) =>
        Release(objectId, built, removeTarget, BuiltObjectLedger.Current, ContainerLedger.Current, SettlerAssignments.Current, WorkshopPowerGrid.Current);

    public static void Release(string objectId, bool built, Action removeTarget, BuiltObjectLedger builtObjects, ContainerLedger containers, SettlerAssignments settlers) =>
        Release(objectId, built, removeTarget, builtObjects, containers, settlers, WorkshopPowerGrid.Current);

    public static bool TryRelease(string objectId, bool built, Action removeTarget, BuiltObjectLedger builtObjects, ContainerLedger containers, SettlerAssignments settlers, WorkshopPowerGrid power)
    {
        removeTarget();
        settlers.ObjectGone(objectId);
        power.ObjectGone(objectId);
        if (built) builtObjects.Remove(objectId);
        // A scrapped drop keeps its saved row, so its token is never issued again; the spawner skips taken rows.
        else containers.MarkTaken(objectId);
        return true;
    }

    public static void Release(string objectId, bool built, Action removeTarget, BuiltObjectLedger builtObjects, ContainerLedger containers, SettlerAssignments settlers, WorkshopPowerGrid power)
    {
        TryRelease(objectId, built, removeTarget, builtObjects, containers, settlers, power);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;

public sealed class WorkshopScrapRules
{
    private readonly IRecordReader _reader;
    private readonly IReadOnlyCollection<string> _workbenchKeywordIds;
    private Dictionary<string, WorkshopMaterial[]>? _recipes;
    private readonly Dictionary<string, WorkshopMaterial[]?> _parts = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, bool, bool>? _places;
    private readonly Func<string, double?> _global;
    private readonly Func<double>? _countMultiplier;
    private readonly Func<string, double, double>? _scrapScalar;
    private const string ScrapScalarPath = "CMPO\\ModScrapScalar";

    public WorkshopScrapRules(IRecordReader reader, IReadOnlyCollection<string> workbenchKeywordIds, Func<string, bool, bool>? places = null, Func<string, double?>? global = null,
        Func<double>? countMultiplier = null, Func<string, double, double>? scrapScalar = null)
    {
        _places = places;
        _global = global ?? (id => GlobalVariables.Current.Get(id) ?? GlobalValues.Value(reader, id));
        _countMultiplier = countMultiplier;
        _scrapScalar = scrapScalar;
        _reader = reader;
        _workbenchKeywordIds = workbenchKeywordIds;
    }

    public IReadOnlyList<WorkshopMaterial>? PartsOf(string baseKey)
    {
        if (_parts.TryGetValue(baseKey, out var cached)) return cached;
        if (!EnsureRecipes()) return null;
        var beforeRead = _reader.FailureCount;
        var resolved = ResolveParts(baseKey);
        if (_reader.FailureCount != beforeRead) return null;
        return CacheParts(baseKey, resolved);
    }

    private bool EnsureRecipes()
    {
        if (_recipes is not null) return true;
        var beforeRead = _reader.FailureCount;
        var recipes = Index();
        if (_reader.FailureCount != beforeRead) return false;
        _recipes = recipes;
        return true;
    }

    private WorkshopMaterial[]? ResolveParts(string baseKey) =>
        _recipes!.TryGetValue(baseKey, out var recipe) ? recipe : ScrapYield.Of(_reader, baseKey)?.ToArray();

    private IReadOnlyList<WorkshopMaterial>? CacheParts(string baseKey, WorkshopMaterial[]? parts) =>
        _parts[baseKey] = parts is { Length: > 0 } ? parts : null;

    public WorkshopTarget? TargetFor(string targetId, string baseKey, bool blocked = false, bool built = false)
    {
        var power = WorkshopPowerFacts.Of(_reader, baseKey);
        var registered = WorkshopPowerGrid.Current.HasNode(targetId);
        var parts = YieldFor(baseKey, power, registered);
        if (parts is null || Scaled(baseKey, parts) is not { } yields) return null;
        var drop = DroppedItemStates.Current.Placed.FirstOrDefault(placed => placed.Token == targetId);
        var count = Math.Max(1, drop?.Count ?? 1);
        var payable = yields.All(part => (long)part.Needed * count <= int.MaxValue);
        var target = BuildTarget(targetId, baseKey, blocked, built, power, registered, payable && parts.Count > 0) with
        {
            Yield = payable ? yields.Select(part => part with { Needed = part.Needed * count }).ToArray() : [],
        };
        return drop is null ? target : target with { Storable = false };
    }

    private IReadOnlyList<WorkshopMaterial>? Scaled(string baseKey, IReadOnlyList<WorkshopMaterial> parts)
    {
        var beforeRead = _reader.FailureCount;
        if (_reader.Signature(baseKey) == "MISC") return parts;
        var multiplier = _countMultiplier?.Invoke() ?? 1.0;
        if (!double.IsFinite(multiplier) || multiplier < 0) return null;
        var scaled = new List<WorkshopMaterial>(parts.Count);
        foreach (var part in parts)
        {
            var needed = Math.Floor(part.Needed * multiplier);
            if (RecordRows.Link(_reader, part.Id, ScrapScalarPath) is { } scalar)
            {
                if (_global(scalar) is not { } value) return null;
                var effectiveScalar = _scrapScalar is not null ? _scrapScalar(part.Id, value) : value;
                if (!double.IsFinite(effectiveScalar)) return null;
                needed = Math.Floor(needed * effectiveScalar);
            }
            var clamped = (int)Math.Clamp(needed, 0, int.MaxValue);
            if (clamped > 0) scaled.Add(part with { Needed = clamped });
        }
        return beforeRead == _reader.FailureCount ? scaled : null;
    }

    private WorkshopTarget BuildTarget(string targetId, string baseKey, bool blocked, bool built,
        PowerNodeFacts power, bool registered, bool hasParts)
    {
        var wireable = registered && power.Connectable;
        return new WorkshopTarget(targetId, DisplayName(baseKey))
        {
            Selectable = hasParts,
            Storable = hasParts && !blocked && _places?.Invoke(baseKey, built) != false,
            Scrappable = hasParts,
            ScrapBlocked = blocked,
            PowerConnectable = wireable,
            Powered = wireable && WorkshopPowerGrid.Current.IsPowered(targetId),
        };
    }

    private string DisplayName(string baseKey) =>
        _reader.Name(baseKey) ?? _reader.EditorId(baseKey) ?? baseKey;

    private IReadOnlyList<WorkshopMaterial>? YieldFor(string baseKey, PowerNodeFacts power, bool registered)
    {
        if (PartsOf(baseKey) is { } parts) return parts;
        if (!registered) return null;
        return power.Kind == PowerNodeKind.None ? null : [];
    }

    public static bool HoldsItems(PlayerItems? held, bool built, Func<IReadOnlyList<InventoryStack>?> seed)
    {
        if (held is not null) return held.Entries.Any(entry => entry.Count > 0);
        return !built && (seed() is not { } stacks || stacks.Any(stack => stack.Count > 0));
    }

    public static bool MoveContents(PlayerItems source, PlayerItems destination)
    {
        var totals = source.Entries.GroupBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => (Id: group.Key, Count: group.Sum(entry => (long)entry.Count))).ToArray();
        if (totals.Any(total => !destination.CanAdd(total.Id, ItemState.Plain, total.Count))) return false;
        foreach (var total in totals) source.MoveTo(destination, total.Id, (int)total.Count);
        return true;
    }

    private Dictionary<string, WorkshopMaterial[]> Index()
    {
        var index = new Dictionary<string, WorkshopMaterial[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var recipe in _reader.Winners("COBJ").OrderBy(id => id, StringComparer.Ordinal))
            AddRecipe(index, recipe);
        return index;
    }

    private void AddRecipe(Dictionary<string, WorkshopMaterial[]> index, string recipe)
    {
        if (RecipeKey(recipe) is not { } key || index.ContainsKey(key)) return;
        if (RecipeParts(recipe) is not { } parts) return;
        index[key] = parts;
    }

    private string? RecipeKey(string recipe)
    {
        if (RecordRows.RecipeHeader(_reader, recipe) is not ({ } bench, { } key)) return null;
        return _workbenchKeywordIds.Contains(bench, StringComparer.OrdinalIgnoreCase) ? key : null;
    }

    private WorkshopMaterial[]? RecipeParts(string recipe)
    {
        if (RecordRows.RecipeBody(_reader, recipe) is not { } cobj) return null;
        var parts = ScrapYield.FromParts(_reader, cobj.Components.Where(part => part.Count > 0), out var oversized);
        return parts.Length == 0 ? null : oversized ? [] : parts;
    }
}
}
