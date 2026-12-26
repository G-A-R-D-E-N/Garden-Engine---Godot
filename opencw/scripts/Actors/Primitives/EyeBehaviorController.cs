using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Ui.Records;
using SysQuat = System.Numerics.Quaternion;
using SysVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

public partial class EyeBehaviorController : Node
{
    public const string GazeBlinkParameter = "eye_gaze_blink";
    public const string TearRefreshParameter = "eye_tear_refresh";
    private static readonly StringName GazeBlinkParamName = new(GazeBlinkParameter);
    private static readonly StringName TearRefreshParamName = new(TearRefreshParameter);
    private const float RadiansToUvScale = 0.085f;

    private static ImageTexture? _sharedLashMap;
    private readonly List<MeshInstance3D> _eyeMeshes = new();
    private readonly HashSet<ShaderMaterial> _ownedMaterials = new();
    private bool _hasAppliedShader;
    private Vector4 _lastPackedShader;
    private float _lastTearSheenBoost;
    private Skeleton3D? _skeleton;
    private MeshInstance3D? _headMesh;
    private ulong _headMeshResourceId;
    private int _leftBlinkShape = -1;
    private int _rightBlinkShape = -1;
    private float _lastLeftBlinkMorph = -1f;
    private float _lastRightBlinkMorph = -1f;
    private int _headBone = -1;
    private int _leftEyeBone = -1;
    private int _rightEyeBone = -1;
    private SysQuat _lastLeftDelta = SysQuat.Identity;
    private SysQuat _lastRightDelta = SysQuat.Identity;
    private SysQuat? _lastWrittenLeft;
    private SysQuat? _lastWrittenRight;
    private EyeBehaviorModel _model = new();
    private EyeGazeAttentionModel _attention = new();
    private FacialAnimationCoordinator _facial = new();
    private OpenCommonwealth.Services.Audio.LipSyncDriver? _lipSync;

    public Node3D? LookTarget { get; set; }

    public bool AutoTrackActiveCamera { get; set; } = true;

    public bool IsDead
    {
        get => _model.IsDead;
        set => SetDead(value, immediate: false);
    }

    public bool IsSpeaking { get; set; }

    public FacialAnimationCoordinator FacialAnimation => _facial;

    public EyeBehaviorSample LastSample { get; private set; }

    public EyeMeniscusProfile? MeniscusProfile { get; private set; }

    public EyeAppearanceConfig Appearance { get; private set; } = EyeAppearanceConfig.Vanilla;

    public void ApplyAppearance(EyeAppearanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Appearance = config;
        var left = config.EffectiveLeft;
        var right = config.EffectiveRight;
        var lIris = left.PackIrisColorAndMelanin();
        var rIris = right.PackIrisColorAndMelanin();
        var lCentral = left.PackCentralRing();
        var rCentral = right.PackCentralRing();
        var lLimbus = left.PackLimbus();
        var rLimbus = right.PackLimbus();
        var lSclera = left.PackSclera();
        var rSclera = right.PackSclera();

        Transform3D headWorld = _skeleton != null && GodotObject.IsInstanceValid(_skeleton) && _headBone >= 0
            ? _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(_headBone)
            : (GetParent() is Node3D p && GodotObject.IsInstanceValid(p) ? p.GlobalTransform : Transform3D.Identity);
        Transform3D headInv = headWorld.AffineInverse();

        foreach (var mesh in _eyeMeshes)
        {
            if (!GodotObject.IsInstanceValid(mesh) || mesh.Mesh == null) continue;
            var aabb = mesh.GetAabb();
            Vector3 meshCenterWorld = mesh.GlobalTransform * aabb.GetCenter();
            float relativeToHeadX = (float)(headInv * meshCenterWorld).X;
            float sideOverride = EyeAppearanceConfig.ResolveSideOverride(mesh.Name, (float)aabb.Position.X, (float)aabb.End.X, relativeToHeadX);
            float splitX = 0.5f * ((float)aabb.Position.X + (float)aabb.End.X);
            foreach (var sm in EnumerateOwnedEyeMaterials(mesh))
            {
                sm.SetShaderParameter("eye_custom_color_enabled", config.Enabled);
                sm.SetShaderParameter("eye_side_override", sideOverride);
                sm.SetShaderParameter("eye_side_split_x", splitX);
                sm.SetShaderParameter("eye_left_iris_color", new Vector4(lIris.X, lIris.Y, lIris.Z, lIris.W));
                sm.SetShaderParameter("eye_right_iris_color", new Vector4(rIris.X, rIris.Y, rIris.Z, rIris.W));
                sm.SetShaderParameter("eye_left_central_ring", new Vector4(lCentral.X, lCentral.Y, lCentral.Z, lCentral.W));
                sm.SetShaderParameter("eye_right_central_ring", new Vector4(rCentral.X, rCentral.Y, rCentral.Z, rCentral.W));
                sm.SetShaderParameter("eye_left_limbus", new Vector4(lLimbus.X, lLimbus.Y, lLimbus.Z, lLimbus.W));
                sm.SetShaderParameter("eye_right_limbus", new Vector4(rLimbus.X, rLimbus.Y, rLimbus.Z, rLimbus.W));
                sm.SetShaderParameter("eye_left_sclera", new Vector4(lSclera.X, lSclera.Y, lSclera.Z, lSclera.W));
                sm.SetShaderParameter("eye_right_sclera", new Vector4(rSclera.X, rSclera.Y, rSclera.Z, rSclera.W));
            }
        }
    }

    private IEnumerable<ShaderMaterial> EnumerateOwnedEyeMaterials(MeshInstance3D mesh)
    {
        if (mesh.MaterialOverride is ShaderMaterial ov && OpenPbrShaderVariant.IsEyePath(ov.Shader?.ResourcePath))
        {
            if (_ownedMaterials.Add(ov))
            {
                ov = (ShaderMaterial)ov.Duplicate();
                _ownedMaterials.Add(ov);
                mesh.MaterialOverride = ov;
            }
            yield return ov;
            yield break;
        }
        int count = mesh.Mesh?.GetSurfaceCount() ?? 0;
        for (int i = 0; i < count; i++)
        {
            if (mesh.GetActiveMaterial(i) is not ShaderMaterial sm || !OpenPbrShaderVariant.IsEyePath(sm.Shader?.ResourcePath))
                continue;
            if (mesh.GetSurfaceOverrideMaterial(i) == null || !_ownedMaterials.Contains(sm))
            {
                sm = (ShaderMaterial)sm.Duplicate();
                _ownedMaterials.Add(sm);
                mesh.SetSurfaceOverrideMaterial(i, sm);
            }
            yield return sm;
        }
    }

    public static EyeBehaviorController Attach(
        Node3D actorRoot,
        uint seed,
        EyeAppearanceConfig? appearance = null,
        bool autoTrackActiveCamera = true,
        bool isDead = false)
    {
        bool initialDead = isDead || !NpcPuppetMeta.IsAlive(actorRoot);
        if (actorRoot.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } existing)
        {
            existing.AutoTrackActiveCamera = autoTrackActiveCamera;
            if (appearance != null) existing.ApplyAppearance(appearance);
            if (initialDead) existing.SetDead(true, immediate: true);
            return existing;
        }
        var controller = new EyeBehaviorController
        {
            Name = nameof(EyeBehaviorController),
            _model = new EyeBehaviorModel(seed, Blink()),
            _attention = new EyeGazeAttentionModel(seed ^ 0xA5A55A5Au),
            AutoTrackActiveCamera = autoTrackActiveCamera,
            Appearance = appearance ?? EyeAppearanceConfig.Vanilla,
        };
        if (initialDead)
            controller.SetDead(true, immediate: true);
        actorRoot.AddChild(controller);
        return controller;
    }

    private static (object? Records, BlinkTiming Timing) _blink;

    private static BlinkTiming Blink()
    {
        if (GameLoader.ActiveRecords is not { } records) return default;
        if (ReferenceEquals(_blink.Records, records)) return _blink.Timing;
        var reader = new RadicleRecordReader(records);
        _blink = (records, BlinkTiming.Read(
            name => GmstSettings.Float(reader, name, 0f),
            name => GmstSettings.Bool(reader, name, true)));
        return _blink.Timing;
    }

    public override void _EnterTree() => SetProcess(_eyeMeshes.Count > 0 || _leftEyeBone >= 0 || _rightEyeBone >= 0);

    public override void _ExitTree() => SetProcess(false);

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _eyeMeshes.Clear();
            _ownedMaterials.Clear();
            _skeleton = null;
            _headMesh = null;
            _headMeshResourceId = 0;
            _lipSync = null;
            LookTarget = null;
        }
        base._Notification(what);
    }

    public override void _Ready()
    {
        RefreshRig();
    }

    public void RefreshRig()
    {
        _eyeMeshes.Clear();
        _ownedMaterials.Clear();
        _skeleton = null;
        _headMesh = null;
        _headMeshResourceId = 0;
        _leftBlinkShape = -1;
        _rightBlinkShape = -1;
        _lastLeftBlinkMorph = -1f;
        _lastRightBlinkMorph = -1f;
        _headBone = -1;
        _leftEyeBone = -1;
        _rightEyeBone = -1;
        _hasAppliedShader = false;
        if (GetParent() is Node3D root && GodotObject.IsInstanceValid(root))
        {
            DiscoverRig(root);
            SolveAndApplyMeniscus();
            ApplyDefaultLashShadowMap();
            ApplyAppearance(Appearance);
            if (_model.IsDead)
            {
                _model.SetDead(true, immediate: true);
                PublishDeadLidClosure();
            }
        }
        SetProcess(_eyeMeshes.Count > 0 || _leftEyeBone >= 0 || _rightEyeBone >= 0);
    }

    private void ApplyDefaultLashShadowMap()
    {
        if (_eyeMeshes.Count == 0) return;
        var lashTex = GetOrBuildSharedLashMap();
        foreach (var mesh in _eyeMeshes)
        {
            if (!GodotObject.IsInstanceValid(mesh) || mesh.Mesh == null) continue;
            foreach (var sm in EnumerateOwnedEyeMaterials(mesh))
            {
                using var useLash = sm.GetShaderParameter("use_eye_lid_lash_map");
                if (useLash.AsBool()) continue;
                sm.SetShaderParameter("use_eye_lid_lash_map", true);
                sm.SetShaderParameter("eye_lid_lash_map", lashTex);
            }
        }
    }

    private static ImageTexture GetOrBuildSharedLashMap()
    {
        if (_sharedLashMap != null && GodotObject.IsInstanceValid(_sharedLashMap)) return _sharedLashMap;
        var bytes = EyeLidLashMapBuilder.BuildRgba8(EyeLidLashMapBuilder.DefaultSize);
        using var img = Image.CreateFromData(EyeLidLashMapBuilder.DefaultSize, EyeLidLashMapBuilder.DefaultSize, false, Image.Format.Rgba8, bytes);
        _sharedLashMap = ImageTexture.CreateFromImage(img);
        return _sharedLashMap;
    }

    public void TriggerBlink() => _model.TriggerBlink();

    public void SetDead(bool dead, bool immediate = false)
    {
        bool snap = dead && (immediate || ShouldSkipEyeTick() || IsParentMarkedDead());
        _model.SetDead(dead, snap);
        if (dead)
        {
            _facial.ResetCurrentMorphs();
            if (snap) PublishDeadLidClosure();
        }
    }

    private bool IsParentMarkedDead()
    {
        var parent = _parent3D;
        if (parent == null || !GodotObject.IsInstanceValid(parent))
            parent = _parent3D = GetParent() as Node3D;
        return parent != null && !NpcPuppetMeta.IsAlive(parent);
    }

    private void PublishDeadLidClosure()
    {
        if (_eyeMeshes.Count == 0 && _leftEyeBone < 0 && _rightEyeBone < 0) return;
        if (!_model.HasBlinkTiming) _model.SetBlinkTiming(Blink());
        float lid = _model.StepBlinkState(0f);
        _facial.UpdateWithProceduralBlink(_model, 0f, lid, isSpeaking: false, speechUpdated: false);
        var morphs = _facial.CurrentMorphs;
        float combinedLid = MathF.Max(morphs[_facial.LeftBlinkChannel], morphs[_facial.RightBlinkChannel]);
        var sample = new EyeBehaviorSample(
            LastSample.LeftYawRad,
            LastSample.RightYawRad,
            LastSample.PitchRad,
            combinedLid,
            TearSheenBoost: 0f,
            LastSample.ConvergenceRad);
        LastSample = sample;
        ApplyBlinkMorphs(morphs[_facial.LeftBlinkChannel], morphs[_facial.RightBlinkChannel]);
        ApplyShaderParameters(sample);
    }

    private bool ResolveSpeakingState()
    {
        if (IsSpeaking) return true;
        if (_lipSync == null || !GodotObject.IsInstanceValid(_lipSync))
        {
            _lipSync = GetParent()
                ?.GetNodeOrNull<OpenCommonwealth.Services.Audio.NpcVoice>(OpenCommonwealth.Services.Audio.NpcVoice.NodeName)
                ?.GetNodeOrNull<OpenCommonwealth.Services.Audio.LipSyncDriver>(OpenCommonwealth.Services.Audio.LipSyncDriver.NodeName);
        }
        return _lipSync != null && GodotObject.IsInstanceValid(_lipSync) && _lipSync.IsProcessing();
    }

    private const double MaxEyeUpdateDistanceSq = 18.0 * 18.0;
    private Node3D? _parent3D;

    public override void _Process(double delta)
    {
        if (_eyeMeshes.Count == 0 && _leftEyeBone < 0 && _rightEyeBone < 0)
        {
            SetProcess(false);
            return;
        }
        if (ShouldSkipEyeTick())
        {
            if (_model.IsDead)
            {
                // Preserve closed lids for dead actors even when crowd-frozen or past the
                // eye-update distance, snapping any pending gradual close before skipping ticks.
                _model.SetDead(true, immediate: true);
                PublishDeadLidClosure();
                return;
            }
            ClearBlinkBeforeSkip();
            return;
        }
        float dt = (float)delta;
        if (!_model.HasBlinkTiming) _model.SetBlinkTiming(Blink());
        var targetAngles = ResolveTargetAngles(dt);
        bool speaking = ResolveSpeakingState();
        if (_attention.BlinkRequested && !_model.IsDead && (!speaking || _model.CurrentBlinkTiming.AllowBlinksDuringSpeech))
            _model.TriggerBlink();
        bool micro = LightingQuality.Settings.EyeMicroSaccades;
        LastSample = _model.Step(dt, targetAngles, micro, isSpeaking: speaking);
        _facial.UpdateWithProceduralBlink(_model, dt, LastSample.LidClosure, isSpeaking: speaking, speechUpdated: false);
        var morphs = _facial.CurrentMorphs;
        float leftLid = morphs[_facial.LeftBlinkChannel];
        float rightLid = morphs[_facial.RightBlinkChannel];
        var published = LastSample with { LidClosure = MathF.Max(leftLid, rightLid) };
        ApplyBones(published);
        ApplyBlinkMorphs(leftLid, rightLid);
        ApplyShaderParameters(published);
    }

    private bool ShouldSkipEyeTick()
    {
        var parent = _parent3D;
        if (parent == null || !GodotObject.IsInstanceValid(parent))
            parent = _parent3D = GetParent() as Node3D;
        if (parent == null) return false;
        if (!parent.IsVisibleInTree() || NpcCrowdBudget.TierOf(parent) != CrowdTier.Animated) return true;
        if (LookTarget != null && GodotObject.IsInstanceValid(LookTarget)) return false;
        var cam = GetViewport()?.GetCamera3D();
        return cam != null && GodotObject.IsInstanceValid(cam)
            && parent.GlobalPosition.DistanceSquaredTo(cam.GlobalPosition) > MaxEyeUpdateDistanceSq;
    }

    private void DiscoverRig(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is StaticBody3D or CollisionShape3D or NavigationRegion3D or Light3D or Marker3D) continue;
            if (child is Skeleton3D skel && _skeleton == null)
            {
                _skeleton = skel;
                _headBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindHeadBone(skel);
                _leftEyeBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(skel, "skin_bone_L_Eye");
                _rightEyeBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(skel, "skin_bone_R_Eye");
            }
            if (child is MeshInstance3D mesh)
            {
                if (UsesEyeShader(mesh)) _eyeMeshes.Add(mesh);
                else if (_headMesh == null && IsHeadMesh(mesh.Name))
                {
                    _headMesh = mesh;
                    CacheBlinkShapes(mesh);
                }
            }
            DiscoverRig(child);
        }
    }

    private void CacheBlinkShapes(MeshInstance3D headMesh)
    {
        _leftBlinkShape = -1;
        _rightBlinkShape = -1;
        _lastLeftBlinkMorph = -1f;
        _lastRightBlinkMorph = -1f;
        _headMeshResourceId = headMesh.Mesh != null && GodotObject.IsInstanceValid(headMesh.Mesh)
            ? headMesh.Mesh.GetInstanceId()
            : 0;
        if (headMesh.Mesh is not ArrayMesh arrayMesh) return;
        int count = arrayMesh.GetBlendShapeCount();
        for (int i = 0; i < count; i++)
        {
            string name = arrayMesh.GetBlendShapeName(i).ToString();
            if (_leftBlinkShape < 0 && IsLeftBlinkShape(name)) _leftBlinkShape = i;
            else if (_rightBlinkShape < 0 && IsRightBlinkShape(name)) _rightBlinkShape = i;
        }
    }

    private static bool IsLeftBlinkShape(string name) =>
        name.Equals("BlinkLeft", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Blink_L", StringComparison.OrdinalIgnoreCase)
        || name.Equals("LidsClosedL", StringComparison.OrdinalIgnoreCase)
        || name.Equals("EyeBlinkLeft", StringComparison.OrdinalIgnoreCase);

    private static bool IsRightBlinkShape(string name) =>
        name.Equals("BlinkRight", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Blink_R", StringComparison.OrdinalIgnoreCase)
        || name.Equals("LidsClosedR", StringComparison.OrdinalIgnoreCase)
        || name.Equals("EyeBlinkRight", StringComparison.OrdinalIgnoreCase);

    private void ApplyBlinkMorphs(float leftWeight, float rightWeight)
    {
        if (_headMesh == null || !GodotObject.IsInstanceValid(_headMesh)) return;
        ulong meshId = _headMesh.Mesh != null && GodotObject.IsInstanceValid(_headMesh.Mesh)
            ? _headMesh.Mesh.GetInstanceId()
            : 0;
        if (meshId != _headMeshResourceId)
            CacheBlinkShapes(_headMesh);
        if (_leftBlinkShape >= 0 && MathF.Abs(leftWeight - _lastLeftBlinkMorph) > 1e-4f)
        {
            _lastLeftBlinkMorph = leftWeight;
            _headMesh.SetBlendShapeValue(_leftBlinkShape, leftWeight);
        }
        if (_rightBlinkShape >= 0 && MathF.Abs(rightWeight - _lastRightBlinkMorph) > 1e-4f)
        {
            _lastRightBlinkMorph = rightWeight;
            _headMesh.SetBlendShapeValue(_rightBlinkShape, rightWeight);
        }
    }

    private static bool IsHeadMesh(string name)
        => name.Contains("Head", StringComparison.OrdinalIgnoreCase)
           && !name.Contains("Rear", StringComparison.OrdinalIgnoreCase)
           && !name.Contains("Gore", StringComparison.OrdinalIgnoreCase);

    private static readonly StringName MeniscusStrengthParam = new("eye_meniscus_strength");
    private const int MeniscusCacheCapacity = 512;
    private static readonly Dictionary<(ulong HeadRid, ulong EyeRid), (EyeMeniscusProfile? Profile, float Strength)> MeniscusCache = new();

    private void SolveAndApplyMeniscus()
    {
        if (_headMesh?.Mesh is not { } headMesh || _eyeMeshes.Count == 0 || _eyeMeshes[0].Mesh is not { } eyeMesh) return;
        var cacheKey = (headMesh.GetRid().Id, eyeMesh.GetRid().Id);
        float strength;
        if (MeniscusCache.TryGetValue(cacheKey, out var cached))
        {
            MeniscusProfile = cached.Profile;
            strength = cached.Strength;
        }
        else
        {
            var eyeVerts = ReadVerticesMm(eyeMesh);
            if (eyeVerts.Count < 8) return;
            var (headVerts, headTris) = ReadMeshMm(headMesh);
            if (headVerts.Count < 3 || headTris.Count == 0) return;

            var globe = EyeTearMeniscusSolver.FitSphere(eyeVerts);
            MeniscusProfile = EyeTearMeniscusSolver.SolveLowerMeniscus(globe, -SysVec3.UnitZ, SysVec3.UnitY, headVerts, headTris);
            strength = MeniscusProfile == null ? 0.65f
                : MeniscusProfile.Kind == EyeMeniscusContactKind.Crossing ? 0.85f
                : Math.Clamp(0.85f * (1f - 0.25f * MeniscusProfile.MaxOffsetGapMm), 0.55f, 0.85f);
            if (MeniscusCache.Count >= MeniscusCacheCapacity) MeniscusCache.Clear();
            MeniscusCache[cacheKey] = (MeniscusProfile, strength);
        }

        foreach (var mesh in _eyeMeshes)
            foreach (var sm in EnumerateOwnedEyeMaterials(mesh))
                sm.SetShaderParameter(MeniscusStrengthParam, strength);
    }

    private static List<SysVec3> ReadVerticesMm(Mesh mesh)
    {
        var result = new List<SysVec3>();
        if (mesh.GetSurfaceCount() == 0) return result;
        using var arrays = mesh.SurfaceGetArrays(0);
        AppendVerticesMm(arrays, result);
        return result;
    }

    private static (List<SysVec3> Verts, List<(int A, int B, int C)> Tris) ReadMeshMm(Mesh mesh)
    {
        var verts = new List<SysVec3>();
        var tris = new List<(int, int, int)>();
        if (mesh.GetSurfaceCount() == 0) return (verts, tris);
        using var arrays = mesh.SurfaceGetArrays(0);
        AppendVerticesMm(arrays, verts);
        if (verts.Count < 3 || arrays.Count <= (int)Mesh.ArrayType.Index) return (verts, tris);
        using var idxVar = arrays[(int)Mesh.ArrayType.Index];
        if (idxVar.VariantType != Variant.Type.Nil)
        {
            var idx = idxVar.AsInt32Array();
            for (int i = 0; i + 2 < idx.Length; i += 3)
                tris.Add((idx[i], idx[i + 1], idx[i + 2]));
        }
        return (verts, tris);
    }

    private static void AppendVerticesMm(Godot.Collections.Array arrays, List<SysVec3> result)
    {
        if (arrays.Count <= (int)Mesh.ArrayType.Vertex) return;
        using var vertVar = arrays[(int)Mesh.ArrayType.Vertex];
        var verts = vertVar.AsVector3Array();
        result.EnsureCapacity(result.Count + verts.Length);
        for (int i = 0; i < verts.Length; i++)
            result.Add(new SysVec3((float)verts[i].X * 1000f, (float)verts[i].Y * 1000f, (float)verts[i].Z * 1000f));
    }

    private static bool UsesEyeShader(MeshInstance3D mesh)
    {
        if (mesh.MaterialOverride is ShaderMaterial ov && OpenPbrShaderVariant.IsEyePath(ov.Shader?.ResourcePath))
            return true;
        if (mesh.Mesh == null) return false;
        int count = mesh.Mesh.GetSurfaceCount();
        for (int i = 0; i < count; i++)
        {
            var mat = mesh.GetActiveMaterial(i) as ShaderMaterial;
            if (mat != null && OpenPbrShaderVariant.IsEyePath(mat.Shader?.ResourcePath))
                return true;
        }
        return false;
    }

    private EyeVergenceAngles ResolveTargetAngles(float dt)
    {
        if (GetParent() is not Node3D root || !GodotObject.IsInstanceValid(root)) return default;
        Node3D? target = LookTarget != null && GodotObject.IsInstanceValid(LookTarget)
            ? LookTarget
            : (AutoTrackActiveCamera ? GetViewport()?.GetCamera3D() : null);
        bool explicitTarget = LookTarget != null && target == LookTarget;
        Transform3D headWorld = _skeleton != null && GodotObject.IsInstanceValid(_skeleton) && _headBone >= 0
            ? _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(_headBone)
            : root.GlobalTransform;
        Vector3 fwd = -headWorld.Basis.Z;
        Vector3 right = headWorld.Basis.X;
        Vector3 up = headWorld.Basis.Y;
        SysVec3? toTarget = target != null && GodotObject.IsInstanceValid(target) ? ToSys(target.GlobalPosition - headWorld.Origin) : null;
        return _attention.Step(dt, ToSys(fwd), ToSys(right), ToSys(up), toTarget, explicitTarget);
    }

    private static SysVec3 ToSys(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private void ApplyBones(EyeBehaviorSample sample)
    {
        if (_skeleton == null || !GodotObject.IsInstanceValid(_skeleton)) return;
        if (_leftEyeBone >= 0)
            (_lastLeftDelta, _lastWrittenLeft) = ApplyRelativeBone(_skeleton, _leftEyeBone, _lastWrittenLeft, _lastLeftDelta, sample.PitchRad, sample.LeftYawRad);
        if (_rightEyeBone >= 0)
            (_lastRightDelta, _lastWrittenRight) = ApplyRelativeBone(_skeleton, _rightEyeBone, _lastWrittenRight, _lastRightDelta, sample.PitchRad, sample.RightYawRad);
    }

    private static (SysQuat Delta, SysQuat? Written) ApplyRelativeBone(
        Skeleton3D skeleton,
        int bone,
        SysQuat? lastWritten,
        SysQuat prevDelta,
        float pitchRad,
        float yawRad)
    {
        var cur = skeleton.GetBonePoseRotation(bone);
        var curSys = new SysQuat((float)cur.X, (float)cur.Y, (float)cur.Z, (float)cur.W);
        var nextDelta = SysQuat.CreateFromYawPitchRoll(yawRad, pitchRad, 0f);
        var composed = EyeBehaviorModel.ComposeRelativeRotation(curSys, lastWritten, prevDelta, nextDelta);
        var nextQ = new Quaternion(composed.X, composed.Y, composed.Z, composed.W);
        if (Math.Abs(cur.Dot(nextQ)) > 0.99999f)
            return (prevDelta, lastWritten);
        skeleton.SetBonePoseRotation(bone, nextQ);
        return (nextDelta, composed);
    }

    private void ClearBlinkBeforeSkip()
    {
        ApplyBlinkMorphs(0f, 0f);
        if (!_hasAppliedShader || (_lastPackedShader.W == 0f && _lastTearSheenBoost == 0f)) return;
        ApplyPackedShader(new Vector4(_lastPackedShader.X, _lastPackedShader.Y, _lastPackedShader.Z, 0f), 0f);
    }

    private void ApplyShaderParameters(EyeBehaviorSample sample)
    {
        bool hasBones = _leftEyeBone >= 0 && _rightEyeBone >= 0;
        float yawUv = hasBones ? 0f : (sample.LeftYawRad + sample.RightYawRad) * 0.5f * RadiansToUvScale;
        float pitchUv = hasBones ? 0f : -sample.PitchRad * RadiansToUvScale;
        float vergenceUv = hasBones ? 0f : sample.ConvergenceRad * RadiansToUvScale;
        ApplyPackedShader(new Vector4(yawUv, pitchUv, vergenceUv, sample.LidClosure), sample.TearSheenBoost);
    }

    private void ApplyPackedShader(Vector4 packed, float tearSheenBoost)
    {
        if (_hasAppliedShader
            && MathF.Abs((float)(packed.X - _lastPackedShader.X)) < 1e-4f
            && MathF.Abs((float)(packed.Y - _lastPackedShader.Y)) < 1e-4f
            && MathF.Abs((float)(packed.Z - _lastPackedShader.Z)) < 1e-4f
            && MathF.Abs((float)(packed.W - _lastPackedShader.W)) < 1e-4f
            && MathF.Abs(tearSheenBoost - _lastTearSheenBoost) < 1e-4f)
            return;
        _hasAppliedShader = true;
        _lastPackedShader = packed;
        _lastTearSheenBoost = tearSheenBoost;
        for (int i = _eyeMeshes.Count - 1; i >= 0; i--)
        {
            var mesh = _eyeMeshes[i];
            if (!GodotObject.IsInstanceValid(mesh))
            {
                _eyeMeshes.RemoveAt(i);
                continue;
            }
            mesh.SetInstanceShaderParameter(GazeBlinkParamName, packed);
            mesh.SetInstanceShaderParameter(TearRefreshParamName, tearSheenBoost);
        }
    }
}
