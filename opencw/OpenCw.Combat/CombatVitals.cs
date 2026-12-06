namespace OpenCommonwealth.Services.Combat
{
using global::System;

public sealed class PlayerVitalsTarget(PlayerVitals vitals) : IEffectTarget
{
    public bool IsDead => vitals.Health <= 0;

    public bool Tracks(string actorValue) => actorValue is VitalsActorValues.Health or VitalsActorValues.ActionPoints or VitalsActorValues.Rads;

    public bool Change(string actorValue, double amount)
    {
        if (IsDead || !double.IsFinite(amount) || !Tracks(actorValue)) return false;
        if (actorValue == VitalsActorValues.Rads)
        {
            var beforeRads = vitals.Rads;
            vitals.AddRads(-amount);
            return vitals.Rads != beforeRads;
        }
        var health = actorValue == VitalsActorValues.Health;
        var before = health ? vitals.Health : vitals.ActionPoints;
        if (health) vitals.AddHealth(amount);
        else vitals.AddActionPoints(amount);
        return (health ? vitals.Health : vitals.ActionPoints) != before;
    }
}

public static class PlayerHealth
{
    public static PlayerVitals? Current { get; private set; }

    private static VitalsSnapshot? _pending;
    private static double _defaultMaxHealth;
    private static double _defaultMaxActionPoints;
    private static double? _defaultEndurance;

    public static VitalsSnapshot? Snapshot => Current?.Capture() ?? _pending;

    public static void ApplySnapshot(VitalsSnapshot? snapshot, int level = 1)
    {
        _pending = Current is null ? snapshot : null;
        if (Current is { } current)
        {
            if (snapshot is null) current.ResetToFull(_defaultEndurance is { } endurance ? MaxHealthFor(endurance, level) : _defaultMaxHealth, _defaultMaxActionPoints);
            else current.Restore(snapshot);
        }
    }

    public static IEffectTarget? Target => Current is { } vitals ? new PlayerVitalsTarget(vitals) : null;

    public static PlayerVitals? Attach(double maxHealth, double health, double maxActionPoints, double actionPoints)
    {
        if (!double.IsFinite(maxHealth) || maxHealth <= 0 || !double.IsFinite(health) || health <= 0)
        {
            Current = null;
            return null;
        }
        _defaultMaxHealth = maxHealth;
        _defaultMaxActionPoints = maxActionPoints;
        _defaultEndurance = null;
        Current = new PlayerVitals(maxHealth, health, maxActionPoints, actionPoints);
        if (_pending is { } saved)
        {
            Current.Restore(saved);
            _pending = null;
        }
        return Current;
    }

    public static double MaxHealthFor(double endurance, int level) =>
        Math.Floor(80 + 5 * endurance + (2.5 + endurance / 2) * (Math.Max(1, level) - 1));

    public static double MaxActionPointsFor(double agility) => 60 + 10 * agility;

    public static PlayerVitals? EnsureFrom(Func<string, double?> stored, int level = 1)
    {
        if (Current is { } held) return held;
        if (stored(VitalsActorValues.Health) is not { } health || !double.IsFinite(health) || health <= 0)
        {
            if (_pending is { BaseMaxHealth: > 0 } saved)
                return Attach(saved.BaseMaxHealth, saved.BaseMaxHealth, saved.BaseMaxActionPoints, saved.BaseMaxActionPoints);
            return null;
        }
        var actionPoints = stored(VitalsActorValues.ActionPoints) ?? 0;
        var endurance = stored("Endurance");
        var validEndurance = endurance is { } value && double.IsFinite(value) && value > 0 ? value : (double?)null;
        var maxHealth = validEndurance is { } baseEndurance ? MaxHealthFor(baseEndurance, level) : health;
        var maxActionPoints = stored("Agility") is { } agility && double.IsFinite(agility) && agility > 0 ? MaxActionPointsFor(agility) : actionPoints;
        var attached = Attach(maxHealth, maxHealth, maxActionPoints, maxActionPoints);
        if (attached is not null) _defaultEndurance = validEndurance;
        return attached;
    }

    public static void Detach()
    {
        Current = null;
        _pending = null;
    }
}

/* Constraint: main thread only; Step reports true once per death and re-arms when health is back above zero. */
public sealed class PlayerDeathWatch
{
    private bool _shown;

    public bool Step(PlayerVitals? vitals, Func<bool> show)
    {
        if (vitals is null || vitals.Health > 0)
        {
            _shown = false;
            return false;
        }
        if (_shown) return false;
        return _shown = show();
    }

    public void Rearm() => _shown = false;
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public sealed class PlayerLimbs
{
    private readonly Dictionary<LimbKind, LimbCondition> _limbs = new();

    public static PlayerLimbs Current { get; } = new();

    public event Action? Changed;

    public LimbCondition? Get(LimbKind limb) => _limbs.TryGetValue(limb, out var condition) ? condition : null;

    public void Set(LimbKind limb, double fraction, bool crippled = false)
    {
        if (!double.IsFinite(fraction)) return;
        var clamped = Math.Clamp(fraction, 0, 1);
        var condition = new LimbCondition(clamped, crippled && clamped <= 0);
        if (_limbs.TryGetValue(limb, out var held) && held == condition) return;
        _limbs[limb] = condition;
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<LimbKind, LimbCondition> All => _limbs;

    public void ReplaceAll(IReadOnlyDictionary<LimbKind, LimbCondition> limbs)
    {
        _limbs.Clear();
        foreach (var (limb, condition) in limbs)
        {
            var clamped = Math.Clamp(double.IsFinite(condition.Fraction) ? condition.Fraction : 0, 0, 1);
            _limbs[limb] = new LimbCondition(clamped, condition.Crippled && clamped <= 0);
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_limbs.Count == 0) return;
        _limbs.Clear();
        Changed?.Invoke();
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
public enum Vital
{
    Health,
    ActionPoints,
    Rads,
}

public readonly record struct ActiveBuff(string ActorValue, double Amount, double Left);

public readonly record struct PendingHeal(double Rate, double Left, Vital Target);

public sealed record VitalsSnapshot(double BaseMaxHealth, double BaseMaxActionPoints, double Health, double ActionPoints, double Rads, IReadOnlyList<PendingHeal> Heals, IReadOnlyList<ActiveBuff> Buffs);

public sealed class PlayerVitals
{
    public PlayerVitals(double maxHealth, double health, double maxActionPoints, double actionPoints)
    {
        _maxHealth = Clean(maxHealth);
        _maxActionPoints = Clean(maxActionPoints);
        Health = Math.Min(Clean(health), MaxHealth);
        ActionPoints = Math.Min(Clean(actionPoints), MaxActionPoints);
    }

    private double _maxHealth;
    private double _maxActionPoints;
    private readonly List<Heal> _heals = [];
    private readonly List<ActiveBuff> _buffs = [];

    private readonly record struct Heal(double Rate, double Left, Vital Target);

    public event Action? Changed;

    public double Health { get; private set; }

    public double MaxHealth => Math.Max(0, _maxHealth + Buff(VitalsActorValues.Health));

    public double ActionPoints { get; private set; }

    public double MaxActionPoints => Math.Max(0, _maxActionPoints + Buff(VitalsActorValues.ActionPoints));

    public double Rads { get; private set; }

    public IReadOnlyList<ActiveBuff> Buffs => _buffs;

    public VitalsSnapshot Capture() =>
        new(_maxHealth, _maxActionPoints, Health, ActionPoints, Rads, _heals.Select(heal => new PendingHeal(heal.Rate, heal.Left, heal.Target)).ToList(), [.. _buffs]);

    public void Restore(VitalsSnapshot snapshot)
    {
        _maxHealth = Clean(snapshot.BaseMaxHealth);
        _maxActionPoints = Clean(snapshot.BaseMaxActionPoints);
        _buffs.Clear();
        _heals.Clear();
        foreach (var buff in snapshot.Buffs)
            if (!string.IsNullOrWhiteSpace(buff.ActorValue) && double.IsFinite(buff.Amount) && buff.Amount != 0 && double.IsFinite(buff.Left) && buff.Left > 0) _buffs.Add(buff);
        foreach (var heal in snapshot.Heals)
            if (double.IsFinite(heal.Rate) && heal.Rate != 0 && (heal.Rate > 0 || heal.Target == Vital.Rads) && double.IsFinite(heal.Left) && heal.Left > 0 && Enum.IsDefined(heal.Target)) _heals.Add(new Heal(heal.Rate, heal.Left, heal.Target));
        Rads = Clean(snapshot.Rads);
        Health = Math.Min(Clean(snapshot.Health), MaxHealth);
        ActionPoints = Math.Min(Clean(snapshot.ActionPoints), MaxActionPoints);
        Changed?.Invoke();
    }

    public void ResetToFull(double maxHealth, double maxActionPoints)
    {
        _maxHealth = Clean(maxHealth);
        _maxActionPoints = Clean(maxActionPoints);
        ResetToFull();
    }

    public void ResetToFull()
    {
        _buffs.Clear();
        _heals.Clear();
        Rads = 0;
        Health = MaxHealth;
        ActionPoints = MaxActionPoints;
        Changed?.Invoke();
    }

    public double Buff(string actorValue) => _buffs.Where(buff => string.Equals(buff.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)).Sum(buff => buff.Amount);

    public void AddHealth(double amount) => Move(Health, amount, MaxHealth, v => Health = v);

    public void AddActionPoints(double amount) => Move(ActionPoints, amount, MaxActionPoints, v => ActionPoints = v);

    public void AddRads(double amount)
    {
        if (!double.IsFinite(amount)) return;
        var next = Math.Max(0, Rads + amount);
        if (!double.IsFinite(next) || next == Rads) return;
        Rads = next;
        Changed?.Invoke();
    }

    public double PendingHealth => Pending(Vital.Health);

    public double PendingRads => Pending(Vital.Rads);

    public double RadsRate => _heals.Where(heal => heal.Target == Vital.Rads && heal.Rate > 0).Sum(heal => heal.Rate);

    private double Pending(Vital target) => _heals.Where(heal => heal.Target == target).Sum(heal => heal.Rate * heal.Left);

    public void QueueHeal(double total, double seconds) => Queue(total, seconds, Vital.Health);

    public void QueueActionPoints(double total, double seconds) => Queue(total, seconds, Vital.ActionPoints);

    public void QueueRads(double total, double seconds) => Queue(total, seconds, Vital.Rads);

    private void Queue(double total, double seconds, Vital target)
    {
        if (!double.IsFinite(total) || total == 0 || (total < 0 && target != Vital.Rads) || !double.IsFinite(seconds) || seconds <= 0) return;
        _heals.Add(new Heal(total / seconds, seconds, target));
        Changed?.Invoke();
    }

    public void AddBuff(string actorValue, double amount, double seconds)
    {
        if (!double.IsFinite(amount) || amount == 0 || !double.IsFinite(seconds) || seconds <= 0) return;
        _buffs.Add(new ActiveBuff(actorValue, amount, seconds));
        Changed?.Invoke();
    }

    public void Tick(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0 || (_heals.Count == 0 && _buffs.Count == 0)) return;
        ExpireBuffs(dt);
        if (Health <= 0) { _heals.Clear(); return; }
        var gain = 0d;
        var points = 0d;
        var rads = 0d;
        for (var i = _heals.Count - 1; i >= 0; i--)
        {
            var step = Math.Min(dt, _heals[i].Left);
            var amount = _heals[i].Rate * step;
            if (_heals[i].Target == Vital.ActionPoints) points += amount;
            else if (_heals[i].Target == Vital.Rads) rads += amount;
            else gain += amount;
            if (_heals[i].Left - step <= 0) _heals.RemoveAt(i);
            else _heals[i] = _heals[i] with { Left = _heals[i].Left - step };
        }
        AddHealth(gain);
        AddActionPoints(points);
        AddRads(rads);
    }

    private void ExpireBuffs(double dt)
    {
        if (_buffs.Count == 0) return;
        for (var i = _buffs.Count - 1; i >= 0; i--)
        {
            if (_buffs[i].Left - dt <= 0) _buffs.RemoveAt(i);
            else _buffs[i] = _buffs[i] with { Left = _buffs[i].Left - dt };
        }
        Health = Math.Min(Health, MaxHealth);
        ActionPoints = Math.Min(ActionPoints, MaxActionPoints);
        Changed?.Invoke();
    }

    public void SpendActionPoints(double cost)
    {
        if (double.IsFinite(cost) && cost > 0) Move(ActionPoints, -cost, MaxActionPoints, v => ActionPoints = v);
    }

    private void Move(double current, double amount, double max, Action<double> set)
    {
        if (!double.IsFinite(amount)) return;
        var next = Math.Clamp(current + amount, 0, max);
        if (next == current) return;
        set(next);
        Changed?.Invoke();
    }

    private static double Clean(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System.Text;
using global::System.Text.Json;
using global::System.Text.Json.Nodes;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public sealed record VitalsSave(VitalsSnapshot? Vitals, IReadOnlyDictionary<LimbKind, LimbCondition> Limbs);

public static class PlayerVitalsSave
{
    public const string SectionName = "player.vitals.json";
    public const int CurrentVersion = 2;

    public static IReadOnlyDictionary<string, byte[]> Sections(VitalsSnapshot? vitals, PlayerLimbs limbs)
    {
        if (vitals is null && limbs.All.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = CurrentVersion };
        if (vitals is { } snapshot)
        {
            root["baseMaxHealth"] = snapshot.BaseMaxHealth;
            root["baseMaxActionPoints"] = snapshot.BaseMaxActionPoints;
            root["health"] = snapshot.Health;
            root["actionPoints"] = snapshot.ActionPoints;
            root["rads"] = snapshot.Rads;
            root["heals"] = new JsonArray(snapshot.Heals.Select(heal => (JsonNode)new JsonObject { ["rate"] = heal.Rate, ["left"] = heal.Left, ["target"] = heal.Target.ToString() }).ToArray());
            root["buffs"] = new JsonArray(snapshot.Buffs.Select(buff => (JsonNode)new JsonObject { ["value"] = buff.ActorValue, ["amount"] = buff.Amount, ["left"] = buff.Left }).ToArray());
        }
        root["limbs"] = new JsonArray(limbs.All.OrderBy(pair => pair.Key)
            .Select(pair => (JsonNode)new JsonObject { ["limb"] = pair.Key.ToString(), ["fraction"] = pair.Value.Fraction, ["crippled"] = pair.Value.Crippled }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static VitalsSave? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player vitals are not an object");
            if (root["version"]?.GetValue<int>() != CurrentVersion) throw new FormatException("player vitals have an unknown version");
            VitalsSnapshot? vitals = null;
            var hasVitals = new[] { "baseMaxHealth", "baseMaxActionPoints", "health", "actionPoints", "rads", "heals", "buffs" }.Any(root.ContainsKey);
            if (hasVitals)
            {
                var heals = (root["heals"] as JsonArray ?? throw new FormatException("player vitals need a heals list")).Select(node =>
                    new PendingHeal(Number(node, "rate"), Number(node, "left"), Enum.TryParse<Vital>(node?["target"]?.GetValue<string>(), out var target) && Enum.IsDefined(target) ? target : throw new FormatException("a heal has an unknown target"))).ToList();
                var buffs = (root["buffs"] as JsonArray ?? throw new FormatException("player vitals need a buffs list")).Select(node =>
                    new ActiveBuff(node?["value"]?.GetValue<string>() ?? throw new FormatException("a buff has no actor value"), Number(node, "amount"), Number(node, "left"))).ToList();
                vitals = new VitalsSnapshot(NonNegative(root, "baseMaxHealth"), NonNegative(root, "baseMaxActionPoints"), Number(root, "health"), Number(root, "actionPoints"), Number(root, "rads"), heals, buffs);
            }
            var limbs = new Dictionary<LimbKind, LimbCondition>();
            foreach (var node in root["limbs"] as JsonArray ?? throw new FormatException("player vitals need a limbs list"))
            {
                if (!Enum.TryParse<LimbKind>(node?["limb"]?.GetValue<string>(), out var limb) || !Enum.IsDefined(limb)) throw new FormatException("a limb is unknown");
                limbs[limb] = new LimbCondition(Number(node, "fraction"), node?["crippled"]?.GetValue<bool>() ?? false);
            }
            return new VitalsSave(vitals, limbs);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or ArgumentException)
        {
            throw new FormatException("player vitals are malformed", ex);
        }
    }

    public static void Apply(VitalsSave? save, PlayerVitals? vitals, PlayerLimbs limbs)
    {
        if (save is null)
        {
            vitals?.ResetToFull();
            limbs.Clear();
            return;
        }
        if (save.Vitals is { } snapshot) vitals?.Restore(snapshot);
        else vitals?.ResetToFull();
        limbs.ReplaceAll(save.Limbs);
    }

    private static double NonNegative(JsonNode? node, string name) =>
        Number(node, name) is var value && value >= 0 ? value : throw new FormatException($"player vitals need a non-negative number '{name}'");

    private static double Number(JsonNode? node, string name) =>
        node?[name]?.GetValue<double>() is { } value && double.IsFinite(value) ? value : throw new FormatException($"player vitals need a finite number '{name}'");
}
}
