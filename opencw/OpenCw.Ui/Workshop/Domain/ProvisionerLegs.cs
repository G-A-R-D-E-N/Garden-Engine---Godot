using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed class ProvisionerLegs
{
    private readonly Dictionary<string, string> _heading = new(StringComparer.Ordinal);

    public static ProvisionerLegs Current { get; } = new();

    public string? Destination(string settlerId, RouteInfo? route, Func<string, double?> distanceTo, double arriveMeters)
    {
        ArgumentNullException.ThrowIfNull(distanceTo);
        if (route is null || string.IsNullOrWhiteSpace(settlerId))
        {
            Forget(settlerId);
            return null;
        }
        if (_heading.TryGetValue(settlerId, out var held) && Other(route, held) is { } far)
            return distanceTo(held) is { } left && left <= arriveMeters ? Remember(settlerId, far) : held;
        if (distanceTo(route.EndA) is not { } toA || distanceTo(route.EndB) is not { } toB) return null;
        return Remember(settlerId, toA <= toB ? route.EndB : route.EndA);
    }

    public void Forget(string settlerId)
    {
        if (settlerId is not null) _heading.Remove(settlerId);
    }

    public void Clear() => _heading.Clear();

    private string Remember(string settlerId, string end)
    {
        _heading[settlerId] = end;
        return end;
    }

    private static string? Other(RouteInfo route, string end) =>
        string.Equals(end, route.EndA, StringComparison.Ordinal) ? route.EndB
        : string.Equals(end, route.EndB, StringComparison.Ordinal) ? route.EndA
        : null;
}
