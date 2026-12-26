using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceMovementHost
{
    private readonly Queue<string> _fastTravelRequests = new();
    private readonly Queue<string> _scriptedFastTravelRequests = new();
    private readonly Dictionary<string, (Node3D Node, ReferenceTranslationTrack Track, NavAabb? StartBounds)> _translations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingCellMigrations = new(StringComparer.OrdinalIgnoreCase);

    internal bool QueueFastTravel(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string key) =>
        Enqueue(tree, session, isPlayerReference, key, false);

    internal bool QueueScriptedFastTravel(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string key) =>
        Enqueue(tree, session, isPlayerReference, key, true);

    private bool Enqueue(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string key, bool scripted)
    {
        if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, key) is null
            && session?.PersistentPositionOf(key) is not null)
            return false;
        if (!scripted && PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, key) is null
            && (!(session?.FastTravel is { } travel) || travel.Marker(key) is not { Discovered: true, CanTravel: true }))
            return false;
        if (RadicleFormLookup.PlacementWithCell(key) is null
            && PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, key) is null)
            return false;
        (scripted ? _scriptedFastTravelRequests : _fastTravelRequests).Enqueue(key);
        return true;
    }

    internal void DrainFastTravel(SceneTree tree, GameSession session, Func<string, bool> isPlayerReference)
    {
        DrainQueue(tree, session, isPlayerReference, _scriptedFastTravelRequests, true);
        DrainQueue(tree, session, isPlayerReference, _fastTravelRequests, false);
    }

    private void DrainQueue(SceneTree tree, GameSession session, Func<string, bool> isPlayerReference, Queue<string> queue, bool scripted)
    {
        while (queue.TryDequeue(out var destination))
        {
            if (TryExecuteFastTravel(tree, session, isPlayerReference, destination, scripted) is { } failure)
            {
                GD.PushWarning($"[Papyrus] FastTravel to {destination} failed: {failure}");
            }
        }
    }

    private string? TryExecuteFastTravel(SceneTree tree, GameSession session, Func<string, bool> isPlayerReference, string destination, bool scripted)
    {
        if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, destination) is { } target
            && PapyrusReferenceLookup.FindPlayer(tree.Root) is PlayerController player)
        {
            if (VertibirdFlightController.TryBeginMountedTravel(tree, isPlayerReference, target.GlobalPosition))
            {
                OffscreenSimulation.PlayerTravelled();
                session.FastTravel?.Discover(destination);
                return null;
            }
            TeleportPlayer(player, target.GlobalPosition, (float)target.GlobalRotation.Y);
            OffscreenSimulation.PlayerTravelled();
            session.FastTravel?.Discover(destination);
            return null;
        }
        if (session.PersistentPositionOf(destination) is not null && !scripted) return "destination is persistent-only";
        var from = PapyrusReferenceLookup.TravelOrigin(tree, session, isPlayerReference);
        var placedDest = RadicleFormLookup.PlacementWithCell(destination);
        var to = placedDest is { } placed
            ? (placed.X, placed.Y) : (float.NaN, float.NaN);
        if (placedDest is { IsInterior: false } extDest
            && !PlayTravelHost.IsOtherWorld(extDest.WorldspaceKey)
            && PlayTravelHost.CurrentInteriorCell is null
            && VertibirdFlightController.TryBeginMountedTravel(tree, isPlayerReference,
                new Vector3(extDest.X, extDest.Z, -extDest.Y) * WorldScale.Fo4ToGodot))
        {
            if (!scripted) AdvanceUiTravelClock(from, to);
            session.FastTravel?.Discover(destination);
            return null;
        }
        if (!MoveReference(tree, session, isPlayerReference, PlayerIdentity.PlayerRefKey, destination, new double[3]))
            return "the destination could not be reached";
        if (!scripted) AdvanceUiTravelClock(from, to);
        session.FastTravel?.Discover(destination);
        return null;
    }

    internal static void TeleportPlayer(PlayerController player, Vector3 at, float yaw, bool carryCompanions = true)
    {
        if (carryCompanions && player.GetTree()?.CurrentScene is { } scene) CompanionCarry.Rescue(scene, true, clearHolder: false);
        LeveledSpawnHost.PlayerTeleported(player, at);
        player.TeleportTo(at, yaw);
        if (carryCompanions) CompanionCarry.Arrived(player);
        PapyrusRuntime.Find(player)?.PlayerSession.RaisePlayerTeleport((long)Engine.GetProcessFrames());
    }

    private static void AdvanceUiTravelClock((double X, double Y, double Z)? from, (float X, float Y) to)
    {
        if (from is not { } start || !double.IsFinite(to.X + to.Y)) return;
        var settings = ReadFastTravelSettings();
        var hours = settings.HoursFor(settings.DistanceUnits(start.X, start.Y, to.X, to.Y));
        if (hours > 0 && EnvironmentController.Active?.Clock is { } clock && !clock.Scrub(hours))
            GD.PushWarning("[Papyrus] fast travel time charge refused: the game date cannot advance that far");
    }

    private static FastTravelSettings ReadFastTravelSettings() =>
        PlayRecordAccess.TryReadActiveRecords(records => FastTravelSettings.Read(new RadicleRecordReader(records), () => VanillaMovementSlots.ReadAll(new RadicleRecordReader(records)).Default),
            out var settings, ex => GD.PushWarning($"[Papyrus] fast travel settings are unavailable: {ex.Message}")) ? settings : FastTravelSettings.Fallback;

    internal void ClearFastTravel() { _fastTravelRequests.Clear(); _scriptedFastTravelRequests.Clear(); }

    internal void ClearTranslations()
    {
        _translations.Clear();
        _pendingCellMigrations.Clear();
    }

    internal object? CaptureTranslations() =>
        _translations.ToDictionary(entry => entry.Key, entry => (entry.Value.Node, entry.Value.Track, entry.Value.StartBounds), StringComparer.OrdinalIgnoreCase);

    internal void RestoreTranslations(object? snapshot)
    {
        _translations.Clear();
        if (snapshot is not Dictionary<string, (Node3D Node, ReferenceTranslationTrack Track, NavAabb? StartBounds)> saved) return;
        foreach (var entry in saved)
            if (GodotObject.IsInstanceValid(entry.Value.Node)) _translations[entry.Key] = entry.Value;
    }

    internal bool MoveReference(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string mover, string target, double[] offsets)
    {
        if (isPlayerReference(mover)) return MovePlayer(tree, target, offsets);
        if (!PapyrusReferenceLookup.TryResolveMoveTarget(tree, session, isPlayerReference, target, out var resolved)) return false;
        if (ActorRegistry.Find(mover) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree())
        {
            ApplyMove(actor.Node, resolved, offsets);
            CompanionCarry.ScriptMoved(actor.Node);
            return true;
        }
        if (ReferenceEnable.Find(mover) is { } placedNode)
        {
            MovePlacedNode(mover, placedNode, resolved, offsets);
            return true;
        }
        var live = isPlayerReference(target) ? PapyrusReferenceLookup.FindPlayer(tree.Root) : PapyrusReferenceLookup.LiveTravelTarget(tree, static _ => false, target);
        var tracked = OffscreenSimulation.ScriptMoved(mover, resolved.Position + OffsetVector(offsets), resolved.Yaw, resolved.CellKey, live);
        if (SpawnUnloadedActor(mover, target, resolved, offsets)) return true;
        if (session is not null && session.IsPersistent(mover))
            return MovePersistentReference(session, mover, resolved, offsets);
        return tracked;
    }

    private static bool MovePlayer(SceneTree tree, string target, double[] offsets)
    {
        if (PapyrusReferenceLookup.FindPlayer(tree.Root) is not PlayerController player) return false;
        if (MovedReferenceNodes.Overlay(target, RadicleFormLookup.PlacementWithCell(target)) is not { } placed) return false;
        var at = new Vector3(placed.X + (float)offsets[0], placed.Z + (float)offsets[2], -(placed.Y + (float)offsets[1])) * WorldScale.Fo4ToGodot;
        var yaw = -placed.Heading;
        if (placed.IsInterior == false && PlayTravelHost.IsOtherWorld(placed.WorldspaceKey))
        {
            var moved = PlayTravelHost.TryTravel(placed.WorldspaceKey, new Transform3D(new Basis(Vector3.Up, yaw), at),
                cause: PlayTravelCause.Teleport);
            if (!moved) GD.PushWarning($"[Papyrus] MoveTo target {target} is in worldspace {placed.WorldspaceKey}, which cannot be travelled to; it may not be compiled.");
            return moved;
        }
        var route = PlayTravelRouter.PlanMove(PlayTravelHost.CurrentInteriorCell, placed.CellKey, placed.IsInterior, PlayTravelHost.CanTravel(placed.CellKey));
        if (route.Kind == MoveRouteKind.TravelToCell)
            return PlayTravelHost.TryTravel(route.TargetCellKey, new Transform3D(new Basis(Vector3.Up, yaw), at),
                cause: PlayTravelCause.Teleport);
        if (route.Kind == MoveRouteKind.Refuse)
        {
            GD.PushWarning($"[Papyrus] MoveTo target {target} in cell {placed.CellKey ?? "(unknown)"} refused: no active travel host or compiled interior.");
            return false;
        }
        TeleportPlayer(player, at, yaw);
        return true;
    }

    private static void ApplyMove(Node3D node, (Vector3 Position, float? Yaw, string? CellKey) resolved, double[] offsets)
    {
        node.GlobalPosition = resolved.Position + OffsetVector(offsets);
        if (resolved.Yaw is { } yaw)
            node.GlobalRotation = new Vector3(node.GlobalRotation.X, yaw, node.GlobalRotation.Z);
    }

    private static void MovePlacedNode(string mover, Node3D placedNode, (Vector3 Position, float? Yaw, string? CellKey) resolved, double[] offsets)
    {
        var prevBounds = NavObstacleBinder.MeasureWorldBounds(placedNode);
        ApplyMove(placedNode, resolved, offsets);
        if (ActorRegistry.Find(mover) is null)
            NavService.NotifyNodeMoved(placedNode, PlayTravelRouter.NormalizeKey(mover), prevBounds);
    }

    private static bool MovePersistentReference(GameSession session, string mover, (Vector3 Position, float? Yaw, string? CellKey) persisted, double[] offsets)
    {
        var moved = persisted.Position + OffsetVector(offsets);
        return session.TrySetPersistentPosition(mover, moved.X * WorldScale.UnitsPerMeter, -moved.Z * WorldScale.UnitsPerMeter, moved.Y * WorldScale.UnitsPerMeter, persisted.CellKey);
    }

    private static Vector3 OffsetVector(double[] offsets) =>
        new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;

    private static bool SpawnUnloadedActor(string mover, string target, (Vector3 Position, float? Yaw, string? CellKey) resolved, double[] offsets)
    {
        if (CompanionCarry.Holder is not { } holder || !holder.IsInsideTree() || !ActorEnableState.IsEnabled(mover)
            || RadicleFormLookup.ActorBase(mover) is not { } baseKey
            || SpawnBaseType(baseKey) is not { } baseType
            || NpcLeveledResolver.ChoiceOf(baseType, baseKey, mover, NpcPuppetSpawner.SpawnLevel) is not { BaseType: "Npc" } choice
            || RadicleFormLookup.PlacementWithCell(target) is not { } placed) return false;
        if (resolved.CellKey is not { } cellKey) return false;
        var isInterior = !PlayTravelRouter.KeysEqual(cellKey, placed.CellKey)
            ? RadicleCellFacts.IsInterior(cellKey)
            : placed.IsInterior;
        if (!PlayTravelRouter.SpawnsUnloadedActor(PlayTravelHost.CurrentInteriorCell, cellKey, isInterior)) return false;
        var puppet = NpcPuppetSpawner.Build(choice.NpcKey, baseKey, mover, NpcPuppetSpawner.SeedFor(mover), "MovedActor", holder,
            new Transform3D(new Basis(Vector3.Up, resolved.Yaw ?? 0f), resolved.Position + OffsetVector(offsets)), false);
        if (puppet is null) return false;
        NpcPuppetMeta.NotifyPuppetSpawned(puppet);
        return true;
    }

    private static string? SpawnBaseType(string baseKey) => PlaceableForms.KindOf(RadicleFormLookup.Resolve(baseKey)?.Signature) switch
    {
        PlacedFormKind.Actor => "Npc",
        PlacedFormKind.LeveledActor => SpawnIdentity.LeveledType,
        _ => null,
    };

    internal readonly record struct TranslationTarget(double X, double Y, double Z, double RxDeg, double RyDeg, double RzDeg);

    internal bool TryResolveTranslationTarget(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string targetRefKey, out TranslationTarget target)
    {
        target = default;
        if (string.IsNullOrWhiteSpace(targetRefKey)) return false;
        if (PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, targetRefKey) is { } live && GodotObject.IsInstanceValid(live))
        {
            var p = live.GlobalPosition * WorldScale.UnitsPerMeter;
            var angles = MovedReferenceNodes.Angles(live.GlobalTransform.Basis.Orthonormalized());
            target = new TranslationTarget(p.X, -p.Z, p.Y,
                double.RadiansToDegrees(angles[0]), double.RadiansToDegrees(angles[1]), double.RadiansToDegrees(angles[2]));
            return true;
        }
        if (MovedReferenceNodes.Overlay(targetRefKey, RadicleFormLookup.PlacementWithCell(targetRefKey)) is { } placed)
        {
            var (rxDeg, ryDeg, rzDeg) = ResolveUnloadedRotationDegrees(targetRefKey, placed.Heading);
            target = new TranslationTarget(placed.X, placed.Y, placed.Z, rxDeg, ryDeg, rzDeg);
            return true;
        }
        if (session?.PersistentPositionOf(targetRefKey) is { } persisted)
        {
            target = new TranslationTarget(persisted.X, persisted.Y, persisted.Z, 0.0, 0.0, 0.0);
            return true;
        }
        return false;
    }

    private static (double RxDeg, double RyDeg, double RzDeg) ResolveUnloadedRotationDegrees(string targetRefKey, float fallbackHeadingRad)
    {
        if (MovedReferences.Find(targetRefKey)?.Angle is { Length: >= 3 } movedAngle)
            return (double.RadiansToDegrees(movedAngle[0]), double.RadiansToDegrees(movedAngle[1]), double.RadiansToDegrees(movedAngle[2]));
        if (PlayRecordAccess.TryReadRecords(records =>
            GameLoader.TryParseKey(targetRefKey, out var parsed)
            && records.Winner(parsed) is { } record
            && records.Info(record).Signature is "REFR" or "ACHR"
                ? records.PlacedReference(record).Rotation
                : (Radicle.Interop.Vector3?)null,
            out var rot,
            ex => GD.PushWarning($"[Papyrus] placement rotation unavailable for {targetRefKey}: {ex.Message}"))
            && rot is { } r)
            return (double.RadiansToDegrees(r.X), double.RadiansToDegrees(r.Y), double.RadiansToDegrees(r.Z));
        return (0.0, 0.0, double.RadiansToDegrees(fallbackHeadingRad));
    }

    internal bool StartTranslation(string refKey, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotSpeed,
        double tangentMagnitude = 0.0, bool useSpline = false)
    {
        var node = ReferenceEnable.Find(refKey) ?? ActorRegistry.Find(refKey)?.Node;
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return false;
        StopTranslation(refKey);
        var start = node.GlobalPosition;
        var startRot = node.GlobalRotation;
        var target = new Vector3((float)x, (float)z, -(float)y) * WorldScale.Fo4ToGodot;
        var targetRot = Fo4AnglesToGodotRotation(rx, ry, rz);
        var speedMeters = (float)Math.Abs(speed) * WorldScale.Fo4ToGodot;
        var maxRotRad = double.DegreesToRadians(Math.Abs(maxRotSpeed));
        var tangentMeters = Math.Abs(tangentMagnitude) * WorldScale.Fo4ToGodot;
        var startForward = -node.GlobalTransform.Basis.Z;
        var endForward = -(new Basis(Quaternion.FromEuler(targetRot)).Z);
        var startBounds = NavObstacleBinder.MeasureWorldBounds(node);
        var track = new ReferenceTranslationTrack(
            start.X, start.Y, start.Z,
            target.X, target.Y, target.Z,
            speedMeters,
            startRot.X, startRot.Y, startRot.Z,
            targetRot.X, targetRot.Y, targetRot.Z,
            maxRotRad,
            tangentMeters,
            useSpline,
            startForward.X, startForward.Y, startForward.Z,
            endForward.X, endForward.Y, endForward.Z);
        _translations[PlayTravelRouter.NormalizeKey(refKey)] = (node, track, startBounds);
        return true;
    }

    private static Vector3 Fo4AnglesToGodotRotation(double rxDeg, double ryDeg, double rzDeg)
    {
        var basis = PlacedRefBasis.EulerBasis(
            (float)double.DegreesToRadians(rxDeg),
            (float)double.DegreesToRadians(ryDeg),
            (float)double.DegreesToRadians(rzDeg),
            1f);
        return basis.GetEuler();
    }

    internal void StopTranslation(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        var key = PlayTravelRouter.NormalizeKey(refKey);
        if (!_translations.TryGetValue(key, out var active)) return;
        FinalizeTranslationNav(key, active.Node, active.StartBounds);
        _translations.Remove(key);
        _pendingCellMigrations.Remove(key);
    }

    private static void FinalizeTranslationNav(string key, Node3D node, NavAabb? startBounds)
    {
        if (GodotObject.IsInstanceValid(node) && node.IsInsideTree() && !node.IsQueuedForDeletion() && ActorRegistry.Find(key) is null)
            NavService.NotifyNodeMoved(node, key, startBounds);
    }

    internal void TickTranslations(SceneTree tree, GameSession? session, double delta, Action<Node3D> onCompleted,
        Action<Node3D>? onAlmostCompleted = null, Action<string, Node3D?>? onFailed = null)
    {
        if (_translations.Count == 0) return;
        var player = PapyrusReferenceLookup.FindPlayer(tree.Root) as PlayerController;
        var npcs = ActorRegistry.Npcs();
        List<(string Key, Node3D Node, NavAabb? PrevBounds)>? completed = null;
        List<Node3D>? almostCompleted = null;
        List<(string Key, Node3D? Node)>? failed = null;
        foreach (var entry in _translations.ToList())
        {
            var (node, track, startBounds) = entry.Value;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            {
                _translations.Remove(entry.Key);
                failed ??= new List<(string, Node3D?)>();
                failed.Add((entry.Key, GodotObject.IsInstanceValid(node) ? node : null));
                continue;
            }
            bool carryPlayer = player is not null && IsPlayerOnTranslatedPlatform(player, node);
            var prevGlobal = node.GlobalTransform;
            var prevPos = prevGlobal.Origin;
            var prevBounds = npcs.Length > 0 ? NavObstacleBinder.MeasureLocalBounds(node) : null;
            var step = track.StepMotion(delta);
            var nextPos = new Vector3((float)step.X, (float)step.Y, (float)step.Z);
            node.GlobalPosition = nextPos;
            node.GlobalRotation = new Vector3((float)step.Rx, (float)step.Ry, (float)step.Rz);
            var nextGlobal = node.GlobalTransform;
            if (carryPlayer && player is not null)
            {
                var prevPlayerY = player.GlobalPosition.Y;
                var carryTransform = nextGlobal * prevGlobal.AffineInverse();
                player.GlobalPosition = carryTransform * player.GlobalPosition;
                var deltaBasis = nextGlobal.Basis.Orthonormalized() * prevGlobal.Basis.Orthonormalized().Inverse();
                float deltaYaw = MathF.Atan2((float)deltaBasis.Z.X, (float)deltaBasis.Z.Z);
                if (MathF.Abs(deltaYaw) > 1e-6f && float.IsFinite(deltaYaw))
                {
                    player._yaw += deltaYaw;
                    player.GlobalRotation = new Vector3(player.GlobalRotation.X, player.GlobalRotation.Y + deltaYaw, player.GlobalRotation.Z);
                }
                player._fall.ResetOnPlatform(player, clearDownwardVelocity: player.GlobalPosition.Y < prevPlayerY);
            }
            CarryNpcRidersOnTranslatedPlatform(npcs, node, prevGlobal, nextGlobal, prevBounds);
            MigrateExteriorCellOwnership(session, entry.Key, node, prevPos, nextPos);
            if (step.AlmostCompleted)
            {
                almostCompleted ??= new List<Node3D>();
                almostCompleted.Add(node);
            }
            if (step.Completed)
            {
                _translations.Remove(entry.Key);
                _pendingCellMigrations.Remove(entry.Key);
                completed ??= new List<(string, Node3D, NavAabb?)>();
                completed.Add((entry.Key, node, startBounds));
            }
        }
        if (failed is not null && onFailed is not null)
        {
            foreach (var (key, node) in failed)
                onFailed(key, node);
        }
        if (almostCompleted is not null && onAlmostCompleted is not null)
        {
            foreach (var node in almostCompleted)
                onAlmostCompleted(node);
        }
        if (completed is null) return;
        foreach (var (key, node, startBounds) in completed)
        {
            FinalizeTranslationNav(key, node, startBounds);
            onCompleted(node);
        }
    }

    private static void CarryNpcRidersOnTranslatedPlatform(ActorIdentity[] npcs, Node3D platform, Transform3D prevGlobal, Transform3D nextGlobal, NavAabb? localBounds)
    {
        if (npcs.Length == 0 || prevGlobal.IsEqualApprox(nextGlobal)) return;
        var minLocal = localBounds is { } b ? new System.Numerics.Vector3(b.MinX, b.MinY, b.MinZ) : new System.Numerics.Vector3(-1f, -0.5f, -1f);
        var maxLocal = localBounds is { } b2 ? new System.Numerics.Vector3(b2.MaxX, b2.MaxY, b2.MaxZ) : new System.Numerics.Vector3(1f, 0.5f, 1f);
        var part = new OpenCommonwealth.Services.Papyrus.Events.PlatformPart(
            minLocal, maxLocal, ToNumericsMatrix(prevGlobal), ToNumericsMatrix(nextGlobal));
        var parts = new[] { part };
        for (int i = 0; i < npcs.Length; i++)
        {
            var npc = npcs[i].Node;
            if (!GodotObject.IsInstanceValid(npc) || !npc.IsInsideTree() || npc == platform || platform.IsAncestorOf(npc)) continue;
            var feet = new System.Numerics.Vector3((float)npc.GlobalPosition.X, (float)npc.GlobalPosition.Y, (float)npc.GlobalPosition.Z);
            var moved = OpenCommonwealth.Services.Papyrus.Events.PlatformRide.Carry(feet, parts, settle: true);
            if (moved != feet)
                npc.GlobalPosition = new Vector3(moved.X, moved.Y, moved.Z);
        }
    }

    private void MigrateExteriorCellOwnership(GameSession? session, string refKey, Node3D node, Vector3 prevPos, Vector3 nextPos)
    {
        bool crossed = ReferenceTranslationTrack.CrossedExteriorCell(prevPos.X, prevPos.Z, nextPos.X, nextPos.Z, WorldGrid.CellSizeGodot);
        if (!crossed && !_pendingCellMigrations.Contains(refKey))
            return;
        if (PlayTravelHost.CurrentInteriorCell is not null)
        {
            _pendingCellMigrations.Remove(refKey);
            return;
        }
        var currentCellKey = MovedReferenceNodes.CellAbove(node);
        if (currentCellKey is null || RadicleCellFacts.IsInterior(currentCellKey) == true)
        {
            _pendingCellMigrations.Remove(refKey);
            return;
        }
        var worldspace = RadicleCellFacts.WorldspaceOf(currentCellKey);
        if (string.IsNullOrWhiteSpace(worldspace) || !GameLoader.TryParseKey(worldspace, out var worldKey))
        {
            _pendingCellMigrations.Remove(refKey);
            return;
        }
        var nextGrid = WorldGrid.ToGrid(nextPos);
        string? destCellKey = null;
        bool lookupOk = PlayRecordAccess.TryReadRecords(records =>
        {
            if (records.Environment.FindCellAtGrid(worldKey, nextGrid.X, nextGrid.Y) is { } found)
                destCellKey = RecordKey.Format(found);
        }, ex => GD.PushWarning($"[Papyrus] exterior cell lookup failed for {refKey} at grid ({nextGrid.X}, {nextGrid.Y}): {ex.Message}"));
        if (!lookupOk)
        {
            _pendingCellMigrations.Add(refKey);
            return;
        }
        if (string.IsNullOrWhiteSpace(destCellKey) || PlayTravelRouter.KeysEqual(currentCellKey, destCellKey))
        {
            _pendingCellMigrations.Remove(refKey);
            return;
        }

        var fo4Pos = nextPos * WorldScale.UnitsPerMeter;
        double[] pos = [fo4Pos.X, -fo4Pos.Z, fo4Pos.Y];
        if (MovedReferenceNodes.Read(refKey) is { } placed)
        {
            var positionToStore = MovedReferences.Find(refKey)?.Position is not null ? null : pos;
            MovedReferenceNodes.Put(session, placed, positionToStore, null, destCellKey, detached: true);
        }
        else if (session is not null && session.IsPersistent(refKey))
        {
            session.TrySetPersistentPosition(refKey, pos[0], pos[1], pos[2], destCellKey);
        }

        var destCellNode = SavedSpawns.LoadedCells().FirstOrDefault(cell =>
            PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(cell), destCellKey));
        if (destCellNode is not null && GodotObject.IsInstanceValid(destCellNode) && node.GetParent() != destCellNode)
        {
            node.Reparent(destCellNode, keepGlobalTransform: true);
            ReferenceEnable.Transfer(node, refKey, destCellNode);
            _pendingCellMigrations.Remove(refKey);
        }
        else if (destCellNode is not null && GodotObject.IsInstanceValid(destCellNode))
        {
            _pendingCellMigrations.Remove(refKey);
        }
        else
        {
            _pendingCellMigrations.Add(refKey);
        }
    }

    private static System.Numerics.Matrix4x4 ToNumericsMatrix(Transform3D t) =>
        new(
            (float)t.Basis.X.X, (float)t.Basis.X.Y, (float)t.Basis.X.Z, 0f,
            (float)t.Basis.Y.X, (float)t.Basis.Y.Y, (float)t.Basis.Y.Z, 0f,
            (float)t.Basis.Z.X, (float)t.Basis.Z.Y, (float)t.Basis.Z.Z, 0f,
            (float)t.Origin.X, (float)t.Origin.Y, (float)t.Origin.Z, 1f);

    private static bool IsPlayerOnTranslatedPlatform(PlayerController player, Node3D platform)
    {
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree() || !player.IsOnFloor()) return false;
        for (int i = 0; i < player.GetSlideCollisionCount(); i++)
        {
            var collision = player.GetSlideCollision(i);
            if (collision.GetCollider() is not Node collider) continue;
            bool belongs = collider == platform || platform.IsAncestorOf(collider);
            if (ReferenceTranslationTrack.IsRiderOnPlatform(true, belongs, collision.GetNormal().Dot(Vector3.Up),
                Math.Cos(player.FloorMaxAngle), player.Velocity.Y)) return true;
        }
        return false;
    }
}
