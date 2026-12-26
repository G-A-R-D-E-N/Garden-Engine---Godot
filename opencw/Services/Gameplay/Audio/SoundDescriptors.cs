using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class SoundDescriptors
{
    internal const int Capacity = 512;
    internal const int MaxCompoundDepth = 4;
    private const int MaxRangeDepth = 8;
    private const double FullScale = 65535.0;
    private static readonly object SessionGate = new();
    private static readonly BoundedLru<string, SoundShotFacts?> Facts = new(Capacity, StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;
    private static bool _selectWarned;
    private static bool _gateWarned;

    public static SoundShotFacts? Read(RecordSource records, Record sndr)
    {
        SyncSession();
        var key = records.Environment.Info(sndr).FormKey.ToString();
        int session = GameLoader.SessionId;
        if (Facts.TryGet(session, key, out var hit)) return hit;
        SoundShotFacts? facts;
        try { facts = Build(records, sndr, key); }
        catch (RadicleException e)
        {
            GD.PushWarning($"[Audio] sound descriptor {key}: {e.Message}");
            facts = null;
        }
        Facts.Set(session, key, facts);
        return facts;
    }

    public static SoundShotFacts? ReadSound(RecordSource records, Record? sound)
    {
        if (sound is not { } record) return null;
        var key = records.Info(record).FormKey.ToString();
        if (AcousticRecords.DescriptorIdOf(new RadicleRecordReader(records), key) is not { } descriptorId) return null;
        if (descriptorId == key) return Read(records, record);
        return RecordKey.TryParse(descriptorId, out var plugin, out var localId)
            && records.Winner(new FormKey(plugin, localId)) is { } sndr
                ? Read(records, sndr) : null;
    }


    public static SoundShot? Plan(SoundShotFacts facts, uint? rpm = null, double? listenerDistanceMeters = null, bool allowOutOfRangeLoops = false)
    {
        var shot = SoundVariationPool.Shared.Plan(facts, VariationHost.Instance, SoundCategoryMix.Shared, rpm, listenerDistanceMeters, allowOutOfRangeLoops);
        if (shot is { } planned) CategoryVoices.Note(planned.File, planned.Category);
        return shot;
    }

    internal static string? PlayerVoiceCategory()
    {
        SyncSession();
        return PlayRecordAccess.TryReadActiveRecords<string?>(records =>
            records.FindEditorId("PlayerVoiceSoundCategory_DO", "DFOB") is { } entry && records.LinkKey(entry, "DFOB\\Object") is { } key
                ? DefineCategory(records, key)
                : null,
            out var category, e => GD.PushWarning($"[Audio] player voice category unread: {e.Message}"))
            ? category
            : null;
    }

    public static bool GatesAllow(SoundShotFacts facts) => facts.GatesAllow(VariationHost.Instance);

    internal static IReadOnlyList<string?> SchemaPaths(string signature)
    {
        try { return RecordFieldSchemaEx.For(signature).Select(entry => entry.Path).ToArray(); }
        catch (Exception e) when (e is RadicleException or InvalidOperationException) { return Array.Empty<string?>(); }
    }

    internal static void SyncSession()
    {
        int session = GameLoader.SessionId;
        lock (SessionGate)
        {
            if (_session == session) return;
            _session = session;
            SoundVariationPool.Shared.Clear();
            SoundCategoryMix.Shared.Clear();
        }
    }

    private sealed class VariationHost : ISoundVariationHost
    {
        public static VariationHost Instance { get; } = new();
        public int PickIndex(int count) => Random.Shared.Next(count);
        public double NextVariationUnit() => Random.Shared.NextDouble();
        public double FrequencyFactor(int shift) => SoundDescriptors.FrequencyFactor(shift);

        public int SelectFile(int count, int draw, int? previous)
        {
            try { return PlayRecordAccess.SelectStandardFileIndex(count, draw, previous); }
            catch (RadicleException e) { WarnSelect(e); return draw; }
        }

        public int? SelectRateFile(IReadOnlyList<SoundRateEntry> rateFiles, uint rpm)
        {
            try { return PlayRecordAccess.SelectRateFileIndex(rateFiles.Select(f => new SoundRateFile(f.Rpm, f.File)).ToArray(), rpm); }
            catch (RadicleException e) { WarnSelect(e); return null; }
        }

        public bool Allows(string gate) => !GameLoader.TryParseKey(gate, out var key) || GateHolds(key);
    }

    internal static bool GateHolds(FormKey sndrKey)
    {
        return !PlayRecordAccess.TryReadActiveRecords(records =>
        {
            if (records.Winner(sndrKey) is not { } sndr) return true;
            var env = records.Environment;
            var store = EngineLiveState.Store;
            RadiclePackageSource.PrimePlayer(env, store);
            var rows = env.Conditions(sndr);
            var rules = rows.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
            var live = new StoreLiveState(store, StoreLiveState.PackageSubjects(LiveStateStore.PlayerKey, _ => null), knownQuestsOnly: true);
            return RadicleCtdaAdapter.Evaluate(rules, env.ConditionInputs(sndr, rows, live).ToArray()).Verdict != RuleVerdict.False;
        }, out var holds, ex =>
        {
            if (!_gateWarned) GD.PushWarning($"[Audio] sound conditions {sndrKey} could not be read, playing anyway: {ex.Message}");
            _gateWarned = true;
        }) || holds;
    }

    private static void WarnSelect(RadicleException e)
    {
        if (_selectWarned) return;
        _selectWarned = true;
        GD.PushWarning($"[Audio] Radicle sound file selection failed, using the plain random pick: {e.Message}");
    }

    private static double FrequencyFactor(int shift)
    {
        try { return PlayRecordAccess.SoundFrequencyFactor((sbyte)Math.Clamp(shift, sbyte.MinValue, sbyte.MaxValue)); }
        catch (RadicleException) { return 1.0; }
    }

    private static SoundShotFacts? Build(RecordSource records, Record sndr, string key)
    {
        var env = records.Environment;
        _ = env.SoundFiles(sndr);
        return BuildNode(records, sndr, key, 0);
    }

    private static SoundShotFacts? BuildNode(RecordSource records, Record sndr, string key, int depth)
    {
        if (depth >= 8) return null;
        var env = records.Environment;
        var descriptor = env.SoundDescriptor(sndr);
        var children = new List<SoundShotFacts>();
        foreach (var childKey in descriptor.Descriptors.Where(child => child is not null).Select(child => child!.Value).Distinct())
        {
            if (records.Winner(childKey) is not { } child) continue;
            var childFacts = BuildNode(records, child, childKey.ToString(), depth + 1);
            if (childFacts is not null) children.Add(childFacts);
        }
        var rates = descriptor.RateFiles.Count == 0 ? null : descriptor.RateFiles.Select(f => new SoundRateEntry(f.Rpm, f.Path)).ToArray();
        string? gate = env.Conditions(sndr).Count > 0 ? key : null;
        if (children.Count > 0)
            return new SoundShotFacts(key, Array.Empty<string>(), Children: children, RateFiles: rates, Gate: gate);
        if (descriptor.BaseDescriptor is { } baseKey && records.Winner(baseKey) is { } baseRecord)
        {
            var baseFacts = BuildNode(records, baseRecord, baseKey.ToString(), depth + 1);
            if (baseFacts is null && rates is null) return null;
            return (baseFacts ?? new SoundShotFacts(key, Array.Empty<string>())) with { RateFiles = rates ?? baseFacts?.RateFiles, Gate = gate ?? baseFacts?.Gate };
        }
        return BuildLeaf(records, sndr, key);
    }

    private static SoundShotFacts? BuildLeaf(RecordSource records, Record sndr, string key)
    {
        var env = records.Environment;
        var descriptor = env.SoundDescriptor(sndr);
        var files = env.SoundFiles(sndr);
        if (files.Count == 0) return null;
        var playback = descriptor.Playback;
        bool looping = descriptor.Controls is { Length: > 1 } controls && PlayRecordAccess.SoundIsLooping(controls[1]);
        string? category = descriptor.Category is { } categoryKey ? DefineCategory(records, categoryKey) : null;
        OutputModel? output = descriptor.OutputModel is { } modelKey && records.Winner(modelKey) is { } model ? OutputOf(records, model) : null;
        return new SoundShotFacts(key, files,
            playback?.FrequencyShift ?? 0, playback?.FrequencyVariance ?? 0,
            (playback?.AttenuationHundredths ?? 0) / 100.0, playback?.DbVariance ?? 0,
            looping, category, Gate: env.Conditions(sndr).Count > 0 ? key : null, Output: output);
    }

    private static string DefineCategory(RecordSource records, FormKey categoryKey)
    {
        var mix = SoundCategoryMix.Shared;
        FormKey? at = categoryKey;
        for (int depth = 0; depth < SoundCategoryMix.MaxDepth && at is { } key; depth++)
        {
            string text = key.ToString();
            if (mix.IsDefined(text) || records.Winner(key) is not { } snct) break;
            var parent = records.LinkKey(snct, "SNCT\\ParentCategory");
            double volume = StaticVolume(records, snct) ?? 1.0;
            uint flags = Number(records.GetField(snct, "SNCT\\Flags")) is { } bits ? (uint)Math.Clamp(bits, 0, uint.MaxValue) : 0;
            double defaultMenuVolume = DefaultMenuVolume(records, snct) ?? 1.0;
            mix.Define(new SoundCategoryFacts(text, parent?.ToString(), volume, flags, defaultMenuVolume));
            at = parent;
        }
        return categoryKey.ToString();
    }

    internal static HearRange? Range(RecordSource records, Record sndr, bool ownModelOnly = false)
    {
        try { return Range(records, sndr, ownModelOnly ? MaxRangeDepth : 0); }
        catch (RadicleException e)
        {
            GD.PushWarning($"[Audio] sound range {records.Environment.Info(sndr).FormKey}: {e.Message}");
            return null;
        }
    }

    private static HearRange? Range(RecordSource records, Record sndr, int depth)
    {
        var env = records.Environment;
        var descriptor = env.SoundDescriptor(sndr);
        HearRange? unlimited = null;
        if (descriptor.OutputModel is { } modelKey && records.Winner(modelKey) is { } model)
        {
            if (Meters(env.GetField(model, "SOPM\\FadeOutDistanceEnd")) is float max && max > 0)
                return new HearRange(Meters(env.GetField(model, "SOPM\\FadeOutDistanceStart")) ?? 0, max, StaticAttenuationOf(records, model), OutputOf(records, model));
            if (OutputModel.Attenuates(records.GetField(model, "SOPM\\Flags")) == false)
                unlimited = new HearRange(0f, 0f, StaticAttenuationOf(records, model), OutputOf(records, model));
        }
        if (depth >= MaxRangeDepth) return unlimited;
        var layered = descriptor.Descriptors.Append(descriptor.BaseDescriptor)
            .Select(child => child is { } key && records.Winner(key) is { } next ? Range(records, next, depth + 1) : null)
            .Where(range => range is not null).MaxBy(range => range!.Value.MaxMeters);
        return layered is { MaxMeters: > 0f } ? layered : unlimited ?? layered;
    }

    private static float StaticAttenuationOf(RecordSource records, Record model) =>
        Number(records.GetField(model, "SOPM\\StaticAttenuation")) is { } raw ? SoundOcclusionRules.ClampAttenuation((float)(raw / 100.0)) : 0f;

    private static OutputModel? OutputOf(RecordSource records, Record model)
    {
        if (OutputModel.Attenuates(records.GetField(model, "SOPM\\Flags")) is not { } attenuates) return null;
        float Distance(string field) => Meters(records.GetField(model, field)) ?? 0f;
        float Percent(string field) => (float)((Number(records.GetField(model, field)) ?? 0) / 100.0);
        FadeCurve Curve(string side) => new(Percent($"SOPM\\{side}Curve1"), Percent($"SOPM\\{side}Curve2"), Percent($"SOPM\\{side}Curve3"), Percent($"SOPM\\{side}Curve4"));
        var fade = attenuates
            ? new DistanceFade(Distance("SOPM\\FadeInDistanceStart"), Distance("SOPM\\FadeInDistanceEnd"), Curve("FadeIn"),
                Distance("SOPM\\FadeOutDistanceStart"), Distance("SOPM\\FadeOutDistanceEnd"), Curve("FadeOut"))
            : default;
        float send = Number(records.GetField(model, "SOPM\\ReverbSend")) is { } raw ? Math.Clamp((float)(raw / 100.0), 0f, 1f) : 1f;
        return new OutputModel(OutputModel.IsPositional(records.GetField(model, "SOPM\\Type")), send, fade);
    }

    private static float? Meters(string? units) =>
        float.TryParse(units, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value / WorldScale.Fo4UnitsPerMeter : null;

    internal static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    internal static double? StaticVolume(RecordSource records, Record snct) =>
        Number(records.GetField(snct, "SNCT\\StaticVolume")) is { } raw ? raw / FullScale : null;

    internal static double? DefaultMenuVolume(RecordSource records, Record snct) =>
        Number(records.GetField(snct, "SNCT\\DefaultMenuValue")) is { } raw
            ? (raw > 1.0 ? raw / FullScale : raw)
            : null;

    internal static double? CategoryStaticVolume(RecordSource records, Record sndr)
    {
        if (records.Environment.SoundDescriptor(sndr).Category is not { } categoryKey) return null;
        if (records.Winner(categoryKey) is not { } snct) return null;
        return StaticVolume(records, snct);
    }

    internal static double? DescriptorStaticVolume(RecordSource records, Record sndr, int depth)
    {
        if (CategoryStaticVolume(records, sndr) is { } volume) return volume;
        if (depth >= MaxCompoundDepth) return null;
        return ChildDescriptorVolume(records, sndr, depth);
    }

    private static double? ChildDescriptorVolume(RecordSource records, Record sndr, int depth)
    {
        var descriptor = records.Environment.SoundDescriptor(sndr);
        foreach (var childKey in descriptor.Descriptors.Append(descriptor.BaseDescriptor))
        {
            if (childKey is { } key && records.Winner(key) is { } child
                && DescriptorStaticVolume(records, child, depth + 1) is { } volume)
                return volume;
        }
        return null;
    }

}

internal readonly record struct HearRange(float FullMeters, float MaxMeters, float StaticAttenuationDb = 0f, OutputModel? Output = null)
{
    public OcclusionProfile Occlusion => OcclusionProfile.FromStaticAttenuation(StaticAttenuationDb);
}

