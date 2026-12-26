using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;

namespace OpenCommonwealth;

internal static class UnloadedReferenceScripts
{
    internal static ReferenceScriptSource? Read(string refKey)
    {
        if (PlacedRows.Actors.All.FirstOrDefault(row => row.Token == refKey) is { } spawned) return ReadSpawned(spawned.BaseKey, refKey);
        if (!GameLoader.TryParseKey(refKey, out var key)) return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            if (records.Winner(key) is not { } record || records.Info(record) is not { Signature: "REFR" } info) return null;
            var placed = records.Environment.PlacedReference(record);
            if (placed.Base is not { } basis || CellService.ReadScripts(placed) is not { } scripts) return null;
            return new ReferenceScriptSource(PapyrusOwnerId.ForPlacedReference(basis.ToString(), info.FormKey.ToString()), Metadata(scripts), placed.ScriptsUnsupported);
        }, out var source, ex => GD.PushWarning($"UnloadedReferenceScripts.Read {refKey}: {ex.Message}")) ? source : null;
    }

    private static ReferenceScriptSource? ReadSpawned(string baseKey, string token)
    {
        if (!GameLoader.TryParseKey(baseKey, out var key)) return null;
        return PlayRecordAccess.TryReadRecords(records => records.BaseScriptsOf(key), out var read,
                ex => GD.PushWarning($"UnloadedReferenceScripts.ReadSpawned {baseKey}: {ex.Message}")) && read.Scripts is { } scripts
            ? new ReferenceScriptSource(PapyrusOwnerId.ForDynamicReference(baseKey, token), Metadata(scripts), read.Incomplete)
            : null;
    }

    /* Invariant: must match the cell compiler's metadata, which the loaded node carries. */
    private static string Metadata(List<ScriptEntry> scripts) =>
        ScriptAttachments.ToMetadataJson(ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(scripts))));
}
