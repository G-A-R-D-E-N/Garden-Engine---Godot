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
    private static readonly StringName InjuryMetaSn = new("applied_injury_mask");
    private static readonly StringName SkeletonMetaSn = new(NpcPuppetMeta.SkeletonMeta);
    private static readonly StringName RefKeyMetaSn = new(NpcPuppetMeta.RefKeyMeta);
    private static readonly StringName ResolvedMetaSn = new(NpcPuppetMeta.ResolvedMeta);
    private static readonly StringName BaseKeyMetaSn = new(NpcPuppetMeta.BaseKeyMeta);
    private static readonly StringName IdleMetaSn = new(NpcPuppetMeta.IdleMeta);
    private static readonly StringName ClipsMetaSn = new(NpcPuppetMeta.ClipsMeta);
    private static readonly NodePath LocomotionPath = new(NpcLocomotion.NodeName);

    public static NpcClipSet Apply(Node3D puppet, NpcClipSet clips) => Apply(puppet, clips, out _);

    /* Constraint: a failed styling leaves -1 where an injury is at stake, so the injury poll tries again. */
    internal static NpcClipSet Apply(Node3D puppet, NpcClipSet clips, out bool complete)
    {
        complete = false;
        if (!GodotObject.IsInstanceValid(puppet)) return clips;
        var known = NpcInjuries.TryKeywordsOf(puppet, out var hurt, out var mask);
        var styled = StyleClips(puppet, clips, hurt, out var read);
        complete = known && read;
        if (complete) puppet.SetMeta(InjuryMetaSn, mask);
        else if (mask != 0 || StyledInjuries(puppet) != 0) puppet.SetMeta(InjuryMetaSn, -1);
        return styled;
    }

    internal static int StyledInjuries(Node3D puppet)
    {
        using var meta = puppet.GetMeta(InjuryMetaSn, 0);
        return meta.AsInt32();
    }

    private static NpcClipSet StyleClips(Node3D puppet, NpcClipSet clips, IReadOnlyList<RadicleKey> hurt, out bool read)
    {
        read = true;
        var style = ScriptedFor(puppet);
        puppet.SetMeta(AppliedMetaSn, Tag(style));
        if (hurt.Count == 0 && !clips.Entries.Any(MovementClipDirs.IsNeutralClip)) return clips;
        try
        {
            if (PlayRecordAccess.TryReadRecords(records => BuildIn(records, puppet, clips, style, hurt), out var styled,
                    ex => GD.Print($"[NpcSpawn] movement style records unread: {ex.Message}."))) return styled;
        }
        catch (Exception ex)
        {
            GD.Print($"[NpcSpawn] {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: stub, no movement style: {ex.Message}.");
        }
        read = false;
        return clips;
    }

    public static void Restyle(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(LocomotionPath);
        if (locomotion is null && puppet.GetNodeOrNull("IdlePlayer") is null) return;
        try
        {
            var baseClips = NpcClipSet.Parse(ReadStringMeta(puppet, IdleMetaSn), ReadStringMeta(puppet, ClipsMetaSn));
            var styled = Apply(puppet, baseClips, out var complete);
            /* Constraint: an idle-only puppet gets locomotion once a walk or run clip is converted. */
            if (locomotion is null)
            {
                if (CanMove(styled)) NpcSpawnDiagnostics.ReattachClips(puppet, baseClips, ReadStringMeta(puppet, SkeletonMetaSn));
                return;
            }
            if (!complete) return;
            if (NeedsRebuild(locomotion, styled)) NpcSpawnDiagnostics.ReattachClips(puppet, baseClips, ReadStringMeta(puppet, SkeletonMetaSn));
            else locomotion.ReplaceClips(styled);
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

    private static NpcClipSet BuildIn(RecordSource records, Node3D puppet, NpcClipSet clips, ActorAnimStyle style, IReadOnlyList<RadicleKey> hurt)
    {
        var scripted = CollectScriptedKeywords(style);
        if (hurt.Count == 0 && scripted.Count == 0 && !HasAuthoredStyleKeyword(records, puppet))
            return clips;

        var furnitureRecords = RadicleFurnitureRecords.For(records);
        if (FurnitureClipSource.Resolve(furnitureRecords, puppet, null, out _) is not { } actor) return clips;
        actor.Keywords.UnionWith(hurt);
        MergeScriptedKeywords(records, actor.Keywords, scripted);

        var rows = FurnitureClipDirs.RaceChain(key => FurnitureRaceClipLookup.ReadRace(records, key), actor.Race);
        var female = FurnitureQueries.ResolveFemaleActorKeyword(furnitureRecords);
        var dirs = MovementClipDirs.Directories(rows, actor.Keywords, female);
        static bool Exists(string entry) => GameLoader.RadicleArchives.Locate(entry) is not null;

        var sound = hurt.Count == 0 ? dirs : MovementClipDirs.Directories(rows, actor.Keywords.Except(hurt).ToHashSet(), female);
        string? Style(string? entry) => MovementClipDirs.Styled(entry, sound, Exists);
        var styled = clips with { Idle = Style(clips.Idle), Walk = Style(clips.Walk), Run = Style(clips.Run), TurnLeft = Style(clips.TurnLeft), TurnRight = Style(clips.TurnRight) };
        var healthy = styled;
        /* Constraint: an injured set with no walk clip is left alone, so idle and walk never come from different postures. */
        if (!dirs.SequenceEqual(sound) && MovementClipDirs.Only(clips.Walk, dirs, sound, Exists) is { } limp)
        {
            string? Hurt(string? entry, string? healthy) => MovementClipDirs.Only(entry, dirs, sound, Exists) ?? healthy;
            styled = clips with
            {
                Idle = Hurt(clips.Idle, styled.Idle), Walk = limp, Run = clips.Run is null ? null : Hurt(clips.Run, limp),
                TurnLeft = Hurt(clips.TurnLeft, styled.TurnLeft), TurnRight = Hurt(clips.TurnRight, styled.TurnRight),
            };
        }
        if (styled == clips) return clips;
        var missing = NpcIdleClipConverter.NotConverted(styled);
        if (missing.Count > 0 && !NpcIdleClipConverter.QueueAsyncRetry(styled, actor.Skeleton, () => ApplyConverted(puppet, actor.Skeleton))
            && NpcIdleClipConverter.Retries.NextRetryDelaySeconds(actor.Skeleton, missing) is { } delay
            && puppet.GetTree() is { } tree)
        {
            tree.CreateTimer(delay + 0.1).Timeout += () => ApplyConverted(puppet, actor.Skeleton);
        }

        static string?[] Postures(NpcClipSet set) => [set.Idle, set.Walk, set.Run, set.TurnLeft, set.TurnRight];
        var shown = Postures(styled).Zip(Postures(healthy)).All(pair => pair.First == pair.Second || NpcIdle.HasClip(pair.First)) ? styled : healthy;
        static string? Ready(string? wanted, string? own) => NpcIdle.HasClip(wanted) ? wanted : own;
        return clips with { Idle = Ready(shown.Idle, clips.Idle), Walk = Ready(shown.Walk, clips.Walk), Run = Ready(shown.Run, clips.Run), TurnLeft = Ready(shown.TurnLeft, clips.TurnLeft), TurnRight = Ready(shown.TurnRight, clips.TurnRight) };
    }

    private static void ApplyConverted(Node3D puppet, string skeleton)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return;
        try
        {
            var baseClips = NpcClipSet.Parse(ReadStringMeta(puppet, IdleMetaSn), ReadStringMeta(puppet, ClipsMetaSn));
            var styled = Apply(puppet, baseClips, out var complete);
            var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(LocomotionPath);
            if (locomotion == null)
            {
                if (CanMove(styled))
                    NpcSpawnDiagnostics.ReattachClips(puppet, baseClips, skeleton);
                return;
            }
            if (!complete) return;
            if (NeedsRebuild(locomotion, styled))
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

    private static bool CanMove(NpcClipSet clips) =>
        NpcIdle.HasClip(clips.Idle) && (NpcIdle.HasClip(clips.Walk) || NpcIdle.HasClip(clips.Run));

    private static bool NeedsRebuild(NpcLocomotion locomotion, NpcClipSet clips)
    {
        bool walk = NpcIdle.HasClip(clips.Walk), run = NpcIdle.HasClip(clips.Run);
        bool hasWalk = locomotion.HasClip(NpcLocomotion.WalkAnim), hasRun = locomotion.HasClip(NpcLocomotion.RunAnim);
        bool added = (walk && !hasWalk) || (run && !hasRun)
            || (!locomotion.HasClip(NpcLocomotion.TurnLeftAnim) && NpcIdle.HasClip(clips.TurnLeft))
            || (!locomotion.HasClip(NpcLocomotion.TurnRightAnim) && NpcIdle.HasClip(clips.TurnRight));
        /* Constraint: a role is dropped only when what is left still makes locomotion. */
        bool dropped = ((hasWalk && !walk) || (hasRun && !run)) && (walk || run) && NpcIdle.HasClip(clips.Idle);
        return added || dropped;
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
