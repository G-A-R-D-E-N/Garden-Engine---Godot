namespace OpenCommonwealth.Services.Papyrus.LiveState
{
using System;
using System.Collections.Generic;
using Radicle.Interop;

public interface IRefLocks
{
    bool? Locked(string refKey);

    int? Level(string refKey);

    // Constraint: false means the lock cannot be read; true with a null key means it names none.
    bool TryKey(string refKey, out FormKey? key)
    {
        key = null;
        return false;
    }
}

public static class LockConditions
{
    public static readonly ushort Locked = Radicle.Interop.ConditionFunctions.Id("GetLocked")
        ?? throw new InvalidOperationException("Radicle's condition table has no GetLocked.");

    public static readonly ushort Level = Radicle.Interop.ConditionFunctions.Id("GetLockLevel")
        ?? throw new InvalidOperationException("Radicle's condition table has no GetLockLevel.");

    public static bool Answers(ushort function) => function == Locked || function == Level;

    // Requires: refOf(i) is the placed reference row i asks about, or null to leave the row unknown; globalOf(i) is the global row i compares against.
    public static void Fill(IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs, IRefLocks? locks,
        Func<int, string?> refOf, Func<int, double?> globalOf)
    {
        if (locks is null) return;
        for (int i = 0; i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || !Answers(rules[i].Function) || refOf(i) is not { } refKey) continue;
            double? value = null;
            if (rules[i].Function == Level) value = locks.Level(refKey);
            else if (locks.Locked(refKey) is { } locked) value = locked ? 1 : 0;
            if (value is null) continue;
            inputs[i] = RadicleCtdaAdapter.Input(rules[i], value, () => globalOf(i));
        }
    }
}
}
