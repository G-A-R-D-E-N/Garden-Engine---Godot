using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Terrain;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth.Services;

public static class WorldspaceTerrainLod
{
    public const string MismatchReport = "border_mismatches.csv";
    private const string LodTexturesName = "FO4 LOD textures";

    public sealed record LodTextureInput(string Worldspace, (int OriginCellX, int OriginCellY, int MinSide, int MaxSide) Settings,
        Func<IReadOnlyList<LodTextureProvenance.SourcedBlock>, IReadOnlySet<(int X, int Y)>?> StaleCellFinder);

    public static bool BakeLodStore(WorldHeightfield world, string wsDirAbs, bool force, Action<string> log,
                            WorldColourfield? colours = null, LodTextureInput? lodTextures = null,
                            Terrain.Horizon.HorizonInput? horizon = null, bool replacePartial = false, bool noLodTextures = false)
    {
        if (world.CellCount == 0)
        {
            log(world.Unread.Count == 0 ? "  terrain LOD: the worldspace has no LAND heights; nothing to bake."
                : $"  terrain LOD: none of the {world.Unread.Count} LAND cells could be read; nothing baked, the previous terrain LOD is kept.");
            return world.Unread.Count == 0;
        }
        var (minX, minY, maxX, maxY) = world.CellBounds();
        log($"  terrain LOD: {world.CellCount} LAND cells, grid x {minX}..{maxX}, y {minY}..{maxY}.");

        var dir = Path.Combine(wsDirAbs, TerrainLodConstants.DirName);
        Directory.CreateDirectory(dir);
        var gdignore = Path.Combine(dir, ".gdignore");
        if (!File.Exists(gdignore)) File.WriteAllText(gdignore, "");
        var previous = TerrainLodStore.TryReadIndex(dir, out _);
        var damage = previous is { } stored ? TerrainLodStore.Problem(dir, stored.Header, stored.Nodes.Count) : null;
        bool usable = previous != null && damage == null;
        bool complete = TerrainLodPartial.CheckUnread(world.Unread, usable, replacePartial, log);
        bool previousLod = usable && previous?.Header.LodTextures != null;
        if (lodTextures == null && !noLodTextures)
            TerrainLodPartial.CheckKept(LodTexturesName, "no usable LODSettings for the worldspace", previousLod, replacePartial);
        if (colours is not { CellCount: > 0 })
            TerrainLodPartial.CheckKept("colour pages", "the LAND colours could not be read", usable && previous?.Header.ColoursFile != "", replacePartial);
        var mismatches = world.FindBorderMismatches();
        ReportMismatches(mismatches, Path.Combine(dir, MismatchReport), log);

        var sw = Stopwatch.StartNew();
        using var writer = new TerrainLodStore.Writer(dir);
        var ring = horizon?.Build(world, log);
        var bake = TerrainPageBaker.Bake(world, writer.AddPage, ring?.Ring, ring?.Heights(world));
        var tree = bake.Tree;
        log($"  terrain LOD: baked {tree.Records.Count} pages (root level {tree.RootLevel}, {tree.Roots.Count} root(s), " +
            $"{tree.WidthCells}x{tree.HeightCells} cells) in {sw.Elapsed.TotalSeconds:F1} s.");

        string lodFile = "";
        LodTextureColours.Source? colourSource = null;
        if (lodTextures != null)
        {
            try { lodFile = BakeLodTextures(writer, tree, lodTextures, colours, previous?.Header.LodTextures, dir, force, log, out colourSource) ?? ""; }
            catch (Exception ex) when (ex is not CellCompileAbortedException)
            {
                TerrainLodPartial.CheckKept(LodTexturesName, $"copying them failed: {ex.Message}", previousLod, replacePartial, ex);
                writer.AbandonLodTextures();
                log($"  terrain LOD: copying FO4's LOD textures failed ({ex.Message}); baking without them.");
            }
            if (lodFile == "") TerrainLodPartial.CheckKept(LodTexturesName, "none found in a usable format", previousLod, replacePartial);
        }

        if (colours is { CellCount: > 0 })
        {
            sw.Restart();
            if (colourSource != null)
            {
                try
                {
                    int filled = LodTextureColours.FillUntextured(colours, colourSource, writer.LodTextureGain,
                                                                 writer.LodTextureStaleCells.ToHashSet());
                    log($"  terrain LOD: {filled} LAND cells without texture layers take their colour from FO4's " +
                        $"L{colourSource.Grid.Side(0)} LOD textures ({colourSource.Texels}^2 mip, times the gain) in {sw.Elapsed.TotalSeconds:F1} s.");
                }
                catch (Exception ex) when (ex is not CellCompileAbortedException)
                {
                    log($"  terrain LOD: colouring the LAND cells without texture layers from FO4's LOD textures failed " +
                        $"({ex.Message}); they keep the no-layer grey.");
                }
                sw.Restart();
            }
            if (ring != null)
            {
                var band = ring.BlendBandColours(world, colours);
                writer.LodTextureStaleCells = writer.LodTextureStaleCells.Union(band).OrderBy(c => c.Y).ThenBy(c => c.X).ToArray();
                int outside = band.Count(c => ring.InBand(c.X, c.Y));
                log($"  terrain LOD: {outside} band cells outside FO4's land box x {ring.Land.MinX}..{ring.Land.MaxX}, " +
                    $"y {ring.Land.MinY}..{ring.Land.MaxY} and {band.Count - outside} cells of the fade inside it blend into the " +
                    "horizon ring and draw colour pages.");
            }
            TerrainColourBaker.Bake(colours, tree, writer.AddColourPage, ring?.Ring);
            log($"  terrain LOD: baked {tree.Records.Count} colour pages from {colours.CellCount} LAND cells in {sw.Elapsed.TotalSeconds:F1} s.");
            if (colours.HasSurface)
            {
                sw.Restart();
                writer.MaterialStamp = colours.MaterialStamp;
                TerrainColourBaker.Bake(colours, tree, writer.AddSurfacePage, ring?.Ring, surface: true);
                log($"  terrain LOD: baked {tree.Records.Count} surface pages in {sw.Elapsed.TotalSeconds:F1} s.");
            }
        }
        else
        {
            log("  terrain LOD: no LAND colours; this bake has no colour pages (distant terrain draws in one colour).");
        }

        var pagesFile = $"pages_{TerrainLodStore.RootsHash(tree)}.bin";
        var coloursFile = writer.ColoursFile ?? "";
        var surfaceFile = writer.SurfaceFile ?? "";
        if (damage != null) log($"  terrain LOD: the stored terrain LOD can't be kept ({damage}); writing it again.");
        if (!force && previous is { } old && old.Header.Format == TerrainLodStore.Format
            && old.Header.PagesFile == pagesFile
            && old.Header.ColoursFile == coloursFile
            && old.Header.SurfaceFile == surfaceFile
            && (surfaceFile == "" || old.Header.MaterialStamp == writer.MaterialStamp)
            && (old.Header.LodTextures?.File ?? "") == lodFile
            && (lodFile == "" || (old.Header.LodTextures!.Gain == writer.LodTextureGain
                                  && old.Header.LodTextures.StaleCells.SequenceEqual(writer.LodTextureStaleCells)
                                  && old.Header.LodTextures.Noise?.File == writer.LodNoise?.File))
            && damage == null)
        {
            log("  terrain LOD: unchanged since the last bake; kept it (pass --force to rewrite).");
            return complete;
        }

        if (previous is { } prev)
        {
            var oldHashes = prev.Nodes.ToDictionary(n => n.Id, n => n.ContentHash);
            int changed = tree.Records.Values.Count(r => !oldHashes.TryGetValue(r.Id, out var h) || h != r.ContentHash);
            log($"  terrain LOD: {changed} of {tree.Records.Count} pages differ from the previous bake; colour pages " +
                (prev.Header.ColoursFile == coloursFile ? "unchanged" : "changed") + "; LOD textures " +
                ((prev.Header.LodTextures?.File ?? "") == lodFile ? "unchanged." : "changed."));
        }

        var header = writer.Commit(tree, world.DefaultHeight, world.CellCount, mismatches.Count);
        long bytes = new FileInfo(Path.Combine(dir, header.PagesFile)).Length;
        log($"  terrain LOD: wrote {TerrainLodConstants.DirName}/{header.PagesFile} ({bytes / (1024.0 * 1024.0):F0} MB) and {TerrainLodConstants.DirName}/{TerrainLodStore.IndexFile}.");
        foreach (var file in new[] { header.ColoursFile, header.SurfaceFile }.Where(f => f != ""))
            log($"  terrain LOD: wrote {TerrainLodConstants.DirName}/{file} ({new FileInfo(Path.Combine(dir, file)).Length / (1024.0 * 1024.0):F0} MB).");
        if (header.LodTextures is { } lod)
        {
            long lodBytes = new FileInfo(Path.Combine(dir, lod.File)).Length;
            log($"  terrain LOD: {TerrainLodConstants.DirName}/{lod.File} holds {lod.Blocks.Count} LOD texture layers ({lodBytes / (1024.0 * 1024.0):F0} MB).");
        }
        return complete;
    }

    public static LodTextureInput? FindLodTextures(string? worldspaceEditorId,
        Func<IReadOnlyList<LodTextureProvenance.SourcedBlock>, IReadOnlySet<(int X, int Y)>?> findStaleCells, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(worldspaceEditorId))
        {
            log("  terrain LOD: the worldspace has no editor ID, so no FO4 LOD textures to look up.");
            return null;
        }
        var lodFile = TextureService.FindDataFile($"lodsettings\\{worldspaceEditorId}.lod");
        var settings = lodFile != null ? LodTextureGrid.ParseLodSettings(lodFile.Read()) : null;
        if (settings == null)
        {
            log($"  terrain LOD: no usable LODSettings\\{worldspaceEditorId}.lod; baking without FO4's LOD textures.");
            return null;
        }
        return new LodTextureInput(worldspaceEditorId, settings.Value, findStaleCells);
    }

    private static string? BakeLodTextures(TerrainLodStore.Writer writer, TerrainQuadtree tree, LodTextureInput input,
                                           WorldColourfield? colours, TerrainLodStore.LodTextureHeader? previous,
                                           string dir, bool force, Action<string> log, out LodTextureColours.Source? colourSource)
    {
        colourSource = null;
        var sw = Stopwatch.StartNew();
        var s = input.Settings;
        var grid = new LodTextureGrid(s.OriginCellX, s.OriginCellY, s.MinSide, s.MaxSide, tree);
        string ws = input.Worldspace.ToLowerInvariant();
        var layers = new List<(TerrainLodStore.LodTextureEntry Entry, TextureService.DataFile File)>();
        for (int f = 0; f < grid.LevelCount; f++)
            for (int by = 0; by < grid.BlocksY(f); by++)
                for (int bx = 0; bx < grid.BlocksX(f); bx++)
                {
                    var (cx, cy) = grid.BlockCell(f, bx, by);
                    for (int kind = TerrainLodStore.LodDiffuse; kind <= TerrainLodStore.LodNormal; kind++)
                    {
                        var rel = $"textures\\terrain\\{ws}\\{ws}.{grid.Side(f)}.{cx}.{cy}{(kind == TerrainLodStore.LodNormal ? "_msn" : "")}.dds";
                        if (TextureService.FindDataFile(rel) is { } file && DdsImage.WithinFileCap(file.Length, rel)) layers.Add((new(f, bx, by, kind), file));
                    }
                }
        if (layers.Count == 0)
        {
            log($"  terrain LOD: LODSettings found, but no LOD texture blocks under textures\\terrain\\{ws}\\; baking without them.");
            return null;
        }

        const int size = TerrainLodConstants.LodTextureSize;
        var format = layers.Take(16)
            .Select(l => LodTextureDds.TryParse(l.File.Read(), out var i) && LodTextureDds.TryLayerOffset(i, size, out _)
                ? i.Format : (LodTextureFormat?)null)
            .FirstOrDefault(f => f != null);
        if (format == null)
        {
            log($"  terrain LOD: none of the first LOD texture blocks is a square BC1/BC3 .dds of {size}^2 (or {size * 2}^2, " +
                $"{size * 4}^2, ...) with its mips ({layers[0].File.Source}); baking without LOD textures.");
            return null;
        }
        var layout = new TerrainLodStore.LodTextureHeader
        {
            OriginCellX = s.OriginCellX,
            OriginCellY = s.OriginCellY,
            MinSide = s.MinSide,
            MaxSide = s.MaxSide,
            Size = size,
            Mips = LodTextureDds.FullMipCount(size, size),
            TextureFormat = format.Value,
        };
        var name = TerrainLodStore.LodTextureFileName(layout, layers.Select(l => (l.Entry, l.File.Source)));
        var sources = layers.Select(l => l.File.Source.Split('|')[0]).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
        layout = layout with { File = name };
        int fitMip = LodTextureGain.FitMip(layout.Size);
        int fitOffset = LodTextureDds.ChainBytes(layout.Size, layout.Size, fitMip, layout.TextureFormat);
        int fitBytes = LodTextureDds.MipBytes(layout.Size, layout.Size, fitMip, layout.TextureFormat);
        int fitSize = Math.Max(1, layout.Size >> fitMip);
        var means = new Dictionary<(int, int), System.Numerics.Vector3>();
        int colourMip = LodTextureColours.Mip(layout.Size, grid.Side(0));
        int colourOffset = LodTextureDds.ChainBytes(layout.Size, layout.Size, colourMip, layout.TextureFormat);
        int colourBytes = LodTextureDds.MipBytes(layout.Size, layout.Size, colourMip, layout.TextureFormat);
        var colourMips = new Dictionary<(int Bx, int By), byte[]>();

        var keepPath = Path.Combine(dir, name);
        if (!force && previous != null && previous.File == name && File.Exists(keepPath)
            && new FileInfo(keepPath).Length == (long)previous.Blocks.Count * previous.LayerBytes)
        {
            writer.KeepLodTextures(previous);
            using var handle = File.OpenHandle(keepPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var mip = new byte[fitBytes];
            for (int n = 0; n < previous.Blocks.Count; n++)
            {
                var e = previous.Blocks[n];
                if (e.Index != 0 || e.Kind != TerrainLodStore.LodDiffuse) continue;
                RandomAccess.Read(handle, mip, (long)n * layout.LayerBytes + fitOffset);
                means[(e.Bx, e.By)] = LodTextureDds.MeanLinear(mip, fitSize, fitSize, layout.TextureFormat);
                var colourLayer = new byte[colourBytes];
                RandomAccess.Read(handle, colourLayer, (long)n * layout.LayerBytes + colourOffset);
                colourMips[(e.Bx, e.By)] = colourLayer;
            }
            log($"  terrain LOD: FO4's LOD textures unchanged ({previous.Blocks.Count} layers in {name}); kept them.");
        }
        else
        {
            writer.BeginLodTextures(layout);
            const int Batch = 64;
            var files = new byte[Batch][];
            int copied = 0, skipped = 0, larger = 0;
            for (int start = 0; start < layers.Count; start += Batch)
            {
                int count = Math.Min(Batch, layers.Count - start);
                System.Threading.Tasks.Parallel.For(0, count, k => files[k] = layers[start + k].File.Read());
                for (int k = 0; k < count; k++)
                {
                    var (entry, file) = layers[start + k];
                    var bytes = files[k];
                    files[k] = null!;
                    if (!LodTextureDds.TryParse(bytes, out var li) || li.Format != layout.TextureFormat
                        || !LodTextureDds.TryLayerOffset(li, layout.Size, out int offset))
                    {
                        if (skipped++ < 5) log($"  terrain LOD: LOD texture {file.Source} doesn't match the {layout.Size}^2 {layout.TextureFormat} layout; left out.");
                        continue;
                    }
                    if (li.Width > layout.Size) larger++;
                    var layer = bytes.AsSpan(offset, layout.LayerBytes);
                    writer.AddLodTexture(entry, layer);
                    copied++;
                    if (entry.Index == 0 && entry.Kind == TerrainLodStore.LodDiffuse)
                    {
                        means[(entry.Bx, entry.By)] = LodTextureDds.MeanLinear(layer.Slice(fitOffset, fitBytes), fitSize, fitSize, layout.TextureFormat);
                        colourMips[(entry.Bx, entry.By)] = layer.Slice(colourOffset, colourBytes).ToArray();
                    }
                }
            }
            log($"  terrain LOD: copied {copied} FO4 LOD texture layers ({grid.LevelCount} levels, {layout.Size}^2 {layout.TextureFormat}, " +
                $"{copied * (double)layout.LayerBytes / (1024.0 * 1024.0):F0} MB) from {string.Join(", ", sources)} in {sw.Elapsed.TotalSeconds:F1} s" +
                (larger > 0 ? $"; {larger} larger replacers read from their {layout.Size}^2 mip" : "") +
                (skipped > 0 ? $"; {skipped} left out." : "."));
            if (copied == 0) throw new InvalidDataException("no LOD texture block matched the layout");
        }

        var sourced = layers.GroupBy(l => (l.Entry.Index, l.Entry.Bx, l.Entry.By))
            .Select(g =>
            {
                var (cx, cy) = grid.BlockCell(g.Key.Index, g.Key.Bx, g.Key.By);
                return new LodTextureProvenance.SourcedBlock(cx, cy, grid.Side(g.Key.Index),
                    g.Select(l => l.File.Source.Split('|')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            })
            .ToList();
        var stale = input.StaleCellFinder(sourced);
        writer.LodTextureStaleCells = stale?.OrderBy(c => c.Y).ThenBy(c => c.X).ToArray() ?? Array.Empty<(int, int)>();

        if (colours is { CellCount: > 0 })
        {
            foreach (var (x, y) in writer.LodTextureStaleCells) means.Remove(grid.BlockOfCell(0, x, y));
            var fit = LodTextureGain.Fit(grid, means, colours);
            writer.LodTextureGain = fit.Gain;
            log(fit.Blocks > 0
                ? $"  terrain LOD: LOD texture gain R {fit.Gain.X:F3} G {fit.Gain.Y:F3} B {fit.Gain.Z:F3} (luminance {fit.Luminance:F3}, " +
                  $"10th-90th percentile {fit.P10:F3}-{fit.P90:F3}; medians over {fit.Blocks} textured L{grid.Side(0)} blocks)."
                : "  terrain LOD: no textured LAND to fit the LOD textures' brightness against; gain 1.");
        }
        else log("  terrain LOD: no LAND colours to fit the LOD textures' brightness against; gain 1.");
        BakeLodNoise(writer, log);
        int colourTexels = Math.Max(1, layout.Size >> colourMip);
        colourSource = new LodTextureColours.Source(grid, colourMips, colourTexels,
                                                   colour => LodTextureDds.DecodeRgb(colour, colourTexels, colourTexels, layout.TextureFormat));
        return name;
    }

    private static void BakeLodNoise(TerrainLodStore.Writer writer, Action<string> log)
    {
        var noiseFile = TextureService.FindDataFile("textures\\terrain\\noise.dds");
        var normalsFile = TextureService.FindDataFile("textures\\terrain\\detailnormals.dds");
        if (noiseFile == null || normalsFile == null)
        {
            log("  terrain LOD: no textures\\terrain\\noise.dds and detailnormals.dds; the LOD textures draw without FO4's noise.");
            return;
        }
        if (!DdsImage.WithinFileCap(noiseFile.Length, noiseFile.Source) || !DdsImage.WithinFileCap(normalsFile.Length, normalsFile.Source))
        {
            log("  terrain LOD: textures\\terrain\\noise.dds or detailnormals.dds is over the DDS size cap; skipped, so the LOD textures draw without FO4's noise.");
            return;
        }
        var noise = noiseFile.Read();
        var normals = normalsFile.Read();
        if (!LodTextureDds.TryParse(noise, out var a) || !LodTextureDds.TryParse(normals, out var b) || a.Width != a.Height
            || a.Mips != LodTextureDds.FullMipCount(a.Width, a.Height) || a with { DataOffset = 0 } != b with { DataOffset = 0 })
        {
            log($"  terrain LOD: {noiseFile.Source.Split('|')[0]} and {normalsFile.Source.Split('|')[0]} don't hold noise.dds and " +
                "detailnormals.dds as square BC1/BC3 of one size with full mip chains; the LOD textures draw without FO4's noise.");
            return;
        }
        var means = new System.Numerics.Vector3[a.Mips];
        int offset = a.DataOffset;
        for (int m = 0; m < a.Mips; m++)
        {
            int mipBytes = LodTextureDds.MipBytes(a.Width, a.Height, m, a.Format);
            means[m] = LodTextureDds.MeanNoise(noise.AsSpan(offset, mipBytes), Math.Max(1, a.Width >> m), Math.Max(1, a.Height >> m), a.Format);
            offset += mipBytes;
        }
        int bytes = LodTextureDds.ChainBytes(a.Width, a.Height, a.Mips, a.Format);
        writer.SetLodNoise(new TerrainLodStore.LodNoiseHeader { Size = a.Width, Mips = a.Mips, TextureFormat = a.Format, Means = means },
                           noise.AsSpan(a.DataOffset, bytes), normals.AsSpan(b.DataOffset, bytes));
        log($"  terrain LOD: FO4's LOD noise and detail normals ({a.Width}^2 {a.Format}, from {noiseFile.Source.Split('|')[0]} and " +
            $"{normalsFile.Source.Split('|')[0]}); noise mean R {means[0].X:F3} G {means[0].Y:F3} B {means[0].Z:F3}, " +
            $"{means[^1].X:F3} {means[^1].Y:F3} {means[^1].Z:F3} in the last mip.");
    }

    public static IReadOnlySet<(int X, int Y)>? FindStaleLodCells(FormKey wsFormKey, IReadOnlyList<string> loadOrder,
                                                                  IReadOnlyList<LodTextureProvenance.SourcedBlock> sourced, Action<string> log)
    {
        var sw = Stopwatch.StartNew();
        var cutoffs = sourced.SelectMany(b => b.Sources).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(a => a, a => LodTextureProvenance.ArchiveCutoff(a, loadOrder), StringComparer.OrdinalIgnoreCase);
        log("  terrain LOD: LOD textures show LAND as of " + string.Join("; ", cutoffs.GroupBy(c => c.Value).OrderBy(g => g.Key)
            .Select(g => (g.Key >= 0 ? loadOrder[g.Key] : "the base game only, no plugin in the load order owning them") +
                         $" ({string.Join(", ", g.Select(c => c.Key).Order(StringComparer.OrdinalIgnoreCase))})")) + ".");

        var radicle = GameLoader.Records.Environment;
        var baseMasters = new HashSet<string>(GameLoader.ImplicitMasters, StringComparer.OrdinalIgnoreCase);
        var plugins = radicle.Plugins.Select(p => p.Filename).ToArray();
        var orderOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int n = 0; n < loadOrder.Count; n++) orderOf[loadOrder[n]] = n;
        var lands = new Dictionary<(int X, int Y), List<(int Order, string Plugin, RadicleRecord Land)>>();
        foreach (var (grid, _, land) in WorldspaceService.WinningLands(wsFormKey))
        {
            var list = new List<(int Order, string Plugin, RadicleRecord Land)>();
            foreach (var version in radicle.Versions(radicle.Info(land).FormKey))
            {
                var plugin = plugins[radicle.Info(version).PluginIndex];
                int order = baseMasters.Contains(plugin) ? LodTextureProvenance.BaseGame : orderOf.GetValueOrDefault(plugin, int.MaxValue);
                list.Add((order, plugin, version));
            }
            if (list.Count > 0) lands[(grid.X, grid.Y)] = list;
        }
        var versions = new Dictionary<(int X, int Y), IReadOnlyList<(int Order, ulong Hash)>>();
        foreach (var (cell, list) in lands)
            if (list.Any(v => v.Order != LodTextureProvenance.BaseGame))
                versions[cell] = list.Select(v => (v.Order, LandHash(radicle, v.Land))).ToArray();
        var stale = LodTextureProvenance.StaleCells(sourced, a => cutoffs[a], versions);
        var byPlugin = stale.GroupBy(c => lands[c][^1].Plugin, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}").ToList();
        log(versions.Count == 0
            ? $"  terrain LOD: no plugin but the game's own changes the worldspace's LAND; FO4's LOD textures match it everywhere ({sw.Elapsed.TotalSeconds:F1} s)."
            : $"  terrain LOD: {versions.Count} cells take their LAND from plugins beyond the base game; {stale.Count} differ from what " +
              "a LOD texture block over them shows and draw the colour pages there" +
              (byPlugin.Count > 0 ? $" ({string.Join(", ", byPlugin)})" : "") + $" ({sw.Elapsed.TotalSeconds:F1} s).");
        return stale;
    }

    private static ulong LandHash(RadicleEnvironment env, RadicleRecord record)
    {
        try
        {
            var land = env.Landscape(record);
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            if (land.HeightOffset is { } offset && land.Heights is { } heights)
            {
                hash.AppendData(BitConverter.GetBytes(offset));
                hash.AppendData(heights);
            }
            if (land.Colors is { } colours) hash.AppendData(colours);
            foreach (var layer in land.Layers)
            {
                hash.AppendData(System.Text.Encoding.UTF8.GetBytes($"|{layer.Texture}|{layer.Quadrant}|{layer.Layer}|"));
                hash.AppendData(layer.Alpha);
            }
            return BitConverter.ToUInt64(hash.GetHashAndReset(), 0);
        }
        catch (Exception)
        {
            return LandHashFallback(env, record);
        }
    }

    private static ulong LandHashFallback(RadicleEnvironment env, RadicleRecord record)
    {
        try
        {
            var plugin = env.Plugins[env.Info(record).PluginIndex];
            return LodTextureProvenance.LandHashFromStamp(PluginStamp.Stat(plugin.Filename, plugin.Path));
        }
        catch (Exception) { return ulong.MaxValue; }
    }

    public static WorldColourfield? ReadColours(FormKey wsFormKey, string wsDirAbs,
                                                bool force, Action<string> log)
    {
        var table = TerrainMaterialTable.Load(TerrainMaterialPackage.DirFor(Path.GetDirectoryName(wsDirAbs.TrimEnd('/', '\\'))!), out var tableError);
        if (tableError != null) throw new InvalidDataException($"terrain material table: {tableError}");
        try
        {
            var sw = Stopwatch.StartNew();
            var catalog = new TerrainColourCatalog(new LandscapeTextureCatalog(),
                Path.Combine(wsDirAbs, TerrainLodConstants.DirName, TerrainColourCatalog.FileName), useCache: !force, table);
            var colours = WorldspaceService.ReadLandColours(wsFormKey, catalog.Linear, catalog.MacroAngle, log,
                                                            table != null ? catalog.FarSurface : null);
            colours.MaterialStamp = table?.Stamp ?? "";
            catalog.Save();
            log($"  terrain LOD: read the colours of {colours.CellCount} LAND cells in {sw.Elapsed.TotalSeconds:F1} s; " +
                $"{catalog.LtexWithColour} of {catalog.LtexCount} LTEX have a colour ({catalog.TexturesDecoded} textures " +
                $"decoded, {catalog.TexturesFromCache} from {TerrainColourCatalog.FileName}).");
            var missing = catalog.LtexWithoutColour.ToList();
            if (missing.Count > 0)
                log($"  terrain LOD: no colour for LTEX {string.Join(", ", missing)}; their ground blends from the other layers.");
            return colours;
        }
        catch (Exception ex)
        {
            log($"  terrain LOD: reading LAND colours failed ({ex.Message}); baking without colour pages.");
            return null;
        }
    }

    private static void ReportMismatches(List<WorldHeightfield.BorderMismatch> mismatches, string csvPath,
                                         Action<string> log)
    {
        if (mismatches.Count == 0)
        {
            log("  terrain LOD: every LAND border agrees with its neighbour.");
            if (File.Exists(csvPath)) File.Delete(csvPath);
            return;
        }

        int cells = mismatches.Select(m => (m.CellX, m.CellY)).Distinct().Count();
        int over64 = mismatches.Count(m => m.Difference > 64);
        log($"  terrain LOD: {mismatches.Count} LAND border samples in {cells} cells disagree with the neighbouring " +
            $"cell ({over64} by more than 64 units, max {mismatches.Max(m => m.Difference):F0}); see {TerrainLodConstants.DirName}/{MismatchReport}.");

        var sb = new StringBuilder("cellX,cellY,edge,index,height,neighbourHeight,difference\n");
        foreach (var m in mismatches.OrderByDescending(m => m.Difference))
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"{m.CellX},{m.CellY},{m.Edge},{m.Index},{m.Height},{m.NeighbourHeight},{m.Difference}\n"));
        ProcessTemp.SweepDead(csvPath);
        var tmp = ProcessTemp.PathFor(csvPath);
        File.WriteAllText(tmp, sb.ToString());
        ProcessTemp.MoveWithRetry(tmp, csvPath);
    }
}
