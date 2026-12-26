using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class CoreServiceAdoption
{
    private static readonly HashSet<NativeId> StaticNatives = new()
    {
        new("InputEnableLayer", "Create"),
        new("Game", "EnableFastTravel"),
        new("Game", "IsFastTravelEnabled"),
        new("ImageSpaceModifier", "RemoveCrossFade"),
        new("Sound", "StopInstance"),
        new("Sound", "SetInstanceVolume"),
        new("Game", "IsPlayerRadioOn"),
        new("Game", "GetPlayerRadioFrequency"),
        new("Game", "TurnPlayerRadioOn"),
        new("Game", "IsPlayerInRadioRange"),
    };

    public static void Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = new List<NativeId>();
        foreach (var native in CoreServiceNativeAdapters.Adopted)
        {
            if (host.IsNativeRegistered(native)) legacy.Add(native);
            else host.TryRegisterGeneratedNative(native, services, StaticNatives.Contains(native) ? NativeTargetKind.Static : NativeTargetKind.EngineObject);
        }
        if (legacy.Count > 0) host.EnableGeneratedDispatch(services, legacy);
    }
}
