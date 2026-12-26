using System;

namespace OpenCommonwealth.Core;

public readonly record struct IdleMarkerAttempt(string? Idle, string? Reason);

public sealed class IdleMarkerSchedule
{
    private bool _hasMarker;
    private int _idleCount;
    private bool _runInSequence;
    private bool _doOnce;
    private float? _idleTimer;
    private int _next;
    private float _repeat;
    private float _wait;

    public bool Started { get; private set; }

    public void Configure(bool hasMarker, int idleCount, bool runInSequence, bool doOnce, float? idleTimer)
    {
        Reset();
        _hasMarker = hasMarker;
        _idleCount = idleCount > 0 ? idleCount : 0;
        _runInSequence = runInSequence;
        _doOnce = doOnce;
        _idleTimer = idleTimer;
    }

    public IdleMarkerAttempt SelectNext(Func<int, int> pick, Func<int, string> formatIdle, Func<string, bool> play)
    {
        if (!_hasMarker)
        {
            return new(null, "the anchor is not an idle marker");
        }
        if (_idleCount == 0)
        {
            return new(null, "the idle marker lists no idles");
        }
        int first = _runInSequence ? _next % _idleCount : Math.Clamp(pick(_idleCount), 0, _idleCount - 1);
        for (int i = 0; i < _idleCount; i++)
        {
            int index = (first + i) % _idleCount;
            var key = formatIdle(index);
            if (!play(key))
            {
                continue;
            }
            Started = true;
            _next = index + 1;
            if (!_doOnce && _idleTimer is { } timer && float.IsFinite(timer) && timer > 0f)
            {
                _repeat = timer;
            }
            _wait = _repeat;
            return new(key, null);
        }
        _wait = _repeat;
        return new(null, "no idle of the marker could be played");
    }

    public bool IsReplayDue(float delta, bool playing)
    {
        if (_repeat <= 0f || playing || !float.IsFinite(delta) || delta < 0f)
        {
            return false;
        }
        _wait -= delta;
        return _wait <= 0f;
    }

    public void Reset()
    {
        _hasMarker = false;
        _idleCount = 0;
        _runInSequence = false;
        _doOnce = false;
        _idleTimer = null;
        _next = 0;
        _repeat = 0f;
        _wait = 0f;
        Started = false;
    }

    public static string FormatMissingAnchorNote(string actor, string package, string poseName) =>
        $"[Package] {actor}: stub, {package} has no furniture slot at its anchor and no {poseName} pose clip; standing at the anchor.";

    public static string FormatPlayedNote(string actor, string package, string idle) =>
        $"[Package] {actor}: {package} plays idle marker idle {idle}.";

    public static string FormatNoIdleNote(string actor, string package, string reason, string poseName, bool posed) =>
        $"[Package] {actor}: stub, {package} idle marker has no playable idle ({reason}); {(posed ? $"using the {poseName} pose clip" : "standing at the anchor")}.";
}
