using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class SoundDescriptors
{
    internal const int Capacity = 512;
    internal const int MaxCompoundDepth = 4;
    private const double FullScale = 65535.0;
    private static readonly BoundedLru<string, SoundShotFacts?> Facts = new(Capacity, StringComparer.OrdinalIgnoreCase);
    private static int _session = -1;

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

    public static SoundShot? Plan(SoundShotFacts facts) =>
        SoundVariationPool.Shared.Plan(facts, VariationHost.Instance, SoundCategoryMix.Shared);

    private static void SyncSession()
    {
        if (_session == GameLoader.SessionId) return;
        _session = GameLoader.SessionId;
        SoundVariationPool.Shared.Clear();
        SoundCategoryMix.Shared.Clear();
    }

    private sealed class VariationHost : ISoundVariationHost
    {
        public static VariationHost Instance { get; } = new();
        public int Pick(int count) => Random.Shared.Next(count);
        public double NextUnit() => Random.Shared.NextDouble();
        public double FrequencyFactor(int shift) => SoundDescriptors.FrequencyFactor(shift);
    }

    private static double FrequencyFactor(int shift)
    {
        try { return RadicleEnvironment.SoundFrequencyFactor((sbyte)Math.Clamp(shift, sbyte.MinValue, sbyte.MaxValue)); }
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
        if (children.Count > 0)
            return new SoundShotFacts(key, Array.Empty<string>(), Children: children);
        if (descriptor.BaseDescriptor is { } baseKey && records.Winner(baseKey) is { } baseRecord)
            return BuildNode(records, baseRecord, baseKey.ToString(), depth + 1);
        return BuildLeaf(records, sndr, key);
    }

    private static SoundShotFacts? BuildLeaf(RecordSource records, Record sndr, string key)
    {
        var env = records.Environment;
        var descriptor = env.SoundDescriptor(sndr);
        var files = env.SoundFiles(sndr);
        if (files.Count == 0) return null;
        var playback = descriptor.Playback;
        bool looping = descriptor.Controls is { Length: > 1 } controls && RadicleEnvironment.SoundIsLooping(controls[1]);
        string? category = descriptor.Category is { } categoryKey ? DefineCategory(records, categoryKey) : null;
        return new SoundShotFacts(key, files,
            playback?.FrequencyShift ?? 0, playback?.FrequencyVariance ?? 0,
            (playback?.AttenuationHundredths ?? 0) / 100.0, playback?.DbVariance ?? 0,
            looping, category);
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
            double volume = Number(records.GetField(snct, "SNCT\\StaticVolume")) is { } raw ? raw / FullScale : 1.0;
            uint flags = Number(records.GetField(snct, "SNCT\\Flags")) is { } bits ? (uint)Math.Clamp(bits, 0, uint.MaxValue) : 0;
            mix.Define(new SoundCategoryFacts(text, parent?.ToString(), volume, flags));
            at = parent;
        }
        return categoryKey.ToString();
    }

    internal static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
