using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Materials.OpenPbr;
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
    private int _headBone = -1;
    private int _leftEyeBone = -1;
    private int _rightEyeBone = -1;
    private SysQuat _lastLeftDelta = SysQuat.Identity;
    private SysQuat _lastRightDelta = SysQuat.Identity;
    private SysQuat? _lastWrittenLeft;
    private SysQuat? _lastWrittenRight;
    private EyeBehaviorModel _model = new();
    private EyeGazeAttentionModel _attention = new();

    public Node3D? LookTarget { get; set; }

    public bool AutoTrackActiveCamera { get; set; } = true;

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
        bool autoTrackActiveCamera = true)
    {
        if (actorRoot.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) is { } existing)
        {
            existing.AutoTrackActiveCamera = autoTrackActiveCamera;
            if (appearance != null) existing.ApplyAppearance(appearance);
            return existing;
        }
        var controller = new EyeBehaviorController
        {
            Name = nameof(EyeBehaviorController),
            _model = new EyeBehaviorModel(seed),
            _attention = new EyeGazeAttentionModel(seed ^ 0xA5A55A5Au),
            AutoTrackActiveCamera = autoTrackActiveCamera,
            Appearance = appearance ?? EyeAppearanceConfig.Vanilla,
        };
        actorRoot.AddChild(controller);
        return controller;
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
            LookTarget = null;
        }
        base._Notification(what);
    }

    public override void _Ready()
    {
        if (GetParent() is Node3D root)
        {
            DiscoverRig(root);
            SolveAndApplyMeniscus();
            ApplyDefaultLashShadowMap();
            ApplyAppearance(Appearance);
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
            ClearBlinkBeforeSkip();
            return;
        }
        float dt = (float)delta;
        var targetAngles = ResolveTargetAngles(dt);
        if (_attention.BlinkRequested) _model.TriggerBlink();
        bool micro = LightingQuality.Settings.EyeMicroSaccades;
        LastSample = _model.Step(dt, targetAngles, micro);
        ApplyBones(LastSample);
        ApplyShaderParameters(LastSample);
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
                _headBone = skel.FindBone("HEAD");
                _leftEyeBone = skel.FindBone("skin_bone_L_Eye");
                _rightEyeBone = skel.FindBone("skin_bone_R_Eye");
            }
            if (child is MeshInstance3D mesh)
            {
                if (UsesEyeShader(mesh)) _eyeMeshes.Add(mesh);
                else if (_headMesh == null && IsHeadMesh(mesh.Name)) _headMesh = mesh;
            }
            DiscoverRig(child);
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

    private static (SysQuat Delta, SysQuat Written) ApplyRelativeBone(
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
        skeleton.SetBonePoseRotation(bone, new Quaternion(composed.X, composed.Y, composed.Z, composed.W));
        return (nextDelta, composed);
    }

    private void ClearBlinkBeforeSkip()
    {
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
