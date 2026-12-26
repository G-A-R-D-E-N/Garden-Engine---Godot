using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Offscreen;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public partial class OffscreenSimulation : Node, IOffscreenUpdate
{
    private const double PopulateIntervalSeconds = 0.25;
    private const double UpdateIntervalSeconds = 0.5;
    private static OffscreenSimulation? _node;
    private static readonly HashSet<string> Unspawnable = new(StringComparer.OrdinalIgnoreCase);
    private GameClock? _heard;
    private GameClockSkip _skip;
    private double _populateElapsed = PopulateIntervalSeconds;
    private double _updateElapsed = UpdateIntervalSeconds;
    private bool _drainingUpdate;
    private double _cycleHours;
    private static readonly HashSet<string> Warned = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Arrived = new(StringComparer.OrdinalIgnoreCase);

    internal static OffscreenActors Actors { get; } = new();
    private static readonly Dictionary<string, HeldPackage> Held = new(StringComparer.OrdinalIgnoreCase);

    internal static void Depart(Node cellRoot)
    {
        if (cellRoot is not Node3D cell || !cell.IsInsideTree()
            || cell.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets
            || PackageSelection.DefaultClock() is not { } clock) return;
        foreach (var puppet in puppets.GetChildren().OfType<Node3D>())
            Leave(cell, puppet, clock.TotalHours);
        if (Actors.Count > 0) EnsureNode()?.Hear(clock);
    }

    internal static bool Settle(Node3D puppet)
    {
        if (Actors.Count == 0 || !puppet.IsInsideTree() || !ActorRegistry.TryOwner(puppet, out var owner)
            || Actors.Find(owner.Discriminator) is not { } actor
            || !ResidentCells().TryGetValue(PlayTravelRouter.NormalizeKey(actor.Cell), out var cell)
            || SavedSpawns.PuppetsFor(cell) is not { } puppets) return false;
        // Invariant: reparent before the package resumes, because leaving the tree stops it.
        if (puppet.GetParent() != puppets) puppet.Reparent(puppets, true);
        var frame = actor.Worldspace is null ? cell.GlobalTransform : Transform3D.Identity;
        puppet.GlobalPosition = frame * ToScene(actor.X, actor.Y, actor.Z);
        puppet.GlobalRotation = new Vector3(puppet.GlobalRotation.X, frame.Basis.GetEuler().Y + actor.Yaw, puppet.GlobalRotation.Z);
        Resume(puppet, actor);
        Actors.Remove(owner.Discriminator);
        Arrived.Add(owner.Discriminator);
        return true;
    }

    private static void Resume(Node3D puppet, OffscreenActor actor)
    {
        if (actor.Keeping is not null) Resume(puppet, actor.RefKey, actor.Package, actor.PackageStartHours);
    }

    private static void Resume(Node3D puppet, string refKey, string package, double startedHours)
    {
        if (puppet.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is not { } runner) return;
        try
        {
            if (RadiclePackageSource.Instance.Forced(package, refKey, followSteps: true) is { } held) runner.Resume(held, startedHours);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Offscreen] {refKey}: held package {package} not resumed: {ex.Message}");
        }
    }

    // Requires: the loaded actors of these cells exist and their packages were restarted.
    internal static void ResumeHeld(IReadOnlyList<Node> cells)
    {
        foreach (var cell in cells)
            if (Held.Count > 0 && cell.GetNodeOrNull(NpcPuppetSpawner.PuppetsName) is { } puppets)
                foreach (var puppet in puppets.GetChildren().OfType<Node3D>())
                    if (ActorRegistry.TryOwner(puppet, out var owner) && Held.Remove(owner.Discriminator, out var row))
                        Resume(puppet, row.RefKey, row.Package, row.StartedHours);
    }

    private static IEnumerable<HeldPackage> LoadedHeld()
    {
        foreach (var actor in ActorRegistry.Npcs(includeDisabled: true))
            if (actor.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { OwnKeeping: not null, Current: { } current } runner)
                yield return new HeldPackage(actor.RefKey, current.Id, runner.StartedHours);
    }

    internal static bool ArrivedElsewhere(string refKey) => Arrived.Contains(refKey) && IsLoaded(refKey);

    internal static void PlayerTravelled()
    {
        if (_node is not null && GodotObject.IsInstanceValid(_node) && _node._skip < GameClockSkip.Travelled) _node._skip = GameClockSkip.Travelled;
    }

    internal static bool Evaluate(string refKey, bool resetAi = false)
    {
        if (Actors.Find(refKey) is not { } actor) return false;
        if (resetAi && _node is not null && GodotObject.IsInstanceValid(_node))
            CompanionPackDriver.SetWaiting(ScriptRuntimeAccess.Of(_node)?.Session?.Services?.ActorState, refKey, false);
        OffscreenActors.ResetForEvaluate(actor, resetAi);
        return true;
    }

    internal static bool IsElsewhere(string refKey) =>
        Actors.Find(refKey) is { } actor && !ResidentCells().ContainsKey(PlayTravelRouter.NormalizeKey(actor.Cell));

    /* Requires: records of loaded actors are left to the actor ledger. */
    internal static Dictionary<string, byte[]> Sections()
    {
        if (_node is not null && GodotObject.IsInstanceValid(_node) && _node.IsInsideTree() && PackageSelection.DefaultClock() is { } clock)
            _node.CatchUpSkipped(clock);
        return OffscreenSave.Sections(Actors.All.Where(actor => !IsLoaded(actor.RefKey)), Actors.Marks, LoadedHeld());
    }

    internal static void Restore(IReadOnlyDictionary<string, byte[]> sections)
    {
        var restored = OffscreenSave.Read(sections);
        Actors.Clear();
        Unspawnable.Clear();
        Arrived.Clear();
        foreach (var actor in restored.Actors) Actors.Put(actor);
        Held.Clear();
        foreach (var row in restored.Held ?? []) Held[row.RefKey] = row;
        Actors.Marks.Load(restored.MarkDay, restored.Marks);
        if (_node is not null && GodotObject.IsInstanceValid(_node)) _node._skip = GameClockSkip.None;
        if (Actors.Count > 0) EnsureNode();
    }

    internal static void DespawnElsewhere(IReadOnlyList<Node> cells)
    {
        if (Actors.Count == 0) return;
        foreach (var cell in cells)
            if (cell.GetNodeOrNull(NpcPuppetSpawner.PuppetsName) is { } puppets)
                foreach (var puppet in puppets.GetChildren().OfType<Node3D>())
                    if (ActorRegistry.TryOwner(puppet, out var owner) && IsElsewhere(owner.Discriminator))
                        NpcPuppetSpawner.Despawn(puppet);
    }

    private static Dictionary<string, Node3D> ResidentCells()
    {
        var cells = new Dictionary<string, Node3D>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in SavedSpawns.LoadedCells())
            if (!root.HasMeta(SaveActorLedger.MapOnlyMeta) && !root.IsQueuedForDeletion() && AutosaveCellResetHost.CellKeyOf(root) is { } key)
                cells.TryAdd(PlayTravelRouter.NormalizeKey(key), root);
        return cells;
    }

    /* Invariant: a record in a loaded cell becomes that cell's actor; a cell whose markers are not spawned yet is waited for. */
    private void Populate()
    {
        if (Actors.Count == 0) return;
        var cells = ResidentCells();
        HashSet<Node3D>? missingPuppets = null;
        foreach (var actor in Actors.All.ToArray())
        {
            if (!cells.TryGetValue(PlayTravelRouter.NormalizeKey(actor.Cell), out var cell)) continue;
            if (ActorRegistry.Find(actor.RefKey)?.Node is { } live && IsLoaded(actor.RefKey)) GameSaveService.RestoreActor(live);
            else if (!Unspawnable.Contains(actor.RefKey) && ActorEnableState.IsEnabled(actor.RefKey))
            {
                if (missingPuppets is not null && missingPuppets.Contains(cell)) continue;
                if (!Spawn(actor, cell)) (missingPuppets ??= new HashSet<Node3D>()).Add(cell);
            }
        }
    }

    /* Requires: the puppet is built at its authored placement, which packages keep as the editor location, before it settles. */
    private static bool Spawn(OffscreenActor actor, Node3D cell)
    {
        if (SavedSpawns.PuppetsFor(cell) is not { } puppets) return false;
        var frame = actor.Worldspace is null ? cell.GlobalTransform : Transform3D.Identity;
        var at = Authored(actor.RefKey) is { } authored && (authored.Worldspace is not null || authored.Cell == actor.Cell)
            ? ToScene(authored.X, authored.Y, authored.Z)
            : ToScene(actor.X, actor.Y, actor.Z);
        var puppet = NpcPuppetSpawner.Build(actor.NpcKey, actor.BaseKey, actor.RefKey, NpcPuppetSpawner.SeedFor(actor.RefKey),
            actor.RefKey.Replace(':', '_'), puppets, frame * new Transform3D(new Basis(Vector3.Up, actor.Yaw), at), false);
        if (puppet is null)
        {
            Unspawnable.Add(actor.RefKey);
            GD.PushWarning($"[Offscreen] {actor.RefKey}: the actor could not be created in {actor.Cell}; its record is kept.");
            return true;
        }
        NpcPuppetMeta.NotifyPuppetSpawned(puppet);
        ReferenceEnableApplier.ApplyCurrent(puppet);
        return true;
    }

    public override void _Process(double delta)
    {
        if (PrewarSanctuary.IsLoadingOverlayVisible || PackageSelection.DefaultClock() is not { } clock) return;
        Hear(clock);
        _populateElapsed += delta;
        if (_populateElapsed >= PopulateIntervalSeconds || _skip != GameClockSkip.None)
        {
            _populateElapsed = 0;
            Populate();
        }
        if (_skip == GameClockSkip.None)
        {
            if (!_drainingUpdate)
            {
                _updateElapsed += delta;
                if (_updateElapsed < UpdateIntervalSeconds) return;
                _updateElapsed = 0;
                _cycleHours = clock.TotalHours;
                _drainingUpdate = true;
            }
            if (Actors.Update(Engine.GetProcessFrames(), _cycleHours, this) == 0)
                _drainingUpdate = false;
            return;
        }
        _updateElapsed = 0;
        _drainingUpdate = false;
        CatchUpSkipped(clock);
    }

    private void CatchUpSkipped(GameClock clock)
    {
        if (_skip == GameClockSkip.None) return;
        var skip = _skip;
        _skip = GameClockSkip.None;
        CatchUp(clock, skip);
    }

    void IOffscreenUpdate.Update(OffscreenActor actor, double nowHours)
    {
        if (PackageSelection.DefaultClock() is not { } clock) return;
        Simulate(actor, clock, OffscreenTravel.MovementSeconds(actor.UpdatedHours, nowHours, clock.TimeScale), GameClockSkip.None);
    }

    private void Hear(GameClock clock)
    {
        if (ReferenceEquals(_heard, clock)) return;
        if (_heard is not null) _heard.Jumped -= OnJump;
        clock.Jumped += OnJump;
        _heard = clock;
    }

    private void OnJump(GameClockJump jump)
    {
        if (jump.Skip > _skip) _skip = jump.Skip;
    }

    /* Invariant: sleep and wait move actors by game seconds, travel by the real seconds the trip took; every record runs once, outside the frame budget. */
    private void CatchUp(GameClock clock, GameClockSkip skip)
    {
        foreach (var actor in Actors.All.ToArray())
        {
            var seconds = skip == GameClockSkip.Waited
                ? (clock.TotalHours - actor.UpdatedHours) * 3600.0
                : OffscreenTravel.MovementSeconds(actor.UpdatedHours, clock.TotalHours, clock.TimeScale);
            Simulate(actor, clock, seconds, skip);
            actor.UpdatedHours = clock.TotalHours;
        }
    }

    private void Simulate(OffscreenActor actor, GameClock clock, double seconds, GameClockSkip skip)
    {
        if (IsLoaded(actor.RefKey) || !ActorEnableState.IsEnabled(actor.RefKey)) return;
        var runtime = ScriptRuntimeAccess.Of(this);
        if (runtime?.ActorRuntimeOverlay is { } overlay && !overlay.IsAiEnabled(actor.RefKey)) return;
        try
        {
            var left = Walk(actor, seconds);
            if (skip != GameClockSkip.None && seconds > 0) RunMissed(actor, clock, runtime);
            var package = SelectPackage(actor, runtime, clock, actor.Forced || skip == GameClockSkip.Travelled);
            if (package is not null) Route(actor, package, runtime);
            if (skip == GameClockSkip.Waited) Walk(actor, left);
            if (skip == GameClockSkip.Travelled && Follows(actor, package, runtime)
                && ActorRegistry.Player?.Node is { } player && Standing(player) is { } beside)
                Place(actor, beside);
        }
        catch (Exception ex)
        {
            if (Warned.Add(actor.RefKey)) GD.PushWarning($"[Offscreen] {actor.RefKey}: update failed: {ex.Message}");
        }
    }

    private void RunMissed(OffscreenActor actor, GameClock clock, IScriptRuntime? runtime)
    {
        var who = Identity(actor);
        var schedules = RadiclePackageSource.Instance.Schedules(who, runtime);
        var lastDay = Math.Floor(actor.UpdatedHours / 24.0);
        var last = clock.Epoch.AddDays((int)lastDay);
        OffscreenStop? end = null;
        foreach (var id in OffscreenPackages.Missed(schedules, last, actor.UpdatedHours - lastDay * 24.0, clock.Date, clock.Weekday, clock.HourOfDay, actor.Package))
        {
            if (RadiclePackageSource.Instance.Active(who, clock, null, runtime, actor.Cell, id) is not { } package) continue;
            if (Destination(actor, package, runtime) is { } goal) end = goal;
            Actors.Marks.Add(actor.RefKey, id, clock.DayIndex);
        }
        if (end is { } at) Place(actor, at);
    }

    private bool Follows(OffscreenActor actor, ActivePackage? package, IScriptRuntime? runtime)
    {
        if (NpcPuppetMeta.TeammatePredicate(this)?.Invoke(actor.RefKey) == true) return true;
        var anchor = package?.Kind switch
        {
            PackageProcedureKind.Follow => package.Anchor,
            PackageProcedureKind.Escort => package.Escortee,
            _ => null,
        };
        return anchor is not null && PackageAnchorResolver.AnchorRefKey(actor.RefKey, anchor, this) is { } key && IsPlayer(key);
    }

    private static void Place(OffscreenActor actor, OffscreenStop at)
    {
        (actor.X, actor.Y, actor.Z, actor.Cell, actor.Worldspace) = (at.X, at.Y, at.Z, at.Cell, at.Worldspace);
        OffscreenTravel.SetRoute(actor, [], "", 0f);
    }

    private static ActorIdentity Identity(OffscreenActor actor) =>
        new(ActorKind.Npc, actor.RefKey, actor.BaseKey, null, null!) { NpcKey = actor.NpcKey };

    internal static bool ScriptMoved(string refKey, Vector3 position, float? yaw, string? cellKey, Node3D? live = null)
    {
        if (Actors.Find(refKey) is not { } actor) return false;
        var frame = live is null ? Transform3D.Identity : RecordFrame(live, cellKey ?? actor.Cell);
        var units = frame.AffineInverse() * position * WorldScale.Fo4UnitsPerMeter;
        if (Stop(cellKey ?? actor.Cell, (float)units.X, (float)-units.Z, (float)units.Y, false) is not { } stop) return false;
        Place(actor, stop);
        if (yaw is { } heading) actor.Yaw = heading - (float)frame.Basis.GetEuler().Y;
        return true;
    }

    internal static bool TryPlace(string refKey, out Vector3 position, out float yaw, out string cellKey)
    {
        position = default;
        yaw = 0f;
        cellKey = "";
        if (Actors.Find(refKey) is not { } actor) return false;
        position = ToScene(actor.X, actor.Y, actor.Z);
        yaw = actor.Yaw;
        cellKey = actor.Cell;
        return true;
    }

    private static Vector3 ToScene(float x, float y, float z) => new Vector3(x, z, -y) * WorldScale.Fo4ToGodot;

    private static double Walk(OffscreenActor actor, double seconds)
    {
        if (actor.Step >= actor.Route.Count || RaceMovementSpeeds.SpeedsOf(actor.NpcKey) is not { } speeds) return seconds;
        var units = (actor.Run ? speeds.Run : speeds.Walk) * WorldScale.Fo4UnitsPerMeter;
        var left = OffscreenTravel.Advance(actor, units * seconds);
        if (actor.Worldspace is not null && Stop(actor.Cell, actor.X, actor.Y, actor.Z, false) is { } here) actor.Cell = here.Cell;
        return units > 0 ? left / units : seconds;
    }

    private static ActivePackage? SelectPackage(OffscreenActor actor, IScriptRuntime? runtime, GameClock clock, bool forced)
    {
        var overridden = runtime?.RereadPackageOverride(actor.RefKey);
        var chosen = overridden
            ?? (Keeps(actor, clock, forced) ? RadiclePackageSource.Instance.Forced(actor.Package, actor.RefKey, followSteps: true) : null)
            ?? RadiclePackageSource.Instance.Active(Identity(actor), clock, null, runtime, actor.Cell);
        actor.Keeping = overridden is null ? chosen?.Keeping : null;
        actor.Forced = false;
        if (chosen is null)
        {
            actor.Package = "";
            OffscreenTravel.SetRoute(actor, [], "", 0f);
            return null;
        }
        if (chosen.Id == actor.Package) return chosen;
        actor.Package = chosen.Id;
        actor.PackageStartHours = clock.TotalHours;
        return chosen;
    }

    private static bool Keeps(OffscreenActor actor, GameClock clock, bool forced)
    {
        if (actor.Keeping is not { } keeping || actor.NoRoute) return false;
        var reached = actor.RoutedPackage == actor.Package && actor.Step >= actor.Route.Count;
        var hold = OffscreenPackages.Hold(keeping, actor.PackageStartHours, clock.TotalHours, reached, forced);
        if (hold == PackageHold.ReleaseAndMark) Actors.Marks.Add(actor.RefKey, actor.Package, clock.DayIndex);
        return hold == PackageHold.Keep;
    }

    private void Route(OffscreenActor actor, ActivePackage package, IScriptRuntime? runtime)
    {
        var follows = package.Kind == PackageProcedureKind.Follow;
        if (actor.RoutedPackage == package.Id && (!follows || actor.Step < actor.Route.Count)) return;
        var radius = (package.Follow?.MinRadiusMeters ?? package.RadiusMeters) * WorldScale.Fo4UnitsPerMeter;
        actor.Run = package.Run;
        actor.NoRoute = false;
        var found = Destination(actor, package, runtime);
        if (found is not { } goal || OffscreenTravel.Within(actor, goal, radius))
        {
            actor.NoRoute = found is null && package.Anchor is not null
                && package.Kind is not (PackageProcedureKind.Flee or PackageProcedureKind.Hover or PackageProcedureKind.Orbit);
            OffscreenTravel.SetRoute(actor, [], package.Id, radius);
            return;
        }
        var stops = Stops(actor, goal);
        actor.NoRoute = stops.Count == 0;
        OffscreenTravel.SetRoute(actor, stops, package.Id, radius);
    }

    private OffscreenStop? Destination(OffscreenActor actor, ActivePackage package, IScriptRuntime? runtime)
    {
        if (package.Kind is PackageProcedureKind.Flee or PackageProcedureKind.Hover or PackageProcedureKind.Orbit
            || package.Anchor is not { } anchor) return null;
        if (anchor.EditorLocation) return Authored(actor.RefKey);
        return PackageAnchorResolver.AnchorRefKey(actor.RefKey, anchor, this) is { } key ? WhereIs(key, runtime) : null;
    }

    private OffscreenStop? WhereIs(string refKey, IScriptRuntime? runtime)
    {
        if (Actors.Find(refKey) is { } record)
            return new OffscreenStop(record.X, record.Y, record.Z, record.Cell, record.Worldspace, false);
        if (PapyrusReferenceLookup.LiveTravelTarget(GetTree(), IsPlayer, refKey) is { } node)
            return Standing(node);
        if (runtime?.Session?.PersistentPositionOf(refKey) is { } moved && runtime.Session.PersistentCellOf(refKey) is { } cell)
            return Stop(cell, (float)moved.X, (float)moved.Y, (float)moved.Z, false);
        return Authored(refKey);
    }

    private static bool IsPlayer(string refKey) => LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(refKey) ?? refKey);

    private static OffscreenStop? Standing(Node3D node)
    {
        if (PlayerCellLocation.CellKeyOf(node) is not { } cellKey) return null;
        var units = RecordFrame(node, cellKey).AffineInverse() * node.GlobalPosition * WorldScale.Fo4UnitsPerMeter;
        return Stop(cellKey, (float)units.X, (float)-units.Z, (float)units.Y, false);
    }

    private static Transform3D RecordFrame(Node3D node, string cellKey)
    {
        if (RadicleCellFacts.IsInterior(cellKey) == true)
            for (var parent = node.GetParent(); parent is not null; parent = parent.GetParent())
                if (parent is Node3D root && AutosaveCellResetHost.CellKeyOf(root) is not null) return root.GlobalTransform;
        return Transform3D.Identity;
    }

    private static OffscreenStop? Authored(string refKey) =>
        RadicleFormLookup.PlacementWithCell(refKey) is { CellKey: { } cell } placed
            ? Stop(cell, placed.X, placed.Y, placed.Z, false)
            : null;

    /* Invariant: an exterior stop names the grid cell under its position, not the worldspace persistent cell. */
    private static OffscreenStop? Stop(string cellKey, float x, float y, float z, bool jump) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (!GameLoader.TryParseKey(cellKey, out var cell) || records.Winner(cell) is not { } record) return default(OffscreenStop?);
            if (RadicleCellFacts.IsInterior(cellKey) == true || records.Container(record).Worldspace is not { } world)
                return new OffscreenStop(x, y, z, RecordKey.Format(cell), null, jump);
            var grid = records.Environment.FindExteriorCell(world, Mathf.FloorToInt(x / WorldGrid.CellSizeFo4), Mathf.FloorToInt(y / WorldGrid.CellSizeFo4));
            var here = grid is { } found ? records.Info(found).FormKey : cell;
            return new OffscreenStop(x, y, z, RecordKey.Format(here), RecordKey.Format(world), jump);
        }, out var stop, ex => GD.PushWarning($"[Offscreen] cell {cellKey} not read: {ex.Message}")) ? stop : null;

    private static List<OffscreenStop> Stops(OffscreenActor actor, OffscreenStop goal) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var from = ToScene(actor.X, actor.Y, actor.Z);
            var to = ToScene(goal.X, goal.Y, goal.Z);
            var trip = RadicleNavGlobalTrips.PlanTripFor(records, new NavGlobalTripRequest(actor.Cell, goal.Cell,
                [(float)from.X, (float)from.Y, (float)from.Z], [(float)to.X, (float)to.Y, (float)to.Z], actor.RefKey));
            var stops = new List<OffscreenStop>();
            if (trip is null) return stops;
            var graph = RadicleNavTrips.GraphOf(records.Environment);
            foreach (var leg in trip.Legs)
            {
                var meshes = leg.Path.Select(spot => spot.Navmesh).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var mesh in meshes.Skip(1).SkipLast(1))
                    if (graph.NodeOf(mesh) is { } node && CellOfRecord(records, mesh) is { } cell && Stop(cell, node.X, node.Y, node.Z, false) is { } stop)
                        stops.Add(stop);
                if (leg.ExitDoor is not { } door) continue;
                if (Crossing(records, door, leg.DestinationCell) is not { } crossing) return [];
                stops.AddRange(crossing);
            }
            stops.Add(goal);
            return stops;
        }, out var route, ex => GD.PushWarning($"[Offscreen] {actor.RefKey}: route not planned: {ex.Message}")) ? route : [];

    private static OffscreenStop[]? Crossing(RecordSource records, string doorKey, string? destinationCell)
    {
        if (destinationCell is null || !GameLoader.TryParseKey(doorKey, out var door) || records.Winner(door) is not { } record
            || CellOfRecord(records, doorKey) is not { } doorCell) return null;
        var placed = records.PlacedReference(record);
        if (placed.Position is not { } at || placed.Teleport is not { } teleport
            || Stop(doorCell, at.X, at.Y, at.Z, false) is not { } before
            || Stop(destinationCell, teleport.Position.X, teleport.Position.Y, teleport.Position.Z, true) is not { } after) return null;
        return [before, after];
    }

    private static string? CellOfRecord(RecordSource records, string key) =>
        GameLoader.TryParseKey(key, out var parsed) && records.Winner(parsed) is { } record && records.Container(record).Cell is { } cell
            ? RecordKey.Format(cell)
            : null;

    private static bool IsLoaded(string refKey) =>
        ActorRegistry.Find(refKey)?.Node is { } live && GodotObject.IsInstanceValid(live)
        && live.IsInsideTree() && !live.IsQueuedForDeletion();

    private static void Leave(Node3D cell, Node3D puppet, double nowHours)
    {
        if (puppet.IsQueuedForDeletion() || !ActorRegistry.TryOwner(puppet, out var owner)) return;
        using var dynamic = puppet.GetMeta(NpcPuppetMeta.DynamicMeta, false);
        var refKey = owner.Discriminator;
        if (dynamic.AsBool() || !NpcPuppetMeta.IsAlive(puppet) || ActorCombat.Of(puppet)?.State.IsDead == true
            || string.Equals(refKey, ContainerLedger.Current.Companions.Current?.RefKey, StringComparison.OrdinalIgnoreCase))
        {
            Actors.Remove(refKey);
            return;
        }
        if (PersistentCell(refKey, AutosaveCellResetHost.CellKeyOf(cell)) is not { } cellKey) return;
        var interior = RadicleCellFacts.IsInterior(cellKey) == true;
        var at = interior ? cell.GlobalTransform.AffineInverse() * puppet.GlobalTransform : puppet.GlobalTransform;
        var units = at.Origin * WorldScale.Fo4UnitsPerMeter;
        if (Stop(cellKey, (float)units.X, (float)-units.Z, (float)units.Y, false) is not { } stop) return;
        using var resolved = puppet.GetMeta(NpcPuppetMeta.ResolvedMeta, "");
        var runner = puppet.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName);
        Unspawnable.Remove(refKey);
        Arrived.Remove(refKey);
        Actors.Put(new OffscreenActor
        {
            RefKey = refKey,
            BaseKey = owner.BaseFormKey,
            NpcKey = SpawnIdentity.KeyOf(owner.BaseFormKey, resolved.AsString()),
            Cell = stop.Cell,
            Worldspace = stop.Worldspace,
            X = stop.X,
            Y = stop.Y,
            Z = stop.Z,
            Yaw = (float)at.Basis.GetEuler().Y,
            Level = ActorCombat.Of(puppet)?.State is { LevelUnresolved: null } fought ? fought.StateLevel : null,
            Package = runner?.Current?.Id ?? "",
            Keeping = runner?.OwnKeeping,
            PackageStartHours = runner?.Current is null ? nowHours : runner.StartedHours,
            UpdatedHours = nowHours,
        });
    }

    private static string? PersistentCell(string refKey, string? departing) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (!GameLoader.TryParseKey(refKey, out var reference) || records.Winner(reference) is not { } placed
                || (records.Info(placed).RecordFlags & OffscreenActor.PersistentRecordFlag) == 0) return null;
            return departing ?? CellOfRecord(records, refKey);
        }, out var cell, ex => GD.PushWarning($"[Offscreen] {refKey}: placement record read failed: {ex.Message}")) ? cell : null;

    private static OffscreenSimulation? EnsureNode()
    {
        if (_node is not null && GodotObject.IsInstanceValid(_node)) return _node;
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }) return null;
        _node = new OffscreenSimulation { Name = nameof(OffscreenSimulation) };
        root.CallDeferred(Node.MethodName.AddChild, _node);
        return _node;
    }
}
