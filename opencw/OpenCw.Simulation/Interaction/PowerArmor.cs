namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public sealed class PowerArmorCameraTransition(double seconds = PowerArmorCameraTransition.DefaultSeconds, double pullbackUp = PowerArmorCameraTransition.DefaultPullbackUp, double pullbackBack = PowerArmorCameraTransition.DefaultPullbackBack)
{
    public const double DefaultSeconds = 1.2;
    public const double DefaultPullbackUp = 0.5;
    public const double DefaultPullbackBack = 1.8;

    private double _elapsed;
    private bool _entering;

    public bool Active { get; private set; }

    public bool Entering => _entering;

    public double Progress => Active ? Math.Clamp(_elapsed / seconds, 0, 1) : 1;

    public double Pullback => !Active ? 0 : _entering ? 1 - Smooth(Progress) : Math.Sin(Math.PI * Smooth(Progress));

    public (double Up, double Back) Offset => (pullbackUp * Pullback, pullbackBack * Pullback);

    public void Begin(bool entering)
    {
        _entering = entering;
        _elapsed = 0;
        Active = seconds > 0;
    }

    public void Tick(double dt)
    {
        if (!Active || !(dt > 0) || !double.IsFinite(dt)) return;
        _elapsed += dt;
        if (_elapsed >= seconds) Active = false;
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);
}
}

namespace OpenCommonwealth.Services.Interaction
{
public sealed class PowerArmorDamageFeed(PowerArmorSession session)
{
    private double? _last;
    private int _restores = session.RestoreCount;

    public void Reset() => _last = null;

    public void Tick(double health, double maxHealth)
    {
        if (_restores != session.RestoreCount) { _restores = session.RestoreCount; _last = null; }
        if (_last is { } last && last > health && maxHealth > 0)
            session.DamageSpread((last - health) / maxHealth * session.Settings.PartDamageMultiplier);
        _last = health;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public enum PowerArmorDrainKind { Running, ActionPoint, Jump, MeleeAttack, ImpactLand }

public sealed record PowerArmorDrainRates(
    double PerSecondRunning = 0,
    double PerActionPoint = 0,
    double PerJump = 0,
    double PerMeleeAttack = 0,
    double PerImpactLand = 0)
{
    public double Of(PowerArmorDrainKind kind) => kind switch
    {
        PowerArmorDrainKind.Running => PerSecondRunning,
        PowerArmorDrainKind.ActionPoint => PerActionPoint,
        PowerArmorDrainKind.Jump => PerJump,
        PowerArmorDrainKind.MeleeAttack => PerMeleeAttack,
        PowerArmorDrainKind.ImpactLand => PerImpactLand,
        _ => 0,
    };

    public static PowerArmorDrainRates Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new(
            PickpocketSettings.Value(reader, "fPowerArmorPowerDrainPerSecondRunning", 0),
            PickpocketSettings.Value(reader, "fPowerArmorPowerDrainPerActionPoint", 0),
            PickpocketSettings.Value(reader, "fPowerArmorPowerDrainPerJump", 0),
            PickpocketSettings.Value(reader, "fPowerArmorPowerDrainPerMeleeAttack", 0),
            PickpocketSettings.Value(reader, "fPowerArmorPowerDrainPerImpactLand", 0));
    }
}

public sealed record PowerArmorDrain(PowerArmorDrainRates Rates, double Capacity, double DamageRate = 1)
{
    public const string CapacitySetting = "fNewBatteryCapacity";

    public const float DefaultCapacity = 100;

    public static PowerArmorDrain Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new(PowerArmorDrainRates.Read(reader), PickpocketSettings.Value(reader, CapacitySetting, DefaultCapacity));
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
public sealed class PowerArmorDrainFeed(PowerArmorSession session)
{
    private double? _lastActionPoints;

    public void Tick(double dt, bool sprinting, double actionPoints)
    {
        if (sprinting) session.Drain(PowerArmorDrainKind.Running, dt);
        if (_lastActionPoints is { } last && last > actionPoints) session.Drain(PowerArmorDrainKind.ActionPoint, last - actionPoints);
        _lastActionPoints = actionPoints;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public sealed class PowerArmorJetpack(PowerArmorJetpackSettings settings)
{
    private double _time;

    public double Fuel { get; private set; } = Math.Max(0, settings.FuelCapacity);

    public bool Thrusting { get; private set; }

    public double FuelFraction => settings.FuelCapacity > 0 ? Math.Clamp(Fuel / settings.FuelCapacity, 0, 1) : 0;

    public double? Tick(double dt, bool held, bool pressed, bool onFloor)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) return null;
        if (onFloor && !Thrusting) Fuel = Math.Min(settings.FuelCapacity, Fuel + settings.RefillPerSecond * dt);
        if (!settings.Enabled || !held)
        {
            Thrusting = false;
            return null;
        }
        if (!Thrusting)
        {
            if (!(pressed || !onFloor) || Fuel < settings.MinFuelRequired || Fuel <= 0) return null;
            Thrusting = true;
            _time = onFloor || !settings.InitialOnlyOnTakeoff ? 0 : settings.TimeToSustained;
        }
        var initial = _time < settings.TimeToSustained;
        Fuel -= (initial ? settings.DrainInitial : settings.DrainSustained) * dt;
        _time += dt;
        if (Fuel <= 0)
        {
            Fuel = 0;
            Thrusting = false;
            return null;
        }
        return initial ? settings.ThrustInitial : settings.ThrustSustained;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public sealed class PowerArmorLanding
{
    private bool _airborne;
    private double _peak;

    public double? Update(bool onFloor, double velocityY)
    {
        if (!onFloor)
        {
            _airborne = true;
            if (double.IsFinite(velocityY)) _peak = Math.Max(_peak, -velocityY);
            return null;
        }
        if (!_airborne) return null;
        _airborne = false;
        var speed = _peak;
        _peak = 0;
        return speed > 0 ? speed : null;
    }
}

public static class PowerArmorStomp
{
    public static double Damage(PowerArmorStompSettings settings, double fallSpeed, double distance, bool hostile = true)
    {
        if (!hostile || !settings.Enabled || !double.IsFinite(fallSpeed) || !double.IsFinite(distance) || distance < 0) return 0;
        if (fallSpeed < settings.MinFallSpeed || settings.Radius <= 0 || distance > settings.Radius) return 0;
        return (fallSpeed - settings.MinFallSpeed) * settings.DamagePerSpeed * (1 - distance / settings.Radius);
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Hud;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed class PowerArmorFrame(string refKey, string name = "")
{
    public string RefKey { get; } = refKey;

    public string Name { get; set; } = name;

    private readonly double[] _conditions = [.. Enumerable.Repeat(PowerArmorParts.FullCondition, PowerArmorParts.Count)];
    private IReadOnlyList<PowerArmorPart>? _parts;

    public IReadOnlyList<PowerArmorPart> Parts => _parts ??= Build();

    public double? ConditionOf(PowerArmorPartId id) => _conditions[(int)id] is var c and >= 0 ? c : null;

    public void SetCondition(PowerArmorPartId id, double? condition)
    {
        _conditions[(int)id] = condition is { } c && double.IsFinite(c) ? Math.Clamp(c, 0, 1) : -1;
        _parts = null;
    }

    internal double[] Conditions => _conditions;

    public void SetPieces(IEnumerable<PowerArmorPartId> present)
    {
        var worn = new HashSet<PowerArmorPartId>(present);
        for (var i = 0; i < _conditions.Length; i++) SetCondition((PowerArmorPartId)i, worn.Contains((PowerArmorPartId)i) ? PowerArmorParts.FullCondition : null);
    }

    private List<PowerArmorPart> Build()
    {
        var list = new List<PowerArmorPart>();
        for (var i = 0; i < _conditions.Length; i++)
            if (_conditions[i] >= 0) list.Add(new((PowerArmorPartId)i, _conditions[i], _conditions[i] <= 0));
        return list;
    }

    public string? CoreKey { get; set; }

    public double CoreCharge { get; set; }

    public bool HasCore => CoreKey != null;
}

public enum PowerArmorRefusal { None, AlreadyInArmor, NotInArmor, NotACore, NoneInInventory, CoreAlreadyInstalled }

public sealed class PowerArmorSession(Func<ActivationTarget, bool> isFrame, Func<string, bool> isFusionCore, PlayerItems items, double drainPerSecond = 0, PowerArmorDrain? drain = null)
    : IPowerArmorSource, IActivationHandler
{
    private readonly Dictionary<string, PowerArmorFrame> _frames = new(StringComparer.Ordinal);

    public PowerArmorFrame? Occupied { get; private set; }

    public bool InArmor => Occupied != null;

    public PowerArmorDrain? Model { get; set; } = drain;

    public PowerArmorSettings Settings { get; set; } = PowerArmorSettings.Default;

    public Func<string, IReadOnlyList<PowerArmorPartId>?>? Pieces { get; set; }

    public bool Restoring { get; private set; }

    public int RestoreCount { get; private set; }

    public bool PowerLost => Occupied is { } f && (!f.HasCore || f.CoreCharge <= 0);

    public event Action<PowerArmorFrame>? Entered;

    public event Action<PowerArmorFrame>? Exited;

    public PowerArmorState? Current => Occupied is { } f
        ? new PowerArmorState(f.Parts, f.CoreCharge, MinutesLeft(f), HasCore: f.HasCore, Name: f.Name, WarningText: PowerLost ? PowerArmorParts.NoPowerWarning : "")
        : null;

    public string? ResolveBinding(string role) => null;

    public PowerArmorFrame Frame(string refKey, string name = "")
    {
        if (!_frames.TryGetValue(refKey, out var frame)) _frames[refKey] = frame = new PowerArmorFrame(refKey, name);
        return frame;
    }

    public bool Handles(ActivationTarget target) => target.RefKey.Length > 0 && isFrame(target);

    public ActivationResult Activate(ActivationTarget target)
    {
        var isNew = !_frames.ContainsKey(target.RefKey);
        var frame = Frame(target.RefKey);
        if (isNew && Pieces?.Invoke(target.BaseKey) is { } worn) frame.SetPieces(worn);
        var refusal = Occupied?.RefKey == target.RefKey ? Exit() : Enter(frame);
        if (refusal == PowerArmorRefusal.None && InArmor) AutoLoadCore(frame);
        return refusal == PowerArmorRefusal.None ? new(ActivationStatus.Handled) : new(ActivationStatus.Blocked, refusal.ToString());
    }

    public bool AutoLoadCore(PowerArmorFrame frame)
    {
        if (frame.HasCore && frame.CoreCharge > 0) return false;
        foreach (var key in items.Stacks.Select(stack => stack.Id))
            if (isFusionCore(key) && InsertCore(frame, key, 1, items) == PowerArmorRefusal.None) return true;
        return false;
    }

    public PowerArmorRefusal Enter(PowerArmorFrame frame)
    {
        if (InArmor) return PowerArmorRefusal.AlreadyInArmor;
        Occupied = frame;
        Entered?.Invoke(frame);
        return PowerArmorRefusal.None;
    }

    public PowerArmorSave? Capture() =>
        _frames.Count == 0 ? null :
        new(Occupied?.RefKey, _frames.Values.Select(f => new PowerArmorFrameSave(f.RefKey, f.Name, f.CoreKey, f.CoreCharge, [.. f.Conditions])).ToList());

    public void Restore(PowerArmorSave? save)
    {
        Restoring = true;
        RestoreCount++;
        try { RestoreFrames(save); }
        finally { Restoring = false; }
    }

    private void RestoreFrames(PowerArmorSave? save)
    {
        Exit();
        foreach (var frame in _frames.Values) { frame.CoreKey = null; frame.CoreCharge = 0; ResetParts(frame); }
        if (save is null) return;
        foreach (var row in save.Frames)
        {
            var frame = Frame(row.Ref, row.Name);
            frame.Name = row.Name;
            frame.CoreKey = row.Core;
            frame.CoreCharge = row.Core is null ? 0 : row.Charge;
            ResetParts(frame, row.Conditions);
        }
        if (save.Occupied is { } occupied) Enter(Frame(occupied));
    }

    private static void ResetParts(PowerArmorFrame frame, IReadOnlyList<double>? conditions = null)
    {
        var saved = conditions is { Count: PowerArmorParts.Count };
        for (var i = 0; i < PowerArmorParts.Count; i++)
            frame.SetCondition((PowerArmorPartId)i, !saved ? PowerArmorParts.FullCondition : conditions![i] >= 0 ? conditions[i] : null);
    }

    public PowerArmorRefusal Exit()
    {
        if (Occupied is not { } frame) return PowerArmorRefusal.NotInArmor;
        Occupied = null;
        Exited?.Invoke(frame);
        return PowerArmorRefusal.None;
    }

    public PowerArmorRefusal InsertCore(PowerArmorFrame frame, string itemKey, double charge, PlayerItems store)
    {
        if (!isFusionCore(itemKey)) return PowerArmorRefusal.NotACore;
        if (frame.HasCore && frame.CoreCharge > 0) return PowerArmorRefusal.CoreAlreadyInstalled;
        if (!store.Remove(itemKey, 1)) return PowerArmorRefusal.NoneInInventory;
        frame.CoreKey = itemKey;
        frame.CoreCharge = Math.Clamp(charge, 0, 1);
        return PowerArmorRefusal.None;
    }

    public void Drain(PowerArmorDrainKind kind, double amount = 1)
    {
        if (Occupied is not { HasCore: true } f || Model is not { Capacity: > 0 } d || !(amount > 0)) return;
        var units = d.Rates.Of(kind) * d.DamageRate * amount;
        if (units > 0) f.CoreCharge = Math.Max(0, f.CoreCharge - units / d.Capacity);
    }

    public void DamagePart(PowerArmorPartId id, double fraction)
    {
        if (Occupied is not { } f || f.ConditionOf(id) is not { } now || !(fraction > 0)) return;
        f.SetCondition(id, now - fraction);
    }

    public void DamageSpread(double fraction)
    {
        if (Occupied is not { } f || !(fraction > 0) || !double.IsFinite(fraction)) return;
        var standing = f.Parts.Where(p => !p.IsBroken).Select(p => p.Id).ToList();
        foreach (var id in standing) DamagePart(id, fraction / standing.Count);
    }

    public void Tick(double dt, bool running = false)
    {
        if (running) Drain(PowerArmorDrainKind.Running, dt);
        if (Occupied is not { HasCore: true } f || drainPerSecond <= 0) return;
        f.CoreCharge = Math.Max(0, f.CoreCharge - drainPerSecond * dt);
    }

    private int MinutesLeft(PowerArmorFrame f) =>
        f.HasCore && drainPerSecond > 0 ? (int)Math.Ceiling(f.CoreCharge / drainPerSecond / 60) : -1;
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record PowerArmorJetpackSettings(
    bool Enabled = true,
    double ThrustInitial = 350,
    double ThrustSustained = 85,
    double TimeToSustained = 0.6,
    double DrainInitial = 45,
    double DrainSustained = 16,
    double MinFuelRequired = 3,
    bool InitialOnlyOnTakeoff = true,
    double FuelCapacity = 100,
    double RefillPerSecond = 25);

public sealed record PowerArmorStompSettings(
    bool Enabled = true,
    double MinFallSpeed = 6.5,
    double Radius = 3,
    double DamagePerSpeed = 5);

public sealed record PowerArmorSettings
{
    public static readonly PowerArmorSettings Default = new();

    public double PartDamageMultiplier { get; init; } = 1;

    public bool PowerLossWalkOnly { get; init; } = true;

    public PowerArmorJetpackSettings Jetpack { get; init; } = new();

    public PowerArmorStompSettings Stomp { get; init; } = new();

    public static PowerArmorSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = new PowerArmorJetpackSettings();
        double V(string name, double fallback) => Math.Round(PickpocketSettings.Value(reader, name, (float)fallback), 6);
        return new()
        {
            PartDamageMultiplier = V("fPowerArmorPCArmorDamageMultiplier", 1),
            Jetpack = d with
            {
                ThrustInitial = V("fJetpackThrustInitial", d.ThrustInitial),
                ThrustSustained = V("fJetpackThrustSustained", d.ThrustSustained),
                TimeToSustained = V("fJetpackTimeToSustained", d.TimeToSustained),
                DrainInitial = V("fJetpackDrainInital", d.DrainInitial),
                DrainSustained = V("fJetpackDrainSustained", d.DrainSustained),
                MinFuelRequired = V("fJetpackMinFuelRequired", d.MinFuelRequired),
                InitialOnlyOnTakeoff = V("bJetpackInitialThrustOnlyOnTakeoff", 1) != 0,
            },
        };
    }
}
}
