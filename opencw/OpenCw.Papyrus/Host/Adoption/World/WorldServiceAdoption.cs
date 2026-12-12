using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class WorldServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = WorldServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy);
        var worldState = WorldStateServiceNativeAdapters.Adopted
            .Where(native => host.IsNativeRegistered(native)
                && services.ScriptHostState.SupportsWorldStateNative(native.Script, native.Function))
            .ToArray();
        if (worldState.Length > 0)
            host.EnableGeneratedDispatch(services, worldState);
        return legacy.Length;
    }
}
