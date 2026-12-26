using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class PapyrusActorBodyHost(PapyrusRuntime runtime) : IScriptActorBodyHost
{
    public string? ResolveAlias(string questKey, int aliasId) => runtime.Session?.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);

    public bool HasBodyPart(string actorKey, string part) => PartOf(Combat(actorKey), part) is not null;

    public bool Dismember(string actorKey, string part, bool explode)
    {
        if (runtime.IsPlayerReference(actorKey)) return false;
        var combat = Combat(actorKey);
        if (combat.State.EffectiveProtection != ActorProtection.None) return false;
        var data = PartOf(combat, part) ?? throw new InvalidOperationException($"{actorKey} has no body part named {part}");
        var kind = explode ? DismemberKind.Exploded : DismemberKind.Severed;
        if (ActorRagdoll.Sever(combat.GetParent(), new DismemberHit(kind, data.PartType, data.GeometrySegmentIndex, 0))) return true;
        Warn($"Actor.Dismember: {part} of {actorKey} could not be cut from its model");
        return false;
    }

    public void SetAlpha(string actorKey, double alpha)
    {
        var transparency = (float)(1 - alpha);
        foreach (var mesh in Loaded(actorKey).FindChildren("*", nameof(GeometryInstance3D), true, false).OfType<GeometryInstance3D>())
            mesh.Transparency = transparency;
    }

    public void ApplyCriticalStage(string actorKey, int stage)
    {
        if (runtime.IsPlayerReference(actorKey)) return;
        var node = ActorRegistry.Find(actorKey)?.Node;
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return;
        if (stage is >= 1 and <= 4)
        {
            node.SetMeta("fo4_critical_stage", stage);
            foreach (var mesh in node.FindChildren("*", nameof(GeometryInstance3D), true, false).OfType<GeometryInstance3D>())
                mesh.Transparency = stage is 2 or 4 ? 1f : 0.7f;
        }
        else if (stage == 0)
        {
            foreach (var mesh in node.FindChildren("*", nameof(GeometryInstance3D), true, false).OfType<GeometryInstance3D>())
                mesh.Transparency = 0f;
        }
    }

    public void SwitchToPowerArmor(string actorKey, string? furnitureKey)
    {
        Node3D? frame = null;
        if (furnitureKey is not null)
            frame = ReferenceEnable.Find(furnitureKey) ?? throw new InvalidOperationException($"{furnitureKey} is not loaded");
        if (frame is not null && !NpcPowerArmor.IsFrame(frame))
            throw new InvalidOperationException($"{furnitureKey} is not valid power armor furniture");
        if (runtime.IsPlayerReference(actorKey)) SwitchPlayer(frame, furnitureKey);
        else SwitchActor(actorKey, frame, furnitureKey);
    }

    private void SwitchPlayer(Node3D? frame, string? furnitureKey)
    {
        var session = (PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root) as PlayerController)?.ArmorSession
            ?? throw new InvalidOperationException("the player has no power armor session");
        if (session.Occupied is { } worn)
        {
            if (furnitureKey is null) session.Exit();
            else if (!PlayTravelRouter.KeysEqual(worn.RefKey, furnitureKey))
                throw new InvalidOperationException("the player is already in other power armor");
            return;
        }
        if (frame is null) throw new InvalidOperationException("the player is not in power armor");
        var target = ActivationTargets.From(frame);
        if (ContainerLedger.Current.Wearers.IsTakenFrom(target.RefKey, LiveStateStore.PlayerKey))
            throw new InvalidOperationException($"{furnitureKey} is worn by someone else");
        session.ActivateTarget(target);
    }

    private void SwitchActor(string actorKey, Node3D? frame, string? furnitureKey)
    {
        var puppet = Loaded(actorKey);
        var key = ActorRegistry.Find(actorKey)?.RefKey ?? actorKey;
        if (NpcPowerArmor.InSuit(key))
        {
            if (frame is null) NpcPowerArmor.Exit(puppet, key);
            else if (!PlayTravelRouter.KeysEqual(ContainerLedger.Current.Wearers.FrameOf(key), furnitureKey))
                throw new InvalidOperationException($"{actorKey} is already in other power armor");
            return;
        }
        if (frame is null) throw new InvalidOperationException($"{actorKey} is not in power armor");
        if (!NpcPowerArmor.Enter(key, frame)) throw new InvalidOperationException($"{actorKey} cannot enter {furnitureKey}");
    }

    private static BodyPartData? PartOf(ActorCombat combat, string part) =>
        ActorHealth.RagdollService().PartsFor(combat.Identity.NpcKey)?.FirstOrDefault(data =>
            string.Equals(data.Node, part, StringComparison.OrdinalIgnoreCase) || string.Equals(data.Name, part, StringComparison.OrdinalIgnoreCase));

    private ActorCombat Combat(string actorKey) =>
        ActorCombat.Of(Loaded(actorKey)) ?? throw new InvalidOperationException($"{actorKey} is not a loaded actor");

    private Node3D Loaded(string actorKey)
    {
        var node = runtime.IsPlayerReference(actorKey)
            ? PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root)
            : ActorRegistry.Find(actorKey)?.Node;
        return node is not null && GodotObject.IsInstanceValid(node) && node.IsInsideTree()
            ? node
            : throw new InvalidOperationException($"{actorKey} is not loaded");
    }
}
