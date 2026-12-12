using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Papyrus.Host;

public sealed class DroppedControlLayers
{
    private (RadicleScriptHost?, int) _source;
    private HashSet<string> _held = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Find(RadicleScriptHost host, IEnumerable<string> liveLayers)
    {
        if (!liveLayers.Any(IsScriptLayer)) return [];
        HashSet<string> held;
        try
        {
            held = host.CaptureState().Engine.Select(handle => handle.Identity).Where(IsScriptLayer).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception refusal) when (refusal is InvalidOperationException or KeyNotFoundException)
        {
            return [];
        }
        var source = (host, host.StateRestores);
        var dropped = _source == source ? _held.Where(id => !held.Contains(id)).ToArray() : [];
        (_source, _held) = (source, held);
        return dropped;
    }

    private static bool IsScriptLayer(string id) => id.StartsWith("InputEnableLayer:", StringComparison.OrdinalIgnoreCase);
}
