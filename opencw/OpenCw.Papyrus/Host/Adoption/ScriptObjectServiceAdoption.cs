using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class ScriptObjectServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var count = 0;
        var legacy = new List<NativeId>();
        foreach (var native in ScriptObjectServiceNativeAdapters.Adopted)
        {
            if (host.IsNativeRegistered(native))
            {
                legacy.Add(native);
                count++;
            }
            else if (host.TryRegisterGeneratedNative(native, services, NativeTargetKind.ScriptInstance))
            {
                count++;
            }
        }
        if (legacy.Count > 0) host.EnableGeneratedDispatch(services, legacy);
        return count;
    }
}
