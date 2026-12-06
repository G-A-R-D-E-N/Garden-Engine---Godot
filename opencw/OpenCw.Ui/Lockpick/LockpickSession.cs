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
    public string OutOfPinsText { get; init; } = "Out of bobby pins.";
    public string RefusedText { get; init; } = "This lock cannot be picked.";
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

    public RecordLockpickRules(IRecordReader reader, ILockpickSessions sessions, LockpickOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(sessions);
        _reader = reader;
        _sessions = sessions;
        _options = options ?? new LockpickOptions();
    }

    public LockpickEntry Begin(string lockId)
    {
        if (_reader.Lock(lockId) is not { HasLockData: true } data || Level(data.Kind) is not { } level)
            return new LockpickEntry(_options.RefusedText, null);
        var session = _sessions.Start(lockId, level);
        return session is null ? new LockpickEntry(_options.OutOfPinsText, null) : new LockpickEntry(string.Empty, session);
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

public sealed class PlayerPinStock(PlayerItems items, string key) : IPinStock
{
    public int Count => items.CountOf(key);

    public bool Take() => items.Remove(key, 1);
}

public sealed class BobbyPinSession : ILockpickSession
{
    public const double MaxTurn = 90;
    public const double TurnSpeed = 120;
    public const double ReleaseSpeed = 240;
    public const double StressDrain = 60;
    public const double SweetWindow = 1.5;

    private readonly IPinStock _pins;
    private readonly double _sweet;
    private readonly double _tolerance;
    private readonly double _sweetWindow;
    private readonly List<string> _cues = new();
    private double _pick;
    private double _turn;
    private double _condition = 100;
    private bool _stressed;
    private bool _turnHeld;
    private LockpickPhase _phase = LockpickPhase.Active;

    public BobbyPinSession(LockLevel level, IPinStock pins, double sweetAngle, double sweetWindow = SweetWindow)
    {
        ArgumentNullException.ThrowIfNull(pins);
        Level = level;
        _pins = pins;
        _sweet = Math.Clamp(sweetAngle, -MaxTurn, MaxTurn);
        _tolerance = Tolerance(level);
        _sweetWindow = double.IsFinite(sweetWindow) ? Math.Clamp(sweetWindow, 0, MaxTurn) : SweetWindow;
    }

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
            _condition -= StressDrain * seconds;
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

    private void BreakPin()
    {
        SetStressed(false);
        _cues.Add("pin_break");
        _pins.Take();
        _condition = 100;
        _turn = 0;
        if (_pins.Count <= 0) _phase = LockpickPhase.OutOfPins;
    }
}

public interface ILockpickSweetSpot
{
    double Adjust(string lockId, double value);
}

public sealed class BobbyPinSessions(IPinStock? pins, ILockpickSweetSpot? sweetSpot = null) : ILockpickSessions
{
    public const string EditorId = "Lockpick";
    public const string Signature = "MISC";
    public const double SweetRange = 60;

    public ILockpickSession? Start(string lockId, LockLevel level) =>
        pins is { Count: > 0 } ? new BobbyPinSession(level, pins, SweetAngle(lockId), sweetSpot?.Adjust(lockId, BobbyPinSession.SweetWindow) ?? BobbyPinSession.SweetWindow) : null;

    public static double SweetAngle(string lockId)
    {
        var hash = 2166136261u;
        foreach (var c in lockId.ToLowerInvariant()) hash = (hash ^ c) * 16777619u;
        return hash % 10001 / 10000.0 * 2 * SweetRange - SweetRange;
    }
}
