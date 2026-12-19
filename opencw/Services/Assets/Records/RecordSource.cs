namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;


public static class RecordFingerprint
{
    public const int KeepFingerprintDirs = 4;
    public const int ManifestFormatVersion = 1;
    public const int ConverterFormat = 8;

    public readonly record struct RecordCacheArtifact(string Name, string Sha256, long Bytes);

    public static IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> PluginStats(RadicleEnvironment env)
    {
        foreach (var plugin in env.Plugins)
            yield return PluginStamp.Stat(Path.GetFileName(plugin.Path), plugin.Path);
    }

    public static string PluginsHash(RadicleEnvironment env) => PluginStamp.PluginsHash(PluginStats(env));

    private static readonly object PluginsCacheGate = new();
    private static (object Env, string Hash)? _pluginsCache;
    private static bool _pluginsFailureLogged;

    public static string? PluginsHashOrNull(RadicleEnvironment? env)
    {
        if (env is not { } radicle) return Uncomputable("no Radicle environment is loaded");
        lock (PluginsCacheGate)
        {
            if (_pluginsCache is { } hit && ReferenceEquals(hit.Env, radicle)) return hit.Hash;
            try
            {
                var hash = PluginsHash(radicle);
                _pluginsCache = (radicle, hash);
                return hash;
            }
            catch (Exception e) { return Uncomputable(e.Message); }
        }
    }

    private static string? Uncomputable(string reason)
    {
        if (!_pluginsFailureLogged)
        {
            _pluginsFailureLogged = true;
            Godot.GD.PushWarning($"[Stamp] the plugin set hash could not be computed ({reason}); compiled scenes and navmeshes " +
                                 "cannot be checked for staleness and are treated as stale.");
        }
        return null;
    }

    public static IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> PluginStats(IEnumerable<string> pluginPaths) =>
        pluginPaths.Select(path => PluginStamp.Stat(Path.GetFileName(path), path));

    public static string LoadOrderHash(RadicleEnvironment env, int converterFormat = 0) =>
        LoadOrderHash(PluginStats(env), converterFormat);

    public static string LoadOrderHash(IEnumerable<string> pluginPaths, int converterFormat = 0) =>
        LoadOrderHash(PluginStats(pluginPaths), converterFormat);

    private static string LoadOrderHash(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins, int converterFormat)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"radicle {RadiclePin.Commit}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"abi {RadiclePin.AbiVersion}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"converter {converterFormat}\n"));
        PluginStamp.AppendLines(hash, plugins);
        return Sha256Hex.Hex(hash.GetHashAndReset());
    }

    public static string RecordsPath(string cacheRoot, string fingerprint) =>
        Path.Combine(cacheRoot, "records", fingerprint);

    public static string CacheDir(string cacheRoot, string fingerprint, string name) =>
        Path.Combine(RecordsPath(cacheRoot, fingerprint), name);

    public static string ContentSha256(ReadOnlySpan<byte> bytes) => Sha256Hex.Of(bytes);

    public static void WriteManifest(string fingerprintDir, string fingerprint, int converterFormat,
        RecordSource records, IReadOnlyList<RecordCacheArtifact> artifacts)
    {
        ArgumentNullException.ThrowIfNull(records);
        WriteManifest(fingerprintDir, fingerprint, converterFormat, records.Environment, artifacts);
    }

    public static void WriteManifest(string fingerprintDir, string fingerprint, int converterFormat,
        RadicleEnvironment env, IReadOnlyList<RecordCacheArtifact> artifacts)
    {
        var kept = KeptArtifacts(Path.Combine(fingerprintDir, "manifest.json"), fingerprint, artifacts);
        var manifest = new
        {
            format = ManifestFormatVersion,
            fingerprint,
            radicle_commit = RadiclePin.Commit,
            radicle_abi = RadiclePin.AbiVersion,
            converter = converterFormat,
            plugins = PluginStats(env).Select(plugin => PluginStamp.Line(plugin)).ToArray(),
            artifacts = kept.Concat(artifacts).Select(artifact => new
            {
                name = artifact.Name,
                sha256 = artifact.Sha256,
                bytes = artifact.Bytes,
            }).ToArray(),
        };
        var path = Path.Combine(fingerprintDir, "manifest.json");
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"RecordFingerprint cleanup failed for '{temp}': {e.Message}"); }
        }
    }

    public static List<RecordCacheArtifact> KeptArtifacts(string manifestPath, string fingerprint,
        IReadOnlyList<RecordCacheArtifact> written)
    {
        var kept = new List<RecordCacheArtifact>();
        try
        {
            if (!File.Exists(manifestPath)) return kept;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("fingerprint", out var recorded) || recorded.GetString() != fingerprint) return kept;
            if (!root.TryGetProperty("artifacts", out var list)) return kept;
            foreach (var item in list.EnumerateArray())
            {
                var name = item.GetProperty("name").GetString();
                if (name is null || written.Any(artifact => artifact.Name == name)) continue;
                kept.Add(new RecordCacheArtifact(name, item.GetProperty("sha256").GetString() ?? "",
                    item.GetProperty("bytes").GetInt64()));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                      or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            kept.Clear();
        }
        return kept;
    }

    public static void WriteCacheBytes(string fingerprintDir, string fileName, ReadOnlySpan<byte> bytes,
        RecordSource? records = null)
    {
        Directory.CreateDirectory(fingerprintDir);
        var path = Path.Combine(fingerprintDir, fileName);
        File.WriteAllBytes(path, bytes);
        if (records is not null)
        {
            WriteManifest(fingerprintDir, records.RecordsFingerprint(), ConverterFormat,
                records.Environment,
                [new RecordCacheArtifact(fileName, ContentSha256(bytes), bytes.Length)]);
        }

        if (records is not null)
        {
            var recordsRoot = Directory.GetParent(fingerprintDir)?.FullName;
            if (recordsRoot is not null) PruneFingerprintDirs(recordsRoot, fingerprintDir);
        }
    }

    public static void PruneFingerprintDirs(string recordsRoot, string keepFingerprintDir)
    {
        if (!string.Equals(Path.GetFileName(recordsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                "records", StringComparison.OrdinalIgnoreCase))
            return;
        if (!Directory.Exists(recordsRoot)) return;
        var keepFull = Path.GetFullPath(keepFingerprintDir);
        var dirs = new List<(string Dir, DateTime Written)>();
        foreach (var dir in Directory.EnumerateDirectories(recordsRoot))
        {
            try { dirs.Add((dir, Directory.GetLastWriteTimeUtc(dir))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"RecordFingerprint stat failed for '{dir}': {e.Message}"); }
        }

        foreach (var (dir, _) in dirs
                 .OrderByDescending(d => string.Equals(Path.GetFullPath(d.Dir), keepFull, StringComparison.OrdinalIgnoreCase))
                 .ThenByDescending(d => d.Written)
                 .Skip(KeepFingerprintDirs))
        {
            try { Directory.Delete(dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"RecordFingerprint prune failed for '{dir}': {e.Message}"); }
        }
    }
}
}

namespace OpenCommonwealth.Services
{
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Quest;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using StringTables = Radicle.Interop.StringTables;


public sealed class RecordSource : Ui.Records.IRecordSource
{
    private const int MaxUnsizedListLength = 1 << 16;

    private readonly Func<StringTables> _strings;
    private readonly Func<AssetResolver>? _archives;

    public RadicleEnvironment Environment { get; }

    public StringTables Strings => _strings();

    public RecordSource(RadicleEnvironment environment, Func<StringTables> strings, Func<AssetResolver>? archives = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(strings);
        Environment = environment;
        _strings = strings;
        _archives = archives;
    }

    public RecordSource(RadicleEnvironment environment, StringTables strings)
        : this(environment, () => strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
    }

    public string LoadOrderFingerprint(int converterFormat = 0) =>
        RecordFingerprint.LoadOrderHash(Environment, converterFormat);

    public string RecordsFingerprint() => LoadOrderFingerprint(RecordFingerprint.ConverterFormat);

    public string RecordsDirectory(string cacheRoot) => RecordFingerprint.RecordsPath(cacheRoot, RecordsFingerprint());

    public static RecordSource FromEnvironment(RadicleEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return new RecordSource(environment, () => throw new InvalidOperationException("This record source has no string tables."));
    }

    public IReadOnlyList<QuestDefinition> ReadQuests() => QuestDefinition.ReadAll(Papyrus.Records.RecordEnvironmentAdapter.Of(Environment));

    public IReadOnlyList<QuestRuntimePropertyEntry> ReadQuestProperties(QuestDefinition quest) =>
        (quest ?? throw new ArgumentNullException(nameof(quest))).ReadProperties(Papyrus.Records.RecordEnvironmentAdapter.Of(Environment));

    public (List<Ui.Workshop.ScriptObjectHit> Hits, List<string> Skipped) ScriptObjectHits(string signature, string property)
    {
        var env = Papyrus.Records.RecordEnvironmentAdapter.Of(Environment);
        var plugins = Environment.Plugins.Select(plugin => plugin.Filename).ToList();
        int OrderOf(string plugin) => plugins.FindIndex(name => string.Equals(name, plugin, StringComparison.OrdinalIgnoreCase)) is var index and >= 0 ? index : int.MaxValue;
        static string PluginOf(string formKey) => formKey.IndexOf(':') is > 0 and var colon ? formKey[(colon + 1)..] : "";
        var hits = new List<Ui.Workshop.ScriptObjectHit>();
        var skipped = new List<string>();
        foreach (var record in WinnersOf(signature))
        {
            try
            {
                var read = BaseScripts.Read(env, record);
                if (read.Scripts is null)
                {
                    if (read.Incomplete) skipped.Add($"{env.Info(record).FormKey}: its scripts could not be decoded");
                    continue;
                }
                var info = env.Info(record);
                hits.AddRange(read.Scripts.SelectMany(script => script.Properties)
                    .Where(entry => entry is { Type: "Object", Value: not null } && string.Equals(entry.Name, property, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => new Ui.Workshop.ScriptObjectHit(info.EditorId ?? info.FormKey.ToString(), entry.Value!, OrderOf(info.FormKey.Plugin), OrderOf(PluginOf(entry.Value!)))));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                skipped.Add(ex.Message);
            }
        }
        return (hits, skipped);
    }

    public PlacedReference PlacedReference(Record record) => Environment.PlacedReference(record);

    public FormKey? ResolveFormId(Record record, uint rawFormId) => Environment.ResolveFormId(record, rawFormId);

    public bool TryQuestSignature(FormKey key, out string signature)
    {
        signature = "";
        if (Environment.Winner(key) is not { } winner) return false;
        signature = Environment.Info(winner).Signature;
        return true;
    }

    public bool TryQuestPluginIndex(FormKey key, out int pluginIndex)
    {
        pluginIndex = 0;
        if (Environment.Winner(key) is not { } winner) return false;
        pluginIndex = Environment.Info(winner).PluginIndex;
        return true;
    }

    public void CopyQuestVersion(PluginFile plugin, FormKey key)
    {
        if (Environment.Winner(key) is { } winner) plugin.CopyRecordVersion(Environment, winner);
    }

    public void SortPluginMasters(PluginFile plugin) => plugin.SortMasters(Environment);

    public Record? Winner(FormKey key) => Environment.Winner(key);

    public OpenCommonwealth.Services.BaseScripts.Result BaseScriptsOf(FormKey key) => Winner(key) is { } record
        ? OpenCommonwealth.Services.BaseScripts.Read(OpenCommonwealth.Services.Papyrus.Records.RecordEnvironmentAdapter.Of(Environment), record)
        : new(null, false);

    public string? GetField(Record record, string path, int index = 0) => Environment.GetField(record, path, index);

    public bool TryListSize(Record record, string path, out int size) => Environment.TryListSize(record, path, out size);

    public RecordInfo Info(Record record) => Environment.Info(record);

    public Navigation.NavGlobalMap ReadNavGlobalMap() => Ui.Records.RadicleNavGlobalMapReader.Read(Environment);

    public NavmeshWalkView? NavmeshWalk(Record record, float linkReach) => Environment.NavmeshWalk(record, linkReach);

    public FormKey? CellOfReference(FormKey reference) => Navigation.RadicleNavTrips.CellOfReference(Environment, reference);

    public Navigation.NavSpot? LocateNav(FormKey cell, float x, float y, float z) =>
        Navigation.RadicleNavTrips.Locate(Environment, cell, x, y, z);

    public Navigation.NavTrip? PlanNavTrip(Navigation.NavSpot from, Navigation.NavSpot to, FormKey? actorKey = null) =>
        Navigation.RadicleNavTrips.Plan(Environment, from, to, actorKey: actorKey);

    public FormKey? EncounterZoneOfPlaced(FormKey key)
    {
        if (Winner(key) is not { } record) return null;
        var signature = Info(record).Signature;
        if (signature is "REFR" or "ACHR")
        {
            var zone = PlacedReference(record).EncounterZone;
            return zone is { LocalId: not 0 } found ? found : null;
        }
        return signature == "CELL" ? EncounterZoneOfCell(record) : null;
    }

    public FormKey? EncounterZoneOfCell(FormKey key) =>
        Winner(key) is { } record ? EncounterZoneOfCell(record) : null;

    private FormKey? EncounterZoneOfCell(Record cell)
    {
        var zone = Environment.Cell(cell).EncounterZone;
        return zone is { LocalId: not 0 } found ? found : null;
    }

    public SoundMarker SoundMarker(Record record) => Environment.SoundMarker(record);

    public Record? FindEditorId(string editorId, string? signature = null)
    {
        if (string.Equals(editorId, Interaction.PlayerIdentity.BaseEditorId, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(signature) || string.Equals(signature, Interaction.PlayerIdentity.BaseSignature, StringComparison.OrdinalIgnoreCase))
            && LoadSession.TryDirectPlayerRecord(Environment) is { } directPlayer)
        {
            return directPlayer;
        }
        return Ui.Records.RadicleEditorIdIndex.Find(Environment, editorId, signature);
    }

    public IReadOnlyList<Record> WinnersOf(string signature) => Environment.WinnersOf(signature);

    public IReadOnlyList<FormKey> Keywords(Record record) => Environment.RecordKeywords(record);

    public bool OwnershipAllowed(FormKey owner, FormKey actor, NpcFaction[] memberships, int ownerRank) =>
        Environment.OwnershipAllowed(owner, actor, memberships, ownerRank);

    public FormKey? LinkKey(Record record, string path, int index = 0) =>
        Environment.GetField(record, path, index) is { Length: > 0 } text && ParseKey(text, out var key) ? key : null;

    private static bool ParseKey(string text, out FormKey key)
    {
        var parsed = Ui.Records.RecordKey.TryParse(text, out var plugin, out var localId);
        key = parsed ? new FormKey(plugin, localId) : default;
        return parsed;
    }

    public Record? Link(Record record, string path, int index = 0) => LinkKey(record, path, index) is { } key ? Winner(key) : null;

    public IReadOnlyList<FormKey> LinkKeys(Record record, string listPath)
    {
        var keys = new List<FormKey>();
        if (TryListSize(record, listPath, out var size))
        {
            for (var i = 0; i < size; i++) if (LinkKey(record, listPath, i) is { } key) keys.Add(key);
            return keys;
        }
        for (var i = 0; i < MaxUnsizedListLength && Environment.GetField(record, listPath, i) is { } text; i++)
            if (text.Length > 0 && ParseKey(text, out var key)) keys.Add(key);
        return keys;
    }

    public AssetLocation? Locate(string path) => Archives.Locate(path);

    public byte[]? ReadArchive(string path) => Archives.Read(path);

    public SoundAsset? ReadSound(string name) => SoundAudio.Read(Archives, name);

    public DialogueTopic DialogueTopic(Record record) => Environment.DialogueTopic(record);

    public DialogueInfo DialogueInfo(Record record) => Environment.DialogueInfo(record);

    public DialogueInfoResult DialogueInfoResult(Record record) => Environment.DialogueInfoResult(record);

    public IReadOnlyList<Record> TopicChildren(Record record) => Environment.TopicChildren(record);

    public RecordPayload ReadPayload(Record record) => Environment.ReadPayload(record);

    public MessageRecord Message(Record record, StringTables? strings = null) => Environment.Message(record, strings);

    public IReadOnlyList<RadicleTypedCondition> ConditionParameters(Record record, IReadOnlyList<RadicleCondition> conditions) =>
        Environment.ConditionParameters(record, conditions);

    public IReadOnlyDictionary<int, FormKey> AliasVoiceTypes(string quest) =>
        Services.Papyrus.Scenes.RadicleSceneAliasReader.ReadAliasVoiceTypes(Services.Papyrus.Records.RecordEnvironmentAdapter.Of(Environment), quest);

    public IReadOnlyList<Services.Papyrus.Scenes.ProtectedAlias> ProtectedAliases(string quest) =>
        Services.Papyrus.Scenes.RadicleSceneAliasReader.ReadProtectedAliases(Services.Papyrus.Records.RecordEnvironmentAdapter.Of(Environment), quest);

    public IReadOnlyDictionary<int, FormKey> AliasDisplayNames(string quest) =>
        Services.Papyrus.Scenes.RadicleSceneSource.ReadAliasDisplayNames(Services.Papyrus.Records.RecordEnvironmentAdapter.Of(Environment), quest);

    public string? NpcDisplayName(FormKey key, StringTables? strings) =>
        NpcHeadParts.ResolveDisplayName(Environment, strings, key);

    public bool VmQuestConditionsHold(Services.Papyrus.Vm.IScriptHost host, Record record, IReadOnlyList<DialogueCondition> conditions) =>
        RadiclePackageSource.VmQuestConditionsHold(Environment, host, record, conditions);

    public object EnvironmentToken => Environment;

    public IReadOnlyList<FormKey> FormLinks(Record record, string subrecord) => Environment.FormLinks(record, subrecord);

    public TextureSetInfo? TextureSet(FormKey key) =>
        Winner(key) is { } record && Info(record).Signature == "TXST" ? Environment.TextureSet(record) : null;

    public Services.Papyrus.Natives.EquipSlot? EquipSlot(Record record) =>
        Services.Papyrus.Natives.RadicleEquipSlots.Read(Services.Papyrus.Records.RecordEnvironmentAdapter.Of(Environment), record);

    public double? GlobalValue(Record record, bool constantOnly = false) => Environment.GlobalValue(record, constantOnly).Value;

    public IReadOnlyList<RadicleCondition> Conditions(Record record, string? scopePath = null) =>
        Environment.Conditions(record, scopePath);

    public IReadOnlyList<ConditionInput> ConditionInputs(Record record, IReadOnlyList<RadicleCondition> conditions, IConditionLiveState state) =>
        Environment.ConditionInputs(record, conditions, state);

    public void PrimePlayer(Services.Papyrus.LiveState.LiveStateStore store) =>
        RadiclePackageSource.PrimePlayer(Environment, store);

    public Idle Idle(Record record) => Environment.Idle(record);

    public QuestEnvRead? ReadQuestStructure(FormKey key) => QuestStructure.ReadEnv(Environment, key);

    public (int Alias, string Item)[] QuestDeathItems(FormKey quest)
    {
        var found = new List<(int Alias, string Item)>();
        foreach (var alias in ReadQuestStructure(quest)?.Structure.Aliases ?? [])
            foreach (var link in alias.Links ?? [])
                if (alias.Id is { } id && link is { Kind: Radicle.Interop.Native.QuestAliasLinkKind.DeathItem, Form: { } form })
                    found.Add(((int)id, Ui.Records.RecordKey.Format(form)));
        return found.ToArray();
    }

    public RecordContainer Container(Record record) => Environment.Container(record);

    public CellInfo Cell(Record record) => Environment.Cell(record);

    public Scene Scene(Record record) => Environment.Scene(record);

    public FormKey? PlayerBaseKey() => RadicleNpcRecords.PlayerBaseKey(Environment);

    private AssetResolver Archives => _archives?.Invoke() ?? throw new InvalidOperationException("This record source has no archives.");
}
}
