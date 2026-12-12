using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class UiAudioServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = UiAudioServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy.Where(native => !IsBaseObject(native) && !IsShakeCamera(native)));
        host.EnableGeneratedDispatch(services, legacy.Where(native => IsBaseObject(native) || IsShakeCamera(native)), UnresolvedArguments.Guard);
        return legacy.Length;
    }

    private static bool IsBaseObject(NativeId native) => string.Equals(native.Function, "GetBaseObject", StringComparison.OrdinalIgnoreCase);

    private static bool IsShakeCamera(NativeId native) => string.Equals(native.Script, "Game", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(native.Function, "ShakeCamera", StringComparison.OrdinalIgnoreCase);
}
