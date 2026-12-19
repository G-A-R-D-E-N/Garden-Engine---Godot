using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class FormListAndSceneServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var legacy = FormListAndSceneServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, legacy);
        return legacy.Length;
    }
}
