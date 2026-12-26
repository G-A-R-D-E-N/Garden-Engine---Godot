using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PapyrusActorPresentationHost(PapyrusWorldHostDependencies deps) : IActorPresentationHost
{
    internal const string InteractionMeta = "papyrus_interaction_target";

    internal ActorPresentationStore Store { get; } = new();

    public bool ChangeAnimArchetype(string actor, string? archetypeKeyword)
    {
        if (!ApplyState(actor, archetypeKeyword, null, state => state with { AnimArchetype = archetypeKeyword }, out var node))
            return false;
        if (Overlay is { } overlay) overlay.SetAnimStyle(actor, overlay.AnimStyleOf(actor) with { Archetype = archetypeKeyword });
        NpcMovementStyle.Restyle(node);
        var label = ActorFaceExpression.KeywordLabel(archetypeKeyword);
        DispatchPresentationEvent(actor, node, "AnimArchetype:" + label);
        PapyrusBinderLog.Print($"Actor.ChangeAnimArchetype {actor}: applied {label}");
        return true;
    }

    public bool ChangeAnimFaceArchetype(string actor, string? archetypeKeyword)
    {
        if (!ApplyState(actor, archetypeKeyword, ActorFaceExpression.ArchetypeMeta, state => state with { FaceArchetype = archetypeKeyword }, out var node))
            return false;
        var label = ActorFaceExpression.KeywordLabel(archetypeKeyword);
        int appliedMorphs = ActorFaceExpression.Apply(node, label);
        DispatchPresentationEvent(actor, node, AnimationEventNames.FaceArchetypePrefix + label);
        PapyrusBinderLog.Print($"Actor.ChangeAnimFaceArchetype {actor}: applied {label} (morphs={appliedMorphs})");
        return true;
    }

    public bool ChangeAnimFlavor(string actor, string? flavorKeyword)
    {
        if (!ApplyState(actor, flavorKeyword, null, state => state with { AnimFlavor = flavorKeyword }, out var node))
            return false;
        if (Overlay is { } overlay) overlay.SetAnimStyle(actor, overlay.AnimStyleOf(actor) with { Flavor = flavorKeyword });
        NpcMovementStyle.Restyle(node);
        var label = ActorFaceExpression.KeywordLabel(flavorKeyword);
        DispatchPresentationEvent(actor, node, "AnimFlavor:" + label);
        PapyrusBinderLog.Print($"Actor.ChangeAnimFlavor {actor}: applied {label}");
        return true;
    }

    private ActorRuntimeOverlay? Overlay => ScriptRuntimeAccess.Of(deps.HostNode)?.ActorRuntimeOverlay;

    public bool SetOutfit(string actor, string? outfit, bool sleepOutfit)
    {
        if (sleepOutfit)
        {
            PapyrusBinderLog.Print($"Actor.SetOutfit {actor}: the sleep outfit is not shown yet");
            return false;
        }
        if (!deps.HostNode.IsInsideTree() || ScriptRuntimeAccess.Of(deps.HostNode)?.ActorRuntimeOverlay is not { } overlay)
            return false;
        overlay.SetOutfit(actor, outfit);
        ReferenceEnable.QueueActorRefresh(actor, SpawnService.SyncActors);
        PapyrusBinderLog.Print($"Actor.SetOutfit {actor}: {(outfit is null ? "cleared" : "set to " + outfit)}");
        return true;
    }

    public bool SnapIntoInteraction(string actor, string target)
    {
        if (LoadedTarget(target) is not { } targetNode)
        {
            PapyrusBinderLog.Print($"Actor.SnapIntoInteraction {actor}: the target {target} is not loaded; nothing applied");
            return false;
        }
        if (!ApplyState(actor, target, InteractionMeta, state => state with { InteractionTarget = target }, out var actorNode))
            return false;
        var runner = actorNode.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName);
        if (runner?.SnapInto(targetNode) != true)
        {
            SnapActorToTarget(actorNode, targetNode);
            NpcAnimationEvents.Ensure(actorNode);
            ScriptRuntimeAccess.Of(deps.HostNode)?.SatDown(actorNode, targetNode);
            runner?.Reevaluate();
        }
        PapyrusBinderLog.Print($"Actor.SnapIntoInteraction {actor}: snapped to {target}");
        return true;
    }

    internal static bool SetLookAt(SceneTree tree, Func<string, bool> isPlayerReference, string actor, string? target)
    {
        var actorNode = PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, actor);
        var model = ModelOf(actorNode);
        if (actorNode == null || model == null)
            return false;
        if (target is null)
        {
            if (model.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } eyes)
                eyes.LookTarget = null;
            ActorIkModifier.SetLookAt(model, null);
            return true;
        }
        if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, target) is not { } targetNode)
            return false;
        var headNode = HeadOf(ModelOf(targetNode)) ?? targetNode;
        if (model.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } eyesOn)
            eyesOn.LookTarget = headNode;
        ActorIkModifier.SetLookAt(model, headNode);
        PapyrusBinderLog.Print($"Actor.SetLookAt {actor}: eyes on {target}");
        return true;
    }

    internal static bool SetExpression(SceneTree tree, Func<string, bool> isPlayerReference, string actor, int moodIndex, double strength)
    {
        if (ModelOf(PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, actor)) is not { } node) return false;
        bool applied = ActorFaceExpression.SetMood(node, moodIndex, strength);
        PapyrusBinderLog.Print($"Actor.SetExpressionOverride {actor}: mood={moodIndex} strength={strength} applied={applied}");
        return applied;
    }

    internal static bool ClearExpression(SceneTree tree, Func<string, bool> isPlayerReference, string actor)
    {
        if (ModelOf(PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, actor)) is not { } node) return false;
        return ActorFaceExpression.ClearMood(node);
    }

    internal static bool SetHeadTracking(SceneTree tree, Func<string, bool> isPlayerReference, string actor, bool enabled)
    {
        var actorNode = PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, actor);
        var model = ModelOf(actorNode);
        if (model == null)
            return false;
        bool ikApplied = ActorIkModifier.SetHeadTrackingEnabled(model, enabled);
        if (!ikApplied)
            return false;
        if (!enabled && model.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } eyes)
            eyes.LookTarget = null;
        PapyrusBinderLog.Print($"Actor.SetHeadTracking {actor}: enabled={enabled}");
        return true;
    }

    private static Node3D? ModelOf(Node3D? node) => node is PlayerController ? node.GetNodeOrNull<Node3D>("Body/Model") : node;

    private static Node3D? HeadOf(Node3D? model)
    {
        if (model?.GetNodeOrNull<Skeleton3D>("Skeleton3D") is not { } skeleton)
            return null;
        bool hasHeadBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.TryFindHeadBone(skeleton, out _, out var headBoneName);
        Node parent = hasHeadBone ? skeleton : model;
        if (parent.GetNodeOrNull<Node3D>("LookAtHead") is { } existing)
            return existing;
        Node3D head = hasHeadBone ? new BoneAttachment3D() : new Node3D { Position = Vector3.Up * PerceptionMath.EyeHeight };
        head.Name = "LookAtHead";
        parent.AddChild(head);
        if (head is BoneAttachment3D attachment) attachment.BoneName = headBoneName;
        return head;
    }

    private bool ApplyState(string actor, string? value, string? metaKey, ActorPresentationChange change, out Node3D node)
    {
        if (Loaded(actor) is not { } found)
        {
            node = null!;
            return false;
        }
        node = found;
        Store.Update(actor, change);
        if (metaKey != null) node.SetMeta(metaKey, value ?? "");
        return true;
    }

    private void DispatchPresentationEvent(string actor, Node3D node, string eventName)
    {
        if (deps.HostNode.IsInsideTree())
            ScriptRuntimeAccess.Of(deps.HostNode)?.AnimationEvents.Dispatch(actor, eventName);
        if (node is PlayerController { AnimationBridge: { IsUsingBehavior: true } bridge })
            bridge.SendEvent(eventName);
        else if (node.GetNodeOrNull<NpcAnimationEvents>(NpcAnimationEvents.NodeName) is { } npcEvents)
            npcEvents.EmitSignal(NpcAnimationEvents.SignalName.AnimationEvent, eventName);
    }

    public bool SendAnimationEvent(string actor, string eventName)
    {
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(eventName)) return false;
        var node = Loaded(actor);
        if (node == null) return false;
        bool queued = false;
        if (node is PlayerController { AnimationBridge: { } bridge })
            queued = bridge.SendEvent(eventName);
        queued = deps.References.AnimationPlayback.SendGraphEvent(actor, eventName) || queued;
        deps.References.AnimationPlayback.ReportUnsourced(actor, eventName);
        DispatchPresentationEvent(actor, node, eventName);
        return queued;
    }

    public bool SetAnimationVariableFloat(string actor, string name, double value) =>
        SetVariable(actor, name, value);

    public bool SetAnimationVariableInt(string actor, string name, int value) =>
        SetVariable(actor, name, value);

    public bool SetAnimationVariableBool(string actor, string name, bool value) =>
        SetVariable(actor, name, value ? 1 : 0);

    public bool TryGetAnimationVariable(string actor, string name, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(name)) return false;
        if (deps.References.AnimationPlayback.TryGetVariable(actor, name, out value)) return true;
        var node = Loaded(actor);
        if (node is PlayerController { AnimationBridge: { } bridge })
            return bridge.TryGetVariable(name, out value);
        return false;
    }

    public string? ActiveBehaviourClip(string actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) return null;
        var node = Loaded(actor);
        if (node is PlayerController { AnimationBridge: { } bridge })
            return bridge.ActiveBehaviourClip;
        return deps.References.AnimationPlayback.ActiveGraphClip(actor);
    }

    private bool SetVariable(string actor, string name, double value)
    {
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(name) || !double.IsFinite(value)) return false;
        bool stored = deps.References.AnimationPlayback.SetVariable(actor, name, value);
        var node = Loaded(actor);
        if (node is PlayerController { AnimationBridge: { } bridge })
            stored = bridge.SetVariable(name, value) || stored;
        return stored;
    }

    private static void SnapActorToTarget(Node3D actorNode, Node3D targetNode)
    {
        if (FurnitureLookup.Of(targetNode)?.Slots is { Count: > 0 }
            && FurnitureLookup.SeatFor(targetNode, actorNode.GlobalPosition, _ => true) is { } seat)
        {
            var pos = seat.Position;
            if (pos.Y > actorNode.GlobalPosition.Y + 0.30f)
                pos.Y = actorNode.GlobalPosition.Y;
            actorNode.GlobalPosition = pos;
            actorNode.GlobalRotation = new Vector3(0f, (float)seat.Yaw, 0f);
            return;
        }
        actorNode.GlobalPosition = targetNode.GlobalPosition;
        actorNode.GlobalRotation = new Vector3(0f, targetNode.GlobalRotation.Y, 0f);
    }

    private Node3D? Loaded(string key) =>
        deps.HostNode.IsInsideTree() ? PapyrusReferenceLookup.LiveTravelTarget(deps.HostNode.GetTree(), deps.IsPlayerReference, key) : null;

    private Node3D? LoadedTarget(string key) =>
        Loaded(key) ?? (deps.HostNode.IsInsideTree() ? PackageRefIndex.Find(deps.HostNode.GetTree().Root, key) : null);
}
