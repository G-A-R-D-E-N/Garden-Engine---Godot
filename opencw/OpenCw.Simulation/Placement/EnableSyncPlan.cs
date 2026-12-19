using System;

namespace OpenCommonwealth.Services.Placement;

public enum SpawnSyncAction { None, Spawn, Despawn }

public static class NpcSpawnSyncPlan
{
    public static SpawnSyncAction Decide(bool? appliedEnabled, bool hasPuppet, bool isQueued, bool targetEnabled)
    {
        if (targetEnabled)
        {
            if (hasPuppet || isQueued) return SpawnSyncAction.None;
            return SpawnSyncAction.Spawn;
        }
        if (appliedEnabled == false && !hasPuppet) return SpawnSyncAction.None;
        return hasPuppet ? SpawnSyncAction.Despawn : SpawnSyncAction.None;
    }
}

public readonly record struct TranslationStep(
    double X,
    double Y,
    double Z,
    double DeltaX,
    double DeltaY,
    double DeltaZ,
    bool Completed);

public sealed class ReferenceTranslationTrack(
    double startX,
    double startY,
    double startZ,
    double targetX,
    double targetY,
    double targetZ,
    double speedMetersPerSecond)
{
    public double X { get; private set; } = startX;
    public double Y { get; private set; } = startY;
    public double Z { get; private set; } = startZ;
    public double TargetX { get; } = targetX;
    public double TargetY { get; } = targetY;
    public double TargetZ { get; } = targetZ;
    public double Speed { get; } = double.IsFinite(speedMetersPerSecond) && speedMetersPerSecond > 0.0 ? speedMetersPerSecond : 0.0;
    public bool Completed { get; private set; }

    public TranslationStep Step(double deltaSeconds)
    {
        if (Completed) return new TranslationStep(X, Y, Z, 0.0, 0.0, 0.0, true);
        double dx = TargetX - X;
        double dy = TargetY - Y;
        double dz = TargetZ - Z;
        double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        double dt = double.IsFinite(deltaSeconds) && deltaSeconds > 0.0 ? deltaSeconds : 0.0;
        double maxMove = Speed <= 0.0 ? dist : Speed * dt;
        if (dist <= 1e-4 || maxMove >= dist)
        {
            double moveX = TargetX - X;
            double moveY = TargetY - Y;
            double moveZ = TargetZ - Z;
            X = TargetX;
            Y = TargetY;
            Z = TargetZ;
            Completed = true;
            return new TranslationStep(X, Y, Z, moveX, moveY, moveZ, true);
        }
        double scale = maxMove / dist;
        double stepX = dx * scale;
        double stepY = dy * scale;
        double stepZ = dz * scale;
        X += stepX;
        Y += stepY;
        Z += stepZ;
        return new TranslationStep(X, Y, Z, stepX, stepY, stepZ, false);
    }

    public static bool IsRiderOnPlatform(bool onFloor, bool colliderBelongsToPlatform, double contactUp, double minimumFloorUp, double verticalVelocity)
    {
        return onFloor && colliderBelongsToPlatform && contactUp >= minimumFloorUp && verticalVelocity <= 0.0;
    }
}
