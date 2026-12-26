namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

public sealed record PowerArmorFrameSave(string Ref, string Name, string? Core, double Charge, IReadOnlyList<double>? Conditions = null)
{
    public IReadOnlyList<string>? Pieces { get; init; }
    public IReadOnlyList<string>? StationPieces { get; init; }
    public string? Base { get; init; }
    public string? Station { get; init; }
    public PowerArmorPlacement? Placement { get; init; }
}

public sealed record PowerArmorSave(string? Occupied, IReadOnlyList<PowerArmorFrameSave> Frames)
{
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double[]>>? FramePieceFacts { get; init; }

    public string? LastWorn { get; init; }
}

public sealed record PowerArmorFramePiecesSave(IReadOnlyList<string>? Limbs, IReadOnlyList<string>? Station);

public sealed class ContainerLedger
{
    private readonly Dictionary<string, PlayerItems> _containers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unlocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _brokenLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _lockouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _opened = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _closed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _caught = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deathLoot = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _outfitSeeded = new(StringComparer.OrdinalIgnoreCase);

    public static ContainerLedger Current { get; } = new();

    public event Action<string?>? LockChanged;

    public event Action<string>? LockStateChanged;

    public event Action? TakenChanged;

    public bool CurrentLock(string refKey, bool startsLocked) => IsUnlocked(refKey) ? false : IsLocked(refKey) || startsLocked;

    public IEnumerable<string> Opened => _opened;

    public IEnumerable<string> Closed => _closed;

    public Func<string, bool>? OpenByDefault { get; set; }

    public Func<string, bool>? LockedByDefault { get; set; }

    public IEnumerable<string> Taken => _taken;

    public IEnumerable<string> Caught => _caught;

    public IEnumerable<string> DeathLoot => _deathLoot;

    public IEnumerable<string> OutfitSeeded => _outfitSeeded;

    public Dictionary<string, (string Holder, string Item, int Count)> HeldReferences { get; } = new(StringComparer.OrdinalIgnoreCase);

    public PlayerItems WatchHeldReferences(PlayerItems items, Func<string, bool> isHolder)
    {
        items.BeforeAdd = (item, stock) =>
        {
            foreach (var (key, held) in HeldReferences.Where(pair => isHolder(pair.Value.Holder) && string.Equals(pair.Value.Item, item, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                var kept = Math.Min(held.Count, stock);
                stock -= kept;
                if (kept == 0) HeldReferences.Remove(key);
                else HeldReferences[key] = held with { Count = kept };
            }
        };
        return items;
    }

    public void ReconcileHeld(string holder, string item)
    {
        var left = Find(holder)?.CountOf(item) ?? 0;
        foreach (var (key, held) in HeldReferences.Where(pair => string.Equals(pair.Value.Holder, holder, StringComparison.OrdinalIgnoreCase) && string.Equals(pair.Value.Item, item, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            if (left >= held.Count)
            {
                left -= held.Count;
                continue;
            }
            if (left == 0) HeldReferences.Remove(key);
            else HeldReferences[key] = (held.Holder, held.Item, left);
            left = 0;
        }
    }

    public WeaponSave? Weapon { get; set; }

    public ItemEntry? Throwable { get; set; }

    public PowerArmorSave? PowerArmor { get; set; }

    public PowerArmorWearers Wearers { get; } = new();

    public IReadOnlyList<EquippedArmor> Armor { get; set; } = [];

    public CompanionRoster Companions { get; } = new();

    public bool IsEmpty => _containers.Count == 0 && _vendorSeeded.Count == 0 && _unlocked.Count == 0 && _locked.Count == 0 && _brokenLocks.Count == 0 && _opened.Count == 0 && _closed.Count == 0 && _taken.Count == 0 && _caught.Count == 0 && _deathLoot.Count == 0 && _outfitSeeded.Count == 0 && HeldReferences.Count == 0 && Weapon is null && Throwable is null && PowerArmor is null && Wearers.IsEmpty && Armor.Count == 0 && Companions.Current is null;

    public bool IsOpened(string refKey) => _opened.Contains(refKey) || (!_closed.Contains(refKey) && OpenByDefault?.Invoke(refKey) == true);

    public void SetOpened(string refKey, bool open)
    {
        if (open)
        {
            _closed.Remove(refKey);
            _opened.Add(refKey);
            return;
        }
        _opened.Remove(refKey);
        if (OpenByDefault?.Invoke(refKey) == true) _closed.Add(refKey);
    }

    public void MarkClosed(string refKey) => _closed.Add(refKey);

    public bool IsTaken(string refKey) => _taken.Contains(refKey);

    public void MarkTaken(string refKey)
    {
        if (_taken.Add(refKey)) TakenChanged?.Invoke();
    }

    public void ReturnTaken(string refKey)
    {
        if (_taken.Remove(refKey)) TakenChanged?.Invoke();
    }

    public void ForgetLockChange(string refKey)
    {
        _lockouts.Remove(refKey);
        if (_unlocked.Remove(refKey) | _locked.Remove(refKey) | _brokenLocks.Remove(refKey)) LockChanged?.Invoke(refKey);
    }

    public bool IsCaught(string refKey) => _caught.Contains(refKey);

    public void MarkCaught(string refKey) => _caught.Add(refKey);

    private readonly Dictionary<string, double> _vendorSeeded = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<KeyValuePair<string, double>> VendorSeeds => _vendorSeeded;

    public double? VendorSeededAt(string refKey) => _vendorSeeded.TryGetValue(refKey, out var seededAt) ? seededAt : null;

    public void MarkVendorSeeded(string refKey, double nowGameHours)
    {
        if (double.IsFinite(nowGameHours) && nowGameHours >= 0) _vendorSeeded[refKey] = nowGameHours;
    }

    public bool VendorRestockDue(string refKey, double nowGameHours, int respawnDays)
    {
        if (respawnDays <= 0 || !double.IsFinite(nowGameHours) || nowGameHours < 0) return false;
        return !_vendorSeeded.TryGetValue(refKey, out var seededAt)
            || nowGameHours - seededAt >= respawnDays * 24.0;
    }

    public bool HasDeathLoot(string refKey) => _deathLoot.Contains(refKey);

    public void MarkDeathLoot(string refKey) => _deathLoot.Add(refKey);

    public bool HasOutfitSeeded(string refKey) => _outfitSeeded.Contains(refKey);

    public void MarkOutfitSeeded(string refKey) => _outfitSeeded.Add(refKey);

    public IEnumerable<string> References => _containers.Keys;

    public IEnumerable<string> Unlocked => _unlocked;

    public bool IsUnlocked(string refKey) => _unlocked.Contains(refKey);

    public void MarkUnlocked(string refKey, bool announce = true)
    {
        var changed = announce && LockedNow(refKey);
        _locked.Remove(refKey);
        _brokenLocks.Remove(refKey);
        _lockouts.Remove(refKey);
        _unlocked.Add(refKey);
        LockChanged?.Invoke(refKey);
        if (changed) LockStateChanged?.Invoke(refKey);
    }

    public IEnumerable<string> BrokenLocks => _brokenLocks;

    public bool IsLockBroken(string refKey) => !string.IsNullOrWhiteSpace(refKey) && _brokenLocks.Contains(refKey);

    public void MarkLockBroken(string refKey, bool broken = true, bool announce = true)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        var changed = broken ? _brokenLocks.Add(refKey) : _brokenLocks.Remove(refKey);
        if (broken) _unlocked.Remove(refKey);
        if (changed)
        {
            LockChanged?.Invoke(refKey);
            if (announce) LockStateChanged?.Invoke(refKey);
        }
    }

    public IEnumerable<string> Locked => _locked;

    public bool IsLocked(string refKey) => _locked.Contains(refKey);

    public void MarkLocked(string refKey, bool announce = true)
    {
        var changed = announce && !LockedNow(refKey);
        _unlocked.Remove(refKey);
        _locked.Add(refKey);
        LockChanged?.Invoke(refKey);
        if (changed) LockStateChanged?.Invoke(refKey);
    }

    private bool LockedNow(string refKey) => CurrentLock(refKey, LockedByDefault?.Invoke(refKey) == true);

    public IEnumerable<KeyValuePair<string, double>> Lockouts => _lockouts;

    public double? LockedOutUntil(string refKey) => _lockouts.TryGetValue(refKey, out var until) ? until : null;

    public void LockOut(string refKey, double until) => _lockouts[refKey] = until;

    public PlayerItems? Find(string refKey) => _containers.GetValueOrDefault(refKey);

    public ContainerLedger PreviewOf(string refKey)
    {
        var preview = new ContainerLedger { OpenByDefault = OpenByDefault, LockedByDefault = LockedByDefault, DefaultState = DefaultState };
        if (_containers.TryGetValue(refKey, out var held)) preview.Freeze(refKey, held.Entries);
        if (_unlocked.Contains(refKey)) preview._unlocked.Add(refKey);
        if (_locked.Contains(refKey)) preview._locked.Add(refKey);
        if (_brokenLocks.Contains(refKey)) preview._brokenLocks.Add(refKey);
        if (_deathLoot.Contains(refKey)) preview._deathLoot.Add(refKey);
        if (_outfitSeeded.Contains(refKey)) preview._outfitSeeded.Add(refKey);
        return preview;
    }

    public bool HoldsTrackedReference(string refKey) =>
        HeldReferences.Values.Any(held => string.Equals(held.Holder, refKey, StringComparison.OrdinalIgnoreCase));

    public bool ResetContainer(string refKey)
    {
        if (HoldsTrackedReference(refKey)) return false;
        if (_containers.Remove(refKey, out var held)) held.Clear();
        _deathLoot.Remove(refKey);
        _outfitSeeded.Remove(refKey);
        _vendorSeeded.Remove(refKey);
        _opened.Remove(refKey);
        _closed.Remove(refKey);
        return true;
    }

    public void RestoreAuthoredState(string refKey)
    {
        var wasLocked = LockedNow(refKey);
        _opened.Remove(refKey);
        _closed.Remove(refKey);
        _lockouts.Remove(refKey);
        if (!(_unlocked.Remove(refKey) | _locked.Remove(refKey) | _brokenLocks.Remove(refKey))) return;
        LockChanged?.Invoke(refKey);
        if (wasLocked != LockedNow(refKey)) LockStateChanged?.Invoke(refKey);
    }

    public Func<string, ItemState>? DefaultState { get; set; }

    private static ItemState ApplyStackMetadata(ItemState state, InventoryStack stack)
    {
        if (double.IsFinite(stack.Condition) && stack.Condition >= 0.0 && stack.Condition < ItemState.FullCondition)
            state = state.WithCondition(stack.Condition);
        if (stack.Rank > 0)
            state = state.WithRank(stack.Rank);
        if (!string.IsNullOrWhiteSpace(stack.OverrideName))
            state = state.WithCustomName(stack.OverrideName);
        return state;
    }

    public PlayerItems Freeze(string refKey, IEnumerable<InventoryStack> stacks) =>
        Freeze(refKey, stacks.Select(stack => new ItemEntry(stack.Id, ApplyStackMetadata(DefaultState?.Invoke(stack.Id) ?? ItemState.Plain, stack), stack.Count)));

    public PlayerItems Restock(string refKey, IEnumerable<InventoryStack> stacks)
    {
        if (!_containers.TryGetValue(refKey, out var held)) return Freeze(refKey, stacks);
        held.ReplaceEntries(stacks.Select(stack => new ItemEntry(stack.Id, ApplyStackMetadata(DefaultState?.Invoke(stack.Id) ?? held.NewState(stack.Id), stack), stack.Count)));
        return held;
    }

    public PlayerItems Freeze(string refKey, IEnumerable<ItemEntry> entries)
    {
        if (_containers.TryGetValue(refKey, out var held)) return held;
        var created = new PlayerItems();
        created.ReplaceEntries(entries);
        _containers[refKey] = WatchHeldReferences(created, holder => string.Equals(holder, refKey, StringComparison.OrdinalIgnoreCase));
        return created;
    }

    public void Reload(IEnumerable<(string Ref, List<ItemEntry> Stacks)> containers)
    {
        var keep = new Dictionary<string, List<ItemEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, stacks) in containers) keep.TryAdd(key, stacks);
        foreach (var gone in _containers.Keys.Where(key => !keep.ContainsKey(key)).ToList())
        {
            _containers[gone].Clear();
            _containers.Remove(gone);
        }
        foreach (var (key, stacks) in keep)
        {
            if (_containers.TryGetValue(key, out var held)) held.ReplaceEntries(stacks);
            else Freeze(key, stacks);
        }
        ClearFlags();
    }

    public void Clear()
    {
        _containers.Clear();
        ClearFlags();
    }

    private void ClearFlags()
    {
        _unlocked.Clear();
        _locked.Clear();
        _brokenLocks.Clear();
        LockChanged?.Invoke(null);
        _lockouts.Clear();
        _opened.Clear();
        _closed.Clear();
        _taken.Clear();
        TakenChanged?.Invoke();
        _caught.Clear();
        _deathLoot.Clear();
        _outfitSeeded.Clear();
        _vendorSeeded.Clear();
        HeldReferences.Clear();
        Weapon = null;
        Throwable = null;
        PowerArmor = null;
        Wearers.Clear();
        Armor = [];
        Companions.Clear();
    }
}

public static class ContainerStateSave
{
    public const string SectionName = "container.state.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(ContainerLedger ledger, PlayerItems player, double now = 0)
    {
        var lockouts = ledger.Lockouts.Where(pair => pair.Value > now).OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        if (player.Entries.Count == 0 && ledger.IsEmpty && lockouts.Count == 0) return new Dictionary<string, byte[]>();
        var containers = new JsonArray();
        foreach (var key in ledger.References.Order(StringComparer.Ordinal))
            containers.Add(new JsonObject { ["ref"] = key, ["stacks"] = Rows(ledger.Find(key)!.Entries) });
        var root = new JsonObject { ["version"] = CurrentVersion, ["player"] = Rows(player.Entries), ["containers"] = containers };
        WriteLedgerFlags(root, ledger);
        WriteCompanionRow(root, ledger);
        WriteHackRows(root, ledger, lockouts, now);
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(json) };
    }

    private static void WriteLedgerFlags(JsonObject root, ContainerLedger ledger)
    {
        if (ledger.Unlocked.Any()) root["unlocked"] = Keys(ledger.Unlocked);
        if (ledger.Locked.Any()) root["locked"] = Keys(ledger.Locked);
        if (ledger.BrokenLocks.Any()) root["brokenLocks"] = Keys(ledger.BrokenLocks);
        if (ledger.Opened.Any()) root["opened"] = Keys(ledger.Opened);
        if (ledger.Closed.Any()) root["closed"] = Keys(ledger.Closed);
        if (ledger.Taken.Any()) root["taken"] = Keys(ledger.Taken);
        if (ledger.Caught.Any()) root["caught"] = Keys(ledger.Caught);
        if (ledger.DeathLoot.Any()) root["deathLoot"] = Keys(ledger.DeathLoot);
        if (ledger.OutfitSeeded.Any()) root["outfitSeeded"] = Keys(ledger.OutfitSeeded);
        if (ledger.VendorSeeds.Any()) root["vendorSeeds"] = new JsonArray(ledger.VendorSeeds.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (JsonNode)new JsonObject { ["ref"] = pair.Key, ["hours"] = pair.Value }).ToArray());
        if (ledger.HeldReferences.Count > 0) root["heldReferences"] = new JsonArray(ledger.HeldReferences.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (JsonNode)new JsonObject { ["ref"] = pair.Key, ["holder"] = pair.Value.Holder, ["item"] = pair.Value.Item, ["count"] = pair.Value.Count }).ToArray());
    }

    private static void WriteCompanionRow(JsonObject root, ContainerLedger ledger)
    {
        if (ledger.Weapon is { } weapon)
            root["weapon"] = new JsonObject { ["key"] = weapon.Key, ["clip"] = weapon.Clip, ["drawn"] = weapon.Drawn, ["item"] = Rows([new ItemEntry(weapon.Key, weapon.Item, 1)])[0]!.DeepClone() };
        if (ledger.Throwable is { } thrown) root["throwable"] = Rows([thrown])[0]!.DeepClone();
        if (ledger.PowerArmor is { } armor) root["powerArmor"] = ArmorRow(armor);
        if (ledger.Wearers.Frames.Any()) root["armorWearers"] = new JsonArray(ledger.Wearers.Frames.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (JsonNode)new JsonObject { ["actor"] = pair.Key, ["frame"] = pair.Value }).ToArray());
        if (ledger.Wearers.SteppedOut.Any()) root["armorSteppedOut"] = Keys(ledger.Wearers.SteppedOut);
        if (ledger.Armor.Count > 0) root["worn"] = WornRows(ledger.Armor);
        WriteCompanionEntry(root, ledger);
    }

    private static void WriteCompanionEntry(JsonObject root, ContainerLedger ledger)
    {
        if (ledger.Companions.Current is { } companion)
        {
            var row = new JsonObject { ["ref"] = companion.RefKey, ["base"] = companion.BaseKey, ["state"] = companion.State.ToString(), ["distance"] = companion.Distance.ToString(), ["stance"] = companion.Stance.ToString() };
            if (companion.Affinity is { } affinity) row["affinity"] = affinity;
            if (companion.Spot is { } spot) row["spot"] = new JsonObject { ["cell"] = spot.Cell, ["x"] = spot.X, ["y"] = spot.Y, ["z"] = spot.Z };
            root["companions"] = new JsonArray(row);
        }
    }

    private static void WriteHackRows(JsonObject root, ContainerLedger ledger, List<KeyValuePair<string, double>> lockouts, double now)
    {
        if (lockouts.Count > 0) root["lockouts"] = new JsonArray(lockouts.Select(pair => (JsonNode)new JsonObject { ["ref"] = pair.Key, ["seconds"] = pair.Value - now }).ToArray());
    }

    private sealed class HeldState
    {
        public List<(string Ref, double Until)> Lockouts { get; } = [];
        public List<ItemEntry> Player { get; set; } = [];
        public List<(string Ref, List<ItemEntry> Stacks)> Containers { get; } = [];
        public List<string> Unlocked { get; } = [];
        public List<string> Locked { get; } = [];
        public List<string> BrokenLocks { get; } = [];
        public List<string> Opened { get; } = [];
        public List<string> Closed { get; } = [];
        public List<string> Taken { get; } = [];
        public List<string> Caught { get; } = [];
        public List<string> DeathLoot { get; } = [];
        public List<string> OutfitSeeded { get; } = [];
        public List<(string Ref, double Hours)> VendorSeeds { get; } = [];
        public List<(string Ref, (string Holder, string Item, int Count) Held)> References { get; } = [];
        public WeaponSave? Weapon { get; set; }
        public ItemEntry? Throwable { get; set; }
        public PowerArmorSave? Armor { get; set; }
        public List<(string Actor, string Frame)> Wearers { get; } = [];
        public List<string> SteppedOut { get; } = [];
        public List<EquippedArmor> Worn { get; set; } = [];
        public CompanionEntry? Companion { get; set; }
    }

    public static void Apply(IReadOnlyDictionary<string, byte[]> sections, ContainerLedger ledger, PlayerItems player, double now = 0)
    {
        var held = new HeldState();
        if (sections.TryGetValue(SectionName, out var payload)) ParseHeld(held, payload, now);
        CommitHeld(held, ledger, player);
    }

    private static void ParseHeld(HeldState held, byte[] payload, double now)
    {
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("container state is not an object");
            if ((int?)root["version"] != CurrentVersion) throw new FormatException("unsupported container state version");
            held.Player = Read(root["player"]);
            ReadContainers(root, held);
            ReadLedgerKeys(root, held);
            ReadVendorSeeds(root, held);
            ReadHeldReferences(root, held);
            held.Weapon = ReadWeapon(root["weapon"]);
            if (root["throwable"] is { } thrown) held.Throwable = Read(new JsonArray(thrown.DeepClone()))[0];
            if (root["powerArmor"] is { } armor) held.Armor = ReadArmor(armor);
            ReadArmorWearers(root, held);
            ReadKeys(root["armorSteppedOut"], held.SteppedOut, "armorSteppedOut");
            if (root["worn"] is { } worn) held.Worn = ReadWorn(worn);
            if (root["companions"] is { } companions) held.Companion = ReadCompanion(companions);
            ReadLockouts(root, held, now);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("container state is malformed: " + ex.Message, ex);
        }
    }

    private static void ReadContainers(JsonObject root, HeldState held)
    {
        foreach (var node in root["containers"] as JsonArray ?? throw new FormatException("container state has no containers"))
            held.Containers.Add((node?["ref"]?.GetValue<string>() ?? throw new FormatException("container row has no ref"), Read(node["stacks"])));
    }

    private static void ReadLedgerKeys(JsonObject root, HeldState held)
    {
        ReadKeys(root["unlocked"], held.Unlocked, "unlocked");
        ReadKeys(root["locked"], held.Locked, "locked");
        ReadKeys(root["brokenLocks"], held.BrokenLocks, "brokenLocks");
        ReadKeys(root["opened"], held.Opened, "opened");
        ReadKeys(root["closed"], held.Closed, "closed");
        ReadKeys(root["taken"], held.Taken, "taken");
        ReadKeys(root["caught"], held.Caught, "caught");
        ReadKeys(root["deathLoot"], held.DeathLoot, "deathLoot");
        ReadKeys(root["outfitSeeded"], held.OutfitSeeded, "outfitSeeded");
    }

    private static void ReadVendorSeeds(JsonObject root, HeldState held)
    {
        if (root["vendorSeeds"] is not { } seeds) return;
        foreach (var node in seeds as JsonArray ?? throw new FormatException("vendor seed list is malformed"))
        {
            var hours = node?["hours"]?.GetValue<double>();
            if (node?["ref"]?.GetValue<string>() is not { Length: > 0 } seedRef || hours is not >= 0 || !double.IsFinite(hours.Value)) throw new FormatException("vendor seed row is malformed");
            held.VendorSeeds.Add((seedRef, hours.Value));
        }
    }

    private static void ReadHeldReferences(JsonObject root, HeldState held)
    {
        if (root["heldReferences"] is not { } references) return;
        foreach (var node in references as JsonArray ?? throw new FormatException("held reference list is malformed"))
        {
            if (node?["count"]?.GetValue<int>() is not int count || count <= 0) throw new FormatException("held reference count is malformed");
            held.References.Add((Text(node["ref"], "held reference"), (Text(node["holder"], "holder"), Text(node["item"], "held item"), count)));
        }
    }

    private static WeaponSave? ReadWeapon(JsonNode? weapon)
    {
        if (weapon is null) return null;
        var key = Text(weapon["key"], "weapon key");
        var item = weapon["item"] is { } row ? Read(new JsonArray(row.DeepClone()))[0].State : ItemState.Plain;
        var clip = weapon["clip"]?.GetValue<int>() is { } value and >= 0 ? value : throw new FormatException("weapon clip is malformed");
        return new WeaponSave(key, clip, weapon["drawn"]?.GetValue<bool>() ?? false, item);
    }

    private static void ReadArmorWearers(JsonObject root, HeldState held)
    {
        if (root["armorWearers"] is not { } wearers) return;
        foreach (var node in wearers as JsonArray ?? throw new FormatException("armor wearer list is malformed"))
            held.Wearers.Add((Text(node?["actor"], "armor wearer"), Text(node?["frame"], "worn frame")));
    }

    private static void ReadLockouts(JsonObject root, HeldState held, double now)
    {
        if (root["lockouts"] is not { } lockouts) return;
        foreach (var node in lockouts as JsonArray ?? throw new FormatException("lockout list is malformed"))
        {
            var seconds = node?["seconds"]?.GetValue<double>();
            if (node?["ref"]?.GetValue<string>() is not { Length: > 0 } key || seconds is not > 0 || !double.IsFinite(seconds.Value)) throw new FormatException("lockout row is malformed");
            held.Lockouts.Add((key, now + seconds.Value));
        }
    }

    private static void CommitHeld(HeldState held, ContainerLedger ledger, PlayerItems player)
    {
        player.ReplaceEntries(held.Player);
        ledger.Reload(held.Containers);
        CommitFlags(held, ledger);
        CommitGear(held, ledger);
    }

    private static void CommitFlags(HeldState held, ContainerLedger ledger)
    {
        foreach (var key in held.Unlocked) ledger.MarkUnlocked(key, announce: false);
        foreach (var key in held.Locked) ledger.MarkLocked(key, announce: false);
        foreach (var key in held.BrokenLocks) ledger.MarkLockBroken(key, broken: true, announce: false);
        foreach (var (key, until) in held.Lockouts) ledger.LockOut(key, until);
    }

    private static void CommitGear(HeldState held, ContainerLedger ledger)
    {
        foreach (var key in held.Opened) ledger.SetOpened(key, true);
        foreach (var key in held.Closed) ledger.MarkClosed(key);
        foreach (var key in held.Taken) ledger.MarkTaken(key);
        foreach (var key in held.Caught) ledger.MarkCaught(key);
        foreach (var key in held.DeathLoot) ledger.MarkDeathLoot(key);
        foreach (var key in held.OutfitSeeded) ledger.MarkOutfitSeeded(key);
        foreach (var (key, hours) in held.VendorSeeds) ledger.MarkVendorSeeded(key, hours);
        foreach (var (key, item) in held.References) ledger.HeldReferences[key] = item;
        ledger.Weapon = held.Weapon;
        ledger.Throwable = held.Throwable;
        ledger.PowerArmor = held.Armor;
        foreach (var (actor, frame) in held.Wearers) ledger.Wearers.Enter(actor, frame);
        foreach (var actor in held.SteppedOut) ledger.Wearers.StepOut(actor);
        ledger.Armor = held.Worn;
        ledger.Companions.Restore(held.Companion);
    }

    private static JsonArray Keys(IEnumerable<string> keys) =>
        new(keys.Order(StringComparer.Ordinal).Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());

    private static string Text(JsonNode? node, string what) =>
        node?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException(what + " is malformed");

    private static void ReadKeys(JsonNode? node, List<string> into, string what)
    {
        if (node is null) return;
        foreach (var key in node as JsonArray ?? throw new FormatException(what + " list is malformed")) into.Add(Text(key, what + " row"));
    }

    private static JsonArray WornRows(IEnumerable<EquippedArmor> worn) =>
        new(worn.Select(piece =>
        {
            var row = (JsonObject)Rows([new ItemEntry(piece.Id, piece.State, 1)])[0]!.DeepClone();
            row["mask"] = piece.Mask;
            return (JsonNode)row;
        }).ToArray());

    private static List<EquippedArmor> ReadWorn(JsonNode node)
    {
        var worn = new List<EquippedArmor>();
        foreach (var row in node as JsonArray ?? throw new FormatException("worn armor list is malformed"))
        {
            var mask = row?["mask"]?.GetValue<uint>() ?? throw new FormatException("worn armor mask is malformed");
            var entry = Read(new JsonArray(row.DeepClone()))[0];
            worn.Add(new EquippedArmor(entry.Id, entry.State, mask));
        }
        return worn;
    }

    private static CompanionEntry? ReadCompanion(JsonNode node)
    {
        var rows = node as JsonArray ?? throw new FormatException("companion list is malformed");
        if (rows.Count > 1) throw new FormatException("companion list holds more than one companion");
        if (rows.Count == 0) return null;
        var row = rows[0];
        return new CompanionEntry(Text(row?["ref"], "companion ref"), Text(row?["base"], "companion base"), Choice<CompanionState>(row?["state"], "companion state"), Choice<CompanionDistance>(row?["distance"], "companion distance"), Choice<CompanionStance>(row?["stance"], "companion stance"), ReadAffinity(row), ReadSpot(row?["spot"]));
    }

    private static double? ReadAffinity(JsonNode? row)
    {
        if (row is not JsonObject entry || !entry.ContainsKey("affinity")) return null;
        if (entry["affinity"] is not JsonValue affinityValue) throw new FormatException("npc affinity is malformed");
        double value;
        try { value = affinityValue.GetValue<double>(); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { throw new FormatException("npc affinity is malformed", ex); }
        if (!double.IsFinite(value)) throw new FormatException("npc affinity is malformed");
        return value;
    }

    private static CompanionSpot? ReadSpot(JsonNode? node) => node is null ? null
        : new CompanionSpot(Text(node["cell"], "companion spot cell"), Coordinate(node["x"]), Coordinate(node["y"]), Coordinate(node["z"]));

    private static float Coordinate(JsonNode? node) =>
        node?.GetValue<float>() is { } value && float.IsFinite(value) ? value : throw new FormatException("companion spot is malformed");

    private static T Choice<T>(JsonNode? node, string what) where T : struct, Enum
    {
        var text = Text(node, what);
        if (!Enum.GetNames<T>().Contains(text)) throw new FormatException(what + " is malformed");
        return Enum.Parse<T>(text);
    }

    private static JsonObject ArmorRow(PowerArmorSave armor)
    {
        var frames = new JsonArray(armor.Frames.Select(frame =>
        {
            var row = new JsonObject { ["ref"] = frame.Ref, ["name"] = frame.Name, ["charge"] = frame.Charge };
            if (frame.Core is { } core) row["core"] = core;
            if (frame.Conditions is { } conditions) row["parts"] = new JsonArray(conditions.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
            if (frame.Pieces is { } pieces) row["pieces"] = new JsonArray(pieces.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
            if (frame.StationPieces is { } station) row["stationPieces"] = new JsonArray(station.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());
            if (frame.Base is { Length: > 0 } baseKey) row["base"] = baseKey;
            if (frame.Station is { Length: > 0 } stationKey) row["station"] = stationKey;
            if (frame.Placement is { } at) row["placement"] = new JsonObject { ["cell"] = at.Cell, ["x"] = at.X, ["y"] = at.Y, ["z"] = at.Z, ["yaw"] = at.Yaw };
            if (armor.FramePieceFacts is not null && armor.FramePieceFacts.TryGetValue(frame.Ref, out var facts))
                row["pieceFacts"] = new JsonObject(facts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, (JsonNode)new JsonArray(p.Value.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()))));
            return (JsonNode)row;
        }).ToArray());
        var root = new JsonObject { ["frames"] = frames };
        if (armor.Occupied is { } occupied) root["occupied"] = occupied;
        if (armor.LastWorn is { Length: > 0 } lastWorn) root["lastWorn"] = lastWorn;
        return root;
    }

    private static PowerArmorSave ReadArmor(JsonNode node)
    {
        var frames = new List<PowerArmorFrameSave>();
        var framePieceFacts = new Dictionary<string, IReadOnlyDictionary<string, double[]>>(StringComparer.Ordinal);
        foreach (var row in node["frames"] as JsonArray ?? throw new FormatException("power armor frames are malformed"))
        {
            var charge = row?["charge"]?.GetValue<double>() ?? throw new FormatException("power armor charge is malformed");
            var frameRef = Text(row["ref"], "frame ref");
            frames.Add(new PowerArmorFrameSave(frameRef, row["name"]?.GetValue<string>() ?? "", row["core"] is { } core ? Text(core, "frame core") : null, Math.Clamp(charge, 0, 1), ReadConditions(row["parts"]))
            {
                Pieces = ReadTexts(row["pieces"]),
                StationPieces = ReadTexts(row["stationPieces"]),
                Base = row["base"] is { } fa ? Text(fa, "frame base") : null,
                Station = row["station"] is { } fs ? Text(fs, "frame station") : null,
                Placement = ReadPlacement(row["placement"]),
            });
            if (ReadPieceFacts(row["pieceFacts"]) is { } facts) framePieceFacts[frameRef] = facts;
        }
        var occupied = node["occupied"] is { } held ? Text(held, "occupied frame") : null;
        if (occupied != null && !frames.Exists(frame => frame.Ref == occupied)) throw new FormatException("occupied frame is not in the frame list");
        var lastWorn = node["lastWorn"] is { } last ? Text(last, "last worn frame") : null;
        return new PowerArmorSave(occupied, frames) { FramePieceFacts = framePieceFacts.Count > 0 ? framePieceFacts : null, LastWorn = lastWorn };
    }

    private static PowerArmorPlacement? ReadPlacement(JsonNode? node)
    {
        if (node is not JsonObject row || row["cell"] is not JsonValue cell || !cell.TryGetValue<string>(out var key) || key.Length == 0) return null;
        return Number("x") is { } x && Number("y") is { } y && Number("z") is { } z && Number("yaw") is { } yaw ? new(key, x, y, z, yaw) : null;
        double? Number(string name) => row[name] is JsonValue value && value.TryGetValue<double>(out var v) && double.IsFinite(v) ? v : null;
    }

    private static double[]? ReadConditions(JsonNode? node)
    {
        if (node is not JsonArray { Count: PowerArmorParts.Count } array) return null;
        var values = new double[array.Count];
        for (var i = 0; i < values.Length; i++)
        {
            if (array[i] is not JsonValue value || !value.TryGetValue<double>(out var v) || !double.IsFinite(v)) return null;
            values[i] = Math.Clamp(v, -1, 1);
        }
        return values;
    }

    private static IReadOnlyDictionary<string, double[]>? ReadPieceFacts(JsonNode? node)
    {
        if (node is not JsonObject obj || obj.Count == 0) return null;
        var pieces = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var (key, value) in obj)
        {
            if (value is not JsonArray { Count: 2 } array
                || array[0] is not JsonValue healthValue || !healthValue.TryGetValue<double>(out var health) || !double.IsFinite(health) || health <= 0
                || array[1] is not JsonValue ratingValue || !ratingValue.TryGetValue<double>(out var rating) || !double.IsFinite(rating) || rating < 0)
                continue;
            pieces[key] = [health, rating];
        }
        return pieces.Count == 0 ? null : pieces;
    }

    private static string[]? ReadTexts(JsonNode? node)
    {
        if (node is not JsonArray) return null;
        var values = new string[node.AsArray().Count];
        for (var i = 0; i < values.Length; i++)
            if (node[i] is not JsonValue value || !value.TryGetValue<string>(out var text)) return null;
            else values[i] = text;
        return values;
    }

    private static JsonArray Rows(IEnumerable<ItemEntry> entries) =>
        new(entries.Select(entry =>
        {
            var row = new JsonObject { ["id"] = entry.Id, ["count"] = entry.Count };
            if (entry.State.Mods.Count > 0) row["mods"] = new JsonArray(entry.State.Mods.Select(mod => (JsonNode)JsonValue.Create(mod)!).ToArray());
            if (entry.State.Condition != ItemState.FullCondition) row["condition"] = entry.State.Condition;
            if (entry.State.Rank != 0) row["rank"] = entry.State.Rank;
            if (entry.State.CustomName is { } customName) row["customName"] = customName;
            if (entry.State.StolenOwner is { } stolenOwner) row["stolenOwner"] = stolenOwner;
            if (entry.State.Charge is { } charge) row["charge"] = charge;
            if (entry.State.Enchantment is { } enchantment) row["enchantment"] = enchantment;
            if (entry.State.IsQuestItem) row["questItem"] = true;
            if (entry.State.FromAlias is { } fromAlias) row["fromAlias"] = fromAlias;
            if (entry.State.ExtraAmmo is { } extraAmmo) row["extraAmmo"] = extraAmmo;
            if (entry.State.TextDisplayTokens is { } textDisplayTokens) row["textDisplayTokens"] = textDisplayTokens;
            return (JsonNode)row;
        }).ToArray());

    private static List<ItemEntry> Read(JsonNode? node)
    {
        var rows = node as JsonArray ?? throw new FormatException("stack list is missing");
        var entries = new List<ItemEntry>();
        foreach (var row in rows)
        {
            var id = row?["id"]?.GetValue<string>();
            var count = row?["count"]?.GetValue<int>();
            if (string.IsNullOrWhiteSpace(id) || count is not > 0) throw new FormatException("stack row is malformed");
            if (row!["mods"] is not null and not JsonArray) throw new FormatException("stack row mods is not a list");
            if (row["customName"] is not null and not JsonValue) throw new FormatException("stack row custom name is malformed");
            if (row["stolenOwner"] is not null and not JsonValue) throw new FormatException("stack row stolen owner is malformed");
            if (row["charge"] is not null and not JsonValue) throw new FormatException("stack row charge is malformed");
            if (row["enchantment"] is not null and not JsonValue) throw new FormatException("stack row enchantment is malformed");
            if (row["questItem"] is not null and not JsonValue) throw new FormatException("stack row quest item flag is malformed");
            if (row["fromAlias"] is not null and not JsonValue) throw new FormatException("stack row from alias is malformed");
            if (row["extraAmmo"] is not null and not JsonValue) throw new FormatException("stack row extra ammo is malformed");
            if (row["textDisplayTokens"] is not null and not JsonValue) throw new FormatException("stack row text display tokens are malformed");
            var mods = row["mods"] is JsonArray list ? list.Select(mod => mod?.GetValue<string>()).ToList() : [];
            if (mods.Any(string.IsNullOrWhiteSpace)) throw new FormatException("stack row has an empty mod");
            var condition = row["condition"]?.GetValue<double>() ?? ItemState.FullCondition;
            var rank = row["rank"]?.GetValue<int>() ?? 0;
            var customName = row["customName"]?.GetValue<string>();
            var stolenOwner = row["stolenOwner"]?.GetValue<string>();
            double? charge = row["charge"] is { } chargeNode ? chargeNode.GetValue<double>() : null;
            var enchantment = row["enchantment"]?.GetValue<string>();
            var isQuestItem = row["questItem"]?.GetValue<bool>() ?? false;
            var fromAlias = row["fromAlias"]?.GetValue<string>();
            int? extraAmmo = row["extraAmmo"] is { } ammoNode ? ammoNode.GetValue<int>() : null;
            var textDisplayTokens = row["textDisplayTokens"]?.GetValue<string>();
            if (!double.IsFinite(condition) || condition < 0 || condition > ItemState.FullCondition || rank < 0
                || (customName is not null && string.IsNullOrWhiteSpace(customName))
                || (stolenOwner is not null && string.IsNullOrWhiteSpace(stolenOwner))
                || (charge is { } c && (!double.IsFinite(c) || c < 0))
                || (enchantment is not null && string.IsNullOrWhiteSpace(enchantment))
                || (fromAlias is not null && string.IsNullOrWhiteSpace(fromAlias))
                || (extraAmmo is { } a && a < 0)
                || (textDisplayTokens is not null && string.IsNullOrWhiteSpace(textDisplayTokens))
                || mods.Distinct(StringComparer.OrdinalIgnoreCase).Count() != mods.Count)
                throw new FormatException("stack row instance data is invalid");
            entries.Add(new ItemEntry(id, new ItemState(mods!, condition, rank, customName, stolenOwner, charge, enchantment, isQuestItem, fromAlias, extraAmmo, textDisplayTokens), count.Value));
        }
        return entries;
    }
}
}
