using System.Collections.Generic;
using System;
using LockKind = Radicle.Interop.Native.LockKind;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Lockpick;

public enum LockLevel
{
    Novice,
    Advanced,
    Expert,
    Master,
}

public enum LockpickPhase
{
    Active,
    Solved,
    OutOfPins,
}

public enum LockpickOutcome
{
    Unlocked,
    Cancelled,
    OutOfPins,
    Aborted,
}

public enum LockpickTurnKey
{
    W,
    A,
    S,
    D,
    PadA,
    PadStickX,
    PadStickY,
}

public enum LockpickCancelKey
{
    Escape,
    PadB,
}

public readonly record struct LockpickView(
    LockLevel Level,
    double PickAngle,
    double TurnAngle,
    double Condition,
    int PinsLeft,
    bool Stressed,
    LockpickPhase Phase);

public interface ILockpickSession
{
    LockpickView View { get; }

    bool StillValid { get; }

    void MovePick(double degrees);

    void Step(double turnInput, double seconds);

    IReadOnlyList<string> DrainCues();
}

public sealed record LockpickEntry(string Reason, ILockpickSession? Session)
{
    public bool IsReady => Session is not null;

    public LockpickGateDecision? Gate { get; init; }

    public LockLevel? Level { get; init; }
}

public interface ILockpickRules
{
    LockpickEntry Begin(string lockId);
}

public sealed record LockpickOptions
{
    public double MouseDegreesPerPixel { get; init; } = 0.25;
    public double StickDeadZone { get; init; } = 0.15;
    public double StickDegreesPerSecond { get; init; } = 400;
    public double UnlockDelay { get; init; } = 1.5;
    public string MouseInstruction { get; init; } = "Move the mouse to aim the pick. Hold W, A, S or D to turn the lock.";
    public string ControllerInstruction { get; init; } = "Move the left stick to aim the pick. Hold A to turn the lock.";
    public string OutOfPinsText { get; init; } = GameText.Of("sOutOfLockpicks", "Out of bobby pins.");
    public string RefusedText { get; init; } = GameText.Of("sImpossibleLock", "This lock cannot be picked.");
    public string PerkRefusedText { get; init; } = GameText.Of("sLockpickInsufficientPerks", "Requires the Locksmith perk.");
}

public interface ILockpickSessions
{
    ILockpickSession? Start(string lockId, LockLevel level);
}

public sealed class RecordLockpickRules : ILockpickRules
{
    private readonly IRecordReader _reader;
    private readonly ILockpickSessions _sessions;
    private readonly LockpickOptions _options;
    private readonly IPerkTierGate? _perks;
    private readonly string _playerKey;

    public RecordLockpickRules(IRecordReader reader, ILockpickSessions sessions, LockpickOptions? options = null, IPerkTierGate? perks = null, string playerKey = "")
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(sessions);
        _reader = reader;
        _sessions = sessions;
        _options = options ?? new LockpickOptions();
        _perks = perks;
        _playerKey = playerKey ?? string.Empty;
    }

    public LockpickEntry Begin(string lockId)
    {
        if (_reader.Lock(lockId) is not { HasLockData: true } data || Level(data.Kind) is not { } level)
            return new LockpickEntry(_options.RefusedText, null);
        if (_perks is not null)
        {
            var gate = DevicePerkGates.LockpickGate(_playerKey, level, _reader, _perks);
            if (!gate.Allowed)
                return new LockpickEntry(_options.PerkRefusedText, null) { Gate = gate, Level = level };
        }
        var session = _sessions.Start(lockId, level);
        var entry = session is null ? new LockpickEntry(_options.OutOfPinsText, null) : new LockpickEntry(string.Empty, session);
        return _perks is null ? entry : entry with { Gate = DevicePerkGates.LockpickGate(_playerKey, level, _reader, _perks), Level = level };
    }

    public static LockLevel? Level(LockKind kind) => kind switch
    {
        LockKind.Novice => LockLevel.Novice,
        LockKind.Advanced => LockLevel.Advanced,
        LockKind.Expert => LockLevel.Expert,
        LockKind.Master => LockLevel.Master,
        _ => null,
    };
}

public interface IPinStock
{
    int Count { get; }
    bool Take();
}

public sealed class PlayerPinStock : IPinStock
{
    private readonly PlayerItems _items;
    private readonly string _key;

    public PlayerPinStock(PlayerItems items, string key)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(key);
        _items = items;
        _key = key;
    }

    public int Count => _items.CountOf(_key);

    public bool Take() => _items.Remove(_key, 1);
}

public readonly record struct LockCurve(float? Base, float? Mult)
{
    public static bool AnyPresent(params LockCurve[] curves)
    {
        foreach (var curve in curves)
            if (curve.Base is not null || curve.Mult is not null)
                return true;
        return false;
    }

    public double? At(double rank) => (Base, Mult) switch
    {
        ({ } b, { } m) => b + (double)m * rank,
        _ => null,
    };

    public double? Scaled(double rank, double scale) =>
        At(rank) is { } value ? Math.Max(0, value * scale) : null;
}

public readonly record struct LockpickSkillCurves(LockCurve SweetSpot, LockCurve PartialPick);

public readonly record struct LockpickTierRows(
    IReadOnlyList<float?>? BreakSeconds,
    IReadOnlyList<float?>? SweetSpots,
    IReadOnlyList<float?>? PartialPicks);

public sealed record LockpickTuning(LockpickSkillCurves Curves, LockpickTierRows Tiers)
{
    public LockpickTuning(float? sweetSpotBase = null, float? sweetSpotMult = null, float? partialPickBase = null, float? partialPickMult = null, IReadOnlyList<float?>? breakSeconds = null, IReadOnlyList<float?>? sweetSpots = null, IReadOnlyList<float?>? partialPicks = null)
        : this(new LockpickSkillCurves(new LockCurve(sweetSpotBase, sweetSpotMult), new LockCurve(partialPickBase, partialPickMult)), new LockpickTierRows(breakSeconds, sweetSpots, partialPicks))
    {
    }

    public float? SweetSpotBase => Curves.SweetSpot.Base;

    public float? SweetSpotMult => Curves.SweetSpot.Mult;

    public float? PartialPickBase => Curves.PartialPick.Base;

    public float? PartialPickMult => Curves.PartialPick.Mult;

    public IReadOnlyList<float?>? BreakSeconds => Tiers.BreakSeconds;

    public IReadOnlyList<float?>? SweetSpots => Tiers.SweetSpots;

    public IReadOnlyList<float?>? PartialPicks => Tiers.PartialPicks;
    public const string SweetSpotBaseSetting = "fLockpickSkillSweetSpotBase";
    public const string SweetSpotMultSetting = "fLockpickSkillSweetSpotMult";
    public const string PartialPickBaseSetting = "fLockpickSkillPartialPickBase";
    public const string PartialPickMultSetting = "fLockpickSkillPartialPickMult";
    public const string SweetSpotNoviceSetting = "fSweetSpotEasy";
    public const string SweetSpotAdvancedSetting = "fSweetSpotAverage";
    public const string SweetSpotExpertSetting = "fSweetSpotHard";
    public const string SweetSpotMasterSetting = "fSweetSpotVeryHard";
    public const string PartialPickNoviceSetting = "fPartialPickEasy";
    public const string PartialPickAdvancedSetting = "fPartialPickAverage";
    public const string PartialPickExpertSetting = "fPartialPickHard";
    public const string PartialPickMasterSetting = "fPartialPickVeryHard";
    public const string BreakNoviceSetting = "fLockpickBreakApprentice";
    public const string BreakAdvancedSetting = "fLockpickBreakAdept";
    public const string BreakExpertSetting = "fLockpickBreakExpert";
    public const string BreakMasterSetting = "fLockpickBreakMaster";

    private LockCurve SweetSpot => new(SweetSpotBase, SweetSpotMult);

    private LockCurve PartialPick => new(PartialPickBase, PartialPickMult);

    private static float? Clean(float? value) => value is { } v && float.IsFinite(v) && v >= 0 ? v : null;

    private static float? Row(IRecordReader reader, string editorId) =>
        Clean(GmstSettings.FloatOrNull(reader, editorId));

    private static LockCurve ReadCurve(IRecordReader reader, string baseSetting, string multSetting) =>
        new(Row(reader, baseSetting), Row(reader, multSetting));

    private float? BreakAt(LockLevel level) => BreakSeconds is { Count: > 3 } slots ? slots[(int)level] : null;

    private float? SweetAt(LockLevel level) => SweetSpots is { Count: > 3 } slots ? slots[(int)level] : null;

    private float? PartialAt(LockLevel level) => PartialPicks is { Count: > 3 } slots ? slots[(int)level] : null;

    private static bool AnyPresent(IReadOnlyList<float?>? slots) => slots is not null && slots.Any(slot => slot is not null);

    public static LockpickTuning Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var curves = new LockpickSkillCurves(
            ReadCurve(reader, SweetSpotBaseSetting, SweetSpotMultSetting),
            ReadCurve(reader, PartialPickBaseSetting, PartialPickMultSetting));
        var tiers = new LockpickTierRows(
            [Row(reader, BreakNoviceSetting), Row(reader, BreakAdvancedSetting), Row(reader, BreakExpertSetting), Row(reader, BreakMasterSetting)],
            [Row(reader, SweetSpotNoviceSetting), Row(reader, SweetSpotAdvancedSetting), Row(reader, SweetSpotExpertSetting), Row(reader, SweetSpotMasterSetting)],
            [Row(reader, PartialPickNoviceSetting), Row(reader, PartialPickAdvancedSetting), Row(reader, PartialPickExpertSetting), Row(reader, PartialPickMasterSetting)]);
        return new LockpickTuning(curves, tiers);
    }

    public bool HasAny => LockCurve.AnyPresent(SweetSpot, PartialPick) || AnyPresent(BreakSeconds) || AnyPresent(SweetSpots) || AnyPresent(PartialPicks);

    public double SweetWindow(LockLevel level, double lockpickSkill, double fallback) =>
        SweetAt(level) is { } tier ? tier : SweetSpot.Scaled(ClampedSkill(lockpickSkill), BobbyPinSessions.SweetRange) ?? fallback;

    public double Tolerance(LockLevel level, double lockpickSkill, double fallback) =>
        PartialAt(level) is { } tier ? tier : PartialPick.Scaled(ClampedSkill(lockpickSkill), BobbyPinSessions.SweetRange) ?? fallback;

    public double StressDrain(LockLevel level, double fallback) =>
        BreakSecondsFor(level) is { } seconds && seconds > 0 ? BobbyPinSession.MaxCondition / seconds : fallback;

    public float? BreakRate(LockLevel level) => BreakSecondsFor(level);

    public float? BreakSecondsFor(LockLevel level) => BreakAt(level);

    private static double ClampedSkill(double lockpickSkill) =>
        double.IsFinite(lockpickSkill) ? Math.Clamp(lockpickSkill, 0, 100) : 0;
}

public sealed record BobbyPinSessionTuning(LockpickGmstSettings? Gmst, LockpickTuning? Tuning, double LockpickSkill, Func<double>? Roll);

public sealed class BobbyPinSessionOptions
{
    public BobbyPinSessionOptions(double sweetAngle, double sweetWindow = BobbyPinSession.SweetWindow, BobbyPinSessionTuning? tuning = null)
    {
        SweetAngle = sweetAngle;
        SweetWindow = sweetWindow;
        TuningConfig = tuning;
    }

    public double SweetAngle { get; }
    public double SweetWindow { get; }
    public BobbyPinSessionTuning? TuningConfig { get; }
    public LockpickGmstSettings? Gmst => TuningConfig?.Gmst;
    public Func<double>? Roll => TuningConfig?.Roll;
    public LockpickTuning? Tuning => TuningConfig?.Tuning;
    public double LockpickSkill => TuningConfig?.LockpickSkill ?? 0;
    public bool SweetWindowPrecomputed { get; init; }
    public bool Unbreakable { get; init; }
}

public sealed record BobbyPinSessionSkillSources(
    Func<LockLevel, double>? LockpickSkill = null,
    LockpickGmstSettings? Gmst = null,
    Func<double>? Roll = null);

public sealed record BobbyPinSessionsConfig(
    IPinStock? Pins,
    ILockpickSweetSpot? SweetSpot = null,
    LockpickTuning? Tuning = null,
    BobbyPinSessionSkillSources? Sources = null,
    Func<bool>? Unbreakable = null);

public sealed class BobbyPinSession : ILockpickSession
{
    public const double MaxTurn = 90;
    public const double TurnSpeed = 120;
    public const double ReleaseSpeed = 240;
    private const double DefaultBreakRatePerSecond = 60;
    public const double StressDrain = DefaultBreakRatePerSecond;
    public const double SweetWindow = 1.5;
    public const double MaxCondition = 100;

    private readonly IPinStock _pins;
    private readonly double _sweet;
    private readonly double _tolerance;
    private readonly double _sweetWindow;
    private readonly LockpickGmstSettings _gmst;
    private readonly Func<double> _roll;
    private readonly double _stressDrain;
    private readonly double _breakDamage;
    private readonly bool _unbreakable;
    private readonly List<string> _cues = new();
    private double _pick;
    private double _turn;
    private double _condition = MaxCondition;
    private bool _stressed;
    private bool _turnHeld;
    private LockpickPhase _phase = LockpickPhase.Active;

    public BobbyPinSession(LockLevel level, IPinStock pins, BobbyPinSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(pins);
        ArgumentNullException.ThrowIfNull(options);
        var tuning = options.Tuning;
        var skill = options.LockpickSkill;
        var sweetWindow = options.SweetWindow;
        Level = level;
        Tuning = tuning;
        _pins = pins;
        _sweet = Math.Clamp(options.SweetAngle, -MaxTurn, MaxTurn);
        _gmst = options.Gmst ?? LockpickGmstSettings.Default;
        _roll = options.Roll ?? (() => Random.Shared.NextDouble());
        _tolerance = tuning?.Tolerance(level, skill, Tolerance(level)) ?? Tolerance(level);
        var fallbackWindow = double.IsFinite(sweetWindow) ? Math.Clamp(sweetWindow, 0, MaxTurn) : SweetWindow;
        if (options.SweetWindowPrecomputed)
        {
            _sweetWindow = fallbackWindow;
        }
        else
        {
            var fromGmst = _gmst.SweetSpotWindow(level);
            _sweetWindow = tuning?.SweetWindow(level, skill, fromGmst > 0 ? Math.Clamp(fromGmst, 0, MaxTurn) : fallbackWindow) ?? (fromGmst > 0 ? Math.Clamp(fromGmst, 0, MaxTurn) : fallbackWindow);
        }
        if (!double.IsFinite(_sweetWindow)) _sweetWindow = SweetWindow;
        _stressDrain = tuning?.StressDrain(level, StressDrain) ?? StressDrain;
        _breakDamage = _gmst.BreakDamageFor(level);
        _unbreakable = options.Unbreakable;
    }

    public LockpickTuning? Tuning { get; }

    public LockLevel Level { get; }

    public LockpickView View => new(Level, _pick, _turn, _condition, _pins.Count, _stressed, _phase);

    public bool StillValid => true;

    public static double Tolerance(LockLevel level) => level switch
    {
        LockLevel.Novice => 40,
        LockLevel.Advanced => 30,
        LockLevel.Expert => 20,
        _ => 12,
    };

    public void MovePick(double degrees)
    {
        if (_phase == LockpickPhase.Active && double.IsFinite(degrees)) _pick = Math.Clamp(_pick + degrees, -MaxTurn, MaxTurn);
    }

    public void Step(double turnInput, double seconds)
    {
        if (_phase != LockpickPhase.Active) return;
        if (turnInput <= 0)
        {
            _turnHeld = false;
            SetStressed(false);
            _turn = Math.Max(0, _turn - ReleaseSpeed * seconds);
            return;
        }
        var allowed = MaxTurn * (1 - Math.Min(Math.Max(0, Math.Abs(_pick - _sweet) - _sweetWindow) / _tolerance, 1));
        if (!_turnHeld) _cues.Add("cylinder_turn");
        _turnHeld = true;
        _turn = Math.Min(MaxTurn, _turn + TurnSpeed * seconds);
        SetStressed(_turn > allowed);
        if (_stressed)
        {
            _turn = allowed;
            if (_unbreakable) return;
            _condition -= _stressDrain * seconds;
            if (_breakDamage > 0) _condition -= _breakDamage * seconds;
            if (_condition <= 0 || GmstBreaks(seconds)) BreakPin();
        }
        else if (_turn >= MaxTurn)
        {
            _phase = LockpickPhase.Solved;
            _cues.Add("unlock");
        }
    }

    public IReadOnlyList<string> DrainCues()
    {
        var cues = _cues.ToArray();
        _cues.Clear();
        return cues;
    }

    private void SetStressed(bool stressed)
    {
        if (stressed == _stressed) return;
        _stressed = stressed;
        if (stressed)
        {
            _cues.Add("cylinder_stop");
            _cues.Add("tension_start");
        }
        else
        {
            _cues.Add("tension_stop");
        }
    }

    private bool GmstBreaks(double seconds)
    {
        var rate = _gmst.BreakChancePerSecond;
        var step = double.IsFinite(seconds) && seconds > 0 ? seconds : 0;
        return rate > 0 && step > 0 && _roll() < 1 - Math.Exp(-rate * step);
    }

    private void BreakPin()
    {
        SetStressed(false);
        _cues.Add("pin_break");
        _pins.Take();
        _condition = MaxCondition;
        _turn = 0;
        if (_pins.Count <= 0) _phase = LockpickPhase.OutOfPins;
    }
}

public interface ILockpickSweetSpot
{
    double Adjust(string lockId, double value);
}

public sealed class BobbyPinSessions : ILockpickSessions
{
    private readonly BobbyPinSessionsConfig _config;

    public BobbyPinSessions(IPinStock? pins, ILockpickSweetSpot? sweetSpot = null, LockpickTuning? tuning = null,
        BobbyPinSessionSkillSources? sources = null)
        : this(new BobbyPinSessionsConfig(pins, sweetSpot, tuning, sources))
    {
    }

    public BobbyPinSessions(BobbyPinSessionsConfig? config)
    {
        _config = config ?? new BobbyPinSessionsConfig(null);
        Gmst = _config.Sources?.Gmst ?? LockpickGmstSettings.Default;
    }

    public const string EditorId = "BobbyPin";
    public const string Signature = "MISC";
    public const double SweetRange = 60;

    public LockpickGmstSettings Gmst { get; }

    public ILockpickSession? Start(string lockId, LockLevel level)
    {
        if (_config.Pins is not { Count: > 0 } pins) return null;
        var skill = _config.Sources?.LockpickSkill?.Invoke(level) ?? 0;
        var gmstWindow = Gmst.SweetSpotWindow(level);
        var baseWindow = gmstWindow > 0 ? Math.Clamp(gmstWindow, 0, BobbyPinSession.MaxTurn) : BobbyPinSession.SweetWindow;
        var tunedWindow = _config.Tuning?.SweetWindow(level, skill, baseWindow) ?? baseWindow;
        var window = _config.SweetSpot?.Adjust(lockId, tunedWindow) ?? tunedWindow;
        var tuning = new BobbyPinSessionTuning(Gmst, _config.Tuning, skill, _config.Sources?.Roll);
        var options = new BobbyPinSessionOptions(SweetAngle(lockId), window, tuning)
        {
            SweetWindowPrecomputed = true,
            Unbreakable = _config.Unbreakable?.Invoke() ?? false,
        };
        return new BobbyPinSession(level, pins, options);
    }

    public static double SweetAngle(string lockId)
    {
        var hash = 2166136261u;
        foreach (var c in lockId.ToLowerInvariant()) hash = (hash ^ c) * 16777619u;
        return hash % 10001 / 10000.0 * 2 * SweetRange - SweetRange;
    }
}
