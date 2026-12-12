namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed class CarryWeightReading(Func<IReadOnlyList<InventoryStack>> stacks, Func<IItemRecords?> items)
{
    private string? _held;
    private double? _weight;

    public double? Weight
    {
        get
        {
            var now = stacks();
            var key = string.Join('|', now.Select(stack => stack.Id + "*" + stack.Count));
            if (key == _held && _weight.HasValue) return _weight;
            _held = key;
            _weight = items() is { } records ? PlayerStatusFacts.Weight(now, records) : null;
            return _weight;
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::OpenCommonwealth.Services.Combat;

public sealed class LivePipBoyStatus(PlayerVitals? vitals, Func<int?> level, Func<double?> actionPoints, Func<double?> maxActionPoints,
                                     Func<double?>? levelProgress = null, Func<double?>? carryWeight = null, Func<long?>? caps = null,
                                     Func<DateTime?>? worldTime = null, Func<string?>? location = null) : IPipBoyStatusSource
{
    public double? Health => vitals?.Health;

    public double? MaxHealth => vitals?.MaxHealth;

    public double? PendingHealthGain => vitals?.PendingHealth;

    public int? Level => level();

    public double? LevelProgress => levelProgress?.Invoke();

    public double? ActionPoints => actionPoints();

    public double? MaxActionPoints => maxActionPoints();

    public double? CarryWeight => carryWeight?.Invoke();

    public double? CarryCapacity => null;

    public long? Caps => caps?.Invoke();

    public DateTime? WorldTime => worldTime?.Invoke();

    public string? Location => location?.Invoke();
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Combat;

public interface IPlayerStatusSource
{
    string? PlayerName { get; }

    double? Health { get; }

    double? MaxHealth { get; }

    double? PendingHealthGain { get; }

    double? Radiation { get; }

    IReadOnlyList<DamageTotal>? DamageTotals { get; }

    IReadOnlyList<DamageTotal>? ResistTotals { get; }

    AidSupply? Stimpak { get; }

    AidSupply? RadAway { get; }

    IReadOnlyList<EffectSource> Effects { get; }

    IReadOnlyList<SpecialEntry> Special { get; }

    IReadOnlyList<OwnedPerk> Perks { get; }

    bool ReadOnly { get; }

    LimbCondition? Limb(LimbKind limb);
}

public sealed class LivePlayerStatus(IReadOnlyList<OwnedPerk>? perks = null, Func<AidKind, AidSupply?>? aid = null, PlayerVitals? vitals = null,
    IReadOnlyList<SpecialEntry>? special = null, PlayerLimbs? limbs = null, IMagicEffectRecords? magic = null) : IPlayerStatusSource
{
    public string? PlayerName => null;

    public double? Health => vitals?.Health;

    public double? MaxHealth => vitals?.MaxHealth;

    public double? PendingHealthGain => vitals?.PendingHealth;

    public double? Radiation => vitals is { Rads: > 0 } held ? held.RadiatedFraction : null;

    public IReadOnlyList<DamageTotal>? DamageTotals => null;

    public IReadOnlyList<DamageTotal>? ResistTotals => null;

    public AidSupply? Stimpak => aid?.Invoke(AidKind.Stimpak);

    public AidSupply? RadAway => aid?.Invoke(AidKind.RadAway);

    public IReadOnlyList<EffectSource> Effects => StatusEffectFeed.Of(vitals, magic);

    public IReadOnlyList<SpecialEntry> Special { get; } = special ?? [];

    public IReadOnlyList<OwnedPerk> Perks { get; } = perks ?? [];

    public bool ReadOnly => aid is null;

    public LimbCondition? Limb(LimbKind limb) => limbs?.Get(limb);
}

public static class StatusEffectFeed
{
    public static IReadOnlyList<EffectSource> Of(PlayerVitals? vitals, IMagicEffectRecords? records)
    {
        if (vitals is null) return [];
        var grouped = new Dictionary<string, List<EffectLine>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var row in vitals.ActiveEffects)
            Add(grouped, order, row, records?.Label(row.Effect) ?? row.Effect);
        return order.Select(key => new EffectSource(0, key, grouped[key])).ToArray();
    }

    private static void Add(Dictionary<string, List<EffectLine>> grouped, List<string> order, StatusEffectRow row, string label)
    {
        if (!grouped.TryGetValue(row.Source, out var lines))
        {
            lines = [];
            grouped[row.Source] = lines;
            order.Add(row.Source);
        }
        lines.Add(new EffectLine(label, row.Magnitude, false, row.RemainingSeconds));
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public static class PlayerPerkRows
{
    public static IReadOnlyList<OwnedPerk> FromRanks(IReadOnlyDictionary<string, int> ranks) =>
        ranks.Where(pair => pair.Value > 0)
             .OrderBy(pair => pair.Key, StringComparer.Ordinal)
             .Select(pair => new OwnedPerk(pair.Key, pair.Key, pair.Value, []))
             .ToArray();

    public static IReadOnlyList<OwnedPerk> Named(IEnumerable<OwnedPerk> perks) =>
        perks.Where(perk => !string.IsNullOrWhiteSpace(perk.Name) && !string.Equals(perk.Name, perk.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Core;

public static class PlayerSpecialRows
{
    public static readonly IReadOnlyList<string> Ids =
        ["Strength", "Perception", "Endurance", "Charisma", "Intelligence", "Agility", "Luck"];

    public static Func<string, double?> LiveOr(IActorStateService? actors, string player, Func<string, string> valueKey, Func<string, double?> fallback) =>
        id => actors is not null && actors.TryGetActorValue(player, valueKey(id), out var entry) ? entry.CurrentValue : fallback(id);

    public static IReadOnlyList<SpecialEntry> Build(Func<string, double?> stored)
    {
        var rows = new List<SpecialEntry>(Ids.Count);
        foreach (var id in Ids)
        {
            if (stored(id) is not { } value || !double.IsFinite(value) || value <= 0) return [];
            rows.Add(new SpecialEntry(id, id, value));
        }
        return rows;
    }

    public static IReadOnlyList<SpecialEntry> WithSpent(IReadOnlyList<SpecialEntry> stored, IReadOnlyList<int> spent)
    {
        if (stored.Count != Ids.Count || spent.Count != Ids.Count) return stored;
        var rows = new SpecialEntry[stored.Count];
        for (var i = 0; i < rows.Length; i++)
            rows[i] = stored[i] with { Value = Effective(Ids[i], stored[i].Value, spent) };
        return rows;
    }

    public static double Effective(string id, double stored, IReadOnlyList<int> spent)
    {
        var i = -1;
        for (var k = 0; k < Ids.Count; k++) if (Ids[k] == id) i = k;
        return i < 0 || spent.Count != Ids.Count ? stored : Math.Clamp(Math.Round(stored) + spent[i], 1, 10);
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;

public static class PlayerStatusFacts
{
    public const string ActionPointsKey = "fact:ap";
    public const string WeaponKey = "fact:weapon";
    public const string ArmorKeyPrefix = "fact:armor:";
    public const string WeightKey = "fact:weight";

    public static IReadOnlyList<StatusRow> Build(IEnumerable<InventoryStack> stacks, IItemRecords items, PlayerEquipment? equipment,
                                                 double? actionPoints, double? maxActionPoints)
    {
        var rows = new List<StatusRow>();
        if (actionPoints is { } ap && maxActionPoints is { } max && double.IsFinite(ap) && double.IsFinite(max) && max > 0)
            rows.Add(new StatusRow(ActionPointsKey, "Action points", Whole(Math.Clamp(ap, 0, max)) + "/" + Whole(max)));
        if (equipment?.Weapon is { } weapon)
            rows.Add(new StatusRow(WeaponKey, "Weapon", NameOf(items, weapon.Id)));
        if (equipment is not null)
            foreach (var worn in equipment.Armor)
                rows.Add(new StatusRow(ArmorKeyPrefix + worn.Id, "Armor", NameOf(items, worn.Id)));
        if (Weight(stacks, items) is { } weight)
            rows.Add(new StatusRow(WeightKey, "Carry weight", weight.ToString("0.##", CultureInfo.InvariantCulture)));
        return rows;
    }

    public static double? Weight(IEnumerable<InventoryStack> stacks, IItemRecords items)
    {
        var total = 0.0;
        foreach (var stack in stacks.Where(stack => stack.Count > 0))
        {
            if (items.Find(stack.Id)?.Weight is not { } weight || !double.IsFinite(weight))
                return null;
            total += weight * stack.Count;
        }
        return total;
    }

    private static string NameOf(IItemRecords items, string id) => items.Find(id)?.Name is { Length: > 0 } name ? name : id;

    private static string Whole(double value) => Math.Floor(value).ToString("0", CultureInfo.InvariantCulture);
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed class RecordPlayerStatusSource : IPlayerStatusSource
{
    public const int MaxPerkRanks = 16;
    public const string DescriptionPath = "PERK\\Description";
    public const string NextPerkPath = "PERK\\NextPerk";

    private readonly IPlayerStatusSource _live;
    private readonly IRecordReader _reader;
    private readonly Described<SpecialEntry> _special;
    private readonly Described<OwnedPerk> _perks;

    public RecordPlayerStatusSource(IPlayerStatusSource live, IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(reader);
        _live = live;
        _reader = reader;
        _special = new SpecialDescriptions(this);
        _perks = new PerkDescriptions(this);
    }

    public string? PlayerName => _live.PlayerName;

    public double? Health => _live.Health;

    public double? MaxHealth => _live.MaxHealth;

    public double? PendingHealthGain => _live.PendingHealthGain;

    public double? Radiation => _live.Radiation;

    public IReadOnlyList<DamageTotal>? DamageTotals => _live.DamageTotals;

    public IReadOnlyList<DamageTotal>? ResistTotals => _live.ResistTotals;

    public AidSupply? Stimpak => _live.Stimpak;

    public AidSupply? RadAway => _live.RadAway;

    public IReadOnlyList<EffectSource> Effects => _live.Effects;

    public bool ReadOnly => _live.ReadOnly;

    public IReadOnlyList<SpecialEntry> Special => _special.Get();

    public IReadOnlyList<OwnedPerk> Perks => _perks.Get();

    public LimbCondition? Limb(LimbKind limb) => _live.Limb(limb);

    private SpecialEntry DescribeSpecial(SpecialEntry entry)
    {
        if (Resolve(entry.Id, "AVIF") is not { } id)
            return entry;
        return entry with { Name = _reader.Name(id) ?? entry.Name };
    }

    private OwnedPerk DescribePerk(OwnedPerk perk)
    {
        if (Resolve(perk.Id, "PERK") is not { } id)
            return perk;
        var ranks = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (string? step = id; step is not null && ranks.Count < MaxPerkRanks && seen.Add(step);)
        {
            ranks.Add(_reader.Text(step, DescriptionPath) ?? string.Empty);
            step = RecordKey.TryParse(_reader.Scalar(step, NextPerkPath), out var plugin, out var local) && local != 0 ? RecordKey.Format(plugin, local) : null;
        }
        return perk with
        {
            Name = _reader.Name(id) ?? perk.Name,
            RankDescriptions = ranks.Any(text => text.Length > 0) ? ranks : perk.RankDescriptions,
        };
    }

    private string? Resolve(string id, string signature)
    {
        if (RecordKey.TryParse(id, out _, out _))
            return _reader.Signature(id) == signature ? id : null;
        return _reader.FindEditorId(id, signature);
    }

    private sealed class SpecialDescriptions(RecordPlayerStatusSource owner) : Described<SpecialEntry>
    {
        protected override IReadOnlyList<SpecialEntry> Live => owner._live.Special;

        protected override SpecialEntry Describe(SpecialEntry entry) => owner.DescribeSpecial(entry);
    }

    private sealed class PerkDescriptions(RecordPlayerStatusSource owner) : Described<OwnedPerk>
    {
        protected override IReadOnlyList<OwnedPerk> Live => owner._live.Perks;

        protected override OwnedPerk Describe(OwnedPerk entry) => owner.DescribePerk(entry);
    }

    private abstract class Described<T>
    {
        protected abstract IReadOnlyList<T> Live { get; }

        protected abstract T Describe(T entry);

        private T[]? _source;
        private IReadOnlyList<T>? _result;

        public IReadOnlyList<T> Get()
        {
            var current = Live;
            if (_result is null || !current.SequenceEqual(_source!))
            {
                _source = current.ToArray();
                _result = _source.Select(Describe).ToArray();
            }
            return _result;
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Trade;

public sealed record EquippedWeapon(string Id, ItemState State);

public sealed class PlayerEquipment
{
    private readonly List<EquippedArmor> _armor = new();

    public event Action? Changed;

    public event Action? ArmorChanged;

    public EquippedWeapon? Weapon { get; private set; }

    public IReadOnlyList<EquippedArmor> Armor => _armor;

    public bool IsEquipped(string id) =>
        (Weapon is { } weapon && Same(weapon.Id, id)) || _armor.Exists(worn => Same(worn.Id, id));

    public bool IsEquipped(string id, ItemState state) =>
        (Weapon is { } weapon && Same(weapon.Id, id) && weapon.State.Equals(state))
        || _armor.Exists(worn => Same(worn.Id, id) && worn.State.Equals(state));

    public void SetWeapon(string id, ItemState state)
    {
        if (Weapon is { } weapon && Same(weapon.Id, id) && weapon.State.Equals(state)) return;
        Weapon = new EquippedWeapon(id, state);
        Changed?.Invoke();
    }

    public bool ClearWeapon()
    {
        var had = Weapon is not null;
        Weapon = null;
        if (had) Changed?.Invoke();
        return had;
    }

    public IReadOnlyList<EquippedArmor> Wear(string id, ItemState state, uint mask)
    {
        var before = _armor.ToArray();
        var displaced = WearQuietly(id, state, mask);
        Changed?.Invoke();
        NotifyIfArmorChanged(before);
        return displaced;
    }

    public void Restore(IEnumerable<EquippedArmor> worn, PlayerItems items)
    {
        var before = _armor.ToArray();
        _armor.Clear();
        foreach (var piece in worn) WearQuietly(piece.Id, piece.State, piece.Mask);
        ReconcileQuietly(items);
        Changed?.Invoke();
        NotifyIfArmorChanged(before);
    }

    public bool Remove(string id)
    {
        if (_armor.RemoveAll(worn => Same(worn.Id, id)) == 0) return false;
        Changed?.Invoke();
        ArmorChanged?.Invoke();
        return true;
    }

    public bool Remove(string id, ItemState state)
    {
        if (_armor.RemoveAll(worn => Same(worn.Id, id) && worn.State.Equals(state)) == 0) return false;
        Changed?.Invoke();
        ArmorChanged?.Invoke();
        return true;
    }

    public void Reconcile(PlayerItems items)
    {
        var before = _armor.ToArray();
        if (ReconcileQuietly(items)) Changed?.Invoke();
        NotifyIfArmorChanged(before);
    }

    public void Clear()
    {
        var had = Weapon is not null || _armor.Count > 0;
        var hadArmor = _armor.Count > 0;
        Weapon = null;
        _armor.Clear();
        if (had) Changed?.Invoke();
        if (hadArmor) ArmorChanged?.Invoke();
    }

    private void NotifyIfArmorChanged(EquippedArmor[] before)
    {
        if (!before.SequenceEqual(_armor)) ArmorChanged?.Invoke();
    }

    private IReadOnlyList<EquippedArmor> WearQuietly(string id, ItemState state, uint mask)
    {
        var displaced = _armor.Where(worn => (worn.Mask & mask) != 0 || (Same(worn.Id, id) && worn.State.Equals(state))).ToArray();
        foreach (var worn in displaced) _armor.Remove(worn);
        _armor.Add(new EquippedArmor(id, state, mask));
        return displaced;
    }

    private bool ReconcileQuietly(PlayerItems items)
    {
        var changed = false;
        if (Weapon is { } weapon && items.CountOf(weapon.Id, weapon.State) == 0)
        {
            Weapon = null;
            changed = true;
        }
        return _armor.RemoveAll(worn => items.CountOf(worn.Id, worn.State) == 0) > 0 || changed;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
}
