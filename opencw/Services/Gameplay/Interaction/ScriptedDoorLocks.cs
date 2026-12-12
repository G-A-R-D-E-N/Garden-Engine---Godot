namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Trade;

public sealed class ScriptedDoorLocks
{
    private readonly Func<DoorController?> _doors;
    private readonly ContainerLedger _ledger;

    public ScriptedDoorLocks(Func<DoorController?> doors, ContainerLedger ledger)
    {
        _doors = doors;
        _ledger = ledger;
    }

    public bool IsLocked(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        return _doors() is { } controller ? controller.IsLocked(refKey) : _ledger.IsLocked(refKey);
    }

    public void SetLocked(string refKey, bool locked)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        if (_doors() is { } controller)
        {
            if (locked) controller.Lock(refKey);
            else controller.Unlock(refKey);
            return;
        }
        if (locked) _ledger.MarkLocked(refKey);
        else _ledger.MarkUnlocked(refKey);
    }
}
}
