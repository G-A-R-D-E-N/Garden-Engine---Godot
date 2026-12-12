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
        var previous = _last;
        _last = health;
        if (previous is { } last && last > health && maxHealth > 0)
        {
            if (session.DamageSpreadAbsolute((last - health) * session.Settings.PartDamageMultiplier, maxHealth)) return;
            session.DamageSpread((last - health) / maxHealth * session.Settings.PartDamageMultiplier);
        }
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

public sealed record PowerArmorDrain(PowerArmorDrainRates Rates, double Capacity, double DamageRate = 0)
{

    public const string CapacitySetting = "fNewBatteryCapacity";

    public const string BatteryDamageRateDefaultObject = "PowerArmorBatteryDamageRateValue_DO";

    public const string BatteryDamageRatePath = "AVIF\\DefaultValue";

    public const string BatteryDamageRateFlagsPath = "AVIF\\Flags";

    public const uint DefaultToOneFlag = 1u << 11;

    public static PowerArmorDrain Read(IRecordReader reader) => Read(reader, null);

    public static PowerArmorDrain Read(IRecordReader reader, double? capacity)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new(PowerArmorDrainRates.Read(reader), capacity is { } c && double.IsFinite(c) && c > 0 ? c : 0, BatteryDamageRate(reader));
    }

    public static double BatteryDamageRate(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            if (reader.FindEditorId(BatteryDamageRateDefaultObject, "DFOB") is not { } dfob) return 0;
            var avif = reader.Scalar(dfob, "DFOB\\Object");
            if (string.IsNullOrEmpty(avif)) return 0;
            if (double.TryParse(reader.Scalar(avif, BatteryDamageRatePath), global::System.Globalization.NumberStyles.Float, global::System.Globalization.CultureInfo.InvariantCulture, out var rate) && double.IsFinite(rate) && rate > 0)
                return rate;
            if (uint.TryParse(reader.Scalar(avif, BatteryDamageRateFlagsPath), global::System.Globalization.NumberStyles.Integer, global::System.Globalization.CultureInfo.InvariantCulture, out var flags))
                return (flags & DefaultToOneFlag) != 0 ? 1 : 0;
            return 0;
        }
        catch (Exception) { return 0; }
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
    public const double GravityMetersPerSecondSquared = 9.8;

    public static double Damage(PowerArmorStompSettings settings, double fallSpeed, double distance, bool hostile = true)
    {
        if (!hostile || !settings.Enabled || !double.IsFinite(fallSpeed) || !double.IsFinite(distance) || distance < 0) return 0;
        if (fallSpeed < settings.MinFallSpeed || settings.Radius <= 0 || distance > settings.Radius) return 0;
        double scale;
        if (settings.FallHeightMult > 0 && settings.FallHeightExponent > 0)
        {
            double heightUnits = fallSpeed * fallSpeed / (2 * GravityMetersPerSecondSquared) * WorldScale.UnitsPerMeter;
            double excessHeight = heightUnits - settings.FallHeightMinUnits;
            if (!double.IsFinite(heightUnits) || excessHeight <= 0) return 0;
            scale = Math.Pow(excessHeight, settings.FallHeightExponent) * settings.FallHeightMult;
        }
        else
        {
            scale = (fallSpeed - settings.MinFallSpeed) * settings.DamagePerSpeed;
        }
        return scale * (1 - distance / settings.Radius);
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Hud;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed class PowerArmorFrame(string refKey, string name = "")
{
    public string RefKey { get; } = refKey;

    public string BaseKey { get; set; } = "";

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

    public IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFacts { get; set; }

    public string? StationKey { get; set; }

    public bool RepairedAtStation { get; set; }

    private readonly string?[] _pieceKeys = new string?[PowerArmorParts.Count];

    public string? PieceOf(PowerArmorPartId id) => _pieceKeys[(int)id];

    public void SetPiece(PowerArmorPartId id, string piece)
    {
        _pieceKeys[(int)id] = piece;
        if (ConditionOf(id) is null) SetCondition(id, PowerArmorParts.FullCondition);
    }

    internal string?[] PieceKeys => _pieceKeys;

    internal void HydratePieces(IReadOnlyList<string>? pieces, IReadOnlyList<string>? stationPieces)
    {
        for (var i = 0; i < _pieceKeys.Length; i++) _pieceKeys[i] = null;
        if (pieces is not null)
            for (var i = 0; i < Math.Min(pieces.Count, _pieceKeys.Length); i++) _pieceKeys[i] = pieces[i].Length > 0 ? pieces[i] : null;
        StationPieces = stationPieces is { Count: > 0 } ? stationPieces : null;
    }

    public IReadOnlyList<string>? StationPieces { get; private set; }
}

public enum PowerArmorRefusal { None, AlreadyInArmor, NotInArmor, NotACore, NoneInInventory, CoreAlreadyInstalled }

public sealed record PowerArmorPieceFacts(double Health, double ArmorRating)
{
    public static PowerArmorPieceFacts? Read(IRecordReader reader, string armoId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrEmpty(armoId) || reader.Signature(armoId) != "ARMO") return null;
        var health = Number(reader.Scalar(armoId, "ARMO\\Health"));
        var rating = Number(reader.Scalar(armoId, "ARMO\\ArmorRating"));
        return health is > 0 ? new(health.Value, rating is >= 0 ? rating.Value : 0) : null;
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}

public static class PowerArmorPieceDamage
{
    public static double FractionFor(double absoluteDamage, PowerArmorPieceFacts? facts, double fallbackFraction) =>
        facts is { Health: > 0 } f && double.IsFinite(absoluteDamage) ? Math.Clamp(absoluteDamage / f.Health, 0, 1) : fallbackFraction;
}

public sealed class PowerArmorSession(Func<ActivationTarget, bool> isFrame, Func<string, bool> isFusionCore, PlayerItems items, PowerArmorDrain? drain = null)
    : IPowerArmorSource, IActivationHandler
{
    private readonly Dictionary<string, PowerArmorFrame> _frames = new(StringComparer.Ordinal);

    public PowerArmorFrame? Occupied { get; private set; }

    public bool InArmor => Occupied != null;

    public PowerArmorDrain? Model { get; set; } = drain;

    public PowerArmorSettings Settings { get; set; } = PowerArmorSettings.Default;

    public PowerArmorHudSettings HudSettings { get; set; } = PowerArmorHudSettings.Default;

    public Func<string, IReadOnlyList<PowerArmorPartId>?>? Pieces { get; set; }

    public Func<double, double?>? HealthFraction { get; set; }

    public Func<double, double?>? ActionPointsFraction { get; set; }

    public Func<double, double?>? RadiationFraction { get; set; }

    public bool Restoring { get; private set; }

    public int RestoreCount { get; private set; }

    public bool PowerLost => Occupied is { } f && (!f.HasCore || f.CoreCharge <= 0);

    public event Action<PowerArmorFrame>? Entered;

    public event Action<PowerArmorFrame>? Exited;

    public PowerArmorState? Current => Occupied is { } f
        ? new PowerArmorState(f.Parts, f.CoreCharge, MinutesLeft(f), HudSettings.LowCoreThreshold, f.HasCore, f.Name, WarningText: PowerLost ? PowerArmorParts.NoPowerWarning : "")
        {
            HealthFraction = HealthFraction?.Invoke(f.CoreCharge),
            ActionPointsFraction = ActionPointsFraction?.Invoke(f.CoreCharge),
            LowPartThreshold = HudSettings.LowPartThreshold,
            CompassColor = HudSettings.CompassColor,
            RadiationFraction = RadiationFraction?.Invoke(f.CoreCharge),
            RadFullThreshold = HudSettings.RadFullThreshold,
        }
        : null;

    public string? ResolveBinding(string role) => null;

    public PowerArmorFrame Frame(string refKey, string name = "")
    {
        if (!_frames.TryGetValue(refKey, out var frame)) _frames[refKey] = frame = new PowerArmorFrame(refKey, name);
        return frame;
    }

    public bool HandlesTarget(ActivationTarget target) => target.RefKey.Length > 0 && isFrame(target);

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        var isNew = !_frames.ContainsKey(target.RefKey);
        var frame = Frame(target.RefKey);
        if (frame.BaseKey.Length == 0) frame.BaseKey = target.BaseKey;
        if (isNew)
        {
            if (Pieces?.Invoke(target.BaseKey) is { } worn) frame.SetPieces(worn);
            if (frame.PieceFacts is null && PieceFacts?.Invoke(target.BaseKey) is { } facts)
                frame.PieceFacts = facts;
        }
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

    public PowerArmorSave? Capture()
    {
        if (_frames.Count == 0) return null;
        var frames = _frames.Values.Select(f => new PowerArmorFrameSave(f.RefKey, f.Name, f.CoreKey, f.CoreCharge, [.. f.Conditions], f.PieceKeys.Select(p => p ?? "").ToList(), f.StationPieces, f.BaseKey, f.StationKey)).ToList();
        var pieceFacts = new Dictionary<string, IReadOnlyDictionary<string, double[]>>(StringComparer.Ordinal);
        foreach (var f in _frames.Values)
            if (SavePieces(f) is { } saved) pieceFacts[f.RefKey] = saved;
        return new PowerArmorSave(Occupied?.RefKey, frames) { FramePieceFacts = pieceFacts.Count > 0 ? pieceFacts : null };
    }

    private IReadOnlyDictionary<string, double[]>? SavePieces(PowerArmorFrame frame) =>
        PieceFactsOf(frame) is { Count: > 0 } facts
            ? facts.ToDictionary(pair => pair.Key.ToString(), pair => new[] { pair.Value.Health, pair.Value.ArmorRating }, StringComparer.Ordinal)
            : null;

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
        foreach (var frame in _frames.Values) { frame.CoreKey = null; frame.CoreCharge = 0; frame.HydratePieces(null, null); frame.StationKey = null; frame.RepairedAtStation = false; ResetParts(frame); }
        if (save is null) return;
        foreach (var row in save.Frames)
        {
            var frame = Frame(row.Ref, row.Name);
            frame.Name = row.Name;
            frame.CoreKey = row.Core;
            frame.CoreCharge = row.Core is null ? 0 : row.Charge;
            ResetParts(frame, row.Conditions);
            frame.HydratePieces(row.Pieces, row.StationPieces);
            if (row.Base is { Length: > 0 } baseKey) frame.BaseKey = baseKey;
            frame.StationKey = row.Station;
            frame.PieceFacts = ReadPieces(save.FramePieceFacts is not null && save.FramePieceFacts.TryGetValue(row.Ref, out var savedFacts) ? savedFacts : null);
        }
        if (save.Occupied is { } occupied) Enter(Frame(occupied));
    }

    private static void ResetParts(PowerArmorFrame frame, IReadOnlyList<double>? conditions = null)
    {
        var saved = conditions is { Count: PowerArmorParts.Count };
        for (var i = 0; i < PowerArmorParts.Count; i++)
            frame.SetCondition((PowerArmorPartId)i, !saved ? PowerArmorParts.FullCondition : conditions![i] >= 0 ? conditions[i] : null);
    }

    private static IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? ReadPieces(IReadOnlyDictionary<string, double[]>? pieces)
    {
        if (pieces is null || pieces.Count == 0) return null;
        var facts = new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>();
        foreach (var (key, values) in pieces)
        {
            if (values is not { Length: 2 } || !Enum.TryParse<PowerArmorPartId>(key, ignoreCase: false, out var part)
                || !Enum.IsDefined(part)
                || !double.IsFinite(values[0]) || values[0] <= 0 || !double.IsFinite(values[1]) || values[1] < 0)
                continue;
            facts[part] = new(values[0], values[1]);
        }
        return facts.Count == 0 ? null : facts;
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

    public void DamagePartAbsolute(PowerArmorPartId id, double absoluteDamage, double fallbackFraction = 0)
    {
        if (Occupied is not { } f || !(absoluteDamage > 0) || !double.IsFinite(absoluteDamage)) return;
        var facts = PieceFactsOf(f)?.GetValueOrDefault(id);
        DamagePart(id, PowerArmorPieceDamage.FractionFor(absoluteDamage, facts, fallbackFraction));
    }

    public double TotalArmorRating => Occupied is { } f && PieceFactsOf(f) is { } facts
        ? facts.Where(pair => f.ConditionOf(pair.Key) is > 0).Sum(pair => pair.Value.ArmorRating)
        : 0;

    public void DamageSpread(double fraction)
    {
        if (Occupied is not { } f || !(fraction > 0) || !double.IsFinite(fraction)) return;
        var standing = f.Parts.Where(p => !p.IsBroken).Select(p => p.Id).ToList();
        foreach (var id in standing) DamagePart(id, fraction / standing.Count);
    }

    public bool DamageSpreadAbsolute(double absoluteDamage, double maxHealth)
    {
        if (Occupied is not { } f || !(absoluteDamage > 0) || !double.IsFinite(absoluteDamage) || !(maxHealth > 0) || !double.IsFinite(maxHealth)) return false;
        var facts = PieceFactsOf(f);
        if (facts is null || facts.Count == 0) return false;
        var standing = f.Parts.Where(p => !p.IsBroken && facts.ContainsKey(p.Id)).Select(p => p.Id).ToList();
        if (standing.Count == 0) return false;
        foreach (var id in standing) DamagePartAbsolute(id, absoluteDamage / standing.Count);
        return true;
    }

    public void Tick(double dt, bool running = false)
    {
        if (running) Drain(PowerArmorDrainKind.Running, dt);
    }

    private int MinutesLeft(PowerArmorFrame f)
    {
        if (!f.HasCore || Model is not { Capacity: > 0 } d || d.Rates.PerSecondRunning <= 0 || d.DamageRate <= 0) return -1;
        var seconds = f.CoreCharge * d.Capacity / (d.Rates.PerSecondRunning * d.DamageRate);
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > global::System.TimeSpan.MaxValue.TotalSeconds) return -1;
        var minutes = TimeSpan.FromSeconds(seconds).TotalMinutes;
        if (!double.IsFinite(minutes) || minutes > int.MaxValue) return -1;
        return (int)Math.Ceiling(minutes);
    }

    public double? CoreUnitsRemaining => Occupied is { HasCore: true } f && Model is { Capacity: > 0 } d ? f.CoreCharge * d.Capacity : null;

    public string? CoreKeyOf(PowerArmorFrame frame) => frame.CoreKey;

    public IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFactsOf(PowerArmorFrame frame) => frame.PieceFacts;

    public Func<string, IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>?>? PieceFacts { get; set; }
}

public sealed class PowerArmorWearers
{
    private readonly Dictionary<string, string> _frames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _steppedOut = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<KeyValuePair<string, string>> Frames => _frames;

    public IEnumerable<string> SteppedOut => _steppedOut;

    public bool IsEmpty => _frames.Count == 0 && _steppedOut.Count == 0;

    public void Clear()
    {
        _frames.Clear();
        _steppedOut.Clear();
    }

    public string? FrameOf(string actor) => _frames.GetValueOrDefault(actor);

    public bool Wears(string actor, bool spawnsInSuit) => _frames.ContainsKey(actor) || (spawnsInSuit && !_steppedOut.Contains(actor));

    public void StepOut(string actor) => _steppedOut.Add(actor);

    public bool IsTakenFrom(string frame, string actor) => _frames.Any(worn =>
        string.Equals(worn.Value, frame, StringComparison.OrdinalIgnoreCase) && !string.Equals(worn.Key, actor, StringComparison.OrdinalIgnoreCase));

    public bool Enter(string actor, string frame)
    {
        if (actor.Length == 0 || frame.Length == 0 || _frames.ContainsKey(actor) || IsTakenFrom(frame, actor)) return false;
        _frames[actor] = frame;
        return true;
    }

    public string? Exit(string actor)
    {
        _steppedOut.Remove(actor);
        return _frames.Remove(actor, out var frame) ? frame : null;
    }

    public void Track(PowerArmorSession session, string actor)
    {
        Exit(actor);
        session.Entered += frame =>
        {
            Exit(actor);
            Enter(actor, frame.RefKey);
        };
        session.Exited += _ => Exit(actor);
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record PowerArmorJetpackSettings
{
    private const double InitialFuelRate = 45;
    private const double SustainedFuelRate = 16;

    public bool Enabled { get; init; } = true;
    public double ThrustInitial { get; init; } = 350;
    public double ThrustSustained { get; init; } = 85;
    public double TimeToSustained { get; init; } = 0.6;
    public double DrainInitial { get; init; } = InitialFuelRate;
    public double DrainSustained { get; init; } = SustainedFuelRate;
    public double MinFuelRequired { get; init; } = 3;
    public bool InitialOnlyOnTakeoff { get; init; } = true;
    public double FuelCapacity { get; init; } = 100;
    public double RefillPerSecond { get; init; } = 25;
}

public sealed record PowerArmorStompSettings(
    bool Enabled = true,
    double MinFallSpeed = 6.5,
    double Radius = 3,
    double DamagePerSpeed = 5,
    double FallHeightMinUnits = 0,
    double FallHeightMult = 0,
    double FallHeightExponent = 0);

public sealed record PowerArmorSettings
{
    public static readonly PowerArmorSettings Default = new();

    public double PartDamageMultiplier { get; init; } = 1;

    public bool PowerLossWalkOnly { get; init; } = true;

    public PowerArmorJetpackSettings Jetpack { get; init; } = new();

    public PowerArmorStompSettings Stomp { get; init; } = new();

    public const string FallVelocityMinSetting = "fJumpFallVelocityMin";

    public const string FallHeightMinSetting = "fJumpFallHeightMin";

    public const string FallHeightMultSetting = "fJumpFallHeightMult";

    public const string FallHeightExponentSetting = "fJumpFallHeightExponent";

    public static PowerArmorSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = new PowerArmorJetpackSettings();
        var s = new PowerArmorStompSettings();
        double V(string name, double fallback) => Math.Round(PickpocketSettings.Value(reader, name, (float)fallback), 6);
        var fallVelocityMinUnits = PickpocketSettings.Value(reader, FallVelocityMinSetting, float.NaN);
        var fallHeightMult = PickpocketSettings.Value(reader, FallHeightMultSetting, float.NaN);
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
            Stomp = float.IsFinite(fallVelocityMinUnits) || float.IsFinite(fallHeightMult)
                ? s with
                {
                    MinFallSpeed = float.IsFinite(fallVelocityMinUnits)
                        ? Math.Round(fallVelocityMinUnits / WorldScale.UnitsPerMeter, 6)
                        : s.MinFallSpeed,
                    DamagePerSpeed = float.IsFinite(fallHeightMult) ? Math.Round(fallHeightMult, 6) : s.DamagePerSpeed,
                    FallHeightMinUnits = V(FallHeightMinSetting, 0),
                    FallHeightMult = float.IsFinite(fallHeightMult) ? Math.Round(fallHeightMult, 6) : 0,
                    FallHeightExponent = V(FallHeightExponentSetting, 0),
                }
                : s,
        };
    }
}
}
