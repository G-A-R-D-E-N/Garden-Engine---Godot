using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class ActorFactsServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = ActorFactsServiceNativeAdapters.Adopted.Concat(ActorCombatServiceNativeAdapters.Adopted).Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy, UnresolvedArguments.Guard);
        return legacy.Length;
    }
}
