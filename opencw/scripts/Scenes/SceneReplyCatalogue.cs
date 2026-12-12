using System.Collections.Generic;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Dialogs;

namespace OpenCommonwealth;

internal sealed record SceneReply(DialogueChoice Choice, SceneOption Option, DialogueInfoData Line);

internal static class SceneReplyCatalogue
{
    public static bool TryFind(List<SceneReply> replies, int slot, out SceneReply reply)
    {
        for (int i = 0; i < replies.Count; i++)
        {
            if (replies[i].Choice.Slot != slot) continue;
            reply = replies[i];
            return true;
        }
        reply = default!;
        return false;
    }
}
