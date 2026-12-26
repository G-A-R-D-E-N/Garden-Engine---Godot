using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Hlod;

namespace OpenCommonwealth.Services.Worldspace;

internal sealed class CellResidency
{
    internal enum SlotState { Queued, Loading, Resident }

    internal sealed class Slot
    {
        public SlotState State;
        public int Epoch;
        public string ResPath = "";
        public bool IsPersistent;
        public Vector2I Key;
        public PackedScene? Loaded;
        public Node3D? Root;
        public bool HasTerrain;
        public MeshInstance3D? TerrainMesh;
        public bool TerrainGiAlbedo;
        public bool TerrainRayOnly;
        public GeometryInstance3D.ShadowCastingSetting TerrainCast;
        public StaticBody3D? TerrainBody;
        public bool EvictMarked;
        public bool Requeued;
        public bool PendingFallback;
        public int ThreadedRetries;
        public bool PriorityRefused;
        public ResourceLoader.ThreadLoadStatus? FallbackStatus;
        public ResourceLoader.CacheMode CacheMode;
        public HlodGeometry? HlodGeometry;
        public LiveCellBuild? LiveBuild;
        public bool LiveBuildAttempted;
    }

    internal sealed class MapLead<TNode>
    {
        private readonly List<(TNode Node, float End, float Margin)> _ranges = new();
        private readonly List<Slot> _slots = new();

        internal Vector2I? Home { get; private set; }

        internal bool Active => Home != null;

        internal void Enter(Vector2I home) => Home = home;

        internal void Hold(TNode node, float end, float margin) => _ranges.Add((node, end, margin));

        internal void Track(Slot slot) => _slots.Add(slot);

        internal void Forget()
        {
            _ranges.Clear();
            _slots.Clear();
        }

        internal Vector2I? Leave(CellResidency cells, System.Action<TNode, float, float> restore, System.Action<Slot> retire)
        {
            var home = Home;
            Home = null;
            foreach (var (node, end, margin) in _ranges) restore(node, end, margin);
            foreach (var slot in _slots)
                if (cells.IsLive(slot)) retire(slot);
            Forget();
            return home;
        }
    }

    internal bool IsLive(Slot slot) =>
        (slot.IsPersistent ? Persistent : Cells).TryGetValue(slot.Key, out var live) && ReferenceEquals(live, slot);

    internal readonly Dictionary<Vector2I, Slot> Cells = new();
    internal readonly Dictionary<Vector2I, Slot> Persistent = new();
    internal readonly PriorityQueue<Slot, int> LoadQueue = new();
    internal readonly Queue<Slot> ReadyQueue = new();
    internal readonly List<Slot> Inflight = new();
    internal readonly Queue<Slot> EvictQueue = new();

    internal void Refresh(Dictionary<Vector2I, Slot> slots, Vector2I key, int epoch)
    {
        if (!slots.TryGetValue(key, out var slot)) return;
        slot.EvictMarked = false;
        slot.Epoch = epoch;
    }

    internal void EnsureQueued(Dictionary<Vector2I, Slot> slots, Vector2I key, string path, bool persistent, int distance, int epoch)
    {
        if (slots.ContainsKey(key)) return;
        var slot = new Slot { State = SlotState.Queued, Epoch = epoch, ResPath = path, IsPersistent = persistent, Key = key };
        slots[key] = slot;
        LoadQueue.Enqueue(slot, distance);
    }

    internal void MarkEvictions(Dictionary<Vector2I, Slot> slots, Vector2I cell, bool persistent, int bucketSize, int radius, int hysteresis, Vector2I? keep = null)
    {
        foreach (var slot in slots.Values)
        {
            if (slot.State != SlotState.Resident) continue;
            if (StreamRing.Evicts(slot.Key, cell, persistent, bucketSize, radius, hysteresis)
                && (keep is not { } home || StreamRing.Evicts(slot.Key, home, persistent, bucketSize, radius, hysteresis)))
            {
                if (!slot.EvictMarked) { slot.EvictMarked = true; EvictQueue.Enqueue(slot); }
            }
            else slot.EvictMarked = false;
        }
    }
}

internal sealed class HlodGeometry
{
    public int Generation;
    public Node3D? Root;
    public readonly List<Rid> Instances = new();
    public readonly List<int> Objects = new();
}
