using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class LiveStartupAndRelationAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = LiveStartupAndRelationNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        if (legacy.Length > 0)
            host.EnableGeneratedDispatch(services, legacy, UnresolvedArguments.Guard);
        return legacy.Length;
    }
}
