using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Combat
{
public enum WeaponAnimPhase
{
    Equip,
    Fire,
    Bolt,
    Reload,
    MagIn,
    ReloadComplete,
    ReloadCancel,
    Sheathe,
}

public readonly record struct WeaponAnimEvent
{
    public WeaponAnimEvent(WeaponAnimPhase phase, double atSeconds)
    {
        Phase = phase;
        AtSeconds = atSeconds;
    }

    public WeaponAnimPhase Phase { get; }

    public double AtSeconds { get; }
}

public readonly record struct WeaponDurations
{
    public WeaponDurations(double fireSeconds, double reloadSeconds, double attackSeconds)
    {
        FireSeconds = fireSeconds;
        ReloadSeconds = reloadSeconds;
        AttackSeconds = attackSeconds;
    }

    public double FireSeconds { get; }

    public double ReloadSeconds { get; }

    public double AttackSeconds { get; }

    public static WeaponDurations Of(WeaponInfo weapon) =>
        new(weapon.Scaled(weapon.FireSeconds), weapon.ReloadDurationSeconds, weapon.Scaled(weapon.AttackSeconds));
}

public readonly record struct ReloadMarkers
{
    public static readonly ReloadMarkers None = new(null, null);

    public ReloadMarkers(double? magInSeconds, double? boltSeconds)
    {
        MagInSeconds = magInSeconds;
        BoltSeconds = boltSeconds;
    }

    public double? MagInSeconds { get; }

    public double? BoltSeconds { get; }
}

public sealed record WeaponAnimTimings
{
    public WeaponAnimTimings(WeaponInfo weapon, WeaponDurations durations, ReloadMarkers markers, string? weaponKey = null)
    {
        Weapon = weapon ?? throw new ArgumentNullException(nameof(weapon));
        Durations = durations;
        Markers = markers;
        WeaponKey = weaponKey;
    }

    public WeaponInfo Weapon { get; }

    public WeaponDurations Durations { get; }

    public ReloadMarkers Markers { get; }

    public string? WeaponKey { get; }

    public bool IsRanged => Weapon.Kind == WeaponKind.Ranged;

    public WeaponAnimTimings For(WeaponInfo held)
    {
        var durations = WeaponDurations.Of(held);
        if (durations == Durations) return this;
        var scale = ReloadSeconds > 0 ? durations.ReloadSeconds / ReloadSeconds : 0;
        return new(held, durations, new ReloadMarkers(Markers.MagInSeconds * scale, Markers.BoltSeconds * scale), WeaponKey);
    }

    public double FireSeconds => Durations.FireSeconds;

    public double ReloadSeconds => Durations.ReloadSeconds;

    public double AttackSeconds => Durations.AttackSeconds;

    public double? MagInSeconds => Markers.MagInSeconds;

    public double? BoltSeconds => Markers.BoltSeconds;

    public double DurationFor(WeaponAnimPhase phase) => phase switch
    {
        WeaponAnimPhase.Fire => FireSeconds,
        WeaponAnimPhase.Reload => ReloadSeconds,
        WeaponAnimPhase.Equip
            or WeaponAnimPhase.Sheathe
            or WeaponAnimPhase.MagIn
            or WeaponAnimPhase.Bolt
            or WeaponAnimPhase.ReloadComplete => 0.0,
        _ => AttackSeconds,
    };

    public IReadOnlyList<WeaponAnimEvent> ReloadEvents() => BuildReloadEvents(MagInSeconds, BoltSeconds, ReloadSeconds);

    internal static List<WeaponAnimEvent> BuildReloadEvents(double? magIn, double? bolt, double reloadSeconds)
    {
        var events = new List<WeaponAnimEvent> { new(WeaponAnimPhase.Reload, 0.0) };
        AddMagInEvent(events, magIn, reloadSeconds);
        AddBoltEvent(events, magIn, bolt, reloadSeconds);
        AddReloadCompleteEvent(events, reloadSeconds);
        return events;
    }

    private static void AddMagInEvent(List<WeaponAnimEvent> events, double? magIn, double reloadSeconds)
    {
        if (magIn is { } mag && mag > 0.0 && mag < reloadSeconds)
            events.Add(new WeaponAnimEvent(WeaponAnimPhase.MagIn, mag));
    }

    private static void AddBoltEvent(List<WeaponAnimEvent> events, double? magIn, double? bolt, double reloadSeconds)
    {
        if (bolt is { } rack && IsValidBolt(rack, magIn, reloadSeconds))
            events.Add(new WeaponAnimEvent(WeaponAnimPhase.Bolt, rack));
    }

    private static bool IsValidBolt(double rack, double? magIn, double reloadSeconds) =>
        rack > 0.0 && rack < reloadSeconds && rack > (magIn ?? 0.0);

    private static void AddReloadCompleteEvent(List<WeaponAnimEvent> events, double reloadSeconds)
    {
        if (reloadSeconds > 0.0)
            events.Add(new WeaponAnimEvent(WeaponAnimPhase.ReloadComplete, reloadSeconds));
    }

    public static WeaponAnimTimings Of(WeaponInfo weapon) => Of(weapon, ReloadMarkers.None);

    public static WeaponAnimTimings Of(WeaponInfo weapon, ReloadMarkers markers) => new(weapon, WeaponDurations.Of(weapon), markers);

    public static WeaponAnimTimings Of(WeaponInfo weapon, ReloadMarkers markers, string? weaponKey) => new(weapon, WeaponDurations.Of(weapon), markers, weaponKey);

    public static WeaponAnimTimings Of(WeaponInfo weapon, double? magInSeconds, double? boltSeconds) =>
        Of(weapon, new ReloadMarkers(magInSeconds, boltSeconds));

    public static WeaponAnimTimings Of(WeaponInfo weapon, double? magInSeconds, double? boltSeconds, string? weaponKey) =>
        Of(weapon, new ReloadMarkers(magInSeconds, boltSeconds), weaponKey);

    public static WeaponAnimTimings? ReadFrom(IRecordReader reader, string weaponKey, Func<int, string, double?>? markerFraction = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(weaponKey) || reader.Signature(weaponKey) != "WEAP") return null;
        var weapon = WeaponInfo.Read(
            path => reader.Scalar(weaponKey, path),
            path => LinkOf(reader, weaponKey, path),
            ammo => AmmoDamage(reader, ammo),
            (linked, path) => reader.Scalar(linked, path));
        double reloadSeconds = weapon.ReloadDurationSeconds;
        var markers = new ReloadMarkers(
            MarkerSeconds(markerFraction, weapon.AnimationType, "MagIn", reloadSeconds),
            MarkerSeconds(markerFraction, weapon.AnimationType, "Bolt", reloadSeconds));
        return Of(weapon, markers, weaponKey);
    }

    private static string? LinkOf(IRecordReader reader, string key, string path) =>
        RecordRows.Link(reader, key, path)
        ?? (reader.FormLinks(key, path) is { Count: > 0 } links ? links[0] : null);

    private static double? MarkerSeconds(Func<int, string, double?>? markerFraction, int animationType, string marker, double reloadSeconds)
    {
        if (markerFraction is null || reloadSeconds <= 0.0 || !double.IsFinite(reloadSeconds)) return null;
        var fraction = markerFraction(animationType, marker);
        return fraction is { } f && double.IsFinite(f) && f >= 0.0 && f <= 1.0 ? f * reloadSeconds : null;
    }

    private static double AmmoDamage(IRecordReader reader, string ammoKey) =>
        double.TryParse(reader.Scalar(ammoKey, "AMMO\\Damage"), NumberStyles.Float, CultureInfo.InvariantCulture, out var damage)
        && double.IsFinite(damage) && damage >= 0.0
            ? damage
            : 0.0;
}

public sealed class WeaponTimingCache
{
    public const float DefaultClipRetrySeconds = 2f;

    private readonly Func<string, WeaponAnimTimings?> _readFromRecords;
    private readonly Func<bool> _hasRecordSession;
    private readonly Func<int, bool> _hasReloadClip;
    private readonly float _retrySeconds;
    private string? _key;
    private WeaponInfo? _source;
    private WeaponAnimTimings? _cached;
    private int _session = -1;
    private bool _hasCache;
    private bool _needsClipRetry;
    private float _retryWait;

    public WeaponTimingCache(
        Func<string, WeaponAnimTimings?> readFromRecords,
        Func<bool> hasRecordSession,
        Func<int, bool> hasReloadClip,
        float retrySeconds = DefaultClipRetrySeconds)
    {
        _readFromRecords = readFromRecords ?? throw new ArgumentNullException(nameof(readFromRecords));
        _hasRecordSession = hasRecordSession ?? throw new ArgumentNullException(nameof(hasRecordSession));
        _hasReloadClip = hasReloadClip ?? throw new ArgumentNullException(nameof(hasReloadClip));
        _retrySeconds = retrySeconds > 0f ? retrySeconds : DefaultClipRetrySeconds;
    }

    public bool NeedsClipRetry => _needsClipRetry;

    public WeaponAnimTimings? GetOrResolve(WeaponInfo weapon, string key, int session)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        if (Matches(key, session, weapon)) return _cached;
        return Resolve(weapon, key, session);
    }

    public bool PollLateReloadClip(float dt, WeaponInfo? weapon)
    {
        if (!_needsClipRetry || dt <= 0f) return false;
        if ((_retryWait -= dt) > 0f) return false;
        _retryWait = _retrySeconds;
        if (weapon is null || !_hasReloadClip(weapon.AnimationType)) return false;
        _hasCache = false;
        _needsClipRetry = false;
        return true;
    }

    private WeaponAnimTimings? Resolve(WeaponInfo weapon, string key, int session)
    {
        var fromRecords = _readFromRecords(key)?.For(weapon);
        if (fromRecords is not null)
        {
            Store(key, session, weapon, fromRecords, ShouldRetryClip(fromRecords, weapon));
            return fromRecords;
        }
        if (_hasRecordSession())
        {
            Store(key, session, weapon, null, needsClipRetry: false);
            return null;
        }
        var fallback = WeaponAnimTimings.Of(weapon, ReloadMarkers.None, key);
        Store(key, session, weapon, fallback, needsClipRetry: false);
        return fallback;
    }

    private bool Matches(string key, int session, WeaponInfo weapon) =>
        _hasCache
        && session == _session
        && string.Equals(key, _key, StringComparison.OrdinalIgnoreCase)
        && ReferenceEquals(_source, weapon);

    private bool ShouldRetryClip(WeaponAnimTimings timings, WeaponInfo weapon) =>
        timings.IsRanged
        && timings.MagInSeconds is null
        && timings.BoltSeconds is null
        && !_hasReloadClip(weapon.AnimationType);

    private void Store(string key, int session, WeaponInfo weapon, WeaponAnimTimings? timings, bool needsClipRetry)
    {
        _key = key;
        _source = weapon;
        _cached = timings;
        _session = session;
        _hasCache = true;
        _needsClipRetry = needsClipRetry;
        _retryWait = needsClipRetry ? _retrySeconds : 0f;
    }
}
}
