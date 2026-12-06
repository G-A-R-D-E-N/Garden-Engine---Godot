namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Radicle.Interop;
using OpenCommonwealth;
using OpenCommonwealth.Services.Papyrus.Quest;

public static class PapyrusCacheConversion
{
    public static ScriptCacheBuildResult Build(RecordSource records, IReadOnlyList<string> dataRoots,
        string dataFolder, string? cacheRoot = null, IReadOnlyList<string>? pluginOrder = null,
        string? assetCacheRoot = null) =>
        Build(records?.Environment ?? throw new ArgumentNullException(nameof(records)), dataRoots, dataFolder, cacheRoot,
            pluginOrder, records, assetCacheRoot);

    public static ScriptCacheBuildResult Build(RadicleEnvironment environment, IReadOnlyList<string> dataRoots,
        string dataFolder, string? cacheRoot = null, IReadOnlyList<string>? pluginOrder = null) =>
        Build(environment, dataRoots, dataFolder, cacheRoot, pluginOrder, null);

    private static ScriptCacheBuildResult Build(RadicleEnvironment environment, IReadOnlyList<string> dataRoots,
        string dataFolder, string? cacheRoot, IReadOnlyList<string>? pluginOrder, RecordSource? records,
        string? assetCacheRoot = null)
    {
        var plugins = environment.Plugins.Select(plugin => plugin.Filename).ToList();
        var archives = GameLoader.ArchiveOrder(dataRoots, plugins);
        using var scripts = OpenedScriptSet.Open(dataRoots, archives);
        var result = ScriptCacheBuilder.Build(scripts, dataFolder, cacheRoot,
            records is null ? RadicleQuestStartup.Build(environment) : RadicleQuestStartup.Build(records), dataRoots,
            pluginOrder);
        if (records is not null)
            TryMirrorQuestStartup(records, cacheRoot ?? ScriptCacheLayout.DefaultRoot, assetCacheRoot);
        return result;
    }

    public static string BakeQuestStartup(RecordSource records, string assetCacheRoot, string? requiredSha)
    {
        var questBytes = QuestStartupDatabase.ToBytes(RadicleQuestStartup.Build(records));
        var sha = ScriptCacheBuilder.Fingerprint(questBytes);
        if (!string.Equals(sha, requiredSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"the quest start data hash {sha} does not match the script cache manifest ({requiredSha ?? "no manifest"})");
        WriteQuestStartup(records, questBytes, assetCacheRoot);
        return sha;
    }

    private static void WriteQuestStartup(RecordSource records, byte[] questBytes, string assetCacheRoot)
    {
        RecordFingerprint.WriteCacheBytes(records.RecordsDirectory(assetCacheRoot), ScriptCacheLayout.QuestStartupFileName, questBytes, records);
        QuestOwnerCache.Bake(records, assetCacheRoot);
    }

    public static void TryMirrorQuestStartup(RecordSource records, string scriptCacheRoot, string? assetCacheRoot)
    {
        try
        {
            var questBytes = File.ReadAllBytes(ScriptCacheLayout.QuestStartupPath(scriptCacheRoot));
            WriteQuestStartup(records, questBytes, assetCacheRoot ?? ProjectSettings.GlobalizePath(AssetCachePaths.Root));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RadicleException)
        {
        }
    }
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System.Diagnostics;
using System.IO;

public static class PapyrusSourceCompiler
{
    public static ProcessStartInfo CreateStartInfo(string compiler, string source, string flags,
        IReadOnlyList<string> imports, string output)
    {
        compiler = ExistingFile(compiler);
        source = ExistingFile(source);
        flags = ExistingFile(flags);
        if (!Path.GetExtension(source).Equals(".psc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a single .psc source file.", nameof(source));
        var sourceDirectory = Path.GetDirectoryName(source)!;
        var paths = new[] { sourceDirectory }.Concat(imports.Select(Path.GetFullPath)).Distinct().ToArray();
        foreach (var path in paths)
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("Import directory not found: " + path);
            if (path.Contains(';')) throw new ArgumentException("Import directories cannot contain semicolons.", nameof(imports));
        }
        if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("Select an output directory.", nameof(output));
        var start = new ProcessStartInfo(compiler)
        {
            WorkingDirectory = sourceDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { source, "-f=" + flags, "-i=" + string.Join(';', paths), "-o=" + Path.GetFullPath(output), "-ignorecwd" })
            start.ArgumentList.Add(argument);
        return start;
    }

    private static string ExistingFile(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("File not found: " + path, path);
        return path;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

public static class QuestOwnerCache
{
    public const string FileName = "quest_owners.txt";
    private const string Header = "questowners 1";

    public static IReadOnlyList<string> Live(RadicleEnvironment env) =>
        env.WinnersOf("QUST").Select(quest => env.Info(quest).FormKey.ToString()).ToList();

    public static void Bake(RecordSource records, string assetCacheRoot) =>
        RecordFingerprint.WriteCacheBytes(records.RecordsDirectory(assetCacheRoot),
            FileName, Encode(Live(records.Environment)), records);

    public static IReadOnlyList<string> Resolve(RecordSource records, string assetCacheRoot) =>
        Resolve(records.RecordsDirectory(assetCacheRoot), () => Live(records.Environment));

    internal static IReadOnlyList<string> Resolve(string recordsDir, Func<IReadOnlyList<string>> live) =>
        Read(Path.Combine(recordsDir, FileName)) ?? live();

    internal static byte[] Encode(IReadOnlyList<string> owners) =>
        Encoding.UTF8.GetBytes(Header + "\n" + string.Concat(owners.Select(owner => owner + "\n")) + "end " + owners.Count + "\n");

    internal static IReadOnlyList<string>? Decode(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || lines[0] != Header || lines[^1] != "end " + (lines.Length - 2)) return null;
        return lines[1..^1];
    }

    private static IReadOnlyList<string>? Read(string path)
    {
        try { return File.Exists(path) ? Decode(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.IO;

public static class QuestStartupCacheReader
{
    public static byte[] Read(string cacheRoot, ScriptCacheManifest manifest, string? assetCacheRoot = null) =>
        Read(cacheRoot, manifest, assetCacheRoot, null);

    public static byte[] Read(string cacheRoot, ScriptCacheManifest manifest, string? assetCacheRoot, int? sessionId)
    {
        if (assetCacheRoot is not null && GameLoader.HasLoadOrder)
        {
            try
            {
                var lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
                if (lockHere) GameLoader.EnvLifetime.EnterReadLock();
                try
                {
                    if (sessionId is null || sessionId == GameLoader.SessionId)
                    {
                        var recordsPath = Path.Combine(
                            GameLoader.Records.RecordsDirectory(assetCacheRoot),
                            ScriptCacheLayout.QuestStartupFileName);
                        if (File.Exists(recordsPath))
                        {
                            var recordsBytes = File.ReadAllBytes(recordsPath);
                            if (ScriptCacheBuilder.Fingerprint(recordsBytes) == manifest.QuestStartupSha256)
                                return recordsBytes;
                            try { File.Delete(recordsPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
            }
            catch (Exception)
            {
            }
        }

        return ScriptCacheBuilder.ReadQuestStartupFromScriptCache(cacheRoot, manifest);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;

public static class ScriptCacheLoadOrder
{
    public static IReadOnlyList<string> Current() => Require(GameLoader.PluginPaths);

    public static IReadOnlyList<string> Require(IReadOnlyList<string> requested) =>
        requested.Count > 0 ? requested : throw new InvalidOperationException(
            "no plugin load order is active, so the script cache cannot be checked against it; load a profile before starting Papyrus");
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Quest;

public static partial class RadicleQuestStartup
{
    public static IReadOnlyList<QuestStartupInput> Build(RecordSource records) =>
        Build(records?.Environment ?? throw new ArgumentNullException(nameof(records)));
    public static IReadOnlyList<QuestStartupInput> Build(RecordSource records, IReadOnlySet<string> quests) =>
        Build(records?.Environment ?? throw new ArgumentNullException(nameof(records)), quests);

    public static QuestStartupInput? BuildOne(RecordSource records, string quest) =>
        BuildOne(records?.Environment ?? throw new ArgumentNullException(nameof(records)), quest);

    public static IReadOnlyList<QuestStartupInput> BuildFor(RecordSource records, IReadOnlySet<string> quests) =>
        BuildFor(records?.Environment ?? throw new ArgumentNullException(nameof(records)), quests);
}
}
