using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth;

public static class NpcPuppetSpawner
{
    public const string MarkerGroup = NpcPuppetMeta.MarkerGroup;
    public const string PuppetsName = NpcPuppetMeta.PuppetsName;
    public const string MarkerMeta = NpcPuppetMeta.MarkerMeta;
    public const string AuthoredYawMeta = "fo4_authored_yaw";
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
    private const string OutfitMeta = "fo4_outfit";
    internal const string StartsDeadMeta = "fo4_starts_dead";

    private static readonly ConditionalWeakTable<Node3D, Node3D> Spawned = new();
    private static readonly ConditionalWeakTable<Node3D, StrongBox<bool>> AppliedEnable = new();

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

    internal static Func<RadicleKey, string?> DisplayNameRead
    {
        get => NpcSpawnStats.DisplayNameRead;
        set => NpcSpawnStats.DisplayNameRead = value;
    }

    public static string ScenePath(RadicleKey key, ulong seed) => NpcBakeQueue.SeededPath(key, seed);

    public static bool IsAlive(Node puppet) => NpcPuppetMeta.IsAlive(puppet);

    public static ulong SeedFor(string placedRefKey) => NpcPuppetMeta.SeedFor(placedRefKey);

    internal static ushort SpawnLevel => NpcSpawnAttachments.SpawnLevel;

    public static int PendingBakeCount => NpcBakeQueue.PendingCount;

    public static int SpawnAll(Node cellRoot) =>
        InteriorNpcSpawnPump.SpawnInterior(
            cellRoot,
            MarkerGroup,
            PuppetsName,
            SpawnLevel,
            BaseTypeMeta,
            BaseKeyMeta,
            RefKeyMeta,
            ResolvedMeta,
            ChosenScriptsMeta,
            Build,
            Spawn,
            static root =>
            {
                ResetBakeState();
                return SpawnCell(root);
            });

    public static void ResetBakeState()
    {
        NpcBakeQueue.Reset();
        NpcSpawnStats.Reset();
        NpcSpawnAttachments.ResetAnimationLedger();
        NpcRigBaker.Reset();
    }

    public static int SpawnCell(Node cellRoot, bool deferBakes = false) =>
        NpcSpawnCellSession.SpawnCell(
            cellRoot,
            deferBakes,
            MarkerGroup,
            PuppetsName,
            SpawnLevel,
            BaseTypeMeta,
            BaseKeyMeta,
            RefKeyMeta,
            ResolvedMeta,
            Build,
            Spawn,
            DeferMarker);

    public static int DespawnAll(Node cellRoot) =>
        NpcSpawnCellSession.DespawnAll(cellRoot, PuppetsName);

    public static Node3D? Spawn(Node3D marker, Node puppetParent, bool deferBakes = false)
    {
        NpcBakeQueue.ResetLastFailure();
        try
        {
            bool enabled = NpcSpawnCellSession.IsMarkerEnabled(marker);
            AppliedEnable.AddOrUpdate(marker, new StrongBox<bool>(enabled));
            if (!enabled || NpcSpawnCellSession.SkipsMarker(marker.GetMeta(RefKeyMeta, "").AsString())) return null;
            var puppet = SpawnCore(marker, puppetParent, deferBakes);
            if (puppet != null)
            {
                Spawned.AddOrUpdate(marker, puppet);
                NpcBakeQueue.ResetRetry(marker.GetMeta(BaseKeyMeta, "").AsString());
                NpcPuppetMeta.NotifyPuppetSpawned(puppet);
            }
            else if (NpcBakeQueue.LastFailedKey is { } failedKey)
            {
                NpcSpawnCellSession.FailActorReadiness($"{marker.Name}: no puppet, the rig for {failedKey} could not be built");
                RetrySpawn(marker, failedKey);
            }
            return puppet;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] {marker.Name}: {ex}");
            NpcSpawnCellSession.FailActorReadiness(ex);
            RetrySpawn(marker, null);
            return null;
        }
    }

    private static void RetrySpawn(Node3D marker, string? failedKey) =>
        NpcBakeQueue.RetrySpawn(marker, failedKey, marker.GetMeta(BaseKeyMeta, "").AsString(), TryPumpMarker);

    internal static string? OutfitFor(Node context, string refKey) => ScriptRuntimeAccess.Of(context)?.ActorRuntimeOverlay.OutfitOf(refKey);

    public static int Sync(Node3D marker)
    {
        if (PuppetOf(marker) is { } puppet) NpcMovementStyle.RestyleIfOutdated(puppet);
        return Redress(marker) ? 1 : NpcSpawnCellSession.Sync(
            marker,
            PuppetsName,
            AppliedEnable.TryGetValue(marker, out var applied) ? applied.Value : null,
            PuppetOf(marker),
            value => AppliedEnable.AddOrUpdate(marker, new StrongBox<bool>(value)),
            PuppetsFor,
            Spawn,
            Despawn);
    }

    private static bool Redress(Node3D marker, bool mayBake = false)
    {
        if (PuppetOf(marker) is not { } puppet) return false;
        string refKey = puppet.GetMeta(RefKeyMeta, "").AsString();
        var outfit = OutfitFor(marker, refKey);
        if (!NpcOutfitSwap.NeedsRedress(NpcSpawnCellSession.IsMarkerEnabled(marker), puppet.GetMeta(OutfitMeta, "").AsString(), outfit)) return false;
        string npcKey = NpcPuppetMeta.BaseKeyOf(puppet);
        if (!NpcSpawnCellSession.TryParseNpcKey(npcKey, puppet.Name, out var key)) return false;
        ulong seed = SeedFor(refKey);
        if ((!mayBake || !NpcBakeQueue.IsSynchronousPump) && NeedsBake(npcKey, seed, outfit))
        {
            var bakeSpec = new NpcBakeSpec(key, npcKey, seed, LevelOf(npcKey, key).Level, NpcBakeQueue.Wearable(npcKey, outfit));
            NpcBakeQueue.EnqueueMarker(marker, TryPumpMarker, needsBake: true, preloadPath: null, bakeSpec: bakeSpec);
            return false;
        }
        using var rigScene = NpcBakeQueue.AcquireRigScene(key, npcKey, seed, LevelOf(npcKey, key).Level, false, outfit);
        if (rigScene?.Instantiate<Node3D>() is not { } donor) return false;
        bool swapped = NpcSpawnAttachments.SwapMeshes(puppet, donor, seed);
        donor.Free();
        if (swapped) OpenCommonwealth.Services.Hkx.NifSkinConverter.HideHairStripsUnderPathTracing(puppet);
        if (swapped) puppet.SetMeta(OutfitMeta, outfit ?? "");
        else GD.PrintErr($"[NpcSpawn] {puppet.Name}: no skeleton to put the new clothes on; keeping the old ones.");
        return swapped;
    }

    internal static void PumpBakes() => NpcBakeQueue.Pump(TryPumpMarker);

    private static bool TryPumpMarker(Node3D marker)
    {
        if (!GodotObject.IsInstanceValid(marker) || !marker.IsInsideTree()) return false;
        if (PuppetOf(marker) != null) return Redress(marker, mayBake: true);
        if (PuppetsFor(marker) is not { } puppets) return false;
        var puppet = Spawn(marker, puppets);
        if (puppet != null) NpcSpawnCellSession.RecordSpawnedPuppet(marker, puppet, RefKeyMeta, BaseKeyMeta);
        return puppet != null;
    }

    internal static bool NeedsBake(string npcKey, ulong seed, string? outfit = null) => NpcBakeQueue.NeedsBake(npcKey, seed, outfit);

    public static Node3D? PuppetOf(Node3D marker) =>
        Spawned.TryGetValue(marker, out var puppet) && GodotObject.IsInstanceValid(puppet) && puppet.IsInsideTree() ? puppet : null;

    public static Node? PuppetsFor(Node3D marker) => NpcSpawnDiagnostics.PuppetsFor(marker, PuppetsName);

    public static void Despawn(Node3D puppet)
    {
        puppet.GetParent()?.RemoveChild(puppet);
        puppet.QueueFree();
    }

    private static void DeferMarker(Node3D marker)
    {
        bool enabled = NpcSpawnCellSession.IsMarkerEnabled(marker);
        AppliedEnable.AddOrUpdate(marker, new StrongBox<bool>(enabled));
        if (!enabled || !marker.IsInsideTree() || NpcSpawnCellSession.SkipsMarker(marker.GetMeta(RefKeyMeta, "").AsString()))
            return;
        string refKey = marker.GetMeta(RefKeyMeta, marker.GetPath().ToString()).AsString();
        string baseType = marker.GetMeta(BaseTypeMeta, "").AsString();
        string baseKey = marker.GetMeta(BaseKeyMeta, "").AsString();
        if (NpcLeveledResolver.ChoiceOf(baseType, baseKey, refKey, SpawnLevel) is not { } choice || choice.BaseType != "Npc")
            return;
        ulong seed = SeedFor(refKey);
        var outfit = OutfitFor(marker, refKey);
        bool needsBake = NeedsBake(choice.NpcKey, seed, outfit);
        string? preloadPath = needsBake ? null : NpcBakeQueue.PreloadRigScene(choice.NpcKey, seed, outfit);
        if (!needsBake) NpcIdleClipConverter.PreloadHumanClipsAsync();
        NpcBakeSpec? bakeSpec = needsBake && NpcSpawnCellSession.TryParseNpcKey(choice.NpcKey, marker.Name, out var npcFormKey)
            ? new NpcBakeSpec(npcFormKey, choice.NpcKey, seed, LevelOf(choice.NpcKey, npcFormKey).Level, NpcBakeQueue.Wearable(choice.NpcKey, outfit))
            : null;
        NpcBakeQueue.EnqueueMarker(marker, TryPumpMarker, needsBake, preloadPath, bakeSpec);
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
        var outfit = OutfitFor(marker, refKey);
        if (deferBakes && NeedsBake(npcKey, seed, outfit))
        {
            NpcBakeSpec? bakeSpec = NpcSpawnCellSession.TryParseNpcKey(npcKey, marker.Name, out var npcFormKey)
                ? new NpcBakeSpec(npcFormKey, npcKey, seed, LevelOf(npcKey, npcFormKey).Level, NpcBakeQueue.Wearable(npcKey, outfit))
                : null;
            NpcBakeQueue.EnqueueMarker(marker, TryPumpMarker, needsBake: true, preloadPath: null, bakeSpec: bakeSpec);
            return null;
        }
        if (deferBakes && NpcBakeQueue.NeedsRigPreload(npcKey, seed, outfit, out var preloadPath))
        {
            NpcBakeQueue.PreloadRigScene(npcKey, seed, outfit);
            NpcIdleClipConverter.PreloadHumanClipsAsync();
            NpcBakeQueue.EnqueueMarker(marker, TryPumpMarker, needsBake: false, preloadPath: preloadPath);
            return null;
        }
        float? authoredYaw = marker.HasMeta(AuthoredYawMeta) ? (float)marker.GetMeta(AuthoredYawMeta).AsDouble() : null;
        Basis? parentBasis = marker.GetParentNode3D()?.GlobalTransform.Basis;
        var puppet = Build(npcKey, baseKey, refKey, seed, marker.Name, puppetParent, marker.GlobalTransform, false, authoredYaw, parentBasis);
        puppet?.SetMeta(MarkerMeta, marker.GetPath());
        return puppet;
    }

    private static void AttachAnimation(Node3D puppet, string npcKey)
    {
        var (clips, skeleton) = NpcSpawnAttachments.PrepareClips(puppet, IdleMeta, ClipsMeta, SkeletonMeta);
        clips = NpcMovementStyle.Apply(puppet, clips);
        NpcAnimationEvents.Ensure(puppet);
        var locomotionNode = NpcLocomotion.Attach(puppet, clips);
        if (locomotionNode is not null && RaceMovementSpeeds.SpeedsOf(puppet) is { } raceSpeeds)
            locomotionNode.TakeRaceSpeeds(raceSpeeds);
        bool locomotion = locomotionNode != null;
        bool idlePlayer = !locomotion && NpcIdle.Attach(puppet, clips.Idle) != null;
        NpcSpawnAttachments.RecordAnimation(puppet, npcKey, clips, skeleton, locomotion, idlePlayer);
    }

    internal static void AttachSkippedAnimation(Node3D puppet)
    {
        if (!puppet.HasMeta(StartsDeadMeta) || puppet.GetNodeOrNull(NpcLocomotion.NodeName) is not null
            || puppet.GetNodeOrNull("IdlePlayer") is not null) return;
        using var npcKey = puppet.GetMeta(puppet.HasMeta(ResolvedMeta) ? ResolvedMeta : BaseKeyMeta, "");
        AttachAnimation(puppet, npcKey.AsString());
    }

    internal static bool CanBuild(string npcKey, string refKey, ulong seed, string name, Node puppetParent, bool dynamic)
    {
        if (!NpcSpawnCellSession.TryParseNpcKey(npcKey, name, out var key)) return false;
        using var rigScene = NpcBakeQueue.AcquireRigScene(key, npcKey, seed, LevelOf(npcKey, key).Level, dynamic, OutfitFor(puppetParent, refKey));
        return rigScene is not null;
    }

    internal static Node3D? Build(string npcKey, string baseKey, string refKey, ulong seed, string name, Node puppetParent,
                                  Transform3D at, bool dynamic) =>
        Build(npcKey, baseKey, refKey, seed, name, puppetParent, at, dynamic, null);

    internal static Node3D? Build(string npcKey, string baseKey, string refKey, ulong seed, string name, Node puppetParent,
                                  Transform3D at, bool dynamic, float? authoredYaw, Basis? parentBasis = null)
    {
        if (!NpcSpawnCellSession.TryParseNpcKey(npcKey, name, out var key)) return null;
        LegendaryActors.EnsureRolled(refKey, npcKey, SpawnLevel);
        var level = LevelOf(npcKey, key);
        var outfit = OutfitFor(puppetParent, refKey);
        using var rigScene = NpcBakeQueue.AcquireRigScene(key, npcKey, seed, level.Level, dynamic, outfit);
        if (rigScene?.Instantiate<Node3D>() is not { } puppet) return null;

        try
        {
            puppet.Name = name;
            OpenCommonwealth.Services.Hkx.NifSkinConverter.HideHairStripsUnderPathTracing(puppet);
            puppet.SetMeta(BaseKeyMeta, baseKey);
            puppet.SetMeta(RefKeyMeta, refKey);
            var nameKey = ActorTemplateChoices.Current.Root(npcKey, refKey, NpcTemplateSlot.BaseData);
            if (NpcSpawnCellSession.TryParseNpcKey(nameKey, name, out var nameForm) && DisplayNameOf(nameKey, nameForm) is { Length: > 0 } displayName)
                puppet.SetMeta(BaseNameMeta, displayName);
            if (npcKey != baseKey) puppet.SetMeta(ResolvedMeta, npcKey);
            if (dynamic) puppet.SetMeta(DynamicMeta, true);
            if (outfit != null) puppet.SetMeta(OutfitMeta, outfit);
            var records = UI.UiRecordSources.Current()?.Records;
            bool startsDead = PlacedStartsDead.Of(records?.Signature(refKey), records?.RecordFlags(refKey));
            bool keepFullRotation = startsDead || IsRaceImmobile(records, npcKey, key, level.Level, seed);
            puppetParent.AddChild(puppet, true);
            puppet.GlobalTransform = NormalizeActorSpawnTransform(at, keepFullRotation, authoredYaw, parentBasis);
            NpcSpawnAttachments.AttachVisuals(puppet, seed);
            NpcBodyScaler.Attach(puppet, key);
            NpcSpawnAttachments.WarmDialogue();
            var identity = NpcSpawnAttachments.AttachCombat(puppet, name, npcKey, key, level, seed, refKey);
            foreach (var stub in puppet.GetMeta(StubsMeta, "").AsString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                GD.Print($"[NpcSpawn] {name} ({npcKey}): stub, {stub}");
            NpcSpawnCellSession.ApplyLighting(puppet);
            if (!startsDead) AttachAnimation(puppet, npcKey);
            if (identity != null)
            {
                var profile = NpcSpawnStats.NavProfileOf(npcKey, key, level.Level, seed);
                PackageRunner.Attach(puppet, identity, NpcSpawnCellSession.PackageSource, profile);
                NpcSpawnAttachments.AttachFollowersAndCombat(puppet, identity, profile);
            }
            if (startsDead)
            {
                puppet.SetMeta(StartsDeadMeta, true);
                ActorCombat.Of(puppet)?.RestoreDead();
                ActorCombatPuppet.FreezeDead(puppet);
                ActorCombatPuppet.BeginRagdoll(puppet);
            }
            return puppet;
        }
        catch
        {
            if (GodotObject.IsInstanceValid(puppet)) puppet.Free();
            throw;
        }
    }

    public static bool ReevaluatePackage(string refKey) => NpcSpawnAttachments.ReevaluatePackage(refKey);

    public static bool ReevaluatePackage(string refKey, bool resetAi) => NpcSpawnAttachments.ReevaluatePackage(refKey, resetAi);

    internal static ActorState StateFor(string npcKey, RadicleKey key, ActorLevelResult level, ulong seed = 0) =>
        NpcSpawnStats.BuildState(npcKey, key, level, seed);

    internal static double? ResistanceFor(string npcKey) =>
        NpcSpawnStats.ResistanceFor(npcKey);

    internal static ActorLevelResult LevelOf(string npcKey, RadicleKey key) =>
        NpcSpawnStats.LevelOf(npcKey, key);

    /* Requires: main thread, and for the streamer this runs before PapyrusRuntime.AttachCell so the merged fo4_scripts metadata is seen by the attach. */
    public static void ResolveLeveled(Node cellRoot)
    {
        var markers = new List<Node3D>();
        NpcSpawnDiagnostics.CollectMarkers(cellRoot, markers, MarkerGroup);
        if (NpcLeveledResolver.ResolveMarkers(markers, SpawnLevel, BaseTypeMeta, BaseKeyMeta, RefKeyMeta, ChosenScriptsMeta))
            cellRoot.SetMeta(NpcSpawnCellSession.LeveledResolvedLevelMeta, (int)SpawnLevel);
    }

    internal static string? PickLeveledNpc(string listKey, ushort level, ulong seed) =>
        NpcLeveledResolver.PickLeveledNpc(listKey, level, seed);

    internal static string? DisplayNameOf(string npcKey, RadicleKey key) =>
        NpcSpawnStats.DisplayNameOf(npcKey, key);

    private static double ExtractYaw(Basis basis)
    {
        var ortho = basis.Orthonormalized();
        var colZ = new Vector3(ortho.Column2.X, 0f, ortho.Column2.Z);
        return colZ.LengthSquared() > 1e-6f ? Math.Atan2(colZ.X, colZ.Z) : ortho.GetEuler(EulerOrder.Yxz).Y;
    }

    internal static Transform3D NormalizeActorSpawnTransform(Transform3D at, bool keepFullRotation, float? authoredYaw = null, Basis? parentBasis = null)
    {
        if (keepFullRotation) return at;
        var scale = at.Basis.Scale;
        double yaw;
        if (authoredYaw is { } explicitYaw && float.IsFinite(explicitYaw))
        {
            var localBasis = new Basis(Vector3.Up, explicitYaw);
            yaw = parentBasis is { } parent ? ExtractYaw(parent * localBasis) : explicitYaw;
        }
        else
        {
            yaw = ExtractYaw(at.Basis);
        }
        var upright = new Basis(Vector3.Up, (float)yaw).Scaled(scale);
        return new Transform3D(upright, at.Origin);
    }

    private static bool IsRaceImmobile(IRecordReader? records, string npcKey, RadicleKey key, ushort level, ulong seed)
    {
        if (records is null)
        {
            GD.PushWarning($"[NpcSpawn] actor {npcKey}: record reader unavailable for race check; keeping full rotation.");
            return true;
        }
        try
        {
            string? raceKey = null;
            if (PlayRecordAccess.TryReadActiveRecords(source =>
                source.Winner(key) is { } rec && source.Info(rec).Signature == "NPC_"
                    ? source.Environment.NpcVisual(rec, level, seed).Race?.ToString()
                    : null, out var visualRace, ex => GD.PushWarning($"[NpcSpawn] actor {npcKey}: visual race lookup failed ({ex.Message}).")))
                raceKey = visualRace;
            raceKey ??= records.FormLinks(npcKey, "RNAM").FirstOrDefault();
            if (string.IsNullOrEmpty(raceKey))
            {
                GD.PushWarning($"[NpcSpawn] actor {npcKey}: race could not be resolved; keeping full rotation.");
                return true;
            }
            var rawFlags = records.Scalar(raceKey, "RACE\\Flags");
            if (!uint.TryParse(rawFlags, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var raceFlags))
            {
                GD.PushWarning($"[NpcSpawn] actor {npcKey}: race {raceKey} flags '{rawFlags}' could not be parsed; keeping full rotation.");
                return true;
            }
            return (raceFlags & 0x200u) != 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[NpcSpawn] actor {npcKey}: race resolution failed ({ex.Message}); keeping full rotation.");
            return true;
        }
    }
}
