using System;
using System.Collections.Generic;
using System.Numerics;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

public enum PackageFlightMode
{
    Hover = 0,
    Orbit = 1,
    Travel = 2,
    TakeOff = 3,
    Land = 4,
}

public readonly record struct FlightStepResult(
    Vector3 Position,
    float YawRadians,
    float PitchRadians,
    float RollRadians,
    ActorFlightPhase Phase,
    bool ReachedGoal,
    int WaypointIndex);

public sealed record PackageFlight(
    float HeightMeters = 0f,
    float RingMeters = 0f,
    int Turn = 1,
    PackageFlightMode Mode = PackageFlightMode.Hover,
    float ClearanceMeters = 0f,
    float BankGain = 0.65f,
    float MaxBankRadians = 0.55f,
    IReadOnlyList<Vector3>? Waypoints = null,
    float WaypointReachMeters = 2.5f)
{
    public PackageFlightMode EffectiveMode =>
        Mode != PackageFlightMode.Hover ? Mode
        : RingMeters > 0f ? PackageFlightMode.Orbit
        : PackageFlightMode.Hover;

    public Vector3 Station(Vector3 center) => center + new Vector3(0f, HeightMeters, 0f);

    /* Constraint: one call must never move further than reach. */
    public Vector3 Next(Vector3 from, Vector3 center, float reach)
    {
        if (!float.IsFinite(reach) || reach <= 0f) return from;
        var goal = Station(center);
        if (RingMeters > 0f)
        {
            var angle = MathF.Atan2(from.Z - goal.Z, from.X - goal.X) + Turn * reach / RingMeters;
            goal += new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * RingMeters;
        }
        var offset = goal - from;
        var length = offset.Length();
        if (!float.IsFinite(length) || length <= 0f) return from;
        return length <= reach ? goal : from + offset * (reach / length);
    }

    public FlightStepResult StepFlight(
        Vector3 from,
        Vector3 center,
        float reach,
        float deltaSeconds,
        float currentYawRadians,
        float currentRollRadians,
        float? groundHeight = null,
        int waypointIndex = 0)
    {
        float dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        float safeYaw = float.IsFinite(currentYawRadians) ? currentYawRadians : 0f;
        float safeRoll = float.IsFinite(currentRollRadians) ? currentRollRadians : 0f;
        var mode = EffectiveMode;
        if (!float.IsFinite(reach) || reach <= 0f)
        {
            var idlePhase = mode == PackageFlightMode.Land ? ActorFlightPhase.Grounded : ActorFlightPhase.Hovering;
            return new FlightStepResult(from, safeYaw, 0f, safeRoll, idlePhase, false, waypointIndex);
        }

        float minFloorY = groundHeight is { } g && float.IsFinite(g) ? g + MathF.Max(ClearanceMeters, 0f) : float.NegativeInfinity;
        Vector3 goal;
        int nextWaypoint = waypointIndex;
        ActorFlightPhase phase;
        bool reached = false;

        if (mode == PackageFlightMode.TakeOff)
        {
            float targetY = MathF.Max(from.Y, MathF.Max(center.Y + MathF.Max(HeightMeters, 1f), minFloorY));
            goal = new Vector3(from.X, targetY, from.Z);
            phase = ActorFlightPhase.TakingOff;
        }
        else if (mode == PackageFlightMode.Land)
        {
            float touchY = groundHeight is { } ground && float.IsFinite(ground) ? ground : center.Y;
            goal = new Vector3(center.X, touchY, center.Z);
            phase = ActorFlightPhase.Landing;
        }
        else if (mode == PackageFlightMode.Travel && Waypoints is { Count: > 0 } waypoints)
        {
            int idx = Math.Clamp(waypointIndex, 0, waypoints.Count - 1);
            goal = waypoints[idx];
            if (goal.Y < minFloorY) goal.Y = minFloorY;
            float wpReach = MathF.Max(WaypointReachMeters, 0.25f);
            float wpDx = from.X - goal.X;
            float wpDz = from.Z - goal.Z;
            bool nearWaypoint = (wpDx * wpDx + wpDz * wpDz <= wpReach * wpReach)
                || Vector3.Distance(from, goal) <= wpReach;
            if (nearWaypoint && idx < waypoints.Count - 1)
            {
                nextWaypoint = idx + 1;
                goal = waypoints[nextWaypoint];
                if (goal.Y < minFloorY) goal.Y = minFloorY;
            }
            phase = ActorFlightPhase.Cruising;
        }
        else if (mode == PackageFlightMode.Orbit && RingMeters > 0f)
        {
            goal = Station(center);
            var angle = MathF.Atan2(from.Z - goal.Z, from.X - goal.X) + Turn * reach / RingMeters;
            goal += new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * RingMeters;
            if (goal.Y < minFloorY) goal.Y = minFloorY;
            phase = ActorFlightPhase.Cruising;
        }
        else
        {
            goal = Station(center);
            if (goal.Y < minFloorY) goal.Y = minFloorY;
            phase = mode == PackageFlightMode.Travel ? ActorFlightPhase.Cruising : ActorFlightPhase.Hovering;
        }

        var offset = goal - from;
        float dist = offset.Length();
        Vector3 nextPos;
        if (!float.IsFinite(dist) || dist <= 1e-4f || dist <= reach)
        {
            nextPos = goal;
            bool finalWaypoint = mode != PackageFlightMode.Travel || Waypoints is not { Count: > 0 } wps || nextWaypoint >= wps.Count - 1;
            reached = finalWaypoint && mode != PackageFlightMode.Orbit;
            if (mode == PackageFlightMode.Land && reached) phase = ActorFlightPhase.Grounded;
            else if (mode == PackageFlightMode.TakeOff && reached) phase = ActorFlightPhase.Hovering;
            else if (mode == PackageFlightMode.Hover && reached) phase = ActorFlightPhase.Hovering;
        }
        else
        {
            nextPos = from + offset * (reach / dist);
            if (mode != PackageFlightMode.Land && nextPos.Y < minFloorY)
            {
                float clampedY = MathF.Min(MathF.Max(nextPos.Y, minFloorY), from.Y + reach);
                float dy = clampedY - from.Y;
                float horizBudget = MathF.Sqrt(MathF.Max(0f, reach * reach - dy * dy));
                float horizOffsetSq = offset.X * offset.X + offset.Z * offset.Z;
                if (horizOffsetSq > 1e-8f && horizBudget > 0f)
                {
                    float scale = horizBudget / MathF.Sqrt(horizOffsetSq);
                    nextPos = new Vector3(from.X + offset.X * scale, clampedY, from.Z + offset.Z * scale);
                }
                else
                {
                    nextPos = new Vector3(from.X, clampedY, from.Z);
                }
            }
        }

        var moved = nextPos - from;
        float horizSq = moved.X * moved.X + moved.Z * moved.Z;
        float nextYaw = horizSq > 1e-6f ? MathF.Atan2(-moved.X, -moved.Z) : safeYaw;
        float horizDist = MathF.Sqrt(horizSq);
        float pitch = horizDist > 1e-3f ? Math.Clamp(MathF.Atan2(moved.Y, horizDist), -0.55f, 0.55f) : 0f;

        float maxBank = MathF.Max(MaxBankRadians, 0f);
        float targetRoll = 0f;
        if (dt > 0f && maxBank > 0f)
        {
            if (mode == PackageFlightMode.Orbit && RingMeters > 0f)
            {
                float turnRate = (reach / dt) / RingMeters * Turn;
                targetRoll = Math.Clamp(-turnRate * BankGain, -maxBank, maxBank);
            }
            else if (mode != PackageFlightMode.Land)
            {
                float deltaYaw = VertibirdTravelRoute.WrapAngleRadians(nextYaw - safeYaw);
                targetRoll = Math.Clamp(-(deltaYaw / dt) * BankGain, -maxBank, maxBank);
            }
        }
        float blend = dt > 0f ? Math.Clamp(dt * 5f, 0f, 1f) : 1f;
        float nextRoll = safeRoll + (targetRoll - safeRoll) * blend;

        return new FlightStepResult(nextPos, nextYaw, pitch, nextRoll, phase, reached, nextWaypoint);
    }
}
