using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI.Bootstrap;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal sealed class PapyrusScriptQueryHost(PapyrusRuntime runtime) : IScriptQueryHost, IScriptMagicHost, IScriptFindHost, IScriptSenseHost
{
    private GameSession? Session => runtime.Session;

    public string? ResolveAlias(string questKey, int aliasId) => Session?.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);

    public (double X, double Y, double Z)? AnglesOf(string refKey)
    {
        if (runtime.IsPlayerReference(refKey))
            return PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root) is PlayerController player
                ? (-Mathf.RadToDeg((double)player._rig.Rotation.X), 0, Compass(-player.GlobalRotation.Y))
                : null;
        if (ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree())
            return (0, 0, Compass(-actor.Node.GlobalRotation.Y));
        if (Read(refKey, (records, record) => records.Info(record).Signature is "REFR" or "ACHR"
                ? records.PlacedReference(record).Rotation
                : null) is not { } placed) return null;
        if (ReferenceEnable.Find(refKey) is { } node && node.IsInsideTree())
        {
            var live = node.GlobalBasis.Orthonormalized();
            var recorded = PlacedRefBasis.EulerBasis(placed.X, placed.Y, placed.Z, 1f).Orthonormalized();
            if (!(live * recorded.Inverse()).IsEqualApprox(Basis.Identity)) return Angles(live);
        }
        return (Mathf.RadToDeg((double)placed.X), Mathf.RadToDeg((double)placed.Y), Mathf.RadToDeg((double)placed.Z));
    }

    public (double X, double Y, double Z)? PositionOf(string refKey)
    {
        if (runtime.References.ReferencePosition(refKey) is { } live) return live;
        if (RadicleFormLookup.Placement(refKey) is not { } placed) return null;
        return (placed.Position.X, placed.Position.Y, placed.Position.Z);
    }

    public bool? MapMarkerVisible(string refKey) => Session?.FastTravel?.Marker(refKey)?.Visible;

    public IReadOnlyList<string> RecordRefTypes(string refKey) =>
        Read(refKey, (records, record) => records.Info(record).Signature is "REFR" or "ACHR"
            ? records.PlacedReference(record).LocationRefTypes.OfType<RadicleKey>().Select(key => RecordKey.Format(key)).ToArray()
            : null) ?? [];

    public bool FurnitureInUse(string refKey) =>
        ReferenceEnable.Find(refKey) is { } node && FurnitureOccupancy.Shared.IsHeld(FurnitureLookup.OccupancyKey(node));

    public bool FurnitureMarkerInUse(string refKey, int markerIndex, bool ignoreReserved = false)
    {
        if (markerIndex < 0 || ReferenceEnable.Find(refKey) is not { } node) return false;
        if (!FurnitureOccupancy.Shared.IsFree(FurnitureLookup.OccupancyKey(node), markerIndex, 0)) return true;
        if (!ignoreReserved && !FurnitureReservationTable.Shared.IsFree(refKey, markerIndex)) return true;
        return false;
    }

    public void Cast(string spellKey, string casterKey, string targetKey)
    {
        if (Session?.Services?.ActorState is not { } actors) Warn($"no actor service, {spellKey} was not cast");
        else actors.CastSpell(spellKey, casterKey, targetKey);
    }

    public void InterruptCast(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        Warn($"ObjectReference.InterruptCast on {refKey}: no active cast state is tracked; delivered effects and worn enchantments were preserved");
    }

    public IReadOnlyList<string> KeywordsOf(string effectKey) =>
        PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).FormLinks(effectKey, "KWDA"),
            out var keywords, ex => GD.PushWarning($"PapyrusScriptQueryHost keywords of {effectKey} failed: {ex.Message}"))
            ? keywords ?? [] : [];

    public IReadOnlyList<string> CarriedEffectsOf(string refKey) =>
        runtime.IsPlayerReference(refKey) && PlayerHealth.Current is { } health
            ? health.ActiveEffects.Select(row => row.Effect).ToArray()
            : [];

    public IReadOnlyList<LoadedReference> LoadedReferences()
    {
        var found = new Dictionary<string, LoadedReference>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, Node3D node, bool actor)
        {
            var at = node.GlobalPosition / WorldScale.Fo4ToGodot;
            found[PlayTravelRouter.NormalizeKey(key)] = new LoadedReference(key, at.X, -at.Z, at.Y, actor);
        }
        foreach (var (key, node) in ReferenceEnable.Loaded())
            if (ActorEnableState.IsEnabled(key)) Add(key, node, false);
        foreach (var actor in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree()) Add(actor.RefKey, actor.Node, true);
        if (PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root) is PlayerController player) Add(SceneRuntime.PlayerRefKey, player, true);
        return found.Values.ToArray();
    }

    public string? BaseObjectOf(string refKey) => Session?.Services?.ScriptHostState.ChargenBaseObject(refKey);

    public bool HasKeyword(string refKey, string keywordKey) =>
        Session?.Services?.ScriptHostState.WorldHasKeyword(refKey, keywordKey) == true;

    public string? LinkedRefOf(string refKey, string? keywordKey) =>
        Session?.Services?.ScriptHostState.ReadLinkedRef(refKey, keywordKey);

    public IReadOnlyList<string> FormsOf(string formOrListKey)
    {
        if (Session?.Services?.ScriptHostState is not { } state || !state.IsFormList(formOrListKey)) return [formOrListKey];
        return Enumerable.Range(0, state.FormListSize(formOrListKey))
            .Select(index => state.FormListAt(formOrListKey, index)).OfType<string>().ToArray();
    }

    public void Rumble(double smallMotor, double bigMotor, double seconds)
    {
        // Constraint: Godot vibrates with no end for a duration of zero.
        if (seconds <= 0 || UiBootstrap.Instance?.Effects?.Snapshot.Vibration == false) return;
        foreach (var pad in Input.GetConnectedJoypads())
            Input.StartJoyVibration(pad, (float)Math.Clamp(smallMotor, 0, 1), (float)Math.Clamp(bigMotor, 0, 1), (float)seconds);
    }

    public void MakeNoise(string atRefKey, string ownerRefKey, double level)
    {
        if (PositionOf(atRefKey) is not { } at) { Warn($"no position for {atRefKey}, so no detection event was made"); return; }
        var point = new Vector3((float)at.X, (float)at.Z, -(float)at.Y) * WorldScale.Fo4ToGodot;
        PerceptionBus.EmitNoise(new NoiseEvent(point, (float)level, NoiseKind.Combat, ownerRefKey));
    }

    public bool IsInMenuMode() => Session?.Services?.ScriptHostState.WorldIsInMenuMode() == true;

    public bool IsAiEnabled(string actorKey) => runtime.ActorRuntimeOverlay.IsAiEnabled(actorKey);

    public string? EquippedWeaponOf(string actorKey) => EquippedWeaponOf(actorKey, 0);

    public string? EquippedWeaponOf(string actorKey, int equipIndex)
    {
        if (equipIndex == 2)
        {
            var thrown = runtime.Equipment.WornBy(actorKey).FirstOrDefault(IsThrownWeapon);
            return thrown;
        }
        if (equipIndex != 0) return null;
        var player = runtime.IsPlayerReference(actorKey);
        if (player && PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root) is PlayerController { WeaponKey: { Length: > 0 } held }) return held;
        if (runtime.Equipment.WornBy(actorKey).FirstOrDefault(IsHandWeapon) is { } worn) return worn;
        return !player && ActorRegistry.Find(actorKey) is { } actor && GodotObject.IsInstanceValid(actor.Node)
            ? NpcCombatDriver.ReadCombatSetup(actor).WeaponKey
            : null;
    }

    public bool MoveToEditorLocation(string refKey)
    {
        if (RadicleFormLookup.PlacementWithCell(refKey) is not { } placement) return false;
        var at = new Vector3(placement.X, placement.Z, -placement.Y) * WorldScale.Fo4ToGodot;
        var yaw = -placement.Heading;
        if (runtime.IsPlayerReference(refKey))
        {
            if (PapyrusReferenceLookup.FindPlayer(runtime.GetTree().Root) is not PlayerController player) return false;
            if (placement.IsInterior == false && PlayTravelHost.IsOtherWorld(placement.WorldspaceKey))
            {
                var moved = PlayTravelHost.TryTravel(placement.WorldspaceKey, new Transform3D(new Basis(Vector3.Up, yaw), at),
                    cause: PlayTravelCause.Teleport);
                if (!moved) Warn($"ObjectReference.MoveToMyEditorLocation: player worldspace {placement.WorldspaceKey} cannot be travelled to");
                return moved;
            }
            var route = PlayTravelRouter.PlanMove(PlayTravelHost.CurrentInteriorCell, placement.CellKey, placement.IsInterior, PlayTravelHost.CanTravel(placement.CellKey));
            if (route.Kind == MoveRouteKind.TravelToCell)
                return PlayTravelHost.TryTravel(route.TargetCellKey, new Transform3D(new Basis(Vector3.Up, yaw), at),
                    cause: PlayTravelCause.Teleport);
            if (route.Kind == MoveRouteKind.Refuse)
            {
                Warn($"ObjectReference.MoveToMyEditorLocation: target cell {placement.CellKey ?? "(unknown)"} refused");
                return false;
            }
            PapyrusReferenceMovementHost.TeleportPlayer(player, at, yaw);
            return true;
        }
        if (ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node))
        {
            var currentCell = MovedReferenceNodes.CellAbove(actor.Node);
            if (placement.CellKey is { } targetCell && !PlayTravelRouter.KeysEqual(currentCell, targetCell))
            {
                var route = PlayTravelRouter.PlanMove(currentCell, targetCell, placement.IsInterior, PlayTravelHost.CanTravel(targetCell));
                if (route.Kind == MoveRouteKind.Refuse)
                {
                    Warn($"ObjectReference.MoveToMyEditorLocation: actor {refKey} cannot travel from {currentCell ?? "(unknown)"} to {targetCell}");
                    return false;
                }
                if (route.Kind == MoveRouteKind.TravelToCell)
                {
                    if (SavedSpawns.LoadedCells().FirstOrDefault(root => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(root), targetCell)) is not { } destCell)
                    {
                        Warn($"ObjectReference.MoveToMyEditorLocation: destination cell {targetCell} is not loaded for actor {refKey}");
                        return false;
                    }
                    actor.Node.Reparent(destCell, keepGlobalTransform: false);
                }
            }
            actor.Node.GlobalPosition = at;
            actor.Node.Rotation = new Vector3(actor.Node.Rotation.X, yaw, actor.Node.Rotation.Z);
            return true;
        }
        if (MovedReferenceNodes.Read(refKey) is { } placed)
        {
            MovedReferenceNodes.Put(Session, placed,
                [placement.X, placement.Y, placement.Z],
                [placed.Pose.Rx, placed.Pose.Ry, placed.Pose.Rz],
                placement.CellKey);
            if (ReferenceEnable.Find(refKey) is { } liveNode && GodotObject.IsInstanceValid(liveNode))
            {
                var currentCell = MovedReferenceNodes.CellAbove(liveNode);
                var sameCell = placement.CellKey is null || PlayTravelRouter.KeysEqual(currentCell, placement.CellKey);
                if (sameCell)
                {
                    liveNode.GlobalPosition = at;
                    liveNode.Rotation = new Vector3(liveNode.Rotation.X, yaw, liveNode.Rotation.Z);
                }
                else
                {
                    MovedReferenceNodes.Refresh(liveNode, refKey);
                    MovedReferenceNodes.Arrive(runtime.GetTree(), refKey);
                }
            }
            else if (placement.CellKey is not null)
            {
                MovedReferenceNodes.Arrive(runtime.GetTree(), refKey);
            }
            return true;
        }
        if (ReferenceEnable.Find(refKey) is { } node && GodotObject.IsInstanceValid(node))
        {
            var currentCell = MovedReferenceNodes.CellAbove(node);
            if (placement.CellKey is { } targetCell && !PlayTravelRouter.KeysEqual(currentCell, targetCell))
            {
                if (SavedSpawns.LoadedCells().FirstOrDefault(root => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(root), targetCell)) is not { } destCell)
                {
                    Warn($"ObjectReference.MoveToMyEditorLocation: destination cell {targetCell} is not loaded for {refKey}");
                    return false;
                }
                node.Reparent(destCell, keepGlobalTransform: false);
            }
            node.GlobalPosition = at;
            node.Rotation = new Vector3(node.Rotation.X, yaw, node.Rotation.Z);
            return true;
        }
        return false;
    }

    public string? AmmoOf(string weaponKey) =>
        PlayRecordAccess.TryReadRecords(records => RecordRows.Link(new RadicleRecordReader(records), weaponKey, "WEAP\\Ammo"),
            out var ammo, ex => GD.PushWarning($"PapyrusScriptQueryHost ammo of {weaponKey} failed: {ex.Message}")) ? ammo : null;

    public int CombatStateOf(string actorKey)
    {
        if (Session?.Services?.ActorState is not { } actors || !actors.TryGetActorInCombat(actorKey, out var fighting) || !fighting) return 0;
        return Loaded(actorKey)?.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { Brain.Phase: CombatPhase.Search } ? 2 : 1;
    }

    public int SleepStateOf(string actorKey)
    {
        if (Loaded(actorKey)?.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is not { Current.Kind: PackageProcedureKind.Sleep } runner) return 0;
        return NpcSnapshots.Asleep(runner.Current, runner.CurrentPhase) ? 3 : 2;
    }

    public bool? Detects(string observerKey, string targetKey)
    {
        if (Loaded(observerKey) is not { } observer || Loaded(targetKey) is not { } target) return null;
        var perception = observer.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
        return perception?.HasNoticed(target.RefKey) == true || perception?.IsSeeing(target.RefKey) == true
            || observer.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.AggroTarget == target.RefKey;
    }

    public bool? CellIsInterior(string cellKey) => RadicleCellFacts.IsInterior(cellKey);

    public bool CellIsAttached(string cellKey) =>
        PlayTravelRouter.KeysEqual(PlayTravelHost.CurrentInteriorCell, cellKey) || HasCellRoot(runtime.GetTree().Root, cellKey);

    public string? EncounterZoneOf(string refKey) =>
        PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).EncounterZoneOf(refKey),
            out var zone, ex => GD.PushWarning($"PapyrusScriptQueryHost encounter zone of {refKey} failed: {ex.Message}")) ? zone : null;

    public string? EditorLocationOf(string refKey) => Placed(refKey)?.Location;

    public bool IsDeleted(string refKey) => Placed(refKey)?.Deleted == true;

    public EngineObjectReference? ContainerOf(string refKey) =>
        PapyrusInventoryHost.AccessInventory(runtime.IsPlayerReference).ReferenceHolding(refKey) is { } held
            ? PapyrusReferenceLookup.MemberHandle(held.Holder)
            : null;

    public long InventoryValueOf(string refKey) =>
        Session?.Services?.Inventory.GetInventoryItems(refKey).Sum(item => (long)item.Count * item.Value) ?? 0;

    public string? ActorValueForm(string editorId) => Session?.Services?.ActorState.ActorValueFormKey(editorId);

    private static PlacementFacts? Placed(string refKey) =>
        PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).PlacementOf(refKey),
            out var facts, ex => GD.PushWarning($"PapyrusScriptQueryHost placement of {refKey} failed: {ex.Message}")) ? facts : null;

    private ActorIdentity? Loaded(string actorKey)
    {
        var actor = runtime.IsPlayerReference(actorKey) ? ActorRegistry.Player : ActorRegistry.Find(actorKey);
        return actor is not null && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree() ? actor : null;
    }

    private static bool IsHandWeapon(string itemKey) =>
        Read(itemKey, (records, record) => records.Info(record).Signature == "WEAP"
            && !(double.TryParse(records.Environment.GetField(record, "WEAP\\AnimationType"), NumberStyles.Float, CultureInfo.InvariantCulture, out var animation)
                && animation is 10 or 11));

    private static bool IsThrownWeapon(string itemKey) =>
        Read(itemKey, (records, record) => records.Info(record).Signature == "WEAP"
            && double.TryParse(records.Environment.GetField(record, "WEAP\\AnimationType"), NumberStyles.Float, CultureInfo.InvariantCulture, out var animation)
            && animation is 10 or 11);

    private static bool HasCellRoot(Node node, string cellKey)
    {
        if (node is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
            return PlayTravelRouter.KeysEqual(cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), cellKey);
        foreach (var child in node.GetChildren())
            if (HasCellRoot(child, cellKey)) return true;
        return false;
    }

    private static double Compass(double radians) => Mathf.PosMod(Mathf.RadToDeg(radians), 360.0);

    private static (double X, double Y, double Z) Angles(Basis b)
    {
        var (x, y, z) = Fo4Rotation.GodotAngles([b.X.X, b.Y.X, b.Z.X, b.X.Y, b.Y.Y, b.Z.Y, b.X.Z, b.Y.Z, b.Z.Z]);
        return (Mathf.RadToDeg(x), Mathf.RadToDeg(y), Compass(z));
    }

    private static T? Read<T>(string refKey, Func<RecordSource, Radicle.Interop.Record, T?> read) =>
        PlayRecordAccess.TryReadRecords(records => GameLoader.TryParseKey(refKey, out var parsed) && records.Winner(parsed) is { } record
                ? read(records, record)
                : default,
            out var value, ex => GD.PushWarning($"PapyrusScriptQueryHost record read of {refKey} failed: {ex.Message}")) ? value : default;
}
