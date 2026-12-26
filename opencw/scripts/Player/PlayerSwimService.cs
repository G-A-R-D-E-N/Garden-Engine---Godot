using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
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
    private readonly Func<bool>? _waterBreathing;
    private readonly MovementReadSession<SwimSettings> _settings;
    private readonly System.Collections.Generic.Dictionary<string, WaterContactSpell> _waterCache = new();
    private readonly System.Collections.Generic.HashSet<string> _warnedWaterKeys = new(StringComparer.OrdinalIgnoreCase);
    private double _contactScriptCooldown;

    public PlayerSwimService(Func<double> endurance, Func<double> eyeHeight, Func<Vector3> position, Func<string> waterTypeKey, Action<double> damage, Action<double, double> radiation, Func<bool>? waterBreathing = null)
    {
        _endurance = endurance ?? throw new ArgumentNullException(nameof(endurance));
        _eyeHeight = eyeHeight ?? throw new ArgumentNullException(nameof(eyeHeight));
        _position = position ?? throw new ArgumentNullException(nameof(position));
        _waterTypeKey = waterTypeKey ?? throw new ArgumentNullException(nameof(waterTypeKey));
        _damage = damage ?? throw new ArgumentNullException(nameof(damage));
        _radiation = radiation ?? throw new ArgumentNullException(nameof(radiation));
        _waterBreathing = waterBreathing;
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
        if (WeaponHitEffectsHost.Perks is { } perks)
        {
            var baseCap = settings.BreathCapacity(_endurance());
            if (baseCap > 0 && double.IsFinite(baseCap))
                Meter.BreathScale = Math.Max(0.1, perks.BreathTimer("Player", baseCap) / baseCap);
        }
        var contactSpell = inWater ? ResolveContactSpell() : WaterContactSpell.None;
        var water = inWater ? ContactRates(contactSpell) : WaterTypeInfo.Empty;
        bool submerged = inWater && double.IsFinite(surfaceY) && HeadSubmerged(surfaceY);
        bool waterBreathing = _waterBreathing?.Invoke() == true;
        LastTick = Meter.Tick(dt, submerged, _endurance(), water, inWater, waterBreathing);
        if (LastTick.DrowningDamage > 0) _damage(LastTick.DrowningDamage);
        if (LastTick.Radiation > 0) _radiation(LastTick.Radiation, dt);
        if (inWater && contactSpell.FullEffects.Count > 0)
        {
            _contactScriptCooldown -= dt;
            if (_contactScriptCooldown <= 0.0)
            {
                _contactScriptCooldown = 1.0;
                var runtime = OpenCommonwealth.Lighting.EnvironmentController.Active is { } env ? PapyrusRuntime.Find(env) : null;
                var sourceKey = _waterTypeKey();
                if (runtime is not null && !string.IsNullOrWhiteSpace(sourceKey))
                    ApplyFullContactEffects(OpenCommonwealth.Services.Interaction.PlayerIdentity.PlayerRefKey, contactSpell, (target, mag, _) =>
                        runtime.ActiveMagicEffects.DeliveredInstantScript(target, sourceKey, sourceKey, mag, ""));
            }
        }
        else if (!inWater)
        {
            _contactScriptCooldown = 0.0;
        }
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

    public void ApplyFullContactEffects(string targetKey, WaterContactSpell spell, Action<string, double, double> applyScriptEffect)
    {
        ArgumentNullException.ThrowIfNull(spell);
        ArgumentNullException.ThrowIfNull(applyScriptEffect);
        var full = spell.FullEffects;
        if (full.Count == 0) return;
        for (int i = 0; i < full.Count; i++)
        {
            var e = full[i];
            if (e.IsScriptEffect) applyScriptEffect(targetKey, e.Magnitude, e.Duration);
        }
    }

    public static bool DrinkFromWater(string? waterTypeKey, Action<double> heal, Action<double> addRads, Action<string>? onScriptEffect = null)
    {
        if (string.IsNullOrWhiteSpace(waterTypeKey) || !PlayRecordAccess.HasRecords) return false;
        if (!PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var effects = WaterContactSpell.ReadConsumeSpell(reader, waterTypeKey);
            if (effects.Count == 0) return (Found: false, Health: 0.0, Rads: 0.0, Scripts: (System.Collections.Generic.IReadOnlyList<string>)Array.Empty<string>());
            var facts = new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
                global: key => GlobalVariables.Current.Get(RecordKey.Format(key)) ?? GlobalValues.Value(reader, key),
                records: () => reader, keywords: () => EngineLiveState.Store.Keywords);
            var (health, rads, scripts) = WaterDrinkRules.SummarizeConsume(effects, facts);
            return (Found: true, Health: health, Rads: rads, Scripts: scripts);
        }, out var result, _ => { }) || !result.Found) return false;
        if (result.Health != 0.0) heal(result.Health);
        if (result.Rads != 0.0) addRads(result.Rads);
        if (onScriptEffect is not null)
            for (int i = 0; i < result.Scripts.Count; i++) onScriptEffect(result.Scripts[i]);
        return true;
    }

    public static bool DrinkFromWater(
        string? waterTypeKey,
        PlayerVitals? vitals,
        Func<ConsumableEffect, bool, bool>? startScript = null)
    {
        if (string.IsNullOrWhiteSpace(waterTypeKey) || vitals is null || !PlayRecordAccess.HasRecords) return false;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var effects = WaterContactSpell.ReadConsumeSpell(reader, waterTypeKey);
            if (effects.Count == 0) return false;
            var facts = new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
                global: key => GlobalVariables.Current.Get(RecordKey.Format(key)) ?? GlobalValues.Value(reader, key),
                records: () => reader, keywords: () => EngineLiveState.Store.Keywords);
            var (values, _) = WaterDrinkRules.ConsumeEffects(effects, facts);
            if (values.Count == 0) return false;
            VitalsEffects.Apply(vitals, waterTypeKey, values, new RecordMagicEffects(reader), startScript: startScript);
            return true;
        }, out var drank, _ => { }) && drank;
    }

    public static BreathTick TickNpcWaterContact(BreathMeter meter, float dt, double headY, double surfaceY, bool inWater, double endurance, WaterTypeInfo water, bool waterBreathing = false)
    {
        ArgumentNullException.ThrowIfNull(meter);
        bool submerged = inWater && double.IsFinite(surfaceY) && SwimRules.HeadSubmerged(headY, surfaceY, meter.Settings.SubmergedDepthMeters(WorldScale.Fo4UnitsPerMeter));
        return meter.Tick(dt, submerged, endurance, water, inWater, waterBreathing);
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
