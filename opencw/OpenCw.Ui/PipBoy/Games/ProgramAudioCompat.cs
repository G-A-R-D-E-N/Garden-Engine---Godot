using System;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public enum ProgramSoundStatus
{
    Playable,
    ConditionUnmet,
    UnsupportedEnvelope,
    InvalidDescriptor,
}

public sealed record ProgramSoundDescriptor(
    string DescriptorId,
    uint LoopFlags = 0,
    bool HasConditions = false,
    bool ConditionsMet = true,
    bool EnvelopeVerified = false,
    double EnvelopeAttackSeconds = 0.0,
    double EnvelopeReleaseSeconds = 0.0);

public readonly record struct ProgramSoundEvaluation(
    ProgramSoundStatus Status,
    double EnvelopeGain,
    string? Diagnostic = null);

public static class ProgramSoundEvaluator
{
    public const uint LoopFlagEnvelopeFast = 0x10;

    public static ProgramSoundEvaluation Evaluate(ProgramSoundDescriptor? descriptor, double elapsedSeconds = 0.0, double durationSeconds = 1.0)
    {
        if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.DescriptorId))
            return new ProgramSoundEvaluation(ProgramSoundStatus.InvalidDescriptor, 0.0, "Sound descriptor is missing or unnamed.");

        if (descriptor.HasConditions && !descriptor.ConditionsMet)
            return new ProgramSoundEvaluation(ProgramSoundStatus.ConditionUnmet, 0.0, $"CTDA conditions unmet for '{descriptor.DescriptorId}'.");

        var hasEnvelopeFast = (descriptor.LoopFlags & LoopFlagEnvelopeFast) != 0;
        if (hasEnvelopeFast && !descriptor.EnvelopeVerified)
        {
            return new ProgramSoundEvaluation(
                ProgramSoundStatus.UnsupportedEnvelope,
                0.0,
                $"Sound '{descriptor.DescriptorId}' uses unverified SNDR EnvelopeFast (0x10); refusing ordinary-loop fallback.");
        }

        var gain = hasEnvelopeFast
            ? ComputeEnvelopeGain(elapsedSeconds, durationSeconds, descriptor.EnvelopeAttackSeconds, descriptor.EnvelopeReleaseSeconds)
            : 1.0;

        return new ProgramSoundEvaluation(ProgramSoundStatus.Playable, gain);
    }

    public static double ComputeEnvelopeGain(double elapsedSeconds, double durationSeconds, double attackSeconds, double releaseSeconds)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds < 0.0)
            return 0.0;
        var dur = double.IsFinite(durationSeconds) && durationSeconds > 0.0 ? durationSeconds : 1.0;
        var attack = double.IsFinite(attackSeconds) && attackSeconds > 0.0 ? attackSeconds : 0.0;
        var release = double.IsFinite(releaseSeconds) && releaseSeconds > 0.0 ? releaseSeconds : 0.0;

        if (elapsedSeconds >= dur)
            return 0.0;
        if (attack > 0.0 && elapsedSeconds < attack)
            return Math.Clamp(elapsedSeconds / attack, 0.0, 1.0);
        if (release > 0.0 && elapsedSeconds > dur - release)
            return Math.Clamp((dur - elapsedSeconds) / release, 0.0, 1.0);
        return 1.0;
    }
}
