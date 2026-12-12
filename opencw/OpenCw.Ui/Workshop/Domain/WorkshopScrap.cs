namespace OpenCommonwealth.Services.Ui.Workshop
{


public static class WorkshopObjectFacts
{
    public static CommandTarget? Of(string objectId, bool workObjectKeyword, bool bed, bool allowAssignment = true, bool workshopItem = false) =>
        workObjectKeyword || bed || workshopItem ? new CommandTarget(objectId, allowAssignment, workObjectKeyword, bed) : null;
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
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;

public sealed class WorkshopScrapRules
{
    private readonly IRecordReader _reader;
    private readonly IReadOnlyCollection<string> _workbenchKeywordIds;
    private Dictionary<string, WorkshopMaterial[]>? _recipes;
    private readonly Dictionary<string, WorkshopMaterial[]?> _parts = new(StringComparer.OrdinalIgnoreCase);

    public WorkshopScrapRules(IRecordReader reader, IReadOnlyCollection<string> workbenchKeywordIds)
    {
        _reader = reader;
        _workbenchKeywordIds = workbenchKeywordIds;
    }

    public IReadOnlyList<WorkshopMaterial>? PartsOf(string baseKey)
    {
        if (_parts.TryGetValue(baseKey, out var cached)) return cached;
        if (!EnsureRecipes()) return null;
        return CacheParts(baseKey, ResolveParts(baseKey));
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

    public WorkshopTarget? TargetFor(string targetId, string baseKey, bool blocked = false)
    {
        var power = WorkshopPowerFacts.Of(_reader, baseKey);
        var registered = WorkshopPowerGrid.Current.HasNode(targetId);
        var parts = YieldFor(baseKey, power, registered);
        if (parts is null) return null;
        return BuildTarget(targetId, baseKey, blocked, power, registered, parts);
    }

    private WorkshopTarget BuildTarget(string targetId, string baseKey, bool blocked,
        PowerNodeFacts power, bool registered, IReadOnlyList<WorkshopMaterial> parts)
    {
        var wireable = registered && power.Connectable;
        return new WorkshopTarget(targetId, DisplayName(baseKey))
        {
            Selectable = parts.Count > 0,
            Storable = parts.Count > 0 && !blocked,
            Scrappable = parts.Count > 0,
            ScrapBlocked = blocked,
            Yield = parts,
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
