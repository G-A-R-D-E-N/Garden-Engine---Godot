using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Papyrus;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal sealed class PlayerPowerArmorService
{
    private readonly CharacterBody3D _player;
    private readonly CameraRig _rig;
    private readonly PlayerLocomotionState _locomotion;
    private readonly Func<PowerArmorSession?> _session;
    private readonly Action _forceWalk;
    private readonly Action<Action> _onJumped;

    public PlayerPowerArmorService(CharacterBody3D player, CameraRig rig, PlayerLocomotionState locomotion, Func<PowerArmorSession?> session, Action forceWalk, Action<Action> onJumped)
    {
        _player = player;
        _rig = rig;
        _locomotion = locomotion;
        _session = session;
        _forceWalk = forceWalk;
        _onJumped = onJumped;
    }

    private PowerArmorDrainFeed? _powerArmorFeed;
    private PowerArmorDamageFeed? _powerArmorDamage;
    private PlayerVitals? _powerArmorVitals;
    private readonly PowerArmorStrength _strength = new();
    private float _powerArmorVitalsWait;
    private PowerArmorJetpack? _jetpack;
    private PowerArmorJetpackSettings? _jetpackSettings;
    private (PowerArmorFrame Frame, string Worn)? _jetpackFitKey;
    private bool _jetpackFitted;
    private ulong _jetpackRetryAt;
    private readonly PowerArmorLanding _landing = new();
    private bool _powerArmorModelRead;
    private float _powerArmorModelRetry;
    private bool _powerArmorModelWarned;
    private string? _modeledCoreKey;
    private string? _attemptedCoreKey;
    private string? _capacityWarnedCoreKey;
    private string? _batteryDamageRateAvKey;
    private string? _backfilledBaseKey;
    private float _backfillRetry;
    private readonly PowerArmorCameraTransition _powerArmorCamera = new();
    private PowerArmorSession? _wiredSession;
    private PowerArmorFrameBodies? _frameBodies;
    private bool _jetpackHeld;
    private bool _jetpackPressed;
    private bool _bareArmsHidden;

    public void Tick(float dt, MovementIntent intent, float actionPoints)
    {
        if (!GodotObject.IsInstanceValid(_player) || _session() is not { } session) return;
        WireSession(session);
        (_frameBodies ??= new PowerArmorFrameBodies(_player)).Tick(session, dt);
        TryLoadModel(session, dt);
        EnsureVitals(dt);
        _strength.Sync(PlayerHealth.Current, session);
        _jetpackHeld = intent.Elevate > 0f;
        _jetpackPressed = intent.WantJump;
        EnforcePowerLossWalk(session);
        (_powerArmorFeed ??= new PowerArmorDrainFeed(session)).Tick(dt, _locomotion.Mode is MoveMode.Run or MoveMode.Sprint && PlanarSpeed() > 0f, actionPoints);
        FeedDamage(session);
        SyncBareArmsVisibility(session);
        if (_landing.Update(_player.IsOnFloor(), _player.Velocity.Y) is { } fall && session.InArmor) PowerArmorLanded(session, fall);
    }

    private void WireSession(PowerArmorSession session)
    {
        if (ReferenceEquals(_wiredSession, session)) return;
        if (_wiredSession is not null)
        {
            _wiredSession.Entered -= OnSessionEntered;
            _wiredSession.Exited -= OnSessionExited;
        }
        _wiredSession = session;
        if (GodotObject.IsInstanceValid(_rig)) _rig.Transition = _powerArmorCamera;
        session.Entered += OnSessionEntered;
        session.Exited += OnSessionExited;
    }

    private void TryLoadModel(PowerArmorSession session, float dt)
    {
        var occupiedCore = session.Occupied?.CoreKey;
        BackfillOccupiedFacts(session, dt);
        if (!ModelStale(session, occupiedCore) || !PlayRecordAccess.HasRecords) return;
        var coreChanged = !string.Equals(_attemptedCoreKey, occupiedCore, StringComparison.Ordinal);
        if (!coreChanged && (_powerArmorModelRetry -= dt) > 0f) return;
        _powerArmorModelRetry = 1f;
        _attemptedCoreKey = occupiedCore;
        if (!PlayRecordAccess.TryReadRecords(records => ApplyModel(session, records, occupiedCore), WarnModelFailure)) return;
        if (_powerArmorModelRead) return;
        _powerArmorModelRead = true;
        _onJumped(() => session.Drain(PowerArmorDrainKind.Jump));
    }

    private bool ModelStale(PowerArmorSession session, string? occupiedCore) =>
        !_powerArmorModelRead || session.Model is null || !string.Equals(_modeledCoreKey, occupiedCore, StringComparison.Ordinal);

    private void BackfillOccupiedFacts(PowerArmorSession session, float dt)
    {
        if (session.Occupied is null) { _backfilledBaseKey = null; _backfillRetry = 0f; return; }
        if (session.Occupied is not { PieceFacts: null } occupied || string.IsNullOrEmpty(occupied.BaseKey) || !PlayRecordAccess.HasRecords) return;
        if (string.Equals(_backfilledBaseKey, occupied.BaseKey, StringComparison.Ordinal)) return;
        if ((_backfillRetry -= dt) > 0f) return;
        _backfillRetry = 1f;
        if (!PlayRecordAccess.TryParseFormKey(occupied.BaseKey, out var frameFurniture)) { _backfilledBaseKey = occupied.BaseKey; return; }
        if (PlayRecordAccess.TryReadRecords(records => occupied.PieceFacts = new PowerArmorFrameRecords(records).PieceFactsOf(frameFurniture), WarnModelFailure))
            _backfilledBaseKey = occupied.BaseKey;
    }

    private void ApplyModel(PowerArmorSession session, RecordSource records, string? occupiedCore)
    {
        var reader = new RadicleRecordReader(records);
        var coreRecords = new PowerArmorCoreRecords(records);
        var frameRecords = new PowerArmorFrameRecords(records);
        double? coreCapacity = null;
        var capacityUnread = false;
        if (occupiedCore is { } coreText && PlayRecordAccess.TryParseFormKey(coreText, out var coreKey))
        {
            try { coreCapacity = coreRecords.CoreCapacity(coreKey); }
            catch (Exception ex)
            {
                capacityUnread = true;
                if (!string.Equals(_capacityWarnedCoreKey, occupiedCore, StringComparison.Ordinal))
                {
                    _capacityWarnedCoreKey = occupiedCore;
                    GD.PushWarning($"[PowerArmor] core capacity read failed: {ex.Message}");
                }
            }
        }
        if (capacityUnread) return;
        _capacityWarnedCoreKey = null;
        session.Model = PowerArmorDrain.Read(reader, coreCapacity);
        _batteryDamageRateAvKey = PowerArmorDrain.BatteryDamageRateKey(reader);
        session.BatteryDamageRate = ResolveBatteryDamageRate;
        session.Settings = PowerArmorSettings.Read(reader);
        session.HudSettings = PowerArmorHudSettings.Read(reader);
        session.Pieces = key => PartsOfKey(frameRecords, key);
        session.PieceFacts = key => PieceFactsOfKey(frameRecords, key);
        if (session.Occupied is { } occupied && occupied.PieceFacts is null && !string.IsNullOrEmpty(occupied.BaseKey)
            && PlayRecordAccess.TryParseFormKey(occupied.BaseKey, out var frameFurniture))
            occupied.PieceFacts = frameRecords.PieceFactsOf(frameFurniture);
        _modeledCoreKey = occupiedCore;
    }

    private double? ResolveBatteryDamageRate()
    {
        double? rate = null;
        if (!string.IsNullOrEmpty(_batteryDamageRateAvKey) && GodotObject.IsInstanceValid(_player))
        {
            var actors = ScriptRuntimeAccess.Of(_player)?.Session?.Services?.ActorState;
            if (actors is not null && actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, _batteryDamageRateAvKey, out var entry) && double.IsFinite(entry.CurrentValue))
                rate = Math.Max(0, entry.CurrentValue);
        }
        if (WeaponHitEffectsHost.Perks is { } perks)
        {
            var baseRate = rate ?? 1.0;
            var perked = perks.PowerArmorBatteryDamageRate("Player", baseRate);
            var durationMult = perks.FusionCoreDuration("Player", 1.0);
            if (double.IsFinite(durationMult) && durationMult > 0.0) perked /= durationMult;
            if (perked != baseRate || rate is not null) rate = Math.Max(0.0, perked);
        }
        return rate;
    }

    private static IReadOnlyList<PowerArmorPartId>? PartsOfKey(PowerArmorFrameRecords records, string furnitureKey) =>
        PlayRecordAccess.TryParseFormKey(furnitureKey, out var furniture) ? records.PartsOf(furniture) : null;

    private static IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFactsOfKey(PowerArmorFrameRecords records, string furnitureKey) =>
        PlayRecordAccess.TryParseFormKey(furnitureKey, out var furniture) ? records.PieceFactsOf(furniture) : null;

    private void WarnModelFailure(Exception ex)
    {
        if (_powerArmorModelWarned) return;
        _powerArmorModelWarned = true;
        GD.PushWarning($"[PowerArmor] drain model read failed: {ex.Message}");
    }

    private void EnsureVitals(float dt)
    {
        if (!_powerArmorModelRead || PlayerHealth.Current is not null || (_powerArmorVitalsWait -= dt) > 0f) return;
        _powerArmorVitalsWait = 1f;
        PlayerWeaponRecords.EnsurePlayerHealth();
    }

    private void EnforcePowerLossWalk(PowerArmorSession session)
    {
        if (session.InArmor && session.PowerLost && session.Settings.PowerLossWalkOnly && _locomotion.Mode is MoveMode.Sprint or MoveMode.Run)
            _forceWalk();
    }

    public void ExcludeLocatedHit(double healthLost) => _powerArmorDamage?.Exclude(healthLost);

    private void FeedDamage(PowerArmorSession session)
    {
        if (PlayerHealth.Current is not { } vitals) return;
        session.HealthFraction = _ => vitals.MaxHealth > 0 ? Math.Clamp(vitals.Health / vitals.MaxHealth, 0, 1) : null;
        session.ActionPointsFraction = _ => vitals.MaxActionPoints > 0 ? Math.Clamp(vitals.ActionPoints / vitals.MaxActionPoints, 0, 1) : null;
        session.RadiationFraction = _ => session.HudSettings.RadMax > 0 ? Math.Clamp(vitals.Rads / session.HudSettings.RadMax, 0, 1) : null;
        _powerArmorDamage ??= new PowerArmorDamageFeed(session);
        if (!ReferenceEquals(_powerArmorVitals, vitals)) { _powerArmorVitals = vitals; _powerArmorDamage.Reset(); }
        _powerArmorDamage.Tick(vitals.Health, vitals.MaxHealth);
    }

    private void OnSessionEntered(PowerArmorFrame frame)
    {
        if (frame.RefKey is { Length: > 0 } frameKey && NetSessionController.Active is { IsNetworked: true } net)
        {
            var localId = net.Client is { LocalPlayerId.IsValid: true } c ? c.LocalPlayerId : PlayerId.Primary;
            net.InteractionLocks.TryAcquire(frameKey, WorldInteractionLockKind.PowerArmorFrame, localId, Time.GetTicksMsec() / 1000.0, out _);
        }
        _frameBodies?.Refresh();
        if (PowerArmorEntryChoreography.ConsumeSkipCameraTransition(_player)) return;
        if (_wiredSession is { Restoring: false }) _powerArmorCamera.Begin(true);
    }

    private void SyncBareArmsVisibility(PowerArmorSession session)
    {
        if (!GodotObject.IsInstanceValid(_rig?.Camera) || PowerArmorEntryChoreography.IsRunning(_player)) return;
        if (_rig.Camera.GetNodeOrNull<Node3D>("Arms") is not { } arms || !GodotObject.IsInstanceValid(arms)) return;
        bool hide = session.InArmor && _player is PlayerController { IsWeaponDrawn: false };
        if (hide)
        {
            if (arms.Visible) arms.Visible = false;
            _bareArmsHidden = true;
        }
        else if (_bareArmsHidden)
        {
            _bareArmsHidden = false;
            RestoreArmsForCurrentView(arms);
        }
    }

    private void RestoreArmsForCurrentView(Node3D arms)
    {
        bool firstPerson = _rig.Mode is CameraMode.FirstPerson or CameraMode.IronSights;
        bool swimming = _player is PlayerController { IsSwimming: true };
        bool drawn = _player is PlayerController { IsWeaponDrawn: true };
        arms.Visible = firstPerson && !swimming && drawn && PlayerControlLock.Current.ShowFirstPersonGeometry;
    }

    private void OnSessionExited(PowerArmorFrame frame)
    {
        if (frame.RefKey is { Length: > 0 } frameKey && NetSessionController.Active is { IsNetworked: true } net)
        {
            var localId = net.Client is { LocalPlayerId.IsValid: true } c ? c.LocalPlayerId : PlayerId.Primary;
            net.InteractionLocks.Release(frameKey, localId);
        }
        if (_bareArmsHidden && GodotObject.IsInstanceValid(_rig?.Camera)
            && _rig.Camera.GetNodeOrNull<Node3D>("Arms") is { } arms && GodotObject.IsInstanceValid(arms))
        {
            _bareArmsHidden = false;
            RestoreArmsForCurrentView(arms);
        }
        if (_wiredSession is not { Restoring: false }) return;
        if (!PowerArmorExitChoreography.ConsumeSkipCameraTransition(_player))
            _powerArmorCamera.Begin(false);
        _frameBodies?.Place(frame);
    }

    private float PlanarSpeed() => (float)new Vector2((float)_player.Velocity.X, (float)_player.Velocity.Z).Length();

    private void PowerArmorLanded(PowerArmorSession session, double speed)
    {
        if (!GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree()) return;
        var stomp = session.Settings.Stomp;
        if (speed < stomp.MinFallSpeed) return;
        session.Drain(PowerArmorDrainKind.ImpactLand);
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(npc.Node) || !npc.Node.IsInsideTree() || ActorCombat.Of(npc.Node) is not { } combat) continue;
            var hostile = ActorRegistry.Player is { } me && ActorRelations.Source.Between(me, npc) == ActorRelation.Enemy && !CompanionFollower.Controls(npc.Node);
            var damage = PowerArmorStomp.Damage(stomp, speed, npc.Node.GlobalPosition.DistanceTo(_player.GlobalPosition), hostile);
            if (damage > 0) combat.Damage((float)damage, ActorRegistry.Player);
        }
    }

    public float? JetpackThrust(bool onFloor, float dt)
    {
        var (held, pressed) = (_jetpackHeld, _jetpackPressed);
        _jetpackHeld = _jetpackPressed = false;
        if (_session() is not { Occupied: { } frame, PowerLost: false } session)
        {
            _jetpack = null;
            return null;
        }
        if (_jetpack is null || !ReferenceEquals(_jetpackSettings, session.Settings.Jetpack))
            _jetpack = new PowerArmorJetpack(_jetpackSettings = session.Settings.Jetpack);
        var maxAp = _locomotion.MaxActionPoints > 0f ? _locomotion.MaxActionPoints : (PlayerHealth.Current?.MaxActionPoints is > 0 ? PlayerHealth.Current.MaxActionPoints : 100.0);
        var thrust = _jetpack.Tick(dt, held && JetpackFitted(frame), pressed, onFloor, _locomotion.ActionPoints, maxAp, out var spent);
        _locomotion.SpendActionPoints((float)spent);
        return thrust is { } units ? (float)(units / WorldScale.UnitsPerMeter) : null;
    }

    private bool JetpackFitted(PowerArmorFrame frame)
    {
        var key = (frame, string.Join(",", frame.Parts.Where(part => !part.IsBroken).Select(part => $"{part.Id}:{frame.PieceOf(part.Id)}")));
        if (_jetpackFitKey == key) return _jetpackFitted;
        if (Time.GetTicksMsec() < _jetpackRetryAt) return false;
        var fitted = false;
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = WarnModelFailure };
            var complete = true;
            fitted = PlayerDamageResistanceService.ActivePieceKeys(reader, records, frame, ex => { complete = false; WarnModelFailure(ex); })
                .Any(piece => PowerArmorJetpackFit.Fitted(reader, piece));
            if (complete && reader.FailureCount == 0) (_jetpackFitKey, _jetpackFitted) = (key, fitted);
        }, WarnModelFailure);
        if (_jetpackFitKey != key) _jetpackRetryAt = Time.GetTicksMsec() + 1000;
        return fitted;
    }
}
