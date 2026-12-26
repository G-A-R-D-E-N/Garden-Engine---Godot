using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Papyrus.Natives;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed class PapyrusStartupHost(PapyrusWorldHostDependencies deps) : IStartupNativeHost
{
    public void Log(string message) => PapyrusBinderLog.Print(message);
    public bool HasDifficulty => false;
    public int Difficulty() => throw new InvalidOperationException();
    public bool HasIsPluginInstalled => true;
    public bool IsPluginInstalled(string name) => deps.GetSession()?.Services is { } live
        ? live.WorldQuery.IsPluginInstalled(name)
        : PapyrusRecordBinder.IsPluginInstalledFromLoadOrder(name);
    public bool HasSetPlayerAiDriven => true;
    public void SetPlayerAiDriven(bool driven)
    {
        if (deps.GetSession()?.Services?.ActorState is { } actors) actors.SetPlayerAiDriven(driven);
        else OpenCommonwealth.Services.Interaction.PlayerControlLock.Current.SetPlayerAiDriven(driven);
    }
    public bool HasRequestAutoSave => true;
    public void RequestAutoSave() => PapyrusRecordBinder.QueueScriptSave(true);
    public bool HasRequestSave => true;
    public void RequestSave() => PapyrusRecordBinder.QueueScriptSave(false);
    public bool HasIsInMenuMode => true;
    public bool IsInMenuMode() => deps.HostNode.GetTree().Paused;
    public bool HasRealHoursPlayed => true;
    public double? RealHoursPlayed() => GameSaveService.PlayTime?.TotalHours;
    public bool HasStopSoundInstance => true;
    public void StopSoundInstance(int instance) => deps.References.Audio.StopScriptSound(instance);
    public bool HasSetCamSwitch => true;
    public void SetCamSwitch(string layer, bool enabled) => PapyrusRecordBinder.SetCamSwitch(layer, enabled);
    public bool HasSetMusicType => false;
    public void SetMusicType(string music, bool active) => throw new InvalidOperationException();
    public bool HasChangeImageSpace => true;
    public void ChangeImageSpace(string? key, bool apply, double seconds) => PapyrusStartupHookHost.ChangeImageSpace(key, apply, seconds);
    public bool HasPopImageSpace => true;
    public void PopImageSpace(string from, string? to, double strength) => PapyrusStartupHookHost.PopImageSpace(from, to, strength);
    public bool HasPreloadTargetArea => true;
    public void PreloadTargetArea(string reference) => PapyrusStartupHookHost.PreloadTargetArea(deps.HostNode, deps.IsPlayerReference, deps.GetSession, reference);
    public bool HasSetRadioOn => true;
    public void SetRadioOn(string reference, bool on) => PapyrusAudioUiWiring.SetRadioOn(deps.RefLoops, reference, on);
    public bool HasIsRadioOn => true;
    public bool IsRadioOn(string reference) => deps.RefLoops.IsOn(reference);
    public bool HasHasDirectLos => true;
    public bool HasDirectLos(string viewer, string target, string sourceNode, string targetNode) =>
        PapyrusStartupHookHost.HasDirectLos(deps.HostNode, deps.IsPlayerReference, viewer, target, sourceNode, targetNode);
    public bool HasIsTalking => false;
    public bool IsTalking(string reference) => throw new InvalidOperationException();
    public bool HasMergeNamingRules => false;
    public void MergeNamingRules(string target, string source) => throw new InvalidOperationException();
}

internal sealed class PapyrusChargenHost(PapyrusWorldHostDependencies deps, PapyrusFormLookupPort formLookup) : IChargenNativeHost
{
    public IActorPresentationHost? Presentation { get; } = new PapyrusActorPresentationHost(deps);
    public IScriptPhysicsHost? Physics { get; } = new PapyrusReferencePhysics(deps);
    public bool HasCharacter => PlayerController.CaptureAppearance() is not null;
    public string? CharacterName => PlayerController.CaptureAppearance()?.PlayerName;
    public bool MoveTo(string mover, string target, double[] offsets) => deps.References.MoveReference(mover, target, offsets);
    public void Log(string message) => PapyrusBinderLog.Print(message);
    public void EnqueueMenuEvent(string menu, bool opening) => deps.GetLooks()?.EnqueueMenuEvent(menu, opening);
    public bool HasActorValueWriter => true;
    public void SetActorValue(string actor, string value, double amount) =>
        deps.ActorValueOverlay.Set(actor, PapyrusRecordBinder.ResolveActorValueKey(value), amount);
    public string? PlayerRefKey() => PapyrusRecordBinder.LoadedPlayerRefKey();
    public bool HasSoundPlayer => true;
    public int? PlaySound(string sound, string? source) => deps.References.Audio.PlayScriptSound(sound, source);
    public bool? PlayIdle(string actor, string idle) => deps.References.Audio.PlayActorIdle(actor, idle);
    public bool? Is3DLoaded(string reference) => deps.GetSession()?.Services is { } live
        ? live.WorldQuery.IsReferenceLoaded(reference)
        : deps.References.IsReference3DLoaded(reference);
    public bool? TranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed) =>
        deps.References.StartReferenceTranslation(reference, x, y, z, rx, ry, rz, speed, maxRotationSpeed);
    public bool? TranslateToRef(string reference, string targetReference, double speed, double maxRotationSpeed) =>
        deps.References.StartReferenceTranslationToRef(reference, targetReference, speed, maxRotationSpeed);
    public bool? SplineTranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double tangentMagnitude, double speed, double maxRotationSpeed) =>
        deps.References.StartReferenceSplineTranslation(reference, x, y, z, rx, ry, rz, tangentMagnitude, speed, maxRotationSpeed);
    public bool? SplineTranslateToRef(string reference, string targetReference, double tangentMagnitude, double speed, double maxRotationSpeed) =>
        deps.References.StartReferenceSplineTranslationToRef(reference, targetReference, tangentMagnitude, speed, maxRotationSpeed);
    public void StopTranslation(string reference) => deps.References.StopReferenceTranslation(reference);
    public string? CreateLayerId() => PapyrusRecordBinder.AllocateInputLayerId();
    public bool? PlayIdleWithTarget(string actor, string idle, string target) => deps.References.Audio.PlayActorIdleWithTarget(actor, idle, target);
    public void SetEquipped(string actor, string? item) => deps.CarriedForms.Set(actor, item);
    public string? BaseObject(string reference) => PapyrusRecordBinder.ReferenceBaseObject(reference);
    public string? PlayerBaseObject() => PapyrusRecordBinder.PlayerBaseObject();
    public string? FormType(string form) => PapyrusRecordBinder.FormType(form, formLookup.Resolve);
    public bool HasAliasResolver => true;
    public string? ResolveAlias(string quest, int aliasId) => deps.GetSession()?.ResolveQuestAlias?.Invoke(quest, aliasId);
}

internal sealed class PapyrusReferencePhysics(PapyrusWorldHostDependencies deps) : IScriptPhysicsHost
{
    public bool ApplyHavokImpulse(string key, double x, double y, double z, double magnitude)
    {
        if (!double.IsFinite(magnitude) || magnitude <= 0.0) return false;
        var raw = new Vector3((float)x, (float)z, (float)-y);
        if (raw.LengthSquared() <= 1e-12f || NodeOf(key) is not { } node) return false;
        var direction = raw.Normalized();
        if (ActorRagdoll.Of(node) is { } ragdoll)
        {
            ragdoll.Push(direction, (float)magnitude, true);
            return true;
        }
        return ClutterBodies.ApplyScriptImpulse(node, direction * (float)magnitude);
    }

    public bool SetMotionFixed(string key, bool fixedInPlace) =>
        NodeOf(key) is { } node && ClutterBodies.SetScriptFixed(node, fixedInPlace);

    public bool SetMotionType(string key, int motionType) =>
        NodeOf(key) is { } node && ClutterBodies.SetScriptMotionType(node, motionType);

    public bool PushActorAway(string sourceKey, string actorKey, double force)
    {
        if (NodeOf(sourceKey) is not { } source || NodeOf(actorKey) is not { } actor) return false;
        if (actor is PlayerController player)
        {
            player.ApplyExplosionKnockdown(3, ActorCombatPuppet.Knockback());
            return true;
        }
        var state = ActorCombat.Of(actor)?.State;
        state?.UseKnockbackSettings(ActorCombatPuppet.Knockback());
        if (state is { IsDead: false } && state.ApplyMagnitude(3) == HitReaction.None) return true;
        if (ActorRagdoll.Of(actor) is not { } ragdoll) return state is not null;
        var away = actor.GlobalPosition - source.GlobalPosition;
        if (force > 0) ragdoll.Push(away.IsZeroApprox() ? Vector3.Up : away.Normalized(), (float)force, false);
        return true;
    }

    public bool ForceAddRagdollToWorld(string key)
    {
        if (NodeOf(key) is not { } node) return false;
        if (ActorRagdoll.Of(node) is { } existing)
            return existing.ResumeReleased();
        return ActorRagdoll.Begin(node) is not null;
    }

    public bool ForceRemoveRagdollFromWorld(string key)
    {
        if (NodeOf(key) is not { } node || ActorRagdoll.Of(node) is not { } ragdoll || ragdoll.Released) return false;
        ragdoll.Release(keepPose: true);
        return true;
    }

    private Node3D? NodeOf(string key)
    {
        if (deps.IsPlayerReference(key)) return PapyrusReferenceLookup.FindPlayer(deps.HostNode.GetTree().Root) as Node3D;
        if (ActorRegistry.Find(key) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree())
            return actor.Node as Node3D;
        return ReferenceEnable.Find(key);
    }
}
