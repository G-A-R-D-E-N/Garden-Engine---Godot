using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class ReferenceServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = ReferenceServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy.Where(ReferenceServiceNativeAdapters.Guarded.Contains), UnresolvedArguments.Guard);
        var linked = legacy.Where(ReferenceServiceNativeAdapters.LinkedRefs.Contains).ToArray();
        var hasLinked = services.ScriptHostState.HasLinkedRefSource;
        if (hasLinked && linked.Length > 0)
            host.EnableGeneratedDispatch(services, linked, UnresolvedArguments.Guard);
        var linkedChildren = legacy.Where(ReferenceServiceNativeAdapters.LinkedRefChildren.Contains).ToArray();
        var hasLinkedChildren = services.ScriptHostState.HasLinkedRefChildrenSource;
        if (hasLinkedChildren && linkedChildren.Length > 0)
            host.EnableGeneratedDispatch(services, linkedChildren);
        host.EnableGeneratedDispatch(services, legacy.Except(ReferenceServiceNativeAdapters.Guarded)
            .Except(ReferenceServiceNativeAdapters.LinkedRefs)
            .Except(ReferenceServiceNativeAdapters.LinkedRefChildren));
        return legacy.Length - (hasLinked ? 0 : linked.Length) - (hasLinkedChildren ? 0 : linkedChildren.Length);
    }
}
