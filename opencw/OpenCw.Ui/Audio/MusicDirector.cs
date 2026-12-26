using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public enum MusicLayerKind
{
    Explore,
    Combat,
    Scripted,
    Finale,
}

public sealed class MusicDirector
{
    public const float DefaultCalmSeconds = 8f;

    private float _calm;
    private MusicTypeFacts? _finale;
    private bool _finaleLive;
    private float _finaleElapsed;

    private readonly List<MusicTypeFacts> _stack = [];
    private readonly List<MusicTypeFacts> _scripted = [];
    private readonly Dictionary<string, MusicTypeFacts> _blocked = new(StringComparer.OrdinalIgnoreCase);

    public MusicDirector()
        : this(DefaultCalmSeconds)
    {
    }

    public MusicDirector(float calmSeconds)
    {
        CalmSeconds = calmSeconds >= 0 && float.IsFinite(calmSeconds) ? calmSeconds : DefaultCalmSeconds;
    }

    public float CalmSeconds { get; set; }

    public bool Threatened { get; private set; }

    public bool Fighting { get; private set; }

    public MusicTypeFacts? Ambient { get; private set; }

    public MusicTypeFacts? CombatType { get; private set; }

    public MusicTypeFacts? ScriptedTop => TopScripted();

    public MusicTypeFacts? Top =>
        ActiveFinale() ?? Outranking(Outranking(TopScripted(), Fighting ? Unblocked(CombatType) : null), Unblocked(Ambient));

    public bool HasFinale => ActiveFinale() is not null;

    public MusicTypeFacts? FinaleType => ActiveFinale();

    public float Ducking
    {
        get
        {
            float duck = 0f;
            foreach (var type in _scripted)
                if (type.Ducking > duck) duck = type.Ducking;
            return Math.Clamp(duck, 0f, 1f);
        }
    }

    public bool IsBackground(MusicTypeFacts type) => !ReferenceEquals(type, ScriptedTop) && !ReferenceEquals(type, FinaleType);

    public float DuckFor(bool background) =>
        background && ScriptedTop is { } scripted && ReferenceEquals(Top, scripted) ? 1f - Ducking : 1f;

    public float ExploreGain { get; private set; } = 1f;

    public float CombatGain { get; private set; }

    public float ScriptedGain { get; private set; }

    public float FinaleGain { get; private set; }

    public float EffectiveGain(MusicLayerKind kind)
    {
        float duck = IsScripted(Top) ? 1f - Ducking : 1f;
        return kind switch
        {
            MusicLayerKind.Explore => Math.Clamp(ExploreGain * duck, 0f, 1f),
            MusicLayerKind.Combat => Math.Clamp(CombatGain * duck, 0f, 1f),
            MusicLayerKind.Scripted => Math.Clamp(ScriptedGain, 0f, 1f),
            MusicLayerKind.Finale => Math.Clamp(FinaleGain, 0f, 1f),
            _ => 0f,
        };
    }

    public float GainFor(MusicTypeFacts type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (ReferenceEquals(ActiveFinale(), type)) return EffectiveGain(MusicLayerKind.Finale);
        if (IsScripted(type)) return EffectiveGain(MusicLayerKind.Scripted);
        if (ReferenceEquals(CombatType, type) && Fighting) return EffectiveGain(MusicLayerKind.Combat);
        if (ReferenceEquals(Ambient, type)) return EffectiveGain(MusicLayerKind.Explore);
        return 0f;
    }

    public bool IsActive(MusicTypeFacts type) => type.PlayableTracks().Count > 0
        && ((Ambient is not null && Same(Ambient, type.Key))
            || (Fighting && CombatType is not null && Same(CombatType, type.Key))
            || Contains(_scripted, type.Key)
            || ContainsFinale(type));

    public void SetAmbient(MusicTypeFacts? type)
    {
        Ambient = type is not null && type.PlayableTracks().Count > 0 ? type : null;
        Restack();
    }

    public void SetCombat(MusicTypeFacts? type)
    {
        CombatType = type is not null && type.PlayableTracks().Count > 0 ? type : null;
        Restack();
    }

    public void Block(MusicTypeFacts type) => _blocked[type.Key] = type;

    public bool Unblock(Func<MusicTypeFacts, bool> playable)
    {
        int before = _blocked.Count;
        foreach (var (key, type) in _blocked)
            if (playable(type)) _blocked.Remove(key);
        return _blocked.Count < before;
    }

    public void SetThreatened(bool threatened)
    {
        Threatened = threatened;
        if (threatened) _calm = 0f;
    }

    public bool AddScripted(MusicTypeFacts type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.PlayableTracks().Count == 0) return true;
        _blocked.Remove(type.Key);
        if (_scripted.Exists(active => Same(active, type.Key))) return true;
        _scripted.Insert(0, type);
        if (!type.Queues && !ReferenceEquals(Top, type))
        {
            _scripted.RemoveAt(0);
            return false;
        }
        var top = TopScripted();
        _scripted.RemoveAll(active => active.PlaysOnce && !ReferenceEquals(active, top));
        Restack();
        return true;
    }

    public void RemoveScripted(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        _scripted.RemoveAll(active => Same(active, key));
        Restack();
    }

    public void PlayFinale(MusicTypeFacts type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.PlayableTracks().Count == 0) return;
        _finale = type;
        _finaleElapsed = 0f;
        _finaleLive = true;
        Restack();
    }

    public MusicTypeFacts? RetireCompletedOneShot(MusicTypeFacts? finishedType)
    {
        if (finishedType is null || !finishedType.PlaysOnce) return null;
        var top = TopScripted();
        if (!ReferenceEquals(top, finishedType)) return null;
        _scripted.Remove(top);
        Restack();
        return top;
    }

    public void Clear()
    {
        _stack.Clear();
        _scripted.Clear();
        _blocked.Clear();
        Ambient = null;
        CombatType = null;
        _finale = null;
        _finaleLive = false;
        Fighting = false;
        Threatened = false;
        _calm = 0f;
        ExploreGain = 1f;
        CombatGain = 0f;
        ScriptedGain = 0f;
        FinaleGain = 0f;
    }

    public MusicDirectorEvents Step(float deltaSeconds)
    {
        var raised = MusicDirectorEvents.None;
        float dt = deltaSeconds > 0 && float.IsFinite(deltaSeconds) ? deltaSeconds : 0f;
        raised |= StepCombat(dt);
        raised |= StepFinale(dt);
        StepGains(dt);
        return raised;
    }

    private MusicDirectorEvents StepCombat(float dt)
    {
        if (Threatened)
        {
            _calm = 0f;
            if (!Fighting)
            {
                Fighting = true;
                Restack();
                return MusicDirectorEvents.CombatStarted;
            }
            return MusicDirectorEvents.None;
        }
        if (!Fighting) return MusicDirectorEvents.None;
        _calm += dt;
        if (_calm < CalmSeconds) return MusicDirectorEvents.None;
        Fighting = false;
        Restack();
        return MusicDirectorEvents.CombatEnded;
    }

    private MusicDirectorEvents StepFinale(float dt)
    {
        if (_finale is not { } type || !_finaleLive) return MusicDirectorEvents.None;
        _finaleElapsed += dt;
        float duration = FinaleDuration(type);
        if (_finaleElapsed < duration) return MusicDirectorEvents.None;
        _finaleLive = false;
        Restack();
        return MusicDirectorEvents.FinaleFinished;
    }

    private void StepGains(float dt)
    {
        var top = Top;
        var scripted = TopScripted();
        bool finale = ActiveFinale() is not null;
        float exploreTarget = top is null ? (Fighting ? 0f : 1f) : ReferenceEquals(top, Ambient) ? 1f : 0f;
        float combatTarget = Fighting && top is not null && ReferenceEquals(top, CombatType) ? 1f : 0f;
        float scriptedTarget = !finale && scripted is not null && ReferenceEquals(top, scripted) ? 1f : 0f;
        float finaleTarget = finale ? 1f : 0f;
        ExploreGain = Move(ExploreGain, exploreTarget, dt, FadeOf(Ambient));
        CombatGain = Move(CombatGain, combatTarget, dt, FadeOf(CombatType));
        ScriptedGain = Move(ScriptedGain, scriptedTarget, dt, FadeOf(scripted));
        FinaleGain = Move(FinaleGain, finaleTarget, dt, FadeOf(_finale));
    }

    private void Restack()
    {
        _stack.Clear();
        if (Ambient is not null) _stack.Add(Ambient);
        if (CombatType is not null && !Contains(_stack, CombatType.Key)) _stack.Add(CombatType);
        foreach (var type in _scripted)
            if (!Contains(_stack, type.Key)) _stack.Add(type);
        if (_finale is not null && !Contains(_stack, _finale.Key)) _stack.Add(_finale);
        _stack.Sort(ComparePriority);
    }

    private MusicTypeFacts? TopScripted()
    {
        MusicTypeFacts? top = null;
        foreach (var type in _scripted)
            if (Unblocked(type) is not null && (top is null || type.Priority < top.Priority)) top = type;
        return top;
    }

    private MusicTypeFacts? ActiveFinale() => _finaleLive ? Unblocked(_finale) : null;

    private MusicTypeFacts? Unblocked(MusicTypeFacts? type) => type is null || _blocked.ContainsKey(type.Key) ? null : type;

    private static float FadeOf(MusicTypeFacts? type) => type is { CutsIn: false } ? type.FadeDurationSeconds : 0f;

    private bool IsScripted(MusicTypeFacts? type) => type is not null && ReferenceEquals(TopScripted(), type);

    private static MusicTypeFacts? Outranking(MusicTypeFacts? held, MusicTypeFacts? other) =>
        other is not null && (held is null || other.Priority < held.Priority) ? other : held;

    private bool ContainsFinale(MusicTypeFacts type) => ReferenceEquals(ActiveFinale(), type);

    private static int ComparePriority(MusicTypeFacts left, MusicTypeFacts right)
    {
        int byPriority = left.Priority.CompareTo(right.Priority);
        return byPriority != 0 ? byPriority : string.Compare(left.Key, right.Key, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Contains(List<MusicTypeFacts> stack, string key)
    {
        foreach (var type in stack)
            if (Same(type, key)) return true;
        return false;
    }

    private static bool Same(MusicTypeFacts type, string key) =>
        string.Equals(type.Key, key, StringComparison.OrdinalIgnoreCase);

    private static float FinaleDuration(MusicTypeFacts type)
    {
        float duration = 0f;
        foreach (var track in type.Tracks)
            if (track.DurationSeconds > duration) duration = track.DurationSeconds;
        return duration;
    }

    public static float Move(float value, float target, float dt, float fadeSeconds)
    {
        if (fadeSeconds <= 0 || !float.IsFinite(fadeSeconds)) return target;
        if (dt <= 0) return value;
        float step = dt / fadeSeconds;
        return target > value ? Math.Min(target, value + step) : Math.Max(target, value - step);
    }
}

[Flags]
public enum MusicDirectorEvents
{
    None = 0,
    CombatStarted = 1 << 0,
    CombatEnded = 1 << 1,
    FinaleFinished = 1 << 2,
}
