using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using System;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services;
using Radicle.Interop;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleKey = Radicle.Interop.FormKey;
using ScriptAttachment = OpenCommonwealth.Services.Papyrus.ScriptAttachment;
using ScriptAttachments = OpenCommonwealth.Services.Papyrus.ScriptAttachments;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public enum CrowdTier { Animated, Frozen, Hidden }

public partial class NpcCrowdBudget : Node
{
    public const string NodeName = "NpcCrowdBudget";
    public const string HideDistanceSetting = "garden/npc/crowd_hide_distance";
    public const string MaxAnimatedSetting = "garden/npc/crowd_max_animated";
    public const double DefaultHideDistance = 150.0;
    public const int DefaultMaxAnimated = 32;
    public const double Interval = 0.25;
    public const string TierMeta = "fo4_crowd_tier";

    public Node3D? Puppets;
    public Vector3? FocusOverride;
    private double _elapsed = Interval;
    private readonly ConditionalWeakTable<Node, Rig> _rigs = new();

    internal int RigScans { get; private set; }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_elapsed < Interval) return;
        _elapsed = 0;
        Evaluate();
    }

    public static readonly int[] TierDivisor = [1, 4, 16];

    public static CrowdTier TierOf(Node puppet) => (CrowdTier)puppet.GetMeta(TierMeta, (int)CrowdTier.Animated).AsInt32();

    public static int DivisorOf(Node? puppet) => puppet == null ? 1 : TierDivisor[Math.Clamp((int)TierOf(puppet), 0, TierDivisor.Length - 1)];

    public static double ScaledInterval(Node? puppet, double interval) => interval * DivisorOf(puppet);

    public static bool ShouldBeginTurn(CrowdTier tier) => tier != CrowdTier.Frozen;

    public static bool IsActive(Node? puppet) =>
        puppet != null && GodotObject.IsInstanceValid(puppet)
        && NpcPuppetMeta.IsEnabled(puppet) && NpcPuppetMeta.IsAlive(puppet)
        && ActorCombat.Of(puppet)?.State.IsDead != true
        && puppet is not Node3D { Visible: false }
        && TierOf(puppet) != CrowdTier.Hidden;

    public static CrowdTier[] Assign(IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets, double hideDistance, int maxAnimated)
    {
        var tiers = new CrowdTier[puppets.Count];
        var near = new List<int>();
        for (int i = 0; i < puppets.Count; i++)
        {
            var (distance, enabled, alive) = puppets[i];
            if (!enabled || (hideDistance > 0 && distance > hideDistance)) tiers[i] = CrowdTier.Hidden;
            else
            {
                tiers[i] = CrowdTier.Frozen;
                if (alive) near.Add(i);
            }
        }
        near.Sort((a, b) => puppets[a].Distance != puppets[b].Distance ? puppets[a].Distance.CompareTo(puppets[b].Distance) : a.CompareTo(b));
        int animated = maxAnimated > 0 ? Math.Min(maxAnimated, near.Count) : near.Count;
        for (int k = 0; k < animated; k++) tiers[near[k]] = CrowdTier.Animated;
        return tiers;
    }

    public static bool[] Shadowed(IReadOnlyList<(double Distance, bool Enabled, bool Alive)> puppets, IReadOnlyList<CrowdTier> tiers)
    {
        double reach = 0;
        bool capped = false;
        for (int i = 0; i < tiers.Count; i++)
        {
            if (tiers[i] == CrowdTier.Animated) reach = Math.Max(reach, puppets[i].Distance);
            else if (tiers[i] == CrowdTier.Frozen && puppets[i].Alive) capped = true;
        }
        if (!capped) reach = double.PositiveInfinity;
        return tiers.Select((tier, i) => tier == CrowdTier.Animated || (tier == CrowdTier.Frozen && !puppets[i].Alive && puppets[i].Distance <= reach)).ToArray();
    }

    public override void _EnterTree() => GetTree().NodeAdded += OnNodeAdded;

    public override void _ExitTree() => GetTree().NodeAdded -= OnNodeAdded;

    private void OnNodeAdded(Node node)
    {
        if (node is not GeometryInstance3D mesh || Puppets == null || !IsInstanceValid(Puppets) || !Puppets.IsAncestorOf(node)) return;
        var puppet = node;
        while (puppet.GetParent() != Puppets) puppet = puppet.GetParent();
        ActorLighting.Touch(mesh, puppet);
    }

    public CrowdTier[] Evaluate()
    {
        if (Puppets == null || !IsInstanceValid(Puppets) || !IsInsideTree()) return Array.Empty<CrowdTier>();
        var focus = FocusOverride ?? GetViewport()?.GetCamera3D()?.GlobalPosition;
        var nodes = Puppets.GetChildren().OfType<Node3D>().Where(node => node.IsInsideTree()).ToList();
        var info = nodes.Select(node => (
            Distance: focus is Vector3 at ? node.GlobalPosition.DistanceTo(at) : 0.0,
            Enabled: NpcPuppetMeta.IsEnabled(node),
            Alive: NpcPuppetMeta.IsAlive(node))).ToList();
        double hide = ProjectSettings.GetSetting(HideDistanceSetting, DefaultHideDistance).AsDouble();
        int max = ProjectSettings.GetSetting(MaxAnimatedSetting, DefaultMaxAnimated).AsInt32();
        var tiers = Assign(info, hide, max);
        var shadowed = Shadowed(info, tiers);
        for (int i = 0; i < nodes.Count; i++)
        {
            nodes[i].SetMeta(TierMeta, (int)tiers[i]);
            nodes[i].Visible = tiers[i] != CrowdTier.Hidden;
            nodes[i].ProcessMode = ProcessModeEnum.Inherit;
            ActorLighting.Apply(nodes[i], shadowed[i]);
            var mode = tiers[i] == CrowdTier.Animated ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
            foreach (var animation in AnimationNodes(nodes[i])) animation.ProcessMode = mode;
        }
        return tiers;
    }

    /* Only animation pauses; locomotion, package and detection nodes must keep running at every tier. */
    private Node[] AnimationNodes(Node puppet)
    {
        var rig = _rigs.GetValue(puppet, _ => new Rig());
        int children = puppet.GetChildCount();
        bool stale = rig.Children != children;
        for (int i = 0; !stale && i < rig.Nodes.Length; i++) stale = !IsInstanceValid(rig.Nodes[i]);
        if (stale)
        {
            rig.Children = children;
            rig.Nodes = puppet.FindChildren("*", nameof(AnimationPlayer), true, false)
                .Concat(puppet.FindChildren("*", nameof(AnimationTree), true, false)).ToArray();
            RigScans++;
        }
        return rig.Nodes;
    }

    private sealed class Rig
    {
        public int Children = -1;
        public Node[] Nodes = Array.Empty<Node>();
    }
}

internal static class NavCrowdHooks
{
    [ModuleInitializer]
    internal static void Install()
    {
        NavWalkerMotion.TickDivisor = static puppet => NpcCrowdBudget.DivisorOf(puppet);
        NavWalkerMotion.Hidden = static puppet => NpcCrowdBudget.TierOf(puppet) == CrowdTier.Hidden;
        NavWalkerMotion.BeginTurn = static (puppet, yaw) =>
            puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion
            && NpcCrowdBudget.ShouldBeginTurn(NpcCrowdBudget.TierOf(puppet))
            && NpcLocomotionStates.TurnNeeded(yaw) && locomotion.CanTurn(yaw)
                ? locomotion.BeginTurn(yaw)
                : 0f;
    }
}

public static class ActorRegistry
{
    public const string PlayerKey = "player";

    private static readonly Dictionary<string, ActorIdentity> Actors = new();
    private static readonly ConditionalWeakTable<Node3D, StrongBox<ActorIdentity>> Bound = new();

    public static ActorIdentity? Player { get; private set; }

    public static ActorIdentity? Register(Node3D node, ActorKind kind)
    {
        ActorIdentity identity;
        if (PapyrusRuntime.TryOwner(node, out var owner))
            identity = new ActorIdentity(kind, owner.Discriminator, owner.BaseFormKey, owner, node)
            {
                NpcKey = SpawnIdentity.KeyOf(owner.BaseFormKey, node.GetMeta(NpcPuppetMeta.ResolvedMeta, "").AsString()),
            };
        else if (kind == ActorKind.Player)
            identity = new ActorIdentity(kind, PlayerKey, "", null, node);
        else
        {
            GD.PrintErr($"[Actor] {node.Name}: no placed reference and base form keys; not an actor.");
            return null;
        }

        if (Actors.TryGetValue(StoreKey(identity), out var previous) && previous.Node != node && GodotObject.IsInstanceValid(previous.Node))
            GD.PrintErr($"[Actor] {StoreKey(identity)} is registered twice; the newer node replaces {previous.Node.Name}.");
        if (Bound.TryGetValue(node, out var box)) box.Value = identity;
        else
        {
            Bound.Add(node, new StrongBox<ActorIdentity>(identity));
            node.TreeExiting += () => Remove(Bound.TryGetValue(node, out var current) ? current.Value : identity);
            node.TreeEntered += () => { if (Bound.TryGetValue(node, out var current)) Add(current.Value); };
        }
        Add(identity);
        return identity;
    }

    public static ActorIdentity[] Npcs() => Actors.Values.Where(identity => identity.Kind == ActorKind.Npc).ToArray();

    public static ActorIdentity? Find(string refKey)
    {
        if (!Actors.TryGetValue(refKey, out var identity) && Player?.RefKey == refKey) identity = Player;
        return identity is not null && GodotObject.IsInstanceValid(identity.Node) ? identity : null;
    }

    public static ActorIdentity? Find(PapyrusOwnerId owner)
    {
        if (Player is { Owner: { } playerOwner } player && playerOwner == owner) return GodotObject.IsInstanceValid(player.Node) ? player : null;
        return owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference ? Find(owner.Discriminator) : null;
    }

    private static string StoreKey(ActorIdentity identity) => identity.Kind == ActorKind.Player ? PlayerKey : identity.RefKey;

    private static void Add(ActorIdentity identity)
    {
        Actors[StoreKey(identity)] = identity;
        if (identity.Kind == ActorKind.Player) Player = identity;
    }

    private static void Remove(ActorIdentity identity)
    {
        if (Actors.TryGetValue(StoreKey(identity), out var current) && current == identity) Actors.Remove(StoreKey(identity));
        if (Player == identity) Player = null;
    }
}
