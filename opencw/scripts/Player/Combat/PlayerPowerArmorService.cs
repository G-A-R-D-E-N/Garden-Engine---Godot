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
    private bool _powerArmorCameraWired;
    private bool _jetpackHeld;
    private bool _jetpackPressed;

    public void Tick(float dt, MovementIntent intent)
    {
        if (_session() is not { } session) return;
        if (!_powerArmorCameraWired)
        {
            _powerArmorCameraWired = true;
            _rig.Transition = _powerArmorCamera;
            session.Entered += _ => { if (!session.Restoring) _powerArmorCamera.Begin(true); };
            session.Exited += _ => { if (!session.Restoring) _powerArmorCamera.Begin(false); };
        }
        if (!_powerArmorModelRead && PlayHost.HasRecords && (_powerArmorModelRetry -= dt) <= 0f)
        {
            _powerArmorModelRetry = 1f;
            if (PlayHost.TryReadRecords(records =>
                {
                    var reader = new RadicleRecordReader(records);
                    var model = PowerArmorDrain.Read(reader);
                    var settings = PowerArmorSettings.Read(reader);
                    var paRecords = PowerArmorRecords.Of(records);
                    session.Model = model;
                    session.Settings = settings;
                    session.Pieces = key => PlayHost.TryParseFormKey(key, out var furniture) ? paRecords.PartsOf(furniture) : null;
                }, ex =>
                {
                    if (!_powerArmorModelWarned)
                    {
                        _powerArmorModelWarned = true;
                        GD.PushWarning($"[PowerArmor] drain model read failed: {ex.Message}");
                    }
                }))
            {
                _powerArmorModelRead = true;
                _onJumped(() => session.Drain(PowerArmorDrainKind.Jump));
            }
        }
        if (_powerArmorModelRead && PlayerHealth.Current is null && (_powerArmorVitalsWait -= dt) <= 0f)
        {
            _powerArmorVitalsWait = 1f;
            PlayerHealth.EnsureFrom(PlayerCombatCoordinator.PlayerRecordValue, PlayerLevelSource.Current);
        }
        _jetpackHeld = intent.Elevate > 0f;
        _jetpackPressed = intent.WantJump;
        if (session.InArmor && session.PowerLost && session.Settings.PowerLossWalkOnly && (_locomotion.Mode is MoveMode.Sprint or MoveMode.Run))
        {
            _forceWalk();
        }
        (_powerArmorFeed ??= new PowerArmorDrainFeed(session)).Tick(dt, _locomotion.Mode == MoveMode.Sprint && PlanarSpeed() > 0.1f, _locomotion.ActionPoints);
        if (PlayerHealth.Current is { } vitals)
        {
            _powerArmorDamage ??= new PowerArmorDamageFeed(session);
            if (!ReferenceEquals(_powerArmorVitals, vitals)) { _powerArmorVitals = vitals; _powerArmorDamage.Reset(); }
            _powerArmorDamage.Tick(vitals.Health, vitals.MaxHealth);
        }
        if (_landing.Update(_player.IsOnFloor(), _player.Velocity.Y) is { } fall && session.InArmor) PowerArmorLanded(session, fall);
    }

    private float PlanarSpeed() => (float)new Vector2((float)_player.Velocity.X, (float)_player.Velocity.Z).Length();

    private void PowerArmorLanded(PowerArmorSession session, double speed)
    {
        var stomp = session.Settings.Stomp;
        if (speed < stomp.MinFallSpeed) return;
        session.Drain(PowerArmorDrainKind.ImpactLand);
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(npc.Node) || ActorCombat.Of(npc.Node) is not { } combat) continue;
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
