using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class ReferenceServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = ReferenceServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy.Where(ReferenceServiceNativeAdapters.Guarded.Contains), UnresolvedArguments.Guard);
        var linked = legacy.Where(ReferenceServiceNativeAdapters.LinkedRefs.Contains).ToArray();
        var hasLinked = services.ScriptHostState is not MissingScriptHostState
            && (services.ScriptHostState is not LiveScriptHostState live || live.LinkedRefSource is not null);
        if (hasLinked && linked.Length > 0)
            host.EnableGeneratedDispatch(services, linked, UnresolvedArguments.Guard);
        host.EnableGeneratedDispatch(services, legacy.Except(ReferenceServiceNativeAdapters.Guarded).Except(ReferenceServiceNativeAdapters.LinkedRefs));
        return legacy.Length - (hasLinked ? 0 : linked.Length);
    }
}
