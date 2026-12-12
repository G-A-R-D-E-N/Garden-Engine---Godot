using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public partial class DoorSwingPlayer : Node
{
    private const string ChildName = "DoorSwingPlayer";

    internal static bool PlaybackEnabled { get; set; }

    private Node3D _door = null!;
    private DoorSwing _swing = null!;
    private DoorSwingPlan _plan = null!;
    private Transform3D _rest;
    private bool _active;
    private bool _carveOpen;

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(_active);
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _active = false;
            _door = null!;
        }
        base._Notification(what);
    }

    public static void Play(Node3D door, bool open, DoorSwingPlan plan)
    {
        if (!GodotObject.IsInstanceValid(door)) return;
        if (door.GetNodeOrNull<DoorSwingPlayer>(ChildName) is { } existing)
        {
            if (existing._carveOpen != open)
            {
                existing._carveOpen = open;
                NavDoorCarve.CarveDoor(door, NavDoorCarve.ShouldCarve(door, open));
            }
            existing._swing.Command(open);
            existing._active = true;
            existing.SetProcess(true);
            return;
        }
        var swing = new DoorSwing(plan, !open);
        swing.Command(open);
        NavDoorCarve.CarveDoor(door, NavDoorCarve.ShouldCarve(door, open));
        AttachSwing(door, swing, plan, active: true, carveOpen: open);
    }

    public static void Restore(Node3D door, bool open)
    {
        if (!PlaybackEnabled || !GodotObject.IsInstanceValid(door) || door.IsInGroup("teleport_doors")) return;
        if (door.GetNodeOrNull<DoorSwingPlayer>(ChildName) is { } existing)
        {
            existing._swing.Snap(open);
            existing._active = false;
            existing.SetProcess(false);
            existing._carveOpen = open;
            existing.ApplySwing();
        }
        else if (open)
        {
            var plan = DoorBaseLookup.SwingPlanOf(door);
            AttachSwing(door, new DoorSwing(plan, true), plan, active: false, carveOpen: open);
        }
        NavDoorCarve.CarveDoor(door, NavDoorCarve.ShouldCarve(door, open));
    }

    private static void AttachSwing(Node3D door, DoorSwing swing, DoorSwingPlan plan, bool active, bool carveOpen)
    {
        var player = new DoorSwingPlayer { Name = ChildName, _door = door, _swing = swing, _plan = plan, _rest = door.Transform, _active = active, _carveOpen = carveOpen };
        door.AddChild(player);
        player.SetProcess(active);
        player.ApplySwing();
    }

    public override void _Process(double delta)
    {
        if (!IsInstanceValid(_door))
        {
            _active = false;
            SetProcess(false);
            return;
        }
        if (!double.IsFinite(delta) || delta <= 0.0) return;
        var moving = _swing.Advance((float)System.Math.Min(delta, 0.05));
        ApplySwing();
        if (!moving)
        {
            _active = false;
            SetProcess(false);
        }
    }

    private void ApplySwing()
    {
        if (!IsInstanceValid(_door)) return;
        var progress = _swing.Progress;
        _door.Transform = _plan.Style == DoorSwingStyle.Slide
            ? new Transform3D(_rest.Basis, _rest.Origin + _rest.Basis.X * (DoorSwingPlan.FallbackSlideMeters * progress))
            : new Transform3D(_rest.Basis * new Basis(Vector3.Up, DoorSwingPlan.FallbackHingeRadians * progress), _rest.Origin);
    }
}
