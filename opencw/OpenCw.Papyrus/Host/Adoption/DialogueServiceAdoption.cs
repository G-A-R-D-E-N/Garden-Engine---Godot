using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.Host;

public static class DialogueServiceAdoption
{
    public static int Enable(RadicleScriptHost host, IEngineServices services)
    {
        var dialogue = DialogueServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, dialogue, UnresolvedArguments.Guard);
        var lane = QuestLaneServiceNativeAdapters.Adopted.Where(host.IsNativeRegistered).ToArray();
        host.EnableGeneratedDispatch(services, lane, UnresolvedArguments.Guard);
        return dialogue.Length + lane.Length;
    }
}
