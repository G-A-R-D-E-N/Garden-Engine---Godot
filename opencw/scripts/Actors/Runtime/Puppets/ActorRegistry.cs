using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Papyrus.Owners;

namespace OpenCommonwealth;

public static class ActorRegistry
{
    public const string PlayerKey = "player";

    private sealed class NpcSnapshot
    {
        public readonly long Version;
        public readonly int EnableVersion;
        public readonly ActorIdentity[] Items;
        public ulong ValidatedFrame;

        public NpcSnapshot(long version, int enableVersion, ulong validatedFrame, ActorIdentity[] items)
        {
            Version = version;
            EnableVersion = enableVersion;
            ValidatedFrame = validatedFrame;
            Items = items;
        }
    }

    private static readonly object Sync = new();
    private static readonly ConcurrentDictionary<string, ActorIdentity> Actors = new();
    private static readonly HashSet<Node3D> ReplacedLiveNpcs = new();
    private static readonly ConditionalWeakTable<Node3D, StrongBox<ActorIdentity>> Bound = new();
    private static long _version;
    private static int _replacedLiveNpcCount;
    private static NpcSnapshot _cachedEnabledNpcs = new(-1, -1, ulong.MaxValue, System.Array.Empty<ActorIdentity>());

    public static ActorIdentity? Player { get; private set; }

    public static event System.Action<ActorIdentity>? Registered;
    public static event System.Action<ActorIdentity>? Unregistered;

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

        Actors.TryGetValue(StoreKey(identity), out var previous);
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
        if (!includeDisabled)
        {
            long version = System.Threading.Volatile.Read(ref _version);
            int enableVersion = ActorEnableState.Version;
            ulong physFrame = Engine.GetPhysicsFrames();
            var cached = System.Threading.Volatile.Read(ref _cachedEnabledNpcs);
            if (cached.Version == version && cached.EnableVersion == enableVersion)
            {
                if (System.Threading.Volatile.Read(ref cached.ValidatedFrame) == physFrame)
                    return cached.Items;
                if (AllValid(cached.Items))
                {
                    System.Threading.Volatile.Write(ref cached.ValidatedFrame, physFrame);
                    return cached.Items;
                }
            }
            var built = BuildNpcSnapshot(includeDisabled: false);
            System.Threading.Volatile.Write(ref _cachedEnabledNpcs, new NpcSnapshot(version, enableVersion, physFrame, built));
            return built;
        }
        return BuildNpcSnapshot(includeDisabled: true);
    }

    private static bool AllValid(ActorIdentity[] items)
    {
        for (int i = 0; i < items.Length; i++)
            if (!GodotObject.IsInstanceValid(items[i].Node)) return false;
        return true;
    }

    private static ActorIdentity[] BuildNpcSnapshot(bool includeDisabled)
    {
        List<ActorIdentity> snapshot;
        lock (Sync)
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

    internal static bool HiddenByDisable(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.HasMeta(ReferenceEnable.AppliedMeta)) return false;
        using var appliedMeta = node.GetMeta(ReferenceEnable.AppliedMeta);
        return !appliedMeta.AsBool();
    }

    public static ActorIdentity? Find(string refKey)
    {
        if (string.IsNullOrEmpty(refKey)) return null;
        var player = Player;
        if (player is not null && (refKey == PlayerKey || player.RefKey == refKey))
            return GodotObject.IsInstanceValid(player.Node) ? player : null;
        Actors.TryGetValue(refKey, out var identity);
        return identity is not null && GodotObject.IsInstanceValid(identity.Node) ? identity : null;
    }

    public static ActorIdentity? Find(PapyrusOwnerId owner)
    {
        var player = Player;
        if (player is { Owner: { } playerOwner } && playerOwner == owner) return GodotObject.IsInstanceValid(player.Node) ? player : null;
        return owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference ? Find(owner.Discriminator) : null;
    }

    private static string StoreKey(ActorIdentity identity) => identity.Kind == ActorKind.Player ? PlayerKey : identity.RefKey;

    internal static bool HasReplacedLiveNpcs
    {
        get
        {
            if (System.Threading.Volatile.Read(ref _replacedLiveNpcCount) == 0) return false;
            lock (Sync)
            {
                ReplacedLiveNpcs.RemoveWhere(n => !GodotObject.IsInstanceValid(n));
                System.Threading.Volatile.Write(ref _replacedLiveNpcCount, ReplacedLiveNpcs.Count);
                return ReplacedLiveNpcs.Count > 0;
            }
        }
    }

    internal static long Version => System.Threading.Volatile.Read(ref _version);

    internal static void InvalidateNpcSnapshot() => System.Threading.Interlocked.Increment(ref _version);

    private static void Add(ActorIdentity identity)
    {
        var key = StoreKey(identity);
        lock (Sync)
        {
            bool replacedChanged = ReplacedLiveNpcs.Remove(identity.Node);
            if (identity.Kind == ActorKind.Npc && Actors.TryGetValue(key, out var previous)
                && previous.Node != identity.Node && GodotObject.IsInstanceValid(previous.Node))
            {
                replacedChanged |= ReplacedLiveNpcs.Add(previous.Node);
            }
            if (replacedChanged)
                System.Threading.Volatile.Write(ref _replacedLiveNpcCount, ReplacedLiveNpcs.Count);
            Actors[key] = identity;
            if (identity.Kind == ActorKind.Player) Player = identity;
            System.Threading.Interlocked.Increment(ref _version);
        }
        Registered?.Invoke(identity);
    }

    private static void RemoveIdentity(ActorIdentity identity)
    {
        var key = StoreKey(identity);
        bool removed = false;
        lock (Sync)
        {
            if (ReplacedLiveNpcs.Remove(identity.Node))
                System.Threading.Volatile.Write(ref _replacedLiveNpcCount, ReplacedLiveNpcs.Count);
            if (Actors.TryGetValue(key, out var current) && ReferenceEquals(current, identity))
            {
                Actors.TryRemove(key, out _);
                System.Threading.Interlocked.Increment(ref _version);
                removed = true;
            }
            if (ReferenceEquals(Player, identity))
                Player = null;
        }
        if (removed) Unregistered?.Invoke(identity);
    }
}
