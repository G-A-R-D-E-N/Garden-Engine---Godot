namespace OpenCommonwealth.Services
{
using System.IO;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;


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

    public (RadicleEnvironment env, List<string> plugins) Load(IProgress<(string message, double? percent)>? progress = null) => IsMo2
        ? Mo2ProfileLoader.Load(Mo2Path!, Profile!, DataFolder, progress)
        : GameLoader.BuildEnvironment(progress, DataFolder);
}
}

namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;
using Radicle.Interop;
using QuestFillType = Radicle.Interop.Native.QuestFillType;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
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
                    records.Environment,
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

    public static LinkTargets Scan(RecordSource records) =>
        Scan(records?.Environment ?? throw new ArgumentNullException(nameof(records)));

    public static LinkTargets Scan(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unresolved = new List<string>();
        void Add(RadicleKey? key)
        {
            if (key is { } k) targets.Add(k.ToString());
        }
        void AddValues(IReadOnlyList<ScriptElement>? elements, IReadOnlyList<ScriptStruct>? structs)
        {
            foreach (var e in elements ?? Array.Empty<ScriptElement>()) Add(e.Object);
            foreach (var s in structs ?? Array.Empty<ScriptStruct>())
                foreach (var m in s.Members) Add(m.Value.Object);
        }
        foreach (var signature in PlacedSignatures)
        {
            var winners = env.WinnersOf(signature);
            CellCompileMonitor.Phase($"link-targets {signature}", 0, winners.Count);
            int scanned = 0;
            foreach (var record in winners)
            {
                if ((scanned++ & 1023) == 0) { CellCompileMonitor.ThrowIfTripped(); CellCompileMonitor.Progress(scanned, winners.Count); }
                var pr = env.PlacedReference(record);
                Add(pr.EnableParent);
                Add(pr.AttachRef);
                Add(pr.Teleport?.Door);
                foreach (var a in pr.ActivateParents) Add(a.Reference);
                foreach (var l in pr.LinkedReferences) Add(l.Reference);
                foreach (var p in pr.Portals) { Add(p.Origin); Add(p.Destination); }
                foreach (var room in pr.LinkedRooms) Add(room);
                foreach (var script in pr.Scripts)
                    foreach (var property in script.Properties)
                    {
                        Add(property.Object);
                        AddValues(property.Elements, property.Structs);
                    }
            }
        }
        CellCompileMonitor.Phase("link-targets QUST");
        foreach (var row in QuestDefinition.ReadAll(env))
        {
            var quest = env.Winner(row.Key);
            if (quest is null) continue;
            foreach (var alias in row.Aliases)
                if (alias.Fill.Type == QuestFillType.SpecificReference) Add(alias.Fill.Target);
            foreach (var property in row.ReadProperties(env))
            {
                if (property.Value.ObjectFormId is { } raw)
                    try { Add(env.ResolveFormId(quest.Value, raw)); }
                    catch (RadicleException e) when (e.Status == Status.ParseError) { unresolved.Add($"{row.Key} {property.Script}.{property.Name} {raw:X8}"); }
                AddValues(property.Value.Elements, property.Value.Structs);
            }
        }
        return new LinkTargets(targets, unresolved);
    }
}
}

namespace OpenCommonwealth.Services
{
using System.Runtime.CompilerServices;
using Radicle.Interop;


internal static class RadicleNativePath
{
    private static readonly string FileName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";

    [ModuleInitializer]
    internal static void Register()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RADICLE_NATIVE_PATH"))) return;
        var beside = Path.GetDirectoryName(typeof(RadicleEnvironment).Assembly.Location);
        var dir = string.IsNullOrEmpty(beside) ? Godot.ProjectSettings.GlobalizePath("res://native/radicle/bin") : beside;
        var file = Path.Combine(dir, FileName);
        if (File.Exists(file)) RadicleLibrary.SetPath(file);
    }
}
}
