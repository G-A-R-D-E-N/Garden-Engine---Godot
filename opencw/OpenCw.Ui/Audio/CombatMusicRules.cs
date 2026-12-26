namespace OpenCommonwealth.Services.Audio;

[Flags]
public enum CombatMusicEvents
{
    None = 0,
    CombatStarted = 1,
    CombatReleased = 2,
}

public sealed class CombatMusicRules(float combatFadeSeconds, float exploreFadeSeconds, float calmSeconds)
{
    public const float SilentDb = -80f;
    private const float SilentGain = 0.0001f;

    private bool _fighting;
    private bool _live;
    private float _calm;

    public float CombatFadeSeconds { get; } = combatFadeSeconds;
    public float ExploreFadeSeconds { get; set; } = exploreFadeSeconds;
    public float CalmSeconds { get; } = calmSeconds;
    public bool Fighting => _fighting;
    public bool CombatLive => _live;
    public float ExploreGain { get; private set; } = 1f;
    public float CombatGain { get; private set; }

    public void Reset()
    {
        _fighting = _live = false;
        _calm = 0f;
        ExploreGain = 1f;
        CombatGain = 0f;
    }

    public CombatMusicEvents Step(float dt, bool threatened)
    {
        var raised = CombatMusicEvents.None;
        dt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
        if (threatened)
        {
            _calm = 0f;
            _fighting = true;
            if (!_live)
            {
                _live = true;
                raised |= CombatMusicEvents.CombatStarted;
            }
        }
        else if (_fighting)
        {
            _calm += dt;
            if (_calm >= CalmSeconds) _fighting = false;
        }
        ExploreGain = Move(ExploreGain, _fighting ? 0f : 1f, dt, ExploreFadeSeconds);
        CombatGain = Move(CombatGain, _fighting ? 1f : 0f, dt, CombatFadeSeconds);
        if (!_fighting && _live && CombatGain <= 0f)
        {
            _live = false;
            raised |= CombatMusicEvents.CombatReleased;
        }
        return raised;
    }

    public static float VolumeDb(float baseDb, float gain) =>
        !float.IsFinite(baseDb) || !float.IsFinite(gain) || gain <= SilentGain
            ? SilentDb
            : Math.Max(SilentDb, baseDb + 20f * MathF.Log10(Math.Min(gain, 1f)));

    private static float Move(float value, float target, float dt, float fadeSeconds)
    {
        if (!float.IsFinite(fadeSeconds) || fadeSeconds <= 0f) return target;
        float step = dt / fadeSeconds;
        return target > value ? Math.Min(target, value + step) : Math.Max(target, value - step);
    }
}
