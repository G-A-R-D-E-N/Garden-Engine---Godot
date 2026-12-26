namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public static class DropPlacement
{
    public const double ForwardMeters = 0.6;
    public const double ProbeUpMeters = 0.5;
    public const double ProbeDownMeters = 3;
    public const double LiftMeters = 0.02;
    public const double MaxRestShiftMeters = 1;
    public const double WallBackoffMeters = 0.15;

    public static (double X, double Z) Ahead(double x, double z, double forwardX, double forwardZ)
    {
        var lengthSquared = forwardX * forwardX + forwardZ * forwardZ;
        if (!(lengthSquared > 1e-4)) return (x, z);
        var length = Math.Sqrt(lengthSquared);
        return (x + forwardX / length * ForwardMeters, z + forwardZ / length * ForwardMeters);
    }

    public static (double X, double Y, double Z) ClampToObstruction(
        double fromX, double fromY, double fromZ,
        double hitX, double hitY, double hitZ,
        double backoffMeters = WallBackoffMeters)
    {
        var dx = hitX - fromX;
        var dy = hitY - fromY;
        var dz = hitZ - fromZ;
        var dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (!(dist > 0) || !double.IsFinite(dist)) return (fromX, fromY, fromZ);
        var backoff = double.IsFinite(backoffMeters) && backoffMeters > 0 ? backoffMeters : 0;
        var clamped = Math.Max(0, dist - backoff);
        var scale = clamped / dist;
        return (fromX + dx * scale, fromY + dy * scale, fromZ + dz * scale);
    }

    public static double RestY(double groundY, double modelMinY) =>
        groundY + LiftMeters - Math.Clamp(double.IsFinite(modelMinY) ? modelMinY : 0, -MaxRestShiftMeters, MaxRestShiftMeters);
}

public static class DroppedItemModelRules
{
    public const float MinColliderExtentMeters = 0.08f;
    public static readonly (float X, float Y, float Z) FallbackBoxMeters = (0.24f, 0.14f, 0.24f);

    public static System.Collections.Generic.IReadOnlyList<string> CollectModelPaths(
        string? primaryModel,
        string? firstPersonModel,
        System.Collections.Generic.IEnumerable<string?>? modModels = null)
    {
        var result = new System.Collections.Generic.List<string>();
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(result, seen, !string.IsNullOrWhiteSpace(primaryModel) ? primaryModel : firstPersonModel);
        if (modModels is not null)
            foreach (var mod in modModels)
                Add(result, seen, mod);
        return result;
    }

    public static (float X, float Y, float Z) ColliderSize(bool hasMeshBounds, float sizeX, float sizeY, float sizeZ)
    {
        if (!hasMeshBounds || !float.IsFinite(sizeX) || !float.IsFinite(sizeY) || !float.IsFinite(sizeZ))
            return FallbackBoxMeters;
        return (
            MathF.Max(MinColliderExtentMeters, sizeX),
            MathF.Max(MinColliderExtentMeters, sizeY),
            MathF.Max(MinColliderExtentMeters, sizeZ));
    }

    private static void Add(System.Collections.Generic.List<string> result, System.Collections.Generic.HashSet<string> seen, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string trimmed = path.Trim();
        if (seen.Add(trimmed)) result.Add(trimmed);
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Text;
using global::System.Text.Json;
using global::System.Text.Json.Nodes;
using global::OpenCommonwealth.Services;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record DroppedRef(string Token, string Cell, string Id, string BaseType, int Count, ItemState State, double X, double Y, double Z, double Yaw);

public sealed record DroppedReconcile(IReadOnlyList<string> Free, IReadOnlyList<DroppedRef> Spawn);

public sealed class DroppedItemStates
{
    public const string TokenPrefix = "Dropped:";
    public const string SectionName = "interaction.dropped.json";

    private readonly Dictionary<string, ItemState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DroppedRef> _placed = new(StringComparer.Ordinal);
    private int _next;

    public static DroppedItemStates Current { get; } = new();

    public bool IsEmpty => _placed.Count == 0;

    public static (string? SourceRef, bool BindsContainer) RoutePickup(string refKey)
    {
        if (refKey.Length == 0 || refKey.StartsWith(TokenPrefix, StringComparison.Ordinal)) return (null, false);
        return (refKey, true);
    }

    public IReadOnlyCollection<DroppedRef> Placed => _placed.Values;

    public string Remember(ItemState state)
    {
        string token;
        do token = TokenPrefix + (++_next).ToString("X8", CultureInfo.InvariantCulture);
        while (ContainerLedger.Current.HeldReferences.ContainsKey(token) || ContainerLedger.Current.IsTaken(token));
        DynamicFormIdAllocator.Current.Bind(token);
        if (!state.IsPlain) _states[token] = state;
        return token;
    }

    public void Place(DroppedRef drop)
    {
        if (!IsPoseValue(drop.X) || !IsPoseValue(drop.Y) || !IsPoseValue(drop.Z) || !IsPoseValue(drop.Yaw))
            throw new ArgumentException("dropped item pose is not a finite float", nameof(drop));
        _placed[drop.Token] = drop;
        if (!drop.State.IsPlain) _states[drop.Token] = drop.State;
        else _states.Remove(drop.Token);
    }

    public void Clear()
    {
        _placed.Clear();
        _states.Clear();
    }

    public ItemState StateOf(string refKey) => _states.GetValueOrDefault(refKey) ?? ItemState.Plain;

    public ItemState? Take(string refKey)
    {
        _placed.Remove(refKey);
        return _states.Remove(refKey, out var state) ? state : null;
    }

    public IEnumerable<DroppedRef> InCell(string cell)
    {
        foreach (var drop in _placed.Values)
        {
            if (string.Equals(drop.Cell, cell, StringComparison.OrdinalIgnoreCase)) yield return drop;
        }
    }

    public DroppedReconcile Reconcile(string cell, IReadOnlyCollection<string> liveTokens)
    {
        var free = new List<string>();
        var liveSet = liveTokens as HashSet<string> ?? new HashSet<string>(liveTokens, StringComparer.Ordinal);
        foreach (string token in liveTokens)
        {
            if (!_placed.TryGetValue(token, out var existing)
                || !string.Equals(existing.Cell, cell, StringComparison.OrdinalIgnoreCase))
                free.Add(token);
        }
        var spawn = new List<DroppedRef>();
        foreach (var drop in _placed.Values)
        {
            if (string.Equals(drop.Cell, cell, StringComparison.OrdinalIgnoreCase) && !liveSet.Contains(drop.Token))
                spawn.Add(drop);
        }
        return new DroppedReconcile(free, spawn);
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_placed.Count == 0) return new Dictionary<string, byte[]>();
        var ordered = new List<DroppedRef>(_placed.Count);
        foreach (var drop in _placed.Values) ordered.Add(drop);
        ordered.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Token, b.Token));
        var rows = new JsonArray();
        for (int i = 0; i < ordered.Count; i++)
        {
            var drop = ordered[i];
            var mods = new JsonArray();
            var modList = drop.State.Mods;
            for (int m = 0; m < modList.Count; m++) mods.Add(JsonValue.Create(modList[m]));
            var row = new JsonObject
            {
                ["token"] = drop.Token, ["cell"] = drop.Cell, ["id"] = drop.Id, ["type"] = drop.BaseType, ["count"] = drop.Count,
                ["mods"] = mods,
                ["condition"] = drop.State.Condition, ["rank"] = drop.State.Rank,
                ["customName"] = drop.State.CustomName is { } droppedName ? (JsonNode)JsonValue.Create(droppedName)! : null,
                ["x"] = drop.X, ["y"] = drop.Y, ["z"] = drop.Z, ["yaw"] = drop.Yaw,
            };
            if (drop.State.StolenOwner is { } stolenOwner) row["stolenOwner"] = stolenOwner;
            if (drop.State.Charge is { } charge) row["charge"] = charge;
            if (drop.State.Enchantment is { } enchantment) row["enchantment"] = enchantment;
            if (drop.State.IsQuestItem) row["questItem"] = true;
            if (drop.State.FromAlias is { } fromAlias) row["fromAlias"] = fromAlias;
            if (drop.State.ExtraAmmo is { } extraAmmo) row["extraAmmo"] = extraAmmo;
            if (drop.State.TextDisplayTokens is { } textDisplayTokens) row["textDisplayTokens"] = textDisplayTokens;
            rows.Add(row);
        }
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new List<DroppedRef>();
        var highest = 0;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var array = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray
                    ?? throw new FormatException("dropped items are not a list");
                for (int i = 0; i < array.Count; i++)
                {
                    var drop = ParseDroppedItem(array[i], seen, out int number);
                    loaded.Add(drop);
                    if (number > highest) highest = number;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                throw new FormatException("dropped items are malformed", ex);
            }
        }
        _placed.Clear();
        _states.Clear();
        for (int i = 0; i < loaded.Count; i++)
        {
            var drop = loaded[i];
            _placed[drop.Token] = drop;
            if (!drop.State.IsPlain) _states[drop.Token] = drop.State;
        }
        _next = Math.Max(_next, highest);
    }

    private static DroppedRef ParseDroppedItem(JsonNode? node, HashSet<string> seen, out int number)
    {
        var token = Text(node, "token");
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal)
            || !int.TryParse(token.AsSpan(TokenPrefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number)
            || number < 0
            || !seen.Add(token))
            throw new FormatException("dropped item token is malformed");
        var count = node?["count"]?.GetValue<int>() ?? 0;
        if (count < 1) throw new FormatException("dropped item count is not positive");
        string[] mods = ParseMods(node?["mods"] as JsonArray);
        var condition = node?["condition"] is { } stored ? stored.GetValue<double>() : ItemState.FullCondition;
        var rank = node?["rank"] is { } storedRank ? storedRank.GetValue<int>() : 0;
        var customName = node?["customName"]?.GetValue<string>();
        if (customName is not null && string.IsNullOrWhiteSpace(customName)) throw new FormatException("dropped item custom name is empty");
        var stolenOwner = node?["stolenOwner"]?.GetValue<string>();
        if (stolenOwner is not null && string.IsNullOrWhiteSpace(stolenOwner)) throw new FormatException("dropped item stolen owner is empty");
        double? charge = node?["charge"] is { } chargeNode ? chargeNode.GetValue<double>() : null;
        if (charge is { } c && (!double.IsFinite(c) || c < 0)) throw new FormatException("dropped item charge is invalid");
        var enchantment = node?["enchantment"]?.GetValue<string>();
        if (enchantment is not null && string.IsNullOrWhiteSpace(enchantment)) throw new FormatException("dropped item enchantment is empty");
        var isQuestItem = node?["questItem"]?.GetValue<bool>() ?? false;
        var fromAlias = node?["fromAlias"]?.GetValue<string>();
        if (fromAlias is not null && string.IsNullOrWhiteSpace(fromAlias)) throw new FormatException("dropped item from alias is empty");
        int? extraAmmo = node?["extraAmmo"] is { } ammoNode ? ammoNode.GetValue<int>() : null;
        if (extraAmmo is { } a && a < 0) throw new FormatException("dropped item extra ammo is negative");
        var textDisplayTokens = node?["textDisplayTokens"]?.GetValue<string>();
        if (textDisplayTokens is not null && string.IsNullOrWhiteSpace(textDisplayTokens)) throw new FormatException("dropped item text display tokens are empty");
        return new DroppedRef(token, Text(node, "cell"), Text(node, "id"), Text(node, "type"), count,
            new ItemState(mods, condition, rank, customName, stolenOwner, charge, enchantment, isQuestItem, fromAlias, extraAmmo, textDisplayTokens),
            Number(node, "x"), Number(node, "y"), Number(node, "z"), Number(node, "yaw"));
    }

    private static string[] ParseMods(JsonArray? list)
    {
        if (list is null || list.Count == 0) return Array.Empty<string>();
        var mods = new string[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            mods[i] = list[i]?.GetValue<string>() is { Length: > 0 } name
                ? name
                : throw new FormatException("dropped item mod is empty");
        }
        return mods;
    }

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException($"dropped item {name} is missing");

    private static double Number(JsonNode? node, string name) =>
        node?[name]?.GetValue<double>() is { } value && IsPoseValue(value) ? value : throw new FormatException($"dropped item {name} is not a finite float");

    private static bool IsPoseValue(double value) => Math.Abs(value) <= float.MaxValue;
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record ItemTaken(string RefKey, string BaseKey, int Count, bool Stolen, string BaseType = "")
{
    public string Name { get; init; } = "";
}

public static class PickupToast
{
    public const string AddedSuffix = " added";

    public static string Text(string name, int count) =>
        count > 1 ? $"{name} ({count}){AddedSuffix}" : name + AddedSuffix;
}

public sealed class ItemPickup(PlayerItems store, Func<ActivationTarget, bool> ownerAllows, Action<ActivationTarget> removeReference, ContainerLedger? taken = null,
    DroppedItemStates? dropped = null, CrimeLedger? crimes = null) : IActivationHandler
{
    public Func<string, string?>? NameOf { get; init; }

    public Func<string, int?>? ValueOf { get; init; }

    public Func<int>? FreeValueThreshold { get; init; }

    public static readonly IReadOnlySet<string> ItemBaseTypes = OpenCommonwealth.Services.Ui.Records.ItemRecordTypes.PickupBaseTypes;

    public event Action<ItemTaken>? Taken;

    public static Func<ActivationTarget, bool> SameOwner(string? playerKey) =>
        target => string.Equals(target.Owner, playerKey, StringComparison.OrdinalIgnoreCase);

    public bool HandlesTarget(ActivationTarget target) => ItemBaseTypes.Contains(target.BaseType) && target.BaseKey.Length > 0;

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        var count = Math.Max(1, target.Count);
        var itemValue = ValueOf?.Invoke(target.BaseKey) ?? -1;
        var freeThreshold = FreeValueThreshold?.Invoke() ?? FavorPointSettings.Default.FreeItemValueThreshold;
        var freeItem = OwnershipRules.IsFreeItemForPlayer(target.BaseType, itemValue, isPlayer: true, freeThreshold);
        var stolen = target.Owner is { Length: > 0 }
            && !target.OwnerNoCrime
            && !freeItem
            && !ownerAllows(target);
        var isDrop = target.RefKey.StartsWith(DroppedItemStates.TokenPrefix, StringComparison.Ordinal);
        var state = (dropped ?? DroppedItemStates.Current).Take(target.RefKey) ?? (isDrop ? ItemState.Plain : store.NewState(target.BaseKey));
        if (stolen && !string.IsNullOrWhiteSpace(target.Owner))
            state = state.WithStolenOwner(target.Owner);
        store.Add(target.BaseKey, state, count);
        if (target.RefKey.Length > 0 && !target.RefKey.StartsWith(DroppedItemStates.TokenPrefix, StringComparison.Ordinal)) taken?.MarkTaken(target.RefKey);
        if (stolen && !string.IsNullOrWhiteSpace(target.Owner) && !string.IsNullOrWhiteSpace(target.BaseKey)) CrimeReactions.Raise(crimes?.Report(CrimeKind.Theft, target.Owner!, target.BaseKey, count, target.RefKey, witnessed: false));
        removeReference(target);
        var name = !string.IsNullOrWhiteSpace(state.CustomName) ? state.CustomName : NameOf?.Invoke(target.BaseKey) ?? "";
        Taken?.Invoke(new ItemTaken(target.RefKey, target.BaseKey, count, stolen, target.BaseType) { Name = name });
        if (name.Length > 0) return new(ActivationStatus.Handled, PickupToast.Text(name, count));
        return new(ActivationStatus.Handled, stolen ? $"stole {count}" : $"took {count}");
    }
}
}
