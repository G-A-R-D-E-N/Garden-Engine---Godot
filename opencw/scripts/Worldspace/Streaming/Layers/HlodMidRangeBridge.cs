using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth;

public sealed class HlodMidRangeBridge
{
    private static readonly HashSet<string> EligibleScratch = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> MatchedScratch = new(StringComparer.OrdinalIgnoreCase);
    private static bool? _enabledOverride;

    private readonly record struct SavedVisibilityRange(
        string FormKey,
        MeshInstance3D Mesh,
        ulong InstanceId,
        float RangeEnd,
        float RangeEndMargin,
        GeometryInstance3D.VisibilityRangeFadeModeEnum FadeMode);

    private readonly record struct PendingCell(Node3D CellRoot, double Fo4ToGodot);

    private readonly HlodMidRangeTracker _tracker = new();
    private readonly Dictionary<HlodOwner, List<SavedVisibilityRange>> _savedRanges = new();
    private readonly Dictionary<HlodOwner, PendingCell> _ownerCells = new();
    private readonly Dictionary<HlodOwner, PendingCell> _pendingCells = new();
    private readonly HashSet<ulong> _cappedMeshIds = new();
    private readonly List<HlodOwner> _pendingScratch = new();

    public static bool Enabled
    {
        get => _enabledOverride ?? !string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_HLOD_MIDRANGE_60M"), "0", StringComparison.Ordinal);
        set => _enabledOverride = value;
    }

    public int TrackedCount => _tracker.TrackedCount;
    public int HandedOverCount => _tracker.HandedOverCount;

    public int RegisterCell(Node3D? cellRoot, HlodRenderer? hlod, HlodOwner owner, double fo4ToGodot, Vector3? cameraGodot)
    {
        if (!Enabled || hlod == null || cellRoot == null || !GodotObject.IsInstanceValid(cellRoot)) return 0;
        var objects = hlod.Objects;
        var owned = hlod.ObjectsOf(owner);
        if (owned.Count == 0) return 0;

        var eligible = EligibleScratch;
        var matched = MatchedScratch;
        eligible.Clear();
        matched.Clear();
        var cellInfo = new PendingCell(cellRoot, fo4ToGodot);
        _ownerCells[owner] = cellInfo;
        bool anyNonResidentEligible = CollectResidentEligibleFormKeys(hlod, objects, owned, fo4ToGodot, eligible);
        if (anyNonResidentEligible) _pendingCells[owner] = cellInfo;
        else _pendingCells.Remove(owner);
        if (eligible.Count == 0) return 0;

        var (rangeEnd, fadeMargin) = HlodMidRangeHandover.FullMeshVisibilityRange(
            _tracker.HandoverDistanceMetres, _tracker.CrossfadeMarginMetres);

        var saved = new List<SavedVisibilityRange>();
        try
        {
            HlodNearRingRetention.WalkEligibleStaticMeshes(cellRoot, eligible, (activeFk, mi) =>
                TryCapStaticMesh(activeFk, mi, matched, saved, rangeEnd, fadeMargin));
            if (matched.Count == 0)
            {
                RestoreSaved(saved, _cappedMeshIds);
                return 0;
            }
            if (!_savedRanges.TryGetValue(owner, out var ownerSaved))
            {
                ownerSaved = new List<SavedVisibilityRange>(saved.Count);
                _savedRanges[owner] = ownerSaved;
            }
            ownerSaved.AddRange(saved);
            Vec3d? cam = cameraGodot.HasValue ? new Vec3d(cameraGodot.Value.X, cameraGodot.Value.Y, cameraGodot.Value.Z) : null;
            var ctx = new HlodMidRangeRegisterContext(objects, owned, matched, fo4ToGodot, hlod.Frame, cam);
            return _tracker.RegisterOwner(owner, in ctx, (obj, handedOver) =>
                hlod.SetObjectFullAvailable(obj, !handedOver, immediate: true), mergeExisting: true);
        }
        finally
        {
            eligible.Clear();
            matched.Clear();
        }
    }

    public int Update(HlodRenderer? hlod, Vector3 cameraGodot, bool force = false)
    {
        if (!Enabled || hlod == null) return 0;
        if (_pendingCells.Count > 0) RetryPendingCells(hlod, cameraGodot);
        if (_tracker.TrackedCount == 0) return 0;
        var cam = new Vec3d(cameraGodot.X, cameraGodot.Y, cameraGodot.Z);
        return _tracker.Update(
            cam,
            (obj, handedOver) => hlod.SetObjectFullAvailable(obj, !handedOver),
            force,
            hlod.HasResidentProxy,
            (owner, obj) => HandleProxyWithdrawn(hlod, owner, obj));
    }

    public void UnregisterOwner(HlodOwner owner)
    {
        _pendingCells.Remove(owner);
        _ownerCells.Remove(owner);
        if (_savedRanges.Remove(owner, out var saved))
            for (int i = 0; i < saved.Count; i++) _cappedMeshIds.Remove(saved[i].InstanceId);
        _tracker.UnregisterOwner(owner);
    }

    public void Clear()
    {
        _pendingCells.Clear();
        _ownerCells.Clear();
        foreach (var saved in _savedRanges.Values)
            RestoreSaved(saved, _cappedMeshIds);
        _savedRanges.Clear();
        _cappedMeshIds.Clear();
        _tracker.Clear();
    }

    private void HandleProxyWithdrawn(HlodRenderer hlod, HlodOwner owner, int obj)
    {
        var formKeys = hlod.Objects.FormKeys;
        string? fk = obj >= 0 && obj < formKeys.Length ? formKeys[obj] : null;
        if (!string.IsNullOrEmpty(fk) && _savedRanges.TryGetValue(owner, out var saved))
        {
            for (int i = saved.Count - 1; i >= 0; i--)
            {
                var entry = saved[i];
                if (!string.Equals(entry.FormKey, fk, StringComparison.OrdinalIgnoreCase)) continue;
                RestoreEntry(in entry, _cappedMeshIds);
                saved.RemoveAt(i);
            }
            if (saved.Count == 0) _savedRanges.Remove(owner);
        }
        if (_ownerCells.TryGetValue(owner, out var cell) && GodotObject.IsInstanceValid(cell.CellRoot))
            _pendingCells[owner] = cell;
    }

    private void RetryPendingCells(HlodRenderer hlod, Vector3 cameraGodot)
    {
        _pendingScratch.Clear();
        foreach (var owner in _pendingCells.Keys) _pendingScratch.Add(owner);
        for (int i = 0; i < _pendingScratch.Count; i++)
        {
            var owner = _pendingScratch[i];
            if (!_pendingCells.TryGetValue(owner, out var pending)) continue;
            if (!GodotObject.IsInstanceValid(pending.CellRoot))
            {
                _pendingCells.Remove(owner);
                continue;
            }
            RegisterCell(pending.CellRoot, hlod, owner, pending.Fo4ToGodot, cameraGodot);
        }
        _pendingScratch.Clear();
    }

    private static void RestoreSaved(List<SavedVisibilityRange> saved, HashSet<ulong> cappedMeshIds)
    {
        for (int i = 0; i < saved.Count; i++)
            RestoreEntry(saved[i], cappedMeshIds);
    }

    private static void RestoreEntry(in SavedVisibilityRange entry, HashSet<ulong> cappedMeshIds)
    {
        cappedMeshIds.Remove(entry.InstanceId);
        if (!GodotObject.IsInstanceValid(entry.Mesh)) return;
        entry.Mesh.VisibilityRangeEnd = entry.RangeEnd;
        entry.Mesh.VisibilityRangeEndMargin = entry.RangeEndMargin;
        entry.Mesh.VisibilityRangeFadeMode = entry.FadeMode;
    }

    private bool CollectResidentEligibleFormKeys(
        HlodRenderer hlod,
        HlodObjectTable objects,
        IReadOnlyList<int> owned,
        double fo4ToGodot,
        HashSet<string> eligible)
    {
        bool anyNonResident = false;
        for (int i = 0; i < owned.Count; i++)
        {
            int obj = owned[i];
            if (_tracker.Contains(obj) || !HlodMidRangeHandover.IsEligible(objects, obj, fo4ToGodot)) continue;
            string fk = objects.FormKeys[obj];
            if (string.IsNullOrEmpty(fk)) continue;
            if (hlod.HasResidentProxy(obj)) eligible.Add(fk);
            else anyNonResident = true;
        }
        return anyNonResident;
    }

    private void TryCapStaticMesh(
        string activeFk,
        MeshInstance3D mi,
        HashSet<string> matchedFormKeys,
        List<SavedVisibilityRange> savedRanges,
        float rangeEnd,
        float fadeMargin)
    {
        ulong id = mi.GetInstanceId();
        if (_cappedMeshIds.Contains(id)) return;
        if (mi.VisibilityRangeEnd > 0f && mi.VisibilityRangeEnd <= rangeEnd) return;
        _cappedMeshIds.Add(id);
        savedRanges.Add(new SavedVisibilityRange(activeFk, mi, id, mi.VisibilityRangeEnd, mi.VisibilityRangeEndMargin, mi.VisibilityRangeFadeMode));
        mi.VisibilityRangeEnd = rangeEnd;
        mi.VisibilityRangeEndMargin = fadeMargin;
        mi.VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self;
        matchedFormKeys.Add(activeFk);
    }
}
