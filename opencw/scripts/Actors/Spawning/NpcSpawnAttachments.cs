using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Navigation;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcSpawnAttachments
{
    private static readonly string[] SwapWatcherNames = { nameof(EyeBehaviorController), nameof(ActorIkModifier), NpcStrandHair.NodeName };
    private static bool _deferredDialogueWarm;

    static NpcSpawnAttachments()
    {
        EngineLiveState.WorldStreamingEnded += FlushDeferredDialogueWarm;
        PrewarSanctuary.LoadingOverlayHidden += FlushDeferredDialogueWarm;
    }

    private static void FlushDeferredDialogueWarm()
    {
        if (!_deferredDialogueWarm || EngineLiveState.IsWorldStreaming || PrewarSanctuary.IsLoadingOverlayVisible) return;
        _deferredDialogueWarm = false;
        if (GameLoader.HasLoadOrder) PlayRecordAccess.TryReadRecords(NpcDialogue.Warm);
    }

    internal static void WarmDialogue()
    {
        if (!GameLoader.HasLoadOrder) return;
        if (EngineLiveState.IsWorldStreaming || PrewarSanctuary.IsLoadingOverlayVisible) _deferredDialogueWarm = true;
        else PlayRecordAccess.TryReadRecords(NpcDialogue.Warm);
    }

    internal static bool ReevaluatePackage(string refKey) => ReevaluatePackage(refKey, resetAi: false);

    internal static bool ReevaluatePackage(string refKey, bool resetAi)
    {
        if (ActorRegistry.Find(refKey)?.Node is not { } node || !GodotObject.IsInstanceValid(node)
            || node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is not { } runner)
            return OffscreenSimulation.Evaluate(refKey, resetAi);
        runner.EvaluatePackage(resetAi);
        return true;
    }

    internal static void AttachFollowersAndCombat(Node3D puppet, ActorIdentity identity, NavProfile? profile)
    {
        CompanionFollower.Attach(puppet, identity, profile);
        if (NpcCombatDriver.Attach(puppet, identity, profile) is { } driver
            && puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { } detection)
            driver.Brain.TargetLost += detection.ClearAggro;
    }

    internal static void AttachVisuals(Node3D puppet, ulong seed)
    {
        NpcSpawnDiagnostics.AttachVisuals(puppet, seed);
        puppet.AddToGroup("cloth_colliders");
    }

    /* Constraint: the eye and hair nodes hold references to the old meshes, so they leave the tree before the meshes do. */
    internal static bool SwapMeshes(Node3D puppet, Node3D donor, ulong seed)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(donor)) return false;
        if (FindFirstChild<Skeleton3D>(puppet) is not { } skeleton
            || FindFirstChild<Skeleton3D>(donor) is not { } source) return false;
        for (int i = 0; i < SwapWatcherNames.Length; i++)
        {
            if (puppet.GetNodeOrNull(SwapWatcherNames[i]) is { } watcher)
            {
                puppet.RemoveChild(watcher);
                watcher.QueueFree();
            }
        }
        for (int i = skeleton.GetChildCount() - 1; i >= 0; i--)
        {
            if (skeleton.GetChild(i) is MeshInstance3D worn)
            {
                skeleton.RemoveChild(worn);
                worn.QueueFree();
            }
        }
        int sourceIndex = 0;
        while (sourceIndex < source.GetChildCount())
        {
            if (source.GetChild(sourceIndex) is MeshInstance3D mesh)
            {
                mesh.Owner = null;
                source.RemoveChild(mesh);
                skeleton.AddChild(mesh);
            }
            else
                sourceIndex++;
        }
        ActorRigAssembly.AddMissingSkinBones(skeleton);
        AttachVisuals(puppet, seed);
        NpcSpawnCellSession.ApplyLighting(puppet);
        ActorFaceExpression.Reapply(puppet);
        return true;
    }

    private static T? FindFirstChild<T>(Node parent) where T : Node
    {
        for (int i = 0, count = parent.GetChildCount(); i < count; i++)
            if (parent.GetChild(i) is T found) return found;
        return null;
    }

    internal static ActorIdentity? AttachCombat(Node3D puppet, string name, string npcKey, RadicleKey key, ActorLevelResult level, ulong seed, string? refKey = null)
    {
        var identity = ActorRegistry.Register(puppet, ActorKind.Npc);
        if (identity == null) return null;
        var state = NpcSpawnStats.BuildState(npcKey, key, level, seed, refKey);
        state.WornReader = () => PlayerDamageResistanceService.NpcWornProfile(identity.RefKey, npcKey, state.LootLevel(PlayerLevelSource.Current));
        if (state.LevelUnresolved is { } why && NpcLeveledResolver.MarkStub(npcKey))
            GD.Print($"[NpcSpawn] {name} ({npcKey}): stub, level {state.StateLevel} stands in; {why}.");
        if (state.Health == null && NpcLeveledResolver.MarkStub("health:" + npcKey))
            GD.Print($"[NpcSpawn] {name} ({npcKey}): stub, health is unset and the NPC_ cannot be damaged; its calculated health or its Essential/Protected/Invulnerable flags are not proven (templated, level multiplier, unproven level, no DNAM or an unread ACBS).");
        state.AliasEssential = () => ActorCombat.AliasEssentialReader?.Invoke(identity.RefKey);
        if (PlayRecordAccess.TryReadRecords(records => LegendaryTemplates.IsLegendary(new RadicleRecordReader(records), npcKey, identity.RefKey,
                (form, keyword) => EngineLiveState.Store.Keywords?.Changed(form, keyword)), out var isLegendary))
            state.IsLegendary = isLegendary;
        var combat = ActorCombat.Attach(puppet, identity, state);
        var detection = ActorDetection.Attach(puppet, identity, combat);
        detection.Relations ??= AttackOnSightRelations.Live;
        NpcAggroRadius.Attach(puppet, detection);
        NpcInjuries.Attach(puppet, detection);
        ActorPerception.Attach(puppet, identity, combat);
        return identity;
    }

    internal static (NpcClipSet Clips, string Skeleton) PrepareClips(Node3D puppet, string idleMeta, string clipsMeta, string skeletonMeta) =>
        NpcSpawnDiagnostics.PrepareClips(puppet, idleMeta, clipsMeta, skeletonMeta);

    internal static void RecordAnimation(Node3D puppet, string npcKey, NpcClipSet clips, string skeleton, bool locomotion, bool idlePlayer) =>
        NpcSpawnDiagnostics.RecordAnimation(puppet, npcKey, clips, skeleton, locomotion, idlePlayer);

    internal static ushort SpawnLevel => PlayerLevelSource.Current;

    internal static void ResetAnimationLedger() => NpcSpawnDiagnostics.ResetAnimationLedger();

    internal static void UnbindCellPuppets(Node cellRoot) => NpcSpawnDiagnostics.UnbindCellPuppets(cellRoot);

    internal static void BindCellPuppets(Node cellRoot, Node3D puppets) => NpcSpawnDiagnostics.BindCellPuppets(cellRoot, puppets);
}
