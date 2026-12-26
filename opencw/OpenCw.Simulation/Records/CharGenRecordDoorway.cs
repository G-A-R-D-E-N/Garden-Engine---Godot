using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenCommonwealth.Core;
using Radicle.Interop;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Records;

public readonly record struct CharGenRawBodyWeights(float Thin, float Muscular, float Large);

public sealed record CharGenHeadPartRow(string FormKey, string DisplayName, uint Type, uint Flags, string Mesh);

public sealed record CharGenColorFormRow(string DisplayName, ColorForm Color);

public sealed record CharGenPresetRow(
    string FormKey,
    string DisplayName,
    string EditorId,
    NpcFaceGen? FaceGen,
    CharGenRawBodyWeights? RawBodyWeights);

public sealed record CharGenRaceFaceGenRow(int PluginIndex, RaceFaceGen? Male, RaceFaceGen? Female);

public interface ICharGenRecordDoorway
{
    bool HasStrings { get; }

    IRecordReader Reader { get; }

    string? PlayableRaceKey();

    float[]? HairRampColour(float row);

    CharGenRaceFaceGenRow? ReadRaceFaceGen(string raceKey);

    IReadOnlyList<CharGenHeadPartRow> ReadHeadParts();

    IReadOnlyList<CharGenColorFormRow> ReadColorForms();

    string ResolveDisplayName(FormKey key, string fallback);

    string ResolveLocalizedLabel(int pluginIndex, string signature, string subrecord, string inline, uint stringId);

    IReadOnlyList<CharGenPresetRow> ReadPresetRecords(string raceKey, string subrecord);

    string? ReadBaseDataOwnerKey(string key);

    bool? ReadIsFemale(string key);

    ColorForm? ReadNpcHairColor(FormKey npcKey);
}

public sealed class RadicleCharGenRecordDoorway : ICharGenRecordDoorway
{
    private const uint HeadPartPlayableFlag = 0x01;
    private const uint HeadPartExtraFlag = 0x08;
    private const uint HeadPartEyesType = 2;
    private const uint HeadPartHairType = 3;
    private const uint HeadPartFacialHairType = 4;
    private const uint HeadPartEyebrowsType = 6;

    private readonly RadicleEnvironment _env;
    private readonly StringTables? _strings;
    private readonly Func<float, float[]?>? _hairRamp;
    private readonly RadicleRecordReader _reader;

    private sealed class EnvRecordSource(RadicleEnvironment env, StringTables? strings) : IRecordSource
    {
        public RadicleEnvironment Environment => env;
        public StringTables Strings => strings!;
    }

    private RadicleCharGenRecordDoorway(RadicleEnvironment env, StringTables? strings, Func<float, float[]?>? hairRamp)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
        _strings = strings;
        _hairRamp = hairRamp;
        _reader = new RadicleRecordReader(new EnvRecordSource(env, strings));
    }

    public static ICharGenRecordDoorway Create(RadicleEnvironment env, StringTables? strings, Func<float, float[]?>? hairRamp = null) =>
        new RadicleCharGenRecordDoorway(env, strings, hairRamp);

    public static ICharGenRecordDoorway Create(IRecordSource records, Func<float, float[]?>? hairRamp = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        return new RadicleCharGenRecordDoorway(records.Environment, records.Strings, hairRamp);
    }

    public float[]? HairRampColour(float row) => _hairRamp?.Invoke(row);

    public bool HasStrings => _strings is not null;

    public IRecordReader Reader => _reader;

    public string? ReadBaseDataOwnerKey(string key) => ReadBaseDataOwnerKey(_env, key);

    public bool? ReadIsFemale(string key) => ReadIsFemale(_env, key);

    public ColorForm? ReadNpcHairColor(FormKey npcKey) =>
        _env.Winner(npcKey) is { } npc ? SafeNpcFaceGen(npc)?.HairColor : null;

    public string? PlayableRaceKey() => OpeningActorKeys.PlayableRace(_reader);

    public CharGenRaceFaceGenRow? ReadRaceFaceGen(string raceKey)
    {
        if (ResolveWinner(raceKey) is not { } race) return null;
        var info = _env.Info(race);
        return new CharGenRaceFaceGenRow(info.PluginIndex, SafeRaceFaceGen(race, false), SafeRaceFaceGen(race, true));
    }

    public IReadOnlyList<CharGenHeadPartRow> ReadHeadParts()
    {
        var results = new List<CharGenHeadPartRow>();
        var playableRace = PlayableRaceKey() is { } rk && RecordKey.TryParse(rk, out var rp, out var rl)
            ? new FormKey(rp, rl)
            : (FormKey?)null;
        var raceListCache = new Dictionary<FormKey, bool>();
        foreach (var hdpt in _env.WinnersOf("HDPT"))
        {
            var flags = TryGetUIntField(hdpt, "HDPT\\Flags") ?? 0u;
            if ((flags & HeadPartPlayableFlag) == 0 || (flags & HeadPartExtraFlag) != 0) continue;
            var type = TryGetUIntField(hdpt, "HDPT\\Type");
            if (type is not (HeadPartEyesType or HeadPartHairType or HeadPartFacialHairType or HeadPartEyebrowsType)) continue;
            if (playableRace is { } race && !IsValidForRace(hdpt, race, raceListCache)) continue;
            var info = _env.Info(hdpt);
            var key = RecordKey.Format(info.FormKey);
            var name = ResolveDisplayName(hdpt, info);
            var mesh = _env.GetField(hdpt, "HDPT\\Model") ?? string.Empty;
            results.Add(new CharGenHeadPartRow(key, name, type.Value, flags, mesh));
        }
        return results;
    }

    private bool IsValidForRace(Record hdpt, FormKey race, Dictionary<FormKey, bool> cache)
    {
        var links = _env.FormLinks(hdpt, "RNAM");
        if (links.Count == 0) return true;
        var listKey = links[0];
        if (cache.TryGetValue(listKey, out var cached)) return cached;
        var allowed = true;
        if (_env.Winner(listKey) is { } listRec)
        {
            var info = _env.Info(listRec);
            if (string.Equals(info.Signature, "FLST", StringComparison.Ordinal))
            {
                var members = _env.FormLinks(listRec, "LNAM");
                allowed = members.Contains(race);
            }
            else if (string.Equals(info.Signature, "RACE", StringComparison.Ordinal))
            {
                allowed = listKey == race;
            }
        }
        cache[listKey] = allowed;
        return allowed;
    }

    public IReadOnlyList<CharGenColorFormRow> ReadColorForms()
    {
        var results = new List<CharGenColorFormRow>();
        foreach (var clfm in _env.WinnersOf("CLFM"))
        {
            if (_env.ColorForm(clfm) is not { IsPlayable: true } color) continue;
            results.Add(new CharGenColorFormRow(ResolveDisplayName(clfm, _env.Info(clfm)), color));
        }
        return results;
    }

    public string ResolveDisplayName(FormKey key, string fallback) =>
        _env.Winner(key) is { } rec ? ResolveDisplayName(rec, _env.Info(rec)) : fallback;

    public string ResolveLocalizedLabel(int pluginIndex, string signature, string subrecord, string inline, uint stringId)
    {
        if (!string.IsNullOrWhiteSpace(inline)) return inline.Trim();
        if (_strings is not null && stringId != 0
            && _strings.Lookup(pluginIndex, StringTables.SourceFor(signature, subrecord), stringId) is { Length: > 0 } bytes)
        {
            var decoded = DecodeZString(bytes).Trim();
            if (decoded.Length > 0) return decoded;
        }
        return string.Empty;
    }

    public IReadOnlyList<CharGenPresetRow> ReadPresetRecords(string raceKey, string subrecord)
    {
        var results = new List<CharGenPresetRow>();
        if (ResolveWinner(raceKey) is not { } race) return results;
        foreach (var presetKey in _env.FormLinks(race, subrecord))
        {
            var keyText = RecordKey.Format(presetKey);
            if (_env.Winner(presetKey) is { } npc)
            {
                var info = _env.Info(npc);
                results.Add(new CharGenPresetRow(
                    keyText,
                    ResolveDisplayName(npc, info),
                    info.EditorId ?? string.Empty,
                    SafeNpcFaceGen(npc),
                    ReadRawBodyWeights(npc)));
            }
            else
            {
                results.Add(new CharGenPresetRow(keyText, string.Empty, string.Empty, null, null));
            }
        }
        return results;
    }

    private Record? ResolveWinner(string keyText) =>
        RecordKey.TryParse(keyText, out var plugin, out var local) ? _env.Winner(new FormKey(plugin, local)) : null;

    private RaceFaceGen? SafeRaceFaceGen(Record race, bool female)
    {
        try { return _env.RaceFaceGen(race, female); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
    }

    private NpcFaceGen? SafeNpcFaceGen(Record npc)
    {
        try { return _env.NpcFaceGen(npc, 1, 0); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
    }

    private CharGenRawBodyWeights? ReadRawBodyWeights(Record npc)
    {
        try
        {
            var traits = _env.NpcTemplateSource(npc, Radicle.Interop.Native.NpcTemplateSlot.Traits);
            if (traits.Reason is not (Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc)
                || _env.Winner(traits.Source) is not { } owner)
                return null;
            float thin = ParsePositiveFloat(_env.GetField(owner, "NPC_\\WeightThin"));
            float muscular = ParsePositiveFloat(_env.GetField(owner, "NPC_\\WeightMuscular"));
            float large = ParsePositiveFloat(_env.GetField(owner, "NPC_\\WeightFat"));
            return thin + muscular + large > 0f ? new CharGenRawBodyWeights(thin, muscular, large) : null;
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException)
        {
            return null;
        }
    }

    private static float ParsePositiveFloat(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) && value > 0f
            ? value : 0f;

    private uint? TryGetUIntField(Record record, string path)
    {
        var text = _env.GetField(record, path);
        return !string.IsNullOrWhiteSpace(text) && uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : null;
    }

    private string ResolveDisplayName(Record record, RecordInfo info)
    {
        if (_strings?.ResolveName(record) is { Length: > 0 } localized)
        {
            var text = DecodeZString(localized).Trim();
            if (text.Length > 0) return text;
        }
        if (!string.IsNullOrWhiteSpace(info.NameText)) return info.NameText.Trim();
        if (!string.IsNullOrWhiteSpace(info.EditorId)) return info.EditorId.Trim();
        return RecordKey.Format(info.FormKey);
    }

    public static string? ReadBaseDataOwnerKey(RadicleEnvironment env, string key)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (!RecordKey.TryParse(key, out var plugin, out var local)) return null;
        FormKey owner;
        try
        {
            if (env.Winner(new FormKey(plugin, local)) is not { } record) return null;
            var source = env.NpcTemplateSource(record, NpcTemplateSlot.BaseData);
            if (source.Reason is not (NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc)) return null;
            owner = source.Source;
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
        return RecordKey.Format(owner);
    }

    public static bool? ReadIsFemale(RadicleEnvironment env, string key)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (!RecordKey.TryParse(key, out var plugin, out var local)) return null;
        try
        {
            if (env.Winner(new FormKey(plugin, local)) is not { } record) return null;
            return env.NpcVisual(record, 1, 0).Female;
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException) { return null; }
    }

    private static string DecodeZString(byte[] bytes)
    {
        var len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = bytes.Length;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(bytes, 0, len);
    }
}
