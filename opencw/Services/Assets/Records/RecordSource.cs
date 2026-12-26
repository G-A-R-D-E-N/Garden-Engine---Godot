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
    public const int KeepFingerprintDirs = QuestCacheStore.KeepFingerprintDirs;
    public const int ManifestFormatVersion = QuestCacheStore.ManifestFormatVersion;
    public const int ConverterFormat = PluginStamp.ConverterFormat;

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

    private static string LoadOrderHash(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins, int converterFormat) =>
        PluginStamp.LoadOrderHash(RadiclePin.Commit, RadiclePin.AbiVersion, converterFormat, plugins);

    public static string RecordsPath(string cacheRoot, string fingerprint) =>
        QuestCacheStore.RecordsPath(cacheRoot, fingerprint);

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
        RadicleEnvironment env, IReadOnlyList<RecordCacheArtifact> artifacts) =>
        QuestCacheStore.WriteManifest(
            fingerprintDir,
            fingerprint,
            converterFormat,
            env.Plugins.Select(plugin => plugin.Path).ToList(),
            artifacts.Select(artifact => new QuestCacheStore.RecordCacheArtifact(artifact.Name, artifact.Sha256, artifact.Bytes)).ToList());

    public static List<RecordCacheArtifact> KeptArtifacts(string manifestPath, string fingerprint,
        IReadOnlyList<RecordCacheArtifact> written) =>
        QuestCacheStore.KeptArtifacts(
                manifestPath,
                fingerprint,
                written.Select(artifact => new QuestCacheStore.RecordCacheArtifact(artifact.Name, artifact.Sha256, artifact.Bytes)).ToList())
            .Select(artifact => new RecordCacheArtifact(artifact.Name, artifact.Sha256, artifact.Bytes))
            .ToList();

    public static void WriteCacheBytes(string fingerprintDir, string fileName, ReadOnlySpan<byte> bytes,
        RecordSource? records = null) =>
        QuestCacheStore.WriteCacheBytes(
            fingerprintDir,
            fileName,
            bytes,
            records?.Environment.Plugins.Select(plugin => plugin.Path).ToList());

    public static void PruneFingerprintDirs(string recordsRoot, string keepFingerprintDir) =>
        QuestCacheStore.PruneFingerprintDirs(recordsRoot, keepFingerprintDir);
}

public static class EnvPluginStamps
{
    private static readonly HashSet<string> PlacementSignatures = new(StringComparer.Ordinal)
    {
        "CELL", "LAND", "NAVM", "REFR", "ACHR", "PGRE", "PMIS", "PHZD", "PARW", "PBAR", "PBEA", "PCON", "PFLA",
    };

    private static readonly HashSet<string> EnableParentSignatures = new(StringComparer.Ordinal) { "REFR", "ACHR" };

    private const int EnableChainLimit = 16;

    private static readonly object Gate = new();
    private static (object Env, CellPluginStamp? Stamp, SettledReads<FormKey, int[]> Contributors, SettledReads<FormKey, IReadOnlyDictionary<Godot.Vector2I, int[]>> Persistent)? _cache;

    // Null means the shared plugin set could not be computed; callers then stamp against the whole plugin set.
    public static CellPluginStamp? For(RadicleEnvironment? env)
    {
        if (env is null) return null;
        lock (Gate)
        {
            if (_cache is { } hit && ReferenceEquals(hit.Env, env)) return hit.Stamp;
            CellPluginStamp? stamp = null;
            try { stamp = new CellPluginStamp(RecordFingerprint.PluginStats(env).ToList(), SharedPlugins(env)); }
            catch (Exception e)
            {
                Godot.GD.PushWarning($"[Stamp] the shared plugin set could not be computed ({e.Message}); cells are stamped against the whole plugin set until the load order changes.");
            }
            _cache = (env, stamp, new(e => e is RadicleException), new(e => e is RadicleException));
            return stamp;
        }
    }

    // Plugins whose records a cell build reads for this cell: the cell, its placed children, its land and their enable parents.
    public static int[] Contributors(RadicleEnvironment env, FormKey cell)
    {
        SettledReads<FormKey, int[]>? known;
        lock (Gate) known = _cache is { } hit && ReferenceEquals(hit.Env, env) ? hit.Contributors : null;
        return known?.Get(cell, key => ReadContributors(env, key)) ?? ReadContributors(env, cell);
    }

    public static void ForgetFailures(RadicleEnvironment? env)
    {
        lock (Gate)
        {
            if (_cache is not { } hit || !ReferenceEquals(hit.Env, env)) return;
            hit.Contributors.ForgetFailures();
            hit.Persistent.ForgetFailures();
        }
    }

    // Plugins whose persistent (top cell) references sit in each bucket, with their enable parents; ground occlusion and pockets read them from every cell near the bucket.
    public static IReadOnlyDictionary<Godot.Vector2I, int[]> PersistentContributors(RadicleEnvironment env, FormKey topCell)
    {
        SettledReads<FormKey, IReadOnlyDictionary<Godot.Vector2I, int[]>>? known;
        lock (Gate) known = _cache is { } hit && ReferenceEquals(hit.Env, env) ? hit.Persistent : null;
        return known?.Get(topCell, key => ReadPersistentContributors(env, key)) ?? ReadPersistentContributors(env, topCell);
    }

    public static IEnumerable<int> PersistentAround(RadicleEnvironment env, FormKey topCell, IEnumerable<Godot.Vector2I> buckets)
    {
        var all = PersistentContributors(env, topCell);
        return buckets.SelectMany(bucket => all.TryGetValue(bucket, out var plugins) ? plugins : []);
    }

    // Stamp of a recorded value against the loaded plugins, counting plugins that contribute to the given cells and persistent buckets now.
    public static string? Current(RadicleEnvironment? env, string? recorded, IEnumerable<string>? cellKeys, string? topCell = null, IEnumerable<Godot.Vector2I>? buckets = null)
    {
        if (For(env) is not { } stamps) return RecordFingerprint.PluginsHashOrNull(env);
        if (!CellPluginStamp.IsPerCell(recorded)) return stamps.Current(recorded);
        if (cellKeys != null && buckets == null) return null;
        try
        {
            IEnumerable<int> required = cellKeys?.SelectMany(key => GameLoader.TryParseKey(key, out var parsed) ? Contributors(env!, parsed) : []) ?? [];
            if (buckets != null && topCell != null && GameLoader.TryParseKey(topCell, out var top)) required = required.Concat(PersistentAround(env!, top, buckets));
            return stamps.Current(recorded, required);
        }
        catch (RadicleException) { return null; }
    }

    private static IReadOnlyDictionary<Godot.Vector2I, int[]> ReadPersistentContributors(RadicleEnvironment env, FormKey topCell)
    {
        var byBucket = new Dictionary<Godot.Vector2I, SortedSet<int>>();
        var winners = new Dictionary<FormKey, (Godot.Vector2I? Bucket, int Plugin)>();
        foreach (var child in env.CellChildren(topCell))
        {
            if (!CellService.IsPlaced(env, child.Record)) continue;
            var info = env.Info(child.Record);
            var bucket = PersistentBucket(env, child.Record, info);
            winners[info.FormKey] = (bucket, info.PluginIndex);
            if (bucket is not { } at) continue;
            var plugins = BucketPlugins(byBucket, at);
            plugins.Add(info.PluginIndex);
            if (EnableParentSignatures.Contains(info.Signature)) AddEnableParents(env, child.Record, plugins);
        }
        AddOverriddenBuckets(env, winners, byBucket);
        return byBucket.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }

    private static Godot.Vector2I? PersistentBucket(RadicleEnvironment env, Record record, RecordInfo info)
    {
        if (env.PlacedReference(record).Position is { } position) return Worldspace.WorldGrid.BucketOfFo4Position(position.X, position.Y);
        if (!info.Deleted) Godot.GD.PushWarning($"[Stamp] persistent reference {info.FormKey} has no position and is not counted in any bucket.");
        return null;
    }

    private static SortedSet<int> BucketPlugins(Dictionary<Godot.Vector2I, SortedSet<int>> byBucket, Godot.Vector2I bucket)
    {
        if (!byBucket.TryGetValue(bucket, out var plugins)) byBucket[bucket] = plugins = new SortedSet<int>();
        return plugins;
    }

    private static void AddOverriddenBuckets(RadicleEnvironment env, Dictionary<FormKey, (Godot.Vector2I? Bucket, int Plugin)> winners, Dictionary<Godot.Vector2I, SortedSet<int>> byBucket)
    {
        if (winners.Count == 0) return;
        var count = env.Plugins.Count;
        for (var plugin = 0; plugin < count; plugin++)
            foreach (var record in env.PluginRecords(plugin))
            {
                var info = env.Info(record);
                if (!winners.TryGetValue(info.FormKey, out var winner) || winner.Plugin == plugin || !CellService.IsPlaced(env, record)) continue;
                if (env.PlacedReference(record).Position is not { } position) continue;
                var former = Worldspace.WorldGrid.BucketOfFo4Position(position.X, position.Y);
                if (winner.Bucket == former) continue;
                var plugins = BucketPlugins(byBucket, former);
                plugins.Add(plugin);
                plugins.Add(winner.Plugin);
            }
    }

    private static int[] ReadContributors(RadicleEnvironment env, FormKey cell)
    {
        var plugins = new SortedSet<int>();
        if (env.Winner(cell) is { } record) plugins.Add(env.Info(record).PluginIndex);
        foreach (var child in env.CellChildren(cell))
        {
            var info = env.Info(child.Record);
            plugins.Add(info.PluginIndex);
            if (EnableParentSignatures.Contains(info.Signature)) AddEnableParents(env, child.Record, plugins);
        }
        if (env.CellLandscape(cell) is { } land) plugins.Add(env.Info(land).PluginIndex);
        return plugins.ToArray();
    }

    private static void AddEnableParents(RadicleEnvironment env, Record placed, SortedSet<int> plugins)
    {
        var seen = new HashSet<FormKey>();
        for (var depth = 0; depth < EnableChainLimit && env.PlacedReference(placed).EnableParent is { } parent && seen.Add(parent); depth++)
        {
            if (env.Winner(parent) is not { } winner) return;
            plugins.Add(env.Info(winner).PluginIndex);
            placed = winner;
        }
    }

    private static List<int> SharedPlugins(RadicleEnvironment env)
    {
        var shared = new List<int>();
        var count = env.Plugins.Count;
        for (var plugin = 0; plugin < count; plugin++)
        {
            foreach (var record in env.PluginRecords(plugin))
            {
                var info = env.Info(record);
                if (PlacementSignatures.Contains(info.Signature)) continue;
                if (env.Winner(info.FormKey) is not { } winner || env.Info(winner).PluginIndex != plugin) continue;
                shared.Add(plugin);
                break;
            }
        }
        return shared;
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

    public IReadOnlyList<QuestDefinition> ReadStoredQuests() =>
        EnvQuestBulk.Read(Environment).Select(row => new QuestDefinition(row.Key, row.StartGameEnabled, row.Structure)).ToList();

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

    public string? PrimaryModelPath(FormKey key) => Winner(key) is { } record ? Environment.PrimaryModelPath(record) : null;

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

    public FormKey? EncounterZoneOfPlaced(FormKey key) =>
        Winner(key) is { } record ? Ui.Records.EncounterZones.Of(Environment, record) : null;

    public FormKey? EncounterZoneOfCell(FormKey key) => EncounterZoneOfPlaced(key);

    public FormKey? EncounterZoneOfWorldspace(FormKey key) => EncounterZoneOfPlaced(key);

    public SoundMarker SoundMarker(Record record) => Environment.SoundMarker(record);

    public Record? FindEditorId(string editorId, string? signature = null) =>
        Ui.Records.RadicleEditorIdIndex.Find(Environment, editorId, signature);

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

    public Services.Conditions.CtdaOutcome JudgeVmQuestConditions(Services.Papyrus.Vm.IScriptHost host, Record record, IReadOnlyList<DialogueCondition> conditions) =>
        RadiclePackageSource.JudgeVmQuestConditions(Environment, host, record, conditions);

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

    public QuestEnvRead? ReadQuestStructure(FormKey key) =>
        QuestStructure.ReadEnv(Environment, key) is { } read ? read with { Structure = read.Structure.WithAliasIds() } : null;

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
