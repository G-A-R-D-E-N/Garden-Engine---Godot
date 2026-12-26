using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Idles;

public sealed class IdleTurns
{
    private readonly Dictionary<ulong, int> _turns = new();

    public void Advance(ulong model) => _turns[model] = _turns.GetValueOrDefault(model) + 1;

    public Func<bool> Capture(ulong model)
    {
        var turn = _turns.GetValueOrDefault(model);
        return () => _turns.GetValueOrDefault(model) == turn;
    }

    public static Action<string> WhenEnded(string animationEvent, Func<bool> current, Action raised, Action<Action> defer, Action finished)
    {
        var end = animationEvent + "_End";
        return name =>
        {
            if (!string.Equals(name, end, StringComparison.OrdinalIgnoreCase)) return;
            raised();
            defer(() =>
            {
                if (current()) finished();
            });
        };
    }
}
