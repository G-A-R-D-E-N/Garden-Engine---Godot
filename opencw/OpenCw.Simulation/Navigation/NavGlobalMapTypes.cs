using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Navigation;

public sealed record NavGlobalNavmeshInfo(
    string Navmesh,
    string? Cell,
    string? Worldspace,
    float X,
    float Y,
    float Z,
    IReadOnlyList<string> Edges,
    IReadOnlyList<string> PreferredEdges,
    IReadOnlyList<string> Doors);

public sealed record NavGlobalCellInfo(
    string Cell,
    string? Worldspace,
    int? GridX,
    int? GridY,
    IReadOnlyList<string> Navmeshes,
    IReadOnlyList<string> Doors);

public sealed record NavGlobalConnection(string From, string To, string? Door, bool Preferred);

public readonly record struct NavGlobalBounds(float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ);

public sealed record NavGlobalMapData(
    IReadOnlyList<NavGlobalNavmeshInfo> Navmeshes,
    IReadOnlyList<IReadOnlyList<string>> PreferredPaths,
    IReadOnlyList<NavGlobalCellInfo> Cells,
    IReadOnlyList<string> Skipped);
