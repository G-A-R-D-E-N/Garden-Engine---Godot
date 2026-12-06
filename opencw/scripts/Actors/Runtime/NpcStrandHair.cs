using System.Diagnostics;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Hair.Strands.Groom;
using OpenCommonwealth.Services.Hair.Strands.Render;
using OpenCommonwealth.Services.Hair.Strands.Runtime;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth;

public partial class NpcStrandHair : Node
{
    public const string NodeName = "StrandHair";
    private const double RankInterval = 0.25;
    private const float SwitchBand = 2.0f;
    private const float GrantKeep = 0.5f;
    private const float GrantReach = 4.0f;
    private const float GrantHold = 6.0f;
    private const double FovDamp = 2.0;
    private const double UploadTimeoutMs = 5000.0;
    private const double PrefetchWaitSeconds = 4.0;
    public static bool Disabled;
    private static readonly List<NpcStrandHair> Live = new();
    private static readonly HashSet<string> Logged = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Prefetch> Prefetches = new(StringComparer.Ordinal);
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static bool _hooked;
    private static double _rankAt = double.NegativeInfinity;
    private static int _budget;
    private static readonly Dictionary<Stage, Action<NpcStrandHair, LightingQualitySettings>> Steps = CreateSteps();

    private enum Stage { Idle, Reading, Prepare, Fitting, Building, Uploading, Ready, Done }

    private sealed class Prefetch
    {
        public int Users;
        public bool Settled;
        public Resource? Resource;
    }

    private sealed record MeshSkin(MeshInstance3D Mesh, Transform3D[]? Mats, Transform3D MeshXf, Transform3D SkelXf);

    private sealed record SurfacePlan(int Surface, StrandBakeRow Row, ShaderMaterial Material)
    {
        public Mesh? BaseMesh;
        public HairBake? Bake;
        public HairBakeSurface? BakeSurface;
        public bool Cap;
        public StrandFitOutput? Fit;
        public StrandPack? Pack;
        public StrandRibbonRenderer? Renderer;
        public string? Shell;

        public void FreeRenderer()
        {
            Renderer?.Free();
            Renderer = null;
        }
    }

    private sealed record MeshPlan(MeshInstance3D Mesh, List<SurfacePlan> Surfaces)
    {
        public string Name = Mesh.Name.ToString();
        public bool CardVisible = Mesh.Visible;
        public bool Dead;
        public bool Hidden;
    }

    private readonly Dictionary<MeshInstance3D, MeshSkin> _skins = new();
    private readonly List<MeshPlan> _plans = new();
    private readonly Dictionary<string, StrandBakeLease> _leases = new(StringComparer.Ordinal);
    private readonly List<string> _prefetch = new();
    private Node3D? _puppet;
    private Skeleton3D? _skel;
    private int _head = -1;
    private Transform3D _p0Inverse = Transform3D.Identity;
    private Transform3D _skelLocalInverse = Transform3D.Identity;
    private string _npc = "-";
    private Stage _stage;
    private double _readingAt;
    private CancellationTokenSource? _cts;
    private Task<(StrandFitResult[] Fits, StrandPack?[] Packs)>? _fit;
    private bool _granted;
    private bool _exited = true;
    private bool _switched;
    private bool _matchLogged;
    private bool _noteLogged;
    private bool _capNoteLogged;
    private float _distance = float.MaxValue;
    private float _rawDistance = float.MaxValue;
    private float _rankDistance = float.MaxValue;
    private float _fov = 45f;
    private float _rankFov = float.NaN;
    private double _measuredAt;
    private double _readMs, _fitMs, _uploadStart, _uploadMs;

    private double StageSeconds => Clock.Elapsed.TotalSeconds - _readingAt;

    public static void Attach(Node3D puppet)
    {
        try
        {
            if (Disabled || puppet.GetNodeOrNull(NodeName) != null) return;
            if (DisplayServer.GetName() == "headless") return;
            if (RenderingServer.GetRenderingDevice() == null)
            {
                if (LightingQuality.Settings.StrandHair && Logged.Add("device"))
                    GD.Print($"HAIR_STRAND_FALLBACK npc={NpcKey(puppet)} mesh=- surface=-1 reason={StrandFallback.NoRenderingDevice}");
                return;
            }
            if (LightingQuality.Settings.StrandHair)
            {
                _ = StrandBakeCache.Catalog;
                StrandStyleGroups.Warm();
            }
            var node = new NpcStrandHair { Name = NodeName };
            node.Capture(puppet);
            puppet.AddChild(node);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"HAIR_STRAND_FAIL npc={NpcKey(puppet)} stage=attach error={StrandFallback.Token(ex.GetType().Name + ": " + ex.Message)}");
        }
    }

    private static Dictionary<Stage, Action<NpcStrandHair, LightingQualitySettings>> CreateSteps()
    {
        Action<NpcStrandHair, LightingQualitySettings> update = (h, s) => h.Update(s);
        return new Dictionary<Stage, Action<NpcStrandHair, LightingQualitySettings>>
        {
            [Stage.Idle] = (h, _) => { if (_budget-- > 0) h.Begin(); },
            [Stage.Reading] = (h, _) => h.StepReading(),
            [Stage.Prepare] = (h, _) => { if (_budget-- > 0) h.StartFit(); },
            [Stage.Fitting] = (h, _) => { if (h._fit is { IsCompleted: true }) h.ApplyFit(); },
            [Stage.Building] = (h, s) =>
            {
                if (_budget-- <= 0) return;
                h.Build(s);
                h.Update(s);
            },
            [Stage.Uploading] = update,
            [Stage.Ready] = update,
        };
    }

    private static string NpcKey(Node puppet) => StrandFallback.Token(
        puppet.GetMeta(NpcPuppetMeta.ResolvedMeta, puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta, puppet.Name.ToString())).AsString());

    private void Capture(Node3D puppet)
    {
        _puppet = puppet;
        _npc = NpcKey(puppet);
        _skel = puppet.FindChildren("*", nameof(Skeleton3D), true, false).Prepend(puppet).OfType<Skeleton3D>().FirstOrDefault();
        _head = _skel?.FindBone("Head") ?? -1;
        if (_skel != null && _head >= 0)
        {
            _p0Inverse = _skel.GetBoneGlobalPose(_head).AffineInverse();
            _skelLocalInverse = _skel.Transform.AffineInverse();
        }
        foreach (var mi in CardUvFit.Meshes(puppet))
        {
            if (!StrandBakeMatch.IsHair(mi) && !CardUvFit.IsHeadSkin(mi)) continue;
            var skel = mi.GetParent() as Skeleton3D;
            _skins[mi] = new MeshSkin(mi, CardUvFit.BuildSkinMatrices(skel, mi.Skin), mi.Transform, skel?.Transform ?? Transform3D.Identity);
        }
    }

    public override void _EnterTree()
    {
        _exited = false;
        if (!Live.Contains(this)) Live.Add(this);
        if (_hooked) return;
        RenderingServer.FramePreDraw += OnFramePreDraw;
        _hooked = true;
    }

    public override void _ExitTree()
    {
        _exited = true;
        try
        {
            ShowCards(_plans);
            FreeRenderers();
            if (_stage is Stage.Uploading or Stage.Ready) _stage = Stage.Prepare;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"HAIR_STRAND_FAIL npc={_npc} stage=exit error={StrandFallback.Token(ex.GetType().Name + ": " + ex.Message)}");
        }
        Live.Remove(this);
        if (Live.Count == 0 && _hooked)
        {
            RenderingServer.FramePreDraw -= OnFramePreDraw;
            _hooked = false;
        }
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        _cts?.Cancel();
        FreeRenderers();
        ReleaseLeases();
    }

    private static void OnFramePreDraw()
    {
        try
        {
            var s = LightingQuality.Settings;
            bool on = s.StrandHair && s.StrandMaxNpcs > 0;
            double now = Clock.Elapsed.TotalSeconds;
            bool rank = now - _rankAt >= RankInterval;
            if (rank)
            {
                _rankAt = now;
                Live.RemoveAll(n => !IsInstanceValid(n) || n._puppet == null || !IsInstanceValid(n._puppet));
            }
            if (on) MeasureLive();
            if (rank) Rank(on, s);
            StrandBakeCache.Tick((long)s.StrandCacheMb * 1024L * 1024L);
            _budget = 1;
            if (!on && Live.All(n => n._stage == Stage.Idle)) return;
            foreach (var n in Live.ToArray()) n.Step(on, s);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"HAIR_STRAND_FAIL npc=- stage=frame error={StrandFallback.Token(ex.GetType().Name + ": " + ex.Message)}");
        }
    }

    private static void MeasureLive()
    {
        foreach (var n in Live)
            if (IsInstanceValid(n)) n.Measure();
    }

    private static void Rank(bool on, LightingQualitySettings s)
    {
        float card = (float)s.StrandCardDistance;
        var ranked = on
            ? Live.Where(n => n._head >= 0 && !n._exited && n._stage != Stage.Done && n._puppet!.IsVisibleInTree()
                    && n._rankDistance < card + (n._granted ? GrantHold : GrantReach))
                .OrderBy(n => n._rankDistance - (n._granted ? GrantKeep : 0f)).ThenBy(n => n.GetInstanceId()).Take(s.StrandMaxNpcs).ToHashSet()
            : new HashSet<NpcStrandHair>();
        foreach (var n in Live) n._granted = ranked.Contains(n);
    }

    private void Measure()
    {
        _rawDistance = _distance = _rankDistance = float.MaxValue;
        if (_skel == null || _head < 0 || _exited || !IsInstanceValid(_skel) || !_skel.IsInsideTree()) return;
        var cam = GetViewport()?.GetCamera3D();
        if (cam == null) return;
        var head = _skel.GlobalTransform * _skel.GetBoneGlobalPose(_head).Origin;
        double now = Clock.Elapsed.TotalSeconds;
        _fov = (float)cam.Fov;
        _rankFov = float.IsNaN(_rankFov) ? _fov : _rankFov + (_fov - _rankFov) * (float)(1.0 - Math.Exp(-Math.Max(0.0, now - _measuredAt) / FovDamp));
        _measuredAt = now;
        _rawDistance = (float)cam.GlobalPosition.DistanceTo(head);
        _distance = StrandLodMath.ScaledDistance(_rawDistance, _fov);
        _rankDistance = StrandLodMath.ScaledDistance(_rawDistance, _rankFov);
    }

    private void Step(bool on, LightingQualitySettings s)
    {
        if (_exited || _puppet == null) return;
        try
        {
            if (!on)
            {
                if (_stage != Stage.Idle) Drop(Stage.Idle);
                return;
            }
            if (!_granted)
            {
                if (_stage != Stage.Idle && _stage != Stage.Done) Drop(Stage.Idle);
                return;
            }
            if (Steps.TryGetValue(_stage, out var step)) step(this, s);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"HAIR_STRAND_FAIL npc={_npc} stage={_stage} error={StrandFallback.Token(ex.GetType().Name + ": " + ex.Message)}");
            Drop(Stage.Done);
        }
    }

    private void StepReading()
    {
        if (!_leases.Values.All(l => l.Done)) return;
        if (Prefetched())
        {
            ResolveReads();
            return;
        }
        if (StageSeconds < PrefetchWaitSeconds) return;
        if (Logged.Add(_npc + "|prefetch-wait"))
            GD.Print(FormattableString.Invariant($"HAIR_STRAND_NOTE npc={_npc} fit=prefetch-wait pending={_prefetch.Count(p => !Prefetches[p].Settled)} stage_s={StageSeconds:F1}"));
        ResolveReads();
    }

    private void Begin()
    {
        var cat = StrandBakeCache.Catalog;
        if (Logged.Add("catalog")) GD.Print($"HAIR_STRAND_CACHE {cat.Summary}");
        string? fault = _skel == null || _head < 0 ? StrandFallback.NoHeadBone : cat.Fault;
        if (fault != null)
        {
            Fallback("-", -1, fault);
            _stage = Stage.Done;
            return;
        }
        int ok = 0;
        var byReason = new SortedDictionary<string, int>(StringComparer.Ordinal);
        _plans.Clear();
        foreach (var m in StrandBakeMatch.MatchRig(_puppet!, cat.Index))
        {
            string name = m.Mesh.Name.ToString();
            if (name.Contains("hairline", StringComparison.OrdinalIgnoreCase)) continue;
            if (!_skins.ContainsKey(m.Mesh)) continue;
            var (reason, surface) = MeshReason(m, cat);
            if (reason == null)
            {
                ok++;
                if (Plan(m) is { } plan) _plans.Add(plan);
                continue;
            }
            byReason[reason] = byReason.GetValueOrDefault(reason) + 1;
            Fallback(name, surface, reason);
        }
        if (!_matchLogged)
        {
            _matchLogged = true;
            string by = byReason.Count == 0 ? "-" : string.Join(",", byReason.Select(kv => $"{kv.Key}:{kv.Value}"));
            GD.Print($"HAIR_STRAND_MATCH npc={_npc} ok={ok} miss={byReason.Values.Sum()} by_reason={by}");
        }
        if (!Advance(Stage.Idle)) return;
        foreach (var sp in _plans.SelectMany(p => p.Surfaces))
        {
            if (!_leases.ContainsKey(sp.Row.File)) _leases[sp.Row.File] = StrandBakeCache.Request(cat.FilePath(sp.Row), sp.Row);
            foreach (var f in StrandStyleGroups.PendingParts(sp.Row)) Want(f);
            bool female = sp.Row.Gender == "f", child = StrandStyleGroups.IsChild(sp.Row.Style);
            if (!StrandHeadSkin.Known(female, child))
                foreach (var f in CardUvStyleReference.Files(female, child)) Want(f);
        }
        _readingAt = Clock.Elapsed.TotalSeconds;
        _stage = Stage.Reading;
    }

    private static (string? Reason, int Surface) MeshReason(StrandMeshMatch m, StrandBakeCatalog cat)
    {
        if (m.Matched) return (null, -1);
        foreach (var sm in m.Surfaces)
        {
            if (sm.Matched) continue;
            string reason = sm.Reason;
            if (reason is StrandBakeMatch.NoRow or StrandBakeMatch.Crc or StrandBakeMatch.GenderMismatch
                && cat.DroppedReason(sm.Key, m.Female, m.Mesh.Name.ToString(), StrandBakeMatch.SurfaceTexture(m.Mesh, sm.Surface)) is { } dropped)
                reason = dropped;
            return (reason, sm.Surface);
        }
        return (m.Surfaces.Length == 0 ? StrandFallback.NoRow : StrandFallback.Ambiguous, m.Surfaces.Length == 0 ? -1 : 0);
    }

    private MeshPlan? Plan(StrandMeshMatch m)
    {
        var surfaces = new List<SurfacePlan>();
        foreach (var sm in m.Surfaces)
        {
            if (m.Mesh.GetActiveMaterial(sm.Surface) is not ShaderMaterial material)
            {
                Fallback(m.Mesh.Name.ToString(), sm.Surface, StrandFallback.NoShaderMaterial);
                return null;
            }
            surfaces.Add(new SurfacePlan(sm.Surface, sm.Choice!, material));
        }
        return new MeshPlan(m.Mesh, surfaces);
    }

    private void Want(string path)
    {
        if (_prefetch.Contains(path)) return;
        if (!Prefetches.TryGetValue(path, out var p))
        {
            if (ResourceLoader.LoadThreadedRequest(path) != Error.Ok) return;
            Prefetches[path] = p = new Prefetch();
        }
        p.Users++;
        _prefetch.Add(path);
    }

    private bool Prefetched()
    {
        bool all = true;
        foreach (var path in _prefetch)
        {
            var p = Prefetches[path];
            if (p.Settled) continue;
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                all = false;
                continue;
            }
            p.Settled = true;
            if (status is ResourceLoader.ThreadLoadStatus.Loaded or ResourceLoader.ThreadLoadStatus.Failed) p.Resource = ResourceLoader.LoadThreadedGet(path);
        }
        return all;
    }

    private void ReleasePrefetch()
    {
        foreach (var path in _prefetch)
        {
            if (!Prefetches.TryGetValue(path, out var p)) continue;
            p.Users = Math.Max(0, p.Users - 1);
            if (p.Users == 0 && p.Settled) Prefetches.Remove(path);
        }
        _prefetch.Clear();
    }

    private void ResolveReads()
    {
        _readMs = 0.0;
        foreach (var plan in _plans)
            foreach (var sp in plan.Surfaces)
            {
                if (plan.Dead) break;
                var load = _leases[sp.Row.File].Result!;
                _readMs = Math.Max(_readMs, load.ReadMs);
                if (load.Bake == null)
                {
                    Kill(plan, sp.Surface, load.Fault ?? StrandFallback.ReadFailed);
                    break;
                }
                sp.Bake = load.Bake;
                sp.BakeSurface = load.Bake.Surfaces.FirstOrDefault(x => x.MeshName == sp.Row.Mesh && x.SurfaceIndex == sp.Row.Surface);
                if (sp.BakeSurface == null) Kill(plan, sp.Surface, StrandFallback.StaleVersion);
            }
        Advance(Stage.Prepare);
    }

    private void StartFit()
    {
        foreach (var plan in _plans.Where(p => !p.Dead && !IsInstanceValid(p.Mesh)).ToList()) Retire(plan);
        foreach (var plan in _plans.Where(p => !p.Dead))
            foreach (var sp in plan.Surfaces)
            {
                if (StrandStyleGroups.BaseMesh(sp.Row) is { } baseMesh && sp.Row.Surface < baseMesh.GetSurfaceCount())
                {
                    sp.BaseMesh = baseMesh;
                    continue;
                }
                Kill(plan, sp.Surface, StrandFallback.NoBaseMesh);
                break;
            }
        if (!Advance(Stage.Prepare)) return;
        var rigHeads = _skins.Values.Where(x => IsInstanceValid(x.Mesh) && CardUvFit.IsHeadSkin(x.Mesh)).Select(skin =>
        {
            var mesh = skin.Mesh.Mesh!;
            var pos = Enumerable.Range(0, mesh.GetSurfaceCount()).Select(s => Skinned(skin, s)).ToArray();
            return new StrandRigHead(skin.Mesh.Name.ToString(), pos.Select(p => p.Length).ToArray(), pos,
                pos.Select((_, s) => StrandBakeCache.Card(mesh, s).Indices).ToArray());
        }).ToList();
        var jobs = new List<StrandFitSurface>();
        var capped = new HashSet<string>(StringComparer.Ordinal);
        var root = GetTree().Root;
        foreach (var plan in _plans.Where(p => !p.Dead))
            foreach (var sp in plan.Surfaces)
            {
                var h = sp.Bake!.Header;
                bool child = StrandStyleGroups.IsChild(sp.Row.Style);
                var head = StrandHeadSkin.Get(root, h.Female, child, h.HeadFrame.Origin.Y);
                var (raw, indices) = StrandBakeCache.Card(sp.BaseMesh!, sp.Row.Surface);
                sp.Cap = sp.Bake.Cap != null && capped.Add(sp.Row.File);
                jobs.Add(new StrandFitSurface(sp.BakeSurface!, h.HeadFrame, raw, indices,
                    Skinned(_skins[plan.Mesh], sp.Surface), head, sp.Cap ? sp.Bake.Cap : null));
            }
        Prefetched();
        ReleasePrefetch();
        double snapFade = new CardUvStrandOptions().SnapFade;
        double shellReach = StrandRibbonRenderer.ShellReach(LightingQuality.Settings);
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _fit = Task.Run(() => FitAndPack(jobs, rigHeads, snapFade, shellReach, token), token);
        _stage = Stage.Fitting;
    }

    private static (StrandFitResult[] Fits, StrandPack?[] Packs) FitAndPack(List<StrandFitSurface> jobs, List<StrandRigHead> rigHeads, double snapFade, double shellReach, CancellationToken token)
    {
        var fits = StrandBakeFit.Run(jobs, rigHeads, snapFade, shellReach, token);
        var packs = new StrandPack?[fits.Length];
        for (int i = 0; i < fits.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (fits[i].Output is not { } output) continue;
            try { packs[i] = StrandRibbonRenderer.Prepare(output.Groom, fits[i].Surface.Bake.PointAttributes); }
            catch (ArgumentException ex)
            {
                fits[i] = fits[i] with { Output = null, Fault = StrandFallback.With(StrandFallback.FitFailed, ex.Message) };
            }
        }
        return (fits, packs);
    }

    private static Vector3[] Skinned(MeshSkin skin, int surface)
    {
        var arrays = skin.Mesh.Mesh!.SurfaceGetArrays(surface);
        var raw = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array() ?? Array.Empty<Vector3>();
        return skin.Mats != null
            ? CardUvFit.SkinVertices(raw, arrays, skin.Mats, skin.MeshXf).Select(v => skin.SkelXf * v).ToArray()
            : raw.Select(v => skin.MeshXf * v).ToArray();
    }

    private void ApplyFit()
    {
        var task = _fit!;
        _fit = null;
        if (!task.IsCompletedSuccessfully)
        {
            string why = task.IsCanceled ? "cancelled" : task.Exception?.GetBaseException().Message ?? "unknown";
            foreach (var plan in _plans.Where(p => !p.Dead)) Kill(plan, plan.Surfaces[0].Surface, StrandFallback.With(StrandFallback.FitFailed, why));
            ReleaseLeases();
            _stage = Stage.Done;
            return;
        }
        var (results, packs) = task.Result;
        int at = 0;
        foreach (var plan in _plans.Where(p => !p.Dead))
            foreach (var sp in plan.Surfaces)
            {
                var (r, pack) = (results[at], packs[at++]);
                if (plan.Dead) continue;
                if (r.Output == null) Kill(plan, sp.Surface, r.Fault ?? StrandFallback.FitFailed);
                else (sp.Fit, sp.Pack) = (r.Output, pack);
            }
        _fitMs = 0.0;
        foreach (var style in _plans.Where(p => !p.Dead).SelectMany(p => p.Surfaces).GroupBy(sp => sp.Row.Style, StringComparer.Ordinal))
        {
            var fits = style.Select(sp => sp.Fit!).ToList();
            long strands = fits.Sum(f => (long)f.Groom.StrandCount);
            long bound = fits.Sum(f => (long)f.RootsBound);
            double ms = fits.Sum(f => f.FitMs);
            _fitMs += ms;
            GD.Print(FormattableString.Invariant($"HAIR_STRAND_FIT npc={_npc} style={style.Key} strands={strands} root_skin_bound={(strands == 0 ? 0.0 : (double)bound / strands):F3} card_delta_max_mm={fits.Max(f => f.CardDeltaMaxMm):F2} fit_ms={ms:F1}"));
            if (!_noteLogged && fits.Any(f => f.CardOnly))
            {
                _noteLogged = true;
                GD.Print($"HAIR_STRAND_NOTE npc={_npc} fit=card-only");
            }
            if (!_capNoteLogged && fits.Any(f => f.CapVertices != null && !f.CapOnSkin))
            {
                _capNoteLogged = true;
                GD.Print($"HAIR_STRAND_NOTE npc={_npc} fit=cap-root-shift");
            }
        }
        Advance(Stage.Building);
    }

    private void Build(LightingQualitySettings s)
    {
        var scenario = _puppet!.GetWorld3D().Scenario;
        float minPx = (float)s.StrandMinPx;
        foreach (var plan in _plans.Where(p => !p.Dead))
            foreach (var sp in plan.Surfaces)
            {
                if (plan.Dead) break;
                BuildSurface(plan, sp, scenario, minPx, s);
            }
        _uploadStart = Clock.Elapsed.TotalMilliseconds;
        Advance(Stage.Uploading);
    }

    private void BuildSurface(MeshPlan plan, SurfacePlan sp, Rid scenario, float minPx, LightingQualitySettings s)
    {
        ArrayMesh? cap = null;
        try
        {
            var fit = sp.Fit!;
            if (sp.Cap && fit.CapVertices is { Length: >= 3 } cv)
                cap = ScalpRootCap.ToMesh(new List<Vector3>(cv), new List<Vector3>(fit.CapNormals!), new List<Vector2>(fit.CapUv!));
            var mean = HairTint.StrandMean(sp.Material, sp.BakeSurface!.MeanColor, out string? meanFault);
            if (meanFault != null) GD.Print($"HAIR_STRAND_NOTE npc={_npc} fibre-mean=bake reason={meanFault}");
            var r = new StrandRibbonRenderer();
            sp.Renderer = r;
            r.LoadCardUv(scenario, fit.Groom, sp.Material, sp.Pack!, minPx, cap, HairTint.CapRoot(mean));
            r.SetFibreMean(mean);
            sp.Pack = null;
            sp.Shell = s.HairShell && fit is { Shell: { } shell, ShellGap: { } gap } && IsInstanceValid(plan.Mesh) && plan.Mesh.Mesh is { } cardMesh
                ? r.SetShell(scenario, cardMesh, sp.Surface, shell, gap, mean, s) : null;
            if (fit.Shell != null) sp.Fit = fit with { Shell = null };
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            Kill(plan, sp.Surface, StrandFallback.With(StrandFallback.FitFailed, ex.Message));
            cap?.Dispose();
        }
    }

    private void Update(LightingQualitySettings s)
    {
        if (_skel == null || !IsInstanceValid(_skel)) return;
        float card = (float)s.StrandCardDistance;
        if (!_switched && _distance > card + SwitchBand) _switched = true;
        else if (_switched && _distance < card - SwitchBand) _switched = false;
        bool visible = _puppet!.IsVisibleInTree() && _granted && !_switched;
        bool shadows = _puppet.GetMeta(ActorLighting.ShadowedMeta, false).AsBool() && _distance < s.StrandShadowDistance;
        var lod = StrandLodMath.Evaluate(_rawDistance, _fov);
        var frame = _skel.GlobalTransform * _skel.GetBoneGlobalPose(_head) * _p0Inverse * _skelLocalInverse;
        double waited = Clock.Elapsed.TotalMilliseconds - _uploadStart;
        bool allReady = true;
        foreach (var plan in _plans.Where(p => !p.Dead))
        {
            if (!IsInstanceValid(plan.Mesh))
            {
                Retire(plan);
                continue;
            }
            bool ready = true;
            uint layers = plan.Mesh.Layers;
            foreach (var sp in plan.Surfaces)
            {
                var r = sp.Renderer;
                if (r == null) continue;
                r.UpdateTransform(frame * sp.Bake!.Header.HeadFrame);
                r.SetVisible(visible);
                r.SetShadows(shadows);
                r.SetLayerMask(layers);
                r.SetBand(lod.ThinFraction, lod.WidthScale);
                r.SetFibre(s);
                ready &= r.GpuReady;
            }
            if (!ready && _stage == Stage.Uploading)
            {
                var bad = plan.Surfaces.FirstOrDefault(sp => sp.Renderer?.UploadFault != null);
                if (bad != null || waited > UploadTimeoutMs)
                {
                    var at = bad ?? plan.Surfaces.FirstOrDefault(sp => sp.Renderer is { GpuReady: false }) ?? plan.Surfaces[0];
                    Kill(plan, at.Surface, StrandFallback.With(StrandFallback.FitFailed, "upload-" + (bad?.Renderer?.UploadFault ?? "timeout")));
                    continue;
                }
            }
            allReady &= ready;
            bool hide = ready && visible;
            if (hide != plan.Hidden)
            {
                plan.Hidden = hide;
                plan.Mesh.Visible = hide ? false : plan.CardVisible;
            }
        }
        if (!Advance(_stage)) return;
        if (_stage != Stage.Uploading || !allReady) return;
        _uploadMs = Clock.Elapsed.TotalMilliseconds - _uploadStart;
        _stage = Stage.Ready;
        var live = _plans.Where(p => !p.Dead).SelectMany(p => p.Surfaces).Where(sp => sp.Fit != null).ToList();
        long strands = live.Sum(sp => (long)sp.Fit!.Groom.StrandCount);
        double bytes = live.Sum(sp => (double)sp.Fit!.Groom.StrandCount * (sp.Fit.Groom.StrandPointCount * (2 * 16 + 32) + 16));
        string styles = string.Join(",", live.Select(sp => sp.Row.Style).Distinct(StringComparer.Ordinal));
        GD.Print(FormattableString.Invariant($"HAIR_STRAND_READY npc={_npc} style={styles} surfaces={live.Count} strands={strands} read_ms={_readMs:F1} fit_ms={_fitMs:F1} upload_ms={_uploadMs:F1} mb={bytes / (1024.0 * 1024.0):F1}"));
        float reach = (float)StrandRibbonRenderer.ShellReach(s);
        int nearSkin = live.Sum(sp => sp.Fit!.ShellGap?.Count(g => g < reach) ?? 0);
        string skipped = string.Join(",", live.Where(sp => sp.Shell is { } why && why != "ok").Select(sp => $"{sp.Row.Mesh}:{sp.Surface}:{sp.Shell}").DefaultIfEmpty("none"));
        GD.Print(FormattableString.Invariant($"HAIR_STRAND_SHELL npc={_npc} setting={(s.HairShell ? "on" : "off")} shells={live.Count(sp => sp.Shell == "ok")} surfaces={live.Count} tris={live.Sum(sp => sp.Renderer?.ShellTriangles ?? 0)} alpha_cut={s.HairShellAlphaCut:F2} depth_mm={s.HairShellDepthMm:F2} skin_gap={s.HairShellSkinGap:F2} darken={s.HairShellDarken:F2} near_skin={nearSkin} skipped={skipped} transmit={s.HairShellTransmit:F2} fibre={s.HairShellFibre:F2}"));
    }

    private static void Deactivate(MeshPlan plan)
    {
        plan.Dead = true;
        foreach (var sp in plan.Surfaces)
        {
            sp.FreeRenderer();
            sp.Pack = null;
        }
        ShowCards(new[] { plan });
    }

    private void Kill(MeshPlan plan, int surface, string reason)
    {
        Deactivate(plan);
        Fallback(plan.Name, surface, reason);
    }

    private void Retire(MeshPlan plan)
    {
        Deactivate(plan);
        _skins.Remove(plan.Mesh);
        if (Logged.Add(_npc + "|mesh-freed")) GD.Print($"HAIR_STRAND_NOTE npc={_npc} mesh={StrandFallback.Token(plan.Name)} fit=mesh-freed");
    }

    private void Fallback(string mesh, int surface, string reason)
    {
        if (!Logged.Add(_npc + "|" + reason)) return;
        GD.Print($"HAIR_STRAND_FALLBACK npc={_npc} mesh={StrandFallback.Token(mesh)} surface={surface} reason={reason}");
    }

    private static void ShowCards(IEnumerable<MeshPlan> plans)
    {
        foreach (var plan in plans.Where(p => p.Hidden))
        {
            plan.Hidden = false;
            if (IsInstanceValid(plan.Mesh)) plan.Mesh.Visible = plan.CardVisible;
        }
    }

    private void FreeRenderers()
    {
        foreach (var sp in _plans.SelectMany(p => p.Surfaces)) sp.FreeRenderer();
    }

    private void ReleaseLeases()
    {
        foreach (var lease in _leases.Values) StrandBakeCache.Release(lease);
        _leases.Clear();
        ReleasePrefetch();
    }

    private bool Advance(Stage next)
    {
        bool live = _plans.Any(p => !p.Dead);
        _stage = live ? next : Stage.Done;
        if (!live) ReleaseLeases();
        return live;
    }

    private void Drop(Stage next)
    {
        _cts?.Cancel();
        _fit = null;
        ShowCards(_plans);
        FreeRenderers();
        ReleaseLeases();
        _plans.Clear();
        _switched = false;
        _stage = next;
    }
}
