using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Navigation;

internal sealed class MutableNavGlobalNavmesh
{
    public MutableNavGlobalNavmesh(string key)
    {
        Key = key;
    }

    public string Key { get; }

    public string? Cell { get; set; }

    public string? Worldspace { get; set; }

    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    public bool HasLocation { get; set; }

    public HashSet<string> Edges { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Preferred { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Doors { get; } = new(StringComparer.OrdinalIgnoreCase);

    public NavGlobalNavmeshInfo Snapshot() => new(
        Key, Cell, Worldspace, X, Y, Z,
        Edges.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray(),
        Preferred.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray(),
        Doors.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray());
}

internal sealed class MutableNavGlobalCell
{
    public MutableNavGlobalCell(string key)
    {
        Key = key;
    }

    public string Key { get; }

    public string? Worldspace { get; set; }

    public int? GridX { get; set; }

    public int? GridY { get; set; }

    public HashSet<string> Navmeshes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Doors { get; } = new(StringComparer.OrdinalIgnoreCase);

    public NavGlobalCellInfo Snapshot() => new(
        Key, Worldspace, GridX, GridY,
        Navmeshes.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray(),
        Doors.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray());
}

internal sealed class NavGlobalBoundsAccumulator
{
    private float _minX;
    private float _minY;
    private float _minZ;
    private float _maxX;
    private float _maxY;
    private float _maxZ;
    private bool _any;

    public NavGlobalBounds? Result => _any ? new NavGlobalBounds(_minX, _minY, _minZ, _maxX, _maxY, _maxZ) : null;

    public void Include(MutableNavGlobalNavmesh entry)
    {
        if (!entry.HasLocation || !NavGlobalMapKeys.Finite(entry.X, entry.Y, entry.Z)) return;
        if (!_any)
        {
            Seed(entry);
            return;
        }
        Expand(entry);
    }

    private void Seed(MutableNavGlobalNavmesh entry)
    {
        _minX = _maxX = entry.X;
        _minY = _maxY = entry.Y;
        _minZ = _maxZ = entry.Z;
        _any = true;
    }

    private void Expand(MutableNavGlobalNavmesh entry)
    {
        _minX = Math.Min(_minX, entry.X);
        _minY = Math.Min(_minY, entry.Y);
        _minZ = Math.Min(_minZ, entry.Z);
        _maxX = Math.Max(_maxX, entry.X);
        _maxY = Math.Max(_maxY, entry.Y);
        _maxZ = Math.Max(_maxZ, entry.Z);
    }
}
