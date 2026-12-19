namespace OpenCommonwealth.Services.Combat
{
using global::System.Text;
using global::System.Text.Json;
using global::System.Text.Json.Nodes;
public readonly record struct ControllerActionSnapshot(float ActionPoints, float RecoveryDelay, bool Exhausted);

public static class ControllerActionSave
{
    public const string SectionName = "player.controller-ap.json";
    private const int Version = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(ControllerActionSnapshot? snapshot)
    {
        if (snapshot is not { } state) return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = Version, ["actionPoints"] = state.ActionPoints, ["recoveryDelay"] = state.RecoveryDelay, ["exhausted"] = state.Exhausted };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static ControllerActionSnapshot? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("controller action state is not an object");
            if (root["version"]?.GetValue<int>() != Version) throw new FormatException("controller action state has an unknown version");
            var ap = root["actionPoints"]?.GetValue<float>() ?? throw new FormatException("controller action points are missing");
            var delay = root["recoveryDelay"]?.GetValue<float>() ?? throw new FormatException("controller action recovery delay is missing");
            var exhausted = root["exhausted"]?.GetValue<bool>() ?? throw new FormatException("controller exhaustion state is missing");
            if (!float.IsFinite(ap) || ap < 0 || !float.IsFinite(delay) || delay < 0) throw new FormatException("controller action state must be finite and non-negative");
            return new ControllerActionSnapshot(ap, delay, exhausted);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("controller action state is malformed", ex);
        }
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
public enum EffectKind
{
    Damage,
    Restore,
}

public sealed record EffectSpec(TrackedActorValue ActorValue, EffectKind Kind, double Amount, double DurationSeconds = 0)
{
    public DamageType? Resist { get; init; }
}

public sealed record EffectOutcome(bool Accepted, string? Reason);

public sealed class EffectApplier
{
    private readonly List<Running> _running = [];

    public int Active => _running.Count;

    public EffectOutcome Apply(IEffectTarget target, EffectSpec spec)
    {
        if (Refusal(target, spec) is { } reason) return new EffectOutcome(false, reason);
        var total = spec.Kind == EffectKind.Damage ? -spec.Amount : spec.Amount;
        if (spec.DurationSeconds == 0)
            return target.Change(spec.ActorValue, total, spec.Resist) ? new EffectOutcome(true, null) : new EffectOutcome(false, "target unchanged");
        _running.Add(new Running(target, spec, total));
        return new EffectOutcome(true, null);
    }

    public void Clear() => _running.Clear();

    public void Tick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0) return;
        for (var i = _running.Count - 1; i >= 0; i--)
        {
            var effect = _running[i];
            if (effect.Target.IsDead || effect.Advance(seconds)) _running.RemoveAt(i);
        }
    }

    private static string? Refusal(IEffectTarget target, EffectSpec spec)
    {
        if (spec.ActorValue == TrackedActorValue.None) return "no actor value";
        if (!double.IsFinite(spec.Amount) || spec.Amount <= 0) return "amount is not a positive number";
        if (!double.IsFinite(spec.DurationSeconds) || spec.DurationSeconds < 0) return "duration is not a non-negative number";
        if (target.IsDead) return "target is dead";
        return target.Tracks(spec.ActorValue) ? null : "actor value not tracked";
    }

    private sealed class Running(IEffectTarget target, EffectSpec spec, double total)
    {
        private double _elapsed;
        private double _delivered;

        public IEffectTarget Target => target;

        public bool Advance(double seconds)
        {
            var duration = spec.DurationSeconds;
            _elapsed = Math.Min(duration, _elapsed + seconds);
            var due = _elapsed >= duration ? total : total * (_elapsed / duration);
            var slice = due - _delivered;
            _delivered = due;
            if (slice != 0) target.Change(spec.ActorValue, slice, spec.Resist);
            return _elapsed >= duration;
        }
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
public sealed record ExplosionTarget(string Id, double Distance, double Resistance = 0);

public sealed record ExplosionHit(string TargetId, double Falloff, double MitigatedDamage, double Force, EffectSpec? Effect, bool Knockdown = false);

public sealed record BlastImpulse(double DirectionX, double DirectionY, double DirectionZ, double Force);

public sealed record ExplosionCameraEffects(double ShakeStrength, double ShakeSeconds, string? ImageSpaceModifier, double ImageSpaceWeight);

public sealed record ProximityMineConfig(double ArmDelaySeconds, double TriggerRadius);

public static class ExplosionDelivery
{
    public static double FalloffAt(ExplosionInfo explosion, double distance)
    {
        if (explosion is null) return 0;
        if (!double.IsFinite(distance) || distance < 0) return 0;
        var outer = (double)explosion.Radii.OuterRadius;
        if (!double.IsFinite(outer) || outer <= 0) return 0;
        if (distance >= outer) return 0;
        var inner = double.IsFinite(explosion.Radii.InnerRadius) ? Math.Max(0.0, explosion.Radii.InnerRadius) : 0.0;
        if (distance <= inner) return 1.0;
        return 1.0 - (distance - inner) / (outer - inner);
    }

    public static BlastImpulse? ImpulseAt(ExplosionInfo explosion, double dx, double dy, double dz, double distance, KnockbackSettings? knockback = null)
    {
        if (explosion is null) return null;
        if (!double.IsFinite(distance) || distance < 0 || distance >= explosion.Radii.OuterRadius) return null;
        if (!double.IsFinite(explosion.Blast.Force) || explosion.Blast.Force <= 0) return null;
        var length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (!double.IsFinite(length) || length <= 0) return null;
        var forceMax = knockback?.ForceMaxValue ?? KnockbackSettings.Default.ForceMaxValue;
        var force = Math.Min(explosion.Blast.Force * FalloffAt(explosion, distance), forceMax);
        if (force <= 0) return null;
        return new BlastImpulse(dx / length, dy / length, dz / length, force);
    }

    public static ExplosionCameraEffects CameraEffectsAt(ExplosionInfo explosion, double distance, KnockbackSettings? knockback = null)
    {
        if (explosion is null || !double.IsFinite(distance) || distance < 0) return new ExplosionCameraEffects(0, 0, null, 0);
        return new ExplosionCameraEffects(ShakeStrength(explosion, distance), knockback?.TimeSecondsValue ?? KnockbackSettings.Default.TimeSecondsValue, ImageSpaceAt(explosion, distance), ImageSpaceWeightAt(explosion, distance));
    }

    private static double ShakeStrength(ExplosionInfo explosion, double distance)
    {
        if (distance >= explosion.Radii.OuterRadius) return 0;
        return FalloffAt(explosion, distance);
    }

    private static string? ImageSpaceAt(ExplosionInfo explosion, double distance)
    {
        if (explosion.ImageSpace is not { } imageSpace) return null;
        if (!double.IsFinite(imageSpace.Radius) || imageSpace.Radius <= 0) return null;
        if (distance >= imageSpace.Radius) return null;
        return string.IsNullOrEmpty(imageSpace.Modifier) ? null : imageSpace.Modifier;
    }

    private static double ImageSpaceWeightAt(ExplosionInfo explosion, double distance)
    {
        if (ImageSpaceAt(explosion, distance) is null) return 0;
        return 1.0 - distance / explosion.ImageSpace!.Value.Radius;
    }

    public static IReadOnlyList<ExplosionHit> ResolveHits(ExplosionInfo explosion, IReadOnlyList<ExplosionTarget> targets, ArmorMitigationCurve? curve = null, DamageMitigationSettings? settings = null)
    {
        var hits = new List<ExplosionHit>();
        if (explosion is null || targets is null) return hits;
        foreach (var target in targets)
        {
            if (target is null) continue;
            var falloff = FalloffAt(explosion, target.Distance);
            if (falloff <= 0) continue;
            var raw = explosion.Blast.Damage * falloff;
            var mitigated = settings is { HasCurve: true }
                ? raw * DamageResistanceCurve.Multiplier(raw, target.Resistance, settings)
                : ArmorMitigation.Mitigate(raw, target.Resistance, curve);
            var force = float.IsFinite(explosion.Blast.Force) && explosion.Blast.Force > 0 ? explosion.Blast.Force * falloff : 0;
            var effect = mitigated > 0 ? new EffectSpec(TrackedActorValue.Health, EffectKind.Damage, mitigated) : null;
            var knockdown = force > 0 && StaggerMagnitudeRules.ReactionFor(explosion.Blast.StaggerMagnitude) == HitReaction.KnockedDown;
            hits.Add(new ExplosionHit(target.Id, falloff, mitigated, force, effect, knockdown));
        }
        return hits;
    }
}

public sealed class ProximityMineState(ProximityMineConfig config)
{
    private readonly ProximityMineConfig _config = config ?? new ProximityMineConfig(0, 0);

    public bool Armed { get; private set; }

    public bool Detonated { get; private set; }

    public bool Disarmed { get; private set; }

    public double ElapsedSeconds { get; private set; }

    public bool Disarm()
    {
        if (Detonated || Disarmed) return false;
        Disarmed = true;
        Armed = false;
        return true;
    }

    public bool Advance(double deltaSeconds, double nearestTargetDistance)
    {
        if (Detonated || Disarmed) return false;
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0) ElapsedSeconds += deltaSeconds;
        if (!Armed && ElapsedSeconds >= ArmDelay) Armed = true;
        if (!Armed) return false;
        if (!double.IsFinite(nearestTargetDistance) || nearestTargetDistance < 0) return false;
        if (nearestTargetDistance > TriggerRadius) return false;
        Detonated = true;
        return true;
    }

    private double ArmDelay =>
        double.IsFinite(_config.ArmDelaySeconds) && _config.ArmDelaySeconds > 0 ? _config.ArmDelaySeconds : 0;

    private double TriggerRadius =>
        double.IsFinite(_config.TriggerRadius) && _config.TriggerRadius > 0 ? _config.TriggerRadius : 0;
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
public sealed record ExplosionBlast
{
    public ExplosionBlast(float damage, float force, uint flags = 0, int staggerMagnitude = 0)
    {
        Damage = damage;
        Force = force;
        Flags = flags;
        StaggerMagnitude = staggerMagnitude;
    }

    public float Damage { get; }
    public float Force { get; }
    public uint Flags { get; }
    public int StaggerMagnitude { get; }
}

public readonly record struct ExplosionRadii
{
    public ExplosionRadii(float innerRadius, float outerRadius)
    {
        InnerRadius = innerRadius;
        OuterRadius = outerRadius;
    }

    public float InnerRadius { get; }
    public float OuterRadius { get; }
}

public readonly record struct ExplosionImageSpace
{
    public ExplosionImageSpace(float radius = 0, string? modifier = null)
    {
        Radius = radius;
        Modifier = modifier;
    }

    public float Radius { get; }
    public string? Modifier { get; }
}

public sealed record ExplosionInfo
{
    public ExplosionInfo(ExplosionBlast blast, ExplosionRadii radii, ExplosionImageSpace? imageSpace = null)
    {
        Blast = blast;
        Radii = radii;
        ImageSpace = imageSpace;
    }

    public ExplosionBlast Blast { get; }
    public ExplosionRadii Radii { get; }
    public ExplosionImageSpace? ImageSpace { get; }
    public float Damage => Blast.Damage;
    public float Force => Blast.Force;
    public float InnerRadius => Radii.InnerRadius;
    public float OuterRadius => Radii.OuterRadius;
    public uint Flags => Blast.Flags;
    public int StaggerMagnitude => Blast.StaggerMagnitude;
    public float ImageSpaceRadius => ImageSpace?.Radius ?? 0f;
    public string? ImageSpaceModifier => ImageSpace?.Modifier;
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using Vec3 = global::System.Numerics.Vector3;
public readonly record struct ProjectileFlagMasks(uint Gravity, uint Proximity, uint Timer, uint Explosive, uint Mine, uint CanBePickedUp)
{
    public static ProjectileFlagMasks None => new(0, 0, 0, 0, 0, 0);

    public static bool Has(uint flags, uint mask) => mask != 0 && (flags & mask) != 0;
}

public sealed record ThrowVelocity
{
    public Vec3 Velocity { get; init; }

    public ThrowVelocity(Vec3 velocity) => Velocity = velocity;

    public static ThrowVelocity? Solve(Vec3 origin, Vec3 target, ProjectileInfo projectile) =>
        ThrowVelocitySolver.Solve(origin, target, projectile);
}

internal static class ThrowVelocitySolver
{
    private sealed record ThrowGeometry(Vec3 Delta, double Horizontal, double Vertical, Vec3 HorizontalDirection);

    public static ThrowVelocity? Solve(Vec3 origin, Vec3 target, ProjectileInfo projectile)
    {
        ArgumentNullException.ThrowIfNull(projectile);
        if (!Finite(origin) || !Finite(target)) return null;
        var speed = projectile.Speed;
        if (!double.IsFinite(speed) || speed <= 0) return null;
        if (Geometry(origin, target) is not { } geometry) return null;
        var gravity = GravityOf(projectile);
        if (gravity == 0) return StraightThrow(geometry.Delta, speed);
        if (geometry.Horizontal <= 1e-6) return VerticalThrow(geometry.Vertical, speed);
        return BallisticThrow(geometry, gravity, speed);
    }

    private static ThrowGeometry? Geometry(Vec3 origin, Vec3 target)
    {
        var delta = target - origin;
        var horizontal = Math.Sqrt((double)delta.X * delta.X + (double)delta.Z * delta.Z);
        var vertical = (double)delta.Y;
        if (horizontal <= 1e-6 && Math.Abs(vertical) <= 1e-6) return null;
        var direction = horizontal > 1e-6 ? new Vec3(delta.X / (float)horizontal, 0, delta.Z / (float)horizontal) : Vec3.Zero;
        return new ThrowGeometry(delta, horizontal, vertical, direction);
    }

    private static double GravityOf(ProjectileInfo projectile) =>
        projectile.HasGravity && double.IsFinite(projectile.Gravity) && projectile.Gravity > 0 ? projectile.Gravity : 0;

    private static ThrowVelocity? StraightThrow(Vec3 delta, double speed)
    {
        var aim = Vec3.Normalize(delta);
        return Finite(aim) ? new ThrowVelocity(aim * (float)speed) : null;
    }

    private static ThrowVelocity VerticalThrow(double vertical, double speed) =>
        new(new Vec3(0, (float)(vertical > 0 ? speed : -speed), 0));

    private static ThrowVelocity? BallisticThrow(ThrowGeometry geometry, double gravity, double speed)
    {
        var speedSquared = speed * speed;
        var discriminant = speedSquared * speedSquared - gravity * (gravity * geometry.Horizontal * geometry.Horizontal + 2 * geometry.Vertical * speedSquared);
        if (!double.IsFinite(discriminant)) return null;
        if (discriminant < 0) return UnreachableThrow(geometry, speed);
        var tanTheta = (speedSquared - Math.Sqrt(discriminant)) / (gravity * geometry.Horizontal);
        var cosTheta = 1 / Math.Sqrt(1 + tanTheta * tanTheta);
        var velocity = geometry.HorizontalDirection * (float)(speed * cosTheta) + Vec3.UnitY * (float)(speed * tanTheta * cosTheta);
        return Finite(velocity) ? new ThrowVelocity(velocity) : null;
    }

    private static ThrowVelocity? UnreachableThrow(ThrowGeometry geometry, double speed)
    {
        var shortest = Math.Sqrt(geometry.Horizontal * geometry.Horizontal + geometry.Vertical * geometry.Vertical);
        if (shortest <= 0 || !double.IsFinite(shortest)) return null;
        var theta = 0.5 * (Math.PI * 0.5 + Math.Atan2(geometry.Vertical, geometry.Horizontal));
        var velocity = geometry.HorizontalDirection * (float)(speed * Math.Cos(theta)) + Vec3.UnitY * (float)(speed * Math.Sin(theta));
        return Finite(velocity) ? new ThrowVelocity(velocity) : null;
    }

    private static bool Finite(Vec3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

public sealed class BallisticProjectile
{
    private Vec3 _position;
    private Vec3 _velocity;
    private double _age;

    public BallisticProjectile(Vec3 position, Vec3 velocity, ProjectileInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        _position = Finite(position) ? position : Vec3.Zero;
        _velocity = Finite(velocity) ? velocity : Vec3.Zero;
        Info = info;
    }

    public ProjectileInfo Info { get; }

    public Vec3 Position => _position;

    public Vec3 Velocity => _velocity;

    public double AgeSeconds => _age;

    public bool Landed { get; private set; }

    public bool Detonated { get; private set; }

    public bool ExpiredByRange => Info.Range > 0 && double.IsFinite(Info.Range) && Travelled >= Info.Range;

    public double Travelled { get; private set; }

    public bool CanBePickedUp => Info.CanBePickedUp && !Detonated;

    public bool AwaitingTimer => Landed && !Detonated && TimerPending;

    private bool TimerPending =>
        Info.HasTimer && Info.TimerSeconds > 0 && double.IsFinite(Info.TimerSeconds) && _age < Info.TimerSeconds;

    public bool Advance(double deltaSeconds)
    {
        if (Detonated) return false;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0) return false;
        if (Landed) return AdvanceLanded(deltaSeconds);
        var previous = _position;
        var gravity = Info.HasGravity && double.IsFinite(Info.Gravity) && Info.Gravity > 0 ? Info.Gravity : 0;
        _velocity = new Vec3(_velocity.X, _velocity.Y - (float)(gravity * deltaSeconds), _velocity.Z);
        _position += _velocity * (float)deltaSeconds;
        _age += deltaSeconds;
        Travelled += Vec3.Distance(previous, _position);
        if (TimerExpired)
        {
            Detonated = true;
            return true;
        }
        if (ExpiredByRange)
        {
            Landed = true;
            if (Info.HasExplosion)
            {
                Detonated = true;
                return true;
            }
        }
        return false;
    }

    private bool TimerExpired =>
        Info.HasTimer && Info.TimerSeconds > 0 && double.IsFinite(Info.TimerSeconds) && _age >= Info.TimerSeconds;

    private bool AdvanceLanded(double deltaSeconds)
    {
        if (!TimerPending) return false;
        _age += deltaSeconds;
        if (!TimerExpired) return false;
        Detonated = true;
        return true;
    }

    public void SnapTo(Vec3 position)
    {
        if (Finite(position)) _position = position;
    }

    private static bool Finite(Vec3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public bool Impact()
    {
        if (Detonated || Landed) return false;
        Landed = true;
        if (Info.IsMine) return false;
        if (TimerExpired)
        {
            Detonated = true;
            return true;
        }
        if (Info.HasTimer && Info.TimerSeconds > 0 && double.IsFinite(Info.TimerSeconds)) return false;
        if (!Info.HasExplosion) return false;
        Detonated = true;
        return true;
    }
}

}

namespace OpenCommonwealth.Services.Combat
{
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public sealed record HazardPlan(IReadOnlyList<EffectSpec> Specs, IReadOnlyList<string> Skipped);

public static class HazardDamage
{
    public static HazardPlan Plan(HazardInfo hazard, int ticks, IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records)
    {
        var specs = new List<EffectSpec>();
        var skipped = new List<string>();
        if (ticks <= 0 || !double.IsFinite(hazard.TargetInterval) || hazard.TargetInterval <= 0) return new HazardPlan(specs, ["no ticks"]);
        foreach (var effect in effects)
        {
            if (Refusal(effect, records) is { } reason) { skipped.Add($"{records.Label(effect.EffectId)}: {reason}"); continue; }
            var target = records.Of(effect.EffectId)!.ActorValue == TrackedActorValue.Rads ? TrackedActorValue.Rads : TrackedActorValue.Health;
            specs.Add(new EffectSpec(target, EffectKind.Damage, effect.Magnitude * hazard.TargetInterval * ticks) { Resist = DamageResistanceCurve.TypeOfResist(records.Of(effect.EffectId)!.ResistActorValue) });
        }
        return new HazardPlan(specs, skipped);
    }

    public static int Apply(EffectApplier applier, IEffectTarget target, HazardPlan plan)
    {
        var accepted = 0;
        foreach (var spec in plan.Specs)
            if (applier.Apply(target, spec).Accepted) accepted++;
        return accepted;
    }

    public static string? Refusal(ConsumableEffect effect, IMagicEffectRecords records)
    {
        if (effect.Conditional) return "conditional effect";
        if (!double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) return "magnitude is not a positive number";
        if (records.Of(effect.EffectId) is not { } info) return "magic effect unreadable";
        if (info.Conditions != 0) return "magic effect has its own conditions";
        if (info.Archetype != MagicEffectKind.ValueModifier) return "archetype not evidenced";
        if ((info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) == 0) return "not hostile or detrimental";
        return info.ActorValue is TrackedActorValue.Health or TrackedActorValue.Rads ? null : "actor value not tracked";
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using Vec3 = global::System.Numerics.Vector3;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public sealed record HazardVictim(Vec3 Position, bool IsPlayer, IEffectTarget Target);

public sealed record HazardSpawn(int? Id, IReadOnlyList<string> Skipped);

public sealed class HazardField
{
    public const double RadiusUnitFo4Units = 1.0;
    public const int Capacity = 64;

    private sealed record Live(HazardInfo Info, Vec3 Position, HazardPlan PerTick);

    private sealed class Group
    {
        public HazardSchedule Schedule { get; } = new();
        public Dictionary<int, Live> Hazards { get; } = [];
    }

    private readonly IMagicEffectRecords _records;
    private readonly double _unitsPerMeter;
    private readonly Dictionary<string, Group> _groups = new(System.StringComparer.OrdinalIgnoreCase);
    private readonly EffectApplier _applier = new();

    public HazardField(IMagicEffectRecords records, double unitsPerMeter)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (!double.IsFinite(unitsPerMeter) || unitsPerMeter <= 0) throw new ArgumentOutOfRangeException(nameof(unitsPerMeter));
        _records = records;
        _unitsPerMeter = unitsPerMeter;
    }

    public int Count => _groups.Values.Sum(group => group.Hazards.Count);

    public bool Contains(string baseKey, int id) =>
        _groups.TryGetValue(baseKey, out var group) && group.Hazards.ContainsKey(id);

    public double RadiusMeters(HazardInfo info) =>
        !float.IsFinite(info.Radius) || info.Radius <= 0 ? 0.0 : info.Radius * RadiusUnitFo4Units / _unitsPerMeter;

    public HazardSpawn Spawn(string baseKey, HazardInfo info, Vec3 position, IReadOnlyList<ConsumableEffect> effects)
    {
        var perTick = HazardDamage.Plan(info, 1, effects, _records);
        if (RadiusMeters(info) <= 0 || perTick.Specs.Count == 0 || Count >= Capacity || string.IsNullOrWhiteSpace(baseKey)) return new HazardSpawn(null, perTick.Skipped);
        var existing = _groups.TryGetValue(baseKey, out var found) ? found : null;
        var target = existing ?? new Group();
        if (target.Schedule.Add(info) is not { } id) return new HazardSpawn(null, perTick.Skipped);
        if (existing is null) _groups[baseKey] = target;
        target.Hazards[id] = new Live(info, position, perTick);
        Prune(target);
        return new HazardSpawn(id, perTick.Skipped);
    }

    public int Advance(double seconds, Func<IReadOnlyList<HazardVictim>> victimsOf)
    {
        var accepted = 0;
        IReadOnlyList<HazardVictim>? victims = null;
        foreach (var group in _groups.Values.ToList())
        {
            foreach (var tick in group.Schedule.Advance(seconds))
            {
                if (!group.Hazards.TryGetValue(tick.Id, out var live)) continue;
                var reach = RadiusMeters(live.Info);
                if (reach <= 0) continue;
                var plan = new HazardPlan(live.PerTick.Specs.Select(spec => spec with { Amount = spec.Amount * tick.Count }).ToList(), live.PerTick.Skipped);
                victims ??= victimsOf();
                foreach (var victim in victims)
                {
                    if (live.Info.AffectsPlayerOnly && !victim.IsPlayer) continue;
                    if (Vec3.DistanceSquared(victim.Position, live.Position) > reach * reach) continue;
                    accepted += HazardDamage.Apply(_applier, victim.Target, plan);
                }
            }
            Prune(group);
        }
        foreach (var key in _groups.Where(entry => entry.Value.Hazards.Count == 0).Select(entry => entry.Key).ToList()) _groups.Remove(key);
        return accepted;
    }

    public void Clear() => _groups.Clear();

    private static void Prune(Group group)
    {
        foreach (var id in group.Hazards.Keys.Where(id => !group.Schedule.Contains(id)).ToList()) group.Hazards.Remove(id);
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
public sealed record HazardInfo(float Radius, float Lifetime, float TargetInterval, uint Limit, bool AffectsPlayerOnly, string? SpellKey)
{
    public HazardInfo(float radius, float lifetime, float targetInterval, uint limit, uint flags, string? spellKey)
        : this(radius, lifetime, targetInterval, limit, (flags & 16u) != 0, spellKey)
    {
    }
}
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
public sealed record HazardTick(int Id, int Count);

public sealed class HazardSchedule
{
    private const double Epsilon = 1e-7;

    private readonly List<Active> _active = [];
    private int _nextId;

    public int Count => _active.Count;

    public bool Contains(int id) => _active.Exists(active => active.Id == id);

    public int? Add(HazardInfo info)
    {
        if (!float.IsFinite(info.TargetInterval) || info.TargetInterval <= 0f) return null;
        if (!float.IsFinite(info.Lifetime) || info.Lifetime < 0f) return null;
        while (info.Limit > 0 && _active.Count >= info.Limit) _active.RemoveAt(0);
        var id = _nextId++;
        _active.Add(new Active(id, info));
        return id;
    }

    public IReadOnlyList<HazardTick> Advance(double seconds)
    {
        var ticks = new List<HazardTick>();
        if (!double.IsFinite(seconds) || seconds <= 0) return ticks;
        foreach (var active in _active)
        {
            var age = active.Age + seconds;
            var end = active.Lifetime > 0 ? Math.Min(age, active.Lifetime) : age;
            var reached = (long)Math.Floor(end / active.Interval * (1 + Epsilon));
            if (reached > active.Ticked) ticks.Add(new HazardTick(active.Id, (int)Math.Min(reached - active.Ticked, int.MaxValue)));
            active.Ticked = reached;
            active.Age = age;
        }
        _active.RemoveAll(active => active.Lifetime > 0 && active.Age >= active.Lifetime);
        return ticks;
    }

    private sealed class Active(int id, HazardInfo info)
    {
        public int Id => id;
        public double Interval => info.TargetInterval;
        public double Lifetime => info.Lifetime;
        public double Age { get; set; }
        public long Ticked { get; set; }
    }
}
}
