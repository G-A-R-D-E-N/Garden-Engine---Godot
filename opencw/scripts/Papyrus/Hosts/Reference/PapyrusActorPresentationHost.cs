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
        var label = KeywordLabel(archetypeKeyword);
        DispatchPresentationEvent(actor, node, "AnimArchetype:" + label);
        PapyrusBinderLog.Print($"Actor.ChangeAnimArchetype {actor}: applied {label}");
        return true;
    }

    public bool ChangeAnimFaceArchetype(string actor, string? archetypeKeyword)
    {
        if (!ApplyState(actor, archetypeKeyword, ActorFaceExpression.ArchetypeMeta, state => state with { FaceArchetype = archetypeKeyword }, out var node))
            return false;
        var label = KeywordLabel(archetypeKeyword);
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
        var label = KeywordLabel(flavorKeyword);
        DispatchPresentationEvent(actor, node, "AnimFlavor:" + label);
        PapyrusBinderLog.Print($"Actor.ChangeAnimFlavor {actor}: applied {label}");
        return true;
    }

    private ActorRuntimeOverlay? Overlay => ScriptRuntimeAccess.Of(deps.HostNode)?.ActorRuntimeOverlay;

    private static string KeywordLabel(string? keyword) =>
        PlayRecordAccess.TryReadRecords(records => KeywordLabels.Label(new RadicleRecordReader(records), keyword), out var label,
            ex => GD.PushWarning($"[ActorPresentation] Keyword lookup failed for {keyword}: {ex.Message}"))
            ? label
            : string.IsNullOrWhiteSpace(keyword) ? "Neutral" : keyword;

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
        bool hasHeadBone = skeleton.FindBone("HEAD") >= 0;
        Node parent = hasHeadBone ? skeleton : model;
        if (parent.GetNodeOrNull<Node3D>("LookAtHead") is { } existing)
            return existing;
        Node3D head = hasHeadBone ? new BoneAttachment3D() : new Node3D { Position = Vector3.Up * PerceptionMath.EyeHeight };
        head.Name = "LookAtHead";
        parent.AddChild(head);
        if (head is BoneAttachment3D attachment) attachment.BoneName = "HEAD";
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
