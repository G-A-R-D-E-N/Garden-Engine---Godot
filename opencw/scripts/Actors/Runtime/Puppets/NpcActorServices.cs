using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class NpcCrowdBudget : Node
{
    public const string NodeName = "NpcCrowdBudget";
    public const string HideDistanceSetting = "garden/npc/crowd_hide_distance";
    public const string MaxAnimatedSetting = "garden/npc/crowd_max_animated";
    public const string ShadowDistanceSetting = "garden/npc/crowd_shadow_distance";
    public const double DefaultHideDistance = 150.0;
    public const int DefaultMaxAnimated = 32;
    public const double DefaultShadowDistance = 70.0;
    public const double Interval = 0.25;
    public const string TierMeta = "fo4_crowd_tier";
    private static readonly StringName TierMetaName = new(TierMeta);

    private Node3D? _puppets;
    private ulong _registeredPuppetsId;
    private bool _inTree;
    private Vector3? _focusOverride;
    private double _elapsed = Interval;
    private readonly ConditionalWeakTable<Node, Rig> _rigs = new();
    private readonly List<Node3D> _evalNodes = [];
    private readonly List<(double Distance, bool Enabled, bool Alive)> _evalInfo = [];

    private static SceneTree? _hookedTree;
    private static NpcCrowdBudget? _globalDriver;
    private static readonly HashSet<NpcCrowdBudget> ActiveBudgets = [];
    private static readonly Dictionary<ulong, NpcCrowdBudget> ByPuppetsId = [];
    private static readonly Dictionary<ulong, CrowdTier> CachedTiers = [];
    private static readonly List<NpcCrowdBudget> GlobalOwners = [];
    private static readonly List<Node3D> GlobalNodes = [];
    private static readonly List<(double Distance, bool Enabled, bool Alive)> GlobalInfo = [];
    private static ulong _lastGlobalFrame = ulong.MaxValue;
    private static double _globalElapsed = Interval;

    public Node3D? Puppets
    {
        get => _puppets;
        set
        {
            if (ReferenceEquals(_puppets, value)) return;
            UnregisterPuppetsId();
            _puppets = value;
            if (_inTree) RegisterPuppetsId();
        }
    }

    public Vector3? FocusOverride
    {
        get => _focusOverride;
        set
        {
            if (_focusOverride == value) return;
            _focusOverride = value;
            if (_inTree) SyncDriverProcessMode();
        }
    }

    internal int RigScans { get; private set; }

    public override void _Process(double delta)
    {
        if (FocusOverride == null)
        {
            StepGlobal(delta);
            return;
        }
        _elapsed += delta;
        if (_elapsed < Interval) return;
        _elapsed = 0;
        Evaluate();
    }

    public static readonly int[] TierDivisor =
    [
        NpcCrowdBudgetRules.DivisorForTier(NpcCrowdTier.Animated),
        NpcCrowdBudgetRules.DivisorForTier(NpcCrowdTier.Frozen),
        NpcCrowdBudgetRules.DivisorForTier(NpcCrowdTier.Hidden),
    ];

    public static CrowdTier TierOf(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return CrowdTier.Animated;
        if (CachedTiers.TryGetValue(puppet.GetInstanceId(), out var cached)) return cached;
        using var meta = puppet.GetMeta(TierMetaName, (int)CrowdTier.Animated);
        return (CrowdTier)meta.AsInt32();
    }

    internal static CrowdTier TierOfId(ulong id, Node puppet)
    {
        if (id != 0 && CachedTiers.TryGetValue(id, out var cached)) return cached;
        return TierOf(puppet);
    }

    public static int DivisorOf(Node? puppet) => puppet == null ? NpcCrowdBudgetRules.AnimatedDivisor : NpcCrowdBudgetRules.DivisorForTier(ToRuleTier(TierOf(puppet)));

    public static double ScaledInterval(Node? puppet, double interval) => interval * DivisorOf(puppet);

    public static bool ShouldBeginTurn(CrowdTier tier) => NpcCrowdBudgetRules.ShouldBeginTurn(ToRuleTier(tier));

    public static bool IsActive(Node? puppet) =>
        puppet != null && GodotObject.IsInstanceValid(puppet)
        && TierOf(puppet) != CrowdTier.Hidden
        && puppet is not Node3D { Visible: false }
        && NpcPuppetMeta.IsEnabled(puppet) && NpcPuppetMeta.IsAlive(puppet)
        && ActorCombat.Of(puppet)?.State.IsDead != true
        && !ScriptRuntimeAccess.AiDisabled(puppet);

    internal static bool IsActive(Node? puppet, ActorCombat? combat) =>
        puppet != null && GodotObject.IsInstanceValid(puppet)
        && TierOf(puppet) != CrowdTier.Hidden
        && puppet is not Node3D { Visible: false }
        && combat?.State.IsDead != true
        && NpcPuppetMeta.IsEnabled(puppet) && NpcPuppetMeta.IsAlive(puppet)
        && !ScriptRuntimeAccess.AiDisabled(puppet);

    public static CrowdTier[] Assign(IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets, double hideDistance, int maxAnimated)
    {
        NpcCrowdTier[] raw = NpcCrowdBudgetRules.AssignTiers(puppets, hideDistance, maxAnimated);
        var tiers = new CrowdTier[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            tiers[i] = FromRuleTier(raw[i]);
        return tiers;
    }

    public static bool[] Shadowed(IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets, IReadOnlyList<CrowdTier> tiers, double shadowDistance = double.PositiveInfinity)
    {
        var raw = new NpcCrowdTier[tiers.Count];
        for (int i = 0; i < tiers.Count; i++)
            raw[i] = ToRuleTier(tiers[i]);
        return NpcCrowdBudgetRules.ComputeShadowed(puppets, raw, shadowDistance);
    }

    private static NpcCrowdTier ToRuleTier(CrowdTier tier)
    {
        if (tier == CrowdTier.Frozen) return NpcCrowdTier.Frozen;
        if (tier == CrowdTier.Hidden) return NpcCrowdTier.Hidden;
        return NpcCrowdTier.Animated;
    }

    private static CrowdTier FromRuleTier(NpcCrowdTier tier)
    {
        if (tier == NpcCrowdTier.Frozen) return CrowdTier.Frozen;
        if (tier == NpcCrowdTier.Hidden) return CrowdTier.Hidden;
        return CrowdTier.Animated;
    }

    public override void _Ready()
    {
        base._Ready();
        SyncDriverProcessMode();
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _inTree = true;
        ActiveBudgets.Add(this);
        if (_focusOverride == null) _globalElapsed = Interval;
        RegisterPuppetsId();
        EnsureTreeHook(GetTree());
        SyncDriverProcessMode();
    }

    public override void _ExitTree()
    {
        _inTree = false;
        ActiveBudgets.Remove(this);
        UnregisterPuppetsId();
        _evalNodes.Clear();
        _evalInfo.Clear();
        ReleaseGlobalDriver();
        if (ActiveBudgets.Count == 0) ReleaseTreeHook();
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationDisabled)
        {
            ReleaseGlobalDriver();
        }
        else if (what == NotificationPaused)
        {
            if (!CanDriveGlobal()) ReleaseGlobalDriver();
        }
        else if (what == NotificationEnabled || what == NotificationUnpaused)
        {
            if (_inTree) SyncDriverProcessMode();
        }
        else if (what == NotificationPredelete)
        {
            _inTree = false;
            ActiveBudgets.Remove(this);
            UnregisterPuppetsId();
            _evalNodes.Clear();
            _evalInfo.Clear();
            ReleaseGlobalDriver();
            if (ActiveBudgets.Count == 0) ReleaseTreeHook();
        }
        base._Notification(what);
    }

    private bool CanDriveGlobal() =>
        _inTree && IsInstanceValid(this) && _focusOverride == null && CanProcess();

    private void ReleaseGlobalDriver()
    {
        if (!ReferenceEquals(_globalDriver, this)) return;
        _globalDriver = null;
        PromoteGlobalDriver();
    }

    private void SyncDriverProcessMode()
    {
        if (_focusOverride != null)
        {
            ReleaseGlobalDriver();
            SetProcess(true);
            return;
        }
        if (!CanDriveGlobal())
        {
            ReleaseGlobalDriver();
            SetProcess(false);
            return;
        }
        if (_globalDriver == null || !_globalDriver.CanDriveGlobal())
            _globalDriver = this;
        SetProcess(ReferenceEquals(_globalDriver, this));
    }

    private static void PromoteGlobalDriver()
    {
        foreach (var candidate in ActiveBudgets)
        {
            if (!candidate.CanDriveGlobal()) continue;
            _globalDriver = candidate;
            candidate.SetProcess(true);
            return;
        }
    }

    private void RegisterPuppetsId()
    {
        if (_puppets == null || !IsInstanceValid(_puppets)) return;
        var id = _puppets.GetInstanceId();
        _registeredPuppetsId = id;
        ByPuppetsId[id] = this;
        _puppets.ChildEnteredTree += OnPuppetEntered;
        _puppets.ChildExitingTree += OnPuppetExiting;
    }

    private void UnregisterPuppetsId()
    {
        if (_registeredPuppetsId == 0) return;
        if (_puppets != null && IsInstanceValid(_puppets))
        {
            _puppets.ChildEnteredTree -= OnPuppetEntered;
            _puppets.ChildExitingTree -= OnPuppetExiting;
            for (int i = 0, count = _puppets.GetChildCount(); i < count; i++)
                CachedTiers.Remove(_puppets.GetChild(i).GetInstanceId());
        }
        if (ByPuppetsId.TryGetValue(_registeredPuppetsId, out var existing) && ReferenceEquals(existing, this))
            ByPuppetsId.Remove(_registeredPuppetsId);
        if (ByPuppetsId.Count == 0) CachedTiers.Clear();
        _registeredPuppetsId = 0;
    }

    private static void OnPuppetExiting(Node puppet)
    {
        if (puppet != null) CachedTiers.Remove(puppet.GetInstanceId());
    }

    private static void OnPuppetEntered(Node puppet)
    {
        if (!IsInstanceValid(puppet)) return;
        TouchMeshesInSubtree(puppet, puppet);
    }

    private static void TouchMeshesInSubtree(Node node, Node puppet)
    {
        if (!IsInstanceValid(node)) return;
        if (node is GeometryInstance3D mesh) ActorLighting.Touch(mesh, puppet);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            TouchMeshesInSubtree(node.GetChild(i), puppet);
    }

    private static void EnsureTreeHook(SceneTree? tree)
    {
        _hookedTree = tree;
    }

    private static void ReleaseTreeHook()
    {
        _hookedTree = null;
    }

    public CrowdTier[] Evaluate()
    {
        if (Puppets == null || !IsInstanceValid(Puppets) || !IsInsideTree()) return Array.Empty<CrowdTier>();
        var focus = FocusOverride ?? GetViewport()?.GetCamera3D()?.GlobalPosition;
        _evalNodes.Clear();
        _evalInfo.Clear();
        try
        {
            int childCount = Puppets.GetChildCount();
            for (int i = 0; i < childCount; i++)
            {
                if (Puppets.GetChild(i) is not Node3D node || !IsInstanceValid(node) || !node.IsInsideTree()) continue;
                _evalNodes.Add(node);
                _evalInfo.Add((
                    Distance: focus is Vector3 at ? node.GlobalPosition.DistanceTo(at) : 0.0,
                    Enabled: NpcPuppetMeta.IsEnabled(node),
                    Alive: NpcPuppetMeta.IsAlive(node)));
            }
            using var hideSetting = ProjectSettings.GetSetting(HideDistanceSetting, DefaultHideDistance);
            using var maxSetting = ProjectSettings.GetSetting(MaxAnimatedSetting, DefaultMaxAnimated);
            using var shadowSetting = ProjectSettings.GetSetting(ShadowDistanceSetting, DefaultShadowDistance);
            double hide = hideSetting.AsDouble();
            int max = maxSetting.AsInt32();
            double shadowDist = shadowSetting.AsDouble();
            var tiers = Assign(_evalInfo, hide, max);
            var shadowed = Shadowed(_evalInfo, tiers, shadowDist);
            for (int i = 0; i < _evalNodes.Count; i++)
                ApplyPuppetTierAndShadow(_evalNodes[i], tiers[i], shadowed[i]);
            return tiers;
        }
        finally
        {
            _evalNodes.Clear();
            _evalInfo.Clear();
        }
    }

    internal static void EvaluateAll()
    {
        _globalElapsed = 0;
        EvaluateGlobal();
    }

    private static void StepGlobal(double delta)
    {
        ulong frame = Engine.GetProcessFrames();
        if (frame == _lastGlobalFrame) return;
        _lastGlobalFrame = frame;
        _globalElapsed += delta;
        if (_globalElapsed < Interval) return;
        _globalElapsed = 0;
        EvaluateGlobal();
    }

    private static void EvaluateGlobal()
    {
        GlobalOwners.Clear();
        GlobalNodes.Clear();
        GlobalInfo.Clear();
        try
        {
            foreach (var budget in ActiveBudgets)
            {
                if (budget.FocusOverride != null || !budget._inTree || !IsInstanceValid(budget)
                    || budget.Puppets is not { } puppets || !IsInstanceValid(puppets))
                    continue;
                var viewport = budget.GetViewport();
                if (viewport is SubViewport { RenderTargetUpdateMode: SubViewport.UpdateMode.Disabled }) continue;
                Vector3? focus = viewport?.GetCamera3D()?.GlobalPosition;
                int childCount = puppets.GetChildCount();
                for (int i = 0; i < childCount; i++)
                {
                    if (puppets.GetChild(i) is not Node3D node || !IsInstanceValid(node) || !node.IsInsideTree()) continue;
                    GlobalOwners.Add(budget);
                    GlobalNodes.Add(node);
                    GlobalInfo.Add((
                        Distance: focus is Vector3 at ? node.GlobalPosition.DistanceTo(at) : 0.0,
                        Enabled: NpcPuppetMeta.IsEnabled(node),
                        Alive: NpcPuppetMeta.IsAlive(node)));
                }
            }
            if (GlobalNodes.Count == 0) return;
            using var hideSetting = ProjectSettings.GetSetting(HideDistanceSetting, DefaultHideDistance);
            using var maxSetting = ProjectSettings.GetSetting(MaxAnimatedSetting, DefaultMaxAnimated);
            using var shadowSetting = ProjectSettings.GetSetting(ShadowDistanceSetting, DefaultShadowDistance);
            var tiers = Assign(GlobalInfo, hideSetting.AsDouble(), maxSetting.AsInt32());
            var shadowed = Shadowed(GlobalInfo, tiers, shadowSetting.AsDouble());
            for (int i = 0; i < GlobalNodes.Count; i++)
                GlobalOwners[i].ApplyPuppetTierAndShadow(GlobalNodes[i], tiers[i], shadowed[i]);
        }
        finally
        {
            GlobalOwners.Clear();
            GlobalNodes.Clear();
            GlobalInfo.Clear();
        }
    }

    private void ApplyPuppetTierAndShadow(Node3D node, CrowdTier tier, bool shadow)
    {
        if (!IsInstanceValid(node)) return;
        var rig = RefreshRig(node, out bool rigRescanned);
        if (rigRescanned || !rig.HasTier || rig.LastTier != tier)
        {
            rig.HasTier = true;
            rig.LastTier = tier;
            CachedTiers[node.GetInstanceId()] = tier;
            node.SetMeta(TierMetaName, (int)tier);
            bool visible = tier != CrowdTier.Hidden;
            if (node.Visible != visible) node.Visible = visible;
            if (node.ProcessMode != ProcessModeEnum.Inherit) node.ProcessMode = ProcessModeEnum.Inherit;
            ApplyRigAnimationMode(node, rig.Nodes, tier == CrowdTier.Animated);
        }
        if (rigRescanned || !rig.HasShadowed || rig.LastShadowed != shadow)
        {
            rig.HasShadowed = true;
            rig.LastShadowed = shadow;
            ActorLighting.Apply(node, shadow, force: rigRescanned);
        }
    }

    private static void ApplyRigAnimationMode(Node puppet, Node[] rigNodes, bool animated)
    {
        var mode = animated ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        for (int n = 0; n < rigNodes.Length; n++)
        {
            var anim = rigNodes[n];
            if (!IsInstanceValid(anim)) continue;
            if (anim is ActorIkModifier modifier) modifier.Active = animated;
            else if (anim is Skeleton3D skeleton)
            {
                bool locomotionDriven = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) != null;
                bool needIdle = ActorRagdoll.Of(puppet)?.Simulating == true || (animated && !locomotionDriven);
                skeleton.ModifierCallbackModeProcess = needIdle
                    ? Skeleton3D.ModifierCallbackModeProcessEnum.Idle
                    : Skeleton3D.ModifierCallbackModeProcessEnum.Manual;
            }
            else anim.ProcessMode = mode;
        }
    }

    private Rig RefreshRig(Node puppet, out bool rescanned)
    {
        var rig = _rigs.GetValue(puppet, _ => new Rig());
        int children = puppet.GetChildCount();
        bool stale = rig.Children != children;
        for (int i = 0; !stale && i < rig.Nodes.Length; i++) stale = !IsInstanceValid(rig.Nodes[i]);
        rescanned = stale;
        if (stale)
        {
            rig.Children = children;
            var found = new List<Node>();
            CollectAnimationNodes(puppet, found);
            rig.Nodes = found.Count > 0 ? found.ToArray() : Array.Empty<Node>();
            RigScans++;
        }
        return rig;
    }

    private static void CollectAnimationNodes(Node root, List<Node> results)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is MeshInstance3D or StaticBody3D or CollisionShape3D or Light3D or Marker3D) continue;
            if (child is AnimationPlayer or AnimationTree or ActorIkModifier or EyeBehaviorController or ActorClothHair or NpcBodyScaler or Skeleton3D) results.Add(child);
            CollectAnimationNodes(child, results);
        }
    }

    private sealed class Rig
    {
        public int Children = -1;
        public Node[] Nodes = Array.Empty<Node>();
        public bool HasTier;
        public CrowdTier LastTier;
        public bool HasShadowed;
        public bool LastShadowed;
    }
}
