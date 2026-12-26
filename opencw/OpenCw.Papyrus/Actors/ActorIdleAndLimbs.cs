namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum IdleMarkerState
{
    Disabled,
    Available,
    Occupied,
}

internal sealed record IdleMarkerSlot(int Index, bool Enabled, string? Occupant)
{
    public IdleMarkerState State => Occupant is not null ? IdleMarkerState.Occupied : Enabled ? IdleMarkerState.Available : IdleMarkerState.Disabled;
}

public sealed class IdleMarkerRuntime
{
    public const int MaxMarkers = 1024;
    public const int MaxSlots = 32;

    private sealed record Marker(string RefKey, string BaseFormKey, IdleMarkerSlot[] Slots);

    private readonly Dictionary<string, Marker> _markers = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _markers.Count;

    public bool Contains(string refKey) => _markers.ContainsKey(refKey);

    public int Occupied => _markers.Values.Sum(marker => marker.Slots.Count(slot => slot.Occupant is not null));

    public bool Register(string refKey, Radicle.Interop.IdleMarkerRecord record, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(record);
        int slots = record.AnimationCount is > 0 ? record.AnimationCount.Value : Math.Max(1, record.Idles.Count);
        return Register(refKey, record.Record.ToString(), slots, enabled);
    }

    public bool Register(string refKey, string baseFormKey, int slots, bool enabled = true)
    {
        if (string.IsNullOrWhiteSpace(refKey) || slots <= 0) return false;
        if (!_markers.ContainsKey(refKey) && _markers.Count >= MaxMarkers) return false;
        var count = Math.Min(slots, MaxSlots);
        _markers[refKey] = new Marker(refKey, baseFormKey ?? string.Empty,
            Enumerable.Range(0, count).Select(index => new IdleMarkerSlot(index, enabled, null)).ToArray());
        return true;
    }

    public bool SetEnabled(string refKey, int slot, bool enabled)
    {
        if (!_markers.TryGetValue(refKey, out var marker) || slot < 0 || slot >= marker.Slots.Length) return false;
        marker.Slots[slot] = marker.Slots[slot] with { Enabled = enabled };
        return true;
    }

    public IdleMarkerState StateOf(string? refKey, int slot) =>
        refKey is not null && _markers.TryGetValue(refKey, out var marker) && slot >= 0 && slot < marker.Slots.Length
            ? marker.Slots[slot].State
            : IdleMarkerState.Disabled;

    public string? OccupantOf(string? refKey, int slot) =>
        refKey is not null && _markers.TryGetValue(refKey, out var marker) && slot >= 0 && slot < marker.Slots.Length
            ? marker.Slots[slot].Occupant
            : null;

    public bool TryClaim(string refKey, int slot, string actorKey)
    {
        if (string.IsNullOrWhiteSpace(actorKey)) return false;
        if (!_markers.TryGetValue(refKey, out var marker) || slot < 0 || slot >= marker.Slots.Length) return false;
        var current = marker.Slots[slot];
        if (current.Occupant is not null) return string.Equals(current.Occupant, actorKey, StringComparison.OrdinalIgnoreCase);
        if (!current.Enabled) return false;
        marker.Slots[slot] = current with { Occupant = actorKey };
        return true;
    }

    public bool Release(string refKey, int slot)
    {
        if (!_markers.TryGetValue(refKey, out var marker) || slot < 0 || slot >= marker.Slots.Length) return false;
        if (marker.Slots[slot].Occupant is null) return false;
        marker.Slots[slot] = marker.Slots[slot] with { Occupant = null };
        return true;
    }

    public int ReleaseActor(string actorKey)
    {
        var released = 0;
        foreach (var marker in _markers.Values)
            for (var slot = 0; slot < marker.Slots.Length; slot++)
            {
                if (!string.Equals(marker.Slots[slot].Occupant, actorKey, StringComparison.OrdinalIgnoreCase)) continue;
                marker.Slots[slot] = marker.Slots[slot] with { Occupant = null };
                released++;
            }
        return released;
    }

    public void Clear() => _markers.Clear();
}


public enum ActorBodyPart
{
    Torso,
    Head,
    LeftArm,
    RightArm,
    LeftLeg,
    RightLeg,
}

public sealed record ActorBodyPartRule(ActorBodyPart Part, float DamageMultiplier = 1f, float HealthShare = 1f, string? ActorValue = null);

public sealed record ActorBodyPartCondition(float Fraction, bool Crippled = false)
{
    public static readonly ActorBodyPartCondition Intact = new(1f);
}

public interface IActorBodyPartSource
{
    IReadOnlyList<ActorBodyPartRule>? Rules(PapyrusOwnerId actor);
}

public sealed class ActorLimbs
{
    public const float MinHealthShare = 0.01f;

    private readonly Dictionary<(PapyrusOwnerId Owner, ActorBodyPart Part), ActorBodyPartCondition> _parts = new();
    private readonly Dictionary<(PapyrusOwnerId Owner, ActorBodyPart Part), ActorBodyPartRule> _ruleCache = new();
    private float _crippleFraction = 0f;

    private IActorBodyPartSource? _rules;

    public ActorLimbs(IActorBodyPartSource? rules = null) => _rules = rules;

    public void AttachRules(IActorBodyPartSource? rules)
    {
        _rules = rules;
        _ruleCache.Clear();
    }

    public Func<PapyrusOwnerId, bool>? IgnoresCrippling { get; set; }

    public event Action<PapyrusOwnerId, ActorBodyPart, bool, bool, string?>? CrippledChanged;

    public static string ActorValueNameOf(ActorBodyPart part)
    {
        if (part == ActorBodyPart.Head) return "PerceptionCondition";
        if (part == ActorBodyPart.Torso) return "EnduranceCondition";
        if (part == ActorBodyPart.LeftArm) return "LeftAttackCondition";
        if (part == ActorBodyPart.RightArm) return "RightAttackCondition";
        if (part == ActorBodyPart.LeftLeg) return "LeftMobilityCondition";
        if (part == ActorBodyPart.RightLeg) return "RightMobilityCondition";
        return "EnduranceCondition";
    }

    public float CrippleFraction
    {
        get => _crippleFraction;
        set => _crippleFraction = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
    }

    public int Hits { get; private set; }

    public int Crippled { get; private set; }

    public int Unruled { get; private set; }

    public int RuleFailures { get; private set; }

    public ActorBodyPartCondition Condition(PapyrusOwnerId owner, ActorBodyPart part) =>
        _parts.TryGetValue((owner, part), out var condition) ? condition : ActorBodyPartCondition.Intact;

    public IReadOnlyDictionary<ActorBodyPart, ActorBodyPartCondition> Parts(PapyrusOwnerId owner) =>
        _parts.Where(entry => entry.Key.Owner == owner).ToDictionary(entry => entry.Key.Part, entry => entry.Value);

    public bool Apply(PapyrusOwnerId owner, ActorBodyPart part, double damageFraction) =>
        Apply(owner, part, damageFraction, partDamageAlreadyMultiplied: false);

    public bool Apply(PapyrusOwnerId owner, ActorBodyPart part, double damageFraction, bool partDamageAlreadyMultiplied)
    {
        if (!double.IsFinite(damageFraction) || damageFraction <= 0) return false;
        Hits++;
        var rule = Find(owner, part);
        if (rule is null) Unruled++;
        var before = Condition(owner, part);
        if (before.Crippled || before.Fraction <= _crippleFraction) return false;
        var share = rule is null ? 1f : Math.Clamp(Finite(rule.HealthShare), MinHealthShare, 1f);
        var ruleMultiplier = rule is { } known && float.IsFinite(known.DamageMultiplier) && known.DamageMultiplier >= 0 ? known.DamageMultiplier : 1f;
        var multiplier = partDamageAlreadyMultiplied ? 1f : ruleMultiplier;
        var fraction = (float)Math.Clamp(before.Fraction - damageFraction * multiplier / share, 0d, 1d);
        var crippled = fraction <= _crippleFraction && !Ignores(owner);
        _parts[(owner, part)] = new ActorBodyPartCondition(fraction, crippled);
        if (crippled)
        {
            Crippled++;
            CrippledChanged?.Invoke(owner, part, false, true, rule?.ActorValue);
        }
        else if (before.Fraction > 0.5f && fraction <= 0.5f)
        {
            CrippledChanged?.Invoke(owner, part, true, true, rule?.ActorValue);
        }
        return crippled;
    }

    public bool Heal(PapyrusOwnerId owner, ActorBodyPart part, double healFraction)
    {
        if (!IsFinite(healFraction) || healFraction <= 0) return false;
        var before = Condition(owner, part);
        if (before.Fraction >= 1f) return false;
        var fraction = (float)Math.Clamp(before.Fraction + healFraction, 0d, 1d);
        var crippled = before.Crippled && fraction <= _crippleFraction;
        _parts[(owner, part)] = new ActorBodyPartCondition(fraction, crippled);
        var uncrippled = before.Crippled && !crippled && !Ignores(owner);
        if (uncrippled) CrippledChanged?.Invoke(owner, part, false, false, Find(owner, part)?.ActorValue);
        return uncrippled;
    }

    public bool CureAll(PapyrusOwnerId owner)
    {
        var keys = _parts.Keys.Where(key => key.Owner == owner).ToList();
        if (keys.Count == 0) return false;
        var anyCrippled = false;
        foreach (var key in keys)
        {
            if (_parts[key].Crippled)
            {
                anyCrippled = true;
                CrippledChanged?.Invoke(owner, key.Part, false, false, Find(owner, key.Part)?.ActorValue);
            }
            _parts[key] = ActorBodyPartCondition.Intact;
        }
        return anyCrippled;
    }

    public void Reset(PapyrusOwnerId owner)
    {
        foreach (var key in _parts.Keys.Where(key => key.Owner == owner).ToList()) _parts.Remove(key);
        foreach (var key in _ruleCache.Keys.Where(key => key.Owner == owner).ToList()) _ruleCache.Remove(key);
    }

    public void Clear()
    {
        _parts.Clear();
        _ruleCache.Clear();
    }

    public IReadOnlyList<(string OwnerKey, ActorBodyPart Part, float Fraction, bool Crippled)> Capture() =>
        _parts.OrderBy(entry => entry.Key.Owner.Key, StringComparer.Ordinal)
            .ThenBy(entry => entry.Key.Part)
            .Select(entry => (entry.Key.Owner.Key, entry.Key.Part, entry.Value.Fraction, entry.Value.Crippled))
            .ToArray();

    public void Restore(IReadOnlyList<(string OwnerKey, ActorBodyPart Part, float Fraction, bool Crippled)> rows)
    {
        var owners = rows.Select(row => row.OwnerKey).Distinct(StringComparer.Ordinal).ToHashSet();
        foreach (var key in _parts.Keys.Where(k => owners.Contains(k.Owner.Key)).ToList()) _parts.Remove(key);
        foreach (var (ownerKey, part, fraction, crippled) in rows.DistinctBy(row => (row.OwnerKey, row.Part)))
        {
            var clamped = float.IsFinite(fraction) ? Math.Clamp(fraction, 0f, 1f) : 0f;
            var owner = PapyrusOwnerId.FromKey(ownerKey);
            if (owner is { } parsed) _parts[(parsed, part)] = new ActorBodyPartCondition(clamped, crippled && clamped <= _crippleFraction);
        }
    }

    public void ReplaceOwner(PapyrusOwnerId owner, IReadOnlyDictionary<ActorBodyPart, ActorBodyPartCondition> parts)
    {
        foreach (var key in _parts.Keys.Where(k => k.Owner == owner).ToList()) _parts.Remove(key);
        foreach (var (part, condition) in parts)
        {
            var clamped = float.IsFinite(condition.Fraction) ? Math.Clamp(condition.Fraction, 0f, 1f) : 0f;
            _parts[(owner, part)] = new ActorBodyPartCondition(clamped, clamped <= _crippleFraction);
        }
    }

    private ActorBodyPartRule? Find(PapyrusOwnerId owner, ActorBodyPart part)
    {
        if (_ruleCache.TryGetValue((owner, part), out var cached)) return cached;
        if (_rules is null) return null;
        try
        {
            var rule = _rules.Rules(owner)?.FirstOrDefault(rule => rule.Part == part);
            if (rule is not null) _ruleCache[(owner, part)] = rule;
            return rule;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RuleFailures++;
            return null;
        }
    }

    private bool Ignores(PapyrusOwnerId owner) => IgnoresCrippling?.Invoke(owner) == true;

    private static bool IsFinite(double value) => double.IsFinite(value);

    private static float Finite(float? value) =>
        value is { } number && float.IsFinite(number) && number > 0 ? number : 1f;
}

public readonly record struct ActorHitFlags(bool PowerAttack, bool SneakAttack, bool BashAttack, bool HitBlocked);

public sealed record ActorHit(
    PapyrusOwnerId? Aggressor,
    PapyrusOwnerId? Source,
    PapyrusOwnerId? Projectile,
    ActorHitFlags Flags = default,
    ActorBodyPart? Part = null,
    double DamageFraction = 0,
    bool PartDamageAlreadyMultiplied = false);

public sealed class ActorHitEvents
{
    public const string OnHit = "OnHit";

    private readonly ActorEventFamilies _families;
    private readonly ActorLimbs _limbs;

    public ActorHitEvents(ActorEventFamilies families, ActorLimbs? limbs = null)
    {
        _families = families;
        _limbs = limbs ?? new ActorLimbs();
    }

    public ActorLimbs Limbs => _limbs;

    public int Hits { get; private set; }

    public int Crippled { get; private set; }

    public ActorEventReport Hit(PapyrusOwnerId victim, ActorHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        Hits++;
        if (hit.Part is { } part && _limbs.Apply(victim, part, hit.DamageFraction, hit.PartDamageAlreadyMultiplied)) Crippled++;
        var arguments = new[]
        {
            Reference(hit.Aggressor),
            Reference(hit.Source),
            Reference(hit.Projectile),
            PapyrusValue.FromBool(hit.Flags.PowerAttack),
            PapyrusValue.FromBool(hit.Flags.SneakAttack),
            PapyrusValue.FromBool(hit.Flags.BashAttack),
            PapyrusValue.FromBool(hit.Flags.HitBlocked),
        };
        return _families.Deliver(victim, new ActorEvent(OnHit, ActorEventPath.DirectOwner, null, arguments));
    }

    private static PapyrusValue Reference(PapyrusOwnerId? owner) =>
        owner is { } identity ? PapyrusValue.FromObject(new EngineObjectReference(identity)) : PapyrusValue.None;
}
}
