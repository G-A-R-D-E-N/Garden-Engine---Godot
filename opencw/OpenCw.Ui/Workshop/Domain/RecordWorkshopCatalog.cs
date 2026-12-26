namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;
using FormKey = global::Radicle.Interop.FormKey;

public sealed class WorkshopBudget
{
    public WorkshopBudget(Func<string, double?>? globalValue = null, Func<string, double?>? triangleCostOf = null, double? limit = null, Func<BuiltObject, bool>? inScope = null, Func<string, double?>? drawCostOf = null)
    {
        DrawCostOf = drawCostOf;
        InScope = inScope;
        GlobalValue = globalValue;
        TriangleCostOf = triangleCostOf;
        Limit = limit is { } value && double.IsFinite(value) && value > 0 ? value : null;
    }

    public Func<string, double?>? GlobalValue { get; }

    public Func<string, double?>? TriangleCostOf { get; }

    public Func<string, double?>? DrawCostOf { get; }

    public double? Limit { get; }

    public Func<BuiltObject, bool>? InScope { get; }
}

public sealed class WorkshopCatalogOptions
{
    public WorkshopCatalogOptions(bool freeBuild = false, IRecipeFacts? facts = null, BuiltObjectLedger? built = null, WorkshopBudget? budget = null, PlayerItems? stored = null, ISet<string>? tagged = null, Func<WorkshopPlace?>? place = null, Func<string?>? placeKey = null, IWorkshopFormListSource? formLists = null)
    {
        Place = place;
        PlaceKey = placeKey;
        Stored = stored;
        Tagged = tagged;
        FreeBuild = freeBuild;
        Facts = facts;
        Built = built;
        Budget = budget;
        FormLists = formLists;
    }

    public bool FreeBuild { get; }

    public IRecipeFacts? Facts { get; }

    public BuiltObjectLedger? Built { get; }

    public WorkshopBudget? Budget { get; }

    public PlayerItems? Stored { get; }

    public ISet<string>? Tagged { get; }

    public Func<WorkshopPlace?>? Place { get; }

    public Func<string?>? PlaceKey { get; }

    public IWorkshopFormListSource? FormLists { get; }
}

public sealed partial class RecordWorkshopCatalog : IWorkshopCatalog
{
    public const string CategoryPrefix = "WorkshopRecipeFilter";
    public const string OtherCategory = "Other";
    public const int MaxBuildable = 999;

    public const string WorkshopMaxTrianglesEditorId = "WorkshopMaxTriangles";
    public const string WorkshopCurrentTrianglesEditorId = "WorkshopCurrentTriangles";
    public const string WorkshopMaxDrawsEditorId = "WorkshopMaxDraws";
    public const string WorkshopCurrentDrawsEditorId = "WorkshopCurrentDraws";
    public const string GlobalValuePath = "GLOB\\Value";

    public const string WorkObjectKeywordEditorId = "WorkshopWorkObject";

    private readonly HashSet<string> _oversized = new(StringComparer.OrdinalIgnoreCase);
    private readonly IItemStock _stock;
    private readonly Dictionary<string, WorkshopItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _recipeByBase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _createdByRecipe = new(StringComparer.OrdinalIgnoreCase);
    private readonly PlayerItems? _storedObjects;
    private readonly ISet<string> _tagged;
    private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
    private readonly WorkshopNode[] _tree;
    private readonly Dictionary<string, IReadOnlyList<RecordCondition>> _placeBound = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<WorkshopPlace?>? _place;
    private readonly Func<string?>? _placeKey;
    private HashSet<string> _misplaced = new(StringComparer.OrdinalIgnoreCase);
    private (long Revision, string? Cell)? _placeStamp;
    private readonly Dictionary<string, int> _perkRanks = new(StringComparer.OrdinalIgnoreCase);

    private readonly IRecipeFacts? _facts;
    private readonly IRecordReader _reader;
    private readonly IWorkshopFormListSource? _formLists;
    private readonly BuiltObjectLedger? _built;
    private readonly Func<string, double?>? _globalValue;
    private readonly Func<string, double?>? _triangleCostOf;
    private readonly Func<string, double?>? _drawCostOf;
    private readonly double? _amountLimitOverride;
    private readonly Func<BuiltObject, bool>? _inScope;

    public RecordWorkshopCatalog(IRecordReader reader, IItemStock stock, IReadOnlyCollection<string> workbenchKeywordIds, WorkshopCatalogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(stock);
        ArgumentNullException.ThrowIfNull(workbenchKeywordIds);
        options ??= new WorkshopCatalogOptions();
        _reader = reader;
        _formLists = options.FormLists;
        _stock = stock;
        _facts = options.Facts;
        _place = options.Place ?? WorkshopPlaceSource.Provider;
        _placeKey = options.PlaceKey ?? WorkshopPlaceSource.Key;
        _storedObjects = options.Stored;
        _tagged = options.Tagged ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _built = options.Built ?? BuiltObjectLedger.Current;
        _globalValue = options.Budget?.GlobalValue;
        _triangleCostOf = options.Budget?.TriangleCostOf;
        _drawCostOf = options.Budget?.DrawCostOf;
        FreeBuild = options.FreeBuild;
        _amountLimitOverride = options.Budget?.Limit;
        _inScope = options.Budget?.InScope;
        _tree = Build(reader, workbenchKeywordIds);
    }

    public RecordWorkshopCatalog(IRecordReader reader, IItemStock stock, IReadOnlyCollection<string> workbenchKeywordIds, bool freeBuild, IRecipeFacts? facts = null)
        : this(reader, stock, workbenchKeywordIds, new WorkshopCatalogOptions(freeBuild, facts))
    {
    }

    public IReadOnlyList<WorkshopNode> Roots => _locked.Count == 0 && _placeBound.Count == 0 ? _tree : Listed(_tree, Misplaced());

    public bool FreeBuild { get; }

    public double AmountSpent => UsedAmount;

    public double AmountLimit => _amountLimitOverride ?? BudgetGlobal(WorkshopMaxTrianglesEditorId) ?? 0.0;

    public double AmountOf(string itemId) => _triangleCostOf is null ? 0.0 : Clean(_triangleCostOf(itemId)) ?? 0.0;

    public double UsedAmount => BuiltCost();

    public bool BudgetFull => !FreeBuild && (AmountLimit > 0 && UsedAmount >= AmountLimit || DrawFill(null) >= 1);

    public double DrawFill(string? itemId) =>
        _drawCostOf is null || BudgetGlobal(WorkshopMaxDrawsEditorId) is not { } limit || limit <= 0 ? 0.0
            : (Sum(DrawsOf) + (itemId is null ? 0.0 : DrawsOf(itemId))) / limit;

    private double DrawsOf(string itemId) => Clean(_drawCostOf!(itemId)) ?? 0.0;

    public IReadOnlyList<WorkshopMaterial>? RepairCost(string baseKey, double? multiplier) =>
        multiplier is { } factor && _recipeByBase.TryGetValue(baseKey, out var recipe)
            ? _items[recipe].Materials.Select(material => material with { Needed = Math.Max(1, (int)(material.Needed * factor)) }).ToArray()
            : null;

    public double BuiltCost() => Sum(AmountOf);

    private double Sum(Func<string, double> costOf)
    {
        var ledger = _built ?? BuiltObjectLedger.Current;
        var total = 0.0;
        foreach (var built in ledger.All)
        {
            if (_inScope?.Invoke(built) == false) continue;
            var key = _recipeByBase.TryGetValue(built.Base, out var recipe) ? recipe : built.Recipe;
            if (key is not null && _items.ContainsKey(key))
                total += costOf(key);
        }
        return total;
    }

    private double? BudgetGlobal(string editorId)
    {
        if (_globalValue is not null) return Clean(_globalValue(editorId));
        var global = _reader.FindEditorId(editorId, "GLOB");
        if (global is null) return null;
        return double.TryParse(_reader.Scalar(global, GlobalValuePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? Math.Max(0.0, value) : null;
    }

    private static double? Clean(double? value) => value is { } number && double.IsFinite(number) ? Math.Max(0.0, number) : null;

    public int AvailableCount(string materialId) => _stock.CountOf(materialId);

    public bool IsTagged(string materialId) => _tagged.Contains(materialId);

    public void SetTagged(string materialId, bool tagged)
    {
        if (tagged) _tagged.Add(materialId);
        else _tagged.Remove(materialId);
    }

    public bool Places(string baseKey, bool built) =>
        _recipeByBase.TryGetValue(baseKey, out var recipe)
        && (FreeBuild || (AmountLimit <= 0 || UsedAmount + (built ? 0.0 : AmountOf(recipe)) <= AmountLimit) && DrawFill(built ? null : recipe) <= 1);

    // Invariant: a place verdict holds until the ledger or the player's cell changes, and a partial read is never kept.
    private HashSet<string> Misplaced()
    {
        if (_placeBound.Count == 0) return _misplaced;
        var stamp = ((_built ?? BuiltObjectLedger.Current).Revision, _placeKey?.Invoke());
        if (_placeStamp == stamp) return _misplaced;
        var failures = _reader.FailureCount;
        var place = _place?.Invoke();
        var world = WorkshopPlaceConditions.At(_reader, place, _facts);
        var misplaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (recipe, conditions) in _placeBound)
        {
            var met = RecipeConditionGate.Passes(conditions, _facts, world);
            if (!met && !RecipePerkRequirements.PassesWithoutPerks(conditions, _facts, world)) misplaced.Add(recipe);
            else _items[recipe] = _items[recipe] with { Perks = met ? [] : RecipePerkRequirements.Extract(_reader, conditions, _facts, _perkRanks, world) };
        }
        _misplaced = misplaced;
        _placeStamp = place is { Cell: not null, Built: not null } && _reader.FailureCount == failures ? stamp : null;
        return _misplaced;
    }

    private WorkshopNode[] Listed(IReadOnlyList<WorkshopNode> nodes, HashSet<string> misplaced) =>
        nodes.Select(node => node.Item is { } item
                ? (!_locked.Contains(item.Id) && !misplaced.Contains(item.Id)) || StoredCount(item.Id) > 0 ? node with { Item = _items[item.Id] } : null
                : Listed(node.Children, misplaced) is { Length: > 0 } children ? node with { Children = children } : null)
            .OfType<WorkshopNode>().ToArray();

    public int StoredCount(string itemId) =>
        _storedObjects is not null && _createdByRecipe.TryGetValue(itemId, out var created) ? _storedObjects.CountOf(created) : 0;

    public Action? TakeStored(string itemId)
    {
        if (StoredCount(itemId) == 0) return null;
        var created = _createdByRecipe[itemId];
        _storedObjects!.Remove(created, 1);
        return () => _storedObjects.Add(created, 1);
    }

    public int BuildableCount(string itemId) => Math.Min(StoredCount(itemId) + AffordableCount(itemId), MaxBuildable);

    private int AffordableCount(string itemId)
    {
        var misplaced = Misplaced();
        if (!_items.TryGetValue(itemId, out var item) || _oversized.Contains(itemId) || _locked.Contains(itemId) || misplaced.Contains(itemId)
            || (StoredCount(itemId) > 0 && item.Perks.Any(perk => !perk.Met)))
            return 0;
        if (_stock is ComponentPool pool) return pool.CountPlacements(item.Materials, MaxBuildable);
        var count = item.Materials.Where(material => material.Needed > 0)
            .Select(material => _stock.CountOf(material.Id) / material.Needed).DefaultIfEmpty(MaxBuildable).Min();
        return Math.Clamp(count, 0, MaxBuildable);
    }

    public WorkshopItemStatus StatusOf(string itemId)
    {
        var misplaced = Misplaced();
        return !_items.TryGetValue(itemId, out var item) ? WorkshopItemStatus.Available
            : StoredCount(itemId) == 0 && item.Perks.Any(perk => !perk.Met) ? WorkshopItemStatus.PerkRequired
            : !FreeBuild && (AmountLimit > 0 && UsedAmount + AmountOf(itemId) > AmountLimit || DrawFill(itemId) > 1) ? WorkshopItemStatus.BudgetFull
            : StoredCount(itemId) > 0 ? WorkshopItemStatus.Available
            : _locked.Contains(itemId) || misplaced.Contains(itemId) || (!FreeBuild && (_oversized.Contains(itemId) || (_stock is ComponentPool pool ? !pool.CanConsume(item.Materials) : item.Materials.Any(material => _stock.CountOf(material.Id) < material.Needed)))) ? WorkshopItemStatus.LackingMaterials
            : WorkshopItemStatus.Available;
    }

    public static IReadOnlyList<string> CategoryPath(string? keywordEditorId)
    {
        if (string.IsNullOrWhiteSpace(keywordEditorId))
            return [OtherCategory];
        var name = keywordEditorId.StartsWith(CategoryPrefix, StringComparison.Ordinal)
            ? keywordEditorId[CategoryPrefix.Length..]
            : keywordEditorId;
        var parts = LevelBreak().Split(name).Where(part => part.Length > 0).Select(Words).ToArray();
        return parts.Length == 0 ? [OtherCategory] : parts;
    }

    private WorkshopNode[] Build(IRecordReader reader, IReadOnlyCollection<string> workbenchKeywordIds)
    {
        var menuTree = WorkshopMenuTree.Build(reader, _formLists);
        var root = new Branch(string.Empty, string.Empty);
        var hidden = new List<(string Recipe, string Created, RecipeRecord Cobj)>();
        foreach (var recipe in reader.Winners("COBJ"))
        {
            if (RecordRows.RecipeHeader(reader, recipe) is not ({ } bench, { } created)
                || !workbenchKeywordIds.Contains(bench, StringComparer.OrdinalIgnoreCase)
                || RecordRows.RecipeBody(reader, recipe) is not { } cobj)
                continue;
            if (Perks(reader, cobj) is { } perks)
                AddRecipe(root, menuTree, recipe, created, cobj, perks);
            else
                hidden.Add((recipe, created, cobj));
        }
        foreach (var (recipe, created, cobj) in hidden)
        {
            if (_recipeByBase.ContainsKey(created))
                continue;
            _locked.Add(recipe);
            AddRecipe(root, menuTree, recipe, created, cobj, []);
        }
        return root.Children.Values
            .OrderBy(child => child.Order)
            .ThenBy(child => child.Name, StringComparer.Ordinal)
            .Select(child => child.ToNode())
            .ToArray();
    }

    private void AddRecipe(Branch root, WorkshopMenuTree menuTree, string recipe, string created, RecipeRecord cobj, IReadOnlyList<WorkshopPerk> perks)
    {
        var reader = _reader;
        var materials = ScrapYield.FromParts(reader, cobj.Components, out var oversized);
        if (oversized) _oversized.Add(recipe);
        var power = WorkshopPowerFacts.Of(reader, created);
        var facts = FactsOf(reader, created);
        var produced = SettlementResourceFacts.Of(reader, created).Produces;
        var item = new WorkshopItem(recipe, reader.Name(created) ?? reader.EditorId(created) ?? reader.EditorId(recipe) ?? recipe)
        {
            Description = cobj.Description,
            Materials = materials,
            Perks = perks,
            RequiresWorker = facts.RequiresWorker,
            PowerRequired = power.Demand,
            PowerDemandUnknown = power is { Kind: PowerNodeKind.Consumer, Demand: 0 },
            Produces = produced with { Power = power.Supply > 0 ? power.Supply : produced.Power },
            Bounds = reader.BoundsOf(created),
        };
        _items[recipe] = item;
        if (WorkshopPlaceConditions.Reads(cobj.Conditions)) _placeBound[recipe] = cobj.Conditions!;
        _recipeByBase.TryAdd(created, recipe);
        _createdByRecipe[recipe] = created;
        var (path, order) = ResolveCategoryPath(reader, menuTree, cobj.Categories);
        var branch = root;
        foreach (var part in path)
            branch = branch.Child(part, order);
        branch.Leaves.Add(WorkshopNode.Leaf(item));
    }

    private static (IReadOnlyList<string> Path, int Order) ResolveCategoryPath(
        IRecordReader reader,
        WorkshopMenuTree menuTree,
        IReadOnlyList<string> categories)
    {
        IReadOnlyList<string>? bestTreePath = null;
        var bestTreeOrder = int.MaxValue;
        foreach (var keyword in categories)
        {
            if (menuTree.TryResolve(keyword, reader.EditorId(keyword), out var resolved, out var order)
                && (bestTreePath is null || resolved.Count > bestTreePath.Count || (resolved.Count == bestTreePath.Count && order < bestTreeOrder)))
            {
                bestTreePath = resolved;
                bestTreeOrder = order;
            }
        }
        if (bestTreePath is not null)
            return (bestTreePath, bestTreeOrder);

        var fallback = categories
            .Select(keyword => WorkshopMenuTree.ResolveStandaloneCategory(reader, keyword))
            .OrderByDescending(candidate => candidate.Count)
            .FirstOrDefault() ?? [OtherCategory];
        return (fallback, int.MaxValue);
    }

    private IReadOnlyList<WorkshopPerk>? Perks(IRecordReader reader, RecipeRecord cobj)
    {
        var anywhere = WorkshopPlaceConditions.Assumed(_facts);
        if (RecipeConditionGate.Passes(cobj.Conditions, _facts, anywhere))
            return [];
        if (!RecipePerkRequirements.PassesWithoutPerks(cobj.Conditions, _facts, anywhere))
            return null;
        return RecipePerkRequirements.Extract(reader, cobj.Conditions, _facts, _perkRanks, anywhere);
    }

    internal static (bool RequiresWorker, int PowerRequired, WorkshopOutput Produces) FactsOf(IRecordReader reader, string created)
    {
        var power = WorkshopPowerFacts.Of(reader, created);
        var editorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in reader.FormLinks(created, "KWDA"))
            if (reader.EditorId(link) is { } editorId) editorIds.Add(editorId);
        var requiresWorker = editorIds.Contains(WorkObjectKeywordEditorId);
        return (requiresWorker, power.Demand, new WorkshopOutput(Power: power.Supply));
    }

    private static string Words(string part) => CamelBreak().Replace(part, " ");

    [GeneratedRegex(@"\d{2}")]
    private static partial Regex LevelBreak();

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex CamelBreak();

    private sealed class Branch(string path, string name, int order = int.MaxValue)
    {
        public string Name { get; } = name;

        public int Order { get; private set; } = order;

        public Dictionary<string, Branch> Children { get; } = new(StringComparer.Ordinal);

        public List<WorkshopNode> Leaves { get; } = [];

        public Branch Child(string childName, int childOrder = int.MaxValue)
        {
            if (!Children.TryGetValue(childName, out var child))
                Children[childName] = child = new Branch(path + "/" + childName, childName, childOrder);
            else if (childOrder < child.Order)
                child.Order = childOrder;
            return child;
        }

        public WorkshopNode ToNode() => new(path, Name)
        {
            Children = Children.Values
                .OrderBy(child => child.Order)
                .ThenBy(child => child.Name, StringComparer.Ordinal)
                .Select(child => child.ToNode())
                .Concat(Leaves.OrderBy(leaf => leaf.Name, StringComparer.Ordinal))
                .ToArray(),
        };
    }
}
}
