using Radicle.Interop;

namespace OpenCommonwealth.Services.Navigation;

public static class RadicleDoorVerdictSource
{
    public static readonly RadicleDoorVerdicts Instance = new(new LiveReader());

    private sealed class LiveReader : IRadicleDoorVerdictReader
    {
        public DoorVerdict Read(string doorFormKey, string? npcKey) => RadicleNavWalk.DoorVerdictOf(doorFormKey, npcKey);
    }
}
