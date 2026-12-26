namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public sealed class PowerArmorCameraTransition
{
    public const double DefaultSeconds = 1.2;
    public const double DefaultPullbackUp = 0.5;
    public const double DefaultPullbackBack = 1.8;

    private readonly double _seconds;
    private readonly double _pullbackUp;
    private readonly double _pullbackBack;
    private double _elapsed;
    private bool _entering;

    public PowerArmorCameraTransition(double seconds = DefaultSeconds, double pullbackUp = DefaultPullbackUp, double pullbackBack = DefaultPullbackBack)
    {
        _seconds = seconds;
        _pullbackUp = pullbackUp;
        _pullbackBack = pullbackBack;
    }

    public bool Active { get; private set; }

    public bool Entering => _entering;

    public double Progress => Active ? Math.Clamp(_elapsed / _seconds, 0, 1) : 1;

    public double Pullback => !Active ? 0 : _entering ? 1 - Smooth(Progress) : Math.Sin(Math.PI * Smooth(Progress));

    public (double Up, double Back) Offset => (_pullbackUp * Pullback, _pullbackBack * Pullback);

    public void Begin(bool entering)
    {
        _entering = entering;
        _elapsed = 0;
        Active = _seconds > 0;
    }

    public void Tick(double dt)
    {
        if (!Active || !(dt > 0) || !double.IsFinite(dt)) return;
        _elapsed += dt;
        if (_elapsed >= _seconds) Active = false;
    }

    private static double Smooth(double t) => t * t * (3 - 2 * t);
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
            GmstSettings.Float(reader, "fPowerArmorPowerDrainPerSecondRunning", 0),
            GmstSettings.Float(reader, "fPowerArmorPowerDrainPerActionPoint", 0),
            GmstSettings.Float(reader, "fPowerArmorPowerDrainPerJump", 0),
            GmstSettings.Float(reader, "fPowerArmorPowerDrainPerMeleeAttack", 0),
            GmstSettings.Float(reader, "fPowerArmorPowerDrainPerImpactLand", 0));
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

    public static string? BatteryDamageRateKey(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            if (reader.FindEditorId(BatteryDamageRateDefaultObject, "DFOB") is not { } dfob) return null;
            var avif = reader.Scalar(dfob, "DFOB\\Object");
            return string.IsNullOrEmpty(avif) ? null : avif;
        }
        catch (Exception) { return null; }
    }

    public static double BatteryDamageRate(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            if (BatteryDamageRateKey(reader) is not { } avif) return 0;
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
public sealed class PowerArmorDrainFeed
{
    private readonly PowerArmorSession _session;
    private double? _lastActionPoints;
    private int _restores;

    public PowerArmorDrainFeed(PowerArmorSession session)
    {
        _session = session;
        _restores = session.RestoreCount;
    }

    public void Tick(double dt, bool sprinting, double actionPoints)
    {
        if (_restores != _session.RestoreCount)
        {
            _restores = _session.RestoreCount;
            _lastActionPoints = null;
        }
        if (sprinting) _session.Drain(PowerArmorDrainKind.Running, dt);
        if (!double.IsFinite(actionPoints)) return;
        if (_lastActionPoints is { } last && last > actionPoints) _session.Drain(PowerArmorDrainKind.ActionPoint, last - actionPoints);
        _lastActionPoints = actionPoints;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public sealed class PowerArmorJetpack
{
    private readonly PowerArmorJetpackSettings _settings;
    private double _time;

    public PowerArmorJetpack(PowerArmorJetpackSettings settings) => _settings = settings;

    public bool Thrusting { get; private set; }

    public double? Tick(double dt, bool held, bool pressed, bool onFloor, double actionPoints, out double spent) =>
        Tick(dt, held, pressed, onFloor, actionPoints, 100, out spent);

    public double? Tick(double dt, bool held, bool pressed, bool onFloor, double actionPoints, double maxActionPoints, out double spent)
    {
        spent = 0;
        if (!(dt > 0) || !double.IsFinite(dt) || !(maxActionPoints > 0) || !double.IsFinite(maxActionPoints)) return null;
        if (!_settings.Enabled || !held)
        {
            Thrusting = false;
            return null;
        }
        var apScale = maxActionPoints * 0.01;
        if (!Thrusting)
        {
            var minAp = apScale * _settings.MinFuelRequired;
            if (!(pressed || !onFloor) || !(actionPoints > minAp) || !(actionPoints > 0)) return null;
            Thrusting = true;
            _time = onFloor || !_settings.InitialOnlyOnTakeoff ? 0 : _settings.TimeToSustained;
        }
        double thrust, drainRate;
        if (_settings.TimeToSustained > 0 && _time < _settings.TimeToSustained)
        {
            var factor = (_settings.TimeToSustained - _time) / _settings.TimeToSustained;
            thrust = _settings.ThrustInitial * factor + (1.0 - factor) * _settings.ThrustSustained;
            drainRate = _settings.DrainInitial * factor + (1.0 - factor) * _settings.DrainSustained;
        }
        else
        {
            thrust = _settings.ThrustSustained;
            drainRate = _settings.DrainSustained;
        }
        _time += dt;
        spent = drainRate * apScale * dt;
        if (!(spent > 0))
        {
            spent = 0;
            Thrusting = false;
            return null;
        }
        if (spent >= actionPoints)
        {
            var available = Math.Max(0, actionPoints);
            var ratio = available > 0 ? available / spent : 0;
            spent = available;
            Thrusting = false;
            return ratio > 0 ? thrust * ratio : null;
        }
        return thrust;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public static class PowerArmorJetpackFit
{
    private const ushort KeywordsProperty = 3;
    private const string JetpackKeyword = "dn_HasMisc_JetPack";

    public static bool Fitted(IRecordReader reader, string armoId) =>
        new DefaultItemMods().For(reader, armoId).Mods.Any(mod => reader.OmodProperties(mod)?
            .Where(row => row.Property == KeywordsProperty && row.FunctionType is 0 or 1 or 2
                && row.Value1Form is { } keyword && reader.EditorId(keyword.ToString()) == JetpackKeyword)
            .Select(row => (int?)row.FunctionType).LastOrDefault() is 0 or 2);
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
public sealed record PowerArmorPlacement(string Cell, double X, double Y, double Z, double Yaw);

public sealed class PowerArmorFrame
{
    public PowerArmorFrame(string refKey, string name = "")
    {
        RefKey = refKey;
        Name = name;
    }

    public string RefKey { get; }

    public string BaseKey { get; set; } = "";

    public PowerArmorPlacement? Placement { get; set; }

    public string Name { get; set; }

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

public readonly record struct PowerArmorPieceStrike(double Condition, bool Destroyed, bool TurnedCritical);

public sealed class PowerArmorSession : IPowerArmorSource, IActivationHandler
{
    private readonly Func<ActivationTarget, bool> _isFrame;
    private readonly Func<string, bool?> _isFusionCore;
    private readonly PlayerItems _items;
    private readonly Dictionary<string, PowerArmorFrame> _frames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _fusionCoreCache = new(StringComparer.OrdinalIgnoreCase);
    private int _coreCountRevision = -1;
    private int _cachedCoreCount;

    public PowerArmorSession(Func<ActivationTarget, bool> isFrame, Func<string, bool?> isFusionCore, PlayerItems items, PowerArmorDrain? drain = null)
    {
        _isFrame = isFrame;
        _isFusionCore = isFusionCore;
        _items = items;
        Model = drain;
    }

    public PowerArmorFrame? Occupied { get; private set; }

    public PowerArmorFrame? LastWorn { get; private set; }

    public Func<string, bool>? TakenByAnother { get; set; }

    public PowerArmorFrame? LastParked => LastWorn is { Placement: not null } frame && !ReferenceEquals(frame, Occupied) && TakenByAnother?.Invoke(frame.RefKey) != true ? frame : null;

    public void ForgetLastWorn(string frame)
    {
        if (string.Equals(LastWorn?.RefKey, frame, StringComparison.OrdinalIgnoreCase)) LastWorn = null;
    }

    public bool InArmor => Occupied != null;

    public const string DisallowedMessageSetting = "sPADisallowed";

    public string? FurnitureRefusal(FurnitureUse use, Ui.Records.IRecordReader? records) =>
        InArmor && use is FurnitureUse.Sit or FurnitureUse.Lay
            ? (records is null ? null : Ui.Records.GmstSettings.Text(records, DisallowedMessageSetting)) ?? string.Empty
            : null;

    public PowerArmorDrain? Model { get; set; }

    public PowerArmorSettings Settings { get; set; } = PowerArmorSettings.Default;

    public PowerArmorHudSettings HudSettings { get; set; } = PowerArmorHudSettings.Default;

    public Func<string, IReadOnlyList<PowerArmorPartId>?>? Pieces { get; set; }

    public Func<double, double?>? HealthFraction { get; set; }

    public Func<double, double?>? ActionPointsFraction { get; set; }

    public Func<double, double?>? RadiationFraction { get; set; }

    public Func<bool>? HeadlampOn { get; set; }

    public Func<double?>? BatteryDamageRate { get; set; }

    public Func<bool>? IsExitClear { get; set; }

    public bool Restoring { get; private set; }

    public int RestoreCount { get; private set; }

    public bool PowerLost => Occupied is { } f && (!f.HasCore || f.CoreCharge <= 0);

    public event Action<PowerArmorFrame>? Entered;

    public event Action<PowerArmorFrame>? Exited;

    public event Action<PowerArmorFrame, PowerArmorPartId>? PartCritical;

    public event Action<PowerArmorFrame, PowerArmorPartId>? PartBroken;

    private bool? IsFusionCoreCached(string itemId)
    {
        if (_fusionCoreCache.TryGetValue(itemId, out var cached)) return cached;
        if (_isFusionCore(itemId) is not { } isCore) return null;
        return _fusionCoreCache[itemId] = isCore;
    }

    private int ReserveCoreCount()
    {
        var revision = _items.Revision;
        if (_coreCountRevision == revision)
            return _cachedCoreCount;
        long total = 0;
        var complete = true;
        var entries = _items.Entries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Count <= 0) continue;
            var isCore = IsFusionCoreCached(entry.Id);
            complete &= isCore.HasValue;
            if (isCore == true) total += entry.Count;
        }
        _cachedCoreCount = (int)Math.Min(total, int.MaxValue);
        // A failed lookup leaves the revision unset so the next read retries it.
        _coreCountRevision = complete ? revision : -1;
        return _cachedCoreCount;
    }

    public PowerArmorState? Current => Occupied is { } f
        ? new PowerArmorState(f.Parts, f.CoreCharge, MinutesLeft(f), HudSettings.LowCoreThreshold, f.HasCore, f.Name,
            WarningText: PowerLost ? HudSettings.NoPowerExitPrompt : "")
        {
            HealthFraction = HealthFraction?.Invoke(f.CoreCharge),
            ActionPointsFraction = ActionPointsFraction?.Invoke(f.CoreCharge),
            LowPartThreshold = HudSettings.LowPartThreshold,
            CompassColor = HudSettings.CompassColor,
            RadiationFraction = RadiationFraction?.Invoke(f.CoreCharge),
            RadFullThreshold = HudSettings.RadFullThreshold,
            EmergencyLightBlinkTimerMs = HudSettings.EmergencyLightBlinkTimerMs,
            CoreCount = ReserveCoreCount(),
            HeadlampOn = HeadlampOn?.Invoke() ?? false,
        }
        : null;

    public Func<string, string?>? KeyFor { get; set; }

    public string? ResolveBinding(string role) => KeyFor?.Invoke(role);

    public PowerArmorFrame Frame(string refKey, string name = "")
    {
        if (!_frames.TryGetValue(refKey, out var frame)) _frames[refKey] = frame = new PowerArmorFrame(refKey, name);
        return frame;
    }

    public IEnumerable<PowerArmorFrame> Frames => _frames.Values;

    public PowerArmorFrame? Find(string refKey) => _frames.GetValueOrDefault(refKey);

    public bool HandlesTarget(ActivationTarget target) => target.RefKey.Length > 0 && _isFrame(target);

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
        var refusal = Occupied is not null && string.Equals(Occupied.RefKey, target.RefKey, StringComparison.OrdinalIgnoreCase) ? Exit() : Enter(frame);
        if (refusal == PowerArmorRefusal.None && InArmor) AutoLoadCore(frame);
        return refusal == PowerArmorRefusal.None ? new(ActivationStatus.Handled) : new(ActivationStatus.Blocked, refusal.ToString());
    }

    private const double EmptyCoreCharge = 0.01;

    public bool AutoLoadCore(PowerArmorFrame frame)
    {
        if (frame.HasCore && frame.CoreCharge > EmptyCoreCharge) return false;
        foreach (var entry in _items.Entries)
        {
            if (IsFusionCoreCached(entry.Id) != true || !(entry.State.Condition > EmptyCoreCharge) || !_items.Remove(entry.Id, entry.State, 1)) continue;
            frame.CoreKey = entry.Id;
            frame.CoreCharge = entry.State.Condition;
            return true;
        }
        return false;
    }

    public int FusionCoreCount() => ReserveCoreCount();

    public PowerArmorRefusal Enter(PowerArmorFrame frame)
    {
        if (InArmor) return PowerArmorRefusal.AlreadyInArmor;
        _fusionCoreCache.Clear();
        _coreCountRevision = -1;
        Occupied = frame;
        LastWorn = frame;
        frame.Placement = null;
        Entered?.Invoke(frame);
        return PowerArmorRefusal.None;
    }

    public PowerArmorSave? Capture()
    {
        if (_frames.Count == 0) return null;
        var frames = _frames.Values.Select(f => new PowerArmorFrameSave(f.RefKey, f.Name, f.CoreKey, f.CoreCharge, [.. f.Conditions])
        {
            Pieces = f.PieceKeys.Select(p => p ?? "").ToList(),
            StationPieces = f.StationPieces,
            Base = f.BaseKey,
            Station = f.StationKey,
            Placement = f.Placement,
        }).ToList();
        var pieceFacts = new Dictionary<string, IReadOnlyDictionary<string, double[]>>(StringComparer.Ordinal);
        foreach (var f in _frames.Values)
            if (SavePieces(f) is { } saved) pieceFacts[f.RefKey] = saved;
        return new PowerArmorSave(Occupied?.RefKey, frames)
        {
            FramePieceFacts = pieceFacts.Count > 0 ? pieceFacts : null,
            LastWorn = LastWorn?.RefKey,
        };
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
        LastWorn = null;
        _frames.Clear();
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
            frame.Placement = row.Placement;
            frame.PieceFacts = ReadPieces(save.FramePieceFacts is not null && save.FramePieceFacts.TryGetValue(row.Ref, out var savedFacts) ? savedFacts : null);
        }
        if (save.Occupied is { } occupied) Enter(Frame(occupied));
        if (save.LastWorn is { Length: > 0 } last && _frames.TryGetValue(last, out var lastFrame)) LastWorn = lastFrame;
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

    public bool HoldToExit(double heldSeconds, double thresholdSeconds) =>
        thresholdSeconds > 0 && heldSeconds >= thresholdSeconds && IsExitClear?.Invoke() != false && Exit() == PowerArmorRefusal.None;

    public PowerArmorRefusal InsertCore(PowerArmorFrame frame, string itemKey, double charge, PlayerItems store)
    {
        if (_isFusionCore(itemKey) != true) return PowerArmorRefusal.NotACore;
        if (frame.HasCore && frame.CoreCharge > EmptyCoreCharge) return PowerArmorRefusal.CoreAlreadyInstalled;
        if (!store.Remove(itemKey, 1)) return PowerArmorRefusal.NoneInInventory;
        frame.CoreKey = itemKey;
        frame.CoreCharge = Math.Clamp(charge, 0, 1);
        return PowerArmorRefusal.None;
    }

    private double EffectiveDamageRate(PowerArmorDrain d) =>
        BatteryDamageRate?.Invoke() is { } dynamicRate && double.IsFinite(dynamicRate) && dynamicRate >= 0
            ? dynamicRate
            : d.DamageRate;

    public void Drain(PowerArmorDrainKind kind, double amount = 1)
    {
        if (Occupied is not { HasCore: true } f || Model is not { Capacity: > 0 } d || !(amount > 0)) return;
        var units = d.Rates.Of(kind) * EffectiveDamageRate(d) * amount;
        if (!(units > 0)) return;
        f.CoreCharge = Math.Max(0, f.CoreCharge - units / d.Capacity);
        var spent = f.CoreKey;
        if (f.CoreCharge <= EmptyCoreCharge && AutoLoadCore(f) && f.CoreKey != spent) Model = null;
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

    public PowerArmorPieceStrike? Strike(PowerArmorPartId id, double hitDamage, double extraResistance, PowerArmorPieceFacts facts)
    {
        if (Occupied is not { } f || Settings.Limb is not { } rule || f.ConditionOf(id) is not { } before || !(before > 0) || !(facts.Health > 0) || !(hitDamage > 0)) return null;
        var health = before * facts.Health;
        var dealt = Math.Min(health, rule.PieceDamage(hitDamage, facts.ArmorRating + extraResistance) * Settings.PartDamageMultiplier);
        if (!(dealt > 0)) return null;
        var condition = Math.Max(0, Math.Floor(health - dealt + 1e-6)) / facts.Health;
        f.SetCondition(id, condition);
        var destroyed = condition <= 0;
        var turnedCritical = condition > 0 && before >= rule.CriticalFraction && condition < rule.CriticalFraction;
        if (destroyed) PartBroken?.Invoke(f, id);
        else if (turnedCritical) PartCritical?.Invoke(f, id);
        return new(condition, destroyed, turnedCritical);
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
        if (Occupied is { } f && (!f.HasCore || f.CoreCharge <= EmptyCoreCharge))
        {
            var previous = f.CoreKey;
            if (AutoLoadCore(f) && f.CoreKey != previous) Model = null;
        }
        if (running) Drain(PowerArmorDrainKind.Running, dt);
    }

    private int MinutesLeft(PowerArmorFrame f)
    {
        if (!f.HasCore || Model is not { Capacity: > 0 } d || d.Rates.PerSecondRunning <= 0) return -1;
        var damageRate = EffectiveDamageRate(d);
        if (damageRate <= 0) return -1;
        var seconds = f.CoreCharge * d.Capacity / (d.Rates.PerSecondRunning * damageRate);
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
}
