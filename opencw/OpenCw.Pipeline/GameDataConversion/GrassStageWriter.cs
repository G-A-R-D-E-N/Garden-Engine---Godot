using System.IO;
using OpenCommonwealth.Services.Flora;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Water;
using Radicle.Interop;
using LandLayer = OpenCommonwealth.Services.Terrain.LandLayer;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct GrassRow(string Id, string? ModelPath, Grass Data);

public readonly record struct LandscapeGrassRow(string LtexId, IReadOnlyList<GrassRow> Grasses);

public readonly record struct WorldWaterInfo(bool Deleted, FormKey? Parent, ushort? ParentFlags, float? DefaultWaterHeight);

public readonly record struct CellWaterInfo(ushort Flags, float? WaterHeight);

public static class GrassStageWriter
{
    public const string StageKey = "grass";
    public const string FloraFolder = "flora";
    public const string TableFileName = "grass_table.json";
    public const string MapFilePrefix = "grass_map_";
    public const string LockFileName = ".convert_grass.lock";

    public static GrassTable BuildTable(IGrassRecordDoorway doorway)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        return BuildTable(
            doorway.ReadLandscapeGrasses().Select(ltex => new LandscapeGrassRow(
                ltex.LtexId,
                ltex.Grasses.Select(g => new GrassRow(g.Id, g.ModelPath, g.Data)).ToArray())));
    }

    public static GrassTable BuildTable(IEnumerable<LandscapeGrassRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var table = new GrassTable();
        foreach (var ltex in rows)
        {
            var keys = new string[ltex.Grasses.Count];
            for (int i = 0; i < ltex.Grasses.Count; i++)
            {
                var entry = ltex.Grasses[i];
                var data = entry.Data;
                table.Grass[entry.Id] = new GrassEntry(entry.Id, entry.ModelPath,
                    new GrassType(entry.Id, data.Density, data.MinSlope, data.MaxSlope, data.UnitsFromWater, data.WaterType,
                        data.PositionRange, data.HeightRange, data.ColorRange, data.WavePeriod, data.Flags));
                keys[i] = entry.Id;
            }
            table.LtexToGrass[ltex.LtexId] = keys;
        }
        return table;
    }

    public static List<GrassMapCell> BuildWorld(IGrassRecordDoorway doorway, string worldKey, GrassTable table)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        if (!LoadOrderResolver.TryParseFormKey(worldKey, out var world))
            throw new FormatException($"Invalid worldspace form key '{worldKey}'.");
        return BuildWorld(doorway, world, table);
    }

    public static List<GrassMapCell> BuildWorld(IGrassRecordDoorway doorway, FormKey world, GrassTable table)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var defaultWater = ResolveDefaultWater(
            world,
            key => doorway.ReadWorldWater(key) is { } info
                ? new WorldWaterInfo(info.Deleted, info.Parent, info.ParentFlags, info.DefaultWaterHeight)
                : null);
        return BuildWorld(
            doorway.ReadExteriorGrid(world),
            table,
            defaultWater,
            cell => doorway.ReadLandscapeLayers(cell) is { } layers
                ? layers.Select(layer => new LandLayer(layer.Texture, layer.Quadrant, layer.IsBase, LandLayers.ToGrid(layer.Alpha))).ToList()
                : null,
            cell => doorway.ReadCellWater(cell) is { } info
                ? new CellWaterInfo(info.Flags, info.WaterHeight)
                : null);
    }

    public static List<GrassMapCell> BuildWorld(
        Dictionary<(int X, int Y), FormKey> index,
        GrassTable table,
        float defaultWater,
        Func<FormKey, List<LandLayer>?> readLandscape,
        Func<FormKey, CellWaterInfo?> readCellWater)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(readLandscape);
        ArgumentNullException.ThrowIfNull(readCellWater);

        var land = new Dictionary<(int X, int Y), List<LandLayer>?>();
        List<LandLayer>? LayersAt(int x, int y)
        {
            if (land.TryGetValue((x, y), out var known)) return known;
            var layers = index.TryGetValue((x, y), out var cell) ? readLandscape(cell) : null;
            return land[(x, y)] = layers;
        }

        var result = new List<GrassMapCell>();
        int row = int.MinValue;
        foreach (var (at, key) in index.OrderBy(kv => kv.Key.Y).ThenBy(kv => kv.Key.X))
        {
            if (at.Y != row)
            {
                row = at.Y;
                foreach (var old in land.Keys.Where(k => k.Y < row - 1).ToList())
                    land.Remove(old);
            }
            if (LayersAt(at.X, at.Y) is not { } layers) continue;
            var kept = GrassLayers(LandLayers.CellWeights(layers, (dx, dy) => LayersAt(at.X + dx, at.Y + dy)), table);
            if (kept.Length > 0)
            {
                float? water = readCellWater(key) is { } info && CellWaterFlags.HasWater(info.Flags)
                    ? WaterRules.EffectiveHeight(info.WaterHeight, defaultWater)
                    : null;
                result.Add(new GrassMapCell(at.X, at.Y, water, kept));
            }
        }
        return result;
    }

    public static float ResolveDefaultWater(FormKey world, Func<FormKey, WorldWaterInfo?> readWorldWater)
    {
        var resolved = WorldspaceWater.Resolve<FormKey, WorldWaterBox>(
            world,
            k => readWorldWater(k) is { } info ? new WorldWaterBox(info) : null,
            w => (w.Info.Deleted, w.Info.Parent, w.Info.ParentFlags),
            CellWaterFlags.ParentUseLandDataBit);
        return WorldspaceWater.DefaultHeight(resolved?.Info.DefaultWaterHeight);
    }

    private sealed class WorldWaterBox(WorldWaterInfo info)
    {
        public WorldWaterInfo Info { get; } = info;
    }

    public static (string Ltex, byte[] Weights)[] GrassLayers(Dictionary<string, float[,]> weights, GrassTable table)
    {
        ArgumentNullException.ThrowIfNull(weights);
        ArgumentNullException.ThrowIfNull(table);
        var kept = new List<(string Ltex, byte[] Weights)>();
        foreach (var (ltex, weight) in weights.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (table.GrassesFor(ltex).Count == 0) continue;
            var bytes = new byte[GrassMap.CellBytes];
            bool any = false;
            for (int y = 0; y < GrassMap.Side; y++)
            {
                for (int x = 0; x < GrassMap.Side; x++)
                {
                    byte value = (byte)Math.Round(weight[y, x] * 255f);
                    bytes[y * GrassMap.Side + x] = value;
                    any |= value > 0;
                }
            }
            if (any) kept.Add((ltex, bytes));
        }
        return kept.ToArray();
    }

    public static int Write(
        string floraDir,
        string outDir,
        string fingerprint,
        IReadOnlyList<(string Key, string? EditorId)> worlds,
        Func<GrassTable> buildTable,
        Func<string, GrassTable, List<GrassMapCell>> buildWorld,
        Action<string>? log = null,
        Action<string>? error = null,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(buildTable);
        ArgumentNullException.ThrowIfNull(buildWorld);

        long done = 0, failed = 0;
        string note = "";
        void Report(bool running) => StageProgress.Write(outDir, StageKey,
            new StageProgressData(done, worlds.Count, failed, running) { Note = note, Fingerprint = fingerprint });

        Directory.CreateDirectory(outDir);
        using var stageLock = AcquireStageLock(outDir);
        if (stageLock is null)
        {
            error?.Invoke($"[grass] another grass build is already writing to '{outDir}'.");
            return 1;
        }
        Report(true);
        string? stagingDir = null;
        bool unwinding = false;
        try
        {
            var table = buildTable();
            stagingDir = Path.Combine(floraDir, $".staging.{Environment.ProcessId}.{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);
            table.Save(Path.Combine(stagingDir, TableFileName));
            var writtenMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (worldKey, editorId) in worlds)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(editorId)
                        && buildWorld(worldKey, table) is { Count: > 0 } map)
                    {
                        var fileName = $"{MapFilePrefix}{editorId}.bin";
                        GrassMap.Save(Path.Combine(stagingDir, fileName), map);
                        writtenMaps.Add(fileName);
                        log?.Invoke($"[grass] {editorId}: {map.Count} cells with grass");
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    if (note.Length == 0) note = $"{editorId}: {ex.Message}";
                    error?.Invoke($"[grass] {editorId}: {ex.Message}");
                }
                done++;
                Report(true);
            }
            if (failed == 0)
            {
                PublishStagedFlora(stagingDir, floraDir, writtenMaps, warn);
                stagingDir = null;
            }
            log?.Invoke($"[grass] {table.Grass.Count} grasses on {table.LtexToGrass.Count} landscape textures, {done} worldspaces, {failed} failed");
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            unwinding = true;
            failed++;
            if (note.Length == 0) note = ex.Message;
            throw;
        }
        finally
        {
            if (stagingDir is not null)
                TryDeleteDirectory(stagingDir, "staging", unwinding ? msg => TryWarn(warn, msg) : warn);
            if (unwinding)
            {
                try
                {
                    Report(false);
                }
                catch (Exception reportEx)
                {
                    TryWarn(warn, $"[grass] could not update stage progress after failure: {reportEx.Message}");
                }
            }
            else
            {
                Report(false);
            }
        }
    }

    public static void PublishStagedFlora(string stagingDir, string floraDir, HashSet<string> writtenMaps, Action<string>? warn = null)
    {
        PublishSignal.Announce();
        Directory.CreateDirectory(floraDir);
        var backupDir = $"{Path.TrimEndingDirectorySeparator(Path.GetFullPath(floraDir))}.backup.{Guid.NewGuid():N}";
        var toPublish = new List<string>(writtenMaps.Count + 1) { TableFileName };
        foreach (var fileName in writtenMaps)
        {
            if (!string.Equals(fileName, TableFileName, StringComparison.OrdinalIgnoreCase))
                toPublish.Add(fileName);
        }

        var backups = new List<(string DestPath, string BackupPath)>();
        var movedIn = new List<string>();
        try
        {
            Directory.CreateDirectory(backupDir);
            foreach (var fileName in toPublish)
                BackupIfExists(Path.Combine(floraDir, fileName), backupDir, backups, copyOnly: true);
            foreach (var existing in Directory.GetFiles(floraDir, $"{MapFilePrefix}*.bin"))
            {
                if (!writtenMaps.Contains(Path.GetFileName(existing)))
                    BackupIfExists(existing, backupDir, backups, copyOnly: false);
            }
            foreach (var fileName in toPublish)
            {
                var dest = Path.Combine(floraDir, fileName);
                File.Move(Path.Combine(stagingDir, fileName), dest, true);
                movedIn.Add(dest);
            }
        }
        catch
        {
            RollbackGeneration(backups, movedIn, backupDir, warn);
            throw;
        }
        TryDeleteDirectory(backupDir, "backup", warn);
        TryDeleteDirectory(stagingDir, "staging", warn);
    }

    public static FileStream? AcquireStageLock(string outDir, string lockFileName = LockFileName)
    {
        try
        {
            return new FileStream(Path.Combine(outDir, lockFileName), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void BackupIfExists(
        string destPath,
        string backupDir,
        List<(string DestPath, string BackupPath)> backups,
        bool copyOnly)
    {
        if (!File.Exists(destPath)) return;
        var backupPath = Path.Combine(backupDir, $"{backups.Count:D6}_{Path.GetFileName(destPath)}");
        if (copyOnly) File.Copy(destPath, backupPath);
        else File.Move(destPath, backupPath);
        backups.Add((destPath, backupPath));
    }

    private static void RollbackGeneration(
        List<(string DestPath, string BackupPath)> backups,
        List<string> movedIn,
        string backupDir,
        Action<string>? warn)
    {
        bool clean = true;
        var backedUp = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        for (int i = backups.Count - 1; i >= 0; i--)
        {
            var (destPath, backupPath) = backups[i];
            backedUp.Add(destPath);
            try
            {
                if (File.Exists(backupPath)) File.Move(backupPath, destPath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                clean = false;
                warn?.Invoke($"[grass] rollback could not restore '{destPath}': {ex.Message}");
            }
        }
        foreach (var destPath in movedIn)
        {
            if (backedUp.Contains(destPath)) continue;
            try
            {
                if (File.Exists(destPath)) File.Delete(destPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                clean = false;
                warn?.Invoke($"[grass] rollback could not delete '{destPath}': {ex.Message}");
            }
        }
        if (clean) TryDeleteDirectory(backupDir, "backup", warn);
        else warn?.Invoke($"[grass] backup folder retained at '{backupDir}' after incomplete rollback.");
    }

    private static void TryWarn(Action<string>? warn, string message)
    {
        if (warn is null) return;
        try
        {
            warn(message);
        }
        catch (Exception warnEx)
        {
            System.Diagnostics.Debug.WriteLine($"[grass] warning sink failed while unwinding ({warnEx.Message}): {message}");
        }
    }

    private static void TryDeleteDirectory(string path, string kind, Action<string>? warn)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"[grass] could not remove {kind} folder '{path}': {ex.Message}");
        }
    }
}
