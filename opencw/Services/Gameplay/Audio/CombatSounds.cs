using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Combat;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Services.Audio;

public static class CombatSounds
{
    public const float FireDistance = 80f;
    public const float ImpactDistance = 60f;
    public const float ExplosionDistance = 150f;

    private sealed record Heard(SoundShotFacts Facts, IReadOnlyDictionary<string, HearRange?> Ranges);

    private static readonly SessionRecordCache<string, Heard> Sounds = new("combat sound", StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlyDictionary<string, HearRange?> NoRanges = new Dictionary<string, HearRange?>();

    public static bool PlayWeapon(Node3D source, string? weaponKey, IReadOnlyList<string> cues, bool whilePaused = false) =>
        PlayWeaponWithOverrides(source, weaponKey, cues, activeKeywords: null, directSoundOverrideKey: null, whilePaused: whilePaused);

    public static bool PlayWeaponWithOverrides(
        Node3D source,
        string? weaponKey,
        IReadOnlyList<string> cues,
        IReadOnlyCollection<string>? activeKeywords,
        string? directSoundOverrideKey = null,
        bool whilePaused = false)
    {
        if (weaponKey is null || !GameLoader.HasLoadOrder) return false;
        if (!string.IsNullOrWhiteSpace(directSoundOverrideKey)
            && Sounds.Get($"sndr|{directSoundOverrideKey}", records => DirectSound(records, directSoundOverrideKey)) is { } direct)
            return Play(source, null, direct, FireDistance, whilePaused);
        if (activeKeywords is { Count: > 0 }
            && ResolveKeywordMappedSound(weaponKey, activeKeywords, isLoop: false, isPlayer2D: cues.Count > 1) is { } mapped)
            return Play(source, null, mapped, FireDistance, whilePaused);
        return PlayCues(source, null, weaponKey, cues, FireDistance, whilePaused);
    }

    public static bool PlayCasingImpact(Node3D anchor, Vector3 at, string? surface = null)
    {
        if (!GameLoader.HasLoadOrder) return false;
        var editorId = ResolveCasingSoundEditorId(surface);
        if (editorId is not null && ActorSounds.PlayEditorIdAt(anchor, at, editorId)) return true;
        if (!string.IsNullOrWhiteSpace(surface) && ActorSounds.PlayEditorIdAt(anchor, at, $"PHYBulletShellCasing{surface}")) return true;
        return ActorSounds.PlayEditorIdAt(anchor, at, "PHYBulletShellCasing");
    }

    private static string? ResolveCasingSoundEditorId(string? surface)
    {
        if (string.IsNullOrWhiteSpace(surface)) return null;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            var sounds = new OpenCommonwealth.Services.Ui.Records.SurfaceImpactSounds(reader);
            var matKey = sounds.MaterialOf(surface) ?? surface;
            var matName = reader.EditorId(matKey);
            if (string.IsNullOrWhiteSpace(matName)) return null;
            var suffix = matName.StartsWith("Material", StringComparison.OrdinalIgnoreCase) && matName.Length > 8
                ? matName[8..]
                : matName;
            return $"PHYBulletShellCasing{suffix}";
        }, out var resolved, _ => { }) ? resolved : null;
    }

    private static Heard? DirectSound(RecordSource records, string soundKey) =>
        GameLoader.TryParseKey(soundKey, out var fk) && records.Winner(fk) is { } sndr
            && SoundDescriptors.Read(records, sndr) is { } facts
            ? new Heard(facts, RangesOf(records, sndr, facts))
            : null;

    private static Heard? ResolveKeywordMappedSound(string weaponKey, IReadOnlyCollection<string> activeKeywords, bool isLoop, bool isPlayer2D)
    {
        var cacheKey = $"kssm|{weaponKey}|{isLoop}|{isPlayer2D}|{string.Join(",", activeKeywords)}";
        return Sounds.Get(cacheKey, records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            var rules = new List<SoundKeywordMappingRule>();
            foreach (var kssm in reader.Winners("KSSM"))
            {
                var kws = reader.FormLinks(kssm, "KNAM");
                if (kws.Count == 0) continue;
                var sndr = OpenCommonwealth.Services.Ui.Records.RecordRows.Link(reader, kssm, "KSSM\\PrimaryDescriptor")
                    ?? OpenCommonwealth.Services.Ui.Records.RecordRows.Link(reader, kssm, "KSSM\\SoundDescriptor")
                    ?? (isLoop ? OpenCommonwealth.Services.Ui.Records.RecordRows.Link(reader, kssm, "KSSM\\ExteriorTail") : null);
                if (string.IsNullOrWhiteSpace(sndr)) continue;
                var hasVats = !string.IsNullOrWhiteSpace(OpenCommonwealth.Services.Ui.Records.RecordRows.Link(reader, kssm, "KSSM\\VATSDescriptor"));
                var hasTail = !string.IsNullOrWhiteSpace(OpenCommonwealth.Services.Ui.Records.RecordRows.Link(reader, kssm, "KSSM\\ExteriorTail"));
                var reverbCount = reader.List(kssm, "KSSM\\SoundReverbClass").Count;
                var priority = kws.Count * 10 + (hasVats ? 2 : 0) + (hasTail ? 1 : 0) + Math.Min(reverbCount, 5);
                rules.Add(new SoundKeywordMappingRule(kssm, kws, sndr, Priority: priority, IsLoop: isLoop, IsPlayer2D: isPlayer2D));
            }
            var resolved = CombatSoundRules.ResolveSoundOverride(activeKeywords, rules, null);
            return resolved is not null ? DirectSound(records, resolved) : null;
        });
    }

    public static bool PlayReload(Node3D source, string? weaponKey)
    {
        if (string.IsNullOrWhiteSpace(weaponKey) || !GameLoader.HasLoadOrder) return false;
        var cues = WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Reload, SoundDescriptors.SchemaPaths("WEAP"));
        return cues.Count > 0 && PlayCues(source, null, weaponKey, cues, FireDistance);
    }

    public static bool PlayExplosion(Node3D anchor, Vector3 at, string? explosionKey)
    {
        var played = false;
        foreach (var cue in CombatSoundRules.ExplosionCues)
            played |= PlayCues(anchor, at, explosionKey, [cue], ExplosionDistance);
        return played;
    }

    public static SoundLoop? StartLoop(Node3D source, string? weaponKey, IReadOnlyCollection<string>? activeKeywords = null)
    {
        if (weaponKey is not { } weapon || !GameLoader.HasLoadOrder) return null;
        var heard = activeKeywords is { Count: > 0 }
            ? ResolveKeywordMappedSound(weapon, activeKeywords, isLoop: true, isPlayer2D: false)
            : null;
        heard ??= Sounds.Get($"link|{weapon}|{CombatSoundRules.AttackLoop}", records => Linked(records, weapon, CombatSoundRules.AttackLoop));
        return heard is not null
            && SoundDescriptors.Plan(heard.Facts) is { } shot && GameAudio.Load(shot.File, true) is { } stream
            ? ActorSounds.PlayLoop(source, stream, Playback(shot, heard.Ranges, FireDistance))
            : null;
    }

    private static bool PlayCues(Node3D anchor, Vector3? at, string? recordKey, IReadOnlyList<string> cues, float distance, bool whilePaused = false)
    {
        if (recordKey is not { } key || !GameLoader.HasLoadOrder) return false;
        foreach (var cue in cues)
            if (Sounds.Get($"link|{key}|{cue}", records => Linked(records, key, cue)) is { } heard)
                return Play(anchor, at, heard, distance, whilePaused);
        return false;
    }

    public static Func<Vector3, Vector3, string?>? SurfaceAlong { get; set; }

    public static bool PlayImpact(Node3D anchor, Vector3 at, string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface = null, string? impactDataSetOverrideKey = null)
    {
        if (!GameLoader.HasLoadOrder || (weaponKey is null && attackerNpcKey is null && impactDataSetOverrideKey is null)) return false;
        var source = !string.IsNullOrWhiteSpace(impactDataSetOverrideKey) ? "ipds:" + impactDataSetOverrideKey
            : weaponKey is not null ? "weap:" + weaponKey
            : "race:" + attackerNpcKey;
        var played = false;
        foreach (var second in new[] { false, true })
            if (Sounds.Get($"ipct|{source}|{victimNpcKey}|{surface}|{second}", records => Impact(records, weaponKey, attackerNpcKey, victimNpcKey, surface, second, impactDataSetOverrideKey)) is { } heard)
                played |= Play(anchor, at, heard, ImpactDistance);
        return played;
    }

    private static bool Play(Node3D anchor, Vector3? at, Heard heard, float fallbackDistance, bool whilePaused = false)
    {
        if (SoundDescriptors.Plan(heard.Facts) is not { } shot || GameAudio.Load(shot.File, false) is not { } stream) return false;
        var playback = Playback(shot, heard.Ranges, fallbackDistance, whilePaused);
        return at is { } point
            ? ActorSounds.PlayAt(anchor, point, stream, in playback)
            : ActorSounds.Play(anchor, stream, in playback);
    }

    private static ActorSoundPlayback Playback(SoundShot shot, IReadOnlyDictionary<string, HearRange?> ranges, float fallbackDistance, bool whilePaused = false)
    {
        var range = shot.SourceKey is { } key && ranges.TryGetValue(key, out var found) ? found : null;
        var (max, unit) = HearingDistance.Of(range?.FullMeters, range?.MaxMeters, fallbackDistance);
        return new ActorSoundPlayback(shot.VolumeDb, shot.Pitch, max, UnitSize: unit, Priority: AudioRayPriority.Tier1Critical, WhilePaused: whilePaused) { Output = range?.Output };
    }

    private static Heard? Linked(RecordSource records, string recordKey, string field) =>
        Winner(records, recordKey) is { } record && records.Link(record, field) is { } sndr && SoundDescriptors.Read(records, sndr) is { } facts
            ? new Heard(facts, RangesOf(records, sndr, facts))
            : null;

    internal static IReadOnlyDictionary<string, HearRange?> RangesOf(RecordSource records, Record sndr, SoundShotFacts facts)
    {
        var ranges = new Dictionary<string, HearRange?>(StringComparer.OrdinalIgnoreCase);
        if (facts.Children is null) ranges[facts.Key] = SoundDescriptors.Range(records, sndr);
        else Collect(records, facts, null, ranges);
        return ranges;
    }

    private static void Collect(RecordSource records, SoundShotFacts facts, HearRange? inherited, Dictionary<string, HearRange?> ranges)
    {
        var range = (Winner(records, facts.Key) is { } record
            ? SoundDescriptors.Range(records, record, ownModelOnly: facts.Children is not null)
            : null) ?? inherited;
        ranges[facts.Key] = range;
        if (facts.Children is { } children)
            foreach (var child in children) Collect(records, child, range, ranges);
    }

    private static Heard? Impact(RecordSource records, string? weaponKey, string? attackerNpcKey, string? victimNpcKey, string? surface, bool second, string? impactDataSetOverrideKey = null)
    {
        var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
        var sounds = new OpenCommonwealth.Services.Ui.Records.SurfaceImpactSounds(reader);
        var setKey = !string.IsNullOrWhiteSpace(impactDataSetOverrideKey)
            ? impactDataSetOverrideKey
            : ImpactSetKey(records, weaponKey, attackerNpcKey);
        if (setKey is null) return null;
        var material = victimNpcKey is null ? surface : RaceOf(records, victimNpcKey) is { } victimRace ? records.LinkKey(victimRace, "RACE\\ImpactMaterialType")?.ToString() : null;
        var impact = sounds.ImpactSetOf(setKey, sounds.MaterialOf(material) ?? material);
        if (impact is null || (second && string.Equals(impact.Sound, impact.Sound2, StringComparison.OrdinalIgnoreCase))) return null;
        if (!GameLoader.TryParseKey(second ? impact.Sound2 : impact.Sound, out var soundKey) || records.Winner(soundKey) is not { } sound
            || SoundDescriptors.ReadSound(records, sound) is not { } facts) return null;
        return new Heard(facts, records.Info(sound).Signature == "SNDR" ? RangesOf(records, sound, facts) : NoRanges);
    }

    private static string? ImpactSetKey(RecordSource records, string? weaponKey, string? attackerNpcKey)
    {
        Record? set = weaponKey is not null
            ? Winner(records, weaponKey) is { } weapon ? records.Link(weapon, "WEAP\\ImpactDataSet") : null
            : RaceOf(records, attackerNpcKey) is { } race ? records.Link(race, "RACE\\ImpactDataSet") : null;
        return set is { } record ? records.Info(record).FormKey.ToString() : null;
    }

    public static Func<RecordSource, FormKey, FormKey?>? NpcRaceResolver { get; set; }

    private static Record? RaceOf(RecordSource records, string? npcKey) =>
        npcKey is not null && GameLoader.TryParseKey(npcKey, out var npc) && NpcRaceResolver?.Invoke(records, npc) is { } race
            ? records.Winner(race)
            : null;

    private static Record? Winner(RecordSource records, string key) =>
        GameLoader.TryParseKey(key, out var form) ? records.Winner(form) : null;
}
