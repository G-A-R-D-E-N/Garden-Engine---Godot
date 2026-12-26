using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Terrain;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth.Services;

public sealed class WorldspaceDetailFootprints
{
    public const int NeighbourCells = 2;
    private const int CachedCells = 256;

    private const double LargeModelFo4 = 256;
    private const double TrunkHalfWidth = 40;
    private const double DoorClearance = 96;

    private static readonly string[] SkippedModelFolders =
        { @"markers\", @"effects\", @"sky\", @"lod\", @"landscape\plants\", @"landscape\grass\", @"water\", @"workshop\workshopborder" };
    private static readonly string[] RoadModelFolders =
        { @"landscape\roads\", @"landscape\sidewalks\", @"landscape\rrtracks\" };

    public readonly record struct Placed(Footprint Footprint, double MinX, double MinY, double MaxX, double MaxY)
    {
        public bool Reaches(int gridX, int gridY)
        {
            const double cell = TerrainLodConstants.CellSizeFo4;
            double x0 = gridX * cell, y0 = gridY * cell;
            return MinX <= x0 + cell && MaxX >= x0 && MinY <= y0 + cell && MaxY >= y0;
        }
    }

    private readonly record struct Box(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);

    private sealed class Shape
    {
        public string? Skip;
        public FootprintKind Kind;
        public Box Box;
        public FootprintColumns? Columns;
        public bool Door;
        public Member[]? Members;
    }

    private readonly record struct Member(Shape Shape, float X, float Y, float Z, float Rx, float Ry, float Rz, float Scale);

    private sealed record BakedMesh(bool Baked, FootprintColumns? Columns);

    private readonly FormKey _worldspace;
    private readonly string _meshesDirRes;
    private readonly Func<double, double, double> _terrainHeight;

    private Dictionary<(int X, int Y), FormKey>? _cells;
    private readonly Dictionary<(int X, int Y), List<RadicleRecord>> _persistentRefs = new();
    private readonly Dictionary<(int X, int Y), List<Placed>> _cellFootprints = new();
    private readonly Queue<(int X, int Y)> _cacheOrder = new();
    public const long MaxColumnTriangleBytes = 64L << 20;
    public const int MaxColumnTriangleArrayLength = 16_384 * 9;

    private readonly Dictionary<FormKey, Shape> _shapes = new();
    private readonly Dictionary<string, BakedMesh> _meshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FootprintColumns, double[]> _columnTriangles = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<(FootprintColumns Columns, long Bytes)> _columnTriangleOrder = new();
    private long _columnTriangleBytes;

    public int CachedColumnTriangleCount => _columnTriangles.Count;
    public long CachedColumnTriangleBytes => _columnTriangleBytes;

    public void ClearColumnTriangles()
    {
        _columnTriangles.Clear();
        _columnTriangleOrder.Clear();
        _columnTriangleBytes = 0;
    }

    public void CacheColumnTriangles(FootprintColumns cols, double[] triArray)
    {
        if (triArray.Length > MaxColumnTriangleArrayLength)
            return;
        long bytes = (long)triArray.Length * sizeof(double);
        while (_columnTriangleBytes + bytes > MaxColumnTriangleBytes && _columnTriangleOrder.Count > 0)
        {
            var (evict, evictBytes) = _columnTriangleOrder.Dequeue();
            if (_columnTriangles.Remove(evict)) _columnTriangleBytes -= evictBytes;
        }
        if (_columnTriangles.TryAdd(cols, triArray))
        {
            _columnTriangleOrder.Enqueue((cols, bytes));
            _columnTriangleBytes += bytes;
        }
    }

    public int MasksAsked { get; private set; }
    public int MasksWritten { get; private set; }
    public int CellsWalked { get; private set; }
    public int RefsWalked { get; private set; }
    public int PersistentRefs { get; private set; }
    public int FootprintsBeyondNeighbours { get; private set; }
    public int MaxReachCells { get; private set; }
    public int MeshesLoaded { get; private set; }
    public int RadicleMeshes { get; private set; }
    private readonly int[] _byKind = new int[4];
    private int _withColumns;
    private readonly Dictionary<string, int> _skipped = new();
    private readonly Stopwatch _indexTime = new(), _walkTime = new(), _meshTime = new(), _rasterTime = new();

    public WorldspaceDetailFootprints(FormKey worldspace, string meshesDirRes, Func<double, double, double> terrainHeight)
    {
        _worldspace = worldspace;
        _meshesDirRes = meshesDirRes.TrimEnd('/');
        _terrainHeight = terrainHeight;
    }

    internal Action<string, Action<Node>>? LoadMeshRoot { get; set; }

    public byte[]? MaskFor(int gridX, int gridY)
    {
        MasksAsked++;
        EnsureIndex();
        var found = new List<Footprint>();
        for (int dy = -NeighbourCells; dy <= NeighbourCells; dy++)
            for (int dx = -NeighbourCells; dx <= NeighbourCells; dx++)
                foreach (var p in CellFootprints(gridX + dx, gridY + dy))
                    if (p.Reaches(gridX, gridY)) found.Add(p.Footprint);
        if (found.Count == 0) return null;
        _rasterTime.Start();
        var request = new DetailMaskBakeRequest(
            gridX, gridY, found, _terrainHeight,
            _columnTriangles.Count > 0 ? _columnTriangles : null);
        var nativeMask = GardenDetailMaskBridge.TryBake(request, out bool allUnmasked);
        var mask = nativeMask ?? DetailMask.Rasterise(gridX, gridY, found, _terrainHeight);
        _rasterTime.Stop();
        if ((nativeMask != null && allUnmasked) || (nativeMask == null && Array.TrueForAll(mask, b => b == 255))) return null;
        MasksWritten++;
        return mask;
    }

    public string Summary
    {
        get
        {
            var skipped = string.Join(", ", _skipped.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"));
            return $"Detail masks: {MasksWritten} of {MasksAsked} cell(s) masked. Index {_indexTime.Elapsed.TotalSeconds:F1} s " +
                   $"({PersistentRefs} persistent refs); walked {CellsWalked} cell(s), {RefsWalked} ref(s) in " +
                   $"{_walkTime.Elapsed.TotalSeconds:F1} s, of which {MeshesLoaded} baked meshes loaded ({RadicleMeshes} from Radicle NIF) in " +
                   $"{_meshTime.Elapsed.TotalSeconds:F1} s; rasterised in {_rasterTime.Elapsed.TotalSeconds:F1} s. " +
                   $"Footprints: object {_byKind[0]}, road {_byKind[1]}, door {_byKind[2]}, decal {_byKind[3]} " +
                   $"({_withColumns} from meshes); {FootprintsBeyondNeighbours} reach past the neighbouring cells " +
                   $"(the farthest {MaxReachCells} cell(s) from where it is placed). " +
                   $"Skipped: {(skipped.Length > 0 ? skipped : "none")}.";
        }
    }

    private static RadicleEnvironment Env => GameLoader.Records.Environment;

    private void EnsureIndex()
    {
        if (_cells != null) return;
        _indexTime.Start();
        var env = Env;
        var topCell = WorldspaceService.TopCellKey(env, _worldspace);
        _cells = WorldspaceService.ExteriorGrid(env, _worldspace, topCell);

        if (topCell is { } persistentCell)
            foreach (var child in env.CellChildren(persistentCell))
            {
                if (env.Info(child.Record).Signature != "REFR" || env.PlacedReference(child.Record).Position is not { } pos) continue;
                var at = (CellOf(pos.X), CellOf(pos.Y));
                if (!_persistentRefs.TryGetValue(at, out var list)) _persistentRefs[at] = list = new();
                list.Add(child.Record);
                PersistentRefs++;
            }
        _indexTime.Stop();
    }

    private static int CellOf(double fo4) => (int)Math.Floor(fo4 / TerrainLodConstants.CellSizeFo4);

    private List<Placed> CellFootprints(int gridX, int gridY)
    {
        if (_cellFootprints.TryGetValue((gridX, gridY), out var cached)) return cached;
        _walkTime.Start();
        var list = new List<Placed>();
        if (_cells!.TryGetValue((gridX, gridY), out var cell))
        {
            CellsWalked++;
            foreach (var child in Env.CellChildren(cell)) AddRef(child.Record, list);
        }
        if (_persistentRefs.TryGetValue((gridX, gridY), out var persistent))
            foreach (var r in persistent) AddRef(r, list);
        foreach (var p in list)
        {
            int reach = Math.Max(Math.Max(gridX - CellOf(p.MinX), CellOf(p.MaxX) - gridX),
                                 Math.Max(gridY - CellOf(p.MinY), CellOf(p.MaxY) - gridY));
            MaxReachCells = Math.Max(MaxReachCells, reach);
            if (reach > NeighbourCells) FootprintsBeyondNeighbours++;
        }
        _cellFootprints[(gridX, gridY)] = list;
        _cacheOrder.Enqueue((gridX, gridY));
        while (_cacheOrder.Count > CachedCells) _cellFootprints.Remove(_cacheOrder.Dequeue());
        _walkTime.Stop();
        return list;
    }

    private void AddRef(RadicleRecord record, List<Placed> into)
    {
        RefsWalked++;
        var env = Env;
        if (env.Info(record).Signature != "REFR") { Skip("not an object"); return; }
        var po = env.PlacedReference(record);
        if (po.Position is not { } pos || po.Rotation is not { } rot) { Skip("not an object"); return; }
        if (po.Primitive != null) { Skip("primitive"); return; }
        var shape = ShapeOf(po.Base);
        if (shape.Skip != null) { Skip(shape.Skip); return; }

        float scale = po.Scale ?? 1f;
        if (scale <= 0f) scale = 1f;
        var basis = CellTscnWriter.PlacementBasis(rot.X, rot.Y, rot.Z, scale);
        var origin = (X: (double)pos.X, Y: (double)pos.Y, Z: (double)pos.Z);

        if (shape.Members == null)
        {
            bool door = shape.Door || po.Teleport is { Door: not null };
            Add(shape, basis, origin, scale, door, into);
            return;
        }
        foreach (var m in shape.Members)
        {
            var offset = ToFo4(basis * ToGodot(m.X, m.Y, m.Z));
            var memberBasis = basis * CellTscnWriter.PlacementBasis(m.Rx, m.Ry, m.Rz, m.Scale);
            float memberScale = m.Scale <= 0f ? 1f : m.Scale;
            Add(m.Shape, memberBasis, (origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z), scale * memberScale,
                m.Shape.Door, into);
        }
    }

    private void Add(Shape shape, Basis basis, (double X, double Y, double Z) origin, double scale, bool door, List<Placed> into)
    {
        var b = shape.Box;
        var kind = shape.Kind;
        var columns = shape.Columns;
        if (door)
        {
            kind = FootprintKind.Door;
            columns = null;
            double widen = DoorClearance / scale;
            if (b.MaxX - b.MinX <= b.MaxY - b.MinY) b = b with { MinX = b.MinX - widen, MaxX = b.MaxX + widen };
            else b = b with { MinY = b.MinY - widen, MaxY = b.MaxY + widen };
        }
        var f = Footprint.FromLocalToWorld(Fo4Linear(basis), origin.X, origin.Y, origin.Z,
                                           b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ, kind) with { Columns = columns };
        var (minX, minY, maxX, maxY) = DetailMask.ReachBounds(f);
        into.Add(new Placed(f, minX, minY, maxX, maxY));
        _byKind[(int)kind]++;
        if (columns != null) _withColumns++;
    }

    private void Skip(string reason) => _skipped[reason] = _skipped.GetValueOrDefault(reason) + 1;

    private static readonly Shape Unresolved = new() { Skip = "unresolved base" };

    private Shape ShapeOf(FormKey? key)
    {
        if (key is not { } k) return Unresolved;
        if (_shapes.TryGetValue(k, out var shape)) return shape;
        shape = Env.Winner(k) is { } rec ? Classify(rec) : Unresolved;
        _shapes[k] = shape;
        return shape;
    }

    private Shape Classify(RadicleRecord rec)
    {
        var env = Env;
        var info = env.Info(rec);
        switch (info.Signature)
        {
            case "IDLM" or "SOUN" or "ASPC" or "BNDS":
                return new Shape { Skip = "marker or spline" };
            case "SCOL":
                return Collection(rec);
            case "TXST":
                return Decal(env.TextureSet(rec), info.Bounds);
        }

        var model = ModelPathResolver.PrimaryModelPath(env, rec);
        if (string.IsNullOrWhiteSpace(model)) return new Shape { Skip = "no model" };
        var folder = model.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        if (folder.StartsWith(@"meshes\", StringComparison.Ordinal)) folder = folder[7..];
        if (SkippedModelFolders.Any(f => folder.StartsWith(f, StringComparison.Ordinal)))
            return new Shape { Skip = "skipped model folder" };

        bool road = RoadModelFolders.Any(f => folder.StartsWith(f, StringComparison.Ordinal));
        bool tree = folder.StartsWith(@"landscape\trees\", StringComparison.Ordinal) || info.Signature == "TREE";
        bool door = info.Signature == "DOOR";
        var kind = road ? FootprintKind.Road : FootprintKind.Object;

        Box? obnd = null;
        if (info.Bounds is { } ob && ob != default)
            obnd = new Box(Math.Min(ob.MinX, ob.MaxX), Math.Min(ob.MinY, ob.MaxY), Math.Min(ob.MinZ, ob.MaxZ),
                           Math.Max(ob.MinX, ob.MaxX), Math.Max(ob.MinY, ob.MaxY), Math.Max(ob.MinZ, ob.MaxZ));

        bool large = obnd is { } o && Math.Max(o.MaxX - o.MinX, o.MaxY - o.MinY) >= LargeModelFo4;
        if (obnd == null || (!door && (large || road || tree)))
        {
            var mesh = MeshOf(model);
            if (mesh.Baked && mesh.Columns == null) return new Shape { Skip = "no render geometry" };
            if (mesh.Columns is { } c)
                return new Shape
                {
                    Kind = kind,
                    Box = new Box(c.MinX, c.MinY, c.MinZ, c.MaxX, c.MaxY, c.MaxZ),
                    Columns = door ? null : c,
                    Door = door,
                };
        }
        if (obnd is not { } box) return new Shape { Skip = "no bounds" };
        if (tree) box = new Box(-TrunkHalfWidth, -TrunkHalfWidth, box.MinZ, TrunkHalfWidth, TrunkHalfWidth, box.MaxZ);
        return new Shape { Kind = kind, Box = box, Door = door };
    }

    private Shape Collection(RadicleRecord scol)
    {
        var members = new List<Member>();
        foreach (var part in Env.StaticCollection(scol))
        {
            if (part.Static == null) continue;
            var shape = ShapeOf(part.Static);
            if (shape.Skip != null || shape.Members != null) continue;
            foreach (var p in part.Placements)
                members.Add(new Member(shape, p.Position.X, p.Position.Y, p.Position.Z, p.Rotation.X, p.Rotation.Y, p.Rotation.Z, p.Scale));
        }
        return members.Count > 0 ? new Shape { Members = members.ToArray() } : new Shape { Skip = "empty SCOL" };
    }

    private static Shape Decal(Radicle.Interop.TextureSetInfo txst, Radicle.Interop.Bounds? bounds)
    {
        if (string.IsNullOrWhiteSpace(txst.Textures[0]) && string.IsNullOrWhiteSpace(txst.Material))
            return new Shape { Skip = "no model" };
        var b = bounds ?? default;
        float bw = Math.Abs(b.MaxX - b.MinX), bh = Math.Abs(b.MaxY - b.MinY);
        float? w = null, h = null;
        if (bw > 0.01f && bh > 0.01f) { w = bw; h = bh; }
        else if (txst.Decal.Count >= 3) { w = txst.Decal[0]; h = txst.Decal[2]; }
        double hw = Math.Max(1f, w ?? 64f) / 2, hh = Math.Max(1f, h ?? 64f) / 2;
        return new Shape { Kind = FootprintKind.Decal, Box = new Box(-hw, -hh, 0, hw, hh, 0) };
    }

    private BakedMesh MeshOf(string model)
    {
        var path = PlacedModels.BakedTscnPath(model, _meshesDirRes);
        if (_meshes.TryGetValue(path, out var cached)) return cached;
        _meshTime.Start();
        var mesh = new BakedMesh(false, null);
        try
        {
            BakedMesh FromTriangles(double[] triArray)
            {
                MeshesLoaded++;
                var cols = FootprintColumns.FromTriangles(triArray);
                if (cols != null && GardenDetailMaskBridge.SupportsBakeDetailMask())
                    CacheColumnTriangles(cols, triArray);
                return new BakedMesh(true, cols);
            }

            BakedMesh ExtractFromRoot(Node root)
            {
                var triangles = new List<double>();
                foreach (var node in new[] { root }.Concat(root.GetChildren()))
                    if (node is MeshInstance3D mi && mi.Mesh is { } m)
                        using (m)
                            AppendTriangles(m, node == root ? Transform3D.Identity : mi.Transform, triangles);
                return FromTriangles(triangles.ToArray());
            }

            if (RadicleReferenceMesh.TryReadFo4Triangles(model, out var radicleTriangles))
            {
                RadicleMeshes++;
                mesh = FromTriangles(radicleTriangles);
            }
            else if (LoadMeshRoot != null)
            {
                LoadMeshRoot(model, root => mesh = ExtractFromRoot(root));
            }
            else
            {
                using var packed = ResourceLoader.Exists(path) ? ResourceLoader.Load<PackedScene>(path) : null;
                if (packed?.Instantiate() is { } root)
                {
                    try { mesh = ExtractFromRoot(root); }
                    finally { root.Free(); }
                }
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"Detail masks: could not read the mesh of {path}: {ex.Message}");
        }
        _meshes[path] = mesh;
        _meshTime.Stop();
        return mesh;
    }

    private static void AppendTriangles(Mesh mesh, Transform3D xform, List<double> into)
    {
        const double k = WorldScale.Fo4UnitsPerMeter;
        for (int s = 0; s < mesh.GetSurfaceCount(); s++)
        {
            if (mesh is ArrayMesh am && am.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles) continue;
            using var arrays = mesh.SurfaceGetArrays(s);
            var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            int count = indices.Length > 0 ? indices.Length : verts.Length;
            for (int n = 0; n + 2 < count; n += 3)
                for (int v = 0; v < 3; v++)
                {
                    var g = xform * verts[indices.Length > 0 ? indices[n + v] : n + v];
                    into.Add(g.X * k);
                    into.Add(-g.Z * k);
                    into.Add(g.Y * k);
                }
        }
    }

    private static Vector3 ToGodot(double x, double y, double z) => new(x, z, -y);
    private static (double X, double Y, double Z) ToFo4(Vector3 g) => (g.X, -g.Z, g.Y);

    private static double[] Fo4Linear(Basis b)
    {
        var l = new double[9];
        for (int k = 0; k < 3; k++)
        {
            var (fx, fy, fz) = ToFo4(b * ToGodot(k == 0 ? 1 : 0, k == 1 ? 1 : 0, k == 2 ? 1 : 0));
            l[k] = fx;
            l[3 + k] = fy;
            l[6 + k] = fz;
        }
        return l;
    }
}
