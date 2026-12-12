using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class ScriptEventServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var count = 0;
        var all = new List<NativeId>();
        foreach (var native in ScriptEventServiceNativeAdapters.Adopted)
        {
            if (host.IsNativeRegistered(native)
                || host.TryRegisterGeneratedNative(native, services, NativeTargetKind.ScriptInstance))
            {
                all.Add(native);
                count++;
            }
        }
        if (all.Count > 0) host.EnableGeneratedDispatch(services, all, UnresolvedArguments.Guard);
        return count;
    }
}
