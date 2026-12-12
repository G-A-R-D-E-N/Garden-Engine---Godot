using Godot;
using System;
using System.Globalization;

namespace OpenCommonwealth;

internal sealed class WorldPlaySmokeHarness
{
    private int _smokeStage;
    private int _smokeWait;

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
