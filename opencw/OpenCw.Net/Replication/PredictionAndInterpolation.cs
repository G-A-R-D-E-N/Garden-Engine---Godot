using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Replication;

public readonly record struct PredictedInputSample(
    uint Sequence,
    ulong Tick,
    float MoveX,
    float MoveY,
    double YawRad,
    double PitchRad,
    uint ButtonsMask,
    float DeltaSeconds,
    EngineVector3 PredictedPosition,
    EngineVector3 PredictedVelocity);

public sealed record ReconciliationResult(
    bool NeedsCorrection,
    bool HardSnap,
    double PositionErrorMeters,
    EngineVector3 CorrectedPosition,
    uint LastAcknowledgedSequence,
    IReadOnlyList<PredictedInputSample> UnacknowledgedInputs);

public sealed class ClientInputHistoryBuffer
{
    public const int Capacity = 128;
    public const double DefaultCorrectionToleranceMeters = 0.15;
    public const double DefaultHardSnapThresholdMeters = 3.0;

    private readonly PredictedInputSample[] _ring = new PredictedInputSample[Capacity];
    private readonly bool[] _occupied = new bool[Capacity];
    private PredictedInputSample? _lastAcknowledgedSample;
    private uint _lastAcknowledgedSequence;
    private int _count;

    public ClientInputHistoryBuffer(
        double correctionToleranceMeters = DefaultCorrectionToleranceMeters,
        double hardSnapThresholdMeters = DefaultHardSnapThresholdMeters)
    {
        CorrectionToleranceMeters = Math.Max(0.0, correctionToleranceMeters);
        HardSnapThresholdMeters = Math.Max(CorrectionToleranceMeters, hardSnapThresholdMeters);
    }

    public double CorrectionToleranceMeters { get; }

    public double HardSnapThresholdMeters { get; }

    public uint LastAcknowledgedSequence => _lastAcknowledgedSequence;

    public int Count => _count;

    public void Record(PredictedInputSample sample)
    {
        var slot = (int)(sample.Sequence % Capacity);
        if (!_occupied[slot])
        {
            _occupied[slot] = true;
            _count++;
        }
        _ring[slot] = sample;
    }

    public bool TryGet(uint sequence, out PredictedInputSample sample)
    {
        var slot = (int)(sequence % Capacity);
        if (_occupied[slot] && _ring[slot].Sequence == sequence)
        {
            sample = _ring[slot];
            return true;
        }
        if (_lastAcknowledgedSample is { } acked && acked.Sequence == sequence)
        {
            sample = acked;
            return true;
        }
        sample = default;
        return false;
    }

    public int AcknowledgeUpTo(uint serverAckSequence)
    {
        if (serverAckSequence >= _lastAcknowledgedSequence)
        {
            var ackSlot = (int)(serverAckSequence % Capacity);
            if (_occupied[ackSlot] && _ring[ackSlot].Sequence == serverAckSequence)
            {
                _lastAcknowledgedSample = _ring[ackSlot];
            }
            _lastAcknowledgedSequence = serverAckSequence;
        }
        var removed = 0;
        for (var i = 0; i < Capacity; i++)
        {
            if (_occupied[i] && _ring[i].Sequence <= _lastAcknowledgedSequence)
            {
                _occupied[i] = false;
                _ring[i] = default;
                _count--;
                removed++;
            }
        }
        return removed;
    }

    public IReadOnlyList<PredictedInputSample> GetUnacknowledgedOrdered()
    {
        var pending = new List<PredictedInputSample>(_count);
        for (var i = 0; i < Capacity; i++)
        {
            if (_occupied[i] && _ring[i].Sequence > _lastAcknowledgedSequence)
            {
                pending.Add(_ring[i]);
            }
        }
        pending.Sort(static (a, b) => a.Sequence.CompareTo(b.Sequence));
        return pending;
    }

    public ReconciliationResult Reconcile(
        uint serverAckSequence,
        EngineVector3 authoritativePosition,
        Func<EngineVector3, PredictedInputSample, EngineVector3>? replayStep = null)
    {
        var hadSample = TryGet(serverAckSequence, out var ackedSample);
        AcknowledgeUpTo(serverAckSequence);
        var remaining = GetUnacknowledgedOrdered();

        if (!hadSample)
        {
            var replayedPos = ReplayAll(authoritativePosition, remaining, replayStep);
            return new ReconciliationResult(
                true,
                true,
                double.PositiveInfinity,
                replayedPos,
                _lastAcknowledgedSequence,
                remaining);
        }

        var error = authoritativePosition.DistanceTo(ackedSample.PredictedPosition);
        if (error <= CorrectionToleranceMeters)
        {
            return new ReconciliationResult(
                false,
                false,
                error,
                ackedSample.PredictedPosition,
                _lastAcknowledgedSequence,
                remaining);
        }

        var hardSnap = error >= HardSnapThresholdMeters;
        var corrected = ReplayAll(authoritativePosition, remaining, replayStep);
        return new ReconciliationResult(
            true,
            hardSnap,
            error,
            corrected,
            _lastAcknowledgedSequence,
            remaining);
    }

    public void Clear()
    {
        Array.Clear(_occupied);
        Array.Clear(_ring);
        _lastAcknowledgedSample = null;
        _count = 0;
        _lastAcknowledgedSequence = 0u;
    }

    private static EngineVector3 ReplayAll(
        EngineVector3 basePosition,
        IReadOnlyList<PredictedInputSample> unacked,
        Func<EngineVector3, PredictedInputSample, EngineVector3>? replayStep)
    {
        if (replayStep is null || unacked.Count == 0)
        {
            return basePosition;
        }
        var current = basePosition;
        for (var i = 0; i < unacked.Count; i++)
        {
            current = replayStep(current, unacked[i]);
        }
        return current;
    }
}

public readonly record struct EntityTransformSample(
    double TimestampSeconds,
    EngineVector3 Position,
    double YawRad,
    double PitchRad,
    byte LocomotionFlags,
    float SpeedMps);

public readonly record struct InterpolatedEntityPose(
    EngineVector3 Position,
    double YawRad,
    double PitchRad,
    byte LocomotionFlags,
    float SpeedMps,
    bool IsExtrapolated);

public sealed class EntityInterpolationBuffer
{
    public const double DefaultRenderDelaySeconds = 0.100;
    public const double DefaultMaxExtrapolationSeconds = 0.250;
    public const int DefaultMaxSamples = 64;

    private readonly List<EntityTransformSample> _samples = new();

    public EntityInterpolationBuffer(
        double renderDelaySeconds = DefaultRenderDelaySeconds,
        double maxExtrapolationSeconds = DefaultMaxExtrapolationSeconds,
        int maxSamples = DefaultMaxSamples)
    {
        RenderDelaySeconds = Math.Max(0.0, renderDelaySeconds);
        MaxExtrapolationSeconds = Math.Max(0.0, maxExtrapolationSeconds);
        MaxSamples = Math.Max(4, maxSamples);
    }

    public double RenderDelaySeconds { get; }

    public double MaxExtrapolationSeconds { get; }

    public int MaxSamples { get; }

    public int SampleCount => _samples.Count;

    public void PushSample(EntityTransformSample sample)
    {
        if (_samples.Count > 0)
        {
            var last = _samples[_samples.Count - 1];
            if (sample.TimestampSeconds < last.TimestampSeconds)
            {
                return;
            }
            if (Math.Abs(sample.TimestampSeconds - last.TimestampSeconds) <= 1e-9)
            {
                _samples[_samples.Count - 1] = sample;
                return;
            }
        }

        _samples.Add(sample);
        if (_samples.Count > MaxSamples)
        {
            _samples.RemoveAt(0);
        }
    }

    public bool TrySample(double currentTimeSeconds, out InterpolatedEntityPose pose)
    {
        if (_samples.Count == 0)
        {
            pose = default;
            return false;
        }

        var renderTime = currentTimeSeconds - RenderDelaySeconds;

        if (_samples.Count == 1 || renderTime <= _samples[0].TimestampSeconds)
        {
            var first = _samples[0];
            pose = new InterpolatedEntityPose(
                first.Position,
                first.YawRad,
                first.PitchRad,
                first.LocomotionFlags,
                first.SpeedMps,
                false);
            return true;
        }

        var lastIndex = _samples.Count - 1;
        var newest = _samples[lastIndex];
        if (renderTime >= newest.TimestampSeconds)
        {
            var prev = _samples[lastIndex - 1];
            var dt = newest.TimestampSeconds - prev.TimestampSeconds;
            var over = Math.Min(MaxExtrapolationSeconds, renderTime - newest.TimestampSeconds);
            if (dt > 1e-6 && over > 0.0)
            {
                var factor = over / dt;
                var extrapPos = new EngineVector3(
                    newest.Position.X + ((newest.Position.X - prev.Position.X) * factor),
                    newest.Position.Y + ((newest.Position.Y - prev.Position.Y) * factor),
                    newest.Position.Z + ((newest.Position.Z - prev.Position.Z) * factor));
                pose = new InterpolatedEntityPose(
                    extrapPos,
                    newest.YawRad,
                    newest.PitchRad,
                    newest.LocomotionFlags,
                    newest.SpeedMps,
                    true);
                return true;
            }
            pose = new InterpolatedEntityPose(
                newest.Position,
                newest.YawRad,
                newest.PitchRad,
                newest.LocomotionFlags,
                newest.SpeedMps,
                false);
            return true;
        }

        for (var i = 0; i < lastIndex; i++)
        {
            var a = _samples[i];
            var b = _samples[i + 1];
            if (renderTime >= a.TimestampSeconds && renderTime <= b.TimestampSeconds)
            {
                var span = b.TimestampSeconds - a.TimestampSeconds;
                var t = span > 1e-9 ? Math.Clamp((renderTime - a.TimestampSeconds) / span, 0.0, 1.0) : 1.0;
                var pos = a.Position.Lerp(b.Position, t);
                var yaw = LerpAngleRadians(a.YawRad, b.YawRad, t);
                var pitch = LerpAngleRadians(a.PitchRad, b.PitchRad, t);
                var speed = a.SpeedMps + ((b.SpeedMps - a.SpeedMps) * (float)t);
                var flags = t < 0.5 ? a.LocomotionFlags : b.LocomotionFlags;
                pose = new InterpolatedEntityPose(pos, yaw, pitch, flags, speed, false);
                return true;
            }
        }

        pose = new InterpolatedEntityPose(
            newest.Position,
            newest.YawRad,
            newest.PitchRad,
            newest.LocomotionFlags,
            newest.SpeedMps,
            false);
        return true;
    }

    public void Clear() => _samples.Clear();

    public static double LerpAngleRadians(double from, double to, double t)
    {
        var diff = (to - from) % (Math.PI * 2.0);
        if (diff > Math.PI)
        {
            diff -= Math.PI * 2.0;
        }
        else if (diff < -Math.PI)
        {
            diff += Math.PI * 2.0;
        }
        return from + (diff * t);
    }
}
