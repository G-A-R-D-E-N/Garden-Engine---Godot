using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Placement;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class NpcPuppetSpawner
{
    public const string MarkerGroup = NpcPuppetMeta.MarkerGroup;
    public const string PuppetsName = NpcPuppetMeta.PuppetsName;
    public const string MarkerMeta = NpcPuppetMeta.MarkerMeta;
    public const string IdleMeta = NpcPuppetMeta.IdleMeta;
    public const string ClipsMeta = NpcPuppetMeta.ClipsMeta;
    public const string SkeletonMeta = NpcPuppetMeta.SkeletonMeta;
    public const string StubsMeta = NpcPuppetMeta.StubsMeta;
    public const string DynamicMeta = NpcPuppetMeta.DynamicMeta;
    public const string ResolvedMeta = NpcPuppetMeta.ResolvedMeta;
    public const string RefKeyMeta = NpcPuppetMeta.RefKeyMeta;
    public const string EnabledMeta = NpcPuppetMeta.EnabledMeta;
    public const string AliveMeta = NpcPuppetMeta.AliveMeta;
    public const string BaseKeyMeta = NpcPuppetMeta.BaseKeyMeta;
    public const string BaseNameMeta = NpcPuppetMeta.BaseNameMeta;
    private const string BaseTypeMeta = "fo4_base_type";
    private const string ChosenScriptsMeta = "fo4_chosen_scripts_npc";

    private static readonly ConditionalWeakTable<Node3D, Node3D> Spawned = new();
    private static readonly ConditionalWeakTable<Node3D, StrongBox<bool>> Applied = new();
    private static bool _deferredDialogueWarm;

    static NpcPuppetSpawner()
    {
        WorldspaceStreamer.LoadingModeEnded += FlushDeferredDialogueWarm;
    }

    private static void FlushDeferredDialogueWarm()
    {
        if (!_deferredDialogueWarm) return;
        _deferredDialogueWarm = false;
        if (GameLoader.HasLoadOrder) NpcDialogue.Warm(GameLoader.Records);
    }

    public static Func<string, ushort, ulong, string?>? LeveledPick
    {
        get => NpcLeveledResolver.LeveledPick;
        set => NpcLeveledResolver.LeveledPick = value;
    }

    internal static Func<RadicleKey, ushort, ulong, Radicle.Interop.LeveledPickOutcome?> LeveledPickRead
    {
        get => NpcLeveledResolver.LeveledPickRead;
        set => NpcLeveledResolver.LeveledPickRead = value;
    }

    internal static Func<RadicleKey, ActorLevelResult> LevelRead
    {
        get => NpcSpawnStats.LevelRead;
        set => NpcSpawnStats.LevelRead = value;
    }

    internal static Func<RadicleKey, float?> HealthRead
    {
        get => NpcSpawnStats.HealthRead;
        set => NpcSpawnStats.HealthRead = value;
    }

    internal static Func<RadicleKey, float?> ResistanceRead
    {
        get => NpcSpawnStats.ResistanceRead;
        set => NpcSpawnStats.ResistanceRead = value;
    }

    internal static Action<string> ResistanceLog
    {
        get => NpcSpawnStats.ResistanceLog;
        set => NpcSpawnStats.ResistanceLog = value;
    }

    internal static Func<RadicleKey, ActorProtection?> ProtectionRead
    {
        get => NpcSpawnStats.ProtectionRead;
        set => NpcSpawnStats.ProtectionRead = value;
    }

    internal static Func<RadicleKey, ushort, ulong, NavProfile?> ProfileRead
    {
        get => NpcSpawnStats.ProfileRead;
        set => NpcSpawnStats.ProfileRead = value;
    }

    internal static Func<RadicleKey, string?> DisplayNameRead
    {
        get => NpcSpawnStats.DisplayNameRead;
        set => NpcSpawnStats.DisplayNameRead = value;
    }

    public static string ScenePath(RadicleKey key, ulong seed) => NpcRigSharing.SeededPath(key, seed);

    public static bool IsEnabled(Node puppet) => NpcPuppetMeta.IsEnabled(puppet);

    public static bool IsAlive(Node puppet) => NpcPuppetMeta.IsAlive(puppet);

    public static ulong SeedFor(string placedRefKey) => NpcPuppetMeta.SeedFor(placedRefKey);

    internal static ushort SpawnLevel => PlayerLevelSource.Current;

    public static int PendingBakeCount => NpcBakeQueue.PendingCount;

    public static int SpawnAll(Node cellRoot)
    {
        ResetBakeState();
        return SpawnCell(cellRoot);
    }

    public static void ResetBakeState()
    {
        NpcBakeQueue.Reset();
        NpcRigSharing.Reset();
        NpcSpawnStats.Reset();
        NpcAnimationLedger.Reset();
        NpcRigBaker.Reset();
    }

    public static int SpawnCell(Node cellRoot, bool deferBakes = false)
    {
        try { return SpawnCellCore(cellRoot, deferBakes); }
        catch (Exception ex)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Actors, ex);
            throw;
        }
    }

    private static int SpawnCellCore(Node cellRoot, bool deferBakes)
    {
        if (cellRoot.IsInsideTree()) CompanionCarry.Ensure(cellRoot.GetTree(), Build);
        var markers = new List<Node3D>();
        NpcSpawnDiagnostics.CollectMarkers(cellRoot, markers, MarkerGroup);
        NpcLeveledResolver.ResolveLeveled(markers, SpawnLevel, BaseTypeMeta, BaseKeyMeta, RefKeyMeta, ChosenScriptsMeta);
        if (markers.Count == 0) EngineLiveState.Readiness.Ready(Subsystem.Actors);
        if (markers.Count == 0 || cellRoot.HasNode(PuppetsName)) return 0;
        EngineLiveState.Readiness.Pending(Subsystem.Actors);
        NpcRigSharing.CleanLegacy();

        var puppets = new Node3D { Name = PuppetsName };
        cellRoot.AddChild(puppets);
        int queued = NpcBakeQueue.PendingCount;
        int spawned = markers.Count(marker =>
        {
            var puppet = Spawn(marker, puppets, deferBakes);
            NpcSpawnDiagnostics.TraceMarker(marker, puppet, NpcBakeQueue.IsQueued(marker), RefKeyMeta, BaseKeyMeta, BaseTypeMeta, ResolvedMeta);
            return puppet != null;
        });
        int pending = Math.Max(0, NpcBakeQueue.PendingCount - queued);
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Actors).State == ReadyState.Pending) EngineLiveState.Readiness.Ready(Subsystem.Actors);
        NpcSpawnAttachments.BindCellPuppets(cellRoot, puppets);
        GD.Print($"[NpcSpawn] {spawned} of {markers.Count} NPC marker(s) spawned, {pending} queued for a bake.");
        return spawned;
    }

    public static int DespawnAll(Node cellRoot)
    {
        if (cellRoot.GetNodeOrNull(PuppetsName) is not { } puppets) return 0;
        CompanionCarry.Rescue(puppets, false);
        int count = puppets.GetChildCount();
        cellRoot.RemoveChild(puppets);
        puppets.QueueFree();
        if (cellRoot.GetNodeOrNull(NpcCrowdBudget.NodeName) is { } budget)
        {
            cellRoot.RemoveChild(budget);
            budget.QueueFree();
        }
        return count;
    }

    public static Node3D? Spawn(Node3D marker, Node puppetParent, bool deferBakes = false)
    {
        NpcBakeQueue.ResetLastFailure();
        try
        {
            bool enabled = ActorEnableState.IsEnabled(marker);
            Applied.AddOrUpdate(marker, new StrongBox<bool>(enabled));
            if (!enabled || CompanionCarry.SkipsMarker(marker.GetMeta(RefKeyMeta, "").AsString())) return null;
            var puppet = SpawnCore(marker, puppetParent, deferBakes);
            if (puppet != null)
            {
                Spawned.AddOrUpdate(marker, puppet);
                NpcBakeQueue.ResetRetry(marker.GetMeta(BaseKeyMeta, "").AsString());
                NpcPuppetMeta.NotifyPuppetSpawned(puppet);
            }
            else if (NpcBakeQueue.LastFailedKey is { } failedKey)
            {
                EngineLiveState.Readiness.Fail(Subsystem.Actors, new InvalidOperationException($"{marker.Name}: no puppet, the rig for {failedKey} could not be built"));
                RetrySpawn(marker, failedKey);
            }
            return puppet;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] {marker.Name}: {ex}");
            EngineLiveState.Readiness.Fail(Subsystem.Actors, ex);
            RetrySpawn(marker, null);
            return null;
        }
    }

    private static void RetrySpawn(Node3D marker, string? failedKey) =>
        NpcBakeQueue.RetrySpawn(marker, failedKey, marker.GetMeta(BaseKeyMeta, "").AsString(), TryPumpMarker);

    public static int Sync(Node3D marker)
    {
        bool enabled = ActorEnableState.IsEnabled(marker);
        bool? appliedEnabled = Applied.TryGetValue(marker, out var applied) ? applied.Value : null;
        var existingPuppet = PuppetOf(marker);
        bool isQueued = NpcBakeQueue.IsQueued(marker);
        var action = NpcSpawnSyncPlan.Decide(appliedEnabled, existingPuppet != null, isQueued, enabled);
        if (action == SpawnSyncAction.None)
        {
            Applied.AddOrUpdate(marker, new StrongBox<bool>(enabled));
            return 0;
        }
        if (action == SpawnSyncAction.Spawn)
        {
            var puppets = PuppetsFor(marker) ?? NpcSpawnDiagnostics.EnsurePuppetsContainer(marker, PuppetsName);
            if (puppets is null) return 0;
            var spawned = Spawn(marker, puppets, true);
            return spawned != null || NpcBakeQueue.IsQueued(marker) ? 1 : 0;
        }
        Applied.AddOrUpdate(marker, new StrongBox<bool>(false));
        if (existingPuppet is null) return 0;
        Despawn(existingPuppet);
        return 1;
    }

    internal static void PumpBakes() => NpcBakeQueue.Pump(TryPumpMarker);

    private static bool TryPumpMarker(Node3D marker)
    {
        if (!GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree() || PuppetOf(marker) != null
            || PuppetsFor(marker) is not { } puppets) return false;
        Spawn(marker, puppets);
        return true;
    }

    internal static bool NeedsBake(string npcKey, ulong seed) => NpcBakeQueue.NeedsBake(npcKey, seed);

    public static Node3D? PuppetOf(Node3D marker) =>
        Spawned.TryGetValue(marker, out var puppet) && GodotObject.IsInstanceValid(puppet) && puppet.IsInsideTree() ? puppet : null;

    public static Node? PuppetsFor(Node3D marker) => NpcSpawnDiagnostics.PuppetsFor(marker, PuppetsName);

    public static void Despawn(Node3D puppet)
    {
        puppet.GetParent()?.RemoveChild(puppet);
        puppet.QueueFree();
    }

    private static Node3D? SpawnCore(Node3D marker, Node puppetParent, bool deferBakes)
    {
        string baseType = marker.GetMeta(BaseTypeMeta, "").AsString();
        string baseKey = marker.GetMeta(BaseKeyMeta, "").AsString();
        string refKey = marker.GetMeta(RefKeyMeta, marker.GetPath().ToString()).AsString();
        if (NpcLeveledResolver.ChoiceOf(baseType, baseKey, refKey, SpawnLevel) is not { } choice)
        {
            GD.Print($"[NpcSpawn] {marker.Name}: leveled list {baseKey} gave no NPC_ at level {SpawnLevel}; no puppet.");
            return null;
        }
        string npcKey = choice.NpcKey;
        baseType = choice.BaseType;
        if (baseType != "Npc")
        {
            GD.Print($"[NpcSpawn] {marker.Name}: stub, base type '{baseType}' ({baseKey}) is not a plain NPC_; no puppet.");
            return null;
        }
        if (!marker.IsInsideTree() || !puppetParent.IsInsideTree())
        {
            GD.PrintErr($"[NpcSpawn] {marker.Name}: the marker and the puppet parent must both be in the tree; no puppet.");
            return null;
        }

        ulong seed = SeedFor(refKey);
        if (deferBakes && NeedsBake(npcKey, seed))
        {
            NpcBakeQueue.Enqueue(marker, TryPumpMarker);
            return null;
        }
        var puppet = Build(npcKey, baseKey, refKey, seed, marker.Name, puppetParent, marker.GlobalTransform, false);
        puppet?.SetMeta(MarkerMeta, marker.GetPath());
        return puppet;
    }

    internal static Node3D? Build(string npcKey, string baseKey, string refKey, ulong seed, string name, Node puppetParent,
                                  Transform3D at, bool dynamic)
    {
        if (!GameLoader.TryParseKey(npcKey, out var key) || Path.GetFileName(key.Plugin) != key.Plugin)
        {
            GD.PrintErr($"[NpcSpawn] {name}: base form key '{npcKey}' does not parse; no puppet.");
            return null;
        }
        var level = LevelOf(npcKey, key);
        if (NpcBakeQueue.AcquireRigScene(key, npcKey, seed, level.Level, dynamic)?.Instantiate<Node3D>() is not { } puppet) return null;

        try
        {
            puppet.Name = name;
            puppet.SetMeta(BaseKeyMeta, baseKey);
            puppet.SetMeta(RefKeyMeta, refKey);
            if (DisplayNameOf(npcKey, key) is { Length: > 0 } displayName) puppet.SetMeta(BaseNameMeta, displayName);
            if (npcKey != baseKey) puppet.SetMeta(ResolvedMeta, npcKey);
            if (dynamic) puppet.SetMeta(DynamicMeta, true);
            puppetParent.AddChild(puppet, true);
            puppet.GlobalTransform = at;
            NpcSpawnAttachments.AttachVisuals(puppet, seed);
            if (GameLoader.HasLoadOrder)
            {
                if (WorldspaceStreamer.AnyLoading) _deferredDialogueWarm = true;
                else NpcDialogue.Warm(GameLoader.Records);
            }
            var identity = NpcSpawnAttachments.AttachCombat(puppet, name, npcKey, key, level, seed);
            foreach (var stub in puppet.GetMeta(StubsMeta, "").AsString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                GD.Print($"[NpcSpawn] {name} ({npcKey}): stub, {stub}");
            var (clips, skeleton) = NpcSpawnAttachments.PrepareClips(puppet, IdleMeta, ClipsMeta, SkeletonMeta);
            NpcAnimationEvents.Ensure(puppet);
            ActorLighting.Apply(puppet, true);
            bool locomotion = NpcLocomotion.Attach(puppet, clips) != null;
            bool idlePlayer = !locomotion && NpcIdle.Attach(puppet, clips.Idle) != null;
            NpcSpawnAttachments.RecordAnimation(puppet, npcKey, clips, skeleton, locomotion, idlePlayer);
            if (identity != null)
            {
                var profile = NavProfileOf(npcKey, key, level.Level, seed);
                PackageRunner.Attach(puppet, identity, RadiclePackageSource.Instance, profile);
                CompanionFollower.Attach(puppet, identity, profile);
                NpcCombatDriver.Attach(puppet, identity, profile);
            }
            return puppet;
        }
        catch
        {
            if (GodotObject.IsInstanceValid(puppet)) puppet.Free();
            throw;
        }
    }

    public static bool ReevaluatePackage(string refKey)
    {
        if (ActorRegistry.Find(refKey)?.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is not { } runner) return false;
        runner.Reevaluate();
        return true;
    }

    internal static ActorState StateFor(string npcKey, RadicleKey key, ActorLevelResult level, ulong seed = 0) =>
        NpcSpawnStats.StateFor(npcKey, key, level, seed);

    internal static double? ResistanceFor(string npcKey) =>
        NpcSpawnStats.ResistanceFor(npcKey);

    internal static ActorLevelResult LevelOf(string npcKey, RadicleKey key) =>
        NpcSpawnStats.LevelOf(npcKey, key);

    /* Requires: main thread, and for the streamer this runs before PapyrusRuntime.AttachCell so the merged fo4_scripts metadata is seen by the attach. */
    public static void ResolveLeveled(Node cellRoot)
    {
        var markers = new List<Node3D>();
        NpcSpawnDiagnostics.CollectMarkers(cellRoot, markers, MarkerGroup);
        NpcLeveledResolver.ResolveLeveled(markers, SpawnLevel, BaseTypeMeta, BaseKeyMeta, RefKeyMeta, ChosenScriptsMeta);
    }

    internal static string? PickLeveledNpc(string listKey, ushort level, ulong seed) =>
        NpcLeveledResolver.PickLeveledNpc(listKey, level, seed);

    internal static NavProfile? NavProfileOf(string npcKey, RadicleKey key, ushort level, ulong seed) =>
        NpcSpawnStats.NavProfileOf(npcKey, key, level, seed);

    internal static string? DisplayNameOf(string npcKey, RadicleKey key) =>
        NpcSpawnStats.DisplayNameOf(npcKey, key);
}

public static class SpawnService
{
    public const string DynamicPrefix = "Dynamic:";

    private static long _next;

    public static Node3D? Place(string baseKey, Transform3D at, Node parent, ulong? seed = null)
    {
        if (!parent.IsInsideTree())
        {
            GD.PrintErr($"[Spawn] {baseKey}: the parent must be in the tree; nothing placed.");
            return null;
        }
        string token = DynamicPrefix + (++_next).ToString("X8", CultureInfo.InvariantCulture);
        try
        {
            return NpcPuppetSpawner.Build(baseKey, baseKey, token, seed ?? NpcPuppetSpawner.SeedFor(baseKey), token.Replace(':', '_'),
                parent, at, true);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Spawn] {baseKey}: {ex}");
            return null;
        }
    }

    public static void Remove(Node3D actor) => NpcPuppetSpawner.Despawn(actor);

    /* Requires: main thread. A sound marker's enable starts its looping sound (MQ101's air-raid siren) and its disable stops it; every other reference is ignored by the loop audio. */
    public static int SetEnabled(string refKey, bool enabled)
    {
        ActorEnableState.Set(refKey, enabled);
        RefLoopAudio.Apply(refKey, enabled);
        return Refresh(refKey);
    }

    public static void QueueEnabled(string refKey, bool enabled)
    {
        ActorEnableState.Set(refKey, enabled);
        ReferenceEnable.QueueActorRefresh(refKey, SyncActors);
    }

    internal static int SyncActors()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return 0;
        int changed = 0;
        foreach (var node in tree.GetNodesInGroup(NpcPuppetSpawner.MarkerGroup))
            if (node is Node3D marker && marker.IsInsideTree()) changed += NpcPuppetSpawner.Sync(marker);
        return changed;
    }

    public static int ClearEnabled(string refKey)
    {
        RefLoopAudio.Stop(refKey);
        return ActorEnableState.Clear(refKey) ? Refresh(refKey) : 0;
    }

    public static int Refresh(string? refKey = null)
    {
        ReferenceEnable.Refresh(refKey);
        return SyncActors();
    }
}
