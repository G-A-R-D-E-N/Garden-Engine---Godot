using System;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Navigation;

public interface IRadicleDoorVerdictReader
{
    DoorVerdict Read(string doorFormKey, string? npcKey);
}

public sealed class RadicleDoorVerdicts(IRadicleDoorVerdictReader reader, ContainerLedger? ledger = null) : IDoorVerdictSource
{
    public DoorVerdict DoorVerdictFor(string doorFormKey, string? npcKey)
    {
        var state = ledger ?? ContainerLedger.Current;
        if (state.IsOpened(doorFormKey)) return DoorVerdict.Passable;
        if (string.IsNullOrWhiteSpace(npcKey))
        {
            if (state.IsUnlocked(doorFormKey)) return DoorVerdict.NeedsOpening;
            if (state.IsLocked(doorFormKey)) return DoorVerdict.Blocked;
        }
        try { return reader.Read(doorFormKey, npcKey); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return DoorVerdict.Unknown; }
    }
}
