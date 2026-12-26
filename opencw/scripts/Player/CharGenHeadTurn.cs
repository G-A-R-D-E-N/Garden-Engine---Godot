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

    public float CurrentYaw => _yaw;
    public float CurrentPitch => _pitch;

    public static (float Yaw, float Pitch) Drag(Skeleton3D skeleton, Node3D body, float dx, float dy)
    {
        if (!GodotObject.IsInstanceValid(skeleton) || !GodotObject.IsInstanceValid(body)) return (0f, 0f);
        if (skeleton.GetNodeOrNull<CharGenHeadTurn>(NodeName) is not { } turn)
        {
            turn = new CharGenHeadTurn { Name = NodeName, _body = body, _skeletonMode = skeleton.ProcessMode };
            skeleton.AddChild(turn);
        }
        (turn._yaw, turn._pitch) = CharGenCamera.DragHead(turn._yaw, turn._pitch, dx, dy);
        return (turn._yaw, turn._pitch);
    }

    public static void Reset(Skeleton3D? skeleton)
    {
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton)) return;
        if (skeleton.GetNodeOrNull<CharGenHeadTurn>(NodeName) is { } turn)
        {
            turn._yaw = 0f;
            turn._pitch = 0f;
        }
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
            _neckBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(skeleton, "Neck", "NECK");
            _headBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindHeadBone(skeleton);
        }
        var toSkeleton = skeleton.GlobalTransform.Basis.Orthonormalized().Inverse();
        var up = (toSkeleton * Vector3.Up).Normalized();
        var right = (toSkeleton * _body.GlobalTransform.Basis.X).Normalized();
        Turn(skeleton, up, right, 0.35f, _neckBone);
        Turn(skeleton, up, right, 0.65f, _headBone);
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
