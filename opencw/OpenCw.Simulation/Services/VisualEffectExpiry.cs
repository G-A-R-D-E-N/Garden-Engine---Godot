using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

internal sealed record LiveShader(string Target, EffectShaderPlan Plan, double Age);

internal sealed record LiveParticles(ParticleEffectEvent Playback, double Age);

internal static class VisualEffectExpiry
{
    public static int ExpireShaders(List<LiveShader> shaders, double delta)
    {
        var expired = 0;
        for (var i = shaders.Count - 1; i >= 0; i--)
        {
            var alive = shaders[i];
            var age = alive.Age + delta;
            if (double.IsFinite(alive.Plan.DurationSeconds) && age >= alive.Plan.DurationSeconds)
            {
                shaders.RemoveAt(i);
                expired++;
            }
            else shaders[i] = alive with { Age = age };
        }
        return expired;
    }

    public static int ExpireParticles(List<LiveParticles> particles, double delta)
    {
        var expired = 0;
        for (var i = particles.Count - 1; i >= 0; i--)
        {
            var alive = particles[i];
            var age = alive.Age + delta;
            if (double.IsFinite(alive.Playback.DurationSeconds) && age >= alive.Playback.DurationSeconds)
            {
                particles.RemoveAt(i);
                expired++;
            }
            else particles[i] = alive with { Age = age };
        }
        return expired;
    }

    public static bool ValidShader(string targetRefKey, EffectShaderPlan plan) =>
        ValidKey(targetRefKey) && plan is not null && ValidKey(plan.EffectShaderKey) && plan.Parameters is not null
        && Nonnegative(plan.FadeInSeconds) && Nonnegative(plan.FadeOutSeconds)
        && (plan.DurationSeconds == double.PositiveInfinity || Nonnegative(plan.DurationSeconds));

    public static bool ValidPlaybackBase(ParticleEffectEvent playback) =>
        playback is not null && ValidKey(playback.ModelPath) && ValidKey(playback.SourceRecordKey)
        && (playback.TargetRefKey is null || ValidKey(playback.TargetRefKey))
        && FiniteVector(playback.Position) && FiniteVector(playback.Direction)
        && (playback.DurationSeconds == double.PositiveInfinity || Nonnegative(playback.DurationSeconds));

    private static bool FiniteVector(EngineVector3 vector) =>
        double.IsFinite(vector.X) && double.IsFinite(vector.Y) && double.IsFinite(vector.Z);

    public static bool ValidKey(string? value) => !string.IsNullOrWhiteSpace(value);

    public static bool Nonnegative(double value) => double.IsFinite(value) && value >= 0;

    public static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
