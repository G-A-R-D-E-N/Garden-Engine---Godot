using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class NpcLocomotion : Node
{
    public const string NodeName = "Locomotion";
    public const string TreeName = "LocomotionTree";
    public const string IdleAnim = "idle", WalkAnim = "walk", RunAnim = "run", TurnLeftAnim = "turn_left", TurnRightAnim = "turn_right";
    public const string BlendParameter = "parameters/move/blend_position";
    public const string TurnRequestParameter = "parameters/turnshot/request";
    public const string TurnActiveParameter = "parameters/turnshot/active";
    public const string TimeScaleParameter = "parameters/movescale/scale";
    public const string PoseParameter = "parameters/pose/transition_request";
    public const string PoseCurrentParameter = "parameters/pose/current_state";
    public const string UpperBodyBlendNode = "upper_blend";
    public const string UpperBodyClipNode = "upper_clip";
    public const string UpperBodySeekNode = "upper_seek";
    public const string UpperBodyBlendParameter = "parameters/upper_blend/blend_amount";
    public const string UpperBodySeekParameter = "parameters/upper_seek/seek_request";
    public const string MoveInput = "move";
    public const string SitAnim = "sit", SleepAnim = "sleep", UseAnim = "use";

    [Export] public float WalkSpeed = 1.5f;
    [Export] public float RunSpeed = 4.5f;
    [Export] public float StillSpeed = 0.1f;
    [Export] public float BlendSharpness = 8f;

    private static readonly StringName BlendParamName = new(BlendParameter);
    private static readonly StringName TurnRequestParamName = new(TurnRequestParameter);
    private static readonly StringName TurnActiveParamName = new(TurnActiveParameter);
    private static readonly StringName TimeScaleParamName = new(TimeScaleParameter);
    private static readonly StringName PoseParamName = new(PoseParameter);
    private static readonly StringName UpperBodyBlendParamName = new(UpperBodyBlendParameter);
    private static readonly StringName MoveNodeName = new(MoveInput);

    private static ulong s_camFrame = ulong.MaxValue;
    private static ulong s_camViewportId;
    private static Camera3D? s_cam;
    private static Vector3 s_camPos;
    private static readonly Plane[] s_frustumPlanes = new Plane[6];
    private static int s_frustumCount;

    private AnimationTree _tree = null!;
    private Skeleton3D? _skeleton;
    private NpcAnimationCadence? _cadence;
    private NpcAnimationCadence? _inactiveCadence;
    private AnimationLibrary _lib = null!;
    private AnimationNodeBlendTree _graph = null!;
    private AnimationNodeBlendSpace1D? _moveSpace;
    private float _targetSpeed;
    private float _appliedSpeed = float.NaN;
    private float _appliedTimeScale = float.NaN;
    private bool _hasTurn;
    internal ulong AdvanceCount { get; private set; }
    private bool _turnPossiblyActive;
    private readonly TurnGate _turnGate = new();
    private float _turnLeftRate, _turnRightRate;
    private NpcLocomotionStates _states = new(1.5f, 4.5f, 0.1f, false, false, false);
    private string _pose = MoveInput;
    private readonly NpcUpperBodyBlendState _upperBody = new();
    private float _appliedUpperWeight;
    private bool _hasUpperBodyFilter;
    private string? _requestedHold;
    private bool _warnedEmptyUpperBodyFilter;
    private RootMotionArc? _lunge;
    private float _lungeElapsed;

    public float Speed { get; private set; }

    public float TargetSpeed => _targetSpeed;

    public int TurnsStarted { get; private set; }

    public bool TurnClipActive => _turnGate.Armed || (_turnPossiblyActive && IsTurnClipActive());

    private bool IsTurnClipActive()
    {
        if (!_hasTurn || _tree == null || !IsInstanceValid(_tree)) return false;
        using var active = _tree.Get(TurnActiveParamName);
        return active.AsBool();
    }

    public bool UpperBodyActive => _upperBody.Active;

    public float UpperBodyRemaining => _upperBody.Remaining;

    public string? UpperBodyClip => _upperBody.ClipName;

    public string? RequestedHold => _requestedHold;

    public bool CanTurn(float yawRadians) => _hasTurn && _lib.HasAnimation(yawRadians >= 0f ? TurnLeftAnim : TurnRightAnim);

    public bool HasClip(string name) => !string.IsNullOrEmpty(name) && _lib.HasAnimation(name);

    public IReadOnlyList<string> ClipNames() => _lib.GetAnimationList().Select(n => n.ToString()).ToList();

    public bool RegisterClip(string name, Animation clip, bool loop = false)
    {
        if (string.IsNullOrEmpty(name) || clip == null) return false;
        if (_lib.HasAnimation(name)) return true;
        Add(_lib, name, clip, loop);
        if (name.Equals(_requestedHold, StringComparison.OrdinalIgnoreCase)) HoldUpperBody(_requestedHold);
        return true;
    }

    public bool PlayUpperBodyAction(string clipName) => PlayUpperBodyAction(clipName, UpperBodyLayerProfile.Unread, null);

    public bool PlayUpperBodyAction(string clipName, UpperBodyLayerProfile profile, string? action)
    {
        bool standing = _targetSpeed <= StillSpeed;
        bool standingWholeRig = standing && clipName is NpcClipRoles.AttackRole or NpcClipRoles.StaggerRole;
        // Constraint: a skeleton with no upper-body bone set may only play a standing attack or stagger, on the whole rig.
        if (!_hasUpperBodyFilter && !standingWholeRig) return false;
        if (_tree == null || !IsInstanceValid(_tree) || !HasClip(clipName) || _graph.GetNode(UpperBodyClipNode) is not AnimationNodeAnimation upperClip) return false;
        var clip = _lib.GetAnimation(clipName);
        if (clip == null) return false;
        double authored = profile.DurationFor(action ?? "", (double)clip.Length);
        float duration = authored > 0.01 ? (float)authored : clip.Length > 0.01f ? (float)clip.Length : 0.4f;
        upperClip.Animation = clipName;
        _lunge = standing && RootMotionMetaData.ArcOf(clip) is { } arc && arc.TotalPlanarDistance > StillSpeed * arc.LengthSeconds ? arc : null;
        _lungeElapsed = 0f;
        // Constraint: a travelling one-shot takes the legs too, or the actor slides in its idle stance.
        ((AnimationNodeBlend2)_graph.GetNode(UpperBodyBlendNode)).FilterEnabled = _hasUpperBodyFilter && _lunge is null;
        _upperBody.Trigger(clipName, duration);
        _tree.Set(UpperBodySeekParameter, 0.0);
        _appliedUpperWeight = _upperBody.Weight;
        _tree.Set(UpperBodyBlendParameter, _appliedUpperWeight);
        return true;
    }

    // Constraint: stopping drops the held clip too, so a paired or kill-move clip is not overridden by it.
    public void StopUpperBodyAction()
    {
        _requestedHold = null;
        _upperBody.Hold(null);
        _upperBody.Clear();
        ShowHeld();
    }

    // Constraint: the held clip loops on the upper body whenever no one-shot is using that layer.
    public void HoldUpperBody(string? clipName)
    {
        _requestedHold = clipName;
        var held = _hasUpperBodyFilter && clipName != null ? ClipNames().FirstOrDefault(n => n.Equals(clipName, StringComparison.OrdinalIgnoreCase)) : null;
        if (held == _upperBody.Held) return;
        _upperBody.Hold(held);
        if (!_upperBody.Active) ShowHeld();
    }

    private void ShowHeld()
    {
        if (_tree == null || !IsInstanceValid(_tree)) return;
        if (_upperBody.Held is { } held && _graph.GetNode(UpperBodyClipNode) is AnimationNodeAnimation upperClip)
        {
            _lunge = null;
            ((AnimationNodeBlend2)_graph.GetNode(UpperBodyBlendNode)).FilterEnabled = true;
            upperClip.Animation = held;
            _tree.Set(UpperBodySeekParameter, 0.0);
        }
        _appliedUpperWeight = _upperBody.Weight;
        _tree.Set(UpperBodyBlendParameter, _appliedUpperWeight);
    }

    public static bool ApplyUpperBodyFilter(AnimationNode blendNode, Skeleton3D? skeleton, string skeletonNodeName = PlainRigBuilder.SkeletonNodeName)
    {
        bool warned = false;
        return ApplyUpperBodyFilter(blendNode, skeleton, ref warned, skeletonNodeName);
    }

    private static bool ApplyUpperBodyFilter(AnimationNode blendNode, Skeleton3D? skeleton, ref bool warnedEmptyUpperBodyFilter, string skeletonNodeName = PlainRigBuilder.SkeletonNodeName)
    {
        var boneNames = new List<string>();
        var parents = new List<int>();
        if (skeleton != null)
        {
            int count = skeleton.GetBoneCount();
            for (int i = 0; i < count; i++)
            {
                boneNames.Add(skeleton.GetBoneName(i));
                parents.Add(skeleton.GetBoneParent(i));
            }
        }
        var bones = UpperBodyBoneFilter.CollectUpperBodyBones(boneNames, parents);
        bool enabled = bones.Count > 0;
        if (!enabled)
        {
            blendNode.FilterEnabled = false;
            if (!warnedEmptyUpperBodyFilter && UpperBodyBoneMaskRules.ShouldWarnEmptyUpperBodyFilter(skeleton != null, boneNames, parents))
            {
                warnedEmptyUpperBodyFilter = true;
                string detail = skeleton == null
                    ? "Skeleton node is missing"
                    : "Upper-body filter found no bones";
                GD.PushWarning($"[NpcLocomotion] {detail}; only standing attacks play, on the whole rig.");
            }
            return false;
        }
        blendNode.FilterEnabled = true;
        foreach (var bone in bones)
            blendNode.SetFilterPath(FilterPathFor(skeletonNodeName, bone), true);
        warnedEmptyUpperBodyFilter = false;
        return true;
    }

    private static readonly Dictionary<string, NodePath> UpperBodyFilterPathCache = new(StringComparer.Ordinal);

    private static NodePath FilterPathFor(string skeletonNodeName, string bone)
    {
        string key = $"{skeletonNodeName}:{bone}";
        if (!UpperBodyFilterPathCache.TryGetValue(key, out var path))
        {
            path = new NodePath(key);
            UpperBodyFilterPathCache[key] = path;
        }
        return path;
    }

    public AnimationTree Tree => _tree;

    public NpcLocoState State => _states.State;

    public bool Request(NpcLocoState pose) => _states.Request(pose);

    public bool Release() => _states.Release();

    public NpcLocoState? RequestedPose => _states.Wanted;

    private static string PoseName(NpcLocoState state) => state switch
    {
        NpcLocoState.Sit => SitAnim,
        NpcLocoState.Sleep => SleepAnim,
        NpcLocoState.Use => UseAnim,
        _ => MoveInput,
    };

    public static NpcLocomotion? Attach(Node3D puppet, NpcClipSet clips)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !clips.HasLocomotion) return null;
        var idle = NpcIdle.LoadClip(clips.Idle);
        var walk = NpcIdle.LoadClip(clips.Walk);
        var run = NpcIdle.LoadClip(clips.Run);
        if (idle == null || (walk == null && run == null))
        {
            GD.Print($"[NpcSpawn] {puppet.Name}: stub, locomotion needs a converted idle and a converted walk or run clip; no locomotion.");
            return null;
        }

        var locomotion = new NpcLocomotion { Name = NodeName };
        locomotion.TakeAuthoredSpeeds(walk, run);
        var lib = locomotion._lib = new AnimationLibrary();
        var (hasTurnLeft, poses) = PopulateLibrary(locomotion, lib, clips, idle, walk, run);
        var graph = locomotion._graph = BuildBlendGraph(puppet, locomotion, walk, run, hasTurnLeft, poses);

        var tree = locomotion._tree = new AnimationTree
        {
            Name = TreeName,
            TreeRoot = graph,
            CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual,
            RootMotionTrack = new NodePath($"{PlainRigBuilder.SkeletonNodeName}:{RootMotionMetaData.RootBoneName(puppet.GetNodeOrNull<Skeleton3D>(PlainRigBuilder.SkeletonNodeName))}")
        };
        tree.AddAnimationLibrary("", lib);
        puppet.AddChild(tree);
        puppet.AddChild(locomotion);
        tree.Active = true;
        tree.Set(UpperBodyBlendParameter, 0f);
        return locomotion;
    }

    private static (bool HasTurnLeft, List<(NpcLocoState State, Animation Clip)> Poses) PopulateLibrary(
        NpcLocomotion locomotion, AnimationLibrary lib, NpcClipSet clips, Animation idle, Animation? walk, Animation? run)
    {
        Add(lib, IdleAnim, idle, true);
        if (walk != null) Add(lib, WalkAnim, walk, true);
        if (run != null) Add(lib, RunAnim, run, true);
        var turnLeft = NpcIdle.LoadClip(clips.TurnLeft);
        var turnRight = NpcIdle.LoadClip(clips.TurnRight);
        if (turnLeft != null) Add(lib, TurnLeftAnim, turnLeft, false);
        if (turnRight != null) Add(lib, TurnRightAnim, turnRight, false);
        if (NpcIdle.LoadClip(clips.Attack) is { } attack) Add(lib, NpcClipRoles.AttackRole, attack, false);
        if (NpcIdle.LoadClip(clips.Stagger) is { } stagger) Add(lib, NpcClipRoles.StaggerRole, stagger, false);
        locomotion._hasTurn = turnLeft != null || turnRight != null;
        locomotion._turnLeftRate = RootMotionMetaData.YawRateOf(RootMotionMetaData.ArcOf(turnLeft)) ?? PlainRigBuilder.AuthoredTurnRate(turnLeft) ?? 0f;
        locomotion._turnRightRate = RootMotionMetaData.YawRateOf(RootMotionMetaData.ArcOf(turnRight)) ?? PlainRigBuilder.AuthoredTurnRate(turnRight) ?? 0f;
        var poses = new List<(NpcLocoState State, Animation Clip)>();
        foreach (var (state, entry) in new[] { (NpcLocoState.Sit, clips.Sit), (NpcLocoState.Sleep, clips.Sleep), (NpcLocoState.Use, clips.Use) })
            if (NpcIdle.LoadClip(entry) is { } poseClip) poses.Add((state, poseClip));
        foreach (var (state, clip) in poses) Add(lib, PoseName(state), clip, true);
        locomotion._states = new NpcLocomotionStates(locomotion.WalkSpeed, run != null ? locomotion.RunSpeed : locomotion.WalkSpeed, locomotion.StillSpeed,
            poses.Any(p => p.State == NpcLocoState.Sit), poses.Any(p => p.State == NpcLocoState.Sleep), poses.Any(p => p.State == NpcLocoState.Use));
        return (turnLeft != null, poses);
    }

    private static AnimationNodeBlendTree BuildBlendGraph(
        Node3D puppet, NpcLocomotion locomotion, Animation? walk, Animation? run, bool hasTurnLeft, List<(NpcLocoState State, Animation Clip)> poses)
    {
        var graph = new AnimationNodeBlendTree();
        var space = new AnimationNodeBlendSpace1D { MinSpace = 0f, MaxSpace = run != null ? locomotion.RunSpeed : locomotion.WalkSpeed };
        space.AddBlendPoint(new AnimationNodeAnimation { Animation = IdleAnim }, 0f, -1, IdleAnim);
        if (walk != null) space.AddBlendPoint(new AnimationNodeAnimation { Animation = WalkAnim }, locomotion.WalkSpeed, -1, WalkAnim);
        if (run != null) space.AddBlendPoint(new AnimationNodeAnimation { Animation = RunAnim }, locomotion.RunSpeed, -1, RunAnim);
        graph.AddNode("move", space);
        graph.AddNode("movescale", new AnimationNodeTimeScale());
        graph.ConnectNode("movescale", 0, "move");
        string top = "movescale";
        if (locomotion._hasTurn)
        {
            graph.AddNode("turnclip", new AnimationNodeAnimation { Animation = hasTurnLeft ? TurnLeftAnim : TurnRightAnim });
            graph.AddNode("turnshot", new AnimationNodeOneShot { FadeInTime = 0.15, FadeOutTime = 0.25 });
            graph.ConnectNode("turnshot", 0, top);
            graph.ConnectNode("turnshot", 1, "turnclip");
            top = "turnshot";
        }
        if (poses.Count > 0)
            top = AttachPoseTransition(graph, top, poses);
        var upperBlend = new AnimationNodeBlend2();
        locomotion._hasUpperBodyFilter = ApplyUpperBodyFilter(upperBlend, puppet.GetNodeOrNull<Skeleton3D>(PlainRigBuilder.SkeletonNodeName), ref locomotion._warnedEmptyUpperBodyFilter);
        graph.AddNode(UpperBodyClipNode, new AnimationNodeAnimation { Animation = IdleAnim });
        graph.AddNode(UpperBodySeekNode, new AnimationNodeTimeSeek());
        graph.AddNode(UpperBodyBlendNode, upperBlend);
        graph.ConnectNode(UpperBodySeekNode, 0, UpperBodyClipNode);
        graph.ConnectNode(UpperBodyBlendNode, 0, top);
        graph.ConnectNode(UpperBodyBlendNode, 1, UpperBodySeekNode);
        graph.ConnectNode("output", 0, UpperBodyBlendNode);
        return graph;
    }

    private static string AttachPoseTransition(AnimationNodeBlendTree graph, string top, List<(NpcLocoState State, Animation Clip)> poses)
    {
        var pose = new AnimationNodeTransition { InputCount = poses.Count + 1, XfadeTime = 0.4 };
        pose.SetInputName(0, MoveInput);
        graph.AddNode("pose", pose);
        graph.ConnectNode("pose", 0, top);
        for (int i = 0; i < poses.Count; i++)
        {
            string name = PoseName(poses[i].State);
            pose.SetInputName(i + 1, name);
            graph.AddNode(name, new AnimationNodeAnimation { Animation = name });
            graph.ConnectNode("pose", i + 1, name);
        }
        return "pose";
    }

    // Constraint: only slots the tree was built with are replaced; a role it never had has no blend point to play it.
    public void ReplaceClips(NpcClipSet clips)
    {
        Animation? Swap(string name, string? entry, bool loop)
        {
            if (!_lib.HasAnimation(name) || NpcIdle.LoadClip(entry) is not { } clip) return null;
            _lib.RemoveAnimation(name);
            Add(_lib, name, clip, loop);
            return clip;
        }

        Swap(IdleAnim, clips.Idle, true);
        var walk = Swap(WalkAnim, clips.Walk, true);
        var run = Swap(RunAnim, clips.Run, true);
        if (Swap(TurnLeftAnim, clips.TurnLeft, false) is { } left) _turnLeftRate = RootMotionMetaData.YawRateOf(RootMotionMetaData.ArcOf(left)) ?? PlainRigBuilder.AuthoredTurnRate(left) ?? 0f;
        if (Swap(TurnRightAnim, clips.TurnRight, false) is { } right) _turnRightRate = RootMotionMetaData.YawRateOf(RootMotionMetaData.ArcOf(right)) ?? PlainRigBuilder.AuthoredTurnRate(right) ?? 0f;

        TakeAuthoredSpeeds(walk, run);
        var space = (AnimationNodeBlendSpace1D)_graph.GetNode("move");
        bool runs = _lib.HasAnimation(RunAnim);
        space.MaxSpace = runs ? RunSpeed : WalkSpeed;
        int point = 1;
        if (_lib.HasAnimation(WalkAnim)) space.SetBlendPointPosition(point++, WalkSpeed);
        if (runs) space.SetBlendPointPosition(point, RunSpeed);
        _states.SetSpeeds(WalkSpeed, runs ? RunSpeed : WalkSpeed);
    }

    internal void TakeAuthoredSpeeds(Animation? walk, Animation? run) =>
        (WalkSpeed, RunSpeed) = NpcLocomotionStates.PickSpeeds(PlainRigBuilder.AuthoredSpeed(walk), PlainRigBuilder.AuthoredSpeed(run),
            walk != null && run != null, (WalkSpeed, RunSpeed));

    private static void Add(AnimationLibrary lib, string name, Animation clip, bool loop)
    {
        var loopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
        lib.AddAnimation(name, NpcAnimationEvents.Wire(clip, loopMode));
    }

    private AnimationNodeBlendSpace1D MoveSpace => _moveSpace ??= (AnimationNodeBlendSpace1D)_graph.GetNode(MoveNodeName);

    private float MaxBlendSpeed => MoveSpace.MaxSpace;

    public Vector3 ConsumeRootMotion()
    {
        if (_tree == null || !IsInstanceValid(_tree)) return Vector3.Zero;
        var position = _tree.GetRootMotionPosition();
        return double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z) ? position : Vector3.Zero;
    }

    public void SetVelocity(Vector3 velocity) => _targetSpeed = (float)new Vector2(velocity.X, velocity.Z).Length();

    public bool TakeRaceSpeeds((float Walk, float Run) speeds)
    {
        if (!float.IsFinite(speeds.Walk) || !float.IsFinite(speeds.Run) || speeds.Walk <= 0f || speeds.Run <= speeds.Walk) return false;
        WalkSpeed = speeds.Walk;
        RunSpeed = speeds.Run;
        var space = (AnimationNodeBlendSpace1D)_graph.GetNode("move");
        bool runs = _lib.HasAnimation(RunAnim);
        space.MaxSpace = runs ? RunSpeed : WalkSpeed;
        int point = 1;
        if (_lib.HasAnimation(WalkAnim)) space.SetBlendPointPosition(point++, WalkSpeed);
        if (runs) space.SetBlendPointPosition(point, RunSpeed);
        _states.SetSpeeds(WalkSpeed, runs ? RunSpeed : WalkSpeed);
        return true;
    }

    public bool Turn(float yawRadians)
    {
        string clip = yawRadians >= 0f ? TurnLeftAnim : TurnRightAnim;
        if (_tree == null || !IsInstanceValid(_tree) || !_hasTurn || !_lib.HasAnimation(clip) || Speed > StillSpeed || NpcLocomotionStates.IsPose(State) || !_turnGate.TryArm(IsTurnClipActive())) return false;
        ((AnimationNodeAnimation)_graph.GetNode("turnclip")).Animation = clip;
        _turnPossiblyActive = true;
        _tree.Set(TurnRequestParameter, (int)AnimationNodeOneShot.OneShotRequest.Fire);
        return true;
    }

    // Requires: the caller rotates the puppet for the returned seconds; 0 means refused.
    public float BeginTurn(float yawRadians)
    {
        if (!Turn(yawRadians)) return 0f;
        TurnsStarted++;
        bool left = yawRadians >= 0f;
        return NpcLocomotionStates.TurnSeconds(yawRadians, left ? _turnLeftRate : _turnRightRate, (float)_lib.GetAnimation(left ? TurnLeftAnim : TurnRightAnim).Length);
    }

    private Node3D? _puppet;
    private ulong _puppetId;
    private double _lastMinInterval;

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(false);
        _puppet = GetParent() as Node3D;
        _puppetId = _puppet != null ? _puppet.GetInstanceId() : 0UL;
        if (_puppet != null)
            _skeleton = ActorRagdoll.FindSkeletonFor(_puppet);
        if (_tree != null && IsInstanceValid(_tree))
            NpcTickDispatcher.Register(this);
    }

    public override void _Ready() => SetProcess(false);

    public override void _ExitTree()
    {
        NpcTickDispatcher.Unregister(this);
        _puppet = null;
        _puppetId = 0;
        SetProcess(false);
        base._ExitTree();
    }

    private bool TryDeferStationaryIdle(Node3D puppet, double delta, out double advanceInputDelta)
    {
        advanceInputDelta = delta;
        if (_cadence == null || _lastMinInterval <= 0.0) return false;
        bool stationaryIdle = _targetSpeed < 0.05f && Speed < 0.05f
            && !_upperBody.Active && !_turnPossiblyActive && !_turnGate.Armed && _lunge == null
            && MathF.Abs(Speed - _targetSpeed) <= 1e-4f;
        if (!stationaryIdle) return false;
        double minInterval = _lastMinInterval;
        if (CachedCamera() != null && IsInstanceValid(puppet) && puppet.IsInsideTree())
        {
            minInterval = NpcAnimationCadence.MinIntervalFor(false, puppet.GlobalPosition.DistanceSquaredTo(s_camPos));
            _lastMinInterval = minInterval;
        }
        if (_cadence.TryDefer(delta, minInterval)) return true;
        advanceInputDelta = 0.0;
        return false;
    }

    public void Step(double delta)
    {
        var puppet = _puppet;
        if (puppet == null || NpcCrowdBudget.TierOfId(_puppetId, puppet) == CrowdTier.Hidden) return;
        if (_tree == null || !IsInstanceValid(_tree) || !_tree.CanProcess()) return;
        if (!_tree.Active)
        {
            AdvanceInactiveTree(puppet, delta);
            return;
        }
        if (TryDeferStationaryIdle(puppet, delta, out double advanceInputDelta)) return;
        Speed = Mathf.Lerp(Speed, _targetSpeed, 1f - Mathf.Exp(-BlendSharpness * (float)delta));
        if (!float.IsFinite(_appliedSpeed) || MathF.Abs(Speed - _appliedSpeed) > 1e-4f)
        {
            _appliedSpeed = Speed;
            _tree.Set(BlendParamName, Speed);
        }
        float timeScale = NpcLocomotionStates.TimeScale(Speed, MaxBlendSpeed);
        if (!float.IsFinite(_appliedTimeScale) || MathF.Abs(timeScale - _appliedTimeScale) > 1e-4f)
        {
            _appliedTimeScale = timeScale;
            _tree.Set(TimeScaleParamName, timeScale);
        }
        if (_lunge is { } lunge) StepLunge(lunge, (float)delta);
        bool acting = _upperBody.Active;
        float upperWeight = _upperBody.Step((float)delta);
        if (acting && !_upperBody.Active && _upperBody.Held != null) ShowHeld();
        else if (MathF.Abs(upperWeight - _appliedUpperWeight) > 1e-4f)
        {
            _appliedUpperWeight = upperWeight;
            _tree.Set(UpperBodyBlendParamName, upperWeight);
        }
        string pose = PoseName(_states.Update(Speed, _targetSpeed));
        if (pose != _pose)
        {
            _pose = pose;
            _tree.Set(PoseParamName, pose);
        }
        AdvanceTree(puppet, advanceInputDelta);
    }

    private void AdvanceTree(Node3D puppet, double delta)
    {
        if (!IsInstanceValid(puppet) || !puppet.IsInsideTree() || !puppet.IsVisibleInTree()) return;
        bool turnActive = _turnPossiblyActive && IsTurnClipActive();
        if (!turnActive && !_turnGate.Armed) _turnPossiblyActive = false;
        bool activeAction = _upperBody.Active || _turnGate.Armed || turnActive;
        bool moving = Speed >= 0.05f || _targetSpeed >= 0.05f || activeAction;
        _cadence ??= new NpcAnimationCadence((GetInstanceId() % 16UL) * (1.0 / 480.0));
        var req = new CadenceRequest(delta, moving, activeAction, _turnGate.Armed);
        bool consumed = TryConsumeCadence(this, puppet, _cadence, req, out double advanceDelta, out double minInterval);
        _lastMinInterval = minInterval;
        if (consumed)
        {
            _tree.Advance(advanceDelta);
            AdvanceCount++;
            AdvanceManualSkeleton(advanceDelta);
            if (_turnPossiblyActive || _turnGate.Armed)
            {
                bool stillTurning = IsTurnClipActive();
                _turnGate.Tick(stillTurning);
                if (!stillTurning && !_turnGate.Armed) _turnPossiblyActive = false;
            }
        }
    }

    private readonly record struct CadenceRequest(double Delta, bool Moving, bool ActiveAction, bool SkipCamera);

    private void AdvanceInactiveTree(Node3D puppet, double delta)
    {
        if (!IsInstanceValid(puppet) || !puppet.IsInsideTree() || !puppet.IsVisibleInTree()) return;
        _inactiveCadence ??= new NpcAnimationCadence((GetInstanceId() % 16UL) * (1.0 / 480.0));
        if (TryConsumeIdleCadence(this, puppet, _inactiveCadence, delta, out double adv))
        {
            AdvanceCount++;
            AdvanceManualSkeleton(adv);
        }
    }

    internal static bool TryConsumeIdleCadence(
        Node caller,
        Node3D puppet,
        NpcAnimationCadence cadence,
        double delta,
        out double advanceDelta) =>
        TryConsumeCadence(caller, puppet, cadence, new CadenceRequest(delta, false, false, false), out advanceDelta, out _);

    private static bool TryConsumeCadence(
        Node caller,
        Node3D puppet,
        NpcAnimationCadence cadence,
        CadenceRequest req,
        out double advanceDelta,
        out double minInterval)
    {
        double distSq = 0.0;
        bool inFrustum = true;
        if (!req.SkipCamera)
            SampleCameraVisibility(caller, puppet, out distSq, out inFrustum);
        minInterval = NpcAnimationCadence.MinIntervalFor(req.Moving, distSq);
        return cadence.TryConsume(req.Delta, distSq, inFrustum, req.ActiveAction, out advanceDelta, minInterval);
    }

    private void AdvanceManualSkeleton(double advanceDelta)
    {
        if (_skeleton != null && IsInstanceValid(_skeleton)
            && _skeleton.ModifierCallbackModeProcess == Skeleton3D.ModifierCallbackModeProcessEnum.Manual)
            _skeleton.Advance(advanceDelta);
    }

    internal static void SampleCameraVisibility(Node caller, Node3D puppet, out double distSq, out bool inFrustum)
    {
        distSq = 0.0;
        inFrustum = true;
        var cam = CachedCameraFor(caller);
        if (cam == null) return;
        var pos = puppet.GlobalPosition;
        distSq = pos.DistanceSquaredTo(s_camPos);
        if (distSq > NpcAnimationCadence.AlwaysAnimateMetersSq)
            inFrustum = SphereInFrustum(pos + new Vector3(0f, 1.0f, 0f), 1.6f);
    }

    private Camera3D? CachedCamera() => CachedCameraFor(this);

    private static Camera3D? CachedCameraFor(Node caller)
    {
        ulong frame = Engine.GetProcessFrames();
        var vp = caller.GetViewport();
        ulong viewportId = vp is not null && IsInstanceValid(vp) ? vp.GetInstanceId() : 0UL;
        if (frame != s_camFrame || viewportId != s_camViewportId)
        {
            s_camFrame = frame;
            s_camViewportId = viewportId;
            var cam = vp?.GetCamera3D();
            if (cam != null && IsInstanceValid(cam))
            {
                s_cam = cam;
                s_camPos = cam.GlobalPosition;
                var frustum = Lighting.ReflectionProbeScheduler.GetFrustumCached(cam);
                s_frustumCount = Math.Min(frustum.Count, s_frustumPlanes.Length);
                for (int i = 0; i < s_frustumCount; i++) s_frustumPlanes[i] = frustum[i];
            }
            else
            {
                s_cam = null;
                s_frustumCount = 0;
            }
        }
        else if (s_cam != null && !IsInstanceValid(s_cam))
        {
            s_cam = null;
            s_frustumCount = 0;
        }
        return s_cam;
    }

    private static bool SphereInFrustum(Vector3 center, float radius)
    {
        for (int i = 0; i < s_frustumCount; i++)
            if (s_frustumPlanes[i].DistanceTo(center) > radius) return false;
        return true;
    }

    // Constraint: clips keep their travel outside the root bone track, so AnimationTree root motion is zero.
    private void StepLunge(RootMotionArc arc, float delta)
    {
        if (!_tree.Active || !_upperBody.Active || _targetSpeed > StillSpeed || GetParent() is not Node3D puppet || !puppet.IsInsideTree())
        {
            _lunge = null;
            ((AnimationNodeBlend2)_graph.GetNode(UpperBodyBlendNode)).FilterEnabled = _hasUpperBodyFilter;
            return;
        }
        var step = RootMotionMetaData.SampleStep(arc, _lungeElapsed, MathF.Min(delta, _upperBody.Remaining));
        _lungeElapsed += delta;
        if (step.X == 0f && step.Z == 0f) return;
        var map = puppet.GetWorld3D().NavigationMap;
        if (!NavMapState.IsMapReady(map) || NavMapState.DoorUpdatePending(map)) return;
        var goal = puppet.GlobalPosition + puppet.GlobalBasis * new Vector3(step.X, 0f, step.Z);
        var profile = puppet.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Profile;
        var path = NavMapState.FindPath(puppet.GetWorld3D(), puppet.GlobalPosition, goal, profile);
        if (path.Length == 0) return;
        var end = path[^1];
        // Constraint: stay on the navmesh so a lunge cannot carry the actor through a wall.
        if (LungeRoute.IsStraight(path.Select(p => ((float)p.X, (float)p.Z)).ToList())
            && new Vector2(end.X - goal.X, end.Z - goal.Z).Length() <= NavMapState.ReachTolerance
            && CombatSteeringCandidates.IsSnapOnFloor((float)goal.Y, (float)end.Y)
            && NavWalker.AllowsSlide(puppet, puppet.GlobalPosition, end))
            puppet.GlobalPosition = end;
    }
}
