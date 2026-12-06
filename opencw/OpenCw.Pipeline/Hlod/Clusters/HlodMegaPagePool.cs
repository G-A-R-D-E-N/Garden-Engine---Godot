using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Hlod;

public sealed class HlodMegaTileSlot
{
    public HlodMegaPagePool? Pool;
    public int VertexStart;
    public int VertexCount;
    public int IndexStart;
    public int IndexCount;
    public int ClusterStart;
    public int ClusterCount;
    public int TileSlot;
    public bool Active;
    public ulong LastActiveFrame;
    public Action? OnEvict;
}

public sealed class HlodMegaPagePool
{
    private readonly HlodRangeAllocator _vertexAlloc;
    private readonly HlodRangeAllocator _indexAlloc;
    private readonly HlodRangeAllocator _clusterAlloc;
    private readonly Stack<int> _freeTileSlots;
    private readonly List<HlodMegaTileSlot> _slots = new();
    private readonly int _maxTiles;
    private int _nextTileSlot;
    private ulong _frameClock;

    public int LiveTiles { get; private set; }
    public int EvictedTiles { get; private set; }
    public int UsedVertices => _vertexAlloc.Used;
    public int UsedIndices => _indexAlloc.Used;
    public int UsedClusters => _clusterAlloc.Used;
    public int ClusterHighWater => _clusterAlloc.HighWater;

    public HlodMegaPagePool(int maxVertices, int maxIndices, int maxClusters, int maxTiles)
    {
        _vertexAlloc = new HlodRangeAllocator(maxVertices);
        _indexAlloc = new HlodRangeAllocator(maxIndices);
        _clusterAlloc = new HlodRangeAllocator(maxClusters);
        _freeTileSlots = new Stack<int>(maxTiles);
        _maxTiles = maxTiles;
    }

    public bool NeedsEviction(int needVerts, int needIndices, int needClusters) =>
        _vertexAlloc.LargestFree < needVerts
        || _indexAlloc.LargestFree < needIndices
        || _clusterAlloc.LargestFree < needClusters
        || (_freeTileSlots.Count == 0 && _nextTileSlot >= _maxTiles);

    public HlodMegaTileSlot? TryAllocate(int verts, int indices, int clusters, bool active, Action? onEvict)
    {
        if (!TryAllocateTileSlot(out int tileSlot)) return null;
        if (!_vertexAlloc.TryAllocate(verts, out int vStart)) { _freeTileSlots.Push(tileSlot); return null; }
        if (!_indexAlloc.TryAllocate(indices, out int iStart)) { _vertexAlloc.Free(vStart, verts); _freeTileSlots.Push(tileSlot); return null; }
        if (!_clusterAlloc.TryAllocate(clusters, out int cStart))
        {
            _indexAlloc.Free(iStart, indices);
            _vertexAlloc.Free(vStart, verts);
            _freeTileSlots.Push(tileSlot);
            return null;
        }
        var slot = new HlodMegaTileSlot
        {
            Pool = this,
            VertexStart = vStart,
            VertexCount = verts,
            IndexStart = iStart,
            IndexCount = indices,
            ClusterStart = cStart,
            ClusterCount = clusters,
            TileSlot = tileSlot,
            Active = active,
            LastActiveFrame = ++_frameClock,
            OnEvict = onEvict,
        };
        _slots.Add(slot);
        LiveTiles++;
        return slot;
    }

    public bool SetActive(HlodMegaTileSlot slot, bool active)
    {
        if (slot.Pool != this || slot.Active == active) return false;
        slot.Active = active;
        if (active) slot.LastActiveFrame = ++_frameClock;
        return true;
    }

    public bool Remove(HlodMegaTileSlot slot)
    {
        if (slot.Pool != this) return false;
        slot.Pool = null;
        slot.Active = false;
        slot.OnEvict = null;
        _slots.Remove(slot);
        _clusterAlloc.Free(slot.ClusterStart, slot.ClusterCount);
        _indexAlloc.Free(slot.IndexStart, slot.IndexCount);
        _vertexAlloc.Free(slot.VertexStart, slot.VertexCount);
        _freeTileSlots.Push(slot.TileSlot);
        LiveTiles = Math.Max(0, LiveTiles - 1);
        return true;
    }

    public int EvictOldestInactive(int needVerts, int needIndices, int needClusters, Action<HlodMegaTileSlot>? onRemoved = null)
    {
        if (needVerts > _vertexAlloc.Capacity || needIndices > _indexAlloc.Capacity || needClusters > _clusterAlloc.Capacity) return 0;
        var victims = SelectEvictionVictims(needVerts, needIndices, needClusters);
        if (victims == null || victims.Count == 0) return 0;
        int evicted = 0;
        for (int i = 0; i < victims.Count; i++)
        {
            var victim = victims[i];
            if (victim.Pool != this) continue;
            var cb = victim.OnEvict;
            if (!Remove(victim)) continue;
            onRemoved?.Invoke(victim);
            cb?.Invoke();
            EvictedTiles++;
            evicted++;
        }
        return evicted;
    }

    private List<HlodMegaTileSlot>? SelectEvictionVictims(int needVerts, int needIndices, int needClusters)
    {
        var inactive = new List<HlodMegaTileSlot>();
        for (int i = 0; i < _slots.Count; i++)
            if (!_slots[i].Active) inactive.Add(_slots[i]);
        if (inactive.Count == 0) return null;
        inactive.Sort((a, b) => a.LastActiveFrame.CompareTo(b.LastActiveFrame));

        var vSim = _vertexAlloc.Clone();
        var iSim = _indexAlloc.Clone();
        var cSim = _clusterAlloc.Clone();
        int freeSlots = _freeTileSlots.Count + (_maxTiles - _nextTileSlot);
        var chosen = new List<HlodMegaTileSlot>();
        for (int i = 0; i < inactive.Count; i++)
        {
            if (freeSlots > 0 && vSim.LargestFree >= needVerts && iSim.LargestFree >= needIndices && cSim.LargestFree >= needClusters)
                return chosen;
            var h = inactive[i];
            vSim.Free(h.VertexStart, h.VertexCount);
            iSim.Free(h.IndexStart, h.IndexCount);
            cSim.Free(h.ClusterStart, h.ClusterCount);
            freeSlots++;
            chosen.Add(h);
        }
        return freeSlots > 0 && vSim.LargestFree >= needVerts && iSim.LargestFree >= needIndices && cSim.LargestFree >= needClusters
            ? chosen : null;
    }

    private bool TryAllocateTileSlot(out int slot)
    {
        if (_freeTileSlots.Count > 0) { slot = _freeTileSlots.Pop(); return true; }
        if (_nextTileSlot < _maxTiles) { slot = _nextTileSlot++; return true; }
        slot = -1;
        return false;
    }
}
