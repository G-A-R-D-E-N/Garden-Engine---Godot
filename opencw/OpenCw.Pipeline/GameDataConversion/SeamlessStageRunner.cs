using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.Worldspace.Seamless;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class SeamlessStageRunner
{
    public const string StageKey = "seamless";

    public static int Run(
        IReadOnlyList<SeamlessCensusCell> links,
        string outDir,
        Func<SeamlessCensusResult, string, List<string>, SeamlessBakeCounts> bake,
        Action<string> log,
        Action<string>? logErr = null)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(bake);
        ArgumentNullException.ThrowIfNull(log);
        var reportError = logErr ?? (msg => log($"ERROR: {msg}"));
        var census = SeamlessDoorCensus.Build(links);
        var written = new List<string>();
        StageProgress.Write(outDir, StageKey, new StageProgressData(0, 0, 0, true));
        SeamlessBakeCounts counts;
        try
        {
            counts = bake(census, outDir, written);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StageProgress.Write(outDir, StageKey, new StageProgressData(0, 1, 1, false) { Note = ex.Message });
            reportError(ex.Message);
            return 1;
        }
        int loadDoors = census.CrossWorldspace + census.SideUncertain;
        string note = $"{loadDoors} of {census.Cells} keep load doors, {counts.MissingScenes} without a compiled cell, {counts.DoorsNotFound} doors not found in their cell";
        bool nothingCompiled = counts.Entries == 0 && counts.MissingScenes > 0;
        int total = nothingCompiled ? counts.MissingScenes : counts.Entries;
        StageProgress.Write(outDir, StageKey, new StageProgressData(counts.Entries, total, 0, false) { Note = note });
        log($"{written.Count} registries, {counts.Entries} interiors, {counts.Plugs} plugs on {counts.DoorsWithPlugs} doors; {note}.");
        return nothingCompiled ? 1 : 0;
    }

    public static int Run(
        IReadOnlyList<SeamlessCensusCell> links,
        string outDir,
        Action<string> log,
        Func<byte[], int, byte[]>? decompressZstd = null,
        Action<string>? logErr = null) =>
        Run(links, outDir, (census, root, written) => BakeFromCache(census, root, written, decompressZstd), log, logErr);

    public static SeamlessBakeCounts BakeRegistries(
        SeamlessCensusResult census,
        string cacheRoot,
        List<string> written,
        Func<string, string?> findScenePath,
        Func<string, IEnumerable<string>?> readSceneLines)
    {
        ArgumentNullException.ThrowIfNull(census);
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(findScenePath);
        ArgumentNullException.ThrowIfNull(readSceneLines);
        var total = default(SeamlessBakeCounts);
        foreach (var (name, registry) in census.Registries)
        {
            total = total.Add(SeamlessRegistryBake.Rebuild(
                registry,
                entry => findScenePath(entry.CellFormKey) is { } scene ? readSceneLines(scene) : null,
                CompiledCellFormat.SceneFormat));
            string target = Path.Combine(cacheRoot, CachePathCase.Spell(SeamlessInteriorRegistry.CacheRelative(name)));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target + ".tmp", registry.Serialize() + "\n");
            File.Move(target + ".tmp", target, true);
            written.Add(target);
        }
        SeamlessRegistryBake.DeleteStale(Path.Combine(cacheRoot, CachePathCase.Spell(SeamlessInteriorRegistry.CacheFolder)), written);
        return total;
    }

    public static SeamlessBakeCounts BakeFromCache(
        SeamlessCensusResult census,
        string cacheRoot,
        List<string> written,
        Func<byte[], int, byte[]>? decompressZstd = null)
    {
        string packAbs = CellPackLayout.PackPath(cacheRoot);
        if (File.Exists(packAbs))
            return BakeFromPack(census, cacheRoot, packAbs, written, decompressZstd);
        return BakeFromFolder(census, cacheRoot, written);
    }

    private static SeamlessBakeCounts BakeFromPack(
        SeamlessCensusResult census,
        string cacheRoot,
        string packAbs,
        List<string> written,
        Func<byte[], int, byte[]>? decompressZstd)
    {
        if (!GpakArchiveFile.TryOpenIndex(packAbs, out var index) || index is null)
            throw new IOException($"could not open cells pack index '{packAbs}'");
        var entries = index.ListEntries();
        var entrySet = new HashSet<string>(entries, StringComparer.Ordinal);
        string[]? indexLines = null;
        if (entrySet.Contains(CellPackLayout.IndexEntry))
        {
            var indexBytes = index.TryReadEntryBytes(CellPackLayout.IndexEntry, decompressZstd: null, out _)
                ?? throw new IOException($"could not read '{CellPackLayout.IndexEntry}' from '{packAbs}'");
            indexLines = SplitLines(indexBytes);
        }
        string[] ReadRequiredLines(string entry)
        {
            var bytes = index.TryReadEntryBytes(entry, decompressZstd, out _)
                ?? throw new IOException($"could not read or decompress '{entry}' from '{packAbs}'");
            return SplitLines(bytes);
        }
        var cells = CompiledInteriorIndex.ReadPackCells(indexLines, entries, ReadRequiredLines);
        var map = CompiledInteriorIndex.BuildMap(cells);
        return BakeRegistries(
            census,
            cacheRoot,
            written,
            key => map.TryGetValue(CompiledInteriorIndex.NormalizeCellKey(key), out var scene) ? scene : null,
            entry => entrySet.Contains(entry) ? ReadRequiredLines(entry) : null);
    }

    private static SeamlessBakeCounts BakeFromFolder(
        SeamlessCensusResult census,
        string cacheRoot,
        List<string> written)
    {
        var map = CompiledInteriorIndex.BuildMap(CompiledInteriorIndex.ReadFolderCells(CellPackLayout.FolderPath(cacheRoot)));
        return BakeRegistries(
            census,
            cacheRoot,
            written,
            key => map.TryGetValue(CompiledInteriorIndex.NormalizeCellKey(key), out var scene) ? scene : null,
            path => File.Exists(path) ? File.ReadAllLines(path) : null);
    }

    private static string[] SplitLines(byte[] bytes)
    {
        var lines = Encoding.UTF8.GetString(bytes).Split('\n');
        for (int i = 0; i < lines.Length; i++)
            lines[i] = lines[i].TrimEnd('\r');
        return lines;
    }
}
