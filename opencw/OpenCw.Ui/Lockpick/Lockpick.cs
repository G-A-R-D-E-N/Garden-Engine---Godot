using LockKind = Radicle.Interop.Native.LockKind;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Lockpick;

public interface ILockFacts
{
    LockKind Lock(string refKey);
    bool HasKey(string refKey);
    int? Level(string refKey) => null;
    int HackLevelBonus(string refKey) => 0;
    LockKind ScriptLockedKind(string refKey) => LockKind.Inaccessible;
    string? KeyName(string refKey) => null;
    bool Automatic(string refKey) => false;

    bool TryKey(string refKey, out Radicle.Interop.FormKey? key)
    {
        key = null;
        return false;
    }
}

public sealed class LedgerRefLocks(Func<ILockFacts?> facts, ContainerLedger ledger) : IRefLocks
{
    // Constraint: a null level means the record cannot be read, so the lock state is unknown, not locked.
    public bool? Locked(string refKey) =>
        facts() is { } read && read.Level(refKey) is not null ? LockGate.Current(read, refKey, ledger) != LockKind.None : null;

    public int? Level(string refKey) => facts()?.Level(refKey);

    public bool? IsLockBroken(string refKey) =>
        facts() is { } read && read.Level(refKey) is not null ? ledger.IsLockBroken(refKey) : null;

    public bool TryKey(string refKey, out Radicle.Interop.FormKey? key)
    {
        key = null;
        return facts() is { } read && read.TryKey(refKey, out key);
    }
}

public enum LockAccess { Open, KeyUnlock, Pick, Refused }

public readonly record struct LockDecision(LockAccess Access, LockLevel Level = LockLevel.Novice);

public readonly record struct LockActivation(LockAccess Access, string? Setting = null, string? KeyName = null)
{
    public bool Stops => Setting is not null && Access != LockAccess.KeyUnlock;
}

public static class LockMessages
{
    public const string OpenedWithKey = "sOpenWithKey";
    public const string KeyOnly = "sAutoLockPickKeyOnly";
    public const string NoKey = "sAutoLockPickNoKey";
    public const string Inaccessible = "sAutoLockPickInaccessible";
    public const string TerminalOnly = "sAutoLockPickTerminal";
    public const string NoPicks = "sAutoLockPickNoPicks";
    public const string GateFail = "sAutoLockPickGateFail";

    public static string Text(string setting, string? keyName, string fallback) =>
        GameText.Of(setting, fallback).Replace("%s", keyName ?? string.Empty);
}

public static class LockGate
{
    public static LockKind Current(ILockFacts facts, string refKey, ContainerLedger ledger)
    {
        if (ledger.IsUnlocked(refKey)) return LockKind.None;
        var kind = facts.Lock(refKey);
        return kind == LockKind.None && ledger.IsLocked(refKey) ? facts.ScriptLockedKind(refKey) : kind;
    }

    public static LockDecision Decide(ILockFacts facts, string refKey, ContainerLedger ledger)
    {
        var kind = Current(facts, refKey, ledger);
        if (kind == LockKind.None || facts.Automatic(refKey)) return new(LockAccess.Open);
        if (facts.HasKey(refKey)) return new(LockAccess.KeyUnlock);
        if (ledger.IsLockBroken(refKey)) return new(LockAccess.Refused);
        return RecordLockpickRules.Level(kind) is { } level ? new(LockAccess.Pick, level) : new(LockAccess.Refused);
    }

    public static LockActivation Activate(ILockFacts facts, string refKey, ContainerLedger ledger, Func<bool> hasPick, Func<LockLevel, bool> perkAllows)
    {
        var decision = Decide(facts, refKey, ledger);
        if (decision.Access == LockAccess.Open) return new(decision.Access);
        if (decision.Access == LockAccess.Pick)
            return new(decision.Access, !hasPick() ? LockMessages.NoPicks : perkAllows(decision.Level) ? null : LockMessages.GateFail);
        var keyName = facts.KeyName(refKey);
        if (decision.Access == LockAccess.KeyUnlock) return new(decision.Access, LockMessages.OpenedWithKey, keyName);
        if (ledger.IsLockBroken(refKey)) return new(decision.Access, LockMessages.Inaccessible, keyName);
        var setting = Current(facts, refKey, ledger) switch
        {
            LockKind.RequiresKey => keyName is null ? LockMessages.NoKey : LockMessages.KeyOnly,
            LockKind.RequiresTerminal => LockMessages.TerminalOnly,
            _ => LockMessages.Inaccessible,
        };
        return new(decision.Access, setting, keyName);
    }
}

public enum LockpickMenuPhase
{
    Active,
    Unlocking,
    Closed,
}

public sealed class LockpickMenuModel
{
    private readonly ILockpickSession _session;
    private readonly LockpickOptions _options;
    private readonly HashSet<LockpickTurnKey> _turn = new();
    private readonly HashSet<LockpickCancelKey> _cancel = new();
    private double _stick;
    private bool _stickArmed;
    private double _unlock;
    private int _lastPins;
    private int _broken;

    public LockpickMenuModel(ILockpickSession session, LockpickOptions? options = null, double initialStick = 0)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _options = options ?? new LockpickOptions();
        _stickArmed = Math.Abs(initialStick) < _options.StickDeadZone;
        _lastPins = session.View.PinsLeft;
    }

    public event Action? Changed;

    public event Action<int>? PinBroken;

    public event Action<string>? AudioCue;

    public event Action<LockpickOutcome, int>? Closed;

    public LockpickMenuPhase Phase { get; private set; } = LockpickMenuPhase.Active;

    public LockpickOutcome? Outcome { get; private set; }

    public bool UsingController { get; private set; }

    public string Message { get; private set; } = string.Empty;

    public int PinsBroken => _broken;

    public LockpickView View => _session.View;

    public bool CanExit => Phase == LockpickMenuPhase.Active;

    public string Title => View.Level.ToString().ToUpperInvariant() + " LOCK";

    public string PinsText => View.PinsLeft > 99 ? "99+ PINS LEFT" : View.PinsLeft == 1 ? "1 PIN LEFT" : $"{Math.Max(View.PinsLeft, 0)} PINS LEFT";

    public string Instruction => UsingController ? _options.ControllerInstruction : _options.MouseInstruction;

    public static LockpickMenuModel? TryOpen(ILockpickRules rules, string lockId, out string reason, LockpickOptions? options = null, double initialStick = 0)
    {
        ArgumentNullException.ThrowIfNull(rules);
        LockpickEntry entry = rules.Begin(lockId);
        if (entry.Session is null)
        {
            reason = string.IsNullOrEmpty(entry.Reason) ? (options ?? new LockpickOptions()).RefusedText : entry.Reason;
            return null;
        }
        reason = string.Empty;
        return new LockpickMenuModel(entry.Session, options, initialStick);
    }

    public void NoteDevice(bool controller)
    {
        if (UsingController == controller)
            return;
        UsingController = controller;
        Changed?.Invoke();
    }

    public void SetTurn(LockpickTurnKey key, bool down)
    {
        if (Phase != LockpickMenuPhase.Active)
            return;
        if (down)
            _turn.Add(key);
        else
            _turn.Remove(key);
    }

    public void SetTurnStick(LockpickTurnKey axis, double value) => SetTurn(axis, PushedPastDeadZone(value));

    private bool PushedPastDeadZone(double value)
    {
        var pushed = value != 0 && Math.Abs(value) >= _options.StickDeadZone;
        if (pushed)
            NoteDevice(true);
        return pushed;
    }

    public void SetStick(double x)
    {
        if (!double.IsFinite(x))
            x = 0;
        _stick = x;
        PushedPastDeadZone(x);
        if (Math.Abs(x) < _options.StickDeadZone)
            _stickArmed = true;
    }

    public void MovePickMouse(double pixels)
    {
        if (Phase != LockpickMenuPhase.Active || !double.IsFinite(pixels) || pixels == 0)
            return;
        _session.MovePick(pixels * _options.MouseDegreesPerPixel);
    }

    public void PressCancel(LockpickCancelKey key)
    {
        if (Phase == LockpickMenuPhase.Active)
            _cancel.Add(key);
    }

    public void ReleaseCancel(LockpickCancelKey key)
    {
        if (_cancel.Remove(key) && Phase == LockpickMenuPhase.Active)
            Finish(LockpickOutcome.Cancelled);
    }

    public void Tick(double seconds)
    {
        if (Phase == LockpickMenuPhase.Closed || !double.IsFinite(seconds) || seconds <= 0)
            return;
        if (!_session.StillValid)
        {
            Finish(LockpickOutcome.Aborted);
            return;
        }
        if (Phase == LockpickMenuPhase.Active)
        {
            double stick = ShapedStick();
            if (stick != 0)
                _session.MovePick(stick * _options.StickDegreesPerSecond * seconds);
            _session.Step(_turn.Count > 0 ? 1.0 : 0.0, seconds);
        }
        else
            _session.Step(0.0, seconds);
        if (SyncSessionState())
            return;
        if (Phase == LockpickMenuPhase.Unlocking)
        {
            _unlock += seconds;
            if (_unlock > _options.UnlockDelay)
            {
                Finish(LockpickOutcome.Unlocked);
                return;
            }
        }
        Changed?.Invoke();
    }

    private bool SyncSessionState()
    {
        foreach (string cue in _session.DrainCues())
            AudioCue?.Invoke(cue);
        LockpickView view = _session.View;
        if (view.PinsLeft < _lastPins)
        {
            _broken += _lastPins - view.PinsLeft;
            _lastPins = view.PinsLeft;
            PinBroken?.Invoke(view.PinsLeft);
        }
        if (view.Phase == LockpickPhase.LockBroken)
        {
            Message = _options.LockBrokenText;
            Finish(LockpickOutcome.LockBroken);
            return true;
        }
        if (view.Phase == LockpickPhase.OutOfPins)
        {
            Message = _options.OutOfPinsText;
            Finish(LockpickOutcome.OutOfPins);
            return true;
        }
        if (Phase == LockpickMenuPhase.Active && view.Phase == LockpickPhase.Solved)
        {
            Phase = LockpickMenuPhase.Unlocking;
            _unlock = 0;
            _turn.Clear();
            _cancel.Clear();
            Changed?.Invoke();
            return true;
        }
        return false;
    }

    public void Abort() => Finish(LockpickOutcome.Aborted);

    private double ShapedStick()
    {
        if (!_stickArmed || Math.Abs(_stick) < _options.StickDeadZone)
            return 0;
        return _stick * _stick * _stick;
    }

    private void Finish(LockpickOutcome outcome)
    {
        if (Phase == LockpickMenuPhase.Closed)
            return;
        Phase = LockpickMenuPhase.Closed;
        Outcome = outcome;
        _turn.Clear();
        _cancel.Clear();
        _stick = 0;
        Closed?.Invoke(outcome, _broken);
        Changed?.Invoke();
    }
}
