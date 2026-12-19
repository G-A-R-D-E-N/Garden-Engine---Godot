using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth;

public sealed class PlayerSwimService
{
    private readonly Func<double> _endurance;
    private readonly Func<double> _eyeHeight;
    private readonly Func<Vector3> _position;
    private readonly Func<string> _waterTypeKey;
    private readonly Action<double> _damage;
    private readonly Action<double, double> _radiation;
    private readonly MovementReadSession<SwimSettings> _settings;
    private readonly System.Collections.Generic.Dictionary<string, WaterContactSpell> _waterCache = new();
    private readonly System.Collections.Generic.HashSet<string> _warnedWaterKeys = new(StringComparer.OrdinalIgnoreCase);

    public PlayerSwimService(Func<double> endurance, Func<double> eyeHeight, Func<Vector3> position, Func<string> waterTypeKey, Action<double> damage, Action<double, double> radiation)
    {
        _endurance = endurance ?? throw new ArgumentNullException(nameof(endurance));
        _eyeHeight = eyeHeight ?? throw new ArgumentNullException(nameof(eyeHeight));
        _position = position ?? throw new ArgumentNullException(nameof(position));
        _waterTypeKey = waterTypeKey ?? throw new ArgumentNullException(nameof(waterTypeKey));
        _damage = damage ?? throw new ArgumentNullException(nameof(damage));
        _radiation = radiation ?? throw new ArgumentNullException(nameof(radiation));
        Meter = new BreathMeter(SwimSettings.Empty);
        _settings = new MovementReadSession<SwimSettings>(SwimSettings.Empty, ReadSwimOnce, line => GD.Print($"[Swim] {line}"));
    }

    public BreathMeter Meter { get; }

    public BreathTick LastTick { get; private set; } = new(double.PositiveInfinity, 0, false, false);

    public SwimSettings Settings => _settings.Current(PlayRecordAccess.HasRecords, PlayRecordAccess.RecordSessionId, PlayRecordAccess.IsRecordLockHeld);

    public double SubmergedDepthMeters => Settings.SubmergedDepthMeters(WorldScale.Fo4UnitsPerMeter);

    public bool HeadSubmerged(double surfaceY) =>
        SwimRules.HeadSubmerged(_position().Y + _eyeHeight(), surfaceY, SubmergedDepthMeters);

    public BreathTick Tick(float dt, double surfaceY, bool inWater)
    {
        var settings = Settings;
        Meter.UseSettings(settings);
        var water = inWater ? ContactRates(ResolveContactSpell()) : WaterTypeInfo.Empty;
        bool submerged = inWater && double.IsFinite(surfaceY) && HeadSubmerged(surfaceY);
        LastTick = Meter.Tick(dt, submerged, _endurance(), water, inWater);
        if (LastTick.DrowningDamage > 0) _damage(LastTick.DrowningDamage);
        if (LastTick.Radiation > 0) _radiation(LastTick.Radiation, dt);
        return LastTick;
    }

    public void Reset()
    {
        Meter.Reset();
        LastTick = new BreathTick(Meter.Breath, 0, false, false);
    }

    private WaterContactSpell ResolveContactSpell()
    {
        var key = _waterTypeKey() ?? "";
        if (string.IsNullOrWhiteSpace(key)) return WaterContactSpell.None;
        var cacheKey = PlayRecordAccess.RecordSessionId + "|" + key;
        return ResolveCachedWaterType(_waterCache, cacheKey, PlayRecordAccess.HasRecords, () =>
        {
            var complete = false;
            var ok = PlayRecordAccess.TryReadRecords(
                records =>
                {
                    var reader = new RadicleRecordReader(records);
                    var spell = WaterContactSpell.Read(reader, key);
                    complete = reader.FailureCount == 0;
                    return spell;
                },
                out var value,
                ex => WarnWater(cacheKey, ex));
            if (ok && !complete) WarnWater(cacheKey, new InvalidOperationException($"WATR {key}: record read(s) failed; the readable contact effects apply and the water type is retried."));
            if (ok && complete) GD.Print($"[Swim] water {key}: {value.Effects.Count} contact effect(s)");
            return (ok && complete, ok ? value : WaterContactSpell.None);
        });
    }

    private WaterTypeInfo ContactRates(WaterContactSpell contact)
    {
        if (contact.Effects.Count == 0) return WaterTypeInfo.Empty;
        var failed = false;
        if (!PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records);
                var evaluated = contact.Rates(new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
                    global: key => GlobalVariables.Current.Get(RecordKey.Format(key)) ?? GlobalValues.Value(reader, key),
                    records: () => reader, keywords: () => EngineLiveState.Store.Keywords));
                failed = reader.FailureCount > 0;
                return evaluated;
            },
            out var rates,
            ex => WarnWater("rates", ex))) return WaterTypeInfo.Empty;
        if (failed) WarnWater("rates", new InvalidOperationException("WATR rates: record read(s) failed; the readable contact effects apply."));
        else _warnedWaterKeys.Remove("rates");
        return rates;
    }

    private void WarnWater(string key, Exception ex)
    {
        if (_warnedWaterKeys.Add(key)) GD.PushWarning($"[Swim] WATR read failed: {ex.Message}");
    }

    public static WaterContactSpell ResolveCachedWaterType(
        System.Collections.Generic.Dictionary<string, WaterContactSpell> cache,
        string cacheKey,
        bool hasRecords,
        Func<(bool Ok, WaterContactSpell Value)> read)
    {
        if (cache.TryGetValue(cacheKey, out var cached)) return cached;
        if (!hasRecords) return WaterContactSpell.None;
        var (cacheable, value) = read();
        if (!cacheable) return value;
        cache[cacheKey] = value;
        return value;
    }

    private static SwimSettings ReadSwimOnce()
    {
        using var scope = new RecordReadScope();
        return SwimRecordSettings.ReadSwim(new RadicleRecordReader(scope.Records));
    }
}
