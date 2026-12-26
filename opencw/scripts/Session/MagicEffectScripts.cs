using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Records;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using ScriptAttachment = OpenCommonwealth.Services.Papyrus.ScriptAttachment;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;

namespace OpenCommonwealth;

internal static class MagicEffectScripts
{
    public static IReadOnlyList<ScriptAttachment>? Of(string effect)
    {
        if (!GameLoader.HasLoadOrder) return null;
        if (!GameLoader.TryParseKey(effect, out var key)) return [];
        if (!PlayRecordAccess.TryReadRecords(
                records => records.Winner(key) is { } record ? BaseScripts.Read(RecordEnvironmentAdapter.Of(records.Environment), record) : new BaseScripts.Result(null, false),
                out var read, ex => GD.PushWarning($"MagicEffectScripts {effect} record read failed: {ex.Message}"))) return null;
        if (read.Incomplete)
        {
            GD.PushWarning($"MagicEffectScripts {effect} scripts are incomplete and were not attached");
            return null;
        }
        return read.Scripts is null ? [] : ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(read.Scripts)));
    }
}
