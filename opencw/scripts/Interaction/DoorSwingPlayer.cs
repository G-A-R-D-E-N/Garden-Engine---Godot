using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

public partial class DoorSwingPlayer : Node
{
    private const string ChildName = "DoorSwingPlayer";
    private const string NoSwingMeta = "oc_no_door_swing";

    private MovingPartRig _rig = null!;
    private DoorSwing _swing = null!;
    private NavAabb? _closedBounds;

    public bool IsOpen => _swing.Phase is DoorSwingPhase.Open or DoorSwingPhase.Opening;

    public static DoorSwingPlayer? Of(Node3D door) => door.GetNodeOrNull<DoorSwingPlayer>(ChildName);

    internal static NavAabb? ClosedBoundsOf(Node3D door) => Of(door)?._closedBounds;

    public static DoorSwingPlayer? For(Node3D door, bool open)
    {
        if (Of(door) is { } existing) return existing;
        if (!open || !door.Visible || door.HasMeta(NoSwingMeta)) return null;
        var plan = DoorBaseLookup.SwingPlanOf(door);
        if (!plan.FromSequence) return null;
        var closedBounds = door.IsInsideTree() ? NavObstacleBinder.MeasureLocalBounds(door) : null;
        if (MovingPartRig.ForDoor(door, out var retry) is not { } rig)
        {
            if (!retry) door.SetMeta(NoSwingMeta, true);
            return null;
        }
        var player = new DoorSwingPlayer { Name = ChildName, _rig = rig, _swing = new DoorSwing(plan), _closedBounds = closedBounds };
        door.AddChild(player);
        return player;
    }

    public void Move(bool open, bool snap)
    {
        if (snap) _swing.Snap(open);
        else _swing.Command(open);
        ApplySwing();
        if (snap && IsInstanceValid(_rig)) _rig.FlushPending(carryRiders: false);
        SetProcess(_swing.Moving);
        if (GetParent() is Node3D door) NavDoorCarve.CarveDoor(door, NavDoorCarve.ShouldCarve(door, open));
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(_swing.Moving);
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0.0) return;
        bool moving = _swing.Advance((float)System.Math.Min(delta, 0.05));
        if (!moving) SetProcess(false);
        ApplySwing();
        if (!moving && IsInstanceValid(_rig)) _rig.FlushPending();
    }

    private void ApplySwing()
    {
        if (!IsInstanceValid(_rig)) return;
        if (IsOpen || !_rig.SeekFraction("Close", 1f - _swing.Progress)) _rig.SeekFraction("Open", _swing.Progress);
    }
}
