using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Vats;

namespace OpenCommonwealth;

public sealed class RecordReadScope : IDisposable
{
    private bool _ownsLock;

    internal RecordReadScope()
    {
        _ownsLock = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (_ownsLock) GameLoader.EnvLifetime.EnterReadLock();
    }

    public RecordSource Records => GameLoader.Records;

    public void Dispose()
    {
        if (!_ownsLock) return;
        _ownsLock = false;
        GameLoader.EnvLifetime.ExitReadLock();
    }
}

internal static class PlayRecordAccess
{
    public static bool HasRecords => GameLoader.HasLoadOrder;

    public static int RecordSessionId => GameLoader.SessionId;

    public static bool IsRecordLockHeld =>
        GameLoader.EnvLifetime.IsReadLockHeld || GameLoader.EnvLifetime.IsWriteLockHeld;

    public static bool TryParseFormKey(string text, out Radicle.Interop.FormKey key) =>
        GameLoader.TryParseKey(text, out key);

    public static bool TryReadRecords(Action<RecordSource> read, Action<Exception>? onError = null)
    {
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (!GameLoader.HasLoadOrder) return false;
            read(GameLoader.Records);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static bool TryReadRecords<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null)
    {
        value = default!;
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (!GameLoader.HasLoadOrder) return false;
            value = read(GameLoader.Records);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static bool TryReadActiveRecords<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null)
    {
        value = default!;
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return false;
            value = read(records);
            return true;
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            return false;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static IRecordReader? ActiveReaderFor(object env) =>
        TryReadActiveRecords(records => ReferenceEquals(records.Environment, env) ? (IRecordReader)new RadicleRecordReader(records) : null, out var active)
            ? active
            : null;

    private static readonly object ReaderGate = new();
    private static readonly LoadSession.EnvStamp ReaderStamp = new();
    private static RadicleRecordReader? _cachedReader;

    public static IReadOnlyList<Radicle.Interop.OmodPropertyEntry>? ReadOmodProperties(string modKey)
    {
        var take = !IsRecordLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return null;
            return OmodReader(records).OmodProperties(modKey);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"PlayRecordAccess.ReadOmodProperties record read failed: {ex.Message}");
            return null;
        }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    private static RadicleRecordReader OmodReader(RecordSource records)
    {
        lock (ReaderGate)
        {
            if (_cachedReader is { } cached && ReaderStamp.Is(records.Environment)) return cached;
            var reader = new RadicleRecordReader(records)
            {
                OnFailure = ex => GD.PushWarning($"PlayRecordAccess OMOD record read failed: {ex.Message}"),
            };
            _cachedReader = reader;
            ReaderStamp.Changed(records.Environment);
            return reader;
        }
    }

    public static ITerminalRecords CreateTerminalRecords(RadicleLockFacts? lockFacts) =>
        new RadicleTerminalRecords(new RadicleRecordReader(GameLoader.Records), lockFacts);

    public static IBodyPartSource CreateBodyPartSource() =>
        new LockedBodyParts(new RadicleBodyPartSource(new RadicleRecordReader(GameLoader.Records)));

    public static IEncounterZoneLookup CreateEncounterZoneLookup() => LockedEncounterZoneLookup.Instance;

    private static readonly object CharGenCatalogGate = new();
    private static int _charGenCatalogSession = -1;
    private static CharGenCatalog? _cachedCharGenCatalog;

    public static CharGenCatalog LoadCharGenCatalog()
    {
        int session = GameLoader.SessionId;
        lock (CharGenCatalogGate)
        {
            if (_cachedCharGenCatalog is not null && _charGenCatalogSession == session)
                return _cachedCharGenCatalog;
        }
        CharGenCatalog.TypedFaceGenProvider ??= CharGenCatalog.FromTypedFaceGen;
        if (!TryReadRecords(records => CharGenCatalog.FromDoorway(RadicleCharGenRecordDoorway.Create(records, HairColorRamp.Reader(records))), out var catalog,
                ex => GD.PushWarning($"PlayRecordAccess.LoadCharGenCatalog record read failed: {ex.Message}")))
            return CharGenCatalog.Empty;
        lock (CharGenCatalogGate)
        {
            if (GameLoader.SessionId == session)
            {
                _cachedCharGenCatalog = catalog;
                _charGenCatalogSession = session;
            }
        }
        return catalog;
    }

    public static void PreloadCharGenCatalogAsync()
    {
        if (!GameLoader.HasLoadOrder) return;
        int session = GameLoader.SessionId;
        lock (CharGenCatalogGate)
        {
            if (_cachedCharGenCatalog is not null && _charGenCatalogSession == session)
                return;
        }
        _ = System.Threading.Tasks.Task.Run(static () =>
        {
            try { LoadCharGenCatalog(); }
            catch (Exception ex) { GD.PushWarning($"PlayRecordAccess.PreloadCharGenCatalogAsync failed: {ex.Message}"); }
        });
    }

    private static readonly object DefaultNameGate = new();
    private static int _defaultNameSession = -1;
    private static string? _cachedMaleName;
    private static string? _cachedFemaleName;

    public static (string Male, string Female)? CachedDefaultPlayerNames =>
        _defaultNameSession == GameLoader.SessionId && _cachedMaleName is not null && _cachedFemaleName is not null
            ? (_cachedMaleName, _cachedFemaleName)
            : null;

    public static string ReadDefaultPlayerName(string? sex = null)
    {
        var normalized = CharGenDefaults.NormalizeSex(sex);
        lock (DefaultNameGate)
        {
            var cached = CachedDefaultPlayerNames;
            if (cached is { } hit) return string.Equals(normalized, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? hit.Female : hit.Male;
            if (!TryReadRecords(records => CharGenCatalog.ReadDefaultNames(RadicleCharGenRecordDoorway.Create(records)), out var pair,
                    ex => GD.PushWarning($"PlayRecordAccess.ReadDefaultPlayerName record read failed: {ex.Message}")))
                return CharGenDefaults.FallbackName;
            if (pair.Male is null || pair.Female is null) return CharGenDefaults.FallbackName;
            _cachedMaleName = pair.Male;
            _cachedFemaleName = pair.Female;
            _defaultNameSession = GameLoader.SessionId;
            return string.Equals(normalized, CharGenDefaults.Female, StringComparison.OrdinalIgnoreCase) ? pair.Female : pair.Male;
        }
    }

    public static string? ReadDataText(string relativePath, out Exception? archiveError)
    {
        archiveError = null;
        var localPath = relativePath.Replace('/', Path.DirectorySeparatorChar);
        string? path = GameLoader.DataRoots.Select(root => Path.Combine(root, localPath)).FirstOrDefault(File.Exists);
        if (path is not null)
            return File.ReadAllText(path);
        try
        {
            if (GameLoader.RadicleArchives.Read(relativePath) is { } bytes)
                return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            archiveError = ex;
        }
        return null;
    }

    public static RecordSource WrapEnvironment(Radicle.Interop.RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new RecordSource(env, static () => throw new InvalidOperationException("StringTables are not available for a raw RadicleEnvironment."));
    }

    public static List<string> PluginFilenames(RecordSource records) =>
        records.Environment.Plugins.Select(plugin => plugin.Filename).ToList();

    public static List<(string Filename, string Path)> PluginFiles(RecordSource records) =>
        records.Environment.Plugins.Select(plugin => (plugin.Filename, plugin.Path)).ToList();

    public static bool TryResolvePlayerBaseKey(out Radicle.Interop.FormKey key)
    {
        key = default;
        if (!GameLoader.HasLoadOrder) return false;
        return TryReadRecords(records => TryResolvePlayerBaseKey(records, out var found) ? found : (Radicle.Interop.FormKey?)null,
            out var resolved,
            ex => GD.PushWarning($"PlayRecordAccess.TryResolvePlayerBaseKey record read failed: {ex.Message}"))
            && resolved is { } value && (key = value) != default;
    }

    public static bool TryResolvePlayerBaseKey(RecordSource records, out Radicle.Interop.FormKey key)
    {
        ArgumentNullException.ThrowIfNull(records);
        key = default;
        try
        {
            key = records.FindEditorId("Player", "NPC_") is { } record
                ? records.Info(record).FormKey
                : default;
            return key != default;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"PlayRecordAccess.TryResolvePlayerBaseKey record read failed: {ex.Message}");
            key = default;
            return false;
        }
    }

    public static Radicle.Interop.DialogueInfoResult ReadDialogueInfoResult(RecordSource records, Radicle.Interop.Record info) =>
        records.Environment.DialogueInfoResult(info);

    public static Radicle.Interop.FormKey? ResolveFormId(RecordSource records, Radicle.Interop.Record info, uint raw) =>
        records.Environment.ResolveFormId(info, raw);

    public static Radicle.Interop.RadicleTypedCondition[] ReadTypedConditions(
        RecordSource records,
        Radicle.Interop.Record record,
        IReadOnlyList<Radicle.Interop.DialogueCondition> rows) =>
        records.Environment.ConditionParameters(record, rows.Select(OpenCommonwealth.ConditionFunctions.ToRadicle).ToArray()).ToArray();

    public static Radicle.Interop.DialogueInfo ReadDialogueInfo(RecordSource records, Radicle.Interop.Record info) =>
        records.Environment.DialogueInfo(info);

    public static (Radicle.Interop.Native.NameKind Kind, string? Text, uint StringId) ReadShortName(RecordSource records, Radicle.Interop.Record record)
    {
        var shortName = records.Environment.ShortName(record);
        return (shortName.Kind, shortName.Text, shortName.StringId);
    }

    public static (Radicle.Interop.Native.NpcTemplateReason Reason, Radicle.Interop.FormKey Source) ReadNpcTemplateSource(RecordSource records, Radicle.Interop.Record record, Radicle.Interop.Native.NpcTemplateSlot slot)
    {
        var source = records.Environment.NpcTemplateSource(record, slot);
        return (source.Reason, source.Source);
    }

    public static Radicle.Interop.Record[] ReadTopicChildren(RecordSource records, Radicle.Interop.Record topic) =>
        records.Environment.TopicChildren(topic).ToArray();

    public static int SelectStandardFileIndex(int count, int draw, int? previous) =>
        Radicle.Interop.RadicleEnvironment.SelectStandardFileIndex(count, draw, previous);

    public static int? SelectRateFileIndex(IReadOnlyList<Radicle.Interop.SoundRateFile> files, uint rpm) =>
        Radicle.Interop.RadicleEnvironment.SelectRateFileIndex(files, rpm);

    public static double SoundFrequencyFactor(sbyte shift) =>
        Radicle.Interop.RadicleEnvironment.SoundFrequencyFactor(shift);

    public static bool SoundIsLooping(byte flags) =>
        Radicle.Interop.RadicleEnvironment.SoundIsLooping(flags);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Radicle.Interop.RadicleEnvironment, IReadOnlyList<OpenCommonwealth.Services.Papyrus.Quest.QuestDefinition>> QuestTables = new();

    public static IReadOnlyList<OpenCommonwealth.Services.Papyrus.Quest.QuestDefinition> ReadQuestTable(RecordSource records) =>
        QuestTables.GetValue(records.Environment, static env => OpenCommonwealth.Services.Papyrus.Quest.QuestDefinition.ReadAll(OpenCommonwealth.Services.Papyrus.Records.RecordEnvironmentAdapter.Of(env)));

    public static Radicle.Interop.QuestRuntimeData ReadQuestRuntime(RecordSource records, Radicle.Interop.FormKey quest) =>
        Radicle.Interop.QuestRuntime.Decode(records.Environment, quest);

    private sealed class LockedBodyParts(IBodyPartSource inner) : IBodyPartSource
    {
        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey)
        {
            var take = !IsRecordLockHeld;
            if (take) GameLoader.EnvLifetime.EnterReadLock();
            try { return inner.Parts(actorBaseKey); }
            finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
        }
    }

    private sealed class LockedEncounterZoneLookup : IEncounterZoneLookup
    {
        internal static readonly LockedEncounterZoneLookup Instance = new();

        public string? ZoneOfPlaced(string? placedRefKey) =>
            Lookup(placedRefKey, static (records, key) => records.EncounterZoneOfPlaced(key));

        public string? ZoneOfCell(string? cellKey) =>
            Lookup(cellKey, static (records, key) => records.EncounterZoneOfCell(key));

        private static string? Lookup(string? formKeyText, Func<RecordSource, Radicle.Interop.FormKey, Radicle.Interop.FormKey?> read)
        {
            if (OpenCommonwealth.Services.Papyrus.Lists.RuntimeFormKey.Normalize(formKeyText) is not { } normalized) return null;
            if (!TryParseFormKey(normalized, out var key)) return null;
            return TryReadActiveRecords(records => read(records, key), out var zone) && zone is { LocalId: not 0 } found
                ? string.Create(CultureInfo.InvariantCulture, $"{found.LocalId:X6}:{found.Plugin}")
                : null;
        }
    }
}
