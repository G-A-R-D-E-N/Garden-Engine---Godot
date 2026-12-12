namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;
using FormKey = global::Radicle.Interop.FormKey;

public sealed class WorkshopBudget
{
    public WorkshopBudget(Func<string, double?>? globalValue = null, Func<string, double?>? triangleCostOf = null, double? limit = null)
    {
        GlobalValue = globalValue;
        TriangleCostOf = triangleCostOf;
        Limit = limit is { } value && double.IsFinite(value) && value > 0 ? value : null;
    }

    public Func<string, double?>? GlobalValue { get; }

    public Func<string, double?>? TriangleCostOf { get; }

    public double? Limit { get; }
}

public sealed class WorkshopCatalogOptions
{
    public WorkshopCatalogOptions(bool freeBuild = false, IRecipeFacts? facts = null, BuiltObjectLedger? built = null, WorkshopBudget? budget = null)
    {
        FreeBuild = freeBuild;
        Facts = facts;
        Built = built;
        Budget = budget;
    }

    public bool FreeBuild { get; }

    public IRecipeFacts? Facts { get; }

    public BuiltObjectLedger? Built { get; }

    public WorkshopBudget? Budget { get; }
}

public sealed partial class RecordWorkshopCatalog : IWorkshopCatalog
{
    public const string CategoryPrefix = "WorkshopRecipeFilter";
    public const string OtherCategory = "Other";
    public const int MaxBuildable = 999;

    public const string PowerRequiredPath = "WORK\\PowerRequired";
    public const string PowerGeneratedPath = "WORK\\PowerGenerated";

    public const string WorkshopMaxTrianglesEditorId = "WorkshopMaxTriangles";
    public const string WorkshopCurrentTrianglesEditorId = "WorkshopCurrentTriangles";
    public const string WorkshopMaxDrawsEditorId = "WorkshopMaxDraws";
    public const string WorkshopCurrentDrawsEditorId = "WorkshopCurrentDraws";
    public const string GlobalValuePath = "GLOB\\Value";

    public const string WorkObjectKeywordEditorId = "WorkshopWorkObject";

    private readonly HashSet<string> _oversized = new(StringComparer.Ordinal);
    private readonly IItemStock _stock;
    private readonly Dictionary<string, WorkshopItem> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _recipeByBase = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ushort? HasPerkFunction = RadicleConditionIds.Id("HasPerk");

    private readonly IRecipeFacts? _facts;
    private readonly IRecordReader _reader;
    private readonly BuiltObjectLedger? _built;
    private readonly Func<string, double?>? _globalValue;
    private readonly Func<string, double?>? _triangleCostOf;
    private readonly double? _amountLimitOverride;

    public RecordWorkshopCatalog(IRecordReader reader, IItemStock stock, IReadOnlyCollection<string> workbenchKeywordIds, WorkshopCatalogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(stock);
        ArgumentNullException.ThrowIfNull(workbenchKeywordIds);
        options ??= new WorkshopCatalogOptions();
        _reader = reader;
        _stock = stock;
        _facts = options.Facts;
        _built = options.Built ?? BuiltObjectLedger.Current;
        _globalValue = options.Budget?.GlobalValue;
        _triangleCostOf = options.Budget?.TriangleCostOf;
        FreeBuild = options.FreeBuild;
        _amountLimitOverride = options.Budget?.Limit;
        Roots = Build(reader, workbenchKeywordIds);
    }

    public RecordWorkshopCatalog(IRecordReader reader, IItemStock stock, IReadOnlyCollection<string> workbenchKeywordIds, bool freeBuild, IRecipeFacts? facts = null)
        : this(reader, stock, workbenchKeywordIds, new WorkshopCatalogOptions(freeBuild, facts))
    {
    }

    public IReadOnlyList<WorkshopNode> Roots { get; }

    public bool FreeBuild { get; }

    public double AmountSpent => UsedAmount;

    public double AmountLimit => _amountLimitOverride ?? BudgetGlobal(WorkshopMaxTrianglesEditorId) ?? 0.0;

    public double AmountOf(string itemId) => _triangleCostOf is null ? 0.0 : Clean(_triangleCostOf(itemId)) ?? 0.0;

    public double UsedAmount => BuiltCost();

    public bool BudgetFull => !FreeBuild && AmountLimit > 0 && UsedAmount >= AmountLimit;

    public double BuiltCost()
    {
        var ledger = _built ?? BuiltObjectLedger.Current;
        var total = 0.0;
        foreach (var built in ledger.All)
        {
            var key = _recipeByBase.TryGetValue(built.Base, out var recipe) ? recipe : built.Recipe;
            if (key is not null && _items.ContainsKey(key))
                total += AmountOf(key);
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

    public int BuildableCount(string itemId)
    {
        if (!_items.TryGetValue(itemId, out var item) || _oversized.Contains(itemId))
            return 0;
        if (_stock is ComponentPool pool) return pool.CountPlacements(item.Materials, MaxBuildable);
        var count = item.Materials.Where(material => material.Needed > 0)
            .Select(material => _stock.CountOf(material.Id) / material.Needed).DefaultIfEmpty(MaxBuildable).Min();
        return Math.Clamp(count, 0, MaxBuildable);
    }

    public WorkshopItemStatus StatusOf(string itemId) =>
        !_items.TryGetValue(itemId, out var item) ? WorkshopItemStatus.Available
        : item.Perks.Any(perk => !perk.Met) ? WorkshopItemStatus.PerkRequired
        : !FreeBuild && AmountLimit > 0 && UsedAmount + AmountOf(itemId) > AmountLimit ? WorkshopItemStatus.BudgetFull
        : !FreeBuild && (_oversized.Contains(itemId) || (_stock is ComponentPool pool ? !pool.CanConsume(item.Materials) : item.Materials.Any(material => _stock.CountOf(material.Id) < material.Needed))) ? WorkshopItemStatus.LackingMaterials
        : WorkshopItemStatus.Available;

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

    private IReadOnlyList<WorkshopNode> Build(IRecordReader reader, IReadOnlyCollection<string> workbenchKeywordIds)
    {
        var root = new Branch(string.Empty, string.Empty);
        foreach (var recipe in reader.Winners("COBJ"))
        {
            if (RecordRows.RecipeHeader(reader, recipe) is not ({ } bench, { } created)
                || !workbenchKeywordIds.Contains(bench, StringComparer.OrdinalIgnoreCase)
                || RecordRows.RecipeBody(reader, recipe) is not { } cobj)
                continue;
            if (Perks(reader, cobj) is not { } perks)
                continue;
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
                PowerRequired = power.Kind == PowerNodeKind.Consumer ? power.Demand : facts.PowerRequired,
                Produces = produced with { Power = power.Supply > 0 ? power.Supply : produced.Power },
                Bounds = reader.BoundsOf(created),
            };
            _items[recipe] = item;
            _recipeByBase.TryAdd(created, recipe);
            var path = cobj.Categories.Select(keyword => CategoryPath(reader.EditorId(keyword)))
                .OrderByDescending(candidate => candidate.Count).FirstOrDefault() ?? [OtherCategory];
            var branch = root;
            foreach (var part in path)
                branch = branch.Child(part);
            branch.Leaves.Add(WorkshopNode.Leaf(item));
        }
        return root.Children.Values.OrderBy(child => child.Name, StringComparer.Ordinal).Select(child => child.ToNode()).ToArray();
    }

    private IReadOnlyList<WorkshopPerk>? Perks(IRecordReader reader, RecipeRecord cobj)
    {
        if (RecipeConditionGate.Passes(cobj.Conditions, _facts))
            return [];
        if (_facts is null || RecipeConditionGate.Evaluate(cobj.Conditions, new PerksAssumed(_facts)) != CtdaVerdict.True)
            return null;
        return (cobj.Conditions ?? []).Where(c => c.Row.Function == HasPerkFunction && c.Param1 is not null)
            .Select(c => c.Param1!.Value).DistinctBy(RecordKey.Format)
            .Select(perk => new WorkshopPerk(reader.Name(RecordKey.Format(perk)) ?? reader.EditorId(RecordKey.Format(perk)) ?? RecordKey.Format(perk), 0, _facts.HasPerk(perk) == true)).ToArray();
    }

    private sealed class PerksAssumed(IRecipeFacts inner) : IRecipeFacts
    {
        public double? Level => inner.Level;

        public bool? HasPerk(FormKey perk) => true;

        public bool? HasKeyword(FormKey keyword) => inner.HasKeyword(keyword);

        public double? Global(FormKey global) => inner.Global(global);

        public int ItemCount(FormKey item) => inner.ItemCount(item);
    }

    internal static (bool RequiresWorker, int PowerRequired, WorkshopOutput Produces) FactsOf(IRecordReader reader, string created)
    {
        var powerRequired = Amount(reader.Scalar(created, PowerRequiredPath));
        var powerGenerated = Amount(reader.Scalar(created, PowerGeneratedPath));
        var editorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in reader.FormLinks(created, "KWDA"))
            if (reader.EditorId(link) is { } editorId) editorIds.Add(editorId);
        var requiresWorker = editorIds.Contains(WorkObjectKeywordEditorId);
        var produces = new WorkshopOutput(Power: powerGenerated);
        return (requiresWorker, powerRequired, produces);
    }

    private static int Amount(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Max(0, value) : 0;

    private static string Words(string part) => CamelBreak().Replace(part, " ");

    [GeneratedRegex(@"\d{2}")]
    private static partial Regex LevelBreak();

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")]
    private static partial Regex CamelBreak();

    private sealed class Branch(string path, string name)
    {
        public string Name { get; } = name;

        public Dictionary<string, Branch> Children { get; } = new(StringComparer.Ordinal);

        public List<WorkshopNode> Leaves { get; } = [];

        public Branch Child(string childName)
        {
            if (!Children.TryGetValue(childName, out var child))
                Children[childName] = child = new Branch(path + "/" + childName, childName);
            return child;
        }

        public WorkshopNode ToNode() => new(path, Name)
        {
            Children = Children.Values.OrderBy(child => child.Name, StringComparer.Ordinal).Select(child => child.ToNode())
                .Concat(Leaves.OrderBy(leaf => leaf.Name, StringComparer.Ordinal)).ToArray(),
        };
    }
}
}
