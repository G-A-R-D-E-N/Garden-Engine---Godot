using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

public sealed record RecordBenchOptions
{
    public IRecipeFacts? Facts { get; init; }
    public int? BenchType { get; init; }
    public string? PieceKeyword { get; init; }
    public ObjectModRules? Rules { get; init; }
    public IReadOnlyList<PlayerItems>? Stash { get; init; }
    public ScrapRules? Scrap { get; init; }
}

public sealed class RecordBenchRecipes : IWorkbenchRecipes, IWorkbenchRename, IWorkbenchScrap, IWorkbenchConditionStamp, IWorkbenchCardRetry
{
    public const string TargetId = "bench";
    public const string ModSignature = "OMOD";
    public const string UnreadableText = "Item records could not be read.";
    public const string NoRoomText = "No room for the result.";
    public const string LackingText = "Not enough materials.";
    public const string NothingToCraftText = "Nothing you can craft here.";
    public const string ModText = "Needs an item to modify.";
    public const string NotApplicableText = "This mod does not fit that item.";
    public const string ConditionsNotMetText = "Requirements not met.";
    public const string AttachSlot = "Attach mods";
    public const string AttachPrefix = "attach:";
    public const string EmptyNameText = "Name is empty.";
    public const string LongNameText = "Name is too long.";
    public const string BadNameText = "Name has invalid characters.";
    public const int MaxCustomNameLength = 30;
    public const string EquippedText = "Unequip it first.";
    public const string CannotScrapText = "This item cannot be scrapped.";
    public const string ScrapQuestionText = "Scrap item?";
    private const string CannotScrapSetting = "sCannotScrap";
    private const string ScrapQuestionSetting = "sScrapItem";
    public const string ItemTargetPrefix = "item:";
    public const string DetachSlot = "Remove mods";
    public const string DetachPrefix = "detach:";
    public const string RepairSlot = "slot:repair";
    public const string RepairPrefix = "repair:";
    internal const string LooseModPath = RecordItems.LooseModPath;
    private const string LegendaryAttachPoint = "ap_Legendary";
    // Constraint: OMOD record header flag bit 4 is the engine's legendary mod mark.
    private const uint LegendaryModFlag = 1u << 4;

    private static readonly Dictionary<string, string> ItemFormTypes = new(StringComparer.Ordinal)
    {
        ["WEAP"] = ItemRecordTypes.FormType("WEAP"),
        ["ARMO"] = ItemRecordTypes.FormType("ARMO"),
    };

    private readonly IRecordReader _reader;
    private readonly PlayerItems _items;
    private readonly ComponentPool _pool;
    private readonly IRecipeFacts? _facts;
    private readonly ScrapRules? _scrap;
    private readonly ObjectModRules _rules;
    private readonly DefaultItemMods _defaultMods;
    private readonly string? _modSignature;
    private readonly string? _pieceKeyword;
    private readonly Dictionary<string, bool> _pieceOk = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Recipe> _recipes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _attachPoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _modSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>?> _itemKeywords = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _targetKeywords = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _looseToMod = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _perkRanks = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Category> _categories = [];
    private Recipe[] _conditioned = [];
    private readonly Dictionary<PowerArmorPartId, IReadOnlyList<WorkshopMaterial>?> _repairCosts = new();
    private PowerArmorStationService? _station;
    private PowerArmorFrame? _worn;
    private int _stamp;
    private bool _cardReadFailed;

    public RecordBenchRecipes(IRecordReader reader, PlayerItems items, IReadOnlyCollection<string> benchKeywords, string title, IRecipeFacts? facts = null, int? benchType = null, string? pieceKeyword = null)
        : this(reader, items, benchKeywords, title, new RecordBenchOptions { Facts = facts, BenchType = benchType, PieceKeyword = pieceKeyword })
    {
    }

    public RecordBenchRecipes(IRecordReader reader, PlayerItems items, IReadOnlyCollection<string> benchKeywords, string title, RecordBenchOptions? options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(benchKeywords);
        options ??= new RecordBenchOptions();
        _reader = reader;
        _items = items;
        _pool = new ComponentPool(reader, items, options.Stash);
        _facts = options.Facts;
        _scrap = options.Scrap;
        _rules = options.Rules ?? ObjectModRules.Current;
        _defaultMods = new DefaultItemMods(_rules);
        _modSignature = BenchKinds.ItemSignature(options.BenchType);
        _pieceKeyword = options.PieceKeyword;
        Title = title;
        Build(benchKeywords);
    }

    public string Title { get; }

    public string ApplyVerb => "Craft";

    public string Stamp => _stamp.ToString();

    bool IWorkbenchCardRetry.CardReadFailed => _cardReadFailed;

    string IWorkbenchConditionStamp.ConditionStamp => _conditioned.Length == 0
        ? string.Empty
        : string.Concat(_conditioned.Select(ConditionState));

    // Invariant: an assumed item answer must not hide a change in any other row.
    private string ConditionState(Recipe recipe)
    {
        if (!recipe.IsMod || !RecipeConditionGate.ReadsItem(recipe.Conditions)) return Met(recipe, null) ? "1" : "0";
        return string.Concat(recipe.Conditions!.Where(row => !RecipeConditionGate.ReadsItem([row]))
            .Select(row => RecipeConditionGate.Passes([row], _facts) ? '1' : '0'))
            + string.Concat(recipe.Conditions!.Select(row => row.Global is { } global && RecipeConditionGate.ReadsItem([row]) ? ";" + _facts?.Global(global) : ""));
    }

    public IReadOnlyList<WorkbenchTarget> Targets
    {
        get
        {
            var targets = new List<WorkbenchTarget>();
            if (_modSignature is null || _recipes.Values.Any(r => !r.IsMod) || DamagedParts().Any()) targets.Add(new WorkbenchTarget(TargetId, Title));
            var anyMod = _recipes.Values.Any(r => r.IsMod);
            foreach (var entry in _items.Entries.Where(e => (anyMod || ListsScrapTargets || e.State.Mods.Count > 0 || HasLooseMod(e)) && IsModTarget(e.Id)))
                targets.Add(new WorkbenchTarget(TargetOf(entry), ItemName(entry)) { LegendaryDescription = LegendaryDescriptionOf(entry) });
            return targets;
        }
    }

    public event Action<IReadOnlyList<string>>? Crafted;

    public string? LastCreatedItem { get; private set; }

    public event Action<string, string>? Modded;

    public event Action<string, string>? ModCrafted;

    public event Action<int>? Rewarded;

    public int RecipeCount => _recipes.Count;

    public int HiddenCount { get; private set; }

    public string? Notice => _recipes.Count == 0 && HiddenCount > 0 && !DamagedParts().Any() && !HasScrapTargets ? NothingToCraftText : null;

    public bool HasScrapTargets => ListsScrapTargets && Targets.Count > 0;

    private bool ListsScrapTargets => _scrap is not null && _modSignature is not null;

    public IReadOnlyList<WorkshopMaterial>? Scrap(string itemId) => ScrapYield.Of(_reader, itemId);

    public IReadOnlyList<WorkbenchSlot> SlotsOf(string targetId)
    {
        var slots = CategoriesOf(targetId).Select(c => new WorkbenchSlot(c.Name, c.Name)).ToList();
        if (targetId == TargetId && DamagedParts().Any()) slots.Add(new WorkbenchSlot(RepairSlot, "Repair"));
        if (ItemAt(targetId) is { } item)
        {
            if (LooseModsFor(item).Count > 0) slots.Add(new WorkbenchSlot(AttachSlot, AttachSlot));
            if (item.State.Mods.Count > 0) slots.Add(new WorkbenchSlot(DetachSlot, DetachSlot));
        }
        return slots.ToArray();
    }

    public IReadOnlyList<WorkbenchOption> OptionsOf(string targetId, string slotId)
    {
        if (slotId == DetachSlot) return (ItemAt(targetId)?.State.Mods ?? []).Select(mod => new WorkbenchOption(DetachPrefix + mod, ModName(mod))).ToArray();
        if (slotId == RepairSlot) return DamagedParts().Select(part => new WorkbenchOption(RepairPrefix + part, part + " repair")).ToArray();
        if (slotId == AttachSlot)
            return ItemAt(targetId) is { } attachItem
                ? LooseModsFor(attachItem).Select(pair => new WorkbenchOption(AttachPrefix + pair.Key, ModName(pair.Value)) { Description = _reader.Name(pair.Key) ?? pair.Key }).ToArray()
                : [];
        var chosen = ItemAt(targetId);
        return CategoriesOf(targetId).FirstOrDefault(c => c.Name == slotId) is { } category
            ? category.Recipes.Select(r => new WorkbenchOption(r.Id, r.Name) { Description = r.Description, Perks = RecipePerkRequirements.Extract(_reader, r.Conditions, _facts, _perkRanks, RowsFor(r, chosen)) }).ToArray()
            : [];
    }

    public WorkbenchOptionState StateOf(string targetId, string slotId, string optionId)
    {
        if (TryDetach(optionId, out var detachMod))
            return ItemAt(targetId) is { } held && held.State.Has(detachMod) ? WorkbenchOptionState.Available : WorkbenchOptionState.Unavailable;
        if (TryAttach(optionId, out var looseId)) return LooseState(targetId, looseId);
        if (TryRepair(optionId, out var part))
            return !DamagedParts().Contains(part) || RepairCost(part) is not { } cost ? WorkbenchOptionState.Unavailable
                : _pool.CanConsume(cost) ? WorkbenchOptionState.Available : WorkbenchOptionState.LackingMaterials;
        if (!_recipes.TryGetValue(optionId, out var recipe) || (recipe.IsMod && !Applies(targetId, recipe))) return WorkbenchOptionState.Unavailable;
        if (OwnedLooseMod(recipe) is not null) return WorkbenchOptionState.Available;
        var target = recipe.IsMod ? ItemAt(targetId) : null;
        if (!Met(recipe, target))
            return MetWithoutPerks(recipe, target) ? WorkbenchOptionState.PerkRequired : WorkbenchOptionState.Unavailable;
        return !_pool.CanConsume(recipe.Materials) ? WorkbenchOptionState.LackingMaterials : WorkbenchOptionState.Available;
    }

    private WorkbenchOptionState LooseState(string targetId, string looseId)
    {
        if (ItemAt(targetId) is not { } item || !LooseModsFor(item).TryGetValue(looseId, out var mod)) return WorkbenchOptionState.Unavailable;
        return _pool.CountDirect(looseId) > 0 && FormTypeOf(mod) == ItemFormTypes.GetValueOrDefault(_reader.Signature(item.Id) ?? string.Empty)
            ? WorkbenchOptionState.Available : WorkbenchOptionState.Unavailable;
    }

    public IReadOnlyList<WorkshopMaterial> Requirements(string targetId, string slotId, string optionId) =>
        TryRepair(optionId, out var part) ? RepairCost(part) ?? [] : TryDetach(optionId, out _) || TryAttach(optionId, out _) ? [] : _recipes.TryGetValue(optionId, out var recipe) ? (OwnedLooseMod(recipe) is not null ? [] : recipe.Materials) : [];

    public int AvailableCount(string materialId) => _pool.CountOf(materialId);

    public IReadOnlyList<CardEntry> CardEntriesOf(string targetId, string slotId = "", string optionId = "")
    {
        var before = _reader.FailureCount;
        IReadOnlyList<CardEntry> entries = [];
        if (ItemAt(targetId) is { } item)
        {
            var preview = PreviewMods(item, optionId);
            if (_reader.FailureCount == before)
                entries = BenchItemCard.ForItem(_reader, item.Id, item.State.Mods, preview);
        }
        else if (targetId == TargetId && optionId.Length > 0 && _recipes.TryGetValue(optionId, out var recipe) && !recipe.IsMod)
        {
            var created = CreatedMods(recipe.Created);
            if (_reader.FailureCount == before)
                entries = BenchItemCard.ForItem(_reader, recipe.Created, created);
        }
        if (_reader.FailureCount != before)
        {
            _cardReadFailed = true;
            return [];
        }
        _cardReadFailed = false;
        return entries;
    }

    private IReadOnlyList<string> CreatedMods(string itemId)
    {
        var state = _items.NewState(itemId);
        return state.Mods.Count > 0 ? state.Mods : _defaultMods.For(_reader, itemId).Mods;
    }

    private IReadOnlyList<string>? PreviewMods(ItemEntry item, string optionId)
    {
        if (optionId.Length == 0)
            return null;
        if (TryDetach(optionId, out var detachMod))
            return item.State.Has(detachMod) ? item.State.Without(detachMod).Mods : null;
        if (TryAttach(optionId, out var looseId))
            return LooseModsFor(item).TryGetValue(looseId, out var looseMod) ? ReplacedMods(item.State, AttachPointOf(looseMod), looseMod) : null;
        if (_recipes.TryGetValue(optionId, out var recipe) && recipe.IsMod)
            return ReplacedMods(item.State, recipe.Attach, recipe.Created);
        return null;
    }

    private IReadOnlyList<string> ReplacedMods(ItemState state, string? point, string added) =>
        ModsAt(state, point).Aggregate(state, (s, m) => s.Without(m)).With(added).Mods;

    public ActionResult Craft(string targetId, string slotId, string optionId) =>
        _items.Reporting(() => CraftOption(targetId, optionId));

    private ActionResult CraftOption(string targetId, string optionId)
    {
        if (TryDetach(optionId, out var detachMod)) return Detach(targetId, detachMod);
        if (TryAttach(optionId, out var looseId)) return AttachLoose(targetId, looseId);
        if (TryRepair(optionId, out var part)) return RepairPart(part);
        if (!_recipes.TryGetValue(optionId, out var recipe)) return new ActionResult(false);
        var item = recipe.IsMod ? ItemAt(targetId) : null;
        var beforeLoose = _reader.FailureCount;
        var ownedLoose = OwnedLooseMod(recipe);
        if (_reader.FailureCount != beforeLoose) return new ActionResult(false, UnreadableText);
        if (ownedLoose is null && !Met(recipe, item)) return new ActionResult(false, ConditionsNotMetText);
        var result = recipe.IsMod
            ? ApplyModRecipe(targetId, item, recipe, ownedLoose)
            : ConsumeRecipe(recipe);
        if (!result.Ok) return result;
        FinishCraft(recipe, item, awardXp: ownedLoose is null);
        return result;
    }

    private string? OwnedLooseMod(Recipe recipe) =>
        recipe.IsMod && LooseReturn(recipe.Created) is { } loose && _pool.CountDirect(loose) > 0 ? loose : null;

    private ActionResult ApplyModRecipe(string targetId, ItemEntry? item, Recipe recipe, string? ownedLoose)
    {
        if (item is null) return new ActionResult(false, ModText);
        var beforeRead = _reader.FailureCount;
        if (!Applies(targetId, recipe)) return new ActionResult(false, NotApplicableText);
        if (ownedLoose is null && recipe.Materials.Any(m => string.Equals(m.Id, item.Id, StringComparison.OrdinalIgnoreCase))) return new ActionResult(false, NotApplicableText);
        var replaced = ModsAt(item.State, recipe.Attach);
        var modded = replaced.Aggregate(item.State, (s, m) => s.Without(m)).With(recipe.Created);
        var returns = replaced.Select(LooseReturn).OfType<string>().Select(id => (id, 1)).ToArray();
        if (_reader.FailureCount != beforeRead) return new ActionResult(false, UnreadableText);
        if (ownedLoose is not null)
        {
            var restore = _pool.Checkpoint();
            if (!_pool.TakeDirect(ownedLoose, null, 1)) return new ActionResult(false, LackingText);
            return TransformAfterTake(item, modded, returns, restore);
        }
        return Transform(item, modded, recipe.Materials, returns);
    }

    private ActionResult ConsumeRecipe(Recipe recipe) =>
        _pool.Consume(recipe.Materials, [(recipe.Created, recipe.CreatedCount)])
            ? new ActionResult(true)
            : new ActionResult(false, _pool.CanConsume(recipe.Materials) ? NoRoomText : LackingText);

    private void FinishCraft(Recipe recipe, ItemEntry? item, bool awardXp = true)
    {
        _stamp++;
        LastCreatedItem = recipe.IsMod ? null : recipe.Created;
        Crafted?.Invoke(awardXp ? recipe.Materials.Select(m => m.Id).ToArray() : []);
        if (item is not null)
        {
            Modded?.Invoke(item.Id, recipe.Created);
            if (awardXp) ModCrafted?.Invoke(item.Id, recipe.Created);
        }
        if (awardXp && CraftingXp.For(_reader, recipe.IsMod ? CraftingXp.Mod : CraftingXp.Cooking, recipe.Materials) is > 0 and var xp) Rewarded?.Invoke(xp);
    }

    public bool CanRepair => DamagedParts().Any();

    public void OfferRepair(PowerArmorFrame worn)
    {
        ArgumentNullException.ThrowIfNull(worn);
        _station = new PowerArmorStationService(_reader, _items);
        _worn = worn;
    }

    private IEnumerable<PowerArmorPartId> DamagedParts() =>
        _worn is { } worn && _station is { } station && station.IsStation(worn.StationKey)
            ? Enum.GetValues<PowerArmorPartId>().Where(part => worn.ConditionOf(part) < PowerArmorParts.FullCondition)
            : [];

    private IReadOnlyList<WorkshopMaterial>? RepairCost(PowerArmorPartId part)
    {
        if (_repairCosts.TryGetValue(part, out var cached)) return cached;
        if (_station is null || _worn is null) return null;
        var before = _reader.FailureCount;
        var oversized = false;
        var cost = _station.RepairRecipeFor(_worn, part) is { } recipe ? ScrapYield.FromParts(_reader, recipe.Components, out oversized) : null;
        if (before != _reader.FailureCount) return null;
        return _repairCosts[part] = oversized ? null : cost;
    }

    private ActionResult RepairPart(PowerArmorPartId part)
    {
        if (!DamagedParts().Contains(part) || RepairCost(part) is not { } cost) return new ActionResult(false, NotApplicableText);
        if (_station!.Repair(_worn!, part, _ => _pool.Consume(cost, [])) != PowerArmorStationRefusal.None) return new ActionResult(false, LackingText);
        _stamp++;
        return new ActionResult(true);
    }

    public bool CanScrap(string targetId) => _scrap is not null && ItemAt(targetId) is not null;

    public ScrapPreview PreviewScrap(string targetId)
    {
        if (_scrap is null || ItemAt(targetId) is not { } item) return ScrapPreview.Refused(ModText);
        if (item.Count <= 1 && _scrap.Equipped(item.Id, item.State)) return ScrapPreview.Refused(EquippedText);
        var cannot = GmstSettings.Text(_reader, CannotScrapSetting) is { Length: > 0 } text ? text : CannotScrapText;
        var unscrappable = ItemScrap.Unscrappable(_reader, item.Id, item.State.Mods);
        if (unscrappable == true) return ScrapPreview.Refused(cannot);
        if (unscrappable is null || _scrap.CountMultiplier() is not { } multiplier
            || ItemScrap.Yield(_reader, item.Id, item.State.Mods, multiplier, _scrap.Global, _scrap.ScrapScalar) is not { } yield)
            return ScrapPreview.Refused(UnreadableText);
        return yield.Count == 0
            ? ScrapPreview.Refused(cannot)
            : new ScrapPreview(yield, string.Empty) { Question = GmstSettings.Text(_reader, ScrapQuestionSetting) is { Length: > 0 } question ? question : ScrapQuestionText };
    }

    public ActionResult ScrapItem(string targetId) => _items.Reporting(() => ScrapTarget(targetId));

    private ActionResult ScrapTarget(string targetId)
    {
        var preview = PreviewScrap(targetId);
        if (preview.Refusal.Length > 0) return new ActionResult(false, preview.Refusal);
        if (ItemAt(targetId) is not { } item) return new ActionResult(false, ModText);
        if (preview.Yield.Any(part => !_items.CanAdd(part.Id, _items.NewState(part.Id), part.Needed))) return new ActionResult(false, NoRoomText);
        if (!_items.Remove(item.Id, item.State, 1)) return new ActionResult(false, NotApplicableText);
        _items.BeforeAdd?.Invoke(item.Id, _items.CountOf(item.Id));
        foreach (var part in preview.Yield) _items.Add(part.Id, _items.NewState(part.Id), part.Needed);
        Character.PlayerStats.Current.Add(Character.PlayerStats.ItemsScrapped);
        _stamp++;
        return new ActionResult(true);
    }

    private static bool TryRepair(string optionId, out PowerArmorPartId part)
    {
        part = default;
        return optionId.StartsWith(RepairPrefix, StringComparison.Ordinal) && Enum.TryParse(optionId[RepairPrefix.Length..], out part);
    }

    private string[] ModsAt(ItemState state, string? point) =>
        point is null ? [] : state.Mods.Where(m => string.Equals(AttachPointOf(m), point, StringComparison.OrdinalIgnoreCase)).ToArray();

    private string? LooseReturn(string mod) =>
        RecordRows.Format(_reader.Scalar(mod, LooseModPath)) is { } loose && _reader.Signature(loose) is not null ? loose : null;

    private ActionResult Transform(ItemEntry item, ItemState modded, IReadOnlyList<WorkshopMaterial> materials, IReadOnlyList<(string Item, int Count)> returns)
    {
        var restore = _pool.Checkpoint();
        if (!_pool.Consume(materials, returns))
            return new ActionResult(false, _pool.CanConsume(materials) ? NoRoomText : LackingText);
        if (!item.State.Equals(modded) && !_items.CanAdd(item.Id, modded, 1))
        {
            restore();
            return new ActionResult(false, NoRoomText);
        }
        if (_items.Transform(item.Id, item.State, modded)) return new ActionResult(true);
        restore();
        return new ActionResult(false, NotApplicableText);
    }

    private ActionResult AttachLoose(string targetId, string looseId)
    {
        if (ItemAt(targetId) is not { } item) return new ActionResult(false, ModText);
        var beforeRead = _reader.FailureCount;
        if (!LooseModsFor(item).TryGetValue(looseId, out var mod))
            return _reader.FailureCount != beforeRead ? new ActionResult(false, UnreadableText) : new ActionResult(false, NotApplicableText);
        if (item.State.Has(mod) || FormTypeOf(mod) != ItemFormTypes.GetValueOrDefault(_reader.Signature(item.Id) ?? string.Empty))
            return _reader.FailureCount != beforeRead ? new ActionResult(false, UnreadableText) : new ActionResult(false, NotApplicableText);
        var point = AttachPointOf(mod);
        var replaced = ModsAt(item.State, point);
        var modded = replaced.Aggregate(item.State, (s, m) => s.Without(m)).With(mod);
        var returns = replaced.Select(LooseReturn).OfType<string>().Select(id => (id, 1)).ToArray();
        if (_reader.FailureCount != beforeRead) return new ActionResult(false, UnreadableText);
        var restore = _pool.Checkpoint();
        if (!_pool.TakeDirect(looseId, null, 1)) return new ActionResult(false, LackingText);
        var result = TransformAfterTake(item, modded, returns, restore);
        if (!result.Ok) return result;
        _stamp++;
        LastCreatedItem = null;
        Crafted?.Invoke([]);
        Modded?.Invoke(item.Id, mod);
        return new ActionResult(true);
    }

    private ActionResult TransformAfterTake(ItemEntry item, ItemState modded, IReadOnlyList<(string Item, int Count)> returns, Action restore)
    {
        var combined = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, count) in returns)
        {
            if (count <= 0) continue;
            combined[id] = combined.GetValueOrDefault(id) + count;
        }
        foreach (var (id, total) in combined)
        {
            if (total > int.MaxValue || !_items.CanAdd(id, _items.NewState(id), total))
            {
                restore();
                return new ActionResult(false, NoRoomText);
            }
        }
        foreach (var (id, total) in combined) _items.Add(id, _items.NewState(id), (int)total);
        if (!item.State.Equals(modded) && !_items.CanAdd(item.Id, modded, 1))
        {
            restore();
            return new ActionResult(false, NoRoomText);
        }
        if (_items.Transform(item.Id, item.State, modded)) return new ActionResult(true);
        restore();
        return new ActionResult(false, NotApplicableText);
    }

    private bool HasLooseMod(ItemEntry item)
    {
        EnsureLooseIndex();
        foreach (var (loose, mod) in _looseToMod)
        {
            if (_pool.CountDirect(loose) <= 0 || item.State.Has(mod)) continue;
            var point = AttachPointOf(mod);
            if (point is not null && !Reachable(item, point)) continue;
            if (_rules.MatchTargetKeywords && !TargetKeywordsFit(item, mod)) continue;
            return true;
        }
        return false;
    }

    private Dictionary<string, string> LooseModsFor(ItemEntry item)
    {
        EnsureLooseIndex();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (loose, mod) in _looseToMod)
        {
            if (_pool.CountDirect(loose) <= 0 || item.State.Has(mod)) continue;
            var point = AttachPointOf(mod);
            if (point is not null && !Reachable(item, point)) continue;
            if (_rules.MatchTargetKeywords && !TargetKeywordsFit(item, mod)) continue;
            result[loose] = mod;
        }
        return result;
    }

    private void EnsureLooseIndex()
    {
        if (_looseIndexBuilt) return;
        _looseIndexBuilt = true;
        var before = _reader.FailureCount;
        foreach (var mod in _reader.Winners(ModSignature))
        {
            if (LooseReturn(mod) is { } loose) _looseToMod.TryAdd(loose, mod);
        }
        if (_reader.FailureCount != before) _looseToMod.Clear();
    }

    private bool _looseIndexBuilt;

    private string? FormTypeOf(string mod) => _reader.Scalar(mod, "OMOD\\FormType");

    private static bool TryAttach(string optionId, out string looseId)
    {
        var isAttach = optionId.StartsWith(AttachPrefix, StringComparison.Ordinal);
        looseId = isAttach ? optionId[AttachPrefix.Length..] : string.Empty;
        return isAttach;
    }

    public int MaxNameLength => MaxCustomNameLength;

    public bool CanRename(string targetId) => ItemAt(targetId) is not null;

    public string CurrentName(string targetId) => ItemAt(targetId) is { } entry ? DisplayName(entry) : string.Empty;

    public string? Validate(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return EmptyNameText;
        if (trimmed.Length > MaxCustomNameLength) return LongNameText;
        foreach (var ch in trimmed)
            if (char.IsControl(ch)) return BadNameText;
        return null;
    }

    public ActionResult Rename(string targetId, string name)
    {
        if (ItemAt(targetId) is not { } item) return new ActionResult(false, ModText);
        if (Validate(name) is { } invalid) return new ActionResult(false, invalid);
        var trimmed = name.Trim();
        if (string.Equals(item.State.CustomName, trimmed, StringComparison.Ordinal)) return new ActionResult(true);
        var renamed = item.State.WithCustomName(trimmed);
        if (!_items.Transform(item.Id, item.State, renamed)) return new ActionResult(false, NotApplicableText);
        _stamp++;
        return new ActionResult(true);
    }

    private string DisplayName(ItemEntry entry) => entry.State.CustomName ?? (_reader.Name(entry.Id) ?? _reader.EditorId(entry.Id) ?? entry.Id);

    private ActionResult Detach(string targetId, string mod)
    {
        if (ItemAt(targetId) is not { } item) return new ActionResult(false, ModText);
        if (!item.State.Has(mod)) return new ActionResult(false, NotApplicableText);
        var beforeRead = _reader.FailureCount;
        var loose = LooseReturn(mod);
        if (_reader.FailureCount != beforeRead) return new ActionResult(false, UnreadableText);
        var result = Transform(item, item.State.Without(mod), [], loose is null ? [] : [(loose, 1)]);
        if (!result.Ok) return result;
        _stamp++;
        Modded?.Invoke(item.Id, mod);
        return new ActionResult(true);
    }

    private static bool TryDetach(string optionId, out string mod)
    {
        var isDetach = optionId.StartsWith(DetachPrefix, StringComparison.Ordinal);
        mod = isDetach ? optionId[DetachPrefix.Length..] : string.Empty;
        return isDetach;
    }

    private string ModName(string mod) => _reader.Name(mod) ?? _reader.EditorId(mod) ?? mod;

    private IEnumerable<Category> CategoriesOf(string targetId)
    {
        if (targetId == TargetId) return _categories.Select(c => c with { Recipes = c.Recipes.Where(r => !r.IsMod).ToArray() }).Where(c => c.Recipes.Count > 0);
        if (ItemAt(targetId) is not { } item) return [];
        return _categories.Select(c => c with { Recipes = c.Recipes.Where(r => r.IsMod && Applies(targetId, r) && ListedFor(r, item)).ToArray() }).Where(c => c.Recipes.Count > 0);
    }

    private bool ListedFor(Recipe recipe, ItemEntry item) =>
        !RecipeConditionGate.ReadsItem(recipe.Conditions) || Met(recipe, item) || MetWithoutPerks(recipe, item);

    private bool Met(Recipe recipe, ItemEntry? item) =>
        RecipeConditionGate.Passes(recipe.Conditions, _facts, RowsFor(recipe, item));

    private bool MetWithoutPerks(Recipe recipe, ItemEntry? item) =>
        RecipePerkRequirements.PassesWithoutPerks(recipe.Conditions, _facts, RowsFor(recipe, item));

    // Invariant: only a mod recipe has an item, so any other recipe's item rows stay unanswered.
    private Func<RecordCondition, double?> RowsFor(Recipe recipe, ItemEntry? item) => recipe.IsMod ? ItemWorld(item) : _ => null;

    private Func<RecordCondition, double?> ItemWorld(ItemEntry? item) =>
        RecipeConditionGate.ItemRows(item is null ? null : keyword => ModdedItemKeywords.Has(_reader, item.Id, item.State.Mods, RecordKey.Format(keyword)), _facts);

    private static string TargetOf(ItemEntry e) =>
        string.IsNullOrEmpty(e.State.CustomName)
            ? string.Create(CultureInfo.InvariantCulture, $"{ItemTargetPrefix}{e.Id}#{string.Join(',', e.State.Mods)}#{e.State.Condition:R}#{e.State.Rank}")
            : string.Create(CultureInfo.InvariantCulture, $"{ItemTargetPrefix}{e.Id}#{string.Join(',', e.State.Mods)}#{e.State.Condition:R}#{e.State.Rank}#{e.State.CustomName}");

    private ItemEntry? ItemAt(string targetId) =>
        targetId.StartsWith(ItemTargetPrefix, StringComparison.Ordinal)
        && _items.Entries.FirstOrDefault(e => TargetOf(e) == targetId) is { } entry
        && IsModTarget(entry.Id)
            ? entry : null;

    private bool IsModTarget(string id) =>
        _reader.Signature(id) is { } signature && ItemFormTypes.ContainsKey(signature) && (_modSignature is null || signature == _modSignature) && IsPiece(id);

    private bool IsPiece(string id)
    {
        if (_pieceKeyword is null) return true;
        return Cached(_pieceOk, id, () => _reader.FormLinks(id, "KWDA").Contains(_pieceKeyword, StringComparer.OrdinalIgnoreCase));
    }

    private T Cached<T>(Dictionary<string, T> cache, string key, Func<T> read)
    {
        if (cache.TryGetValue(key, out var hit)) return hit;
        var before = _reader.FailureCount;
        var value = read();
        if (_reader.FailureCount == before) cache[key] = value;
        return value;
    }

    private bool Applies(string targetId, Recipe mod) =>
        ItemAt(targetId) is { } item
        && !item.State.Has(mod.Created)
        && ItemFormTypes.TryGetValue(_reader.Signature(item.Id) ?? string.Empty, out var formType)
        && _reader.Scalar(mod.Created, "OMOD\\FormType") == formType
        && (mod.Attach is not { } point || Reachable(item, point))
        && (!_rules.MatchTargetKeywords || TargetKeywordsFit(item, mod.Created));

    private bool TargetKeywordsFit(ItemEntry item, string mod)
    {
        var targets = Cached(_targetKeywords, mod, () => new HashSet<string>(RecordRows.ModTargetKeywords(_reader, mod) ?? [], StringComparer.OrdinalIgnoreCase));
        if (targets.Count == 0) return true;
        var baseKeywords = Cached(_itemKeywords, item.Id, () => RecordRows.ItemKeywords(_reader, item.Id) is { } read ? new HashSet<string>(read, StringComparer.OrdinalIgnoreCase) : null);
        if (baseKeywords is null) return true;
        if (item.State.Mods.Count == 0) return targets.IsSubsetOf(baseKeywords);
        foreach (var target in targets)
        {
            if (ModdedItemKeywords.Has(_reader, item.Id, item.State.Mods, target) == false)
                return false;
        }
        return true;
    }

    private bool Reachable(ItemEntry item, string point) =>
        AttachPointsOf(item.Id).Contains(point)
        || item.State.Mods.Any(m => !string.Equals(AttachPointOf(m), point, StringComparison.OrdinalIgnoreCase) && ModSlotsOf(m).Contains(point));

    private HashSet<string> ModSlotsOf(string mod) =>
        Cached(_modSlots, mod, () => new HashSet<string>(RecordRows.ModAttachParentSlots(_reader, mod), StringComparer.OrdinalIgnoreCase));

    private HashSet<string> AttachPointsOf(string itemId) =>
        Cached(_attachPoints, itemId, () => new HashSet<string>(RecordRows.AttachParentSlots(_reader, itemId), StringComparer.OrdinalIgnoreCase));

    private string? AttachPointOf(string mod) =>
        RecordKey.TryParse(_reader.Scalar(mod, "OMOD\\AttachPoint"), out var plugin, out var local) && local != 0 ? RecordKey.Format(plugin, local) : null;

    private bool IsBenchMod(string created) =>
        _modSignature is not null && _reader.Signature(created) == ModSignature
        && _reader.Scalar(created, "OMOD\\FormType") == ItemFormTypes[_modSignature];

    private string ItemName(ItemEntry item) =>
        DisplayName(item) + (item.State.Mods.Count > 0 ? $" (+{item.State.Mods.Count})" : string.Empty)
        + (item.Count > 1 ? $" x{item.Count}" : string.Empty);

    private string LegendaryDescriptionOf(ItemEntry entry)
    {
        foreach (var mod in entry.State.Mods)
        {
            if ((_reader.RecordFlags(mod) & LegendaryModFlag) is not > 0)
                continue;
            var text = _reader.Description(mod)?.Trim();
            if (!string.IsNullOrEmpty(text))
                return text;
        }
        return string.Empty;
    }

    private void Build(IReadOnlyCollection<string> benchKeywords)
    {
        var byCategory = new SortedDictionary<string, List<Recipe>>(StringComparer.Ordinal);
        foreach (var id in _reader.Winners("COBJ"))
        {
            var beforeRead = _reader.FailureCount;
            if (RecordRows.RecipeHeader(_reader, id) is not { } header)
                continue;
            var (bench, created) = header;
            var onBench = bench is not null && benchKeywords.Contains(bench, StringComparer.OrdinalIgnoreCase);
            if (!onBench && !(bench is null && IsBenchMod(created)))
                continue;
            if (RecordRows.RecipeBody(_reader, id) is not { } cobj)
                continue;
            var isMod = _reader.Signature(created) == ModSignature;
            var anyItem = isMod && _modSignature is not null ? ItemWorld(null) : _ => null;
            if (!RecipeConditionGate.Passes(cobj.Conditions, _facts, anyItem) && !RecipePerkRequirements.PassesWithoutPerks(cobj.Conditions, _facts, anyItem))
            {
                HiddenCount++;
                continue;
            }
            var materials = ScrapYield.FromParts(_reader, cobj.Components, out var oversized);
            if (oversized) continue;
            var attach = isMod && _modSignature is not null ? AttachPointOf(created) : null;
            if (beforeRead != _reader.FailureCount) continue;
            var recipe = new Recipe(id, _reader.Name(created) ?? _reader.EditorId(created) ?? _reader.EditorId(id) ?? id, created)
            {
                Description = cobj.Description,
                CreatedCount = cobj.CreatedCount,
                IsMod = isMod,
                Attach = attach,
                Materials = materials,
                Conditions = cobj.Conditions,
            };
            var category = cobj.Categories
                .Select(keyword => RecordWorkshopCatalog.CategoryPath(_reader.EditorId(keyword)))
                .OrderByDescending(path => path.Count).FirstOrDefault() ?? [RecordWorkshopCatalog.OtherCategory];
            var name = attach is { } slot ? _reader.Name(slot) ?? _reader.EditorId(slot) ?? slot : string.Join(" > ", category);
            if (!byCategory.TryGetValue(name, out var list)) byCategory[name] = list = [];
            list.Add(recipe);
            _recipes[id] = recipe;
        }
        foreach (var (name, list) in byCategory)
            _categories.Add(new Category(name, list.OrderBy(r => r.Name, StringComparer.Ordinal).ToArray()));
        _conditioned = _recipes.Values.Where(r => r.Conditions is { Count: > 0 }).ToArray();
    }

    private sealed record Recipe(string Id, string Name, string Created)
    {
        public string Description { get; init; } = string.Empty;

        public int CreatedCount { get; init; } = 1;

        public bool IsMod { get; init; }

        public string? Attach { get; init; }

        public IReadOnlyList<WorkshopMaterial> Materials { get; init; } = [];

        public IReadOnlyList<RecordCondition>? Conditions { get; init; }
    }

    private sealed record Category(string Name, IReadOnlyList<Recipe> Recipes);
}
