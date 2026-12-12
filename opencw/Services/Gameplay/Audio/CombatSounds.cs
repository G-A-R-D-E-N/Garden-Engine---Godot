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

    private static readonly SessionRecordCache<string, SoundShotFacts> Facts = new("combat sound", StringComparer.OrdinalIgnoreCase);

    public static bool PlayWeapon(Node3D source, string? weaponKey, IReadOnlyList<string> cues) =>
        PlayCues(source, null, weaponKey, cues, FireDistance);

    public static bool PlayReload(Node3D source, string? weaponKey)
    {
        if (string.IsNullOrWhiteSpace(weaponKey) || !GameLoader.HasLoadOrder) return false;
        var cues = WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Reload, SoundDescriptors.SchemaPaths("WEAP"));
        return cues.Count > 0 && PlayCues(source, null, weaponKey, cues, FireDistance);
    }

    public static bool PlayExplosion(Node3D anchor, Vector3 at, string? explosionKey) =>
        PlayCues(anchor, at, explosionKey, CombatSoundRules.ExplosionCues, ExplosionDistance);

    public static SoundLoop? StartLoop(Node3D source, string? weaponKey)
    {
        if (weaponKey is not { } weapon || !GameLoader.HasLoadOrder) return null;
        return Facts.Get($"link|{weapon}|{CombatSoundRules.AttackLoop}", records => LinkedSoundFacts(records, weapon, CombatSoundRules.AttackLoop)) is { } facts
            && SoundDescriptors.Plan(facts) is { } shot && GameAudio.Load(shot.File, true) is { } stream
            ? ActorSounds.PlayLoop(source, stream, shot.VolumeDb, shot.Pitch, FireDistance)
            : null;
    }

    private static bool PlayCues(Node3D anchor, Vector3? at, string? recordKey, IReadOnlyList<string> cues, float distance)
    {
        if (recordKey is not { } key || !GameLoader.HasLoadOrder) return false;
        foreach (var cue in cues)
            if (Facts.Get($"link|{key}|{cue}", records => LinkedSoundFacts(records, key, cue)) is { } facts)
                return Play(anchor, at, facts, distance);
        return false;
    }

    public static bool PlayImpact(Node3D anchor, Vector3 at, string? weaponKey, string? attackerNpcKey, string? victimNpcKey, FormKey? surface = null)
    {
        if (!GameLoader.HasLoadOrder || (weaponKey is null && attackerNpcKey is null)) return false;
        var source = weaponKey is not null ? "weap:" + weaponKey : "race:" + attackerNpcKey;
        return Facts.Get($"ipct|{source}|{victimNpcKey}|{surface}", records => ImpactFacts(records, weaponKey, attackerNpcKey, victimNpcKey, surface)) is { } facts
            && Play(anchor, at, facts, ImpactDistance);
    }

    private static bool Play(Node3D anchor, Vector3? at, SoundShotFacts facts, float distance)
    {
        if (SoundDescriptors.Plan(facts) is not { } shot || GameAudio.Load(shot.File, false) is not { } stream) return false;
        return at is { } point
            ? ActorSounds.PlayAt(anchor, point, stream, shot.VolumeDb, shot.Pitch, distance)
            : ActorSounds.Play(anchor, stream, shot.VolumeDb, shot.Pitch, distance);
    }

    private static SoundShotFacts? LinkedSoundFacts(RecordSource records, string recordKey, string field) =>
        Winner(records, recordKey) is { } record && records.Link(record, field) is { } sndr
            ? SoundDescriptors.Read(records, sndr)
            : null;

    private static SoundShotFacts? ImpactFacts(RecordSource records, string? weaponKey, string? attackerNpcKey, string? victimNpcKey, FormKey? surface)
    {
        var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
        var sounds = new OpenCommonwealth.Services.Ui.Records.SurfaceImpactSounds(reader);
        var setKey = ImpactSetKey(records, weaponKey, attackerNpcKey);
        if (setKey is null) return null;
        var material = victimNpcKey is null ? surface?.ToString() : RaceOf(records, victimNpcKey) is { } victimRace ? records.LinkKey(victimRace, "RACE\\ImpactMaterialType")?.ToString() : null;
        var impact = sounds.ImpactSetOf(setKey, sounds.MaterialOf(material) ?? material);
        if (impact is null) return null;
        if (GameLoader.TryParseKey(impact.Sound, out var soundKey) && records.Winner(soundKey) is { } sound)
            return SoundDescriptors.ReadSound(records, sound);
        if (GameLoader.TryParseKey(impact.Sound2, out var sound2Key) && records.Winner(sound2Key) is { } sound2)
            return SoundDescriptors.ReadSound(records, sound2);
        return null;
    }

    private static string? ImpactSetKey(RecordSource records, string? weaponKey, string? attackerNpcKey)
    {
        Record? set = weaponKey is not null
            ? Winner(records, weaponKey) is { } weapon ? records.Link(weapon, "WEAP\\ImpactDataSet") : null
            : RaceOf(records, attackerNpcKey) is { } race ? records.Link(race, "RACE\\ImpactDataSet") : null;
        return set is { } record ? records.Environment.Info(record).FormKey.ToString() : null;
    }

    public static Func<RecordSource, FormKey, FormKey?>? NpcRaceResolver { get; set; }

    private static Record? RaceOf(RecordSource records, string? npcKey) =>
        npcKey is not null && GameLoader.TryParseKey(npcKey, out var npc) && NpcRaceResolver?.Invoke(records, npc) is { } race
            ? records.Winner(race)
            : null;

    private static Record? Winner(RecordSource records, string key) =>
        GameLoader.TryParseKey(key, out var form) ? records.Winner(form) : null;
}
