using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Papyrus.LiveState;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcSpawnAttachments
{
    internal static void AttachVisuals(Node3D puppet, ulong seed)
    {
        SkinScatterBake.ApplyToRig(puppet);
        NpcStrandHair.Attach(puppet);
        NpcPickBody.Attach(puppet);
        EyeBehaviorController.Attach(puppet, (uint)(seed ^ (seed >> 32)));
    }

    internal static ActorIdentity? AttachCombat(Node3D puppet, string name, string npcKey, RadicleKey key, ActorLevelResult level, ulong seed)
    {
        var identity = ActorRegistry.Register(puppet, ActorKind.Npc);
        if (identity == null) return null;
        var state = NpcSpawnStats.StateFor(npcKey, key, level, seed);
        if (state.LevelUnresolved is { } why && NpcLeveledResolver.MarkStub(npcKey))
            GD.Print($"[NpcSpawn] {name} ({npcKey}): stub, level {state.Level} stands in; {why}.");
        if (state.Health == null && NpcLeveledResolver.MarkStub("health:" + npcKey))
            GD.Print($"[NpcSpawn] {name} ({npcKey}): stub, health is unset and the NPC_ cannot be damaged; its calculated health or its Essential/Protected/Invulnerable flags are not proven (templated, level multiplier, unproven level, no DNAM or an unread ACBS).");
        var combat = ActorCombat.Attach(puppet, identity, state);
        ActorDetection.Attach(puppet, identity, combat);
        ActorPerception.Attach(puppet, identity, combat);
        return identity;
    }

    internal static (NpcClipSet Clips, string Skeleton) PrepareClips(Node3D puppet, string idleMeta, string clipsMeta, string skeletonMeta)
    {
        var clips = NpcClipSet.Parse(puppet.GetMeta(idleMeta, "").AsString(), puppet.GetMeta(clipsMeta, "").AsString());
        string skeleton = puppet.GetMeta(skeletonMeta, "").AsString();
        NpcIdle.Retry(clips, skeleton);
        return (clips, skeleton);
    }

    internal static void RecordAnimation(Node3D puppet, string npcKey, NpcClipSet clips, string skeleton, bool locomotion, bool idlePlayer)
    {
        var animation = NpcAnimationFallback.Classify(clips.Idle, NpcIdle.LoadClip(clips.Idle) != null, clips.HasLocomotion,
            NpcIdle.LoadClip(clips.Walk) != null || NpcIdle.LoadClip(clips.Run) != null, locomotion, idlePlayer);
        NpcAnimationLedger.Record(animation);
        puppet.SetMeta(NpcAnimationFallback.AnimationStateMeta, animation.State.ToString());
        NpcSpawnDiagnostics.TraceRig(puppet, npcKey, clips, locomotion, idlePlayer, skeleton, animation);
        if (!locomotion) EngineLiveState.Readiness.Fail(Subsystem.Animation, new InvalidOperationException($"{puppet.Name} ({npcKey}): " + (idlePlayer ? "idle only, no locomotion" : "bind pose, no idle or locomotion")));
        else if (EngineLiveState.Readiness.StatusOf(Subsystem.Animation).State != ReadyState.Failed) EngineLiveState.Readiness.Ready(Subsystem.Animation);
    }

    internal static void BindCellPuppets(Node cellRoot, Node3D puppets)
    {
        cellRoot.AddChild(new NpcCrowdBudget { Name = NpcCrowdBudget.NodeName, Puppets = puppets });
        NonskinSubsurfaceBinder.Bind(puppets);
    }
}

internal static class NpcSpawnDiagnostics
{
    internal static void CollectMarkers(Node node, List<Node3D> markers, string markerGroup)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Node3D marker && marker.IsInGroup(markerGroup)) markers.Add(marker);
            CollectMarkers(child, markers, markerGroup);
        }
    }

    internal static Node? PuppetsFor(Node3D marker, string puppetsName)
    {
        for (var node = marker.GetParent(); node != null; node = node.GetParent())
            if (node.GetNodeOrNull(puppetsName) is { } puppets) return puppets;
        return null;
    }

    internal static Node? EnsurePuppetsContainer(Node3D marker, string puppetsName)
    {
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
        string outcome = puppet != null ? $"spawned puppet={puppet.Name}"
            : !ActorEnableState.IsEnabled(marker) ? "none: marker is initially disabled"
            : isQueued ? "none: queued for a rig bake"
            : "none: see the stub or error line above";
        GD.Print($"[NpcSpawn] marker {marker.Name} ref={marker.GetMeta(refKeyMeta, "?").AsString()} base={marker.GetMeta(baseKeyMeta, "?").AsString()} type={marker.GetMeta(baseTypeMeta, "?").AsString()} selected={(puppet?.GetMeta(resolvedMeta, "").AsString() is { Length: > 0 } picked ? picked : "(base)")} -> {outcome}");
    }

    internal static void TraceRig(Node3D puppet, string npcKey, NpcClipSet clips, bool locomotion, bool idle, string skeleton, NpcAnimationReport animation)
    {
        string Role(string name, string? entry) => string.IsNullOrEmpty(entry) ? name + "=MISSING" : $"{name}={entry}" + (NpcIdle.LoadClip(entry) == null ? "(not converted)" : "");
        var missing = new[] { ("idle", clips.Idle), ("walk", clips.Walk), ("run", clips.Run), ("turnL", clips.TurnLeft), ("turnR", clips.TurnRight), ("sit", clips.Sit), ("sleep", clips.Sleep), ("use", clips.Use) }
            .Where(r => string.IsNullOrEmpty(r.Item2) || NpcIdle.LoadClip(r.Item2) == null).Select(r => r.Item1).ToList();
        GD.Print($"[NpcSpawn] rig {puppet.Name} npc={npcKey} skeleton={(skeleton.Length > 0 ? skeleton : "?")} locomotion={locomotion} idlePlayer={idle} state={animation} "
            + string.Join(' ', Role("idle", clips.Idle), Role("walk", clips.Walk), Role("run", clips.Run), Role("turnL", clips.TurnLeft), Role("turnR", clips.TurnRight), Role("sit", clips.Sit), Role("sleep", clips.Sleep), Role("use", clips.Use))
            + $" missing=[{string.Join(',', missing)}] source=[{clips.Source ?? "none recorded"}]");
    }
}
