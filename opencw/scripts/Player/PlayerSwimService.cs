using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PlayerSwimService
{
    private readonly Func<double> _endurance;
    private readonly Func<double> _eyeHeight;
    private readonly Func<Vector3> _position;
    private readonly Func<string> _waterTypeKey;
    private readonly Action<double> _damage;
    private readonly Action<double> _radiation;
    private readonly MovementReadSession<SwimSettings> _settings;
    private readonly System.Collections.Generic.Dictionary<string, WaterTypeInfo> _waterCache = new();

    public PlayerSwimService(Func<double> endurance, Func<double> eyeHeight, Func<Vector3> position, Func<string> waterTypeKey, Action<double> damage, Action<double> radiation)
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

    public WaterTypeInfo WaterType => ResolveWaterType();

    public double SubmergedDepthMeters => Settings.SubmergedDepthMeters(WorldScale.Fo4UnitsPerMeter);

    public bool HeadSubmerged(double surfaceY) =>
        SwimRules.HeadSubmerged(_position().Y + _eyeHeight(), surfaceY, SubmergedDepthMeters);

    public BreathTick Tick(float dt, double surfaceY, bool inWater)
    {
        var settings = Settings;
        Meter.UseSettings(settings);
        var water = ResolveWaterType();
        bool submerged = inWater && double.IsFinite(surfaceY) && HeadSubmerged(surfaceY);
        LastTick = Meter.Tick(dt, submerged, _endurance(), water, inWater);
        if (LastTick.DrowningDamage > 0) _damage(LastTick.DrowningDamage);
        if (LastTick.Radiation > 0) _radiation(LastTick.Radiation);
        return LastTick;
    }

    public void Reset()
    {
        Meter.Reset();
        LastTick = new BreathTick(Meter.Breath, 0, false, false);
    }

    private WaterTypeInfo ResolveWaterType()
    {
        var key = _waterTypeKey() ?? "";
        if (string.IsNullOrWhiteSpace(key)) return WaterTypeInfo.Empty;
        var cacheKey = PlayRecordAccess.RecordSessionId + "|" + key;
        if (_waterCache.TryGetValue(cacheKey, out var cached)) return cached;
        var info = WaterTypeInfo.Empty;
        if (PlayRecordAccess.HasRecords)
        {
            var read = PlayRecordAccess.TryReadRecords(
                records => SwimRecordSettings.Read(new RadicleRecordReader(records), key),
                out var value,
                ex => GD.PushWarning($"[Swim] WATR read failed: {ex.Message}"));
            if (read) info = value;
        }
        _waterCache[cacheKey] = info;
        return info;
    }

    private static SwimSettings ReadSwimOnce()
    {
        using var scope = new RecordReadScope();
        return SwimRecordSettings.ReadSwim(new RadicleRecordReader(scope.Records));
    }
}
