using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.UI.Swf;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal sealed partial class PowerArmorEntryChoreography : Node
{
    public const string NodeName = "PowerArmorEntryChoreography";
    public const string FrameModelPath = "meshes/furniture/powerarmor/characterassets/powerarmorfurniture.nif";
    public const string FrameSkeletonPath = "meshes/furniture/powerarmor/characterassets/skeleton.hkx";
    public const string FrameEnterClipPath = "meshes/furniture/powerarmor/animations/enterfromstand.hkx";
    public const string PlayerEnterClipPath = "meshes/actors/character/animations/furniture/powerarmor/neutral/enterfromstand.hkx";

    private const string CacheFolder = "object-clips";
    private const string RigRootName = "PowerArmorEntryRig";
    private const string FramePlayerName = "PowerArmorFramePlayer";
    private const string PlayerAnimName = "PowerArmorEntryPlayer";
    private const string EnterClipKey = "pa_enter";
    private const string SoundPrefix = "SoundPlay.";
    private const float BlendIntoPovSeconds = 0.75f;
    private const float ShotFovDeg = 56f;
    private const float ShotStartBack = 3.35f;
    private const float ShotEndBack = 2.40f;
    private const float ShotRightOffset = 0.85f;
    private const float ShotHeight = 1.52f;
    private const float LookHeight = 1.15f;
    private const float FallbackEyeHeight = 1.71f;

    private readonly List<AnimationTree> _pausedTrees = [];
    private readonly List<(VisualInstance3D Mesh, uint Layers)> _hiddenMeshes = [];
    private readonly List<PhysicsBody3D> _excludedBodies = [];
    private readonly HashSet<string> _playedFrameSounds = new(StringComparer.OrdinalIgnoreCase);

    private PlayerController? _player;
    private CameraRig? _rig;
    private Func<AnimationGraphBridge?>? _bridge;
    private Node3D? _frameNode;
    private Node3D? _frameRigRoot;
    private AnimationPlayer? _framePlayer;
    private AnimationPlayer? _playerAnim;
    private ActorIkModifier? _ikModifier;
    private bool _ikWasEnabled;
    private Node3D? _arms;
    private bool _armsWereVisible;
    private bool _treesPaused;
    private bool _skipNextCameraTransition;
    private Action? _onComplete;

    private Vector3 _frameOrigin;
    private Basis _frameBasis = Basis.Identity;
    private float _frameYaw;
    private float _duration;
    private float _elapsed;
    private Vector3 _playerStartOffset;
    private RootMotionArc? _rootMotionArc;
    private Vector3[] _rootMotionCurve = [];
    private bool _hasRootMotion;

    public bool IsActive { get; private set; }

    public static bool IsRunning(Node3D player) =>
        GodotObject.IsInstanceValid(player)
        && player.GetNodeOrNull<PowerArmorEntryChoreography>(NodeName) is { IsActive: true };

    public static bool ConsumeSkipCameraTransition(Node3D player) =>
        GodotObject.IsInstanceValid(player)
        && player.GetNodeOrNull<PowerArmorEntryChoreography>(NodeName) is { } self
        && self.TakeSkipCameraTransition();

    public static PowerArmorEntryChoreography Ensure(PlayerController player, CameraRig rig, Func<AnimationGraphBridge?> bridge)
    {
        if (player.GetNodeOrNull<PowerArmorEntryChoreography>(NodeName) is { } existing)
        {
            existing._player = player;
            existing._rig = rig;
            existing._bridge = bridge;
            return existing;
        }
        var node = new PowerArmorEntryChoreography
        {
            Name = NodeName,
            _player = player,
            _rig = rig,
            _bridge = bridge,
        };
        node.SetProcess(false);
        player.AddChild(node);
        return node;
    }

    public bool TakeSkipCameraTransition()
    {
        if (!_skipNextCameraTransition) return false;
        _skipNextCameraTransition = false;
        return true;
    }

    public bool BeginEnter(Node3D frameNode, Action onComplete)
    {
        if (IsActive) return ReferenceEquals(frameNode, _frameNode);
        if (_player is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return false;
        if (_rig is not { } rig || !GodotObject.IsInstanceValid(rig)) return false;
        if (!GodotObject.IsInstanceValid(frameNode) || !frameNode.IsInsideTree()) return false;

        _frameNode = frameNode;
        _frameOrigin = frameNode.GlobalPosition;
        _frameBasis = frameNode.GlobalBasis.Orthonormalized();
        _frameYaw = (float)frameNode.GlobalRotation.Y;
        _onComplete = onComplete;
        _elapsed = 0f;
        _playedFrameSounds.Clear();
        _playerStartOffset = Vector3.Zero;
        _rootMotionArc = null;
        _rootMotionCurve = [];
        _hasRootMotion = false;

        float frameLen = StartFrameRig(frameNode);
        float playerLen = StartPlayerClip(player);
        _duration = MathF.Max(frameLen, playerLen);
        if (_duration <= 0.05f)
        {
            GD.PushWarning("[PowerArmorEntry] neither frame nor player enter clip loaded; falling back to instant entry.");
            Cleanup();
            return false;
        }

        IsActive = true;
        AlignPlayerToFrame(player, frameNode);
        HideFirstPersonArms(rig);
        if (player.GetNodeOrNull<Node3D>("Body") is { } body && GodotObject.IsInstanceValid(body))
            body.Visible = true;
        if (_framePlayer is not null && GodotObject.IsInstanceValid(_framePlayer))
            _framePlayer.Play(EnterClipKey);
        if (_playerAnim is not null && GodotObject.IsInstanceValid(_playerAnim))
            _playerAnim.Play(EnterClipKey);
        UpdateCamera(0f);
        SetProcess(true);
        GD.Print($"[PowerArmorEntry] started: frameClip={frameLen:0.00}s playerClip={playerLen:0.00}s total={_duration:0.00}s startOffset={_playerStartOffset}");
        return true;
    }

    public void Cancel()
    {
        if (!IsActive) return;
        _onComplete = null;
        Cleanup();
    }

    public override void _ExitTree()
    {
        if (IsActive) Cancel();
        else Cleanup();
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        if (!IsActive)
        {
            SetProcess(false);
            return;
        }
        if (_player is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree()
            || _frameNode is not { } frameNode || !GodotObject.IsInstanceValid(frameNode) || !frameNode.IsInsideTree())
        {
            Cancel();
            return;
        }

        float animTime = _elapsed + (float)delta;
        if (_playerAnim is not null && GodotObject.IsInstanceValid(_playerAnim) && _playerAnim.IsPlaying())
        {
            animTime = (float)_playerAnim.CurrentAnimationPosition;
            if (_framePlayer is not null && GodotObject.IsInstanceValid(_framePlayer) && _framePlayer.IsPlaying())
            {
                float framePos = (float)_framePlayer.CurrentAnimationPosition;
                if (MathF.Abs(framePos - animTime) > 0.04f)
                    _framePlayer.Seek(Math.Clamp(animTime, 0f, _duration), true, true);
            }
        }
        else if (_framePlayer is not null && GodotObject.IsInstanceValid(_framePlayer) && _framePlayer.IsPlaying())
        {
            animTime = (float)_framePlayer.CurrentAnimationPosition;
        }
        _elapsed = animTime;

        bool clipDone = (_playerAnim is null || !GodotObject.IsInstanceValid(_playerAnim) || !_playerAnim.IsPlaying())
            && (_framePlayer is null || !GodotObject.IsInstanceValid(_framePlayer) || !_framePlayer.IsPlaying());
        if (_hasRootMotion)
        {
            var localOff = _playerStartOffset + SampleRootMotion(_elapsed);
            player.GlobalPosition = _frameOrigin + _frameBasis * localOff;
            player.Rotation = new Vector3(0f, _frameYaw, 0f);
            player.Velocity = Vector3.Zero;
        }
        UpdateCamera(_elapsed);
        if (!clipDone && _elapsed < _duration - 0.01f) return;

        var commit = _onComplete;
        var yaw = _frameYaw;
        _onComplete = null;
        Cleanup();
        player.FaceYaw(yaw);
        GD.Print("[PowerArmorEntry] completed; committing Power Armor entry.");
        _skipNextCameraTransition = true;
        try { commit?.Invoke(); }
        finally { _skipNextCameraTransition = false; }
    }

    private float StartFrameRig(Node3D frameNode)
    {
        Node3D? root = null;
        try
        {
            if (NifAnimationClipSource.ReadMesh(FrameSkeletonPath) is not { } skeletonBytes) return 0f;
            if (NifAnimationClipSource.ReadMesh(FrameEnterClipPath) is not { } clipBytes) return 0f;
            if (SwfMovieSource.DataDir() is not { } data) return 0f;

            GameLoader.EnsureAssetRoots(data);
            var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
            var globalCache = ProjectSettings.GlobalizePath(cache);
            Directory.CreateDirectory(globalCache);

            var plainSkeleton = RadicleHkxPlain.Skeleton(skeletonBytes);
            var plainClip = RadicleHkxPlain.Clip(skeletonBytes, clipBytes, false);
            root = new Node3D { Name = RigRootName };
            var skeleton = PlainRigBuilder.Skeleton(plainSkeleton);
            root.AddChild(skeleton);

            int skinned = AttachSkinnedMeshes(skeleton, cache, globalCache, data);
            if (skinned == 0)
            {
                root.Free();
                root = null;
                GD.PushWarning("[PowerArmorEntry] PowerArmorFurniture.nif produced 0 skinned meshes.");
                return 0f;
            }
            ActorRigAssembly.AddMissingSkinBones(skeleton);

            var events = NpcAnimationEvents.Ensure(root);
            events.ClipEvent += OnFrameClipEvent;

            var animation = NpcAnimationEvents.Wire(PlainRigBuilder.Clip(plainClip, plainSkeleton.BoneNames), Animation.LoopModeEnum.None);
            var library = new AnimationLibrary();
            library.AddAnimation(EnterClipKey, animation);

            var player = new AnimationPlayer { Name = FramePlayerName };
            player.AddAnimationLibrary("", library);
            root.AddChild(player);

            _hiddenMeshes.Clear();
            CollectMeshes(frameNode, _hiddenMeshes);
            if (frameNode is VisualInstance3D selfVisual) _hiddenMeshes.Add((selfVisual, selfVisual.Layers));
            foreach (var (mesh, _) in _hiddenMeshes) mesh.Layers = 0;

            frameNode.AddChild(root);
            _frameRigRoot = root;
            root = null;
            _framePlayer = player;
            return MathF.Max(0f, (float)animation.Length);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or IOException)
        {
            if (root is not null && GodotObject.IsInstanceValid(root)) root.Free();
            GD.PushWarning($"[PowerArmorEntry] frame rig failed: {ex.Message}");
            return 0f;
        }
    }

    private float StartPlayerClip(PlayerController player)
    {
        try
        {
            if (player.GetNodeOrNull<Node3D>("Body/Model") is not { } model || !GodotObject.IsInstanceValid(model)) return 0f;
            if (model.GetNodeOrNull<Skeleton3D>("Skeleton3D") is null) return 0f;
            if (!NpcIdle.PrepareClips([(PlayerEnterClipPath, false)], ActorRigAssembly.HumanSkeletonEntry)) return 0f;
            if (NpcIdle.LoadClip(PlayerEnterClipPath) is not { } clip) return 0f;

            ActorIdlePlayback.Stop(model);
            PausePlayerLocomotion(model);

            var playerClip = (Animation)clip.Duplicate();
            playerClip.LoopMode = Animation.LoopModeEnum.None;
            LoadRootMotionCurve(playerClip);
            var library = new AnimationLibrary();
            library.AddAnimation(EnterClipKey, playerClip);
            var animPlayer = new AnimationPlayer { Name = PlayerAnimName };
            animPlayer.AddAnimationLibrary("", library);
            model.AddChild(animPlayer);
            _playerAnim = animPlayer;
            return MathF.Max(0f, (float)playerClip.Length);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or IOException)
        {
            GD.PushWarning($"[PowerArmorEntry] player climb-in clip failed: {ex.Message}");
            return 0f;
        }
    }

    private void LoadRootMotionCurve(Animation clip)
    {
        var arc = RootMotionMetaData.ArcOf(clip);
        if (arc is not null && arc.Count > 0)
        {
            _rootMotionArc = arc;
            _rootMotionCurve = [];
            var total = arc.Displacement(0f, 1f);
            _playerStartOffset = -new Vector3(total.X, total.Y, total.Z);
            _hasRootMotion = true;
            return;
        }
        if (NifAnimationClipSource.ReadMesh(ActorRigAssembly.HumanSkeletonEntry) is not { } skelBytes
            || NifAnimationClipSource.ReadMesh(PlayerEnterClipPath) is not { } clipBytes)
            return;
        var plain = RadicleHkxPlain.Clip(skelBytes, clipBytes, false);
        if (!plain.RootMotion.Available || plain.RootMotion.Deltas.Length == 0) return;
        var deltas = plain.RootMotion.Deltas;
        var rawCurve = new Vector3[deltas.Length];
        var sum = Vector3.Zero;
        for (int i = 0; i < deltas.Length; i++)
        {
            sum += new Vector3(deltas[i].X, deltas[i].Y, deltas[i].Z);
            rawCurve[i] = sum;
        }
        _rootMotionArc = null;
        _rootMotionCurve = rawCurve;
        _playerStartOffset = -sum;
        _hasRootMotion = true;
    }

    private Vector3 SampleRootMotion(float elapsed)
    {
        if (_rootMotionArc is { } arc)
            return RootMotionMetaData.SampleOffset(arc, elapsed, _duration);
        int count = _rootMotionCurve.Length;
        if (count == 0) return Vector3.Zero;
        if (count == 1 || _duration <= 0f) return _rootMotionCurve[count - 1];
        float pos = Math.Clamp(elapsed / _duration, 0f, 1f) * (count - 1);
        int i0 = (int)MathF.Floor(pos);
        int i1 = Math.Min(count - 1, i0 + 1);
        return _rootMotionCurve[i0].Lerp(_rootMotionCurve[i1], pos - i0);
    }

    private void AlignPlayerToFrame(PlayerController player, Node3D frameNode)
    {
        _excludedBodies.Clear();
        ExcludeFrameBodies(player, frameNode);
        player.Velocity = Vector3.Zero;
        player.GlobalPosition = _frameOrigin + _frameBasis * _playerStartOffset;
        player.FaceYaw(_frameYaw);
    }

    private void ExcludeFrameBodies(CharacterBody3D player, Node node)
    {
        if (node is PhysicsBody3D body && GodotObject.IsInstanceValid(body))
        {
            player.AddCollisionExceptionWith(body);
            _excludedBodies.Add(body);
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++) ExcludeFrameBodies(player, node.GetChild(i));
    }

    private void PausePlayerLocomotion(Node3D model)
    {
        _treesPaused = true;
        if (_bridge?.Invoke() is { } bridge) bridge.Suspended = true;
        if (model.GetNodeOrNull<PlayerAnimator>("Animator") is { } animator) animator.Seated = true;
        if (ActorIkModifier.Of(model) is { } ik && GodotObject.IsInstanceValid(ik))
        {
            _ikModifier = ik;
            _ikWasEnabled = ik.IkEnabled;
            ik.IkEnabled = false;
        }
        PauseActiveTrees(model);
    }

    private void PauseActiveTrees(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is AnimationTree { Active: true } tree)
            {
                tree.Active = false;
                _pausedTrees.Add(tree);
            }
            PauseActiveTrees(child);
        }
    }

    private void ResumePlayerLocomotion()
    {
        if (!_treesPaused) return;
        _treesPaused = false;
        if (_bridge?.Invoke() is { } bridge) bridge.Suspended = false;
        if (_player is { } player && GodotObject.IsInstanceValid(player)
            && player.GetNodeOrNull<PlayerAnimator>("Body/Model/Animator") is { } animator)
            animator.Seated = false;
        if (_ikModifier is not null)
        {
            if (GodotObject.IsInstanceValid(_ikModifier))
                _ikModifier.IkEnabled = _ikWasEnabled;
            _ikModifier = null;
        }
        foreach (var tree in _pausedTrees)
            if (GodotObject.IsInstanceValid(tree)) tree.Active = true;
        _pausedTrees.Clear();
    }

    private void HideFirstPersonArms(CameraRig rig)
    {
        if (!GodotObject.IsInstanceValid(rig.Camera)) return;
        _arms = rig.Camera.GetNodeOrNull<Node3D>("Arms");
        if (_arms is not null && GodotObject.IsInstanceValid(_arms))
        {
            _armsWereVisible = _arms.Visible;
            _arms.Visible = false;
        }
    }

    private void UpdateCamera(float elapsed)
    {
        if (_rig is not { } rig || !GodotObject.IsInstanceValid(rig) || _player is not { } player || !GodotObject.IsInstanceValid(player))
            return;

        float blendWindow = MathF.Min(BlendIntoPovSeconds, _duration * 0.3f);
        float blendStart = MathF.Max(0f, _duration - blendWindow);
        float panT = blendStart > 0.01f ? Math.Clamp(elapsed / blendStart, 0f, 1f) : 1f;
        float smoothPan = panT * panT * (3f - 2f * panT);

        Vector3 lookAt = _frameOrigin + Vector3.Up * LookHeight;
        float back = Mathf.Lerp(ShotStartBack, ShotEndBack, smoothPan);
        Vector3 desired = _frameOrigin + _frameBasis.Z * back + _frameBasis.X * ShotRightOffset + Vector3.Up * ShotHeight;
        Vector3 exteriorPos = ClipAgainstWorld(lookAt, desired);
        float fov = ShotFovDeg;

        if (elapsed > blendStart && blendWindow > 0.01f)
        {
            float bt = Math.Clamp((elapsed - blendStart) / blendWindow, 0f, 1f);
            float s = bt * bt * (3f - 2f * bt);
            float eyeHeight = rig.Position.Y > 0.2f ? (float)rig.Position.Y : FallbackEyeHeight;
            Vector3 targetPos;
            Vector3 targetLook;
            float targetFov = CameraPoses.Scaled(CameraPoses.For(rig.Pov, rig.ThirdPersonDistance, rig.ThirdPersonHeight).PoseFovDeg);
            if (rig.Pov == CameraMode.ThirdPerson)
            {
                Vector3 orbit = _frameOrigin + Vector3.Up * (eyeHeight + rig.ThirdPersonHeight) + _frameBasis.Z * rig.ThirdPersonDistance;
                targetPos = ClipAgainstWorld(lookAt, orbit);
                targetLook = lookAt;
            }
            else
            {
                float pitch = rig.Pitch;
                Vector3 forward = (new Basis(Vector3.Up, _frameYaw) * new Basis(Vector3.Right, pitch)) * Vector3.Forward;
                targetPos = _frameOrigin + Vector3.Up * eyeHeight;
                targetLook = targetPos + forward * 2.0f;
            }
            exteriorPos = exteriorPos.Lerp(targetPos, s);
            lookAt = lookAt.Lerp(targetLook, s);
            fov = Mathf.Lerp(ShotFovDeg, targetFov, s);
        }

        rig.SetChoreography(exteriorPos, lookAt, fov);
    }

    private Vector3 ClipAgainstWorld(Vector3 from, Vector3 to)
    {
        if (_player is not { } player || !player.IsInsideTree() || player.GetWorld3D()?.DirectSpaceState is not { } space)
            return to;
        using var query = PhysicsRayQueryParameters3D.Create(from, to);
        var exclude = new Godot.Collections.Array<Rid> { player.GetRid() };
        foreach (var body in _excludedBodies)
            if (GodotObject.IsInstanceValid(body)) exclude.Add(body.GetRid());
        query.Exclude = exclude;
        query.CollisionMask = player.CollisionMask;
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return to;
        Vector3 point = hit["position"].AsVector3();
        Vector3 dir = (to - from);
        float dist = (float)from.DistanceTo(point);
        if (dir.LengthSquared() < 1e-6f || dist <= 0.25f) return from + dir.Normalized() * 0.25f;
        return from + dir.Normalized() * MathF.Max(0.25f, dist - 0.18f);
    }

    private void OnFrameClipEvent(string eventName)
    {
        if (string.IsNullOrEmpty(eventName)) return;
        string soundId = eventName.StartsWith(SoundPrefix, StringComparison.OrdinalIgnoreCase)
            ? eventName[SoundPrefix.Length..]
            : string.Empty;
        if (soundId.Length > 0 && _playedFrameSounds.Add(soundId))
            MenuSounds.PlayEditorId(this, soundId);
    }

    private void Cleanup()
    {
        IsActive = false;
        SetProcess(false);

        if (_playerAnim is not null)
        {
            if (GodotObject.IsInstanceValid(_playerAnim))
            {
                _playerAnim.GetParent()?.RemoveChild(_playerAnim);
                _playerAnim.Free();
            }
            _playerAnim = null;
        }
        ResumePlayerLocomotion();

        if (_framePlayer is not null && GodotObject.IsInstanceValid(_framePlayer))
            _framePlayer.Stop();
        _framePlayer = null;

        if (_frameRigRoot is not null)
        {
            if (GodotObject.IsInstanceValid(_frameRigRoot))
            {
                _frameRigRoot.GetParent()?.RemoveChild(_frameRigRoot);
                _frameRigRoot.Free();
            }
            _frameRigRoot = null;
        }

        foreach (var (mesh, layers) in _hiddenMeshes)
            if (GodotObject.IsInstanceValid(mesh)) mesh.Layers = layers;
        _hiddenMeshes.Clear();

        if (_player is { } player && GodotObject.IsInstanceValid(player))
        {
            foreach (var body in _excludedBodies)
                if (GodotObject.IsInstanceValid(body)) player.RemoveCollisionExceptionWith(body);
        }
        _excludedBodies.Clear();

        if (_arms is not null && GodotObject.IsInstanceValid(_arms))
            _arms.Visible = _armsWereVisible;
        _arms = null;

        if (_rig is { } rig && GodotObject.IsInstanceValid(rig))
            rig.ClearChoreography();

        _frameNode = null;
        _playedFrameSounds.Clear();
        _playerStartOffset = Vector3.Zero;
        _rootMotionArc = null;
        _rootMotionCurve = [];
        _hasRootMotion = false;
    }

    private static int AttachSkinnedMeshes(Skeleton3D skeleton, string cache, string globalCache, string data)
    {
        int skinned = 0;
        foreach (var mesh in NifSkinConverter.ConvertNif(FrameModelPath, cache, globalCache, true, data))
        {
            if (mesh.Skin is null)
            {
                mesh.Free();
                continue;
            }
            skeleton.AddChild(mesh);
            mesh.Skeleton = new NodePath("..");
            skinned++;
        }
        return skinned;
    }

    private static void CollectMeshes(Node root, List<(VisualInstance3D Mesh, uint Layers)> hidden)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is MeshInstance3D mesh && GodotObject.IsInstanceValid(mesh))
                hidden.Add((mesh, mesh.Layers));
            CollectMeshes(child, hidden);
        }
    }

    public static bool TryAttachStaticFrame(Node3D host)
    {
        try
        {
            if (SwfMovieSource.DataDir() is not { } data) return false;
            GameLoader.EnsureAssetRoots(data);
            var cache = AssetCachePaths.Root.PathJoin(CacheFolder);
            var globalCache = ProjectSettings.GlobalizePath(cache);
            Directory.CreateDirectory(globalCache);
            var meshes = NifSkinConverter.ConvertNif(FrameModelPath, cache, globalCache, false, data);
            if (meshes.Count == 0) return false;
            foreach (var mesh in meshes) host.AddChild(mesh);
            return true;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or IOException)
        {
            GD.PushWarning($"[PowerArmorEntry] static frame load failed: {ex.Message}");
            return false;
        }
    }
}
