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
    LockBroken,
}

public enum LockpickOutcome
{
    Unlocked,
    Cancelled,
    OutOfPins,
    Aborted,
    LockBroken,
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
    public string LockBrokenText { get; init; } = GameText.Of("sLockBroken", "The lock has been broken.");
    public string RefusedText { get; init; } = GameText.Of("sImpossibleLock", "This lock cannot be picked.");
    public string PerkRefusedText { get; init; } = GameText.Of("sLockpickInsufficientPerks", "Requires the Locksmith perk.");
    public string PerkUnreadableText { get; init; } = "The perk data for this lock could not be read.";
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
    private readonly Func<string, LockKind>? _kind;
    private readonly Func<string, bool>? _isBroken;

    public RecordLockpickRules(IRecordReader reader, ILockpickSessions sessions, LockpickOptions? options = null, IPerkTierGate? perks = null, string playerKey = "",
        Func<string, LockKind>? kind = null, Func<string, bool>? isBroken = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(sessions);
        _reader = reader;
        _sessions = sessions;
        _options = options ?? new LockpickOptions();
        _perks = perks;
        _playerKey = playerKey ?? string.Empty;
        _kind = kind;
        _isBroken = isBroken;
    }

    public LockpickEntry Begin(string lockId)
    {
        if (_isBroken?.Invoke(lockId) == true)
            return new LockpickEntry(_options.RefusedText, null);
        if (_reader.Lock(lockId) is not { HasLockData: true } data || Level(_kind?.Invoke(lockId) ?? data.Kind) is not { } level)
            return new LockpickEntry(_options.RefusedText, null);
        if (_perks is not null)
        {
            var gate = DevicePerkGates.LockpickGate(_playerKey, level, _perks);
            if (!gate.Allowed)
                return new LockpickEntry(gate.Incomplete ? _options.PerkUnreadableText : _options.PerkRefusedText, null) { Gate = gate, Level = level };
        }
        var session = _sessions.Start(lockId, level);
        var entry = session is null ? new LockpickEntry(_options.OutOfPinsText, null) : new LockpickEntry(string.Empty, session);
        return _perks is null ? entry : entry with { Gate = DevicePerkGates.LockpickGate(_playerKey, level, _perks), Level = level };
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

public sealed class MasterKeyPinStock : IPinStock
{
    public static MasterKeyPinStock Instance { get; } = new();

    public int Count => 1;

    public bool Take() => true;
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

    public bool Take() => _items.Spend(_key, 1);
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

public readonly record struct LockpickSkillCurves(LockCurve SweetSpot, LockCurve PartialPick, LockCurve BreakSkill = default);

public readonly record struct LockpickTierRows(
    IReadOnlyList<float?>? BreakSeconds,
    IReadOnlyList<float?>? SweetSpots,
    IReadOnlyList<float?>? PartialPicks);

public sealed record LockpickTuning(LockpickSkillCurves Curves, LockpickTierRows Tiers)
{
    public LockpickTuning(float? sweetSpotBase = null, float? sweetSpotMult = null, float? partialPickBase = null, float? partialPickMult = null, IReadOnlyList<float?>? breakSeconds = null, IReadOnlyList<float?>? sweetSpots = null, IReadOnlyList<float?>? partialPicks = null, float? breakSkillBase = null, float? breakSkillMult = null)
        : this(new LockpickSkillCurves(new LockCurve(sweetSpotBase, sweetSpotMult), new LockCurve(partialPickBase, partialPickMult), new LockCurve(breakSkillBase, breakSkillMult)), new LockpickTierRows(breakSeconds, sweetSpots, partialPicks))
    {
    }

    public float? SweetSpotBase => Curves.SweetSpot.Base;

    public float? SweetSpotMult => Curves.SweetSpot.Mult;

    public float? PartialPickBase => Curves.PartialPick.Base;

    public float? PartialPickMult => Curves.PartialPick.Mult;

    public float? BreakSkillBase => Curves.BreakSkill.Base;

    public float? BreakSkillMult => Curves.BreakSkill.Mult;

    public IReadOnlyList<float?>? BreakSeconds => Tiers.BreakSeconds;

    public IReadOnlyList<float?>? SweetSpots => Tiers.SweetSpots;

    public IReadOnlyList<float?>? PartialPicks => Tiers.PartialPicks;
    public const string SweetSpotBaseSetting = "fLockpickSkillSweetSpotBase";
    public const string SweetSpotMultSetting = "fLockpickSkillSweetSpotMult";
    public const string PartialPickBaseSetting = "fLockpickSkillPartialPickBase";
    public const string PartialPickMultSetting = "fLockpickSkillPartialPickMult";
    public const string BreakSkillBaseSetting = "fLockpickBreakSkillBase";
    public const string BreakSkillMultSetting = "fLockpickBreakSkillMult";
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

    private LockCurve BreakSkill => new(BreakSkillBase, BreakSkillMult);

    private static float? Clean(float? value) => value is { } v && float.IsFinite(v) && v >= 0 ? v : null;

    private static float? Row(IRecordReader reader, string editorId) =>
        Clean(GmstSettings.FloatOrNull(reader, editorId));

    private static float? BreakRow(IRecordReader reader, string editorId) =>
        GmstSettings.FloatOrNull(reader, editorId) is { } v && float.IsFinite(v) ? v : null;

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
            ReadCurve(reader, PartialPickBaseSetting, PartialPickMultSetting),
            ReadCurve(reader, BreakSkillBaseSetting, BreakSkillMultSetting));
        var tiers = new LockpickTierRows(
            [BreakRow(reader, BreakNoviceSetting), BreakRow(reader, BreakAdvancedSetting), BreakRow(reader, BreakExpertSetting), BreakRow(reader, BreakMasterSetting)],
            [Row(reader, SweetSpotNoviceSetting), Row(reader, SweetSpotAdvancedSetting), Row(reader, SweetSpotExpertSetting), Row(reader, SweetSpotMasterSetting)],
            [Row(reader, PartialPickNoviceSetting), Row(reader, PartialPickAdvancedSetting), Row(reader, PartialPickExpertSetting), Row(reader, PartialPickMasterSetting)]);
        return new LockpickTuning(curves, tiers);
    }

    public bool HasAny => LockCurve.AnyPresent(SweetSpot, PartialPick, BreakSkill) || AnyPresent(BreakSeconds) || AnyPresent(SweetSpots) || AnyPresent(PartialPicks);

    public double SweetWindow(LockLevel level, double lockpickSkill, double fallback)
    {
        var skill = ClampedSkill(lockpickSkill);
        var scale = SweetSpot.At(skill);
        if (SweetAt(level) is { } tier)
            return scale is { } factor ? Math.Max(0, tier * factor) : tier;
        return SweetSpot.Scaled(skill, BobbyPinSessions.SweetRange) ?? fallback;
    }

    public double Tolerance(LockLevel level, double lockpickSkill, double fallback)
    {
        var skill = ClampedSkill(lockpickSkill);
        var scale = PartialPick.At(skill);
        if (PartialAt(level) is { } tier)
            return scale is { } factor ? Math.Max(0, tier * factor) : tier;
        return PartialPick.Scaled(skill, BobbyPinSessions.SweetRange) ?? fallback;
    }

    public double StressDrain(LockLevel level, double fallback) =>
        StressDrain(level, 0, fallback);

    public double StressDrain(LockLevel level, double lockpickSkill, double fallback) =>
        BreakSecondsFor(level, lockpickSkill) is { } seconds && seconds > 0 ? BobbyPinSession.MaxCondition / seconds : fallback;

    public float? BreakSecondsFor(LockLevel level) => BreakAt(level);

    public double? BreakSecondsFor(LockLevel level, double lockpickSkill)
    {
        if (BreakAt(level) is not { } tier)
            return null;
        if (tier <= 0)
            return tier;
        var scale = BreakSkill.At(ClampedSkill(lockpickSkill));
        return scale is { } factor ? Math.Max(0, tier * factor) : tier;
    }

    private static double ClampedSkill(double lockpickSkill) =>
        double.IsFinite(lockpickSkill) ? Math.Clamp(lockpickSkill, 0, 100) : 0;
}

public sealed record BobbyPinSessionTuning(LockpickGmstSettings? Gmst, LockpickTuning? Tuning, double LockpickSkill);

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
    public LockpickTuning? Tuning => TuningConfig?.Tuning;
    public double LockpickSkill => TuningConfig?.LockpickSkill ?? 0;
    public bool SweetWindowPrecomputed { get; init; }
    public bool Unbreakable { get; init; }
    public double BrokenPinSweetSpotBonus { get; init; }
    public double StartingAngleFraction { get; init; }
}

public sealed record BobbyPinSessionSkillSources(
    Func<LockLevel, double>? LockpickSkill = null,
    LockpickGmstSettings? Gmst = null);

public sealed record BobbyPinSessionsConfig(
    IPinStock? Pins,
    ILockpickSweetSpot? SweetSpot = null,
    LockpickTuning? Tuning = null,
    BobbyPinSessionSkillSources? Sources = null,
    Func<bool>? Unbreakable = null,
    Func<bool>? HasMasterKey = null,
    double BrokenPinSweetSpotBonus = 0,
    Func<string, double>? StartingAngleFraction = null);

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
    private double _sweetWindow;
    private readonly double _brokenPinSweetSpotBonus;
    private readonly LockpickGmstSettings _gmst;
    private readonly double? _breakSeconds;
    private readonly double _stressDrain;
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
        var startFraction = double.IsFinite(options.StartingAngleFraction) ? Math.Clamp(options.StartingAngleFraction, 0, 1) : 0;
        _pick = Math.Clamp(_sweet * startFraction, -MaxTurn, MaxTurn);
        _gmst = options.Gmst ?? LockpickGmstSettings.Default;
        _tolerance = tuning?.Tolerance(level, skill, Tolerance(level)) ?? Tolerance(level);
        var fallbackWindow = double.IsFinite(sweetWindow) ? Math.Clamp(sweetWindow, 0, MaxTurn * 2) : SweetWindow;
        if (options.SweetWindowPrecomputed)
        {
            _sweetWindow = fallbackWindow;
        }
        else
        {
            var fromGmst = _gmst.SweetSpotWindow(level);
            var gmstWindow = fromGmst > 0 ? Math.Clamp(fromGmst, 0, MaxTurn * 2) : fallbackWindow;
            _sweetWindow = tuning?.SweetWindow(level, skill, gmstWindow) ?? gmstWindow;
        }
        if (!double.IsFinite(_sweetWindow)) _sweetWindow = SweetWindow;
        _brokenPinSweetSpotBonus = double.IsFinite(options.BrokenPinSweetSpotBonus) && options.BrokenPinSweetSpotBonus > 0
            ? options.BrokenPinSweetSpotBonus
            : 0;
        _breakSeconds = tuning?.BreakSecondsFor(level, skill);
        _stressDrain = tuning?.StressDrain(level, skill, StressDrain) ?? StressDrain;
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
        if (_phase == LockpickPhase.Active && !_turnHeld && _turn <= 0 && double.IsFinite(degrees))
            _pick = Math.Clamp(_pick + degrees, -MaxTurn, MaxTurn);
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
        var diff = Math.Abs(_pick - _sweet);
        var halfSweet = _sweetWindow * 0.5;
        var allowed = diff <= halfSweet
            ? MaxTurn
            : _tolerance > 0 ? MaxTurn * (1 - Math.Min((diff - halfSweet) / _tolerance, 1)) : 0;
        if (!_turnHeld) _cues.Add("cylinder_turn");
        _turnHeld = true;
        _turn = Math.Min(MaxTurn, _turn + TurnSpeed * seconds);
        SetStressed(_turn > allowed);
        if (_stressed)
        {
            _turn = allowed;
            if (_unbreakable) return;
            ApplyPickDamage(seconds);
            if (_condition <= 0) BreakPin();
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

    private void ApplyPickDamage(double seconds)
    {
        // Constraint: the game breaks at once only on exactly zero; a negative time heals the pin.
        if (_breakSeconds is { } breakSeconds)
            _condition = breakSeconds == 0 ? 0 : _condition - MaxCondition / breakSeconds * seconds;
        else
            _condition -= _stressDrain * seconds;
        _condition = double.IsFinite(_condition) ? Math.Clamp(_condition, 0, MaxCondition) : 0;
    }

    private void BreakPin()
    {
        SetStressed(false);
        _cues.Add("pin_break");
        _pins.Take();
        if (_brokenPinSweetSpotBonus > 0)
            _sweetWindow = Math.Min(MaxTurn * 2, _sweetWindow * (1.0 + _brokenPinSweetSpotBonus));
        _condition = MaxCondition;
        _turn = 0;
        _pick = 0;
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
    public const string MasterKeyDefaultObjectUse = "MKEY";
    public const string MasterKeyDefaultObject = "MasterKey_DO";
    public const string DefaultObjectSignature = "DFOB";
    public const string DefaultObjectLinkPath = "DFOB\\Object";
    public const double SweetRange = 60;

    public LockpickGmstSettings Gmst { get; }

    public ILockpickSession? Start(string lockId, LockLevel level)
    {
        var hasMasterKey = _config.HasMasterKey?.Invoke() == true;
        var pins = _config.Pins is { Count: > 0 } held
            ? held
            : hasMasterKey ? MasterKeyPinStock.Instance : null;
        if (pins is null) return null;
        var skill = _config.Sources?.LockpickSkill?.Invoke(level) ?? 0;
        var gmstWindow = Gmst.SweetSpotWindow(level);
        var baseWindow = gmstWindow > 0 ? Math.Clamp(gmstWindow, 0, BobbyPinSession.MaxTurn * 2) : BobbyPinSession.SweetWindow;
        var tunedWindow = _config.Tuning?.SweetWindow(level, skill, baseWindow) ?? baseWindow;
        var window = _config.SweetSpot?.Adjust(lockId, tunedWindow) ?? tunedWindow;
        var tuning = new BobbyPinSessionTuning(Gmst, _config.Tuning, skill);
        var options = new BobbyPinSessionOptions(SweetAngle(lockId), window, tuning)
        {
            SweetWindowPrecomputed = true,
            Unbreakable = hasMasterKey || (_config.Unbreakable?.Invoke() ?? false),
            BrokenPinSweetSpotBonus = _config.BrokenPinSweetSpotBonus,
            StartingAngleFraction = _config.StartingAngleFraction?.Invoke(lockId) ?? 0,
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
