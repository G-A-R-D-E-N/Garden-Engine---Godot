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
    private static readonly StringName AppliedMetaSn = new(AppliedMeta);
    private static readonly StringName RefKeyMetaSn = new(NpcPuppetMeta.RefKeyMeta);
    private static readonly StringName ResolvedMetaSn = new(NpcPuppetMeta.ResolvedMeta);
    private static readonly StringName BaseKeyMetaSn = new(NpcPuppetMeta.BaseKeyMeta);
    private static readonly StringName IdleMetaSn = new(NpcPuppetMeta.IdleMeta);
    private static readonly StringName ClipsMetaSn = new(NpcPuppetMeta.ClipsMeta);
    private static readonly NodePath LocomotionPath = new(NpcLocomotion.NodeName);

    public static NpcClipSet Apply(Node3D puppet, NpcClipSet clips)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return clips;
        var style = ScriptedFor(puppet);
        puppet.SetMeta(AppliedMetaSn, Tag(style));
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

    public static void Restyle(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || puppet.GetNodeOrNull<NpcLocomotion>(LocomotionPath) is not { } locomotion) return;
        try
        {
            locomotion.ReplaceClips(Apply(puppet, NpcClipSet.Parse(ReadStringMeta(puppet, IdleMetaSn), ReadStringMeta(puppet, ClipsMetaSn))));
        }
        catch (Exception ex)
        {
            GD.Print($"[NpcSpawn] {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: stub, movement style not changed: {ex.Message}.");
        }
    }

    public static void RestyleIfOutdated(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (ReadStringMeta(puppet, AppliedMetaSn) != Tag(ScriptedFor(puppet))) Restyle(puppet);
    }

    private static string ReadStringMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }

    private static ActorAnimStyle ScriptedFor(Node3D puppet) =>
        ScriptRuntimeAccess.Of(puppet)?.ActorRuntimeOverlay.AnimStyleOf(ReadStringMeta(puppet, RefKeyMetaSn)) ?? default;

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
        var dirs = MovementClipDirs.Directories(rows, actor.Keywords, FurnitureQueries.ResolveFemaleActorKeyword(furnitureRecords));
        static bool Exists(string entry) => GameLoader.RadicleArchives.Locate(entry) is not null;

        string? Style(string? entry) => MovementClipDirs.Styled(entry, dirs, Exists);
        var styled = clips with { Idle = Style(clips.Idle), Walk = Style(clips.Walk), Run = Style(clips.Run), TurnLeft = Style(clips.TurnLeft), TurnRight = Style(clips.TurnRight) };
        if (styled == clips) return clips;
        var missing = NpcIdleClipConverter.NotConverted(styled);
        if (missing.Count > 0 && !NpcIdleClipConverter.QueueAsyncRetry(styled, actor.Skeleton, () => ApplyConverted(puppet, actor.Skeleton))
            && NpcIdleClipConverter.Retries.NextRetryDelaySeconds(actor.Skeleton, missing) is { } delay
            && puppet.GetTree() is { } tree)
        {
            tree.CreateTimer(delay + 0.1).Timeout += () => ApplyConverted(puppet, actor.Skeleton);
        }

        static string? Ready(string? wanted, string? own) => NpcIdle.HasClip(wanted) ? wanted : own;
        return clips with { Idle = Ready(styled.Idle, clips.Idle), Walk = Ready(styled.Walk, clips.Walk), Run = Ready(styled.Run, clips.Run), TurnLeft = Ready(styled.TurnLeft, clips.TurnLeft), TurnRight = Ready(styled.TurnRight, clips.TurnRight) };
    }

    private static void ApplyConverted(Node3D puppet, string skeleton)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return;
        try
        {
            var baseClips = NpcClipSet.Parse(ReadStringMeta(puppet, IdleMetaSn), ReadStringMeta(puppet, ClipsMetaSn));
            var styled = Apply(puppet, baseClips);
            var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(LocomotionPath);
            if (locomotion == null)
            {
                if (NpcIdle.HasClip(styled.Idle) && (NpcIdle.HasClip(styled.Walk) || NpcIdle.HasClip(styled.Run)))
                    NpcSpawnDiagnostics.ReattachClips(puppet, baseClips, skeleton);
                return;
            }
            if (MissingRole(locomotion, styled))
            {
                NpcSpawnDiagnostics.ReattachClips(puppet, baseClips, skeleton);
                return;
            }
            locomotion.ReplaceClips(styled);
        }
        catch (Exception ex)
        {
            GD.Print($"[NpcSpawn] {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: stub, movement style not changed: {ex.Message}.");
        }
    }

    private static bool MissingRole(NpcLocomotion locomotion, NpcClipSet clips) =>
        (!locomotion.HasClip(NpcLocomotion.WalkAnim) && NpcIdle.HasClip(clips.Walk))
        || (!locomotion.HasClip(NpcLocomotion.RunAnim) && NpcIdle.HasClip(clips.Run))
        || (!locomotion.HasClip(NpcLocomotion.TurnLeftAnim) && NpcIdle.HasClip(clips.TurnLeft))
        || (!locomotion.HasClip(NpcLocomotion.TurnRightAnim) && NpcIdle.HasClip(clips.TurnRight));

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
        var npcText = ReadStringMeta(puppet, ResolvedMetaSn) is { Length: > 0 } resolved
            ? resolved
            : ReadStringMeta(puppet, BaseKeyMetaSn);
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
