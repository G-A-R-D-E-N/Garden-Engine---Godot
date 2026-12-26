using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class AliasServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = AliasServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy, UnresolvedArguments.Guard);
        foreach (var native in AliasDataNativeAdapters.Adopted)
            host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject);
        return legacy.Length;
    }
}
