using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class RefuseServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = RefuseServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        var refused = legacy.Where(native => native.Script == "Game").ToArray();
        host.EnableGeneratedDispatch(services, refused, UnresolvedArguments.Guard);
        host.EnableGeneratedDispatch(services, legacy.Except(refused));
        return legacy.Length;
    }
}
