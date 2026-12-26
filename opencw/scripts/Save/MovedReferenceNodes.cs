using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed record PlacedObject(string Key, string BaseKey, string BaseSignature, ReferenceRecordPose Pose, string? CellKey, bool Movable);

internal static class MovedReferenceNodes
{
    private const string FormKeyMeta = "fo4_form_key";
    internal const string AuthoredMeta = "fo4_authored_transform";
    private const string CopyMeta = "fo4_moved_copy";
    private const string AwayMeta = "fo4_moved_away";
    private static bool _stamped;

    // Answers placed non-actor references only; actors are saved with their own state.
    public static PlacedObject? Read(string refKey) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (!GameLoader.TryParseKey(refKey, out var parsed) || records.Winner(parsed) is not { } record
                || records.Info(record).Signature != "REFR") return null;
            var placed = records.PlacedReference(record);
            if (placed.Position is not { } at || placed.Base is not { } baseKey || records.Winner(baseKey) is not { } baseRecord) return null;
            var signature = records.Info(baseRecord).Signature;
            var movable = signature is not ("SCOL" or "TREE" or "FLOR" or "TERM" or "EXPL");
            var turn = placed.Rotation;
            var cell = records.Container(record).Cell;
            return new PlacedObject(refKey, RecordKey.Format(baseKey), signature,
                new ReferenceRecordPose(at.X, at.Y, at.Z, turn?.X ?? 0f, turn?.Y ?? 0f, turn?.Z ?? 0f, placed.Scale ?? 1f),
                cell is { } held ? RecordKey.Format(held) : null, movable);
        }, out PlacedObject? found, ex => GD.PushWarning($"[MovedReferences] {refKey}: record read failed: {ex.Message}")) ? found : null;

    public static double? RecordScale(string refKey) =>
        PlayRecordAccess.TryReadRecords(records => GameLoader.TryParseKey(refKey, out var parsed) && records.Winner(parsed) is { } record
                && records.Info(record).Signature is "REFR" or "ACHR"
                    ? records.PlacedReference(record).Scale ?? 1f
                    : (float?)null,
            out float? found, ex => GD.PushWarning($"[MovedReferences] {refKey}: record read failed: {ex.Message}")) ? found : null;

    // Overlays the stored transform on where the plugin placed a reference.
    public static PlacementLocation? Overlay(string refKey, PlacementLocation? record)
    {
        if (record is not { } at || MovedReferences.Find(refKey) is not { } row) return record;
        if (row.Position is { } p) at = at with { X = (float)p[0], Y = (float)p[1], Z = (float)p[2] };
        if (row.Angle is { } a) at = at with { Heading = (float)a[2] };
        if (row.Cell is { } cell)
            at = at with { CellKey = cell, IsInterior = RadicleCellFacts.IsInterior(cell), WorldspaceKey = RadicleCellFacts.WorldspaceOf(cell) };
        return at;
    }

    public static void Apply(Node root)
    {
        if (MovedReferences.Current.IsEmpty && !_stamped) return;
        var cellKey = AutosaveCellResetHost.CellKeyOf(root);
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(root, cellKey, present);
        if (root is Node3D cell && cellKey is not null) SpawnArrivals(cell, cellKey, present);
    }

    public static void Stamp(Node3D node)
    {
        _stamped = true;
        if (!node.HasMeta(AuthoredMeta)) node.SetMeta(AuthoredMeta, World(node));
    }

    // Stores where a live node now stands. The caller stamped the node before it moved.
    public static void Keep(GameSession? session, PlacedObject placed, Node3D node, string? cell)
    {
        var authored = node.GetMeta(AuthoredMeta).AsTransform3D();
        var now = World(node);
        var moved = (now.Origin - authored.Origin) / WorldScale.Fo4ToGodot;
        var pose = placed.Pose;
        double[] position = [pose.X + moved.X, pose.Y - moved.Z, pose.Z + moved.Y];
        var turn = now.Basis.Orthonormalized() * authored.Basis.Orthonormalized().Inverse();
        double[] angle = turn.IsEqualApprox(Basis.Identity)
            ? [pose.Rx, pose.Ry, pose.Rz]
            : Angles(turn * Turn(pose.Rx, pose.Ry, pose.Rz));
        var held = cell is null ? null : HeldCell(placed, cell, node.HasMeta(CopyMeta));
        MovedReferences.Change(placed.Key, placed.BaseKey, pose,
            row => row with { Position = position, Angle = angle, Cell = cell is null ? row.Cell : held });
        SyncPersistent(session, placed, position, cell);
    }

    public static void Put(GameSession? session, PlacedObject placed, double[]? position, double[]? angle, string? cell, bool detached = false)
    {
        var held = cell is null ? null : HeldCell(placed, cell, detached);
        MovedReferences.Change(placed.Key, placed.BaseKey, placed.Pose, row => row with
        {
            Position = position ?? row.Position,
            Angle = angle ?? row.Angle,
            Cell = cell is null ? row.Cell : held,
        });
        if (position is not null)
        {
            SyncPersistent(session, placed, position, cell);
        }
        else if (cell is not null && session is not null && session.IsPersistent(placed.Key))
        {
            var preserved = MovedReferences.Find(placed.Key)?.Position is { } stored
                ? stored
                : session.PersistentPositionOf(placed.Key) is { } existing
                    ? [existing.X, existing.Y, existing.Z]
                    : null;
            if (preserved is not null)
                SyncPersistent(session, placed, preserved, cell);
        }
    }

    public static void Refresh(Node3D node, string refKey)
    {
        if (MovedReferences.Find(refKey) is null && !node.HasMeta(AuthoredMeta)) return;
        var bounds = node.IsInsideTree() ? NavObstacleBinder.MeasureWorldBounds(node) : null;
        ApplyNode(node, refKey, CellAbove(node));
        if (!node.IsQueuedForDeletion() && node.IsInsideTree())
            NavService.NotifyNodeMoved(node, PlayTravelRouter.NormalizeKey(refKey), bounds);
    }

    // Puts a reference that has just been moved into another cell into that cell when it is already loaded.
    public static void Arrive(SceneTree tree, string refKey)
    {
        foreach (var copy in tree.GetNodesInGroup(CopyMeta).OfType<Node3D>()
                     .Where(copy => PlayTravelRouter.KeysEqual(copy.GetMeta(FormKeyMeta).AsString(), refKey)).ToArray())
            ApplyNode(copy, refKey, CellAbove(copy));
        if (MovedReferences.Find(refKey)?.Cell is not { } cellKey) return;
        foreach (var cell in tree.Root.FindChildren("*", "Node3D", true, false).OfType<Node3D>()
                     .Where(node => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(node), cellKey)).ToArray())
            Apply(cell);
    }

    public static (double X, double Y, double Z)? PositionOf(string refKey) =>
        MovedReferences.Find(refKey) is { Position: { } p } ? (p[0], p[1], p[2]) : null;

    private static void SyncPersistent(GameSession? session, PlacedObject placed, double[] position, string? cell)
    {
        if (session is null || !session.IsPersistent(placed.Key)) return;
        session.TrySetPersistentPosition(placed.Key, position[0], position[1], position[2],
            cell ?? session.PersistentCellOf(placed.Key) ?? placed.CellKey);
    }

    // Inside one worldspace a loaded node stays with its own grid cell; a detached one needs the destination stored to be shown there.
    private static string? HeldCell(PlacedObject placed, string cell, bool detached)
    {
        if (placed.CellKey is not { } home || PlayTravelRouter.KeysEqual(cell, home)) return null;
        var indoors = RadicleCellFacts.IsInterior(cell) == true || RadicleCellFacts.IsInterior(home) == true;
        var from = RadicleCellFacts.WorldspaceOf(home);
        var to = RadicleCellFacts.WorldspaceOf(cell);
        return detached || indoors || from is not null && to is not null && !PlayTravelRouter.KeysEqual(from, to) ? cell : null;
    }

    private static void Walk(Node node, string? cellKey, HashSet<string> present)
    {
        foreach (var child in node.GetChildren())
        {
            if (!GodotObject.IsInstanceValid(child) || child.IsQueuedForDeletion()) continue;
            var here = AutosaveCellResetHost.CellKeyOf(child) ?? cellKey;
            if (child is Node3D holder && holder.HasMeta(FormKeyMeta) && holder.GetMeta(FormKeyMeta).AsString() is { Length: > 0 } key)
            {
                present.Add(PlayTravelRouter.NormalizeKey(key));
                ApplyNode(holder, key, here);
                if (holder.IsQueuedForDeletion()) continue;
            }
            Walk(child, here, present);
        }
    }

    private static void ApplyNode(Node3D node, string key, string? cellKey)
    {
        var row = MovedReferences.Find(key);
        var copy = node.HasMeta(CopyMeta);
        if (copy && (row?.Cell is null || !PlayTravelRouter.KeysEqual(row.Cell, cellKey)))
        {
            node.GetParent()?.RemoveChild(node);
            node.QueueFree();
            return;
        }
        if (row is null && !node.HasMeta(AuthoredMeta)) return;
        Stamp(node);
        Place(node, node.GetMeta(AuthoredMeta).AsTransform3D(), row);
        if (row is not null)
            OpenCommonwealth.Services.Gameplay.ClutterBodies.SyncRestoredTransform(node);
        var away = !copy && row?.Cell is { } held && !PlayTravelRouter.KeysEqual(held, cellKey);
        if (away)
        {
            node.SetMeta(AwayMeta, true);
            TakenReference.SetTaken(node, true);
        }
        else if (node.HasMeta(AwayMeta))
        {
            node.RemoveMeta(AwayMeta);
            TakenReference.SetTaken(node, false);
        }
    }

    private static void Place(Node3D node, Transform3D authored, MovedReferenceRow? row)
    {
        var target = authored;
        if (row?.Angle is { } a)
            target.Basis = Turn(a[0], a[1], a[2]) * Turn(row.Record[3], row.Record[4], row.Record[5]).Inverse() * authored.Basis;
        if (row?.Scale is { } scale)
            target.Basis *= Basis.FromScale(Vector3.One * (float)(scale / row.Record[6]));
        if (row?.Position is { } p)
            target.Origin = authored.Origin + ToGodot([p[0] - row.Record[0], p[1] - row.Record[1], p[2] - row.Record[2]]);
        var parent = ParentWorld(node);
        node.Transform = parent.AffineInverse() * target;
    }

    private static void SpawnArrivals(Node3D cell, string cellKey, HashSet<string> present)
    {
        var added = false;
        foreach (var row in MovedReferences.Current.All.Where(row => PlayTravelRouter.KeysEqual(row.Cell, cellKey)).ToArray())
        {
            if (present.Contains(PlayTravelRouter.NormalizeKey(row.Ref)) || ContainerLedger.Current.IsTaken(row.Ref)
                || Read(row.Ref) is not { } placed) continue;
            using var scene = BuiltObjectSpawner.SceneOf(row.Base);
            var node = (scene is null ? null : BuiltObjectSpawner.InstantiateBuilt(scene)) ?? new Node3D();
            node.Name = "Moved_" + row.Ref.Replace(':', '_').Replace('.', '_');
            node.SetMeta(FormKeyMeta, row.Ref);
            node.SetMeta("fo4_base_form_key", row.Base);
            node.SetMeta("fo4_base_type", RecordVocabulary.ClassName(placed.BaseSignature));
            node.SetMeta(CopyMeta, true);
            node.AddToGroup(CopyMeta);
            if (CellCompiler.InteractiveGroup(RecordVocabulary.ClassName(placed.BaseSignature)) is { } interactive)
                node.AddToGroup(interactive);
            var pose = placed.Pose;
            node.SetMeta(AuthoredMeta, new Transform3D(
                PlacedRefBasis.EulerBasis((float)pose.Rx, (float)pose.Ry, (float)pose.Rz, (float)pose.Scale),
                ToGodot([pose.X, pose.Y, pose.Z])));
            _stamped = true;
            cell.AddChild(node);
            ApplyNode(node, row.Ref, cellKey);
            added = true;
        }
        if (added) ReferenceEnable.Register(cell);
    }

    internal static string? CellAbove(Node node)
    {
        for (var at = node; at is not null; at = at.GetParent())
            if (AutosaveCellResetHost.CellKeyOf(at) is { } key) return key;
        return null;
    }

    internal static Transform3D WorldOf(Node3D node) => World(node);

    internal static bool IsSignificantMove(Transform3D authored, Transform3D now, double minPosMeters = 0.01, double minAngleRad = 0.02)
    {
        if (now.Origin.DistanceSquaredTo(authored.Origin) > minPosMeters * minPosMeters) return true;
        var delta = now.Basis.Orthonormalized() * authored.Basis.Orthonormalized().Inverse();
        double trace = Math.Clamp((delta.X.X + delta.Y.Y + delta.Z.Z - 1.0) * 0.5, -1.0, 1.0);
        return Math.Acos(trace) > minAngleRad;
    }

    private static Transform3D ParentWorld(Node3D node)
    {
        var world = Transform3D.Identity;
        for (var up = node.GetParent(); up is Node3D parent; up = parent.GetParent()) world = parent.Transform * world;
        return world;
    }

    private static Transform3D World(Node3D node) => ParentWorld(node) * node.Transform;

    private static Basis Turn(double x, double y, double z) => PlacedRefBasis.EulerBasis((float)x, (float)y, (float)z, 1f);

    private static Vector3 ToGodot(double[] at) => new Vector3((float)at[0], (float)at[2], -(float)at[1]) * WorldScale.Fo4ToGodot;

    // Constraint: inverts Fo4Rotation.GodotMatrix, which is M * Rx(-x) * Ry(-y) * Rz(-z) * transpose(M).
    internal static double[] Angles(Basis rotation)
    {
        var axes = new Basis(new Vector3(1, 0, 0), new Vector3(0, 0, -1), new Vector3(0, 1, 0));
        var r = axes.Transposed() * rotation * axes;
        var cosY = Math.Sqrt(r.X.X * r.X.X + r.Y.X * r.Y.X);
        var y = Math.Atan2(r.Z.X, cosY);
        var locked = cosY < 0.000001;
        var x = locked ? Math.Atan2(r.Y.Z, r.Y.Y) : Math.Atan2(-r.Z.Y, r.Z.Z);
        var z = locked ? 0 : Math.Atan2(-r.Y.X, r.X.X);
        return [-x, -y, -z];
    }
}
