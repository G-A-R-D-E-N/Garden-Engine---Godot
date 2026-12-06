using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Placement;
using Radicle.Interop;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using RadicleKey = Radicle.Interop.FormKey;
using ScriptAttachment = OpenCommonwealth.Services.Papyrus.ScriptAttachment;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;

namespace OpenCommonwealth;

internal static class NpcLeveledResolver
{
    private static readonly Dictionary<string, string> Pins = new(StringComparer.Ordinal);
    private static int _pinSession;
    private static readonly HashSet<string> Stubbed = new(StringComparer.OrdinalIgnoreCase);

    internal static Func<string, ushort, ulong, string?>? LeveledPick { get; set; } = PickLeveledNpc;
    internal static Func<RadicleKey, ushort, ulong, LeveledPickOutcome?> LeveledPickRead { get; set; } = ReadLeveledPick;

    internal static bool MarkStub(string key) => Stubbed.Add(key);

    internal static void ResetStubs() => Stubbed.Clear();

    internal static ulong SeedFor(string placedRefKey) => NpcPuppetMeta.SeedFor(placedRefKey);

    /* Requires: main thread; the pin lives per placed ref key for the load session so a level change never re-chooses, and a failed pick is never pinned. */
    internal static SpawnChoice? ChoiceOf(string baseType, string baseKey, string refKey, ushort spawnLevel)
    {
        if (_pinSession != GameLoader.SessionId)
        {
            Pins.Clear();
            _pinSession = GameLoader.SessionId;
        }
        Pins.TryGetValue(refKey, out var pinned);
        var pick = LeveledPick;
        var choice = SpawnIdentity.Choose(baseType, baseKey, pinned, pick is null ? null : () => pick(baseKey, spawnLevel, SeedFor(refKey)));
        if (choice is { Leveled: true } leveled) Pins[refKey] = leveled.NpcKey;
        return choice;
    }

    internal static void ResolveLeveled(
        List<Node3D> markers,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta,
        string chosenScriptsMeta)
    {
        foreach (var marker in markers)
        {
            if (marker.GetMeta(baseTypeMeta, "").AsString() != SpawnIdentity.LeveledType) continue;
            try
            {
                string baseKey = marker.GetMeta(baseKeyMeta, "").AsString();
                string refKey = marker.GetMeta(refKeyMeta, marker.GetPath().ToString()).AsString();
                if (ChoiceOf(SpawnIdentity.LeveledType, baseKey, refKey, spawnLevel) is { Leveled: true } choice)
                    AttachChosenScripts(marker, choice.NpcKey, chosenScriptsMeta);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PrintErr($"[NpcSpawn] {marker.Name}: the chosen NPC_ scripts could not be resolved: {ex.Message}");
            }
        }
    }

    internal static string? PickLeveledNpc(string listKey, ushort level, ulong seed)
    {
        if (!GameLoader.TryParseKey(listKey, out var key) || LeveledPickRead(key, level, seed) is not { } pick) return null;
        return pick.Reason == LeveledPickReason.Picked && pick.Entries.Count > 0 ? pick.Entries[0].ToString() : null;
    }

    /* Requires: main thread; the scripts stay on the marker (one owner, one attach) and the ref's own scripts win by name. */
    private static void AttachChosenScripts(Node3D marker, string npcKey, string chosenScriptsMeta)
    {
        if (marker.GetMeta(chosenScriptsMeta, "").AsString() == npcKey) return;
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(npcKey, out var key)) return;
        if (!PlayHost.TryReadRecords(records => records.Winner(key) is { } record ? BaseScripts.Read(records.Environment, record) : new BaseScripts.Result(null, false), out var read, ex => GD.PushWarning($"NpcPuppetSpawner.AttachChosenScripts record read failed: {ex.Message}"))) return;
        IReadOnlyList<ScriptAttachment> chosen = read.Scripts is null ? Array.Empty<ScriptAttachment>() : ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(read.Scripts)));
        string? own = marker.HasMeta(ScriptAttachments.MetadataKey) ? marker.GetMeta(ScriptAttachments.MetadataKey).AsString() : null;
        if (SpawnIdentity.MergeScripts(own, chosen) is { } merged && merged != own)
        {
            marker.SetMeta(ScriptAttachments.MetadataKey, merged);
            GD.Print($"[NpcSpawn] {marker.Name}: attached the scripts of {npcKey} ({chosen.Count} from the NPC_) to the placed reference.");
        }
        if (read.Incomplete) marker.SetMeta("fo4_script_source_unsupported", true);
        marker.SetMeta(chosenScriptsMeta, npcKey);
    }

    private static LeveledPickOutcome? ReadLeveledPick(RadicleKey list, ushort level, ulong seed)
    {
        try { return GameLoader.Records.Environment.LeveledPick(list, level, seed); }
        catch (Exception e)
        {
            if (MarkStub("pick:" + list)) GD.Print($"[NpcSpawn] {list}: stub, no leveled pick ({e.Message}).");
            return null;
        }
    }
}
