using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class HostEventServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var unresolved = HostEventServiceNativeAdapters.UnresolvedAdopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, unresolved, UnresolvedArguments.Guard);
        var resolved = HostEventServiceNativeAdapters.ResolvedAdopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, resolved);
        return unresolved.Length + resolved.Length;
    }
}
