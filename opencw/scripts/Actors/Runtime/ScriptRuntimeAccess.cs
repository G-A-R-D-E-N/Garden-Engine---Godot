using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal interface IScriptRuntime
{
    ActivationBlocks Blocks { get; }
    ActivateParentGraph ActivateParents { get; }
    bool IsParentActivateOnly(string refKey);
    bool IsParentActivateOnlyNonBlocking(string refKey);
    PlayerTeammates Teammates { get; }
    ActorRuntimeOverlay ActorRuntimeOverlay { get; }
    ActorValueOverlay ActorValueOverlay { get; }
    ActiveMagicEffects ActiveMagicEffects { get; }
    OpenCommonwealth.Services.Papyrus.Actors.ActorLimbs ActorLimbs { get; }
    AnimationEventRouter AnimationEvents { get; }
    GameSession? Session { get; }
    SceneRuntime? Scenes { get; }
    QuestAliasResolver? QuestAliases { get; }
    int QuestRevision { get; }
    int PackageOverrideRevision { get; }
    ActivePackage? PackageOverrideOf(string refKey);
    ActivePackage? RereadPackageOverride(string refKey);
    event Action<DueChildActivation>? ChildActivationDue;
    EventBatch? Activate(Node3D reference, Node3D activator);
    void OpenStateChanged(Node3D reference, bool open, Node3D? actor);
    void GrabStateChanged(Node3D reference, bool grabbed);
    void ContainerChanged(Node3D reference, Node3D? newContainer);
    bool QueueManualPickup(string containerRefKey, string itemKey, int count, string? sourceRefKey, string? itemReference, bool stolen = false);
    void SatDown(Node3D actor, Node3D furniture);
    void StoodUp(Node3D actor, Node3D furniture);
    void ExitFurnitureBlocked(Node3D actor, Node3D furniture) { }
    int QueueActivateParentChildren(string parentRefKey, object? activator, IReadOnlySet<string>? visited, int hop);
    void AttachCell(string cell, Node root);
    void AttachCellDeferred(string cell, Node root) => AttachCell(cell, root);
    void DetachCell(Node root);
}

internal delegate bool OwnerReader(Node node, out PapyrusOwnerId owner);

internal static class ScriptRuntimeAccess
{
    internal static Func<Node?, IScriptRuntime?>? Resolver { get; set; }

    internal static OwnerReader? OwnerOf { get; set; }

    internal static Func<string, bool>? PackageReevaluator { get; set; }

    internal static Func<string, bool, bool>? PackageReevaluatorWithReset { get; set; }

    internal static Func<string, string?>? CurrentPackage { get; set; }

    internal static Func<OpenCommonwealth.Services.Papyrus.Actors.ActorLimbs?>? CurrentActorLimbs { get; set; }

    internal static Func<bool?>? AnyAiDisabledFast { get; set; }

    internal static IScriptRuntime? Of(Node? context) => Resolver?.Invoke(context);

    internal static bool AiDisabled(Node actor)
    {
        if (AnyAiDisabledFast is { } fast && fast() == false) return false;
        if (Of(actor)?.ActorRuntimeOverlay is not { AnyAiDisabled: true } overlay) return false;
        using var meta = actor.GetMeta(NpcPuppetMeta.RefKeyMetaSn, "");
        return !overlay.IsAiEnabled(meta.AsString());
    }
}
