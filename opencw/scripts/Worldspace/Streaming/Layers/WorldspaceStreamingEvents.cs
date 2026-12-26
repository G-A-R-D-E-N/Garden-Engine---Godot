using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class WorldspaceStreamingEvents
{
    private readonly StreamingSettle _settleState = new();
    private readonly List<Aabb> _hlodArrivals = new();

    public bool SettledNow => _settleState.Settled;

    public void BeginLoad() => _settleState.BeginLoad();

    public void TickEvents(
        HlodStreamingLayer hlodLayer,
        int cellWorkCount,
        int terrainWorkCount,
        bool waterLoading,
        Action<IReadOnlyList<Aabb>>? onHlodArrivals,
        Action<bool>? onSettled)
    {
        if (hlodLayer.Renderer is { } hlod && hlod.Arrivals.Count > 0)
        {
            _hlodArrivals.Clear();
            foreach (var fo4 in hlod.Arrivals)
            {
                var (min, max) = StreamingSettle.SceneBounds(fo4, WorldScale.Fo4ToGodot);
                var at = new Vector3((float)min.X, (float)min.Y, (float)min.Z);
                _hlodArrivals.Add(new Aabb(at, new Vector3((float)max.X, (float)max.Y, (float)max.Z) - at));
            }
            hlod.Arrivals.Clear();
            onHlodArrivals?.Invoke(_hlodArrivals);
        }
        var work = new StreamingWork(
            cellWorkCount,
            !hlodLayer.Opening && (hlodLayer.Renderer?.AtRest ?? true),
            hlodLayer.FullFadesRunning + hlodLayer.RetiringScenes,
            terrainWorkCount,
            waterLoading);
        var edge = _settleState.Update(work);
        if (edge != SettleEdge.None) onSettled?.Invoke(edge == SettleEdge.SettledAfterLoad);
    }
}
