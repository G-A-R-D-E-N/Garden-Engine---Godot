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
    public const double DefaultHideDistance = 150.0;
    public const int DefaultMaxAnimated = 32;
    public const double Interval = 0.25;
    public const string TierMeta = "fo4_crowd_tier";
    private static readonly StringName TierMetaName = new(TierMeta);

    private Node3D? _puppets;
    private ulong _registeredPuppetsId;
    private bool _inTree;
    public Vector3? FocusOverride;
    private double _elapsed = Interval;
    private readonly ConditionalWeakTable<Node, Rig> _rigs = new();
    private readonly List<Node3D> _evalNodes = [];
    private readonly List<(double Distance, bool Enabled, bool Alive)> _evalInfo = [];

    private static SceneTree? _hookedTree;
    private static readonly HashSet<NpcCrowdBudget> ActiveBudgets = [];
    private static readonly Dictionary<ulong, NpcCrowdBudget> ByPuppetsId = [];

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

    internal int RigScans { get; private set; }

    public override void _Process(double delta)
    {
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
        using var meta = puppet.GetMeta(TierMetaName, (int)CrowdTier.Animated);
        return (CrowdTier)meta.AsInt32();
    }

    public static int DivisorOf(Node? puppet) => puppet == null ? NpcCrowdBudgetRules.AnimatedDivisor : NpcCrowdBudgetRules.DivisorForTier(ToRuleTier(TierOf(puppet)));

    public static double ScaledInterval(Node? puppet, double interval) => interval * DivisorOf(puppet);

    public static bool ShouldBeginTurn(CrowdTier tier) => NpcCrowdBudgetRules.ShouldBeginTurn(ToRuleTier(tier));

    public static bool IsActive(Node? puppet) =>
        puppet != null && GodotObject.IsInstanceValid(puppet)
        && NpcPuppetMeta.IsEnabled(puppet) && NpcPuppetMeta.IsAlive(puppet)
        && ActorCombat.Of(puppet)?.State.IsDead != true
        && puppet is not Node3D { Visible: false }
        && TierOf(puppet) != CrowdTier.Hidden
        && !ScriptRuntimeAccess.AiDisabled(puppet);

    public static CrowdTier[] Assign(IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets, double hideDistance, int maxAnimated)
    {
        NpcCrowdTier[] raw = NpcCrowdBudgetRules.AssignTiers(puppets, hideDistance, maxAnimated);
        var tiers = new CrowdTier[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            tiers[i] = FromRuleTier(raw[i]);
        return tiers;
    }

    public static bool[] Shadowed(IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets, IReadOnlyList<CrowdTier> tiers)
    {
        var raw = new NpcCrowdTier[tiers.Count];
        for (int i = 0; i < tiers.Count; i++)
            raw[i] = ToRuleTier(tiers[i]);
        return NpcCrowdBudgetRules.ComputeShadowed(puppets, raw);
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

    public override void _EnterTree()
    {
        base._EnterTree();
        _inTree = true;
        ActiveBudgets.Add(this);
        RegisterPuppetsId();
        EnsureTreeHook(GetTree());
        SetProcess(true);
    }

    public override void _ExitTree()
    {
        _inTree = false;
        ActiveBudgets.Remove(this);
        UnregisterPuppetsId();
        _evalNodes.Clear();
        _evalInfo.Clear();
        if (ActiveBudgets.Count == 0) ReleaseTreeHook();
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _inTree = false;
            ActiveBudgets.Remove(this);
            UnregisterPuppetsId();
            _evalNodes.Clear();
            _evalInfo.Clear();
            if (ActiveBudgets.Count == 0) ReleaseTreeHook();
        }
        base._Notification(what);
    }

    private void RegisterPuppetsId()
    {
        if (_puppets == null || !IsInstanceValid(_puppets)) return;
        var id = _puppets.GetInstanceId();
        _registeredPuppetsId = id;
        ByPuppetsId[id] = this;
        _puppets.ChildEnteredTree += OnPuppetEntered;
    }

    private void UnregisterPuppetsId()
    {
        if (_registeredPuppetsId == 0) return;
        if (_puppets != null && IsInstanceValid(_puppets))
            _puppets.ChildEnteredTree -= OnPuppetEntered;
        if (ByPuppetsId.TryGetValue(_registeredPuppetsId, out var existing) && ReferenceEquals(existing, this))
            ByPuppetsId.Remove(_registeredPuppetsId);
        _registeredPuppetsId = 0;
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
            double hide = hideSetting.AsDouble();
            int max = maxSetting.AsInt32();
            var tiers = Assign(_evalInfo, hide, max);
            var shadowed = Shadowed(_evalInfo, tiers);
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

    private void ApplyPuppetTierAndShadow(Node3D node, CrowdTier tier, bool shadow)
    {
        if (!IsInstanceValid(node)) return;
        var rig = RefreshRig(node, out bool rigRescanned);
        if (rigRescanned || !rig.HasTier || rig.LastTier != tier)
        {
            rig.HasTier = true;
            rig.LastTier = tier;
            node.SetMeta(TierMetaName, (int)tier);
            bool visible = tier != CrowdTier.Hidden;
            if (node.Visible != visible) node.Visible = visible;
            if (node.ProcessMode != ProcessModeEnum.Inherit) node.ProcessMode = ProcessModeEnum.Inherit;
            ApplyRigAnimationMode(rig.Nodes, tier == CrowdTier.Animated);
        }
        if (rigRescanned || !rig.HasShadowed || rig.LastShadowed != shadow)
        {
            rig.HasShadowed = true;
            rig.LastShadowed = shadow;
            ActorLighting.Apply(node, shadow, force: rigRescanned);
        }
    }

    private static void ApplyRigAnimationMode(Node[] rigNodes, bool animated)
    {
        var mode = animated ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
        for (int n = 0; n < rigNodes.Length; n++)
        {
            var anim = rigNodes[n];
            if (!IsInstanceValid(anim)) continue;
            if (anim is ActorIkModifier modifier) modifier.Active = animated;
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
            if (child is AnimationPlayer or AnimationTree or ActorIkModifier or EyeBehaviorController) results.Add(child);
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
