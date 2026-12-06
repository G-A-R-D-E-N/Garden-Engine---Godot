using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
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

    private AnimationTree _tree = null!;
    private AnimationLibrary _lib = null!;
    private AnimationNodeBlendTree _graph = null!;
    private float _targetSpeed;
    private bool _hasTurn;
    private readonly TurnGate _turnGate = new();
    private float _turnLeftRate, _turnRightRate;
    private NpcLocomotionStates _states = new(1.5f, 4.5f, 0.1f, false, false, false);
    private string _pose = MoveInput;
    private readonly NpcUpperBodyBlendState _upperBody = new();
    private float _appliedUpperWeight;

    public float Speed { get; private set; }

    public int TurnsStarted { get; private set; }

    public bool TurnClipActive => _turnGate.Armed || _tree.Get(TurnActiveParameter).AsBool();

    public bool UpperBodyActive => _upperBody.Active;

    public string? UpperBodyClip => _upperBody.ClipName;

    public bool CanTurn(float yawRadians) => _hasTurn && _lib.HasAnimation(yawRadians >= 0f ? TurnLeftAnim : TurnRightAnim);

    public bool HasClip(string name) => !string.IsNullOrEmpty(name) && _lib.HasAnimation(name);

    public IReadOnlyList<string> ClipNames() => _lib.GetAnimationList().Select(n => n.ToString()).ToList();

    public bool RegisterClip(string name, Animation clip, bool loop = false)
    {
        if (string.IsNullOrEmpty(name) || clip == null) return false;
        if (_lib.HasAnimation(name)) return true;
        Add(_lib, name, clip, loop);
        return true;
    }

    public bool PlayUpperBodyAction(string clipName, float fadeInSeconds = NpcUpperBodyBlendState.DefaultFadeIn, float fadeOutSeconds = NpcUpperBodyBlendState.DefaultFadeOut)
    {
        if (!HasClip(clipName) || _graph.GetNode(UpperBodyClipNode) is not AnimationNodeAnimation upperClip) return false;
        var clip = _lib.GetAnimation(clipName);
        if (clip == null) return false;
        float duration = clip.Length > 0.01f ? (float)clip.Length : 0.4f;
        upperClip.Animation = clipName;
        _upperBody.Trigger(clipName, duration, fadeInSeconds, fadeOutSeconds);
        _tree.Set(UpperBodySeekParameter, 0.0);
        _appliedUpperWeight = _upperBody.Weight;
        _tree.Set(UpperBodyBlendParameter, _appliedUpperWeight);
        return true;
    }

    public void StopUpperBodyAction()
    {
        _upperBody.Clear();
        if (_appliedUpperWeight != 0f)
        {
            _appliedUpperWeight = 0f;
            _tree.Set(UpperBodyBlendParameter, 0f);
        }
    }

    public static void ApplyUpperBodyFilter(AnimationNode blendNode, Skeleton3D? skeleton, string skeletonNodeName = PlainRigBuilder.SkeletonNodeName)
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
        blendNode.FilterEnabled = true;
        foreach (var bone in UpperBodyBoneFilter.CollectUpperBodyBones(boneNames, parents))
            blendNode.SetFilterPath(new NodePath($"{skeletonNodeName}:{bone}"), true);
    }

    public AnimationTree Tree => _tree;

    public NpcLocoState State => _states.State;

    public bool Request(NpcLocoState pose) => _states.Request(pose);

    public bool Release() => _states.Release();

    private static string PoseName(NpcLocoState state) => state switch
    {
        NpcLocoState.Sit => SitAnim,
        NpcLocoState.Sleep => SleepAnim,
        NpcLocoState.Use => UseAnim,
        _ => MoveInput,
    };

    public static NpcLocomotion? Attach(Node3D puppet, NpcClipSet clips)
    {
        if (!clips.HasLocomotion) return null;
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
        Add(lib, IdleAnim, idle, true);
        if (walk != null) Add(lib, WalkAnim, walk, true);
        if (run != null) Add(lib, RunAnim, run, true);
        var turnLeft = NpcIdle.LoadClip(clips.TurnLeft);
        var turnRight = NpcIdle.LoadClip(clips.TurnRight);
        if (turnLeft != null) Add(lib, TurnLeftAnim, turnLeft, false);
        if (turnRight != null) Add(lib, TurnRightAnim, turnRight, false);
        locomotion._hasTurn = turnLeft != null || turnRight != null;
        locomotion._turnLeftRate = PlainRigBuilder.AuthoredTurnRate(turnLeft) ?? 0f;
        locomotion._turnRightRate = PlainRigBuilder.AuthoredTurnRate(turnRight) ?? 0f;
        var poses = new List<(NpcLocoState State, Animation Clip)>();
        foreach (var (state, entry) in new[] { (NpcLocoState.Sit, clips.Sit), (NpcLocoState.Sleep, clips.Sleep), (NpcLocoState.Use, clips.Use) })
            if (NpcIdle.LoadClip(entry) is { } poseClip) poses.Add((state, poseClip));
        foreach (var (state, clip) in poses) Add(lib, PoseName(state), clip, true);
        locomotion._states = new NpcLocomotionStates(locomotion.WalkSpeed, run != null ? locomotion.RunSpeed : locomotion.WalkSpeed, locomotion.StillSpeed,
            poses.Any(p => p.State == NpcLocoState.Sit), poses.Any(p => p.State == NpcLocoState.Sleep), poses.Any(p => p.State == NpcLocoState.Use));

        var graph = locomotion._graph = new AnimationNodeBlendTree();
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
            graph.AddNode("turnclip", new AnimationNodeAnimation { Animation = turnLeft != null ? TurnLeftAnim : TurnRightAnim });
            graph.AddNode("turnshot", new AnimationNodeOneShot { FadeInTime = 0.15, FadeOutTime = 0.25 });
            graph.ConnectNode("turnshot", 0, top);
            graph.ConnectNode("turnshot", 1, "turnclip");
            top = "turnshot";
        }
        if (poses.Count > 0)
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
            top = "pose";
        }
        var upperBlend = new AnimationNodeBlend2();
        ApplyUpperBodyFilter(upperBlend, puppet.GetNodeOrNull<Skeleton3D>(PlainRigBuilder.SkeletonNodeName));
        graph.AddNode(UpperBodyClipNode, new AnimationNodeAnimation { Animation = IdleAnim });
        graph.AddNode(UpperBodySeekNode, new AnimationNodeTimeSeek());
        graph.AddNode(UpperBodyBlendNode, upperBlend);
        graph.ConnectNode(UpperBodySeekNode, 0, UpperBodyClipNode);
        graph.ConnectNode(UpperBodyBlendNode, 0, top);
        graph.ConnectNode(UpperBodyBlendNode, 1, UpperBodySeekNode);
        top = UpperBodyBlendNode;
        graph.ConnectNode("output", 0, top);

        var tree = locomotion._tree = new AnimationTree { Name = TreeName, TreeRoot = graph };
        tree.AddAnimationLibrary("", lib);
        puppet.AddChild(tree);
        puppet.AddChild(locomotion);
        tree.Active = true;
        tree.Set(UpperBodyBlendParameter, 0f);
        return locomotion;
    }

    // Constraint: blend points must rise with speed, so authored speeds that do not (run not above walk) leave both defaults.
    internal void TakeAuthoredSpeeds(Animation? walk, Animation? run)
    {
        float walkSpeed = PlainRigBuilder.AuthoredSpeed(walk) ?? WalkSpeed, runSpeed = PlainRigBuilder.AuthoredSpeed(run) ?? RunSpeed;
        if (walk != null && run != null && runSpeed <= walkSpeed) return;
        WalkSpeed = walkSpeed;
        RunSpeed = runSpeed;
    }

    private static void Add(AnimationLibrary lib, string name, Animation clip, bool loop)
    {
        clip = NpcAnimationEvents.Wire(clip);
        clip.LoopMode = loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
        lib.AddAnimation(name, clip);
    }

    private float MaxBlendSpeed => ((AnimationNodeBlendSpace1D)_graph.GetNode("move")).MaxSpace;

    public void SetVelocity(Vector3 velocity) => _targetSpeed = (float)new Vector2(velocity.X, velocity.Z).Length();

    public bool Turn(float yawRadians)
    {
        string clip = yawRadians >= 0f ? TurnLeftAnim : TurnRightAnim;
        if (!_hasTurn || !_lib.HasAnimation(clip) || Speed > StillSpeed || NpcLocomotionStates.IsPose(State) || !_turnGate.TryArm(_tree.Get(TurnActiveParameter).AsBool())) return false;
        ((AnimationNodeAnimation)_graph.GetNode("turnclip")).Animation = clip;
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

    public void Step(double delta)
    {
        _turnGate.Tick(_tree.Get(TurnActiveParameter).AsBool());
        Speed = Mathf.Lerp(Speed, _targetSpeed, 1f - Mathf.Exp(-BlendSharpness * (float)delta));
        _tree.Set(BlendParameter, Speed);
        _tree.Set(TimeScaleParameter, NpcLocomotionStates.TimeScale(Speed, MaxBlendSpeed));
        float upperWeight = _upperBody.Step((float)delta);
        if (MathF.Abs(upperWeight - _appliedUpperWeight) > 1e-4f)
        {
            _appliedUpperWeight = upperWeight;
            _tree.Set(UpperBodyBlendParameter, upperWeight);
        }
        string pose = PoseName(_states.Update(Speed, _targetSpeed));
        if (pose == _pose) return;
        _pose = pose;
        _tree.Set(PoseParameter, pose);
    }

    public override void _Process(double delta) => Step(delta);
}
