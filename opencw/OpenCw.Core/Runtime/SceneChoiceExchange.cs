using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public static class SceneChoiceRules
{
    public const double MissingAudioMinSeconds = 2.0;

    public static string ResolveReplyLabel(string? prompt, string? playerName, string keyFallback) =>
        string.IsNullOrWhiteSpace(prompt) ? playerName ?? keyFallback : prompt;

    public static bool HasSpokenText(IReadOnlyList<string?> texts)
    {
        for (int i = 0; i < texts.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(texts[i]))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed class SceneChoiceExchange<TLine>
{
    private readonly Queue<TLine> _lines = new();
    private double _wait;
    private bool _hasCompletion;

    public bool Picked { get; private set; }

    public void MarkPicked()
    {
        Picked = true;
    }

    public void Enqueue(TLine line)
    {
        _lines.Enqueue(line);
    }

    public bool TryAdvance(double delta, bool currentLineCompleted, out TLine? nextLine, out bool completed)
    {
        nextLine = default;
        completed = false;
        if (!Picked)
        {
            return false;
        }
        if (double.IsFinite(delta) && delta > 0.0)
        {
            _wait -= delta;
        }
        if ((_hasCompletion && !currentLineCompleted) || (!_hasCompletion && _wait > 0.0))
        {
            return false;
        }
        if (!_lines.TryDequeue(out nextLine))
        {
            completed = true;
            return false;
        }
        return true;
    }

    public void ApplyOutcome(bool endsScene, bool missingAudio, double seconds, bool hasCompletion)
    {
        if (endsScene)
        {
            _lines.Clear();
        }
        _hasCompletion = hasCompletion;
        double safeSeconds = double.IsFinite(seconds) && seconds > 0.0 ? seconds : 0.0;
        _wait = missingAudio ? Math.Max(SceneChoiceRules.MissingAudioMinSeconds, safeSeconds) : safeSeconds;
    }
}
