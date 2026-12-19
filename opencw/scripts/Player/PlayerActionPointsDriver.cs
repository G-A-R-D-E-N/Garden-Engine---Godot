using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Player;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PlayerActionPointsDriver
{
    private readonly MovementReadSession<PlayerActionPointsSettings> _session =
        new(PlayerActionPointsSettings.Unavailable, ReadThroughSession, line => GD.Print($"[PlayerActionPoints] {line}"));

    private PlayerActionPointsSettings _settings = PlayerActionPointsSettings.Unavailable;
    private float _maxActionPoints = PlayerActionPointsSettings.Unavailable.MaxActionPoints;
    private float _cachedAgility;
    private float _cachedEndurance;
    private PlayerActionPointsSettings? _source;
    private PlayerActionPointsSettings _scaled = PlayerActionPointsSettings.Unavailable;
    private float _scaledEndurance;
    private float? _appliedAgility;
    private float _appliedApBuff;
    private PlayerActionPointsSettings? _appliedSettings;
    private float _agilityRetryWait;
    private PlayerVitals? _lastVitals;
    private double? _lastVitalsAp;

    public float MaxActionPoints => _maxActionPoints;
    public float SprintCost => _settings.SprintDrainPerSecond;
    public float ActionPointRecovery => _settings.RestorePerSecond;
    public float ActionPointRecoveryDelay => _settings.RestoreDelaySeconds;

    public void Refresh(PlayerLocomotionState locomotion, float dt = 0f, bool force = false)
    {
        var settings = _session.Current(
            PlayRecordAccess.HasRecords,
            PlayRecordAccess.RecordSessionId,
            PlayRecordAccess.IsRecordLockHeld);
        _settings = settings;
        locomotion.MaxActionPoints = _maxActionPoints;
        PlayerPerkAbilities.Refresh();
        if (dt > 0f) PlayerWornEffects.Sync();
        RefreshAgilityMax(locomotion, dt, force);
        if (!ReferenceEquals(settings, _source) || _scaledEndurance != _cachedEndurance)
        {
            _source = settings;
            _scaledEndurance = _cachedEndurance;
            _scaled = settings.ForEndurance(_cachedEndurance);
        }
        _settings = _scaled;
        locomotion.ActionPointSettings = _scaled;
        SyncConsumableActionPoints(locomotion);
    }

    private void RefreshAgilityMax(PlayerLocomotionState locomotion, float dt, bool force)
    {
        var settingsChanged = !Equals(_appliedSettings, _settings);
        var rawApBuff = PlayerHealth.Current?.Buff(TrackedActorValue.ActionPoints) ?? 0.0;
        var apBuff = double.IsFinite(rawApBuff) ? (float)rawApBuff : 0f;
        var buffChanged = apBuff != _appliedApBuff;
        if (!force && !settingsChanged && !buffChanged && _agilityRetryWait > 0f)
        {
            _agilityRetryWait = Mathf.Max(0f, _agilityRetryWait - dt);
            return;
        }
        _agilityRetryWait = 1f;
        if (PlayerWeaponRecords.PlayerStatValue("Endurance") is { } end && double.IsFinite(end) && end >= 0)
            _cachedEndurance = (float)end;
        var agility = PlayerWeaponRecords.PlayerStatValue(ActorValues.Agility) is { } value && float.IsFinite((float)value) && value > 0f
            ? (float)value
            : _cachedAgility;
        if (float.IsFinite(agility) && agility > 0f) _cachedAgility = agility;
        else agility = _cachedAgility;
        var targetMax = Mathf.Max(0f, _settings.MaxFor(agility) + apBuff);
        if (!force && !settingsChanged && !buffChanged && _appliedAgility is { } applied && agility == applied && _maxActionPoints == targetMax) return;
        _appliedAgility = agility;
        _appliedApBuff = apBuff;
        _appliedSettings = _settings;
        _maxActionPoints = targetMax;
        locomotion.MaxActionPoints = targetMax;
    }

    private void SyncConsumableActionPoints(PlayerLocomotionState locomotion)
    {
        if (PlayerHealth.Current is not { } vitals)
        {
            _lastVitals = null;
            _lastVitalsAp = null;
            return;
        }
        if (!ReferenceEquals(vitals, _lastVitals))
        {
            _lastVitals = vitals;
            _lastVitalsAp = vitals.ActionPoints;
        }
        else if (_lastVitalsAp is { } prev && vitals.ActionPoints > prev)
        {
            var restored = (float)(vitals.ActionPoints - prev);
            if (float.IsFinite(restored) && restored > 0f)
                locomotion.ActionPoints = Mathf.Clamp(locomotion.ActionPoints + restored, 0f, locomotion.MaxActionPoints);
        }
        var diff = locomotion.ActionPoints - vitals.ActionPoints;
        if (double.IsFinite(diff) && Math.Abs(diff) > 0.001)
            vitals.AddActionPoints(diff);
        _lastVitalsAp = vitals.ActionPoints;
    }

    private static PlayerActionPointsSettings ReadThroughSession()
    {
        if (UI.Bootstrap.SanctuaryStartupPreload.TryTakeActionPoints(PlayRecordAccess.RecordSessionId, out var preloaded) && preloaded is not null)
            return preloaded;
        using var scope = new RecordReadScope();
        return PlayerActionPointsSettings.Read(new RadicleRecordReader(scope.Records), line => GD.Print($"[PlayerActionPoints] {line}"))
            ?? throw new InvalidOperationException("GMST action point settings are missing or unreadable.");
    }
}
