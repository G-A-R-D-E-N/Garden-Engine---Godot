using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Papyrus.Owners;

namespace OpenCommonwealth;

public static class ActorRegistry
{
    public const string PlayerKey = "player";

    private static readonly Dictionary<string, ActorIdentity> Actors = new();
    private static readonly ConditionalWeakTable<Node3D, StrongBox<ActorIdentity>> Bound = new();

    public static ActorIdentity? Player { get; private set; }

    public static ActorIdentity? Register(Node3D node, ActorKind kind)
    {
        if (!GodotObject.IsInstanceValid(node)) return null;
        ActorIdentity identity;
        if (TryOwner(node, out var owner))
        {
            using var resolvedMeta = node.GetMeta(NpcPuppetMeta.ResolvedMeta, "");
            identity = new ActorIdentity(kind, owner.Discriminator, owner.BaseFormKey, owner, node)
            {
                NpcKey = SpawnIdentity.KeyOf(owner.BaseFormKey, resolvedMeta.AsString()),
            };
        }
        else if (kind == ActorKind.Player)
            identity = new ActorIdentity(kind, PlayerKey, "", null, node);
        else
        {
            GD.PrintErr($"[Actor] {node.Name}: no placed reference and base form keys; not an actor.");
            return null;
        }

        ActorIdentity? previous;
        lock (Actors) Actors.TryGetValue(StoreKey(identity), out previous);
        if (previous is not null && previous.Node != node && GodotObject.IsInstanceValid(previous.Node))
            GD.PrintErr($"[Actor] {StoreKey(identity)} is registered twice; the newer node replaces {previous.Node.Name}.");
        if (Bound.TryGetValue(node, out var box)) box.Value = identity;
        else
        {
            Bound.Add(node, new StrongBox<ActorIdentity>(identity));
            node.TreeExiting += () => RemoveIdentity(Bound.TryGetValue(node, out var current) && current.Value is { } value ? value : identity);
            node.TreeEntered += () => { if (GodotObject.IsInstanceValid(node) && Bound.TryGetValue(node, out var current) && current.Value is { } value) Add(value); };
        }
        Add(identity);
        return identity;
    }

    public static bool TryOwner(Node node, out PapyrusOwnerId owner)
    {
        owner = default;
        if (!GodotObject.IsInstanceValid(node)) return false;
        if (!node.HasMeta(NpcPuppetMeta.RefKeyMeta) || !node.HasMeta(NpcPuppetMeta.BaseKeyMeta)) return false;
        using var refMeta = node.GetMeta(NpcPuppetMeta.RefKeyMeta);
        using var baseMeta = node.GetMeta(NpcPuppetMeta.BaseKeyMeta);
        if (refMeta.VariantType is not (Variant.Type.String or Variant.Type.StringName)
            || baseMeta.VariantType is not (Variant.Type.String or Variant.Type.StringName)) return false;
        var reference = refMeta.AsString();
        var basis = baseMeta.AsString();
        if (string.IsNullOrWhiteSpace(reference) || string.IsNullOrWhiteSpace(basis)) return false;
        using var dynamicMeta = node.GetMeta(NpcPuppetMeta.DynamicMeta, false);
        owner = dynamicMeta.AsBool()
            ? PapyrusOwnerId.ForDynamicReference(basis, reference)
            : PapyrusOwnerId.ForPlacedReference(basis, reference);
        return true;
    }

    public static ActorIdentity[] Npcs(bool includeDisabled = false)
    {
        List<ActorIdentity> snapshot;
        lock (Actors)
        {
            snapshot = new List<ActorIdentity>(Actors.Count);
            foreach (var identity in Actors.Values)
                if (identity.Kind == ActorKind.Npc) snapshot.Add(identity);
        }
        int write = 0;
        for (int i = 0; i < snapshot.Count; i++)
        {
            var identity = snapshot[i];
            if (!GodotObject.IsInstanceValid(identity.Node)) continue;
            if (!includeDisabled && HiddenByDisable(identity.Node)) continue;
            snapshot[write++] = identity;
        }
        if (write == 0) return [];
        var result = new ActorIdentity[write];
        snapshot.CopyTo(0, result, 0, write);
        return result;
    }

    private static bool HiddenByDisable(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.HasMeta(ReferenceEnable.AppliedMeta)) return false;
        using var appliedMeta = node.GetMeta(ReferenceEnable.AppliedMeta);
        return !appliedMeta.AsBool();
    }

    public static ActorIdentity? Find(string refKey)
    {
        if (string.IsNullOrEmpty(refKey)) return null;
        ActorIdentity? identity;
        lock (Actors) Actors.TryGetValue(refKey, out identity);
        var player = Player;
        if (identity is null && player?.RefKey == refKey) identity = player;
        return identity is not null && GodotObject.IsInstanceValid(identity.Node) ? identity : null;
    }

    public static ActorIdentity? Find(PapyrusOwnerId owner)
    {
        var player = Player;
        if (player is { Owner: { } playerOwner } && playerOwner == owner) return GodotObject.IsInstanceValid(player.Node) ? player : null;
        return owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference ? Find(owner.Discriminator) : null;
    }

    private static string StoreKey(ActorIdentity identity) => identity.Kind == ActorKind.Player ? PlayerKey : identity.RefKey;

    private static void Add(ActorIdentity identity)
    {
        lock (Actors)
        {
            Actors[StoreKey(identity)] = identity;
            if (identity.Kind == ActorKind.Player) Player = identity;
        }
    }

    private static void RemoveIdentity(ActorIdentity identity)
    {
        var key = StoreKey(identity);
        lock (Actors)
        {
            if (Actors.TryGetValue(key, out var current) && ReferenceEquals(current, identity))
                Actors.Remove(key);
            if (ReferenceEquals(Player, identity))
                Player = null;
        }
    }
}
