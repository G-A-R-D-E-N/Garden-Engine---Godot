using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal sealed class WorldPlaySmokeHarness
{
    private int _smokeStage;
    private int _smokeWait;
    private string? _powerGenerator;
    private string? _powerLight;
    private Vector3 _powerForward = Vector3.Forward;

    public static string WorkshopPowerSmokeArg()
    {
        var args = OS.GetCmdlineUserArgs();
        var at = Array.IndexOf(args, "--workshop-power-smoke");
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
    }

    public void StepWorkshopPowerSmoke(string shotPath, Node3D player, SceneTree tree, Func<Image?> grab)
    {
        if (++_smokeWait < 60)
            return;
        _smokeWait = 0;
        var stage = _smokeStage++;
        if (stage == 0) SpawnPowerPair(player, tree);
        else if (stage == 1) ConnectPowerPair(tree);
        else if (stage == 2) FrameShot(tree);
        else ReportPowerPair(shotPath, tree, grab);
    }

    private void SpawnPowerPair(Node3D player, SceneTree tree)
    {
        var view = tree.Root.GetCamera3D();
        var forward = view is null ? Vector3.Forward : (-view.GlobalBasis.Z with { Y = 0 }).Normalized();
        var side = forward.Cross(Vector3.Up).Normalized();
        var near = player.GlobalPosition + forward * 3f;
        _powerForward = forward;
        if (!PlayRecordAccess.TryReadRecords(records => PowerPair(new RadicleRecordReader(records)), out var pair, PowerReadFailed) || pair is not { } items)
        {
            PowerFail(tree, "no generator and light recipe with a baked model");
            return;
        }
        var generator = SpawnOnFloor(player, items.Generator, near - side * 1.5f);
        var light = SpawnOnFloor(player, items.Light, near + side * 1.5f);
        (_powerGenerator, _powerLight) = (generator.Token, light.Token);
        GD.Print($"[WorkshopSmoke] spawned generator={items.Generator.Recipe}->{items.Generator.Base} token={generator.Token} {generator.Why} light={items.Light.Recipe}->{items.Light.Base} token={light.Token} {light.Why}");
        if (_powerGenerator is null || _powerLight is null) PowerFail(tree, $"spawn failed: generator {generator.Why}, light {light.Why}");
    }

    private static ((string Recipe, string Base) Generator, (string Recipe, string Base) Light)? PowerPair(IRecordReader reader)
    {
        (string Recipe, string Base)? generator = null, light = null, consumer = null;
        foreach (var recipe in reader.Winners("COBJ"))
        {
            if (RecordRows.RecipeHeader(reader, recipe)?.Created is not { } made) continue;
            var facts = WorkshopPowerFacts.Of(reader, made);
            if (!facts.Connectable || !HasModel(made)) continue;
            if (generator is null && facts.Kind == PowerNodeKind.Generator && facts.Supply > 0) generator = (recipe, made);
            else if (facts.Kind == PowerNodeKind.Consumer)
            {
                consumer ??= (recipe, made);
                if (light is null && reader.Signature(made) == "LIGH") light = (recipe, made);
            }
            if (generator is { } g && light is { } l) return (g, l);
        }
        return generator is { } found && (light ?? consumer) is { } any ? (found, any) : null;
    }

    private static bool HasModel(string baseKey)
    {
        using var scene = BuiltObjectSpawner.SceneOf(baseKey);
        return scene is not null;
    }

    private static (string? Token, string Why) SpawnOnFloor(Node3D player, (string Recipe, string Base) item, Vector3 at)
    {
        using var query = PhysicsRayQueryParameters3D.Create(at + Vector3.Up * 5f, at + Vector3.Down * 1000f, Services.Physics.PhysicsLayers.PlayerMask);
        if (player is CollisionObject3D body) query.Exclude = [body.GetRid()];
        var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return (null, $"no floor under {at} (player at {player.GlobalPosition})");
        var point = hit["position"].AsVector3();
        if ((WorkshopScene.CellOf(hit["collider"].AsGodotObject() as Node) ?? LoadedCellAt(player.GetTree().Root, point)) is not { } cell)
            return (null, "no loaded cell at the spot");
        var local = cell.ToLocal(point);
        var built = BuiltObjectLedger.Current.Add(cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), item.Recipe, item.Base, local.X, local.Y, local.Z, 0);
        if (BuiltObjectSpawner.SpawnBuiltObject(cell, built) is not null) return (built.Token, "placed");
        BuiltObjectLedger.Current.Remove(built.Token);
        return (null, "spawner returned no node");
    }

    private static Node3D? LoadedCellAt(Node root, Vector3 point)
    {
        var grid = Services.Worldspace.WorldGrid.ToGrid(point);
        var pending = new Stack<Node>([root]);
        while (pending.TryPop(out var node))
        {
            if (node is Node3D spatial && spatial.HasMeta(CellCompiler.CellFormKeyMetadata))
            {
                if (Services.Worldspace.WorldGrid.ToGrid(spatial.GlobalPosition + new Vector3(1f, 0f, -1f)) == grid) return spatial;
                continue;
            }
            foreach (var child in node.GetChildren()) pending.Push(child);
        }
        return null;
    }

    private void ConnectPowerPair(SceneTree tree)
    {
        if (_powerGenerator is not { } from || _powerLight is not { } to) return;
        if (!PlayRecordAccess.TryReadRecords(records => WireThroughSession(new RadicleRecordReader(records), from, to), out var wire, PowerReadFailed) || wire is not { Connected: true })
        {
            PowerFail(tree, $"wire refused: {wire?.Status}");
            return;
        }
        GD.Print($"[WorkshopSmoke] wired {from} -> {to} through WorkshopSession: {wire.Status}");
    }

    private static WireResult? WireThroughSession(IRecordReader reader, string from, string to)
    {
        var pool = new ComponentPool(reader, new PlayerItems());
        var session = new WorkshopSession(new RecordWorkshopCatalog(reader, pool, Array.Empty<string>(), true), pool,
            _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks { Power = WorkshopPowerGrid.Current });
        session.Follow(new WireRequested(from));
        session.Follow(new WireTargetRequested(to));
        return session.LastWire;
    }

    private void FrameShot(SceneTree tree)
    {
        if (tree.Root.GetCamera3D() is not { } view || tree.GetFirstNodeInGroup(BuiltObjectSpawner.WireGroup) is not MeshInstance3D wire) return;
        var target = wire.GlobalTransform * wire.GetAabb().GetCenter();
        var space = view.GetWorld3D().DirectSpaceState;
        foreach (var turn in new[] { 0f, 180f, 30f, -30f, 150f, -150f })
        {
            var eye = target - _powerForward.Rotated(Vector3.Up, Mathf.DegToRad(turn)) * 7f + Vector3.Up * 2.5f;
            if (!Clear(space, eye, target) || !Clear(space, target, eye)) continue;
            var shot = new Camera3D { Name = "PowerShotCamera", Fov = view.Fov, Near = view.Near, Far = view.Far, CullMask = view.CullMask, Attributes = view.Attributes, Compositor = view.Compositor, Environment = view.Environment };
            tree.Root.AddChild(shot);
            shot.LookAtFromPosition(eye, target, Vector3.Up);
            shot.MakeCurrent();
            GD.Print($"[WorkshopSmoke] shot camera at {eye} looking at {target} turn={turn}");
            return;
        }
        GD.Print($"[WorkshopSmoke] shot camera: no clear view of {target}, keeping the player camera");
    }

    private static bool Clear(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to)
    {
        using var query = PhysicsRayQueryParameters3D.Create(from, to, Services.Physics.PhysicsLayers.PlayerMask);
        return space.IntersectRay(query).Count == 0;
    }

    private void ReportPowerPair(string shotPath, SceneTree tree, Func<Image?> grab)
    {
        var grid = WorkshopPowerGrid.Current;
        var drawn = tree.GetNodesInGroup(BuiltObjectSpawner.WireGroup);
        var generated = PlayRecordAccess.TryReadRecords(records => new WorkshopDefenseRuntime(new RadicleRecordReader(records),
            new Dictionary<string, WorkshopItem>()).GeneratedPower(), out int power, PowerReadFailed) ? power : -1;
        var lit = _powerLight is { } light && grid.IsPowered(light);
        var ok = drawn.Count >= 1 && generated > 0 && lit;
        foreach (var node in drawn)
            if (node is MeshInstance3D wire) GD.Print($"[WorkshopSmoke] wire {wire.Name} from={wire.GlobalPosition} aabb={wire.GetAabb()} look={BuiltObjectSpawner.WireLook}");
        GD.Print($"[WorkshopSmoke] {(ok ? "PASS" : "FAIL")} wires_drawn={drawn.Count} grid_wires={grid.Wires.Count} generated_power={generated} light_powered={lit}");
        if (shotPath != "")
        {
            using var shot = grab();
            GD.Print($"[WorkshopSmoke] shot {shotPath}: {shot?.SavePng(shotPath)}");
        }
        tree.Quit(ok ? 0 : 1);
    }

    private static void PowerReadFailed(Exception error) => GD.PushWarning($"[WorkshopSmoke] record read failed: {error.Message}");

    private static void PowerFail(SceneTree tree, string why)
    {
        GD.Print($"[WorkshopSmoke] FAIL {why}");
        tree.Quit(1);
    }

    public static void ParseArgs(
        ref Vector2I startCell,
        ref string manifestPath,
        ref string shotPath,
        ref int smokeFrames,
        ref string travelSmoke)
    {
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i + 1 < args.Length; i++)
        {
            switch (args[i])
            {
                case "--start":
                    var p = args[i + 1].Split(',');
                    if (p.Length == 2 && int.TryParse(p[0], out int x) && int.TryParse(p[1], out int y))
                        startCell = new(x, y);
                    break;
                case "--manifest":
                    manifestPath = args[i + 1];
                    break;
                case "--shot":
                    shotPath = args[i + 1];
                    break;
                case "--smoke":
                    int.TryParse(args[i + 1], out smokeFrames);
                    break;
                case "--travel-smoke":
                    travelSmoke = args[i + 1];
                    break;
            }
        }
    }

    public void StepTravelSmoke(
        string travelSmoke,
        PlayCellTravelHelper travel,
        Node3D player,
        WorldspaceStreamer streamer,
        SceneTree tree,
        Action<Node3D, string?, Transform3D> onDoorTravel)
    {
        if (travel.Traveling || ++_smokeWait < 10)
            return;
        _smokeWait = 0;
        var parts = travelSmoke.Split('|');
        if (parts.Length < 3 || !TryParseVector(parts[1], out var insideTarget) || !TryParseVector(parts[2], out var outsideTarget))
        {
            GD.Print($"[WorldPlay] TRAVEL-SMOKE FAIL invalid --travel-smoke spec: {travelSmoke}");
            tree.Quit(1);
            return;
        }
        var door = new Node3D { Name = "SmokeDoor" };
        switch (_smokeStage++)
        {
            case 0:
                onDoorTravel(door, parts[0], new Transform3D(Basis.Identity, insideTarget));
                break;
            case 1:
                bool inside = travel.InInterior && travel.Interior != null && player.GlobalPosition.DistanceTo(insideTarget) < 1.5f;
                GD.Print($"[WorldPlay] TRAVEL-SMOKE enter {(inside ? "PASS" : "FAIL")} interior={travel.InteriorKey} player={player.GlobalPosition}");
                if (!inside)
                {
                    tree.Quit(1);
                    return;
                }
                onDoorTravel(door, null, new Transform3D(Basis.Identity, outsideTarget));
                break;
            default:
                bool outside = !travel.InInterior && travel.Interior == null && streamer.IsInsideTree() && player.GlobalPosition.DistanceTo(outsideTarget) < 15f;
                GD.Print($"[WorldPlay] TRAVEL-SMOKE return {(outside ? "PASS" : "FAIL")} player={player.GlobalPosition} resident={streamer.ResidentCount}");
                tree.Quit(outside ? 0 : 1);
                break;
        }
    }

    private static bool TryParseVector(string s, out Vector3 result)
    {
        result = Vector3.Zero;
        var c = s.Split(',');
        if (c.Length != 3
            || !float.TryParse(c[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
            || !float.TryParse(c[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
            || !float.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
            return false;
        result = new Vector3(x, y, z);
        return true;
    }
}
