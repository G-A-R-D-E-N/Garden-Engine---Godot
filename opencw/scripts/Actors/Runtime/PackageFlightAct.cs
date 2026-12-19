using System.Globalization;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class PackageFlightAct
{
    public const float FallbackSpeed = 5f;

    private float _speed;

    internal void Begin(ActorIdentity actor, bool run) => _speed = SpeedOf(actor.NpcKey, run);

    internal bool Step(Node3D puppet, PackageFlight flight, Vector3 center, float delta)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        var around = ToNumerics(center);
        var next = flight.Next(ToNumerics(puppet.GlobalPosition), around, _speed * delta);
        var to = new Vector3(next.X, next.Y, next.Z);
        NpcAnimation.TurnTo(puppet, to, out _);
        puppet.GlobalPosition = to;
        return next == flight.Station(around);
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
