using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Papyrus.LiveState;

namespace OpenCommonwealth;

internal static class NpcSpawnDiagnostics
{
    internal static void AttachVisuals(Node3D puppet, ulong seed)
    {
        SkinScatterBake.ApplyToRig(puppet);
        ActorClothHair.Attach(puppet);
        NpcStrandHair.Attach(puppet);
        NpcPickBody.Attach(puppet);
        EyeBehaviorController.Attach(puppet, (uint)(seed ^ (seed >> 32)));
        ActorIkModifier.Attach(puppet);
    }

    internal static (NpcClipSet Clips, string Skeleton) PrepareClips(Node3D puppet, string idleMeta, string clipsMeta, string skeletonMeta)
    {
        using var idleVar = puppet.GetMeta(idleMeta, "");
        using var clipsVar = puppet.GetMeta(clipsMeta, "");
        using var skeletonVar = puppet.GetMeta(skeletonMeta, "");
        var clips = NpcClipSet.Parse(idleVar.AsString(), clipsVar.AsString());
        string skeleton = skeletonVar.AsString();
        NpcIdle.Retry(clips, skeleton);
        return (clips, skeleton);
    }

    internal static void RecordAnimation(Node3D puppet, string npcKey, NpcClipSet clips, string skeleton, bool locomotion, bool idlePlayer)
    {
        bool hasIdle = NpcIdle.HasClip(clips.Idle);
        bool hasWalk = NpcIdle.HasClip(clips.Walk);
        bool hasRun = NpcIdle.HasClip(clips.Run);
        var animation = NpcAnimationFallback.Classify(clips.Idle, hasIdle, clips.HasLocomotion, hasWalk || hasRun, locomotion, idlePlayer);
        NpcAnimationLedger.Record(animation);
        puppet.SetMeta(NpcAnimationFallback.AnimationStateMeta, animation.State.ToString());
        TraceRig(puppet, npcKey, clips, locomotion, idlePlayer, skeleton, animation, hasIdle, hasWalk, hasRun);
        if (!locomotion) EngineLiveState.Readiness.Fail(Subsystem.Animation, new InvalidOperationException($"{puppet.Name} ({npcKey}): " + (idlePlayer ? "idle only, no locomotion" : "bind pose, no idle or locomotion")));
        else if (EngineLiveState.Readiness.StatusOf(Subsystem.Animation).State != ReadyState.Failed) EngineLiveState.Readiness.Ready(Subsystem.Animation);
    }

    internal static void ResetAnimationLedger() => NpcAnimationLedger.Reset();

    internal static void UnbindCellPuppets(Node cellRoot)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return;
        if (cellRoot.GetNodeOrNull(NpcCrowdBudget.NodeName) is { } budget)
        {
            cellRoot.RemoveChild(budget);
            budget.QueueFree();
        }
    }

    internal static void BindCellPuppets(Node cellRoot, Node3D puppets)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || !GodotObject.IsInstanceValid(puppets)) return;
        cellRoot.AddChild(new NpcCrowdBudget { Name = NpcCrowdBudget.NodeName, Puppets = puppets });
        NonskinSubsurfaceBinder.Bind(puppets);
    }

    internal static void CollectMarkers(Node node, List<Node3D> markers, string markerGroup)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (child is Node3D marker && marker.IsInGroup(markerGroup)) markers.Add(marker);
            CollectMarkers(child, markers, markerGroup);
        }
    }

    internal static Node? PuppetsFor(Node3D marker, string puppetsName)
    {
        if (!GodotObject.IsInstanceValid(marker)) return null;
        for (var node = marker.GetParent(); node != null; node = node.GetParent())
            if (node.GetNodeOrNull(puppetsName) is { } puppets) return puppets;
        return null;
    }

    internal static Node? EnsurePuppetsContainer(Node3D marker, string puppetsName)
    {
        if (!GodotObject.IsInstanceValid(marker)) return null;
        var parent = marker.GetParent();
        if (parent is null || !parent.IsInsideTree()) return null;
        var host = parent;
        for (var node = parent; node != null; node = node.GetParent())
        {
            if (node.GetNodeOrNull(puppetsName) is { } existing) return existing;
            if (node.HasMeta(CellCompiler.CellFormKeyMetadata)) { host = node; break; }
        }
        var puppets = new Node3D { Name = puppetsName };
        host.AddChild(puppets);
        return puppets;
    }

    internal static void TraceMarker(
        Node3D marker,
        Node3D? puppet,
        bool isQueued,
        string refKeyMeta,
        string baseKeyMeta,
        string baseTypeMeta,
        string resolvedMeta)
    {
        if (!GodotObject.IsInstanceValid(marker)) return;
        bool hasPuppet = puppet != null && GodotObject.IsInstanceValid(puppet);
        using var refVar = marker.GetMeta(refKeyMeta, "");
        string refKey = refVar.AsString();
        string outcome = hasPuppet ? $"spawned puppet={puppet!.Name}"
            : ActorEnableState.StateOf(refKey) == false ? "none: disabled by script"
            : !ActorEnableState.IsEnabled(marker) ? "none: marker is initially disabled"
            : isQueued ? "none: queued for a rig bake"
            : "none: see the stub or error line above";
        using var baseVar = marker.GetMeta(baseKeyMeta, "?");
        using var typeVar = marker.GetMeta(baseTypeMeta, "?");
        string picked = "(base)";
        if (hasPuppet)
        {
            using var resolvedVar = puppet!.GetMeta(resolvedMeta, "");
            if (resolvedVar.AsString() is { Length: > 0 } resolved) picked = resolved;
        }
        GD.Print($"[NpcSpawn] marker {marker.Name} ref={(refKey.Length > 0 ? refKey : "?")} base={baseVar.AsString()} type={typeVar.AsString()} selected={picked} -> {outcome}");
    }

    internal static void TraceRig(
        Node3D puppet,
        string npcKey,
        NpcClipSet clips,
        bool locomotion,
        bool idle,
        string skeleton,
        NpcAnimationReport animation,
        bool hasIdle,
        bool hasWalk,
        bool hasRun)
    {
        bool hasTurnLeft = NpcIdle.HasClip(clips.TurnLeft);
        bool hasTurnRight = NpcIdle.HasClip(clips.TurnRight);
        bool hasSit = NpcIdle.HasClip(clips.Sit);
        bool hasSleep = NpcIdle.HasClip(clips.Sleep);
        bool hasUse = NpcIdle.HasClip(clips.Use);
        static string FormatRole(string name, string? entry, bool present) =>
            string.IsNullOrEmpty(entry) ? name + "=MISSING" : present ? $"{name}={entry}" : $"{name}={entry}(not converted)";
        var missing = new List<string>(8);
        if (!hasIdle) missing.Add("idle");
        if (!hasWalk) missing.Add("walk");
        if (!hasRun) missing.Add("run");
        if (!hasTurnLeft) missing.Add("turnL");
        if (!hasTurnRight) missing.Add("turnR");
        if (!hasSit) missing.Add("sit");
        if (!hasSleep) missing.Add("sleep");
        if (!hasUse) missing.Add("use");
        GD.Print($"[NpcSpawn] rig {puppet.Name} npc={npcKey} skeleton={(skeleton.Length > 0 ? skeleton : "?")} locomotion={locomotion} idlePlayer={idle} state={animation} "
            + string.Join(' ',
                FormatRole("idle", clips.Idle, hasIdle),
                FormatRole("walk", clips.Walk, hasWalk),
                FormatRole("run", clips.Run, hasRun),
                FormatRole("turnL", clips.TurnLeft, hasTurnLeft),
                FormatRole("turnR", clips.TurnRight, hasTurnRight),
                FormatRole("sit", clips.Sit, hasSit),
                FormatRole("sleep", clips.Sleep, hasSleep),
                FormatRole("use", clips.Use, hasUse))
            + $" missing=[{string.Join(',', missing)}] source=[{clips.Source ?? "none recorded"}]");
    }
}
