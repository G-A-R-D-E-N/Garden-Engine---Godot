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
        if ((ledger ?? ContainerLedger.Current).IsOpened(doorFormKey)) return DoorVerdict.Passable;
        try { return reader.Read(doorFormKey, npcKey); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return DoorVerdict.Unknown; }
    }
}
