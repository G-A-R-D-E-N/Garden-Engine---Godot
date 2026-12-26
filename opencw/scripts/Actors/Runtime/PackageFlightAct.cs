using System;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class PackageFlightAct
{
    public const float FallbackSpeed = 5f;

    private float _speed;
    private float _currentRoll;
    private int _waypointIndex;
    private string? _actorRefKey;
    private Node3D? _puppet;
    private bool _appliedOrientation;
    private ActorFlightPhase _phase = ActorFlightPhase.Grounded;

    public ActorFlightPhase Phase => _phase;
    public int WaypointIndex => _waypointIndex;
    public float CurrentRollRadians => _currentRoll;
    public Func<Vector3, float?>? GroundHeightSampler { get; set; }

    internal void Begin(ActorIdentity actor, bool run)
    {
        _actorRefKey = actor.RefKey;
        _speed = SpeedOf(actor.NpcKey, run);
        _currentRoll = 0f;
        _waypointIndex = 0;
        _phase = ActorFlightPhase.TakingOff;
        ActorMountState.Current.SetFlightPhase(actor.RefKey, _phase);
    }

    internal void End(Node3D? puppet = null)
    {
        var target = puppet ?? _puppet;
        if (_appliedOrientation && target is not null && GodotObject.IsInstanceValid(target) && target.IsInsideTree())
            VertibirdFlightController.ApplyOrientation(target, (float)target.GlobalRotation.Y, 0f, 0f);
        _appliedOrientation = false;
        _puppet = null;
        _currentRoll = 0f;
        _waypointIndex = 0;
        _phase = ActorFlightPhase.Grounded;
        if (_actorRefKey is { Length: > 0 } key)
            ActorMountState.Current.SetFlightPhase(key, _phase);
    }

    internal bool Step(Node3D puppet, PackageFlight flight, Vector3 center, float delta)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        _puppet = puppet;
        if (_actorRefKey is { Length: > 0 } refKey && !ActorMountState.Current.AllowsFlying(refKey))
        {
            if (_appliedOrientation)
            {
                VertibirdFlightController.ApplyOrientation(puppet, (float)puppet.GlobalRotation.Y, 0f, 0f);
                _appliedOrientation = false;
            }
            _phase = ActorFlightPhase.Grounded;
            ActorMountState.Current.SetFlightPhase(refKey, _phase);
            return false;
        }
        var around = ToNumerics(center);
        var from = ToNumerics(puppet.GlobalPosition);
        var ground = GroundHeightSampler?.Invoke(puppet.GlobalPosition)
            ?? (flight.ClearanceMeters > 0f || flight.EffectiveMode is PackageFlightMode.Land or PackageFlightMode.TakeOff or PackageFlightMode.Travel
                ? VertibirdFlightController.SampleGroundHeight(puppet, puppet.GlobalPosition)
                : null);
        float yaw = (float)puppet.GlobalRotation.Y;
        var step = flight.StepFlight(from, around, _speed * delta, delta, yaw, _currentRoll, ground, _waypointIndex);
        _waypointIndex = step.WaypointIndex;
        _currentRoll = step.RollRadians;
        _phase = step.Phase;
        puppet.GlobalPosition = new Vector3(step.Position.X, step.Position.Y, step.Position.Z);
        VertibirdFlightController.ApplyOrientation(puppet, step.YawRadians, step.PitchRadians, step.RollRadians);
        _appliedOrientation = true;
        if (_actorRefKey is { Length: > 0 } key)
        {
            ActorMountState.Current.SetFlightPhase(key, step.Phase);
            VertibirdFlightController.CarryMountedRiders(puppet, key);
        }
        return step.ReachedGoal;
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    public static bool TryParseSpeedMetersPerSecond(string? text, out float metersPerSecond)
    {
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var units) && float.IsFinite(units) && units > 0f)
        {
            metersPerSecond = units / WorldScale.Fo4UnitsPerMeter;
            return true;
        }
        metersPerSecond = FallbackSpeed;
        return false;
    }

    public static float ParseSpeedMetersPerSecond(string? text) =>
        TryParseSpeedMetersPerSecond(text, out var metersPerSecond) ? metersPerSecond : FallbackSpeed;

    private static float SpeedOf(string npcKey, bool run)
    {
        string? text = null;
        if (GameLoader.TryParseKey(npcKey, out var npc))
            PlayRecordAccess.TryReadRecords(records =>
            {
                if (records.Winner(npc) is { } actor && records.Link(actor, "NPC_\\Race") is { } race
                    && records.Link(race, "RACE\\BaseMovementDefaultsFly") is { } movement)
                    text = records.GetField(movement, run ? MovementTypeSpeeds.ForwardRun : MovementTypeSpeeds.ForwardWalk);
            }, ex => GD.PushWarning($"[Package] flight speed unavailable for {npcKey}: {ex.Message}"));
        if (TryParseSpeedMetersPerSecond(text, out var speed))
            return speed;
        GD.PushWarning($"[Package] no flight speed for {npcKey}; flying at {FallbackSpeed.ToString(CultureInfo.InvariantCulture)} m/s.");
        return FallbackSpeed;
    }
}
