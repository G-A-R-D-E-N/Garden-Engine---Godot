using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Papyrus;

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
    private float _powerArmorVitalsWait;
    private PowerArmorJetpack? _jetpack;
    private PowerArmorJetpackSettings? _jetpackSettings;
    private readonly PowerArmorLanding _landing = new();
    private bool _powerArmorModelRead;
    private float _powerArmorModelRetry;
    private bool _powerArmorModelWarned;
    private readonly PowerArmorCameraTransition _powerArmorCamera = new();
    private PowerArmorSession? _wiredSession;
    private bool _jetpackHeld;
    private bool _jetpackPressed;

    public void Tick(float dt, MovementIntent intent, float actionPoints)
    {
        if (!GodotObject.IsInstanceValid(_player) || _session() is not { } session) return;
        BindSession(session);
        EnsureDrainModelLoaded(session, dt);
        _jetpackHeld = intent.Elevate > 0f;
        _jetpackPressed = intent.WantJump;
        if (session.InArmor && session.PowerLost && session.Settings.PowerLossWalkOnly && (_locomotion.Mode is MoveMode.Sprint or MoveMode.Run))
            _forceWalk();
        const float minSprintPlanarSpeed = 0.1f;
        bool sprinting = _locomotion.Mode == MoveMode.Sprint && PlanarSpeed() > minSprintPlanarSpeed;
        var feed = _powerArmorFeed ??= new PowerArmorDrainFeed(session);
        feed.Tick(dt, sprinting, actionPoints);
        SyncVitals(session);
        if (_landing.Update(_player.IsOnFloor(), _player.Velocity.Y) is { } fall && session.InArmor) PowerArmorLanded(session, fall);
    }

    private void BindSession(PowerArmorSession session)
    {
        if (ReferenceEquals(_wiredSession, session)) return;
        if (_wiredSession is not null)
        {
            _wiredSession.Entered -= OnSessionEntered;
            _wiredSession.Exited -= OnSessionExited;
        }
        _wiredSession = session;
        if (GodotObject.IsInstanceValid(_rig))
            _rig.Transition = _powerArmorCamera;
        session.Entered += OnSessionEntered;
        session.Exited += OnSessionExited;
    }

    private void EnsureDrainModelLoaded(PowerArmorSession session, float dt)
    {
        if (!_powerArmorModelRead && PlayRecordAccess.HasRecords && (_powerArmorModelRetry -= dt) <= 0f)
        {
            _powerArmorModelRetry = 1f;
            if (PlayRecordAccess.TryReadRecords(records => ReadDrainModel(records, session), WarnDrainModelFailed))
            {
                _powerArmorModelRead = true;
                _onJumped(() => session.Drain(PowerArmorDrainKind.Jump));
            }
        }
        if (_powerArmorModelRead && PlayerHealth.Current is null && (_powerArmorVitalsWait -= dt) <= 0f)
        {
            _powerArmorVitalsWait = 1f;
            PlayerWeaponRecords.EnsurePlayerHealth();
        }
    }

    private static void ReadDrainModel(RecordSource records, PowerArmorSession session)
    {
        var reader = new RadicleRecordReader(records);
        session.Model = PowerArmorDrain.Read(reader);
        session.Settings = PowerArmorSettings.Read(reader);
        session.HudSettings = PowerArmorHudSettings.Read(reader);
        var paRecords = PowerArmorRecords.Of(records);
        session.Pieces = key => PlayRecordAccess.TryParseFormKey(key, out var furniture) ? paRecords.PartsOf(furniture) : null;
    }

    private void WarnDrainModelFailed(Exception ex)
    {
        if (_powerArmorModelWarned) return;
        _powerArmorModelWarned = true;
        GD.PushWarning($"[PowerArmor] drain model read failed: {ex.Message}");
    }

    private void SyncVitals(PowerArmorSession session)
    {
        if (PlayerHealth.Current is not { } vitals) return;
        session.HealthFraction = _ => vitals.MaxHealth > 0 ? vitals.Health / vitals.MaxHealth : (double?)null;
        session.ActionPointsFraction = _ => vitals.MaxActionPoints > 0 ? vitals.ActionPoints / vitals.MaxActionPoints : (double?)null;
        session.RadiationFraction = _ => session.HudSettings.RadMax > 0 ? vitals.Rads / session.HudSettings.RadMax : 0;
        _powerArmorDamage ??= new PowerArmorDamageFeed(session);
        if (!ReferenceEquals(_powerArmorVitals, vitals)) { _powerArmorVitals = vitals; _powerArmorDamage.Reset(); }
        _powerArmorDamage.Tick(vitals.Health, vitals.MaxHealth);
    }

    private void OnSessionEntered(PowerArmorFrame _)
    {
        if (_wiredSession is { Restoring: false }) _powerArmorCamera.Begin(true);
    }

    private void OnSessionExited(PowerArmorFrame _)
    {
        if (_wiredSession is { Restoring: false }) _powerArmorCamera.Begin(false);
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
        if (_session() is not { InArmor: true, PowerLost: false } session) return null;
        if (_jetpack is null || !ReferenceEquals(_jetpackSettings, session.Settings.Jetpack))
            _jetpack = new PowerArmorJetpack(_jetpackSettings = session.Settings.Jetpack);
        return _jetpack.Tick(dt, held, pressed, onFloor) is { } units ? (float)(units / WorldScale.UnitsPerMeter) : null;
    }
}
