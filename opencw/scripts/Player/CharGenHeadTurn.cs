using Godot;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal sealed partial class CharGenHeadTurn : SkeletonModifier3D
{
    public const string NodeName = "CharGenHeadTurn";

    private Node3D? _body;
    private float _yaw;
    private float _pitch;
    private ProcessModeEnum _skeletonMode;
    private Skeleton3D? _cachedSkeleton;
    private int _neckBone = -1;
    private int _headBone = -1;

    public static void Drag(Skeleton3D skeleton, Node3D body, float dx, float dy)
    {
        if (!GodotObject.IsInstanceValid(skeleton) || !GodotObject.IsInstanceValid(body)) return;
        if (skeleton.GetNodeOrNull<CharGenHeadTurn>(NodeName) is not { } turn)
        {
            turn = new CharGenHeadTurn { Name = NodeName, _body = body, _skeletonMode = skeleton.ProcessMode };
            skeleton.AddChild(turn);
            // Requires: Always, because the looks menu can pause the tree and a paused skeleton runs no modifiers.
            skeleton.ProcessMode = ProcessModeEnum.Always;
        }
        (turn._yaw, turn._pitch) = CharGenCamera.DragHead(turn._yaw, turn._pitch, dx, dy);
    }

    public override void _EnterTree()
    {
        if (GetParent() is Skeleton3D skeleton)
        {
            _skeletonMode = skeleton.ProcessMode;
            skeleton.ProcessMode = ProcessModeEnum.Always;
        }
    }

    public override void _ExitTree()
    {
        if (GetParent() is Skeleton3D skeleton) skeleton.ProcessMode = _skeletonMode;
        _cachedSkeleton = null;
        _neckBone = -1;
        _headBone = -1;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (GetSkeleton() is not { } skeleton || _body is null || !IsInstanceValid(_body)) return;
        if (!ReferenceEquals(_cachedSkeleton, skeleton))
        {
            _cachedSkeleton = skeleton;
            _neckBone = FindBoneIndex(skeleton, "Neck", "NECK");
            _headBone = FindBoneIndex(skeleton, "Head", "HEAD");
        }
        var toSkeleton = skeleton.GlobalTransform.Basis.Orthonormalized().Inverse();
        var up = (toSkeleton * Vector3.Up).Normalized();
        var right = (toSkeleton * _body.GlobalTransform.Basis.X).Normalized();
        Turn(skeleton, up, right, 0.35f, _neckBone);
        Turn(skeleton, up, right, 0.65f, _headBone);
    }

    private static int FindBoneIndex(Skeleton3D skeleton, string name, string otherName)
    {
        int bone = skeleton.FindBone(name);
        return bone >= 0 ? bone : skeleton.FindBone(otherName);
    }

    private void Turn(Skeleton3D skeleton, Vector3 up, Vector3 right, float share, int bone)
    {
        if (bone < 0) return;
        var turn = new Quaternion(up, Mathf.DegToRad(_yaw * share)) * new Quaternion(right, Mathf.DegToRad(_pitch * share));
        int parent = skeleton.GetBoneParent(bone);
        var parentRotation = parent < 0 ? Quaternion.Identity : skeleton.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion();
        var rotation = skeleton.GetBoneGlobalPose(bone).Basis.GetRotationQuaternion();
        skeleton.SetBonePoseRotation(bone, (parentRotation.Inverse() * turn * rotation).Normalized());
    }
}
