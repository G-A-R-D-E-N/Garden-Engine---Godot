using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using ExeSettingType = Radicle.Interop.Native.ExeSettingType;
using LevelReason = Radicle.Interop.Native.LevelReason;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Records;

public static class RadicleBaseScripts
{
    public static IReadOnlyList<string> Names(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try { return reader.BaseScriptNames(id); }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException or ObjectDisposedException) { return []; }
    }

    public static IReadOnlyList<string> Names(IRecordReader reader, FormKey record) => Names(reader, RecordKey.Format(record));

    public static IReadOnlyList<string> Names(RadicleEnvironment environment, FormKey record)
    {
        try { return environment.Winner(record) is { } found && environment.TryScripts(found, out var scripts) ? scripts.Select(script => script.Name).ToList() : []; }
        catch (RadicleException) { return []; }
    }
}

public sealed class RadicleRecordReader : IRecordReader
{
    private readonly IRecordSource? _source;
    private readonly RadicleEnvironment? _envOverride;
    private static readonly ConcurrentDictionary<string, EngineDefaults?> ExeDefaults = new(StringComparer.OrdinalIgnoreCase);

    public double? EngineDefault(string settingName)
    {
        var master = Safe(() => _env.Plugins.FirstOrDefault(p => p.Filename.Equals("Fallout4.esm", StringComparison.OrdinalIgnoreCase))?.Path, null);
        var root = master is null ? OpenCommonwealth.Services.ToolPaths.Fallout4Root() : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(master)));
        if (root is null)
            return null;
        return ExeDefaults.GetOrAdd(Path.Combine(root, "Fallout4.exe"), LoadExeDefaults)?.Get(settingName)
            is { Type: not ExeSettingType.String } setting ? setting.Number : null;
    }

    private static EngineDefaults? LoadExeDefaults(string executable)
    {
        try
        {
            var defaults = EngineDefaults.Load(executable);
            if (defaults is null)
                OpenCommonwealth.Core.GardenLog.Warn($"[RadicleRecordReader] no engine settings found in {executable}; callers use their fallbacks");
            return defaults;
        }
        catch (Exception ex) when (ex is RadicleException or IOException)
        {
            OpenCommonwealth.Core.GardenLog.Warn($"[RadicleRecordReader] engine settings not read from {executable}; callers use their fallbacks: {ex.Message}");
            return null;
        }
    }

    public RadicleRecordReader(IRecordSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public RadicleRecordReader(RadicleEnvironment env, StringTables strings)
        : this(new PairRecordSource(env, strings))
    {
    }

    public RadicleRecordReader(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _envOverride = env;
    }

    public IRecordSource Source => _source ?? throw new InvalidOperationException($"{nameof(RadicleRecordReader)} was constructed without an {nameof(IRecordSource)}.");

    private RadicleEnvironment _env => _source?.Environment ?? _envOverride!;

    private StringTables? _strings => _source?.Strings;

    internal RadicleEnvironment Environment => _env;

    internal static RadicleEnvironment? TryGetEnvironment(IRecordReader records) =>
        records is RadicleRecordReader radicle ? radicle._env : null;

    internal static RadicleEnvironment RequireEnvironment(IRecordReader records) =>
        TryGetEnvironment(records) ?? throw new InvalidOperationException($"Expected a {nameof(RadicleRecordReader)} doorway reader.");

    internal static string DecodeName(byte[] bytes) => GameText.Decode(bytes);

    public string? Signature(string id) => Safe(() => Find(id) is { } record ? _env.Info(record).Signature : null, null);

    public string? EditorId(string id) => Safe(() => Find(id) is { } record ? _env.Info(record).EditorId : null, null);

    public uint? RecordFlags(string id) => Safe<uint?>(() => Find(id) is { } record ? _env.Info(record).RecordFlags : null, null);

    public string? Name(string id) => Safe(() =>
    {
        if (Find(id) is not { } record)
            return null;
        return _strings?.ResolveName(record) is { } bytes ? RadicleRecordReader.DecodeName(bytes) : _env.Info(record).NameText;
    }, null);

    public string? ReferenceDisplayName(string id) => Safe<string?>(() =>
    {
        if (Find(id) is not { } record)
            return null;
        if (_env.Info(record).Signature is "REFR" or "ACHR")
        {
            if (_env.PlacedReference(record).Base is not { } baseKey || Find(RecordKey.Format(baseKey)) is not { } baseRecord)
                return null;
            record = baseRecord;
        }
        var name = _strings.ResolveName(record) is { } bytes ? DecodeName(bytes) : _env.Info(record).NameText;
        return string.IsNullOrEmpty(name) ? null : name;
    }, null);

    public IReadOnlyList<string> BaseScriptNames(string id) => Safe<IReadOnlyList<string>>(() =>
        Find(id) is { } record && _env.TryScripts(record, out var scripts)
            ? scripts.Select(script => script.Name).ToArray()
            : [], []);

    public string? BaseScriptObject(string id, string property) => Safe(() =>
        Find(id) is { } record && _env.TryScripts(record, out var scripts)
        && scripts.SelectMany(script => script.Properties).FirstOrDefault(row => row.Name.Equals(property, StringComparison.OrdinalIgnoreCase))
            is { Value: { Alias: -1, Kind: Radicle.Interop.Native.VmadValueKind.Object, ObjectFormId: not 0 } value }
        && _env.ResolveFormId(record, value.ObjectFormId) is { } key
            ? RecordKey.Format(key) : null, null);

    public string? Scalar(string id, string path) => Safe(() => Find(id) is { } record ? _env.GetField(record, path) : null, null);

    public string? Text(string id, string path) => Safe(() => _strings is not null && Find(id) is { } record ? _strings.RecordText(record, path) : null, null);

    public string? Description(string id) => Safe<string?>(() =>
    {
        if (Find(id) is not { } record || _env.ReadPayload(record).Subrecords.FirstOrDefault(field => field.Signature == "DESC") is not { Bytes: var bytes })
            return null;
        var info = _env.Info(record);
        if (!_env.Plugins[info.PluginIndex].Localized)
            return DecodeName(bytes).TrimEnd('\0');
        return bytes.Length == 4 && _strings?.Lookup(info.PluginIndex, StringTables.SourceFor(info.Signature, "DESC"), BitConverter.ToUInt32(bytes)) is { } text
            ? DecodeName(text) : null;
    }, null);

    public IReadOnlyList<string>? List(string id, string path) => Safe(() =>
        Find(id) is { } record && _env.TryListSize(record, path, out var size)
            ? Enumerable.Range(0, size).Select(index => _env.GetField(record, path, index) ?? string.Empty).ToArray() : null, null);

    public string? ResolveFormId(string id, uint rawFormId) => Safe(() =>
        Find(id) is { } record && _env.ResolveFormId(record, rawFormId) is { } key ? RecordKey.Format(key) : null, null);

    public IReadOnlyList<string> FormLinks(string id, string subrecord) => Safe(() =>
        Find(id) is { } record ? (IReadOnlyList<string>)_env.FormLinks(record, subrecord).Select(RecordKey.Format).ToArray() : [], []);

    public IReadOnlyList<RecordSpellEffect>? SpellEffects(string id) => Safe<IReadOnlyList<RecordSpellEffect>?>(() =>
        Find(id) is { } record && _env.Info(record).Signature == "SPEL" ? MapSpellEffects(_env.MagicEffects(record)) : null, null);

    public IReadOnlyList<string> PerkRankSpells(string perkId, int rank) => Safe<IReadOnlyList<string>>(() =>
    {
        if (Find(perkId) is not { } record || _env.Info(record).Signature != "PERK") return [];
        var spells = new List<string>();
        var fields = _env.ReadPayload(record).Subrecords;
        for (var i = 0; i + 2 < fields.Count; i++)
            if (fields[i] is { Signature: "PRKE", Bytes: [1, var entryRank, ..] } && entryRank == rank - 1 && fields[i + 1] is { Signature: "DATA", Bytes: { Length: 4 } data }
                && fields[i + 2].Signature == "PRKF" && _env.ResolveFormId(record, BitConverter.ToUInt32(data)) is { } spell)
                spells.Add(RecordKey.Format(spell));
        return spells;
    }, []);

    public IReadOnlyList<RecordCondition> SpellEffectConditions(string spellId, int effect) => Safe<IReadOnlyList<RecordCondition>>(() =>
    {
        if (Find(spellId) is not { } record) return [];
        var rows = _env.Conditions(record, $"Effects[{effect}].Conditions");
        if (rows.Count == 0) return [];
        var typed = _env.ConditionParameters(record, rows);
        return rows.Select((row, i) =>
            new RecordCondition(row, typed[i].Comparison.Form, typed[i].Param1.Form, typed[i].Param2.Form, typed[i].Reference.Form)).ToArray();
    }, []);

    private static IReadOnlyList<RecordSpellEffect>? MapSpellEffects(IReadOnlyList<MagicEffectEntry> entries)
    {
        var effects = new List<RecordSpellEffect>(entries.Count);
        foreach (var e in entries)
        {
            if (e.Effect is not { } key || !float.IsFinite(e.Magnitude)) return null;
            effects.Add(new RecordSpellEffect(RecordKey.Format(key), e.Magnitude, (int)Math.Min(e.Duration, int.MaxValue), e.Conditional));
        }
        return effects;
    }

    public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => Signature(id) == "COBJ" ? Conditions(id) : null;

    public IReadOnlyList<RecordCondition>? Conditions(string id) => EffectConditions(id, -1);

    public IReadOnlyList<RecordCondition>? EffectConditions(string id, int effect) => Safe<IReadOnlyList<RecordCondition>?>(() =>
    {
        if (Find(id) is not { } record)
            return null;
        var rows = _env.Conditions(record, effect < 0 ? null : $"Effects[{effect}].Conditions");
        var typed = _env.ConditionParameters(record, rows);
        return rows.Select((row, i) =>
            new RecordCondition(row, typed[i].Comparison.Form, typed[i].Param1.Form, typed[i].Param2.Form, typed[i].Reference.Form)).ToArray();
    }, null);

    public int? ConditionCount(string id) => Safe<int?>(() => Find(id) is { } record ? _env.Conditions(record).Count() : null, null);

    public LockData? Lock(string id) => Safe(() => Find(id) is { } record ? _env.Lock(record) : null, null);

    public IReadOnlyList<string> Winners(string signature) => Safe(() =>
        (IReadOnlyList<string>)_env.LiveWinnersOf(signature).Select(record => RecordKey.Format(_env.Info(record).FormKey)).ToArray(), []);

    public IReadOnlyList<OpenCommonwealth.Services.Combat.KillIdle> KillIdleRows() => RadicleIdleRows.Of(_env, Conditions);

    public OpenCommonwealth.Services.Combat.PairedIdle? PairedIdle(string id) => Safe<OpenCommonwealth.Services.Combat.PairedIdle?>(() =>
    {
        if (Find(id) is not { } record || _env.Info(record).Signature != "IDLE") return null;
        var idle = _env.Idle(record);
        var fields = IdleFields(record);
        var conditions = IdleConditions(record);
        var parentKey = idle.Parent is { } parent ? RecordKey.Format(parent) : null;
        return OpenCommonwealth.Services.Combat.PairedRecordReader.Map(
            RecordKey.Format(_env.Info(record).FormKey), idle.AnimationFile, idle.AnimationEvent, parentKey, fields, conditions);
    }, null);

    private Dictionary<string, string?> IdleFields(Record record)
    {
        var fields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var schema in RecordFieldSchemaEx.For("IDLE") ?? [])
        {
            var path = schema.Path;
            if (string.IsNullOrWhiteSpace(path)) continue;
            string? value = null;
            try { value = _env.GetField(record, path); }
            catch (Exception decode) when (decode is RadicleException or ArgumentException or InvalidOperationException or ObjectDisposedException) { value = null; }
            fields[path] = value;
        }
        foreach (var sub in _env.ReadPayload(record).Subrecords) FillIdleSubrecord(record, fields, sub);
        return fields;
    }

    private void FillIdleSubrecord(Record record, Dictionary<string, string?> fields, Subrecord sub)
    {
        var signature = sub.Signature;
        if (string.IsNullOrWhiteSpace(signature)) return;
        var bytes = sub.Bytes;
        string? text = bytes is { Length: > 0 } ? DecodeName(bytes).TrimEnd('\0').Trim() : null;
        if (bytes is { Length: 4 } && uint.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _) == false && BitConverter.ToUInt32(bytes, 0) != 0)
        {
            var resolved = _env.ResolveFormId(record, BitConverter.ToUInt32(bytes, 0));
            if (resolved is { } target) text = RecordKey.Format(target);
        }
        if (!fields.ContainsKey(signature) || string.IsNullOrWhiteSpace(fields[signature])) fields[signature] = text;
    }

    private List<OpenCommonwealth.Services.Combat.PairedCondition> IdleConditions(Record record)
    {
        var conditions = new List<OpenCommonwealth.Services.Combat.PairedCondition>();
        var rows = _env.Conditions(record).Take(64).ToArray();
        if (rows.Length == 0) return conditions;
        var typed = _env.ConditionParameters(record, rows);
        for (var i = 0; i < rows.Length; i++)
        {
            var mapped = OpenCommonwealth.Services.Combat.PairedRecordReader.MapCondition(
                rows[i], typed[i].Comparison.Form, typed[i].Param1.Form, typed[i].Param2.Form, typed[i].Reference.Form,
                Radicle.Interop.ConditionFunctions.Info(rows[i].Function)?.Name, rows[i].Param1);
            if (mapped is not null) conditions.Add(mapped);
        }
        return conditions;
    }

    public string? FindEditorId(string editorId, string? signature = null) => Safe(() =>
        RadicleEditorIdIndex.Find(_env, editorId, signature) is { } record ? RecordKey.Format(_env.Info(record).FormKey) : null, null);

    public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => Safe<IReadOnlyList<string>>(() =>
        RecordKey.TryParse(worldspaceId, out var plugin, out var local)
            ? _env.WorldspaceMapMarkers(new FormKey(plugin, local)).Select(record => RecordKey.Format(_env.Info(record).FormKey)).ToArray()
            : [], []);

    public MapMarkerFacts? MapMarker(string markerId) => Safe<MapMarkerFacts?>(() =>
    {
        if (Find(markerId) is not { } record || _env.Info(record).Signature != "REFR") return null;
        var placed = _env.PlacedReference(record);
        if (placed.MapMarker is not { } marker) return null;
        var flags = marker.Flags ?? 0;
        bool HasFlag(string name) => RecordFieldSchemaEx.ValueOf("REFR", "REFR\\MapFlags", name) is { } mask && (flags & mask) != 0;
        var position = placed.Position;
        return new MapMarkerFacts(markerId, HasFlag("Visible"), HasFlag("Can Travel To"), HasFlag("\"Show All\" Hidden"), marker.Type, position?.X, position?.Y);
    }, null);

    public bool? WorldspaceAllowsFastTravel(string worldspaceId) => Safe<bool?>(() =>
    {
        if (Find(worldspaceId) is not { } record) return null;
        var flags = Scalar(worldspaceId, "WRLD\\Flags");
        if (!double.TryParse(flags, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bits) || !double.IsFinite(bits)) return null;
        return RecordFieldSchemaEx.Values("WRLD", "WRLD\\Flags") is { } rows
            ? !rows.Any(row => row.Name.Contains("Fast Travel", StringComparison.OrdinalIgnoreCase) && ((long)bits & row.Value) != 0)
            : null;
    }, null);

    public WorldspaceLinkFacts? WorldspaceLink(string worldspaceId) => Safe<WorldspaceLinkFacts?>(() =>
    {
        if (Find(worldspaceId) is not { } record || _env.Info(record).Signature != "WRLD") return null;
        var world = _env.Worldspace(record);
        double[]? offset = null;
        var east = Number(_env.GetField(record, "WRLD\\MapCellOffsetX"));
        var north = Number(_env.GetField(record, "WRLD\\MapCellOffsetY"));
        var up = Number(_env.GetField(record, "WRLD\\MapCellOffsetZ"));
        if (east is { } x && north is { } y && up is { } z) offset = [x, y, z];
        var topCell = SafeTopCell(record);
        return new WorldspaceLinkFacts(world.Parent is { } parent ? RecordKey.Format(parent) : null,
            world.ParentFlags ?? 0, offset, topCell);
    }, null);

    private string? SafeTopCell(Record record)
    {
        try { return _env.WorldspaceTopCell(_env.Info(record).FormKey) is { } top ? RecordKey.Format(_env.Info(top).FormKey) : null; }
        catch (RadicleException) { return null; }
    }

    private static double? Number(string? text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    public int? BenchTypeOf(string id) => Signature(id) == "FURN" ? Safe<int?>(() => Find(id) is { } record && _env.Furniture(record).BenchType is { } bench ? bench : null, null) : null;

    public bool IsPowerArmorFrame(string id) => Safe(() => Find(id) is { } record && FurnitureFrame.Of(_env, record), false);

    public IReadOnlyList<string> KeywordsOf(string id) => Safe(() =>
        Find(id) is { } record ? _env.RecordKeywords(record).Select(RecordKey.Format).ToArray() : [], []);

    public IReadOnlyList<string> AliasPackages(string questId, int aliasId) => Safe<IReadOnlyList<string>>(() =>
    {
        if (!RecordKey.TryParse(questId, out var plugin, out var local) || _env.Winner(new FormKey(plugin, local)) is not { } quest)
            return [];
        if (QuestStructure.ReadEnv(_env, _env.Info(quest).FormKey) is not { } read)
            return [];
        foreach (var alias in read.Structure.Aliases)
        {
            if (alias.Id != (uint)aliasId || alias.Packages.Count == 0) continue;
            return alias.Packages.Select(RecordKey.Format).ToArray();
        }
        return [];
    }, []);

    public IdleMarkerRecordInfo? IdleMarkerInfoOf(string id) => Safe<IdleMarkerRecordInfo?>(() =>
    {
        if (Find(id) is not { } record || _env.Info(record).Signature != "IDLM")
            return null;
        return IdleMarkerRecordInfo.From(_env.IdleMarker(record), KeywordsOf(id));
    }, null);

    public FurnitureRecordInfo? FurnitureInfoOf(string id) => Safe<FurnitureRecordInfo?>(() =>
    {
        if (Find(id) is not { } record || _env.Info(record).Signature != "FURN")
            return null;
        return FurnitureRecordInfo.From(_env.Furniture(record), id, KeywordsOf(id));
    }, null);

    public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => Safe<IReadOnlyList<AliasDisplay>>(() =>
    {
        if (Find(questId) is not { } record || _env.Info(record).Signature != "QUST")
            return [];
        if (!_env.FormLinks(record, "ALDN").Any())
            return [];
        string? Link(string path, int? at) => at is { } i ? RecordKey.FormatNonZero(_env.GetField(record, path, i)) : null;
        var rows = new List<AliasDisplay>();
        foreach (var (forced, display) in AliasDisplaySlots(_env.ReadPayload(record).Subrecords.Select(sub => sub.Signature)))
            if (Link("QUST\\AliasDisplayName", display) is { } name)
                rows.Add(new AliasDisplay(Link("QUST\\AliasForcedReference", forced), name));
        return rows;
    }, []);

    public static IEnumerable<(int? Forced, int Display)> AliasDisplaySlots(IEnumerable<string> signatures)
    {
        int forcedCount = 0, displayCount = 0;
        int? forced = null, display = null;
        var inAlias = false;
        foreach (var signature in signatures.Append("ALCS"))
        {
            if (signature is "ALST" or "ALLS" or "ALCS" or "ALED")
            {
                if (display is { } at)
                    yield return (forced, at);
                forced = display = null;
                inAlias = signature is "ALST" or "ALLS";
            }
            else if (inAlias && signature == "ALFR")
            {
                forced ??= forcedCount;
                forcedCount++;
            }
            else if (inAlias && signature == "ALDN")
            {
                display ??= displayCount;
                displayCount++;
            }
        }
    }

    public RadioReceiverFacts? RadioReceiver(string transmitterId) => Safe<RadioReceiverFacts?>(() =>
    {
        if (Find(transmitterId) is not { } record) return null;
        double? Number(string path) => double.TryParse(_env.GetField(record, path), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
        if (Number("REFR\\RadioFrequency") is not { } frequency) return null;
        var flags = Number("REFR\\RadioFlags");
        bool ignores = flags is { } bits && Radicle.Interop.RecordFieldSchemaEx.ValueOf("REFR", "REFR\\RadioFlags", "Ignores Distance Checks") is { } mask && ((long)bits & mask) != 0;
        return new RadioReceiverFacts(transmitterId, frequency, Number("REFR\\RadioMinWeakDistance"), Number("REFR\\RadioMaxWeakDistance"), ignores);
    }, null);

    public IReadOnlyList<QuestAliasRef> QuestAliases(string questId) => Safe<IReadOnlyList<QuestAliasRef>>(() =>
    {
        if (Find(questId) is not { } record || _env.Info(record).Signature != "QUST")
            return [];
        return QuestAliasRows(_env.ReadPayload(record).Subrecords
            .Select(sub => (Signature: sub.Signature, Bytes: sub.Bytes)).ToArray(),
            raw => _env.ResolveFormId(record, raw));
    }, []);

    internal static IReadOnlyList<QuestAliasRef> QuestAliasRows(
        IReadOnlyList<(string Signature, byte[] Bytes)> subrecords,
        Func<uint, FormKey?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        var rows = new List<QuestAliasRef>();
        uint? currentId = null;
        string? currentName = null;
        string? currentForced = null;
        void Flush()
        {
            if (currentName is { Length: > 0 } name)
                rows.Add(new QuestAliasRef(currentId, name, RecordKey.FormatNonZero(currentForced)));
            currentId = null;
            currentName = null;
            currentForced = null;
        }
        foreach (var (signature, bytes) in subrecords.Append(("ALCS", Array.Empty<byte>())))
        {
            if (signature is "ALST" or "ALLS" or "ALCS")
            {
                Flush();
                currentId = bytes.Length >= 4 ? BitConverter.ToUInt32(bytes) : null;
            }
            else if (signature == "ALID" && currentName is null)
            {
                currentName = RadicleRecordReader.DecodeName(bytes).TrimEnd('\0');
            }
            else if (signature == "ALFR" && currentForced is null && bytes.Length >= 4)
            {
                currentForced = resolve(BitConverter.ToUInt32(bytes)) is { } key && key.LocalId != 0
                    ? RecordKey.Format(key)
                    : null;
            }
        }
        return rows;
    }

    public RadioStaticFacts? RadioStatic(string transmitterId) => Safe<RadioStaticFacts?>(() =>
    {
        if (Find(transmitterId) is null) return null;
        return new RadioStaticFacts(transmitterId, RadioAttenuation(transmitterId), RadioGmstNumber("RadioStatic") ?? RadioGmstNumber("StaticLevel"));
    }, null);

    public double? RadioAttenuation(string transmitterId) => Safe<double?>(() =>
    {
        if (Find(transmitterId) is not { } record) return null;
        if (double.TryParse(_env.GetField(record, "REFR\\RadioAttenuation"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            return value;
        return RadioGmstNumber("RadioAttenuation") ?? RadioGmstNumber("RadioDistanceAttenuation");
    }, null);

    private double? RadioGmstNumber(string editorIdFragment)
    {
        try
        {
            foreach (var id in Winners("GMST"))
            {
                if (EditorId(id) is not { } editorId) continue;
                if (!editorId.Contains(editorIdFragment, StringComparison.OrdinalIgnoreCase)) continue;
                var raw = Scalar(id, "GMST\\FloatValue") ?? Scalar(id, "GMST\\IntegerValue");
                if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
                    return value;
            }
            return null;
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => Safe<IReadOnlyList<RadioBroadcastFacts>?>(() =>
    {
        if (!RecordKey.TryParse(questId, out var plugin, out var local) || _env.Winner(new FormKey(plugin, local)) is not { } quest) return null;
        var env = _env;
        List<RadioBroadcastFacts> rows = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(FormKey? topicKey, FormKey? infoKey, FormKey? soundKey, bool music, bool dj)
        {
            if (topicKey is not { } topic) return;
            var topicId = RecordKey.Format(topic);
            if (!seen.Add(topicId)) return;
            string? text = null;
            if (infoKey is { } info && env.Winner(info) is { } infoRecord)
            {
                var responses = env.DialogueInfo(infoRecord).Responses;
                text = responses.FirstOrDefault(response => response.Text.Text is { Length: > 0 })?.Text.Text;
            }
            rows.Add(new RadioBroadcastFacts(topicId, infoKey?.ToString(), soundKey?.ToString(), text, music, dj));
        }
        if (RadioTopics.GetValue(env, IndexRadioTopics).TryGetValue(env.Info(quest).FormKey, out var topics))
            foreach (var (topic, sound) in topics)
                Add(topic, null, sound, false, false);
        return rows;
    }, null);

    private static readonly ConditionalWeakTable<RadicleEnvironment, Dictionary<FormKey, List<(FormKey Topic, FormKey? Sound)>>> RadioTopics = new();

    private static Dictionary<FormKey, List<(FormKey Topic, FormKey? Sound)>> IndexRadioTopics(RadicleEnvironment env)
    {
        var byQuest = new Dictionary<FormKey, List<(FormKey Topic, FormKey? Sound)>>();
        List<(FormKey Topic, FormKey? Sound)> Of(FormKey quest) =>
            byQuest.TryGetValue(quest, out var list) ? list : byQuest[quest] = [];
        foreach (var topic in env.LiveWinnersOf("DIAL"))
            if (env.DialogueTopic(topic).Quest is { } owner)
                Of(owner).Add((env.Info(topic).FormKey, null));
        foreach (var scene in env.LiveWinnersOf("SCEN"))
        {
            var data = env.Scene(scene);
            if (data.ParentQuest is not { } owner) continue;
            foreach (var action in data.Actions)
                if (action.Target is RadioActionTarget { Topic: { } radioTopic } radio)
                    Of(owner).Add((radioTopic, radio.Sound));
        }
        return byQuest;
    }

    public IReadOnlyList<MagicEffectRow>? MagicEffectRows(string id) => Safe<IReadOnlyList<MagicEffectRow>?>(() =>
    {
        if (Find(id) is not { } record) return null;
        var entries = _env.MagicEffects(record);
        var rows = new List<MagicEffectRow>(entries.Count);
        foreach (var entry in entries)
        {
            rows.Add(new MagicEffectRow(entry.Effect is { } effect ? RecordKey.Format(effect) : string.Empty, entry.Magnitude, entry.Duration, entry.Conditional));
        }
        return rows;
    }, null);

    public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => Safe(() =>
    {
        if (!RecordKey.TryParse(id, out var plugin, out var local)) return null;
        return _env.OmodProperties(new FormKey(plugin, local))?.Properties;
    }, null);

    public (string? OwnerKey, bool? NoCrime, int? Rank)? Ownership(string id) => Safe<(string? OwnerKey, bool? NoCrime, int? Rank)?>(() =>
    {
        if (Find(id) is not { } record) return null;
        var reference = _env.PlacedReference(record);
        return (reference.Owner is { } owner ? RecordKey.Format(owner) : null, reference.NoCrime, reference.FactionRank);
    }, null);

    public string? CellOf(string id) => Safe(() =>
        Find(id) is { } record && _env.Container(record).Cell is { } cell ? RecordKey.Format(cell) : null, null);

    public (string? OwnerKey, int? Rank)? CellOwner(string cellId) => Safe<(string? OwnerKey, int? Rank)?>(() =>
    {
        if (Find(cellId) is not { } record) return null;
        var owner = CellOwnership.Read(_env, record);
        return owner is { } found ? (RecordKey.Format(found.Owner), found.Rank) : (null, null);
    }, null);

    public IReadOnlyList<InventoryStack>? ContainerItems(string id) => Safe(() =>
    {
        if (_strings is null || Find(id) is not { } record) return null;
        return _env.ContainerDefinition(record, _strings).Items.Take(NpcLootPlan.MaxItemRuns)
            .Select(row => new InventoryStack(RecordKey.Format(row.Item), row.Count)).ToList();
    }, null);

    public IReadOnlyList<InventoryStack>? LeveledPick(string id, uint level, ulong seed, int count) => Safe(() =>
    {
        if (!RecordKey.TryParse(id, out var plugin, out var local)) return null;
        var outcome = _env.LeveledPickCount(new FormKey(plugin, local), level, seed, (uint)Math.Clamp(count, 1, 32767));
        if (outcome.Reason != LeveledPickReason.Picked) return [];
        var rows = outcome.EntryCounts.Count == outcome.Entries.Count;
        var entries = new List<(string Key, int Row)>(outcome.Entries.Count);
        for (var i = 0; i < outcome.Entries.Count; i++) entries.Add((RecordKey.Format(outcome.Entries[i]), rows ? outcome.EntryCounts[i] : 1));
        return ContainerContents.Stacks(entries, outcome.Multiplier);
    }, null);

    public (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id) => NpcTemplateSource(id, NpcTemplateSlot.Inventory);

    public (NpcTemplateReason Reason, string? SourceKey)? NpcTemplateSource(string id, NpcTemplateSlot slot) => Safe<(NpcTemplateReason Reason, string? SourceKey)?>(() =>
    {
        if (Find(id) is not { } record) return null;
        var source = _env.NpcTemplateSource(record, slot);
        return (source.Reason, source.Source is { } key ? RecordKey.Format(key) : null);
    }, null);

    public bool? NpcFemale(string id) => Safe<bool?>(() => Find(id) is { } record ? _env.NpcVisual(record, 1, 0).Female : null, null);

    public (uint Level, LevelReason Reason)? ActorLevel(string id, uint playerLevel) => Safe<(uint Level, LevelReason Reason)?>(() =>
    {
        if (Find(id) is not { } record) return null;
        var level = _env.ActorLevelForSpawn(record, playerLevel, 0);
        return (level.Level, level.Reason);
    }, null);

    public PerkEntryPointsRecord? PerkEntryPoints(FormKey perk) => Safe(() => _env.PerkEntryPoints(perk), null);

    public IReadOnlyList<HeldPerk>? NpcPerks(string npcBaseKey) => Safe<IReadOnlyList<HeldPerk>?>(() =>
    {
        if (!RecordKey.TryParse(npcBaseKey, out var plugin, out var local) || _env.Winner(new FormKey(plugin, local)) is not { } npc)
            return null;
        return _env.NpcGameplay(npc).Perks.Select(p => new HeldPerk(p.Perk, (int)Math.Min(p.Rank, int.MaxValue))).ToArray();
    }, null);

    public string? ResolveCell(string cellId) => Safe(() =>
        _env.ResolveCell(cellId) is { } key ? RecordKey.Format(key) : null, null);

    public string? CellWorldspace(string cellId) => Safe(() =>
        Find(cellId) is { } record ? _env.Container(record).Worldspace is { } world ? RecordKey.Format(world) : null : null, null);

    public IReadOnlyList<string>? CellChildren(string cellId) => Safe<IReadOnlyList<string>?>(() =>
        RecordKey.TryParse(cellId, out var plugin, out var local)
            ? _env.CellChildren(new FormKey(plugin, local)).Select(child => RecordKey.Format(_env.Info(child.Record).FormKey)).ToArray()
            : null, null);

    internal IReadOnlyList<Record>? CellChildRecords(string cellId) => Safe<IReadOnlyList<Record>?>(() =>
        RecordKey.TryParse(cellId, out var plugin, out var local)
            ? _env.CellChildren(new FormKey(plugin, local)).Select(child => child.Record).ToArray()
            : null, null);

    public string? WorldspaceTopCell(string worldspaceId) => Safe(() =>
        RecordKey.TryParse(worldspaceId, out var plugin, out var local) && _env.WorldspaceTopCell(new FormKey(plugin, local)) is { } top
            ? RecordKey.Format(_env.Info(top).FormKey) : null, null);

    public string? MapMarkerName(int pluginIndex, string recordSignature, string subrecordSignature, uint stringId) => Safe(() =>
        _strings?.Lookup(pluginIndex, StringTables.SourceFor(recordSignature, subrecordSignature), stringId) is { } bytes
            ? DecodeName(bytes) : null, null);

    public string? LayerParent(string id) => Safe(() =>
        Find(id) is { } record ? _env.LayerParent(record) is { } parent ? RecordKey.Format(parent) : null : null, null);

    public string? CellName(string id) => Name(id);

    public IReadOnlyList<string>? WorldspaceCells(string worldspaceId) => Safe<IReadOnlyList<string>?>(() =>
        RecordKey.TryParse(worldspaceId, out var plugin, out var local)
            ? _env.WorldspaceCells(new FormKey(plugin, local)).Select(record => RecordKey.Format(_env.Info(record).FormKey)).ToArray()
            : null, null);

    public IReadOnlyList<string> Plugins => Safe(() => (IReadOnlyList<string>)_env.Plugins.Select(plugin => plugin.Filename).ToArray(), []);

    public IReadOnlyList<UsedByLink>? ReferencedBy(string id) => Safe<IReadOnlyList<UsedByLink>?>(() =>
        RecordKey.TryParse(id, out var plugin, out var local)
            ? _env.ReferencedBy(new FormKey(plugin, local)).Select(hit =>
                new UsedByLink(RecordKey.Format(hit.Record), _env.Winner(hit.Record) is { } rec ? _env.Info(rec).Signature : string.Empty, hit.PluginIndex, hit.Subrecord)).ToArray()
            : null, null);

    public string? PlacedBase(string id) => Safe(() =>
        Find(id) is { } record && _env.PlacedReference(record).Base is { } baseKey ? RecordKey.Format(baseKey) : null, null);

    public string? NpcTemplateOwner(string id, string slot) => Safe<string?>(() =>
    {
        if (Find(id) is not { } record || !Enum.TryParse<Radicle.Interop.Native.NpcTemplateSlot>(
                slot, ignoreCase: false, out var parsed))
            return null;
        var source = _env.NpcTemplateSource(record, parsed);
        return source.Reason is Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc
            && source.Source is { } owner
            ? RecordKey.Format(owner)
            : null;
    }, null);

    public string? NpcTemplateList(string id, string slot) => Safe<string?>(() =>
        Find(id) is { } record && Enum.TryParse<Radicle.Interop.Native.NpcTemplateSlot>(slot, ignoreCase: false, out var parsed)
            && _env.NpcTemplateSource(record, parsed) is { Reason: Radicle.Interop.Native.NpcTemplateReason.LeveledList, Blocker: { } list }
            ? RecordKey.Format(list)
            : null, null);

    public IReadOnlyList<BodyPartFact>? BodyParts(string bptdId) => Safe<IReadOnlyList<BodyPartFact>?>(() =>
    {
        if (Find(bptdId) is not { } record || _env.Info(record).Signature != "BPTD")
            return null;
        return _env.BodyPartData(record, _strings).Parts
            .Where(part => part.Node is not null)
            .Select(part => new BodyPartFact(part.Name.Text, part.PartNode, part.VatsTarget, part.Node!.RawPartType, part.Node.DamageMult,
                part.Node.Flags, part.Node.HealthPercent, part.Node.ToHitChance, part.Node.GeometrySegmentIndex))
            .ToArray();
    }, null);

    public TerminalRecord? Terminal(string id) => Safe<TerminalRecord?>(() =>
    {
        if (Find(id) is not { } record || _env.Info(record).Signature != "TERM")
            return null;
        return _env.Terminal(record, _strings);
    }, null);

    public IReadOnlyList<QuestAliasBulkFact>? QuestAliasBulk() => Safe<IReadOnlyList<QuestAliasBulkFact>?>(() =>
        EnvQuestBulk.Read(_env)
            .Select(row => new QuestAliasBulkFact(RecordKey.Format(row.Key),
                row.Structure.Aliases.Select(alias => new QuestAliasFact(alias.Kind.ToString(), alias.Id,
                    alias.NameBytes is { Length: > 0 } ? Encoding.UTF8.GetString(alias.NameBytes) : null,
                    alias.Fill.Supported, alias.Fill.Target is { } target ? RecordKey.Format(target) : null,
                    alias.Fill.Type.ToString())).ToArray()))
            .ToArray(), null);
    public string? TopicQuest(string topicId) => Safe<string?>(() =>
    {
        if (Find(topicId) is not { } record || _env.Info(record).Signature != "DIAL")
            return null;
        var quest = _env.DialogueTopic(record).Quest;
        return quest is { } key ? RecordKey.FormatNonZero(RecordKey.Format(key)) : null;
    }, null);

    public IReadOnlyList<string> RegionsAt(string worldspaceId, float x, float y) => Safe<IReadOnlyList<string>>(() =>
    {
        if (!RecordKey.TryParse(worldspaceId, out var plugin, out var local)
            || Find(worldspaceId) is not { } record
            || _env.Info(record).Signature != "WRLD")
            return [];
        return _env.RegionsAt(new FormKey(plugin, local), x, y).OfType<FormKey>()
            .Select(RecordKey.Format).ToArray();
    }, []);

    public IReadOnlyList<RegionWeatherFacts> RegionWeathers(string regionId) => Safe<IReadOnlyList<RegionWeatherFacts>>(() =>
    {
        if (Find(regionId) is not { } record || _env.Info(record).Signature != "REGN")
            return [];
        return _env.RegionWeathers(record)
            .Select(row => new RegionWeatherFacts(
                row.Weather is { } weather ? RecordKey.Format(weather) : string.Empty,
                row.Chance,
                row.Global is { } global ? RecordKey.Format(global) : null))
            .ToArray();
    }, []);

    public RecordWeatherFacts? WeatherFactsOf(string weatherId) => Safe<RecordWeatherFacts?>(() =>
    {
        if (Find(weatherId) is not { } record || _env.Info(record).Signature != "WTHR")
            return null;
        var info = _env.Info(record);
        var decoded = _env.Weather(record);
        var parameters = decoded.Parameters is { } p
            ? new RecordWeatherParameters(p.WindSpeed, p.TransitionDelta, p.PrecipitationBegin, p.PrecipitationEnd,
                p.LightningBegin, p.LightningEnd, p.LightningFrequency, p.Flags,
                new RecordColor(p.LightningColor.Red, p.LightningColor.Green, p.LightningColor.Blue),
                p.WindDirection, p.WindDirectionRange, p.WindTurbulence)
            : null;
        var ambient = decoded.Ambient.Select(row => new RecordWeatherAmbient(
            row.Directional.Select(c => new RecordColor(c.Red, c.Green, c.Blue)).ToArray(),
            row.Specular is { } specular ? new RecordColor(specular.Red, specular.Green, specular.Blue) : null,
            null)).ToArray();
        return new RecordWeatherFacts(
            RecordKey.Format(info.FormKey),
            info.EditorId ?? string.Empty,
            parameters,
            decoded.FogDistances.ToArray(),
            WeatherTableColors(decoded),
            decoded.CloudAlphas.ToArray(),
            decoded.CloudColorLayers,
            decoded.CloudColorTimes,
            decoded.CloudColors.ToArray(),
            decoded.CloudSpeedX?.ToArray(),
            decoded.CloudSpeedY?.ToArray(),
            decoded.CloudTextures.ToArray(),
            decoded.DisabledCloudLayers,
            ambient,
            PrecipitationId(_env.FormLinks(record)),
            _env.WeatherVolatilityMult(record));
    }, null);

    private static IReadOnlyList<RecordColor?> WeatherTableColors(Radicle.Interop.Weather decoded)
    {
        var rows = new List<RecordColor?>();
        for (int type = 0; type < 19; type++)
        for (int slot = 0; slot < 8; slot++)
        {
            rows.Add(decoded.Color(type, slot) is { } color
                ? new RecordColor(color.Red, color.Green, color.Blue)
                : (RecordColor?)null);
        }
        return rows;
    }

    private static string PrecipitationId(IEnumerable<RecordFormLink> links)
    {
        foreach (var link in links)
        {
            if (link is ("MNAM", 0, 0, _, _) && link.RawFormId is { } id && id != 0)
                return id.ToString("X8");
        }
        return string.Empty;
    }

    public float? WeatherVolatilityMult(string weatherId) => Safe<float?>(() =>
    {
        if (Find(weatherId) is not { } record || _env.Info(record).Signature != "WTHR")
            return null;
        return _env.WeatherVolatilityMult(record);
    }, null);

    public double? GlobalConstant(string globalId) => Safe<double?>(() =>
    {
        if (Find(globalId) is not { } record || _env.Info(record).Signature != "GLOB")
            return null;
        return _env.GlobalValue(record, constantOnly: true).Value;
    }, null);

    public RecordBounds? BoundsOf(string id) => Safe(() =>
    {
        if (Find(id) is not { } record || _env.Info(record).Bounds is not { } box || box == default) return null;
        return new RecordBounds(box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ);
    }, null);

    public PlacementFacts? PlacementOf(string id) => Safe<PlacementFacts?>(() =>
    {
        if (Find(id) is not { } record) return null;
        var placed = _env.PlacedReference(record);
        var cellKey = _env.Container(record).Cell is { LocalId: not 0 } ownCell ? (FormKey?)ownCell : null;
        var direct = placed.LocationReference is { LocalId: not 0 } own ? (FormKey?)own : null;
        var fromCell = cellKey is { } cell
            && _env.Winner(cell) is { } cellRecord
            && _env.Cell(cellRecord).Location is { LocalId: not 0 } cellLocation
                ? (FormKey?)cellLocation
                : null;
        var location = direct ?? fromCell;
        return new PlacementFacts(
            cellKey is { } placedCell ? RecordKey.Format(placedCell) : null,
            location is { LocalId: not 0 } resolved ? RecordKey.Format(resolved) : null,
            _env.Info(record).Deleted,
            placed.LocationRefTypes.Count);
    }, null);

    public IReadOnlyList<string> CellRefs(string cellId) => Safe<IReadOnlyList<string>>(() =>
    {
        if (!RecordKey.TryParse(cellId, out var plugin, out var localId)) return [];
        return _env.CellChildren(new FormKey(plugin, localId)).Select(child => RecordKey.Format(_env.Info(child.Record).FormKey)).ToList();
    }, []);

    public IReadOnlyList<string> LocationRefs(string locationId) => Safe<IReadOnlyList<string>>(() =>
    {
        if (Find(locationId) is not { } record) return [];
        return _env.LocationRefTypes(record).SpecialRefs.Where(entry => !entry.Removed).Select(entry => RecordKey.Format(entry.Reference)).ToList();
    }, []);

    public string? ParentLocation(string locationId) => Safe(() =>
        Find(locationId) is { } record && _env.GetField(record, "LCTN\\ParentLocation") is { Length: > 0 } text
            && RecordKey.TryParse(text, out var plugin, out var localId) && localId != 0
                ? RecordKey.Format(new FormKey(plugin, localId))
                : null, null);

    public long FailureCount { get; private set; }

    public Action<Exception>? OnFailure { get; init; }

    private T Safe<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or DecoderFallbackException)
        {
            FailureCount++;
            OnFailure?.Invoke(ex);
            return fallback;
        }
    }

    private Record? Find(string id) =>
        RecordKey.TryParse(id, out var plugin, out var local) ? _env.Winner(new FormKey(plugin, local)) : null;
}

public sealed class PairRecordSource : IRecordSource
{
    public RadicleEnvironment Environment { get; }

    public StringTables Strings { get; }

    public PairRecordSource(RadicleEnvironment environment, StringTables strings)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(strings);
        Environment = environment;
        Strings = strings;
    }
}

public sealed class RadicleReferenceNames
{
    private readonly IRecordReader _reader;

    public RadicleReferenceNames(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public RadicleReferenceNames(IRecordSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _reader = new RadicleRecordReader(source);
    }

    public string? Name(string key)
    {
        try { return _reader.ReferenceDisplayName(key); }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }
}

public static class RadicleSwfGateway
{
    public static bool BindingHasTtf => typeof(SwfFile).GetMethod("FontTtf", [typeof(int)]) is not null;

    public static int AbiVersion => (int)RadicleLibrary.AbiVersion;

    public static SwfLayoutRecord LayoutFromFile(string path)
    {
        using var file = SwfFile.FromFile(path);
        return file.Layout();
    }

    public static SwfLayoutRecord LayoutFromArchive(string archivePath, string entry)
    {
        using var assets = AssetResolver.OpenRoots(Array.Empty<string>(), new[] { archivePath });
        var bytes = assets.Read(entry) ?? throw new FileNotFoundException($"SWF not found in archive: {entry}");
        using var swf = SwfFile.FromBytes(bytes);
        return swf.Layout();
    }

    public static SwfFile OpenBytes(byte[] bytes) => SwfFile.FromBytes(bytes);

    public static SwfFile OpenFileHandle(string path) => SwfFile.FromFile(path);

    public static SwfLayoutRecord Layout(SwfFile file) => file.Layout();

    public static IReadOnlyList<SwfCharacterRecord> Characters(SwfFile file) => file.Characters();

    public static bool IsRadicleException(Exception ex) => ex is RadicleException;

    public static byte[]? FontTtf(SwfFile file, int tagIndex) => file.FontTtf(tagIndex);

    public static object? FontMetricsValue(SwfFile file, int tagIndex) => file.FontMetrics(tagIndex);

    public static int GlyphCount(SwfFile file, int tagIndex) => file.FontGlyphs(tagIndex).Count;

    public static IReadOnlyList<SwfShapeCommandRecord> GlyphCommands(SwfFile file, int tagIndex, int glyph) => file.FontGlyphs(tagIndex)[glyph].Commands;
}

public static class BinkGateway
{
    public static bool RuntimeAvailable()
    {
        try
        {
            using var decoder = Bink2Decoder.OpenMemoryNative(new byte[] { 0 });
            return true;
        }
        catch (RadicleException ex) when (ex.Status == Radicle.Interop.Native.Status.ParseError)
        {
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or RadicleAbiMismatchException or TypeInitializationException or RadicleException)
        {
            return false;
        }
    }

    public static Bink2Decoder OpenFileNative(string path, int audioTrackIndex) => Bink2Decoder.OpenFileNative(path, audioTrackIndex);

    public static Bink2Decoder OpenFileExternal(string path, string libraryPath, int audioTrackIndex) => Bink2Decoder.OpenFile(path, libraryPath, audioTrackIndex);

    public static Bink2Decoder OpenMemoryNative(byte[] bytes, int audioTrackIndex) => Bink2Decoder.OpenMemoryNative(bytes, audioTrackIndex);

    public static Bink2DecoderInfo Info(Bink2Decoder decoder) => decoder.GetInfo();
}
