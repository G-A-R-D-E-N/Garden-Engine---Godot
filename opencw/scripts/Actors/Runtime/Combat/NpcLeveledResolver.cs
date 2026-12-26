using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Placement;
using ActorTemplateChoices = OpenCommonwealth.Services.Ui.Records.ActorTemplateChoices;
using LeveledPickOutcome = Radicle.Interop.LeveledPickOutcome;
using LeveledPickReason = Radicle.Interop.LeveledPickReason;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using RadicleKey = Radicle.Interop.FormKey;
using ScriptAttachment = OpenCommonwealth.Services.Papyrus.ScriptAttachment;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;

namespace OpenCommonwealth;

public static class NpcLeveledResolver
{
    private static readonly Dictionary<string, ushort> SpawnTiers = new(StringComparer.OrdinalIgnoreCase);
    private static int _pinSession;
    private static readonly HashSet<string> Stubbed = new(StringComparer.OrdinalIgnoreCase);

    public static Func<string, ushort, ulong, string?>? LeveledPick { get; set; } = PickLeveledNpc;
    internal static Func<RadicleKey, ushort, ulong, LeveledPickOutcome?> LeveledPickRead { get; set; } = ReadLeveledPick;

    public static string? ResolveNpcKey(string baseType, string baseKey, string refKey, ushort spawnLevel) =>
        ChoiceOf(baseType, baseKey, refKey, spawnLevel)?.NpcKey;

    internal static bool MarkStub(string key) => Stubbed.Add(key);

    internal static void ResetStubs() => Stubbed.Clear();

    internal static ulong SeedFor(string placedRefKey) => NpcPuppetMeta.SeedFor(placedRefKey);

    /* Requires: main thread; the pin is saved per placed ref key so a level change never re-chooses, and a failed pick is never pinned. */
    internal static SpawnChoice? ChoiceOf(string baseType, string baseKey, string refKey, ushort spawnLevel)
    {
        SyncSession();
        var pinned = ActorTemplateChoices.Current.Leveled(refKey);
        var pick = LeveledPick;
        Func<string?>? resolve = pick is null
            ? null
            : ReferenceEquals(pick, (Func<string, ushort, ulong, string?>)PickLeveledNpc)
                ? () => PickLeveledNpcForRef(baseKey, spawnLevel, SeedFor(refKey), refKey)
                : () => pick(baseKey, spawnLevel, SeedFor(refKey));
        var choice = SpawnIdentity.Choose(baseType, baseKey, pinned, resolve);
        if (choice is { Leveled: true } leveled) ActorTemplateChoices.Current.SetLeveled(refKey, leveled.NpcKey);
        if (choice is { BaseType: "Npc" } npc && !refKey.StartsWith(SpawnService.DynamicPrefix, StringComparison.Ordinal))
            LegendaryActors.EnsureRolled(refKey, npc.NpcKey, spawnLevel);
        return choice;
    }

    private static void SyncSession()
    {
        if (_pinSession == GameLoader.SessionId) return;
        SpawnTiers.Clear();
        _pinSession = GameLoader.SessionId;
    }

    internal static string? PickTemplate(string listKey, ulong seed, string? refKey)
    {
        if (string.IsNullOrEmpty(refKey)) return PickLeveledNpcForRef(listKey, PlayerLevelSource.Current, seed, refKey);
        SyncSession();
        if (ActorTemplateChoices.Current.Pick(refKey, listKey) is { } pinned) return pinned;
        var picked = PickLeveledNpcForRef(listKey, SpawnTiers.TryGetValue(refKey, out var tier) ? tier : PlayerLevelSource.Current, seed, refKey);
        if (picked is not null) ActorTemplateChoices.Current.SetPick(refKey, listKey, picked);
        return picked;
    }

    internal static void ClearPinsForMarkers(Node cellRoot, List<Node3D> markers, string refKeyMeta)
    {
        var cellKey = AutosaveCellResetHost.CellKeyOf(cellRoot);
        var resets = AutosaveCellResetHost.Service;
        foreach (var marker in markers)
        {
            if (!GodotObject.IsInstanceValid(marker)) continue;
            using var refKeyValue = marker.GetMeta(refKeyMeta, marker.GetPath().ToString());
            var refKey = refKeyValue.AsString();
            if (LeveledSpawnHost.Current?.ZoneNeverResets(refKey) == true) continue;
            if (!resets.ClearsSpawnPins(cellKey, refKey, GameSaveService.KeepsReference)) continue;
            ActorTemplateChoices.Current.Forget(refKey);
            SpawnTiers.Remove(refKey);
            NpcSpawnStats.ForgetStatsSource(refKey);
        }
    }

    internal static bool ResolveMarkers(
        List<Node3D> markers,
        ushort spawnLevel,
        string baseTypeMeta,
        string baseKeyMeta,
        string refKeyMeta,
        string chosenScriptsMeta)
    {
        SyncSession();
        var complete = true;
        foreach (var marker in markers)
        {
            if (!GodotObject.IsInstanceValid(marker)) continue;
            if (marker.HasMeta(refKeyMeta))
            {
                using var tierRef = marker.GetMeta(refKeyMeta);
                SpawnTiers[tierRef.AsString()] = spawnLevel;
            }
            using var baseTypeValue = marker.GetMeta(baseTypeMeta, "");
            var baseType = baseTypeValue.AsString();
            if (baseType != SpawnIdentity.LeveledType && baseType != "Npc") continue;
            try
            {
                using var baseKeyValue = marker.GetMeta(baseKeyMeta, "");
                using var refKeyValue = marker.GetMeta(refKeyMeta, marker.GetPath().ToString());
                string baseKey = baseKeyValue.AsString();
                string refKey = refKeyValue.AsString();
                if (ChoiceOf(baseType, baseKey, refKey, spawnLevel) is not { BaseType: "Npc" } choice) continue;
                var scripts = ActorTemplateChoices.Current.Root(choice.NpcKey, refKey, Radicle.Interop.Native.NpcTemplateSlot.Script);
                if (choice.Leveled || scripts != choice.NpcKey) complete &= AttachChosenScripts(marker, scripts, chosenScriptsMeta, baseKey, refKey);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PrintErr($"[NpcSpawn] {marker.Name}: the chosen NPC_ scripts could not be resolved: {ex.Message}");
                complete = false;
            }
        }
        return complete;
    }

    internal static string? PickLeveledNpc(string listKey, ushort level, ulong seed) =>
        PickLeveledNpcForRef(listKey, level, seed, null);

    internal static string? PickLeveledNpcForRef(string listKey, ushort level, ulong seed, string? placedRefKey)
    {
        var modifier = ReadReferenceDifficulty(placedRefKey);
        if (LeveledSpawnHost.ResolveActor(listKey, level, seed, placedRefKey, (int)modifier) is { } placed)
            return placed.Length > 0 ? placed : null;
        var effectiveLevel = ApplyReferenceDifficulty(modifier, level);
        if (!GameLoader.TryParseKey(listKey, out var key) || LeveledPickRead(key, effectiveLevel, seed) is not { } pick) return null;
        return pick.Reason == LeveledPickReason.Picked && pick.Entries.Count > 0 ? pick.Entries[0].ToString() : null;
    }

    private static OpenCommonwealth.Services.Papyrus.Lists.EncounterDifficultyModifier ReadReferenceDifficulty(string? placedRefKey)
    {
        if (string.IsNullOrWhiteSpace(placedRefKey)) return OpenCommonwealth.Services.Papyrus.Lists.EncounterDifficultyModifier.None;
        var records = GameLoader.ActiveRecords;
        if (records is null) return OpenCommonwealth.Services.Papyrus.Lists.EncounterDifficultyModifier.None;
        try
        {
            var env = OpenCommonwealth.Services.Papyrus.Records.RecordEnvironmentAdapter.Of(records.Environment);
            return OpenCommonwealth.Services.Papyrus.Host.RadicleLeveledFormSource.ReadDifficultyModifier(env, placedRefKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return OpenCommonwealth.Services.Papyrus.Lists.EncounterDifficultyModifier.None;
        }
    }

    private static ushort ApplyReferenceDifficulty(OpenCommonwealth.Services.Papyrus.Lists.EncounterDifficultyModifier modifier, ushort level)
    {
        if (modifier == OpenCommonwealth.Services.Papyrus.Lists.EncounterDifficultyModifier.None) return level;
        var records = GameLoader.ActiveRecords;
        if (records is null) return level;
        try
        {
            var env = OpenCommonwealth.Services.Papyrus.Records.RecordEnvironmentAdapter.Of(records.Environment);
            var mult = OpenCommonwealth.Services.Papyrus.Host.RadicleLeveledFormSource.ResolveDifficultyMult(env, modifier);
            return (ushort)OpenCommonwealth.Services.Papyrus.Lists.EncounterZoneRuntime.ApplyDifficultyModifier(level, modifier, mult);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return level;
        }
    }

    /* Requires: main thread; the scripts stay on the marker (one owner, one attach) and the ref's own scripts win by name. */
    private static bool AttachChosenScripts(Node3D marker, string npcKey, string chosenScriptsMeta, string baseKey, string refKey)
    {
        if (!GodotObject.IsInstanceValid(marker)) return true;
        using (var chosenMeta = marker.GetMeta(chosenScriptsMeta, ""))
            if (chosenMeta.AsString() == npcKey) return true;
        if (!GameLoader.HasLoadOrder) return false;
        if (!GameLoader.TryParseKey(npcKey, out var key)) return true;
        if (!PlayRecordAccess.TryReadRecords(records => records.BaseScriptsOf(key), out var read, ex => GD.PushWarning($"NpcPuppetSpawner.AttachChosenScripts record read failed: {ex.Message}"))) return false;
        IReadOnlyList<ScriptAttachment> chosen = read.Scripts is null ? Array.Empty<ScriptAttachment>() : ScriptAttachments.Parse(JsonConvert.SerializeObject(PlacedRefJson.Scripts(read.Scripts)));
        string? own = null;
        if (marker.HasMeta(ScriptAttachments.MetadataKey))
        {
            using var ownMeta = marker.GetMeta(ScriptAttachments.MetadataKey);
            own = ownMeta.AsString();
        }
        var inherited = BaseOnlyScripts(baseKey, refKey);
        var merged = SpawnIdentity.MergeScripts(own, chosen, inherited.Names);
        if (merged is null && own is not null) marker.RemoveMeta(ScriptAttachments.MetadataKey);
        else if (merged is not null && merged != own)
        {
            marker.SetMeta(ScriptAttachments.MetadataKey, merged);
            GD.Print($"[NpcSpawn] {marker.Name}: attached the scripts of {npcKey} ({chosen.Count} from the NPC_) to the placed reference.");
        }
        if (read.Incomplete) marker.SetMeta("fo4_script_source_unsupported", true);
        if (inherited.Complete) marker.SetMeta(chosenScriptsMeta, npcKey);
        return inherited.Complete;
    }

    private static (IReadOnlyList<string> Names, bool Complete) BaseOnlyScripts(string baseKey, string refKey)
    {
        if (!GameLoader.TryParseKey(baseKey, out var baseId) || !GameLoader.TryParseKey(refKey, out var refId)) return ([], true);
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reference = records.BaseScriptsOf(refId);
            if (reference.Incomplete) return (Names: Array.Empty<string>(), Complete: false);
            var placed = reference.Scripts?.Select(script => script.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            var fromBase = records.BaseScriptsOf(baseId);
            return (Names: fromBase.Scripts?.Select(script => script.Name).Where(name => !placed.Contains(name)).ToArray() ?? Array.Empty<string>(), Complete: !fromBase.Incomplete);
        }, out var read, ex => GD.PushWarning($"[NpcSpawn] {refKey}: placed scripts unread: {ex.Message}")) ? (read.Names, read.Complete) : ([], false);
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
