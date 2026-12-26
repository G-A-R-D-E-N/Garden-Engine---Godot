using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PlayerPlacedMines
{
    private const string PickName = "MinePick";
    private const string MineBeepEditorId = "WPNMineBeep";
    private static StringName? _baseTypeMeta;
    private static StringName BaseTypeMeta => _baseTypeMeta ??= new("fo4_base_type");

    private sealed record Entry(Node3D Node, string RefKey, PlacedMine Mine, ProximityMineState State, string? OwnerKey);

    private static readonly Dictionary<ulong, Entry> Entries = new();
    private static readonly HashSet<string> DisarmedRefs = new(System.StringComparer.OrdinalIgnoreCase);
    private static readonly List<Node3D> Pending = new();
    private static SceneTree? _watched;

    public static System.Func<string, bool>? IgnoresTraps { get; set; } = DefaultIgnoresTraps;

    public static System.Func<string?, string, bool>? AreAllies { get; set; } = DefaultAreAllies;

    public static System.Action<Node3D, string>? OnMineBeep { get; set; } = DefaultOnMineBeep;

    public static System.Action<int>? AwardDisarmXp { get; set; } = DefaultAwardDisarmXp;

    internal static bool DefaultIgnoresTraps(string actorKey)
    {
        var playerKey = ActorRegistry.Player?.RefKey ?? ActorRegistry.PlayerKey;
        if (!string.Equals(actorKey, playerKey, System.StringComparison.OrdinalIgnoreCase)) return false;
        return WeaponHitEffectsHost.Perks?.IgnoreTraps("Player") == true;
    }

    internal static bool DefaultAreAllies(string? ownerKey, string targetKey)
    {
        if (string.IsNullOrWhiteSpace(ownerKey) || string.IsNullOrWhiteSpace(targetKey)) return false;
        if (string.Equals(ownerKey, targetKey, System.StringComparison.OrdinalIgnoreCase)) return true;
        var player = ActorRegistry.Player;
        var playerKey = player?.RefKey ?? ActorRegistry.PlayerKey;
        var ownerIsPlayer = string.Equals(ownerKey, playerKey, System.StringComparison.OrdinalIgnoreCase);
        var targetIsPlayer = string.Equals(targetKey, playerKey, System.StringComparison.OrdinalIgnoreCase);
        if (ownerIsPlayer && ActorRegistry.Find(targetKey) is { } targetActor && GodotObject.IsInstanceValid(targetActor.Node)
            && NpcCombatDriver.IsTeammate(targetActor.Node, targetActor.RefKey))
            return true;
        if (targetIsPlayer && ActorRegistry.Find(ownerKey) is { } ownerActor && GodotObject.IsInstanceValid(ownerActor.Node)
            && NpcCombatDriver.IsTeammate(ownerActor.Node, ownerActor.RefKey))
            return true;
        var ownerId = ownerIsPlayer ? player : ActorRegistry.Find(ownerKey);
        var targetId = targetIsPlayer ? player : ActorRegistry.Find(targetKey);
        return ownerId is not null && targetId is not null
            && ActorRelations.Source.Between(ownerId, targetId) is ActorRelation.Ally or ActorRelation.Friend;
    }

    private static void DefaultOnMineBeep(Node3D node, string refKey)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return;
        _ = refKey;
        ActorSounds.PlayEditorIdAt(node, node.GlobalPosition, MineBeepEditorId);
    }

    private static void DefaultAwardDisarmXp(int xp)
    {
        if (xp > 0) PlayerXp.Reward(xp, false);
    }

    public static void Advance() => Advance(0);

    public static void Advance(double deltaSeconds)
    {
        if (_watched is null) Watch();
        if (Pending.Count > 0) RegisterPending();
        if (Entries.Count == 0) return;
        List<ulong>? gone = null;
        foreach (var (id, entry) in Entries)
        {
            var node = entry.Node;
            if (!GodotObject.IsInstanceValid(node))
            {
                (gone ??= []).Add(id);
                continue;
            }
            if (!node.IsInsideTree() || ContainerLedger.Current.IsTaken(entry.RefKey) || !ActorEnableState.IsEnabled(node)) continue;
            if (entry.State.Disarmed || entry.State.Detonated) continue;
            double trig = entry.Mine.Projectile.TriggerRadius;
            var pos = node.GlobalPosition;
            var nearest = NearestHostileDistance(pos, trig, entry.OwnerKey);
            var ignores = nearest.TargetKey is not null && IgnoresTraps?.Invoke(nearest.TargetKey) == true;
            var ally = nearest.TargetKey is not null && AreAllies?.Invoke(entry.OwnerKey, nearest.TargetKey) == true;
            var detonated = PlacedMines.Trip(entry.Mine, entry.RefKey, ContainerLedger.Current, nearest.Distance, deltaSeconds, entry.State, ignores, ally);
            if (entry.State.JustTriggered) OnMineBeep?.Invoke(node, entry.RefKey);
            if (!detonated) continue;
            PlayerThrowables.Detonate(node, entry.RefKey, entry.Mine.Projectile.ExplosionKey, pos, entry.Mine.ItemKey);
            DisarmedRefs.Remove(entry.RefKey);
            TakenReference.SetTaken(node, true);
        }
        if (gone is null) return;
        foreach (var id in gone) Entries.Remove(id);
    }

    private static (string? TargetKey, double Distance) NearestHostileDistance(Vector3 pos, double trig, string? ownerKey)
    {
        string? bestKey = null;
        double bestDistSq = trig * trig;
        var found = false;
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node))
        {
            var key = player.RefKey ?? ActorRegistry.PlayerKey;
            if (IgnoresTraps?.Invoke(key) != true && AreAllies?.Invoke(ownerKey, key) != true)
            {
                var dSq = player.Node.GlobalPosition.DistanceSquaredTo(pos);
                if (dSq <= bestDistSq)
                {
                    bestDistSq = dSq;
                    bestKey = key;
                    found = true;
                }
            }
        }
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is { State.IsDead: true }) continue;
            if (IgnoresTraps?.Invoke(actor.RefKey) == true || AreAllies?.Invoke(ownerKey, actor.RefKey) == true) continue;
            var dSq = actor.Node.GlobalPosition.DistanceSquaredTo(pos);
            if (dSq <= bestDistSq)
            {
                bestDistSq = dSq;
                bestKey = actor.RefKey;
                found = true;
            }
        }
        return found ? (bestKey, System.Math.Sqrt(bestDistSq)) : (null, double.PositiveInfinity);
    }

    public static void CollectActiveMines(List<(Vector3 Position, ProjectileInfo Info)> destination)
    {
        foreach (var (_, entry) in Entries)
        {
            var node = entry.Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || !ActorEnableState.IsEnabled(node))
                continue;
            if (ContainerLedger.Current.IsTaken(entry.RefKey) || entry.State.Disarmed || !node.Visible)
                continue;
            if (!entry.Mine.Projectile.HasExplosion)
                continue;
            destination.Add((node.GlobalPosition, entry.Mine.Projectile));
        }
    }

    public static bool TryDisarm(Node3D node)
    {
        if (!Entries.TryGetValue(node.GetInstanceId(), out var entry) || !ActorEnableState.IsEnabled(node)) return false;
        if (!entry.State.Disarmed)
        {
            if (!PlacedMines.TryDisarmInPlace(entry.RefKey, ContainerLedger.Current, entry.State, isOwnedByOther: false, out _, AwardDisarmXp))
                return false;
            DisarmedRefs.Add(entry.RefKey);
            return true;
        }
        if (!PlacedMines.TryPickupDisarmed(entry.Mine, entry.RefKey, ContainerLedger.Current, PlayerItems.Current, entry.State, isOwnedByOther: false, out _))
            return false;
        DisarmedRefs.Remove(entry.RefKey);
        TakenReference.SetTaken(node, true);
        return true;
    }

    public static void MakeAimable(Node3D node, string? name)
    {
        node.AddToGroup("activators");
        if (!string.IsNullOrWhiteSpace(name) && !node.HasMeta("fo4_base_name")) node.SetMeta("fo4_base_name", name);
        if (node.HasNode(PickName)) return;
        Aabb? bounds = null;
        MergeBounds(node, Transform3D.Identity, ref bounds);
        if (bounds is not { } box) return;
        var size = new Vector3(Mathf.Max(box.Size.X, 0.1f), Mathf.Max(box.Size.Y, 0.1f), Mathf.Max(box.Size.Z, 0.1f));
        var body = new StaticBody3D { Name = PickName, CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.PickOnly), CollisionMask = 0 };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = box.GetCenter() });
        node.AddChild(body);
    }

    private static void MergeBounds(Node node, Transform3D toRoot, ref Aabb? bounds)
    {
        if (node is MeshInstance3D { Mesh: not null } mesh)
        {
            var box = toRoot * mesh.GetAabb();
            bounds = bounds is { } held ? held.Merge(box) : box;
        }
        foreach (var child in node.GetChildren())
            MergeBounds(child, child is Node3D spatial ? toRoot * spatial.Transform : toRoot, ref bounds);
    }

    private static void Watch()
    {
        if (Engine.GetMainLoop() is not SceneTree tree || ReferenceEquals(tree, _watched)) return;
        _watched = tree;
        tree.NodeAdded += Notice;
        Sweep(tree.Root);
    }

    private static void Sweep(Node node)
    {
        Notice(node);
        if (node.SceneFilePath.EndsWith(".scn", System.StringComparison.OrdinalIgnoreCase) || node.HasMeta(BaseTypeMeta)
            || node is MeshInstance3D or CollisionShape3D or StaticBody3D
            or OccluderInstance3D or MultiMeshInstance3D or Light3D or NavigationRegion3D
            or NavigationObstacle3D or ReflectionProbe or AudioStreamPlayer3D or GpuParticles3D
            or AnimationPlayer or Skeleton3D)
            return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            Sweep(node.GetChild(i));
    }

    private static void Notice(Node node)
    {
        if (node is not Node3D holder || !holder.HasMeta(BaseTypeMeta)) return;
        using var type = holder.GetMeta(BaseTypeMeta);
        if (type.AsString() == RecordVocabulary.ClassName("PROJ")) Pending.Add(holder);
    }

    private static void RegisterPending()
    {
        if (Pending.Count == 0) return;
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            foreach (var node in Pending) Register(reader, node);
        }, ex => GD.PushWarning($"[Mines] placed mine record read failed: {ex.Message}"));
        if (read) Pending.Clear();
    }

    private static void Register(IRecordReader reader, Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || Entries.ContainsKey(node.GetInstanceId())
            || !node.HasMeta("fo4_form_key") || !node.HasMeta("fo4_base_form_key")) return;
        using var refMeta = node.GetMeta("fo4_form_key");
        using var baseMeta = node.GetMeta("fo4_base_form_key");
        if (PlacedMines.Read(reader, baseMeta.AsString()) is not { } mine) return;
        var refKey = refMeta.AsString();
        var state = new ProximityMineState(new ProximityMineConfig(0, mine.Projectile.TriggerRadius)
        {
            DetonationDelaySeconds = mine.DetonationDelaySeconds,
        });
        if (DisarmedRefs.Contains(refKey) && !ContainerLedger.Current.IsTaken(refKey))
            state.Disarm();
        string? ownerKey = null;
        if (node.HasMeta("fo4_owner"))
        {
            using var ownerMeta = node.GetMeta("fo4_owner");
            var rawOwner = ownerMeta.AsString();
            if (!string.IsNullOrWhiteSpace(rawOwner)) ownerKey = rawOwner;
        }
        Entries[node.GetInstanceId()] = new Entry(node, refKey, mine, state, ownerKey);
        MakeAimable(node, mine.Name);
    }
}
