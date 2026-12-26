namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public sealed class PowerArmorWearers
{
    private readonly Dictionary<string, string> _frames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _steppedOut = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<KeyValuePair<string, string>> Frames => _frames;

    public IEnumerable<string> SteppedOut => _steppedOut;

    public bool IsEmpty => _frames.Count == 0 && _steppedOut.Count == 0;

    // One field, not an event: the ledger is static and would keep every old session alive.
    private (PowerArmorSession Session, string Actor)? _tracked;

    public void Clear()
    {
        _frames.Clear();
        _steppedOut.Clear();
    }

    public string? FrameOf(string actor) => _frames.GetValueOrDefault(actor);

    public bool Wears(string actor, bool spawnsInSuit) => _frames.ContainsKey(actor) || (spawnsInSuit && !_steppedOut.Contains(actor));

    public void StepOut(string actor) => _steppedOut.Add(actor);

    public bool IsTakenFrom(string frame, string actor) => _frames.Any(worn =>
        string.Equals(worn.Value, frame, StringComparison.OrdinalIgnoreCase) && !string.Equals(worn.Key, actor, StringComparison.OrdinalIgnoreCase));

    public bool Enter(string actor, string frame)
    {
        if (actor.Length == 0 || frame.Length == 0 || _frames.ContainsKey(actor) || IsTakenFrom(frame, actor)) return false;
        _frames[actor] = frame;
        if (_tracked is { } player && !string.Equals(player.Actor, actor, StringComparison.OrdinalIgnoreCase))
            player.Session.ForgetLastWorn(frame);
        return true;
    }

    public string? Exit(string actor)
    {
        _steppedOut.Remove(actor);
        return _frames.Remove(actor, out var frame) ? frame : null;
    }

    public void Track(PowerArmorSession session, string actor)
    {
        Exit(actor);
        session.TakenByAnother = frame => IsTakenFrom(frame, actor);
        _tracked = (session, actor);
        session.Entered += frame =>
        {
            Exit(actor);
            Enter(actor, frame.RefKey);
        };
        session.Exited += _ => Exit(actor);
    }
}
}
