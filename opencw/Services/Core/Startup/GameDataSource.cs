namespace OpenCommonwealth.Services
{
using System.IO;


public sealed record GameDataSource(string? Mo2Path, string? Profile, string DataFolder)
{
    public const string NoInstall = "Could not find a Fallout 4 install (checked the registry and common Steam library " +
                                    "locations). Pass --data-folder \"<path>\\Data\" explicitly.";

    public const string UsageOptions = "[--data-folder <FO4 Data> | --mo2 <MO2 instance> [--profile <name>]] (--mo2 wins over --data-folder, as in the converter)";

    public bool IsMo2 => Mo2Path != null;

    public static GameDataSource? Resolve(string? mo2Path, string? profile, string? dataFolder, Func<string?> fallout4Root)
    {
        if (!string.IsNullOrWhiteSpace(mo2Path))
        {
            var info = Mo2ProfileLoader.ReadInstanceInfo(mo2Path);
            return new GameDataSource(mo2Path, string.IsNullOrWhiteSpace(profile) ? info.Profile : profile, info.GameDataFolder);
        }
        if (!string.IsNullOrWhiteSpace(dataFolder)) return new GameDataSource(null, null, dataFolder);
        return fallout4Root() is { } root ? new GameDataSource(null, null, Path.Combine(root, "Data")) : null;
    }

    public static GameDataSource Require(string? mo2Path, string? profile, string? dataFolder, Func<string?> fallout4Root) =>
        Resolve(mo2Path, profile, dataFolder, fallout4Root) ?? throw new IOException(NoInstall);

    public string LoadingLine => IsMo2 ? $"Loading MO2 profile '{Profile}' ({DataFolder})..." : $"Loading vanilla game environment ({DataFolder})...";

    public string FailureLine(Exception ex) => IsMo2 ? $"Failed to load MO2 profile: {ex.Message}" : $"Failed to load game environment: {ex.Message}";

    public IReadOnlyList<string> DataRoots() => IsMo2
        ? Mo2ProfileLoader.DataRoots(Mo2Path!, Profile!, DataFolder)
        : [DataFolder];

    public (RecordSource records, List<string> plugins) Load(IProgress<(string message, double? percent)>? progress = null) => IsMo2
        ? Mo2ProfileLoader.Load(Mo2Path!, Profile!, DataFolder, progress)
        : GameLoader.BuildEnvironment(progress, DataFolder);
}
}

namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Papyrus.Quest;
using Radicle.Interop;
using QuestFillType = Radicle.Interop.Native.QuestFillType;
using RadicleKey = Radicle.Interop.FormKey;
using Status = Radicle.Interop.Native.Status;


public sealed class LinkTargets
{
    private static readonly string[] PlacedSignatures = { "REFR", "ACHR", "PGRE", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA", "PHZD" };

    private readonly HashSet<string> _targets;
    private readonly List<string> _unresolved;

    private LinkTargets(HashSet<string> targets, List<string> unresolved) => (_targets, _unresolved) = (targets, unresolved);

    public int Count => _targets.Count;

    public string Summary => $"{Count} link targets in the load order" + (_unresolved.Count == 0 ? ""
        : $"; {_unresolved.Count} quest script FormID(s) could not be resolved (no master of their plugin, or a created form) and were skipped, first {_unresolved[0]}");

    public bool Contains(string formKey) => _targets.Contains(formKey);

    internal const int CacheVersion = 3;
    private static readonly string Header = $"linktargets {CacheVersion}";
    private const int KeepCaches = 4;
    private static readonly TimeSpan StaleTemp = TimeSpan.FromMinutes(10);

    public static LinkTargets Load(RecordSource records) =>
        Load(records, null);

    public static LinkTargets Load(RecordSource records, string? assetCacheRoot)
    {
        ArgumentNullException.ThrowIfNull(records);
        var scan = () => Scan(records);
        try
        {
            var cacheRoot = assetCacheRoot ?? Godot.ProjectSettings.GlobalizePath(AssetCachePaths.Root);
            var path = Path.Combine(records.RecordsDirectory(cacheRoot), "link_targets.txt");
            if (ReadCache(path) is { } cached) return cached;
            return LoadVia(path, scan, records);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return scan();
        }
    }

    internal static LinkTargets LoadVia(string path, Func<LinkTargets> scan, RecordSource? records = null)
    {
        if (ReadCache(path) is { } cached) return cached;
        var scanned = scan();
        WriteCache(path, scanned, records);
        return scanned;
    }

    internal static LinkTargets Of(IEnumerable<string> targets, IEnumerable<string> unresolved) =>
        new(new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase), unresolved.ToList());

    internal bool SameAs(LinkTargets other) =>
        _targets.SetEquals(other._targets) && _unresolved.SequenceEqual(other._unresolved);

    private static LinkTargets? ReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unresolved = new List<string>();
            int lines = 0;
            bool ended = false;
            foreach (var line in File.ReadLines(path))
            {
                if (ended) return null;
                if (line.StartsWith("t ", StringComparison.Ordinal)) { targets.Add(line[2..]); lines++; }
                else if (line.StartsWith("u ", StringComparison.Ordinal)) { unresolved.Add(line[2..]); lines++; }
                else if (line.StartsWith("end ", StringComparison.Ordinal) && int.TryParse(line.AsSpan(4), out var count) && count == lines) ended = true;
                else if (line != Header) return null;
            }
            return ended ? new LinkTargets(targets, unresolved) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void WriteCache(string path, LinkTargets scanned, RecordSource? records = null)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            File.WriteAllLines(temp, new[] { Header }
                .Concat(scanned._unresolved.Select(u => "u " + u))
                .Concat(scanned._targets.Select(t => "t " + t))
                .Append($"end {scanned._unresolved.Count + scanned._targets.Count}"));
            File.Move(temp, path, overwrite: true);
            if (records is not null)
            {
                var bytes = File.ReadAllBytes(path);
                RecordFingerprint.WriteManifest(dir, records.RecordsFingerprint(), RecordFingerprint.ConverterFormat,
                    records,
                    [new RecordFingerprint.RecordCacheArtifact("link_targets.txt",
                        RecordFingerprint.ContentSha256(bytes), bytes.Length)]);
            }

            Prune(dir, path);
            if (records is not null)
            {
                var recordsRoot = Directory.GetParent(dir)?.FullName;
                if (recordsRoot is not null) RecordFingerprint.PruneFingerprintDirs(recordsRoot, dir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Prune(string dir, string keep)
    {
        var keepFull = Path.GetFullPath(keep);
        var caches = new List<(string File, DateTime Written)>();
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            try
            {
                if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) caches.Add((file, File.GetLastWriteTimeUtc(file)));
                else if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > StaleTemp) File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var (file, _) in caches.OrderByDescending(c => string.Equals(Path.GetFullPath(c.File), keepFull, StringComparison.OrdinalIgnoreCase)).ThenByDescending(c => c.Written).Skip(KeepCaches))
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static LinkTargets Scan(RecordSource records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var targetKeys = new HashSet<RadicleKey>();
        var unresolved = new List<string>();

        // Fetch all signature winner lists in parallel (each WinnersOf call walks the load order independently).
        var sigCount = PlacedSignatures.Length;
        var winnerLists = new IReadOnlyList<Record>[sigCount + 1];
        Parallel.For(0, sigCount + 1, i =>
        {
            var sig = i < sigCount ? PlacedSignatures[i] : "QUST";
            winnerLists[i] = records.WinnersOf(sig);
        });

        for (var s = 0; s < sigCount; s++)
            ScanPlacedSignature(records, PlacedSignatures[s], winnerLists[s], targetKeys);

        ScanQuests(records, winnerLists[sigCount], targetKeys, unresolved);

        var targets = new HashSet<string>(targetKeys.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var k in targetKeys) targets.Add(k.ToString());
        return new LinkTargets(targets, unresolved);
    }

    private static void AddKey(HashSet<RadicleKey> targets, RadicleKey? key)
    {
        if (key is { } k) targets.Add(k);
    }

    private static void AddValues(HashSet<RadicleKey> targets, IReadOnlyList<ScriptElement>? elements, IReadOnlyList<ScriptStruct>? structs)
    {
        if (elements != null)
            foreach (var e in elements) AddKey(targets, e.Object);
        if (structs != null)
            foreach (var s in structs)
                foreach (var m in s.Members) AddKey(targets, m.Value.Object);
    }

    private static void ScanPlacedRecord(RecordSource records, Record record, HashSet<RadicleKey> targets)
    {
        var pr = records.PlacedReference(record);
        AddKey(targets, pr.EnableParent);
        AddKey(targets, pr.AttachRef);
        AddKey(targets, pr.Teleport?.Door);
        foreach (var a in pr.ActivateParents) AddKey(targets, a.Reference);
        foreach (var l in pr.LinkedReferences) AddKey(targets, l.Reference);
        foreach (var p in pr.Portals) { AddKey(targets, p.Origin); AddKey(targets, p.Destination); }
        foreach (var room in pr.LinkedRooms) AddKey(targets, room);
        foreach (var script in pr.Scripts)
            foreach (var property in script.Properties)
            {
                AddKey(targets, property.Object);
                AddValues(targets, property.Elements, property.Structs);
            }
    }

    private static void ScanPlacedSignature(RecordSource records, string signature, IReadOnlyList<Record> winners, HashSet<RadicleKey> targets)
    {
        CellCompileMonitor.Phase($"link-targets {signature}", 0, winners.Count);
        if (winners.Count <= 256)
        {
            int scanned = 0;
            foreach (var record in winners)
            {
                if ((scanned++ & 1023) == 0) { CellCompileMonitor.ThrowIfTripped(); CellCompileMonitor.Progress(scanned, winners.Count); }
                ScanPlacedRecord(records, record, targets);
            }
            return;
        }

        int totalScanned = 0;
        var mergeGate = new object();
        try
        {
            Parallel.ForEach(
                Partitioner.Create(0, winners.Count),
                () => new HashSet<RadicleKey>(),
                (range, _, local) =>
                {
                    int chunkCount = 0;
                    for (int i = range.Item1; i < range.Item2; i++)
                    {
                        ScanPlacedRecord(records, winners[i], local);
                        if (++chunkCount == 1024)
                        {
                            CellCompileMonitor.ThrowIfTripped();
                            CellCompileMonitor.Progress(Interlocked.Add(ref totalScanned, chunkCount), winners.Count);
                            chunkCount = 0;
                        }
                    }
                    if (chunkCount > 0)
                    {
                        CellCompileMonitor.ThrowIfTripped();
                        CellCompileMonitor.Progress(Interlocked.Add(ref totalScanned, chunkCount), winners.Count);
                    }
                    return local;
                },
                local =>
                {
                    if (local.Count == 0) return;
                    lock (mergeGate) targets.UnionWith(local);
                });
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.FirstOrDefault(e => e is CellCompileAbortedException) is { } abort)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(abort).Throw();
        }
        CellCompileMonitor.Progress(winners.Count, winners.Count);
    }

    private static void ScanQuests(RecordSource records, IReadOnlyList<Record> qustWinners, HashSet<RadicleKey> targets, List<string> unresolved)
    {
        CellCompileMonitor.Phase("link-targets QUST", 0, qustWinners.Count);
        if (qustWinners.Count == 0) return;

        var env = records.Environment;
        var questUnresolved = new List<string>?[qustWinners.Count];
        int questsScanned = 0;
        var mergeGate = new object();
        try
        {
            Parallel.ForEach(
                Partitioner.Create(0, qustWinners.Count),
                () => new HashSet<RadicleKey>(),
                (range, _, local) =>
                {
                    int chunkCount = 0;
                    for (int i = range.Item1; i < range.Item2; i++)
                    {
                        var quest = qustWinners[i];
                        var key = env.Info(quest).FormKey;
                        var structure = QuestStructure.ReadEnv(env, key);
                        if (structure != null)
                        {
                            foreach (var alias in structure.Structure.Aliases)
                                if (alias.Fill.Type == QuestFillType.SpecificReference) AddKey(local, alias.Fill.Target);
                        }
                        foreach (var property in Radicle.Interop.QuestRuntime.Properties(env, key))
                        {
                            if (property.Value.ObjectFormId is { } raw)
                            {
                                try { AddKey(local, records.ResolveFormId(quest, raw)); }
                                catch (RadicleException e) when (e.Status == Status.ParseError)
                                {
                                    (questUnresolved[i] ??= new List<string>()).Add($"{key} {property.Script}.{property.Name} {raw:X8}");
                                }
                            }
                            AddValues(local, property.Value.Elements, property.Value.Structs);
                        }
                        if (++chunkCount == 64)
                        {
                            CellCompileMonitor.ThrowIfTripped();
                            CellCompileMonitor.Progress(Interlocked.Add(ref questsScanned, chunkCount), qustWinners.Count);
                            chunkCount = 0;
                        }
                    }
                    if (chunkCount > 0)
                    {
                        CellCompileMonitor.ThrowIfTripped();
                        CellCompileMonitor.Progress(Interlocked.Add(ref questsScanned, chunkCount), qustWinners.Count);
                    }
                    return local;
                },
                local =>
                {
                    if (local.Count == 0) return;
                    lock (mergeGate) targets.UnionWith(local);
                });
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.FirstOrDefault(e => e is CellCompileAbortedException) is { } abort)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(abort).Throw();
        }
        for (int i = 0; i < questUnresolved.Length; i++)
            if (questUnresolved[i] is { } list) unresolved.AddRange(list);
        CellCompileMonitor.Progress(qustWinners.Count, qustWinners.Count);
    }
}
}

namespace OpenCommonwealth.Services.GameDataConversion
{
using System.Text.Json;

public static class ConvertSourceFile
{
    public const string FileName = OpenCommonwealth.Services.Papyrus.ScriptCacheStageSupport.SourceFileName;

    public static string PathIn(string cacheRootAbs) => Path.Combine(cacheRootAbs, FileName);

    public static void Write(string cacheRootAbs, GameDataSource source) =>
        OpenCommonwealth.Services.Papyrus.ScriptCacheStageSupport.WriteSourceJson(
            cacheRootAbs, source.Mo2Path, source.Profile, source.DataFolder);

    public static GameDataSource? Read(string cacheRootAbs)
    {
        var path = PathIn(cacheRootAbs);
        try
        {
            string contents;
            try { contents = File.ReadAllText(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            var stored = OpenCommonwealth.Services.Papyrus.ScriptCacheStageSupport.DeserializeSourceJson(contents);
            if (stored is { DataFolder.Length: > 0 } && (stored.Mo2Path is null) == (stored.Profile is null)
                && stored.Mo2Path?.Trim() != "" && stored.Profile?.Trim() != "") return new GameDataSource(stored.Mo2Path, stored.Profile, stored.DataFolder);
            DebugLog.Warn("ConvertSourceFile", $"{Path.GetFileName(path)} is incomplete (it needs a data folder, and an MO2 path and profile together or neither); using the vanilla data folder");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            DebugLog.Warn("ConvertSourceFile", $"{Path.GetFileName(path)} could not be read; using the vanilla data folder", e.Message);
            return null;
        }
    }
}
}
