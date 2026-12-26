namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Workshop;
using Vector3 = Godot.Vector3;

public sealed record WorkshopWireLook(double Thickness, double Slack)
{
    public const string DefaultObject = "WorkshopSplineObject";

    public static WorkshopWireLook Defaults { get; } = new(DefaultOf("graphics.workshop_wire_thickness"), DefaultOf("graphics.workshop_wire_slack"));

    private static double DefaultOf(string id) => DefaultSettingDefs.All.First(def => def.Id == id).Default.Number;
}

internal static class WorkshopPowerWireRenderer
{
    public const string WireGroup = "workshop_wires";

    private static readonly Callable RedrawWires = Callable.From(() => DrawWires(WorkshopPowerGrid.Current, _powerNodes));
    private sealed record DrawnWire(MeshInstance3D Node, Vector3 From, Vector3 End, WorkshopWireLook Look, Node3D A, Node3D B);

    private static readonly Dictionary<(string A, string B), DrawnWire> Wires = new();
    private static readonly Dictionary<string, (Vector3 Size, Vector3 Center)?> AttachBoxes = new(StringComparer.Ordinal);
    private static (int Slices, Color Color)? _wireSpline;
    private static Dictionary<string, Node3D> _powerNodes = new();
    private static bool _wireSplineRead;
    private static int _recordCacheSession = int.MinValue;

    public static WorkshopWireLook WireLook { get; private set; } = WorkshopWireLook.Defaults;

    public static void SetWireLook(WorkshopWireLook look, Dictionary<string, Node3D> powerNodes)
    {
        WireLook = look;
        DrawWires(WorkshopPowerGrid.Current, powerNodes);
    }

    public static int DrawWires(WorkshopPowerGrid grid, Dictionary<string, Node3D> powerNodes)
    {
        _powerNodes = powerNodes;
        RefreshRecordCaches();
        var inGrid = grid.Wires.ToHashSet();
        foreach (var gone in Wires.Where(pair => !inGrid.Contains(pair.Key) || !LiveNode(powerNodes, pair.Key.A, out _) || !LiveNode(powerNodes, pair.Key.B, out _)
                     || !GodotObject.IsInstanceValid(pair.Value.Node)).Select(pair => pair.Key).ToList())
        {
            if (GodotObject.IsInstanceValid(Wires[gone].Node)) Wires[gone].Node.QueueFree();
            Wires.Remove(gone);
        }
        if (WireSpline() is not { } spline) return Wires.Count;
        foreach (var wire in grid.Wires) DrawWire(powerNodes, wire, spline);
        return Wires.Count;
    }

    public static (string A, string B)? WireAlong(Vector3 from, Vector3 to, float radius, Func<Vector3, bool> area)
    {
        const int segments = 12;
        (string A, string B)? found = null;
        var nearest = double.MaxValue;
        foreach (var (wire, drawn) in Wires)
        {
            if (!GodotObject.IsInstanceValid(drawn.Node) || !drawn.Node.IsInsideTree()) continue;
            var sag = drawn.Look.Slack * drawn.End.Length();
            var start = drawn.Node.ToGlobal(Vector3.Zero);
            for (var i = 1; i <= segments; i++)
            {
                var next = drawn.Node.ToGlobal(SharedAssets.WirePoint(drawn.End, sag, (double)i / segments));
                var closest = Geometry3D.GetClosestPointsBetweenSegments(from, to, start, next);
                start = next;
                var along = from.DistanceTo(closest[0]);
                if (along >= nearest || closest[0].DistanceTo(closest[1]) > radius || !area(closest[1])) continue;
                (found, nearest) = (wire, along);
            }
        }
        return found;
    }

    private static void DrawWire(Dictionary<string, Node3D> powerNodes, (string A, string B) wire, (int Slices, Color Color) spline)
    {
        if (!LiveNode(powerNodes, wire.A, out var a) || !LiveNode(powerNodes, wire.B, out var b) || a.GetParent() is not Node3D cell) return;
        var from = cell.ToLocal(AttachPoint(a));
        var end = cell.ToLocal(AttachPoint(b)) - from;
        var look = WireLook;
        Wires.TryGetValue(wire, out var drawn);
        if (drawn is not null && (drawn.A != a || drawn.B != b || drawn.Node.GetParent() != cell))
        {
            DropWire(wire, drawn.Node);
            drawn = null;
        }
        if (drawn is not null && drawn.From.IsEqualApprox(from) && drawn.End.IsEqualApprox(end) && drawn.Look == look) return;
        var node = drawn?.Node ?? NewWireNode(cell, wire, a, b);
        node.Mesh = SharedAssets.WireMesh(end, look.Slack * end.Length(), Math.Max(0.002, look.Thickness * 0.5 * WorldScale.Fo4ToGodot), spline.Slices, spline.Color);
        node.Position = from;
        Wires[wire] = new DrawnWire(node, from, end, look, a, b);
    }

    private static bool LiveNode(Dictionary<string, Node3D> powerNodes, string token, out Node3D node) =>
        powerNodes.TryGetValue(token, out node!) && GodotObject.IsInstanceValid(node) && node.IsInsideTree();

    private static MeshInstance3D NewWireNode(Node3D cell, (string A, string B) wire, Node3D a, Node3D b)
    {
        var node = new MeshInstance3D { Name = $"Wire_{wire.A}_{wire.B}".ValidateNodeName() };
        node.AddToGroup(WireGroup);
        cell.AddChild(node);
        var drop = Callable.From(() => DropWire(wire, node));
        a.Connect(Node.SignalName.TreeExiting, drop, (uint)GodotObject.ConnectFlags.OneShot);
        b.Connect(Node.SignalName.TreeExiting, drop, (uint)GodotObject.ConnectFlags.OneShot);
        return node;
    }

    private static void DropWire((string A, string B) wire, MeshInstance3D node)
    {
        if (!Wires.TryGetValue(wire, out var drawn) || drawn.Node != node) return;
        Wires.Remove(wire);
        if (GodotObject.IsInstanceValid(node)) node.QueueFree();
        foreach (var end in new[] { drawn.A, drawn.B }.Where(end => GodotObject.IsInstanceValid(end) && !end.IsConnected(Node.SignalName.TreeEntered, RedrawWires)))
            end.Connect(Node.SignalName.TreeEntered, RedrawWires, (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
    }

    private static void RefreshRecordCaches()
    {
        if (_recordCacheSession == PlayRecordAccess.RecordSessionId) return;
        _recordCacheSession = PlayRecordAccess.RecordSessionId;
        AttachBoxes.Clear();
        (_wireSpline, _wireSplineRead) = (null, false);
    }

    private static Vector3 AttachPoint(Node3D node)
    {
        var baseKey = node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : string.Empty;
        if (!AttachBoxes.TryGetValue(baseKey, out var box) && TryAttachBox(baseKey, out box)) AttachBoxes[baseKey] = box;
        return box is { } top ? node.ToGlobal(top.Center + Vector3.Up * (top.Size.Y * 0.5f)) : node.GlobalPosition;
    }

    private static bool TryAttachBox(string baseKey, out (Vector3 Size, Vector3 Center)? box)
    {
        box = null;
        if (baseKey.Length == 0) return true;
        var warn = (Exception ex) => GD.PushWarning($"BuiltObjectSpawner.AttachBox {baseKey} record read failed, retried on the next draw: {ex.Message}");
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = warn };
            return (Box: WorkshopFootprint.Probe(reader.BoundsOf(baseKey), WorldScale.Fo4ToGodot), Clean: reader.FailureCount == 0);
        }, out var found, warn);
        box = found.Box;
        return read && found.Clean;
    }

    private static (int Slices, Color Color)? WireSpline()
    {
        if (_wireSplineRead) return _wireSpline;
        var warn = (Exception ex) => GD.PushWarning($"BuiltObjectSpawner.WireSpline record read failed, retried on the next draw: {ex.Message}");
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = warn };
            return (Spline: ReadWireSpline(reader), Clean: reader.FailureCount == 0);
        }, out var found, warn);
        _wireSplineRead = read && found.Clean;
        _wireSpline = _wireSplineRead ? found.Spline : null;
        if (_wireSplineRead && _wireSpline is null) GD.PushWarning($"[Workshop] the {WorkshopWireLook.DefaultObject} default object names no wire spline; power wires are not drawn.");
        return _wireSpline;
    }

    private static (int Slices, Color Color)? ReadWireSpline(IRecordReader reader)
    {
        if (reader.FindEditorId(WorkshopWireLook.DefaultObject, "DFOB") is not { } dfob || reader.Scalar(dfob, "DFOB\\Object") is not { Length: > 0 } bnds
            || reader.EditorId(bnds) is not { } name) return null;
        var slices = int.TryParse(reader.Scalar(bnds, "BNDS\\DefaultSlices"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;
        var color = new Color(
            SplineChannel(reader, bnds, "BNDS\\DefaultColorRed"),
            SplineChannel(reader, bnds, "BNDS\\DefaultColorGreen"),
            SplineChannel(reader, bnds, "BNDS\\DefaultColorBlue"));
        GD.Print($"[Workshop] wire spline {name} slices={slices} color={color.R:0.###},{color.G:0.###},{color.B:0.###}");
        return (slices, color);
    }

    private static float SplineChannel(IRecordReader reader, string bnds, string fieldPath) =>
        float.TryParse(reader.Scalar(bnds, fieldPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0f;
}
}
