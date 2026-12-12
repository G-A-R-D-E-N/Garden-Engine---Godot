using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcMovementStyle
{
    private const string KeywordTypePath = @"KYWD\Type";
    private const string AnimArchetypeType = "7";
    private const string AnimFlavorType = "13";
    private const string AppliedMeta = "applied_anim_style";

    public static NpcClipSet Apply(Node3D puppet, NpcClipSet clips)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return clips;
        var style = ScriptedFor(puppet);
        puppet.SetMeta(AppliedMeta, Tag(style));
        if (!clips.Entries.Any(MovementClipDirs.IsNeutralClip)) return clips;
        try
        {
            return PlayRecordAccess.TryReadRecords(records => BuildIn(records, puppet, clips, style), out var styled) ? styled : clips;
        }
        catch (Exception ex)
        {
            GD.Print($"[NpcSpawn] {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: stub, no movement style: {ex.Message}.");
            return clips;
        }
    }

    // Requires: the puppet's clip metadata still names the unstyled clips, so a cleared style goes back to them.
    public static void Restyle(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return;
        try
        {
            locomotion.ReplaceClips(Apply(puppet, NpcClipSet.Parse(ReadStringMeta(puppet, NpcPuppetMeta.IdleMeta), ReadStringMeta(puppet, NpcPuppetMeta.ClipsMeta))));
        }
        catch (Exception ex)
        {
            GD.Print($"[NpcSpawn] {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: stub, movement style not changed: {ex.Message}.");
        }
    }

    public static void RestyleIfOutdated(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (ReadStringMeta(puppet, AppliedMeta) != Tag(ScriptedFor(puppet))) Restyle(puppet);
    }

    private static string ReadStringMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }

    private static ActorAnimStyle ScriptedFor(Node3D puppet) =>
        ScriptRuntimeAccess.Of(puppet)?.ActorRuntimeOverlay.AnimStyleOf(ReadStringMeta(puppet, NpcPuppetMeta.RefKeyMeta)) ?? default;

    private static string Tag(ActorAnimStyle style) => style == default ? "" : $"{style.Archetype}|{style.Flavor}";

    private static NpcClipSet BuildIn(RecordSource records, Node3D puppet, NpcClipSet clips, ActorAnimStyle style)
    {
        var scripted = CollectScriptedKeywords(style);
        if (scripted.Count == 0 && !HasAuthoredStyleKeyword(records, puppet))
            return clips;

        var furnitureRecords = RadicleFurnitureRecords.For(records);
        if (FurnitureClipSource.Resolve(furnitureRecords, puppet, null, out _) is not { } actor) return clips;
        MergeScriptedKeywords(records, actor.Keywords, scripted);

        var rows = FurnitureClipDirs.RaceChain(key => FurnitureRaceClipLookup.ReadRace(records, key), actor.Race);
        var dirs = MovementClipDirs.Directories(rows, actor.Keywords, FurnitureQueries.ResolveFemaleActorKeyword(furnitureRecords) ?? default);
        var listed = new Dictionary<string, HashSet<string>>();
        bool Exists(string entry)
        {
            var dir = entry[..(entry.LastIndexOf('/') + 1)];
            if (!listed.TryGetValue(dir, out var files))
                listed[dir] = files = GameLoader.RadicleArchives.List(dir, ".hkx").Select(l => l.Path.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return files.Contains(entry);
        }

        string? Style(string? entry) => MovementClipDirs.Styled(entry, dirs, Exists);
        var styled = clips with { Idle = Style(clips.Idle), Walk = Style(clips.Walk), Run = Style(clips.Run), TurnLeft = Style(clips.TurnLeft), TurnRight = Style(clips.TurnRight) };
        if (styled == clips) return clips;
        NpcIdle.PrepareClips(styled.Entries.Except(clips.Entries).Select(e => (e, styled.Loops(e))), actor.Skeleton);

        static string? Ready(string? wanted, string? own) => NpcIdle.HasClip(wanted) ? wanted : own;
        return clips with { Idle = Ready(styled.Idle, clips.Idle), Walk = Ready(styled.Walk, clips.Walk), Run = Ready(styled.Run, clips.Run), TurnLeft = Ready(styled.TurnLeft, clips.TurnLeft), TurnRight = Ready(styled.TurnRight, clips.TurnRight) };
    }

    private static string? KeywordTypeOf(RecordSource records, RadicleKey key) =>
        records.Winner(key) is { } record ? records.GetField(record, KeywordTypePath) : null;

    private static List<RadicleKey> CollectScriptedKeywords(ActorAnimStyle style)
    {
        var scripted = new List<RadicleKey>();
        if (style.Archetype != null && GameLoader.TryParseKey(style.Archetype, out RadicleKey archetypeKey))
            scripted.Add(archetypeKey);
        if (style.Flavor != null && GameLoader.TryParseKey(style.Flavor, out RadicleKey flavorKey))
            scripted.Add(flavorKey);
        return scripted;
    }

    private static bool HasAuthoredStyleKeyword(RecordSource records, Node3D puppet)
    {
        var npcText = ReadStringMeta(puppet, NpcPuppetMeta.ResolvedMeta) is { Length: > 0 } resolved
            ? resolved
            : ReadStringMeta(puppet, NpcPuppetMeta.BaseKeyMeta);
        if (!GameLoader.TryParseKey(npcText, out RadicleKey npcKey) || records.Winner(npcKey) is not { } npc)
            return false;
        return records.Keywords(npc).Any(k => KeywordTypeOf(records, k) is AnimArchetypeType or AnimFlavorType);
    }

    private static void MergeScriptedKeywords(RecordSource records, HashSet<RadicleKey> keywords, List<RadicleKey> scripted)
    {
        foreach (var keyword in scripted)
        {
            if (KeywordTypeOf(records, keyword) is { } type)
                keywords.RemoveWhere(k => KeywordTypeOf(records, k) == type);
            keywords.Add(keyword);
        }
    }
}
