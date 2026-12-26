namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::System.Text;
using global::System.Text.Json;
using global::System.Text.Json.Nodes;
using global::OpenCommonwealth.Services.Ui.Trade;

public sealed record FavouriteSlot(int Index, string ItemId, ItemState State);

public interface IFavouritesService
{
    IReadOnlyList<FavouriteSlot?> Slots { get; }

    bool Assign(int slot, string itemId, ItemState? state = null);

    bool Unassign(int slot);

    int SlotOf(string itemId, ItemState? state = null);

    string? IdAt(int slot);

    FavouriteSlot? At(int slot);

    void Prune(Func<string, bool> exists);

    void Clear();
}

public sealed class PlayerFavourites : IFavouritesService
{
    public const int SlotCount = 12;
    public const string SectionName = "player.favourites.json";

    private readonly List<FavouriteSlot?> _slots = new(new FavouriteSlot?[SlotCount]);

    public static PlayerFavourites Current { get; } = new();

    public static bool IsValidSlot(int slot) => slot is >= 1 and <= SlotCount;

    public IReadOnlyList<FavouriteSlot?> Slots => _slots;

    public event Action? Changed;

    public bool Assign(int slot, string itemId, ItemState? state = null)
    {
        if (!IsValidSlot(slot) || string.IsNullOrWhiteSpace(itemId))
            return false;
        var entry = new FavouriteSlot(slot, itemId, state ?? ItemState.Plain);
        var previous = SlotOf(itemId, entry.State);
        if (previous > 0)
            _slots[previous - 1] = null;
        _slots[slot - 1] = entry;
        Changed?.Invoke();
        return true;
    }

    public bool Unassign(int slot)
    {
        if (!IsValidSlot(slot) || _slots[slot - 1] is null)
            return false;
        _slots[slot - 1] = null;
        Changed?.Invoke();
        return true;
    }

    public int SlotOf(string itemId, ItemState? state = null)
    {
        for (var index = 0; index < _slots.Count; index++)
        {
            if (_slots[index] is { } held && Same(held.ItemId, itemId) && (state is null || held.State.Equals(state)))
                return index + 1;
        }
        return 0;
    }

    public string? IdAt(int slot) => IsValidSlot(slot) ? _slots[slot - 1]?.ItemId : null;

    public FavouriteSlot? At(int slot) => IsValidSlot(slot) ? _slots[slot - 1] : null;

    public int FirstFreeSlot()
    {
        var index = _slots.FindIndex(slot => slot is null);
        return index < 0 ? 0 : index + 1;
    }

    public void Prune(Func<string, bool> exists)
    {
        var changed = false;
        for (var index = 0; index < _slots.Count; index++)
        {
            if (_slots[index] is { } held && !exists(held.ItemId))
            {
                _slots[index] = null;
                changed = true;
            }
        }
        if (!changed)
            return;
        Changed?.Invoke();
    }

    public void Clear()
    {
        _slots.Clear();
        _slots.AddRange(new FavouriteSlot?[SlotCount]);
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var held = _slots.Where(slot => slot is not null).ToList();
        if (held.Count == 0)
            return new Dictionary<string, byte[]>();
        var rows = new JsonArray(held.Select(slot => (JsonNode)Row(slot!)).ToArray());
        var root = new JsonObject { ["slots"] = rows };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new List<FavouriteSlot?>(new FavouriteSlot?[SlotCount]);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                Parse(payload, held);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("player favourites are malformed", ex);
            }
        }
        _slots.Clear();
        _slots.AddRange(held);
        Changed?.Invoke();
    }

    private static void Parse(byte[] payload, List<FavouriteSlot?> held)
    {
        var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
            ?? throw new FormatException("player favourites are not an object");
        var rows = root["slots"] as JsonArray ?? throw new FormatException("player favourites have no slots");
        foreach (var node in rows)
            ReadRow(node, held);
    }

    private static void ReadRow(JsonNode? node, List<FavouriteSlot?> held)
    {
        var slot = node?["slot"]?.GetValue<int>() ?? throw new FormatException("favourite slot is malformed");
        if (!IsValidSlot(slot))
            throw new FormatException("favourite slot is out of range");
        if (held[slot - 1] is not null)
            throw new FormatException("favourite slot is duplicated");
        held[slot - 1] = new FavouriteSlot(slot, Text(node?["id"], "favourite item"), ReadState(node));
    }

    private static ItemState ReadState(JsonNode? node)
    {
        var mods = node?["mods"] is JsonArray list
            ? list.Select(mod => mod?.GetValue<string>()).ToList()
            : new List<string?>();
        if (mods.Any(string.IsNullOrWhiteSpace))
            throw new FormatException("favourite mods are malformed");
        var condition = node?["condition"]?.GetValue<double>() ?? ItemState.FullCondition;
        var rank = node?["rank"]?.GetValue<int>() ?? 0;
        var customName = node?["customName"]?.GetValue<string>();
        var stolenOwner = node?["stolenOwner"]?.GetValue<string>();
        double? charge = node?["charge"] is { } chargeNode ? chargeNode.GetValue<double>() : null;
        var enchantment = node?["enchantment"]?.GetValue<string>();
        var isQuestItem = node?["questItem"]?.GetValue<bool>() ?? false;
        var fromAlias = node?["fromAlias"]?.GetValue<string>();
        int? extraAmmo = node?["extraAmmo"] is { } ammoNode ? ammoNode.GetValue<int>() : null;
        var textDisplayTokens = node?["textDisplayTokens"]?.GetValue<string>();
        if ((customName is not null && string.IsNullOrWhiteSpace(customName))
            || (stolenOwner is not null && string.IsNullOrWhiteSpace(stolenOwner))
            || (charge is { } c && (!double.IsFinite(c) || c < 0))
            || (enchantment is not null && string.IsNullOrWhiteSpace(enchantment))
            || (fromAlias is not null && string.IsNullOrWhiteSpace(fromAlias))
            || (extraAmmo is { } a && a < 0)
            || (textDisplayTokens is not null && string.IsNullOrWhiteSpace(textDisplayTokens)))
            throw new FormatException("favourite instance data is malformed");
        if (!double.IsFinite(condition) || condition < 0 || condition > ItemState.FullCondition || rank < 0
            || mods.Distinct(StringComparer.OrdinalIgnoreCase).Count() != mods.Count)
            throw new FormatException("favourite state is invalid");
        return new ItemState(mods!, condition, rank, customName, stolenOwner, charge, enchantment, isQuestItem, fromAlias, extraAmmo, textDisplayTokens);
    }

    private static JsonObject Row(FavouriteSlot slot)
    {
        var row = new JsonObject { ["slot"] = slot.Index, ["id"] = slot.ItemId };
        if (slot.State.Mods.Count > 0)
            row["mods"] = new JsonArray(slot.State.Mods.Select(mod => (JsonNode)JsonValue.Create(mod)!).ToArray());
        if (slot.State.Condition != ItemState.FullCondition)
            row["condition"] = slot.State.Condition;
        if (slot.State.Rank != 0)
            row["rank"] = slot.State.Rank;
        if (slot.State.CustomName is { } customName)
            row["customName"] = customName;
        if (slot.State.StolenOwner is { } stolenOwner)
            row["stolenOwner"] = stolenOwner;
        if (slot.State.Charge is { } charge)
            row["charge"] = charge;
        if (slot.State.Enchantment is { } enchantment)
            row["enchantment"] = enchantment;
        if (slot.State.IsQuestItem)
            row["questItem"] = true;
        if (slot.State.FromAlias is { } fromAlias)
            row["fromAlias"] = fromAlias;
        if (slot.State.ExtraAmmo is { } extraAmmo)
            row["extraAmmo"] = extraAmmo;
        if (slot.State.TextDisplayTokens is { } textDisplayTokens)
            row["textDisplayTokens"] = textDisplayTokens;
        return row;
    }

    private static string Text(JsonNode? node, string what) =>
        node?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException(what + " is malformed");

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
}
