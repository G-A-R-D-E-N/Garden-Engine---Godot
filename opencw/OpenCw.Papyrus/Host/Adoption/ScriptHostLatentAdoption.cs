using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class ScriptHostLatentAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var standard = ScriptHostLatentNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        var unresolved = ScriptHostLatentNativeAdapters.UnresolvedAdopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, standard);
        host.EnableGeneratedDispatch(services, unresolved, UnresolvedArguments.Guard);
        return standard.Length + unresolved.Length;
    }
}
