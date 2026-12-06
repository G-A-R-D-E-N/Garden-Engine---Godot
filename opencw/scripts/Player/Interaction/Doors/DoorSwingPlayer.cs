using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

// Requires: main thread only; one player node per door, a child of the door, rotating or sliding it from its rest transform (see opencw-interact-doors.md).
public partial class DoorSwingPlayer : Node
{
    private const string ChildName = "DoorSwingPlayer";

    internal static bool Enabled { get; set; }

    private Node3D _door = null!;
    private DoorSwing _swing = null!;
    private DoorSwingPlan _plan = null!;
    private Transform3D _rest;

    public static void Play(Node3D door, bool open, DoorSwingPlan plan)
    {
        if (door.GetNodeOrNull<DoorSwingPlayer>(ChildName) is { } existing)
        {
            existing._swing.Command(open);
            existing.SetProcess(true);
            return;
        }
        var swing = new DoorSwing(plan, !open);
        swing.Command(open);
        Attach(door, swing, plan);
    }

    // Requires: called after the door node is in its closed rest pose, as a freshly loaded cell holder is; a closed door with no player needs nothing.
    public static void Restore(Node3D door, bool open)
    {
        if (!Enabled || door.IsInGroup("teleport_doors")) return;
        if (door.GetNodeOrNull<DoorSwingPlayer>(ChildName) is { } existing)
        {
            existing._swing.Snap(open);
            existing.Apply();
        }
        else if (open)
        {
            var plan = DoorBaseLookup.SwingPlanOf(door);
            Attach(door, new DoorSwing(plan, true), plan);
        }
    }

    private static void Attach(Node3D door, DoorSwing swing, DoorSwingPlan plan)
    {
        var player = new DoorSwingPlayer { Name = ChildName, _door = door, _swing = swing, _plan = plan, _rest = door.Transform };
        door.AddChild(player);
        player.Apply();
    }

    public override void _Process(double delta)
    {
        var moving = _swing.Advance((float)delta);
        Apply();
        if (!moving) SetProcess(false);
    }

    private void Apply()
    {
        var progress = _swing.Progress;
        _door.Transform = _plan.Style == DoorSwingStyle.Slide
            ? new Transform3D(_rest.Basis, _rest.Origin + _rest.Basis.X * (DoorSwingPlan.FallbackSlideMeters * progress))
            : new Transform3D(_rest.Basis * new Basis(Vector3.Up, DoorSwingPlan.FallbackHingeRadians * progress), _rest.Origin);
    }
}
