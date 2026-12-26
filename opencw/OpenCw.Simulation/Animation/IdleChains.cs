using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Idles;

public sealed class IdleChains
{
    private readonly Dictionary<string, object> _waiting = new(StringComparer.OrdinalIgnoreCase);

    public void Interrupt(string actor) => _waiting.Remove(actor);

    public void Clear() => _waiting.Clear();

    public bool Run(string actor, IReadOnlyList<IdleNode> steps, Func<IdleNode, IdleNode?> pick, Func<IdleNode, Action?, bool> play)
    {
        var next = 0;
        return Advance();

        bool Advance()
        {
            var started = false;
            while (next < steps.Count && pick(steps[next++]) is { Event.Length: > 0 } idle)
            {
                var atOnce = idle.Event.StartsWith("NA_", StringComparison.OrdinalIgnoreCase);
                var step = new object();
                Action? finished = atOnce || next >= steps.Count ? null : () =>
                {
                    if (_waiting.GetValueOrDefault(actor) != step) return;
                    _waiting.Remove(actor);
                    Advance();
                };
                if (!play(idle, finished)) break;
                started = true;
                if (finished is not null) _waiting[actor] = step;
                if (!atOnce) break;
            }
            return started;
        }
    }
}
