using System;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Navigation;

public interface IRadicleDoorVerdictReader
{
    DoorVerdict Read(string doorFormKey, string? npcKey);
}

public sealed class RadicleDoorVerdicts(IRadicleDoorVerdictReader reader) : IDoorVerdictSource
{
    public DoorVerdict Verdict(string doorFormKey, string? npcKey)
    {
        try { return reader.Read(doorFormKey, npcKey); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return DoorVerdict.Unknown; }
    }
}
