using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Dialogue;

public enum BarkKind
{
    Greeting,
    Goodbye,
    Combat,
    Idle,
    Proximity,
    Intruder,
    Pain,
    Death,
    Speech,
}

public static class BarkKindRules
{
    public const string GreetingCode = "GREE";
    public const string HelloCode = "HELO";
    public const string GoodbyeCode = "GBYE";
    public const string CombatCode = "NOTC";
    public const string PainCode = "HIT_";
    public const string DeathCode = "DETH";
    public const string IdleCode = "IDLE";

    public static string CodeFor(BarkKind kind) => kind switch
    {
        BarkKind.Greeting => GreetingCode,
        BarkKind.Goodbye => GoodbyeCode,
        BarkKind.Combat => CombatCode,
        BarkKind.Idle => IdleCode,
        BarkKind.Proximity => HelloCode,
        BarkKind.Intruder => HelloCode,
        BarkKind.Pain => PainCode,
        BarkKind.Death => DeathCode,
        BarkKind.Speech => SpeechAim.Code ?? string.Empty,
        _ => HelloCode,
    };

    public static bool IsShout(BarkKind kind) => kind is BarkKind.Combat or BarkKind.Pain or BarkKind.Death or BarkKind.Speech;

    public static bool IsShoutCode(string? code) => code is CombatCode or PainCode or DeathCode;

    public static BarkKind KindForCode(string? code) => code switch
    {
        GoodbyeCode => BarkKind.Goodbye,
        CombatCode => BarkKind.Combat,
        PainCode => BarkKind.Pain,
        DeathCode => BarkKind.Death,
        IdleCode => BarkKind.Idle,
        GreetingCode => BarkKind.Greeting,
        _ => BarkKind.Greeting,
    };
}

public sealed record DialogueCameraSettings(
    float LookHeight = 1.35f,
    float NpcSide = 0.38f,
    float NpcBack = 0.55f,
    float NpcHeight = 0.18f,
    float PlayerSide = 0.38f,
    float PlayerBack = 0.55f,
    float PlayerHeight = 0.18f,
    float FovDeg = 65f,
    float MaxDistance = 5f,
    float ProximityRange = 0f,
    float IdleRange = 0f,
    float GreetingCooldown = 0f,
    float CombatCooldown = 10f,
    float ExclusiveGreetingCooldown = 0f,
    float IdleChatterPause = 0f,
    bool Enabled = true)
{
    public const string EnabledSetting = "bDialogueCameraEnable:Interface";
    public const string ProximityRangeSetting = "fAIMinGreetingDistance";
    public const string IdleRangeSetting = "fAIIdleChatterDistance";
    public const string GreetingCooldownSetting = "fAIGreetingTimer";
    public const string ExclusiveGreetingCooldownSetting = "fAIExclusiveGreetingTimer";
    public const string IdleChatterPauseSetting = "fTimeBetweenIdleChatter";

    public static DialogueCameraSettings Default { get; } = new();

    public float LookHeightValue => Safe(LookHeight, Default.LookHeight, 0.2f, 2.4f);
    public float NpcSideValue => Safe(NpcSide, Default.NpcSide, 0f, 2f);
    public float NpcBackValue => Safe(NpcBack, Default.NpcBack, 0f, 3f);
    public float NpcHeightValue => Safe(NpcHeight, Default.NpcHeight, -0.5f, 1f);
    public float PlayerSideValue => Safe(PlayerSide, Default.PlayerSide, 0f, 2f);
    public float PlayerBackValue => Safe(PlayerBack, Default.PlayerBack, 0f, 3f);
    public float PlayerHeightValue => Safe(PlayerHeight, Default.PlayerHeight, -0.5f, 1f);
    public float FovDegValue => Safe(FovDeg, Default.FovDeg, 30f, 120f);
    public float MaxDistanceValue => Safe(MaxDistance, Default.MaxDistance, 1f, 20f);
    public float ProximityRangeValue => ProximityRange <= 0f ? 0f : Safe(ProximityRange, Default.ProximityRange, 0.5f, 30f);
    public float IdleRangeValue => IdleRange <= 0f ? 0f : Safe(IdleRange, Default.IdleRange, 0.5f, 40f);
    public float GreetingCooldownValue => Safe(GreetingCooldown, Default.GreetingCooldown, 0f, 3600f);
    public float CombatCooldownValue => Safe(CombatCooldown, Default.CombatCooldown, 0f, 600f);
    public float ExclusiveGreetingCooldownValue => Safe(ExclusiveGreetingCooldown, Default.ExclusiveGreetingCooldown, 0f, 600f);
    public float IdleChatterPauseValue => Safe(IdleChatterPause, Default.IdleChatterPause, 0f, 600f);

    public float CooldownFor(BarkKind kind) => kind switch
    {
        BarkKind.Combat => CombatCooldownValue,
        BarkKind.Pain => CombatCooldownValue,
        BarkKind.Idle => 0f,
        BarkKind.Death => 0f,
        _ => GreetingCooldownValue,
    };

    public static DialogueCameraSettings Read(Func<string, double?> setting)
    {
        if (setting is null) return Default;
        var d = Default;
        return new DialogueCameraSettings(
            ProximityRange: Pick(setting, ProximityRangeSetting, d.ProximityRange * WorldScale.Fo4UnitsPerMeter) / WorldScale.Fo4UnitsPerMeter,
            IdleRange: Pick(setting, IdleRangeSetting, d.IdleRange * WorldScale.Fo4UnitsPerMeter) / WorldScale.Fo4UnitsPerMeter,
            GreetingCooldown: Pick(setting, GreetingCooldownSetting, d.GreetingCooldown),
            ExclusiveGreetingCooldown: Pick(setting, ExclusiveGreetingCooldownSetting, d.ExclusiveGreetingCooldown),
            IdleChatterPause: Pick(setting, IdleChatterPauseSetting, d.IdleChatterPause),
            Enabled: Pick(setting, EnabledSetting, 1f) != 0f);
    }

    private static float Pick(Func<string, double?> setting, string name, float fallback)
    {
        double? value;
        try { value = setting(name); }
        catch (Exception) { return fallback; }
        return value is { } read && double.IsFinite(read) ? (float)read : fallback;
    }

    private static float Safe(float value, float fallback, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public readonly record struct DialogueCameraShot(
    float Side,
    float Height,
    float Back,
    float LookHeight,
    float FovDeg,
    bool LookAtPlayer,
    bool Exit)
{
    public static DialogueCameraShot Frontal(float lookHeight = 1.35f, float fovDeg = 65f) =>
        new(0f, 0f, 0f, lookHeight, fovDeg, false, false);

    public static DialogueCameraShot Exited => new(0f, 0f, 0f, 0f, 0f, false, true);
}

public static class DialogueCameraPlanner
{
    public const float MinShotDistance = 0.9f;

    public static DialogueCameraShot Plan(DialogueCameraSettings? settings, bool playerSpeaking, float distance)
    {
        var s = settings ?? DialogueCameraSettings.Default;
        if (!WithinRange(s, distance))
            return DialogueCameraShot.Exited;
        if (distance < MinShotDistance)
            return DialogueCameraShot.Frontal(s.LookHeightValue, s.FovDegValue);
        return playerSpeaking
            ? new DialogueCameraShot(s.PlayerSideValue, s.PlayerHeightValue, s.PlayerBackValue, s.LookHeightValue, s.FovDegValue, true, false)
            : new DialogueCameraShot(s.NpcSideValue, s.NpcHeightValue, s.NpcBackValue, s.LookHeightValue, s.FovDegValue, false, false);
    }

    public static bool WithinRange(DialogueCameraSettings? settings, float distance)
    {
        var s = settings ?? DialogueCameraSettings.Default;
        return float.IsFinite(distance) && distance >= 0f && distance <= s.MaxDistanceValue;
    }
}

public sealed class BarkScheduler
{
    private readonly Dictionary<(string Reference, BarkKind Kind), double> _last = new();
    private readonly Dictionary<string, double> _chatterAt = new(StringComparer.OrdinalIgnoreCase);
    private double _greetingLockedUntil;
    private double _chatterQuietUntil;
    private DialogueCameraSettings _settings;

    public BarkScheduler(DialogueCameraSettings? settings = null)
    {
        _settings = settings ?? DialogueCameraSettings.Default;
    }

    public DialogueCameraSettings Settings => _settings;

    public void UseSettings(DialogueCameraSettings settings)
    {
        _settings = settings ?? DialogueCameraSettings.Default;
    }

    public bool TryTake(string? reference, BarkKind kind, double nowSeconds)
    {
        if (string.IsNullOrEmpty(reference) || !double.IsFinite(nowSeconds) || nowSeconds < 0)
            return false;
        var key = (reference.ToUpperInvariant(), kind);
        if (_last.TryGetValue(key, out var last) && nowSeconds - last < _settings.CooldownFor(kind))
            return false;
        if (kind == BarkKind.Proximity)
        {
            if (nowSeconds < _greetingLockedUntil) return false;
            _greetingLockedUntil = nowSeconds + _settings.ExclusiveGreetingCooldownValue;
        }
        _last[key] = nowSeconds;
        return true;
    }

    public bool TryChatter(string? reference, double nowSeconds, Func<(float Min, float Max)> times, double roll, Func<bool> speak)
    {
        if (string.IsNullOrEmpty(reference) || !double.IsFinite(nowSeconds) || nowSeconds < _chatterQuietUntil
            || _chatterAt.TryGetValue(reference, out var due) && nowSeconds < due)
            return false;
        var (min, max) = times();
        _chatterAt[reference] = nowSeconds + min + Math.Max(0f, max - min) * roll;
        if (!speak()) return false;
        _chatterQuietUntil = nowSeconds + _settings.IdleChatterPauseValue;
        return true;
    }

    public void Cancel(string? reference, BarkKind kind)
    {
        if (string.IsNullOrEmpty(reference)) return;
        _last.Remove((reference.ToUpperInvariant(), kind));
        if (kind == BarkKind.Proximity) _greetingLockedUntil = 0;
    }

    public void Reset(string? reference = null)
    {
        if (string.IsNullOrEmpty(reference))
        {
            _last.Clear();
            _chatterAt.Clear();
            _greetingLockedUntil = _chatterQuietUntil = 0;
            return;
        }
        _chatterAt.Remove(reference);
        var normalized = reference.ToUpperInvariant();
        var keys = new List<(string Reference, BarkKind Kind)>();
        foreach (var key in _last.Keys)
        {
            if (key.Reference == normalized)
                keys.Add(key);
        }
        foreach (var key in keys)
            _last.Remove(key);
    }
}
