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
        var effectiveSettings = _scaled;
        if (_scaled.SprintDrainPerSecond > 0f)
        {
            var perkSprint = PlayerPerkEntry.Apply(OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ModSprintActionPoints, _scaled.SprintDrainPerSecond);
            if (double.IsFinite(perkSprint) && perkSprint >= 0.0)
                effectiveSettings = new PlayerActionPointsSettings(
                    _scaled.BaseActionPoints,
                    _scaled.ActionPointsPerAgility,
                    (float)perkSprint,
                    _scaled.RestorePerSecond,
                    _scaled.RestoreDelaySeconds,
                    _scaled.MaxActionPoints,
                    _scaled.FromRecords)
                {
                    SprintEnduranceBase = _scaled.SprintEnduranceBase,
                    SprintEnduranceMult = _scaled.SprintEnduranceMult,
                };
        }
        _settings = effectiveSettings;
        locomotion.ActionPointSettings = effectiveSettings;
        if (PlayerHealth.Current is { } vitals)
        {
            _maxActionPoints = (float)vitals.EffectiveMaxActionPoints;
            locomotion.MaxActionPoints = _maxActionPoints;
        }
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
        var baseMax = _settings.MaxFor(agility);
        var targetMax = Mathf.Max(0f, baseMax + apBuff);
        if (!force && !settingsChanged && !buffChanged && _appliedAgility is { } applied && agility == applied && _maxActionPoints == targetMax) return;
        _appliedAgility = agility;
        _appliedApBuff = apBuff;
        _appliedSettings = _settings;
        if (PlayerHealth.Current is { } vitals)
        {
            if (baseMax > 0f && float.IsFinite(baseMax))
                vitals.Rebase(null, baseMax);
            _maxActionPoints = (float)vitals.EffectiveMaxActionPoints;
        }
        else
        {
            _maxActionPoints = targetMax;
        }
        locomotion.MaxActionPoints = _maxActionPoints;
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
