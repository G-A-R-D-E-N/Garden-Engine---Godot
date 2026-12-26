using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using LockKind = Radicle.Interop.Native.LockKind;
using TerminalRecord = Radicle.Interop.TerminalRecord;

namespace OpenCommonwealth.Services.Ui.Terminals;

public sealed class LockRatedTerminalRecords(ITerminalRecords inner, ILockFacts facts, Func<string, string, ITerminalSubject?>? subjects = null, Func<string, IReadOnlyList<string>>? borrowed = null, Func<ITerminalLockouts?>? lockouts = null) : ITerminalRecords
{
    private const int HardestHack = (int)LockKind.Master - (int)LockKind.Novice;

    public TerminalRecord? Terminal(string baseKey) => inner.Terminal(baseKey);

    public ITerminalSubject? Subject(string refKey, string terminalKey) => subjects?.Invoke(refKey, terminalKey);

    public IReadOnlyList<string> Borrowed(string refKey) => borrowed?.Invoke(refKey) ?? [];

    public ITerminalLockouts? Lockouts => lockouts?.Invoke();

    public TerminalPlacement? Placement(string refKey)
    {
        if (inner.Placement(refKey) is not { } placement) return null;
        var kind = facts.Lock(refKey);
        if (kind == LockKind.None) return new TerminalPlacement(placement.BaseKey, TerminalLockState.Unlocked);
        var hasKey = facts.HasKey(refKey);
        if (kind == LockKind.Inaccessible)
            return new TerminalPlacement(placement.BaseKey, TerminalLockState.Sealed);
        if (kind is < LockKind.Novice or > LockKind.Master)
            return new TerminalPlacement(placement.BaseKey, TerminalLockState.Refused, RefusedReason: Refusal(kind, refKey), HasKey: hasKey);
        var level = Math.Min(HardestHack, (int)kind - (int)LockKind.Novice + facts.HackLevelBonus(refKey));
        return new TerminalPlacement(placement.BaseKey, TerminalLockState.Password, level, HasKey: hasKey);
    }

    private string Refusal(LockKind kind, string refKey)
    {
        if (kind != LockKind.RequiresKey) return GameText.Of("sHackingGateFail", RadicleTerminalRecords.LockedText);
        return facts.KeyName(refKey) is { } name
            ? LockMessages.Text("sHackingKeyOnly", name, RadicleTerminalRecords.LockedText)
            : GameText.Of("sTerminalPasswordRequired", RadicleTerminalRecords.LockedText);
    }
}
