using System.Diagnostics;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Hair.Strands;
using OpenCommonwealth.Services.Hair.Strands.Physics;
using OpenCommonwealth.Services.Hair.Strands.Render;
using OpenCommonwealth.Services.Hair.Strands.Runtime;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Lighting.Weather;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

internal sealed class NpcStrandSim
{
    private const double DwellSeconds = 1.0;
    private const float Hysteresis = 0.15f;
    private const double PauseSeconds = 5.0;
    private const float RampEnd = 1.25f;
    private const float StopGap = 1.1f;
    private const double PreRollSeconds = 0.5;
    private const double PreRollChunk = 0.1;
    private const int SaturatedFrames = 30;
    private const double TurnResetDeg = 60.0;
    private const double AccelHz = 15.0;
    private const double AccelSlew = 600.0;
    private const double WindHz = 1.0;
    private const double WindRampSeconds = 0.3;
    private const double WindHeightM = 1.7;
    private const double BudgetHold = 5.0;
    private const double BudgetHz = 4.0;
    private const int RingSize = 3;
    private const float Gravity = 9.81f;
    private static readonly int CapsuleCount = StrandSimRig.CapsuleTemplate.Length;
    private const float ArmRadius = 0.056f;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly HashSet<string> Logged = new(StringComparer.Ordinal);
    private static readonly List<NpcStrandSim> Pool = new();
    private static readonly List<NpcStrandSim> Pick = new();
    private static readonly Comparison<NpcStrandSim> Order = (a, b) =>
    {
        int c = a.Key().CompareTo(b.Key());
        return c != 0 ? c : a._owner.GetInstanceId().CompareTo(b._owner.GetInstanceId());
    };
    private static bool _blocked;
    private static double _budgetEma;
    private static double _budgetAt = double.NegativeInfinity;
    private static double _cutAt = double.NegativeInfinity;
    private static LightingQualitySettings? _paramsFor;
    private static CosseratXpbdParams _params = CosseratXpbdParams.Default;

    private readonly record struct CapsuleBones(int LeftCollar, int LeftUpper, int RightCollar, int RightUpper)
    {
        public static CapsuleBones Resolve(Skeleton3D skeleton) => new(skeleton.FindBone("LArm_Collarbone"), skeleton.FindBone("LArm_UpperArm"),
            skeleton.FindBone("RArm_Collarbone"), skeleton.FindBone("RArm_UpperArm"));
    }

    private sealed class Surface
    {
        public Surface(SurfacePlan plan, StrandSimRig rig, Transform3D headFrame, StrandSimTextures textures)
        {
            Plan = plan;
            Rig = rig;
            HeadFrame = headFrame;
            Textures = textures;
            Ring = new byte[RingSize][];
            for (int i = 0; i < RingSize; i++) Ring[i] = new byte[rig.GuideBytes];
        }

        public SurfacePlan Plan { get; }
        public StrandSimRig Rig { get; }
        public Transform3D HeadFrame { get; }
        public StrandSimTextures Textures { get; }
        public byte[][] Ring { get; }
        public readonly Capsule3[] Prev = new Capsule3[CapsuleCount];
        public readonly Capsule3[] Cur = new Capsule3[CapsuleCount];
        public CosseratStepInput Input;
        public int Next;
        public int Written = -1;
        public bool HasCapsules;
    }

    private sealed class Job
    {
        public Surface[] Surfaces = Array.Empty<Surface>();
        public CosseratXpbdParams Params = CosseratXpbdParams.Default;
        public float PreRoll;
        public bool Settle;
        public bool Saturated;
        public int FaultSurface = -1;
        public double Ms;

        public void Clear(Surface[] surfaces, CosseratXpbdParams parameters)
        {
            Surfaces = surfaces;
            Params = parameters;
            PreRoll = 0f;
            Settle = false;
            Saturated = false;
            FaultSurface = -1;
            Ms = 0.0;
        }
    }

    private readonly NpcStrandHair _owner;
    private readonly string _npc;
    private readonly Node3D _puppet;
    private readonly Skeleton3D? _skel;
    private readonly int _head;
    private Surface[]? _surfaces;
    private Job? _job;
    private Task<Surface[]>? _build;
    private Task? _task;
    private CancellationTokenSource? _cts;
    private bool _wanted;
    private bool _faulted;
    private bool _none;
    private bool _inView;
    private bool _live;
    private double _since;
    private double _budgetUntil = double.NegativeInfinity;
    private double _paused;
    private double _pending;
    private double _preRollLeft;
    private double _frameMs;
    private double _workerMs;
    private float _time;
    private float _sat = 1f;
    private int _satRun;
    private int _guidesAsked;
    private ulong _skelParent;
    private CapsuleBones _bones;
    private int _kinTier = -1;
    private int _kinSamples;
    private double _kinDtPrev;
    private Vector3 _kinX;
    private Vector3 _kinV;
    private Vector3 _kinA;
    private Vector3 _kinOmega;
    private Vector3 _kinAlpha;
    private Basis _kinBasis = Basis.Identity;
    private bool _taskHas;
    private Vector3 _taskX;
    private Basis _taskBasis = Basis.Identity;
    private bool _windHas;
    private Vector3 _windF;
    private Vector3 _windFrom;
    private double _windRampT = WindRampSeconds;
    private SurfaceSource _windSource;

    internal NpcStrandSim(NpcStrandHair owner, string npc, Node3D puppet, Skeleton3D? skel, int head)
    {
        _owner = owner;
        _npc = npc;
        _puppet = puppet;
        _skel = skel;
        _head = head;
    }

    private float Key() => _owner.RankDistance * (_wanted ? 1f - Hysteresis : 1f);

    internal static void Select(bool on, LightingQualitySettings s, List<NpcStrandHair> live)
    {
        if (_blocked) return;
        if (OS.GetThreadCallerId() != OS.GetMainThreadId())
        {
            Block("pre-draw-off-main-thread", live);
            return;
        }
        try
        {
            Rank(on, s, live);
        }
        catch (Exception ex)
        {
            Block(ex.GetType().Name + ": " + ex.Message, live);
        }
    }

    private static void Block(string reason, List<NpcStrandHair> live)
    {
        _blocked = true;
        GD.PrintErr($"HAIR_SIM_FAIL npc=- surface=-1 reason={StrandFallback.Token(reason)}");
        Callable.From(() => Shutdown(live)).CallDeferred();
    }

    private static void Shutdown(List<NpcStrandHair> live)
    {
        foreach (var n in live)
            if (GodotObject.IsInstanceValid(n)) n.Sim?.Free();
    }

    private static void Rank(bool on, LightingQualitySettings s, List<NpcStrandHair> live)
    {
        double now = Clock.Elapsed.TotalSeconds;
        bool simOn = on && s.StrandSim && s.StrandSimMaxNpcs > 0;
        float start = (float)s.StrandSimDistance;
        float keep = start * RampEnd * StopGap;
        double cost = 0.0;
        Pool.Clear();
        foreach (var n in live)
        {
            if (!GodotObject.IsInstanceValid(n) || n.Sim is not { } sim) continue;
            bool has = sim._surfaces != null || sim._build != null;
            if (has) cost += sim._frameMs;
            sim._inView = n.SimEligible && (simOn || has) && sim.InView();
            if (!simOn || !sim._inView || sim._faulted || sim._none || !n.Granted || now < sim._budgetUntil) continue;
            if (n.RankDistance >= (sim._wanted ? keep : start)) continue;
            Pool.Add(sim);
        }
        Pool.Sort(Order);
        Pick.Clear();
        int max = simOn ? s.StrandSimMaxNpcs : 0;
        for (int i = 0; i < Pool.Count && Pick.Count < max; i++) Pick.Add(Pool[i]);
        for (int i = max; i < Pool.Count; i++)
        {
            var sim = Pool[i];
            if (!sim._wanted || now - sim._since >= DwellSeconds) continue;
            int drop = -1;
            for (int k = Pick.Count - 1; k >= 0; k--)
                if (!Pick[k]._wanted)
                {
                    drop = k;
                    break;
                }
            if (drop < 0) break;
            Pick[drop] = sim;
        }
        foreach (var n in live)
        {
            if (!GodotObject.IsInstanceValid(n) || n.Sim is not { } sim) continue;
            bool want = Pick.Contains(sim);
            if (want && !sim._wanted) sim._since = now;
            sim._wanted = want;
        }
        double dt = now - _budgetAt;
        _budgetAt = now;
        _budgetEma = dt > 0.0 && dt < 1.0 ? _budgetEma + (cost - _budgetEma) * (1.0 - Math.Exp(-dt * BudgetHz)) : cost;
        if (!simOn || _budgetEma <= s.StrandSimBudgetMs || now - _cutAt < DwellSeconds) return;
        NpcStrandSim? far = null;
        foreach (var sim in Pick)
            if (far == null || sim._owner.RankDistance > far._owner.RankDistance) far = sim;
        if (far == null) return;
        far._wanted = false;
        far._budgetUntil = now + BudgetHold;
        _cutAt = now;
        if (Logged.Add(far._npc + "|sim-budget"))
            GD.Print(FormattableString.Invariant($"HAIR_SIM_BUDGET npc={far._npc} ms={_budgetEma:F2} budget_ms={s.StrandSimBudgetMs:F2}"));
    }

    private bool InView()
    {
        if (_skel == null || _head < 0 || !GodotObject.IsInstanceValid(_skel) || !_skel.IsInsideTree()) return false;
        var cam = _owner.GetViewport()?.GetCamera3D();
        if (cam == null) return false;
        return cam.IsPositionInFrustum(_skel.GlobalTransform * _skel.GetBoneGlobalPose(_head).Origin);
    }

    private static void ReadParams(LightingQualitySettings s)
    {
        if (ReferenceEquals(s, _paramsFor)) return;
        _paramsFor = s;
        _params = new CosseratXpbdParams
        {
            Damping = (float)s.StrandSimDamping,
            GravityBias = (float)s.StrandSimGravity,
            MaxSpeed = (float)s.StrandSimMaxSpeed,
            Iterations = s.StrandSimIterations,
            BendRootAlpha = (float)s.StrandSimBendRoot,
            BendTipAlpha = (float)s.StrandSimBendTip,
            BendRelAlpha = (float)s.StrandSimBendRel,
            BendAbsScale = (float)s.StrandSimBendAbs,
            ScalpHug = (float)s.StrandSimScalpHug,
            ScalpLift = (float)s.StrandSimScalpLift,
            MaxSubsteps = s.StrandSimMaxSubsteps,
        };
    }

    internal void Update(LightingQualitySettings s, Transform3D frame)
    {
        if (_faulted || _none || _blocked) return;
        long t0 = Stopwatch.GetTimestamp();
        _workerMs = 0.0;
        try
        {
            Frame(s, frame);
        }
        catch (Exception ex)
        {
            Fault(-1, ex.GetType().Name + ": " + ex.Message);
        }
        _frameMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds + _workerMs;
    }

    private void Frame(LightingQualitySettings s, Transform3D frame)
    {
        double scale = Engine.TimeScale;
        double raw = scale > 1e-6 ? Math.Clamp(_owner.GetProcessDeltaTime() / scale, 0.0, 0.25) : 0.0;
        double dt = _owner.GetTree().Paused ? 0.0 : raw * scale;
        ReadParams(s);
        if (_surfaces == null)
        {
            if (_build == null)
            {
                if (_wanted) StartBuild(s);
                return;
            }
            if (!_build.IsCompleted || !FinishBuild()) return;
        }
        if (s.StrandSimGuides != _guidesAsked)
        {
            Free();
            return;
        }
        if (_task is { IsCompleted: true }) Harvest();
        if (_surfaces == null) return;
        if (!_wanted && _inView && _time <= 0f)
        {
            Free();
            return;
        }
        if (!_inView)
        {
            _paused += raw;
            _kinSamples = 0;
            if (_paused > PauseSeconds) Free();
            return;
        }
        _paused = 0.0;
        Vector3 head = _skel!.GlobalTransform * _skel.GetBoneGlobalPose(_head).Origin;
        Basis basis = frame.Basis.Orthonormalized();
        if (dt > 0.0)
        {
            Kinematics(head, basis, dt);
            Wind(dt);
        }
        _pending += dt;
        if (_task == null) Launch(s, frame, head, basis);
        Ramp(s, raw);
    }

    private void StartBuild(LightingQualitySettings s)
    {
        var jobs = new List<(SurfacePlan Plan, StrandGroom Fitted, StrandGroom Bake, Transform3D HeadFrame)>();
        foreach (var plan in _owner.Plans)
        {
            if (plan.Dead) continue;
            foreach (var sp in plan.Surfaces)
                if (sp.Renderer != null && sp.Fit != null && sp.BakeSurface != null && sp.Bake != null)
                    jobs.Add((sp, sp.Fit.Groom, sp.BakeSurface.Groom, sp.Bake.Header.HeadFrame));
        }
        if (jobs.Count == 0)
        {
            _none = true;
            if (Logged.Add(_npc + "|sim-none")) GD.Print($"HAIR_SIM_NOTE npc={_npc} reason=no-scalp-surface");
            return;
        }
        int guides = s.StrandSimGuides;
        _guidesAsked = guides;
        _cts ??= new CancellationTokenSource();
        var token = _cts.Token;
        _build = Task.Run(() => BuildRigs(jobs, guides, token), token);
    }

    private static Surface[] BuildRigs(List<(SurfacePlan Plan, StrandGroom Fitted, StrandGroom Bake, Transform3D HeadFrame)> jobs, int guides, CancellationToken token)
    {
        var surfaces = new Surface[jobs.Count];
        for (int i = 0; i < jobs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (plan, fitted, bake, headFrame) = jobs[i];
            var rig = StrandSimRig.Build(Source(fitted, bake), guides, token);
            var textures = new StrandSimTextures(rig.PackRestPoints(), rig.PointTextureWidth, rig.PointTextureHeight, rig.PackBind(), rig.BindTextureWidth,
                rig.BindTextureHeight, rig.GuideTextureWidth, rig.GuideTextureHeight, rig.GuideBytes, rig.LongestStrand);
            surfaces[i] = new Surface(plan, rig, headFrame, textures);
        }
        return surfaces;
    }

    private static StrandSimSource Source(StrandGroom fitted, StrandGroom bake)
    {
        if (fitted.StrandCount != bake.StrandCount || fitted.StrandPointCount != bake.StrandPointCount)
            throw new InvalidDataException($"fitted groom {fitted.StrandCount} x {fitted.StrandPointCount}, bake groom {bake.StrandCount} x {bake.StrandPointCount}");
        var guide0 = new int[fitted.StrandCount];
        for (int i = 0; i < guide0.Length; i++) guide0[i] = fitted.Strands[i].Guide0;
        return new StrandSimSource(fitted.StrandCount, fitted.StrandPointCount, fitted.StrandRest, guide0, bake.GuideCount, bake.GuidePointCount,
            bake.GuideRest, bake.SegmentStiffness);
    }

    private bool FinishBuild()
    {
        var task = _build!;
        _build = null;
        if (task.Exception?.GetBaseException() is { } ex)
        {
            Fault(-1, "rig-" + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
        if (_skel == null || !GodotObject.IsInstanceValid(_skel))
        {
            _none = true;
            return false;
        }
        _surfaces = task.Result;
        _job = new Job();
        _bones = CapsuleBones.Resolve(_skel);
        bool armMissing = _bones.LeftCollar < 0 || _bones.LeftUpper < 0 || _bones.RightCollar < 0 || _bones.RightUpper < 0;
        if (armMissing && Logged.Add(_npc + "|sim-arm-bones")) GD.Print($"HAIR_SIM_NOTE npc={_npc} reason=arm-bones-missing");
        foreach (var sf in _surfaces)
        {
            sf.Plan.Renderer!.EnableSim(sf.Textures);
            if (sf.Plan.Renderer.SimGpuFault == null) GD.Print($"HAIR_SIM_READY npc={_npc} surface={sf.Plan.Surface} guides={sf.Rig.Guides} strands={sf.Rig.Strands}");
        }
        Reset();
        return true;
    }

    private void Reset()
    {
        foreach (var sf in _surfaces!)
        {
            sf.Rig.Core.Reset();
            int slot = sf.Next;
            sf.Rig.PackIdentity(sf.Ring[slot]);
            sf.Plan.Renderer?.SetGuides(sf.Ring[slot], true);
            sf.Next = (slot + 1) % RingSize;
            sf.Written = -1;
            sf.HasCapsules = false;
        }
        _preRollLeft = PreRollSeconds;
        _pending = 0.0;
        _kinSamples = 0;
        _skelParent = _skel?.GetParent()?.GetInstanceId() ?? 0UL;
    }

    private void Kinematics(Vector3 head, Basis basis, double dt)
    {
        int tier = _puppet.GetMeta(NpcCrowdBudget.TierMeta, (int)CrowdTier.Animated).AsInt32();
        if (tier != _kinTier || tier != (int)CrowdTier.Animated) _kinSamples = 0;
        _kinTier = tier;
        if (_kinSamples == 0)
        {
            _kinX = head;
            _kinBasis = basis;
            _kinV = _kinA = _kinOmega = _kinAlpha = Vector3.Zero;
            _kinDtPrev = dt;
            _kinSamples = 1;
            return;
        }
        Vector3 v = (head - _kinX) / (float)dt;
        Basis rel = _kinBasis.Transposed() * basis;
        Quaternion q = rel.GetRotationQuaternion();
        if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        var axis = new Vector3(q.X, q.Y, q.Z);
        double sinHalf = axis.Length();
        double angle = 2.0 * Math.Atan2(sinHalf, q.W);
        Vector3 omega = sinHalf > 1e-9 ? _kinBasis * (axis * (float)(angle / sinHalf / dt)) : Vector3.Zero;
        if (_kinSamples >= 2)
        {
            double mean = 0.5 * (dt + _kinDtPrev);
            double k = 1.0 - Math.Exp(-2.0 * Math.PI * AccelHz * dt);
            Vector3 a = (v - _kinV) / (float)mean;
            Vector3 step = (a - _kinA) * (float)k;
            float maxStep = (float)(AccelSlew * dt);
            float len = (float)step.Length();
            if (len > maxStep) step *= maxStep / len;
            _kinA += step;
            Vector3 alpha = (omega - _kinOmega) / (float)mean;
            _kinAlpha += (alpha - _kinAlpha) * (float)k;
        }
        _kinSamples = Math.Min(_kinSamples + 1, 2);
        _kinV = v;
        _kinOmega = omega;
        _kinX = head;
        _kinBasis = basis;
        _kinDtPrev = dt;
    }

    private void Wind(double dt)
    {
        var env = EnvironmentController.Active;
        var surface = env?.Surface ?? SurfaceWeather.None;
        Vector3 target = Vector3.Zero;
        if (env != null && surface.HasWind && !env.IsInterior)
        {
            float ratio = (float)SurfaceWind.Ratio(WindHeightM, SurfaceWind.StandardRoughnessM, SurfaceWind.StandardHeightM);
            target = (surface.MeanAt(SurfaceWind.StandardRoughnessM) + surface.Gust10M) * ratio;
        }
        target -= _kinV;
        if (!_windHas)
        {
            _windHas = true;
            _windF = _windFrom = target;
            _windRampT = WindRampSeconds;
            _windSource = surface.Source;
        }
        if (surface.Source != _windSource)
        {
            _windFrom = WindOut();
            _windRampT = 0.0;
            _windSource = surface.Source;
        }
        _windF += (target - _windF) * (float)(1.0 - Math.Exp(-2.0 * Math.PI * WindHz * dt));
        _windRampT = Math.Min(WindRampSeconds, _windRampT + dt);
    }

    private Vector3 WindOut()
    {
        if (_windRampT >= WindRampSeconds) return _windF;
        double t = _windRampT / WindRampSeconds;
        return _windFrom.Lerp(_windF, (float)(t * t * (3.0 - 2.0 * t)));
    }

    private void Launch(LightingQualitySettings s, Transform3D frame, Vector3 head, Basis basis)
    {
        ulong parent = _skel?.GetParent()?.GetInstanceId() ?? 0UL;
        bool reset = _taskHas && (parent != _skelParent || (head - _taskX).Length() > s.StrandSimResetM || TurnDeg(_taskBasis, basis) > TurnResetDeg);
        _taskHas = true;
        _taskX = head;
        _taskBasis = basis;
        if (reset) Reset();

        var job = _job!;
        var surfaces = _surfaces!;
        job.Clear(surfaces, _params);
        bool preRoll = _preRollLeft > 0.0;
        float dt = 0f;
        if (preRoll)
        {
            float chunk = (float)Math.Min(_preRollLeft, PreRollChunk);
            _preRollLeft = Math.Max(0.0, _preRollLeft - chunk);
            job.PreRoll = chunk;
            job.Settle = _preRollLeft <= 1e-9;
            _pending = 0.0;
        }
        else
        {
            if (_pending <= 0.0) return;
            dt = (float)_pending;
            _pending = 0.0;
        }
        Vector3 wind = WindOut() * (float)s.StrandWindScale;
        foreach (var sf in surfaces)
        {
            var toWorld = frame * sf.HeadFrame;
            Basis inv = toWorld.Basis.Orthonormalized().Transposed();
            if (sf.HasCapsules) Array.Copy(sf.Cur, sf.Prev, sf.Cur.Length);
            RefreshCapsules(toWorld.AffineInverse(), sf.Rig.Capsules, sf.Cur);
            if (!sf.HasCapsules || preRoll) Array.Copy(sf.Cur, sf.Prev, sf.Cur.Length);
            sf.HasCapsules = true;
            NumVec3 g = Num(inv * new Vector3(0f, -Gravity, 0f));
            sf.Input = preRoll
                ? new CosseratStepInput(0f, g, NumVec3.Zero, NumVec3.Zero, NumVec3.Zero, NumVec3.Zero, sf.Prev, sf.Cur)
                : new CosseratStepInput(dt, g, Num(inv * _kinA), Num(inv * _kinOmega), Num(inv * _kinAlpha), Num(inv * wind), sf.Prev, sf.Cur);
        }
        var token = _cts!.Token;
        _task = Task.Run(() => RunJob(job, token), token);
    }

    private void RefreshCapsules(Transform3D toSimSpace, Capsule3[] fitted, Capsule3[] into)
    {
        Array.Copy(fitted, into, StrandSimRig.HeadCapsules);
        Transform3D skelToSim = toSimSpace * _skel!.GlobalTransform;
        int bones = _skel.GetBoneCount();
        into[3] = Arm(skelToSim, _bones.LeftCollar, _bones.LeftUpper, bones, fitted[3]);
        into[4] = Arm(skelToSim, _bones.RightCollar, _bones.RightUpper, bones, fitted[4]);
    }

    private Capsule3 Arm(Transform3D skelToSim, int collar, int upper, int bones, Capsule3 fallback)
    {
        if ((uint)collar >= (uint)bones || (uint)upper >= (uint)bones) return fallback;
        Vector3 a = skelToSim * _skel!.GetBoneGlobalPose(collar).Origin;
        Vector3 b = skelToSim * _skel.GetBoneGlobalPose(upper).Origin;
        return new Capsule3(Num(a), Num(b), ArmRadius);
    }

    private static void RunJob(Job job, CancellationToken token)
    {
        long t0 = Stopwatch.GetTimestamp();
        int cap = Math.Max(1, job.Params.MaxSubsteps);
        foreach (var sf in job.Surfaces)
        {
            token.ThrowIfCancellationRequested();
            var core = sf.Rig.Core;
            if (job.PreRoll > 0f)
            {
                float left = job.PreRoll;
                while (left > 1e-6f)
                {
                    float d = MathF.Min(left, cap * CosseratXpbdCore.SubstepDt);
                    core.Step(sf.Input with { Delta = d }, job.Params);
                    left -= d;
                }
                if (job.Settle)
                {
                    sf.Rig.CaptureSettled();
                    sf.Rig.PackIdentity(sf.Ring[sf.Next]);
                    sf.Written = sf.Next;
                }
            }
            else
            {
                var r = core.Step(sf.Input, job.Params);
                job.Saturated |= r.Saturated;
                sf.Rig.PackGuides(sf.Ring[sf.Next]);
                sf.Written = sf.Next;
            }
            if (core.HasNonFinite() && job.FaultSurface < 0) job.FaultSurface = sf.Plan.Surface;
        }
        job.Ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
    }

    private void Harvest()
    {
        var task = _task!;
        _task = null;
        var job = _job!;
        _workerMs = job.Ms;
        if (task.Exception?.GetBaseException() is { } ex)
        {
            Fault(-1, "step-" + ex.GetType().Name + ": " + ex.Message);
            return;
        }
        if (job.FaultSurface >= 0)
        {
            Fault(job.FaultSurface, "nonfinite");
            return;
        }
        foreach (var sf in _surfaces!)
        {
            if (sf.Written < 0) continue;
            sf.Plan.Renderer!.SetGuides(sf.Ring[sf.Written], job.Settle);
            sf.Next = (sf.Written + 1) % RingSize;
            sf.Written = -1;
        }
        if (job.Settle) _live = true;
        if (job.PreRoll > 0f) return;
        _satRun = job.Saturated ? _satRun + 1 : 0;
    }

    private void Ramp(LightingQualitySettings s, double raw)
    {
        foreach (var sf in _surfaces!)
            if (sf.Plan.Renderer?.SimGpuFault is { } gpu)
            {
                Fault(sf.Plan.Surface, "gpu-" + gpu);
                return;
            }
        float blend = (float)s.StrandSimBlendSeconds;
        float step = blend > 0f ? (float)raw / blend : 1f;
        bool ready = _live;
        foreach (var sf in _surfaces!) ready &= sf.Plan.Renderer is { SimReady: true };
        _time = Math.Clamp(_time + (_wanted && ready ? step : -step), 0f, 1f);
        _sat = Math.Clamp(_sat + (_satRun > SaturatedFrames ? -step : step), 0f, 1f);
        float d = (float)s.StrandSimDistance;
        float distance = Math.Clamp((d * RampEnd - _owner.RankDistance) / (d * (RampEnd - 1f)), 0f, 1f);
        float weight = Math.Min(distance, Math.Min(_time, _sat));
        foreach (var sf in _surfaces!) sf.Plan.Renderer?.SetSimWeight(weight);
    }

    private void Fault(int surface, string reason)
    {
        _faulted = true;
        if (Logged.Add(_npc + "|sim-fail"))
            GD.PrintErr($"HAIR_SIM_FAIL npc={_npc} surface={surface} reason={StrandFallback.Token(reason)}");
        Free();
    }

    internal void Free()
    {
        _cts?.Cancel();
        _cts = null;
        Observe(_task, _npc);
        Observe(_build, _npc);
        _task = null;
        _build = null;
        if (_surfaces != null)
            foreach (var sf in _surfaces)
                sf.Plan.Renderer?.DisableSim();
        _surfaces = null;
        _job = null;
        _live = false;
        _time = 0f;
        _sat = 1f;
        _satRun = 0;
        _paused = 0.0;
        _taskHas = false;
        _windHas = false;
    }

    private static void Observe(Task? task, string npc) => task?.ContinueWith(t => LogAbandoned(npc, t), CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static void LogAbandoned(string npc, Task task)
    {
        Exception? ex = task.Exception?.GetBaseException();
        string reason = ex == null ? "abandoned-unknown" : "abandoned-" + ex.GetType().Name + ": " + ex.Message;
        GD.PrintErr($"HAIR_SIM_FAIL npc={npc} surface=-1 reason={StrandFallback.Token(reason)}");
    }

    private static double TurnDeg(Basis from, Basis to)
    {
        Quaternion q = (from.Transposed() * to).GetRotationQuaternion();
        return 2.0 * Math.Acos(Math.Clamp(Math.Abs((double)q.W), 0.0, 1.0)) * (180.0 / Math.PI);
    }

    private static NumVec3 Num(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
