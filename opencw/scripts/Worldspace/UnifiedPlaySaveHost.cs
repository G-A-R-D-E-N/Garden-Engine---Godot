using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class UnifiedPlaySaveHost
{
    private readonly PlayHost _host;
    private readonly string _tag;

    public UnifiedPlaySaveHost(PlayHost host, string tag)
    {
        _host = host;
        _tag = tag;
    }

    public string SaveDirectory { get; set; } = GameSaveService.DefaultDirectory;

    private PlayCellTravelHelper TravelHelper => _host.Travel;

    public bool SaveSlotTo(Node host, bool allowed, string slot) =>
        PlayCellLifecycle.SaveSlot(allowed, true, slot, TravelHelper.SaveRoot(host), SaveDirectory);

    public bool SaveAtBedSlotTo(Node host, bool allowed, string slot) =>
        PlayCellLifecycle.SaveBedSlot(allowed, slot, TravelHelper.SaveRoot(host), SaveDirectory);

    public bool LoadSlot(Node host, bool allowed, WorldspaceStreamer streamer, string slot)
    {
        if (!PlayCellLifecycle.SaveSlot(allowed, false, slot, TravelHelper.SaveRoot(host), SaveDirectory)) return false;
        if (TravelHelper.StreamerParked) streamer.ClearAll();
        return true;
    }

    public void Autosave(Node host, WorldspaceStreamer streamer) => TravelHelper.Autosave(host, streamer, SaveDirectory);
}
