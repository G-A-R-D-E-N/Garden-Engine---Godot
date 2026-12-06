using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class WorldServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = WorldServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy);
        if (services.ScriptHostState is LiveScriptHostState { WorldHost: { } world })
        {
            var worldState = WorldStateServiceNativeAdapters.Adopted
                .Where(native => host.IsNativeRegistered(native) && WorldStateServiceNativeAdapters.IsSupported(world, native))
                .ToArray();
            host.EnableGeneratedDispatch(services, worldState);
        }
        return legacy.Length;
    }
}
