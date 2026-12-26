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

public readonly record struct TranslationMotionStep(
    double X,
    double Y,
    double Z,
    double DeltaX,
    double DeltaY,
    double DeltaZ,
    double Rx,
    double Ry,
    double Rz,
    double DeltaRx,
    double DeltaRy,
    double DeltaRz,
    bool AlmostCompleted,
    bool Completed);

public sealed class ReferenceTranslationTrack(
    double startX,
    double startY,
    double startZ,
    double targetX,
    double targetY,
    double targetZ,
    double speedMetersPerSecond,
    double startRx = 0.0,
    double startRy = 0.0,
    double startRz = 0.0,
    double targetRx = 0.0,
    double targetRy = 0.0,
    double targetRz = 0.0,
    double maxRotationSpeedRadiansPerSecond = 0.0,
    double splineTangentMagnitude = 0.0,
    bool useSpline = false,
    double startDirX = 0.0,
    double startDirY = 0.0,
    double startDirZ = 0.0,
    double endDirX = 0.0,
    double endDirY = 0.0,
    double endDirZ = 0.0)
{
    public const double AlmostCompleteFraction = 0.9;

    private readonly double _startX = startX;
    private readonly double _startY = startY;
    private readonly double _startZ = startZ;
    private readonly double _totalDistance = Math.Sqrt(
        (targetX - startX) * (targetX - startX)
        + (targetY - startY) * (targetY - startY)
        + (targetZ - startZ) * (targetZ - startZ));
    private readonly double _startTanX = BuildTangentComponent(startDirX, startDirY, startDirZ, targetX - startX, targetY - startY, targetZ - startZ, splineTangentMagnitude, 0);
    private readonly double _startTanY = BuildTangentComponent(startDirX, startDirY, startDirZ, targetX - startX, targetY - startY, targetZ - startZ, splineTangentMagnitude, 1);
    private readonly double _startTanZ = BuildTangentComponent(startDirX, startDirY, startDirZ, targetX - startX, targetY - startY, targetZ - startZ, splineTangentMagnitude, 2);
    private readonly double _endTanX = BuildTangentComponent(endDirX, endDirY, endDirZ, targetX - startX, targetY - startY, targetZ - startZ, splineTangentMagnitude, 0);
    private readonly double _endTanY = BuildTangentComponent(endDirX, endDirY, endDirZ, targetX - startX, targetY - startY, targetZ - startZ, splineTangentMagnitude, 1);
    private readonly double _endTanZ = BuildTangentComponent(endDirX, endDirY, endDirZ, targetX - startX, targetY - startY, targetZ - startZ, splineTangentMagnitude, 2);
    private double _elapsed;
    private bool _almostCompleteRaised;

    public double X { get; private set; } = startX;
    public double Y { get; private set; } = startY;
    public double Z { get; private set; } = startZ;
    public double Rx { get; private set; } = startRx;
    public double Ry { get; private set; } = startRy;
    public double Rz { get; private set; } = startRz;
    public double TargetX { get; } = targetX;
    public double TargetY { get; } = targetY;
    public double TargetZ { get; } = targetZ;
    public double TargetRx { get; } = targetRx;
    public double TargetRy { get; } = targetRy;
    public double TargetRz { get; } = targetRz;
    public double Speed { get; } = double.IsFinite(speedMetersPerSecond) && speedMetersPerSecond > 0.0 ? speedMetersPerSecond : 0.0;
    public double MaxRotationSpeed { get; } = double.IsFinite(maxRotationSpeedRadiansPerSecond) && maxRotationSpeedRadiansPerSecond > 0.0 ? maxRotationSpeedRadiansPerSecond : 0.0;
    public bool IsSpline { get; } = useSpline;
    public bool AlmostCompleted { get; private set; }
    public bool Completed { get; private set; }

    public TranslationStep Step(double deltaSeconds)
    {
        var motion = StepMotion(deltaSeconds);
        return new TranslationStep(motion.X, motion.Y, motion.Z, motion.DeltaX, motion.DeltaY, motion.DeltaZ, motion.Completed);
    }

    public TranslationMotionStep StepMotion(double deltaSeconds)
    {
        if (Completed)
            return new TranslationMotionStep(X, Y, Z, 0.0, 0.0, 0.0, Rx, Ry, Rz, 0.0, 0.0, 0.0, false, true);

        double dt = double.IsFinite(deltaSeconds) && deltaSeconds > 0.0 ? deltaSeconds : 0.0;
        double prevX = X, prevY = Y, prevZ = Z;
        double prevRx = Rx, prevRy = Ry, prevRz = Rz;

        double duration = Speed <= 0.0 || _totalDistance <= 1e-4 ? 0.0 : _totalDistance / Speed;
        bool posDone;
        double t;
        if (duration <= 0.0)
        {
            X = TargetX;
            Y = TargetY;
            Z = TargetZ;
            t = 1.0;
            posDone = true;
        }
        else if (IsSpline)
        {
            _elapsed += dt;
            t = Math.Clamp(_elapsed / duration, 0.0, 1.0);
            posDone = t >= 1.0;
            EvaluateHermite(t, out var sx, out var sy, out var sz);
            X = sx;
            Y = sy;
            Z = sz;
        }
        else
        {
            double dx = TargetX - X;
            double dy = TargetY - Y;
            double dz = TargetZ - Z;
            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double maxMove = Speed * dt;
            if (dist <= 1e-4 || maxMove >= dist)
            {
                X = TargetX;
                Y = TargetY;
                Z = TargetZ;
                t = 1.0;
                posDone = true;
            }
            else
            {
                double scale = maxMove / dist;
                X += dx * scale;
                Y += dy * scale;
                Z += dz * scale;
                double remaining = dist - maxMove;
                t = _totalDistance > 1e-6 ? Math.Clamp(1.0 - (remaining / _totalDistance), 0.0, 1.0) : 1.0;
                posDone = false;
            }
        }

        bool rotDone = StepRotation(dt, t, posDone);
        bool done = posDone && rotDone;
        bool emitAlmost = false;
        if (!done && !_almostCompleteRaised && t >= AlmostCompleteFraction)
        {
            _almostCompleteRaised = true;
            AlmostCompleted = true;
            emitAlmost = true;
        }
        if (done) Completed = true;

        return new TranslationMotionStep(
            X, Y, Z,
            X - prevX, Y - prevY, Z - prevZ,
            Rx, Ry, Rz,
            Rx - prevRx, Ry - prevRy, Rz - prevRz,
            emitAlmost,
            done);
    }

    private bool StepRotation(double dt, double t, bool posDone)
    {
        double drx = WrapAngleRadians(TargetRx - Rx);
        double dry = WrapAngleRadians(TargetRy - Ry);
        double drz = WrapAngleRadians(TargetRz - Rz);
        double rotDist = Math.Sqrt(drx * drx + dry * dry + drz * drz);
        if (rotDist <= 1e-5)
        {
            Rx = TargetRx;
            Ry = TargetRy;
            Rz = TargetRz;
            return true;
        }
        if (MaxRotationSpeed <= 0.0)
        {
            if (posDone || t >= 1.0)
            {
                Rx = TargetRx;
                Ry = TargetRy;
                Rz = TargetRz;
                return true;
            }
            Rx = startRx + WrapAngleRadians(TargetRx - startRx) * t;
            Ry = startRy + WrapAngleRadians(TargetRy - startRy) * t;
            Rz = startRz + WrapAngleRadians(TargetRz - startRz) * t;
            return false;
        }
        double maxRot = MaxRotationSpeed * dt;
        if (maxRot >= rotDist)
        {
            Rx = TargetRx;
            Ry = TargetRy;
            Rz = TargetRz;
            return true;
        }
        double s = maxRot / rotDist;
        Rx += drx * s;
        Ry += dry * s;
        Rz += drz * s;
        return false;
    }

    private void EvaluateHermite(double t, out double x, out double y, out double z)
    {
        double t2 = t * t;
        double t3 = t2 * t;
        double h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
        double h10 = t3 - 2.0 * t2 + t;
        double h01 = -2.0 * t3 + 3.0 * t2;
        double h11 = t3 - t2;
        x = h00 * _startX + h10 * _startTanX + h01 * TargetX + h11 * _endTanX;
        y = h00 * _startY + h10 * _startTanY + h01 * TargetY + h11 * _endTanY;
        z = h00 * _startZ + h10 * _startTanZ + h01 * TargetZ + h11 * _endTanZ;
    }

    private static double BuildTangentComponent(double dirX, double dirY, double dirZ, double chordX, double chordY, double chordZ, double magnitude, int axis)
    {
        double dirLen = Math.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
        double vx = dirLen > 1e-6 ? dirX : chordX;
        double vy = dirLen > 1e-6 ? dirY : chordY;
        double vz = dirLen > 1e-6 ? dirZ : chordZ;
        double len = dirLen > 1e-6 ? dirLen : Math.Sqrt(chordX * chordX + chordY * chordY + chordZ * chordZ);
        double comp = axis == 0 ? vx : (axis == 1 ? vy : vz);
        if (!double.IsFinite(magnitude) || magnitude <= 0.0 || len <= 1e-6) return comp;
        return (comp / len) * magnitude;
    }

    public static double WrapAngleRadians(double radians)
    {
        if (!double.IsFinite(radians)) return 0.0;
        const double twoPi = Math.PI * 2.0;
        double wrapped = (radians + Math.PI) % twoPi;
        if (wrapped < 0.0) wrapped += twoPi;
        return wrapped - Math.PI;
    }

    public static bool IsRiderOnPlatform(bool onFloor, bool colliderBelongsToPlatform, double contactUp, double minimumFloorUp, double verticalVelocity)
    {
        return onFloor && colliderBelongsToPlatform && contactUp >= minimumFloorUp && verticalVelocity <= 0.0;
    }

    public static bool CrossedExteriorCell(double prevX, double prevZ, double nextX, double nextZ, double cellSizeMeters)
    {
        if (!double.IsFinite(cellSizeMeters) || cellSizeMeters <= 0.0) return false;
        int prevGx = (int)Math.Floor(prevX / cellSizeMeters);
        int prevGy = (int)Math.Floor(-prevZ / cellSizeMeters);
        int nextGx = (int)Math.Floor(nextX / cellSizeMeters);
        int nextGy = (int)Math.Floor(-nextZ / cellSizeMeters);
        return prevGx != nextGx || prevGy != nextGy;
    }
}
