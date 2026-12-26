using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class PairedRuntime
{
    private static object? _cacheFor;
    private static PairedSettings _settings = PairedSettings.Empty;
    private static IReadOnlyList<PairedIdle> _candidates = [];
    private static readonly HashSet<PairedSession> ActiveSessions = [];

    internal static PairedSettings SettingsFor(UiDataSources sources)
    {
        EnsureCache(sources);
        return _settings;
    }

    internal static IReadOnlyList<PairedIdle> CandidatesFor(UiDataSources sources)
    {
        EnsureCache(sources);
        return _candidates;
    }

    private static void EnsureCache(UiDataSources sources)
    {
        if (ReferenceEquals(_cacheFor, sources)) return;
        _cacheFor = sources;
        var reader = sources.Records;
        _settings = PairedRecordReader.Settings(reader);
        try { _candidates = PairedRecordReader.Candidates(reader); }
        catch (Exception ex) { GD.PushWarning($"[Paired] killmove idle scan failed: {ex.Message}"); _candidates = []; }
    }

    internal static IPairedConditionFacts FactsFor(ActorCombat attacker, ActorCombat victim) =>
        new LivePairedFacts(attacker, victim);

    internal static IPairedConditionFacts FactsFor(ActorIdentity attacker, ActorIdentity victim) =>
        new LivePairedFacts(attacker, victim);

    internal static bool TryPlayBoth(ActorCombat attacker, ActorCombat victim, PairedChoice choice, PairedSession session)
    {
        if (attacker is null || victim is null || choice?.AttackerIdle is null) return false;
        return TryPlayBoth(attacker.Identity, victim.Identity, choice, session);
    }

    internal static bool TryPlayBoth(ActorIdentity attacker, ActorIdentity victim, PairedChoice choice, PairedSession session)
    {
        if (attacker is null || victim is null || choice?.AttackerIdle is null) return false;
        var attackerNode = attacker.Node;
        var victimNode = victim.Node;
        if (!CanPair(attackerNode) || !CanPair(victimNode)) return false;
        var attackerModel = ModelOfNode(attackerNode);
        var victimModel = ModelOfNode(victimNode);
        if (attackerModel is null || victimModel is null) return false;
        var attackerClip = ClipFor(choice.AttackerIdle, SkeletonOf(attackerModel));
        if (attackerClip is null) return false;
        var victimIdle = choice.VictimIdle;
        var victimClip = victimIdle is null ? null : ClipFor(victimIdle, SkeletonOf(victimModel));
        if (victimIdle is not null && victimClip is null) return false;
        Align(attackerNode!, victimNode!, SettingsForCurrent());
        StopWalkers(attackerNode!, victimNode!);
        PlayClip(attackerNode!, attackerModel, choice.AttackerIdle, attackerClip);
        if (victimIdle is not null) PlayClip(victimNode!, victimModel, victimIdle, victimClip!);
        return true;
    }

    private static bool CanPair(Node3D? node) =>
        node is not null && GodotObject.IsInstanceValid(node) && node.IsInsideTree() && !PairedKillMoveHost.Reserved(node);

    internal static void Begin(ActorCombat attacker, ActorCombat victim, PairedSession session) =>
        Begin(attacker.Identity, victim.Identity, session);

    internal static void Begin(ActorIdentity attacker, ActorIdentity victim, PairedSession session)
    {
        ActiveSessions.Add(session);
        var attackerNode = attacker.Node;
        var victimNode = victim.Node;
        if (attackerNode is not null) ActorCombat._pairedByPuppet[attackerNode] = session;
        if (victimNode is not null) ActorCombat._pairedByPuppet[victimNode] = session;
        session.CompletedNow += OnSessionCompleted;
        session.CancelledNow += OnSessionCancelled;
        if (InvolvesPlayer(session)) LockPlayer();
        FreezePuppets(attackerNode, victimNode);
    }

    internal static void End(PairedSession session, bool cancelled, string? reason)
    {
        if (session is null || !session.Locked) return;
        if (cancelled) session.Cancel(reason ?? "cancelled");
        else session.CompleteNow();
        Cleanup(session);
    }

    internal static bool ClipsPlaying(Node3D attackerNode, Node3D victimNode)
    {
        return ClipActiveOn(attackerNode) || ClipActiveOn(victimNode);
    }

    private static bool ClipActiveOn(Node3D? puppet)
    {
        var model = ModelOfNode(puppet);
        return model?.GetNodeOrNull<ActorIdlePlayback>(ActorIdlePlayback.NodeName)?.Active == true;
    }

    private static void OnSessionCompleted(PairedSession session)
    {
        Cleanup(session);
        CommitDamage(session);
        GD.Print($"[Paired] {session.AttackerKey} -> {session.VictimKey}: killmove {session.Choice.AttackerIdle.Key} completed.");
    }

    private static void OnSessionCancelled(PairedSession session)
    {
        Cleanup(session);
        GD.Print($"[Paired] {session.AttackerKey} -> {session.VictimKey}: cancelled ({session.CancelReason}); no damage committed.");
    }

    private static void Cleanup(PairedSession session)
    {
        if (!ActiveSessions.Remove(session)) return;
        RemoveSessionEntries(ActorCombat._pairedByPuppet, session);
        var attackerNode = ActorCombat.NodeOf(session.AttackerKey);
        var victimNode = ActorCombat.NodeOf(session.VictimKey);
        StopModelIdle(attackerNode);
        StopModelIdle(victimNode);
        if (InvolvesPlayer(session)) UnlockPlayer();
        session.CompletedNow -= OnSessionCompleted;
        session.CancelledNow -= OnSessionCancelled;
    }

    public static int RemoveSessionEntries<TNode>(Dictionary<TNode, PairedSession> map, PairedSession session)
        where TNode : notnull
    {
        if (map.Count == 0) return 0;
        List<TNode>? toRemove = null;
        foreach (var kvp in map)
        {
            if (ReferenceEquals(kvp.Value, session))
            {
                toRemove ??= [];
                toRemove.Add(kvp.Key);
            }
        }
        if (toRemove is null) return 0;
        for (int i = 0; i < toRemove.Count; i++) map.Remove(toRemove[i]);
        return toRemove.Count;
    }

    private static void StopModelIdle(Node3D? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        var model = ModelOfNode(puppet);
        if (model is not null && GodotObject.IsInstanceValid(model)) ActorIdlePlayback.Stop(model);
        if (model != puppet && GodotObject.IsInstanceValid(puppet)) ActorIdlePlayback.Stop(puppet);
    }

    private static void CommitDamage(PairedSession session)
    {
        var pending = session.Choice.PendingDamage;
        if (!double.IsFinite(pending) || pending <= 0) return;
        var victimNode = ActorCombat.NodeOf(session.VictimKey);
        var attackerNode = ActorCombat.NodeOf(session.AttackerKey);
        if (victimNode is null || attackerNode is null) return;
        if (ActorCombat.Of(victimNode) is { } victimCombat)
        {
            var attackerIdentity = ActorRegistry.Find(session.AttackerKey);
            victimCombat.Damage((float)Math.Min(pending, float.MaxValue), attackerIdentity, null, new ActorDamageSpec { Channels = session.Choice.Channels });
            return;
        }
        if (PlayerHealth.Target is PlayerVitalsTarget vitals)
            vitals.Hit(pending, session.Choice.Kind == PairedTriggerKind.ExplicitIdle ? DamageSource.Other : DamageSource.Melee, session.Choice.Channels);
        else if (PlayerHealth.Target is { } targetVitals)
            targetVitals.Change(TrackedActorValue.Health, -pending);
    }

    private static bool InvolvesPlayer(PairedSession session) =>
        ActorRegistry.Player is { } player && (player.RefKey == session.AttackerKey || player.RefKey == session.VictimKey);

    private static Node3D? ModelOf(ActorCombat combat)
    {
        var puppet = combat.GetParent() as Node3D;
        return ModelOfNode(puppet);
    }

    internal static Node3D? ModelOfNode(Node3D? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return null;
        return puppet.GetNodeOrNull<Node3D>("Body/Model") ?? puppet;
    }

    internal static string SkeletonOf(Node3D model)
    {
        var puppet = model;
        while (puppet is not null && puppet.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString().Length == 0)
            puppet = puppet.GetParent() as Node3D;
        if (puppet is not null && puppet.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString() is { Length: > 0 } entry) return entry;
        var ancestor = model.GetParent() as Node3D;
        while (ancestor is not null)
        {
            if (ancestor.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString() is { Length: > 0 } found) return found;
            ancestor = ancestor.GetParent() as Node3D;
        }
        return ActorRigAssembly.HumanSkeletonEntry;
    }

    private static Animation? ClipFor(PairedIdle idle, string skeletonEntry)
    {
        var entry = ActorIdleClip.Entry(idle.AnimationFile);
        return entry is null ? null : ClipAt(entry, skeletonEntry);
    }

    internal static Animation? ClipAt(string entry, string skeletonEntry)
    {
        if (NpcIdle.LoadClip(entry) is { } clip) return clip;
        if (ToolPaths.Fallout4Root() is { } install)
        {
            string dataDir = System.IO.Path.Combine(install, "Data");
            GameLoader.EnsureAssetRoots(dataDir);
            NpcIdle.Ensure([(entry, false)], skeletonEntry, dataDir, System.IO.Path.GetTempPath());
        }
        return NpcIdle.LoadClip(entry);
    }

    private static void PlayClip(Node3D puppet, Node3D model, PairedIdle idle, Animation clip)
    {
        var entry = ActorIdleClip.Entry(idle.AnimationFile) ?? string.Empty;
        ActorIdlePlayback.Play(model, entry, clip, static () => false);
        if (idle.AnimationEvent is { Length: > 0 } clipEvent)
        {
            if (puppet is PlayerController player && player.AnimationBridge is { IsUsingBehavior: true } bridge) bridge.SendEvent(clipEvent);
            var events = NpcAnimationEvents.Ensure(model);
            if (events.GetParent() is Node3D host)
            {
                if (ActorRegistry.Find(host.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString()) is { } identity)
                    ScriptRuntimeAccess.Of(host)?.AnimationEvents.Dispatch(identity.RefKey, clipEvent);
                else if (host is PlayerController) events.Raise(clipEvent);
            }
            events.EmitSignal(NpcAnimationEvents.SignalName.AnimationEvent, clipEvent);
        }
    }

    internal static PairedSettings SettingsForCurrent()
    {
        var sources = OpenCommonwealth.UI.UiRecordSources.Current();
        return sources is null ? PairedSettings.Empty : SettingsFor(sources);
    }

    private static void Align(Node3D attackerNode, Node3D victimNode, PairedSettings settings)
    {
        var separation = settings.SeparationMeters ?? Math.Max(0.3, attackerNode.GlobalPosition.DistanceTo(victimNode.GlobalPosition));
        var a = attackerNode.GlobalPosition;
        var v = victimNode.GlobalPosition;
        var result = PairedAlignment.Align(
            new System.Numerics.Vector3((float)a.X, (float)a.Y, (float)a.Z),
            new System.Numerics.Vector3((float)v.X, (float)v.Y, (float)v.Z),
            -attackerNode.GlobalRotation.Y,
            -victimNode.GlobalRotation.Y,
            separation);
        attackerNode.GlobalPosition = new Vector3(result.AttackerPosition.X, result.AttackerPosition.Y, result.AttackerPosition.Z);
        Face(attackerNode, -(float)result.AttackerYaw);
        Face(victimNode, -(float)result.VictimYaw);
    }

    private static void Face(Node3D node, float yawRadians)
    {
        var rotation = node.GlobalRotation;
        node.GlobalRotation = new Vector3(rotation.X, yawRadians, rotation.Z);
    }

    private static void StopWalkers(Node3D attackerNode, Node3D victimNode)
    {
        if (attackerNode.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } attackerWalker) attackerWalker.Stop();
        if (victimNode.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } victimWalker) victimWalker.Stop();
    }

    private static void FreezePuppets(Node3D? attackerNode, Node3D? victimNode)
    {
        Freeze(attackerNode);
        Freeze(victimNode);
    }

    private static void Freeze(Node3D? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        if (puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } walker) walker.Stop();
        NpcAnimation.StopCombatAction(puppet);
        if (puppet is PlayerController player)
        {
            player.CombatCoordinatorStopFireLoop();
            if (player.Weapons is { } weapons) weapons.Sheathe();
        }
    }

    private static void ForEachCameraRig(Node root, Action<CameraRig> action)
    {
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is CameraRig rig) action(rig);
            if (child.GetChildCount() > 0) ForEachCameraRig(child, action);
        }
    }

    private static void LockPlayer()
    {
        var locks = OpenCommonwealth.Services.Interaction.PlayerControlLock.Current;
        locks.Disable("PairedKillmove", OpenCommonwealth.Services.Interaction.PlayerControlMask.AllControls);
        if (ActorRegistry.Player?.Node is { } playerNode)
            ForEachCameraRig(playerNode, rig => rig.EnterDialogue(playerNode));
    }

    private static void UnlockPlayer()
    {
        var locks = OpenCommonwealth.Services.Interaction.PlayerControlLock.Current;
        locks.Enable("PairedKillmove", OpenCommonwealth.Services.Interaction.PlayerControlMask.AllControls);
        if (ActorRegistry.Player?.Node is Node3D playerNode)
            ForEachCameraRig(playerNode, static rig => rig.ExitTransient());
    }

    private sealed class LivePairedFacts(ActorIdentity attacker, ActorIdentity victim) : IPairedConditionFacts
    {
        internal LivePairedFacts(ActorCombat attackerCombat, ActorCombat victimCombat) : this(attackerCombat.Identity, victimCombat.Identity) { }
        public double? Level(PairedRole role) => ActorOf(role) is { } actor ? LevelOf(actor) : null;

        public bool? HasKeyword(PairedRole role, string keywordKey)
        {
            if (ActorOf(role) is not { } actor || string.IsNullOrWhiteSpace(keywordKey)) return null;
            if (actor.Kind == ActorKind.Npc)
            {
                try { return RadicleFormLookup.Keywords(actor.NpcKey)?.Contains(keywordKey) ?? null; }
                catch { return null; }
            }
            if (actor.Kind == ActorKind.Player)
            {
                try { return RadicleFormLookup.Keywords(actor.RefKey)?.Contains(keywordKey) ?? null; }
                catch { return null; }
            }
            return null;
        }

        public bool? IsForm(PairedRole role, string formKey)
        {
            if (ActorOf(role) is not { } actor || string.IsNullOrWhiteSpace(formKey)) return null;
            return string.Equals(actor.NpcKey, formKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(actor.RefKey, formKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(actor.BaseKey, formKey, StringComparison.OrdinalIgnoreCase);
        }

        public bool? IsRace(PairedRole role, string raceKey)
        {
            if (ActorOf(role) is not { } actor || string.IsNullOrWhiteSpace(raceKey)) return null;
            if (actor.Kind == ActorKind.Player) return null;
            if (!GameLoader.TryParseKey(actor.NpcKey, out var npcKey)) return null;
            try
            {
                var read = PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npcKey).Race, out var race, _ => { });
                return read && race is { } raceForm ? string.Equals(RecordKey.Format(raceForm), raceKey, StringComparison.OrdinalIgnoreCase) : null;
            }
            catch { return null; }
        }

        public double? Global(string globalKey)
        {
            if (string.IsNullOrWhiteSpace(globalKey)) return null;
            try { return RadicleFormLookup.GlobalValue(globalKey); }
            catch { return null; }
        }

        public int? Sex(PairedRole role)
        {
            if (ActorOf(role) is not { } actor) return null;
            try { return SexOf(actor); }
            catch { return null; }
        }

        private static int? SexOf(ActorIdentity actor)
        {
            if (actor.Kind == ActorKind.Player)
            {
                var readPlayer = PlayRecordAccess.TryReadRecords(records => RadiclePackageSource.LivePlayerSex(records.Environment), out var playerSex, _ => { });
                return readPlayer ? playerSex : null;
            }
            if (actor.Kind != ActorKind.Npc || !GameLoader.TryParseKey(actor.NpcKey, out var npcKey)) return null;
            var readNpc = PlayRecordAccess.TryReadRecords(records => NpcSexOf(records, npcKey), out var sex, _ => { });
            return readNpc ? sex : null;
        }

        private static int? NpcSexOf(RecordSource records, Radicle.Interop.FormKey npcKey)
        {
            if (records.Winner(npcKey) is not { } record || records.Info(record).Signature != "NPC_") return null;
            return BakerRecordFacts.NpcVisual(records, record, 1, 0).Female ? 1 : 0;
        }

        private ActorIdentity? ActorOf(PairedRole role)
        {
            if (role == PairedRole.Target) return victim;
            if (role == PairedRole.Reference) return ActorRegistry.Player;
            return attacker;
        }

        private static double? LevelOf(ActorIdentity actor)
        {
            if (actor.Kind == ActorKind.Player) return PlayerLevelSource.Current;
            return ActorCombat.Of(actor.Node)?.State.ResolvedLevel;
        }
    }
}
