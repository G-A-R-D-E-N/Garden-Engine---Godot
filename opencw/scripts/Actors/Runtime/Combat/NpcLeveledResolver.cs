using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Placement;
using LeveledPickOutcome = Radicle.Interop.LeveledPickOutcome;
using LeveledPickReason = Radicle.Interop.LeveledPickReason;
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
        Func<string?>? resolve = pick is null
            ? null
            : ReferenceEquals(pick, (Func<string, ushort, ulong, string?>)PickLeveledNpc)
                ? () => PickLeveledNpcForRef(baseKey, spawnLevel, SeedFor(refKey), refKey)
                : () => pick(baseKey, spawnLevel, SeedFor(refKey));
        var choice = SpawnIdentity.Choose(baseType, baseKey, pinned, resolve);
        if (choice is { Leveled: true } leveled) Pins[refKey] = leveled.NpcKey;
        return choice;
    }

    internal static void ClearPinsForMarkers(List<Node3D> markers, string refKeyMeta)
    {
        foreach (var marker in markers)
        {
            if (!GodotObject.IsInstanceValid(marker)) continue;
            using var refKeyValue = marker.GetMeta(refKeyMeta, marker.GetPath().ToString());
            Pins.Remove(refKeyValue.AsString());
        }
    }

    internal static void ResolveMarkers(
        List<Node3D> markers,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta,
        string chosenScriptsMeta)
    {
        foreach (var marker in markers)
        {
            if (!GodotObject.IsInstanceValid(marker)) continue;
            using var baseTypeValue = marker.GetMeta(baseTypeMeta, "");
            if (baseTypeValue.AsString() != SpawnIdentity.LeveledType) continue;
            try
            {
                using var baseKeyValue = marker.GetMeta(baseKeyMeta, "");
                using var refKeyValue = marker.GetMeta(refKeyMeta, marker.GetPath().ToString());
                string baseKey = baseKeyValue.AsString();
                string refKey = refKeyValue.AsString();
                if (ChoiceOf(SpawnIdentity.LeveledType, baseKey, refKey, spawnLevel) is { Leveled: true } choice)
                    AttachChosenScripts(marker, choice.NpcKey, chosenScriptsMeta);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PrintErr($"[NpcSpawn] {marker.Name}: the chosen NPC_ scripts could not be resolved: {ex.Message}");
            }
        }
    }

    internal static string? PickLeveledNpc(string listKey, ushort level, ulong seed) =>
        PickLeveledNpcForRef(listKey, level, seed, null);

    private static string? PickLeveledNpcForRef(string listKey, ushort level, ulong seed, string? placedRefKey)
    {
        if (LeveledSpawnHost.ResolveActor(listKey, level, seed, placedRefKey) is { } placed)
            return placed;
        if (!GameLoader.TryParseKey(listKey, out var key) || LeveledPickRead(key, level, seed) is not { } pick) return null;
        return pick.Reason == LeveledPickReason.Picked && pick.Entries.Count > 0 ? pick.Entries[0].ToString() : null;
    }

    /* Requires: main thread; the scripts stay on the marker (one owner, one attach) and the ref's own scripts win by name. */
    private static void AttachChosenScripts(Node3D marker, string npcKey, string chosenScriptsMeta)
    {
        if (!GodotObject.IsInstanceValid(marker)) return;
        using (var chosenMeta = marker.GetMeta(chosenScriptsMeta, ""))
            if (chosenMeta.AsString() == npcKey) return;
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(npcKey, out var key)) return;
        if (!PlayRecordAccess.TryReadRecords(records => records.Winner(key) is { } record ? BaseScripts.Read(RecordEnvironmentAdapter.Of(records.Environment), record) : new BaseScripts.Result(null, false), out var read, ex => GD.PushWarning($"NpcPuppetSpawner.AttachChosenScripts record read failed: {ex.Message}"))) return;
        IReadOnlyList<ScriptAttachment> chosen = read.Scripts is null ? Array.Empty<ScriptAttachment>() : ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(read.Scripts)));
        string? own = null;
        if (marker.HasMeta(ScriptAttachments.MetadataKey))
        {
            using var ownMeta = marker.GetMeta(ScriptAttachments.MetadataKey);
            own = ownMeta.AsString();
        }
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
        try
        {
            return PlayRecordAccess.TryReadRecords(records => records.Environment.LeveledPick(list, level, seed), out var pick, ex =>
            {
                if (MarkStub("pick:" + list)) GD.Print($"[NpcSpawn] {list}: stub, no leveled pick ({ex.Message}).");
            }) ? pick : null;
        }
        catch (Exception e)
        {
            if (MarkStub("pick:" + list)) GD.Print($"[NpcSpawn] {list}: stub, no leveled pick ({e.Message}).");
            return null;
        }
    }
}
