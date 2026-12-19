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
        _ => HelloCode,
    };

    public static bool IsShout(BarkKind kind) => kind is BarkKind.Combat or BarkKind.Pain or BarkKind.Death;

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
    float ProximityRange = 6f,
    float IdleRange = 12f,
    float GreetingCooldown = 20f,
    float GoodbyeCooldown = 20f,
    float CombatCooldown = 10f,
    float IdleCooldown = 60f,
    float ProximityCooldown = 30f)
{
    public const string LookHeightSetting = "fDialogueCameraHeight";
    public const string NpcSideSetting = "fDialogueCameraAngledWidth";
    public const string NpcBackSetting = "fDialogueCameraFrontWidth";
    public const string NpcHeightSetting = "fDialogueCameraAngledHeight";
    public const string PlayerSideSetting = "fDialogueCameraSideWidth";
    public const string PlayerBackSetting = "fDialogueCameraShortWidth";
    public const string PlayerHeightSetting = "fDialogueCameraSideHeight";
    public const string FovSetting = "fDialogueCameraFOV";
    public const string MaxDistanceSetting = "fDialogueCameraMaxDistance";
    public const string MaxDistanceIntSetting = "iDialogueCameraMaxDistance";
    public const string ProximityRangeSetting = "fAIMinGreetingDistance";
    public const string IdleRangeSetting = "fBarkIdleDistance";
    public const string GreetingCooldownSetting = "fAIGreetingTimer";
    public const string GoodbyeCooldownSetting = "fBarkGoodbyeCooldown";
    public const string CombatCooldownSetting = "fBarkCombatCooldown";
    public const string IdleCooldownSetting = "fBarkIdleCooldown";
    public const string ProximityCooldownSetting = "fBarkProximityCooldown";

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
    public float IdleRangeValue => Safe(IdleRange, Default.IdleRange, 0.5f, 40f);
    public float GreetingCooldownValue => Safe(GreetingCooldown, Default.GreetingCooldown, 0f, 3600f);
    public float GoodbyeCooldownValue => Safe(GoodbyeCooldown, Default.GoodbyeCooldown, 0f, 3600f);
    public float CombatCooldownValue => Safe(CombatCooldown, Default.CombatCooldown, 0f, 600f);
    public float IdleCooldownValue => Safe(IdleCooldown, Default.IdleCooldown, 0f, 3600f);
    public float ProximityCooldownValue => Safe(ProximityCooldown, Default.ProximityCooldown, 0f, 3600f);

    public float CooldownFor(BarkKind kind) => kind switch
    {
        BarkKind.Greeting => GreetingCooldownValue,
        BarkKind.Goodbye => GoodbyeCooldownValue,
        BarkKind.Combat => CombatCooldownValue,
        BarkKind.Idle => IdleCooldownValue,
        BarkKind.Proximity => ProximityCooldownValue,
        BarkKind.Intruder => GreetingCooldownValue,
        BarkKind.Pain => CombatCooldownValue,
        BarkKind.Death => 0f,
        _ => GreetingCooldownValue,
    };

    public static DialogueCameraSettings Read(Func<string, double?> setting)
    {
        if (setting is null) return Default;
        var d = Default;
        return new DialogueCameraSettings(
            Pick(setting, [LookHeightSetting, "fDialogueCameraLookHeight"], d.LookHeight),
            Pick(setting, [NpcSideSetting, "fDialogueCameraWidth"], d.NpcSide),
            Pick(setting, [NpcBackSetting, "fDialogueCameraDistance"], d.NpcBack),
            Pick(setting, [NpcHeightSetting], d.NpcHeight),
            Pick(setting, [PlayerSideSetting, NpcSideSetting], d.PlayerSide),
            Pick(setting, [PlayerBackSetting, NpcBackSetting], d.PlayerBack),
            Pick(setting, [PlayerHeightSetting, NpcHeightSetting], d.PlayerHeight),
            Pick(setting, [FovSetting, "fDialogueCameraFov"], d.FovDeg),
            Pick(setting, [MaxDistanceSetting, MaxDistanceIntSetting, "fTalkDistance"], d.MaxDistance),
            Pick(setting, [ProximityRangeSetting], d.ProximityRange * WorldScale.Fo4UnitsPerMeter) / WorldScale.Fo4UnitsPerMeter,
            Pick(setting, [IdleRangeSetting], d.IdleRange),
            Pick(setting, [GreetingCooldownSetting], d.GreetingCooldown),
            Pick(setting, [GoodbyeCooldownSetting, "fGoodbyeCooldown"], d.GoodbyeCooldown),
            Pick(setting, [CombatCooldownSetting, "fCombatBarkCooldown"], d.CombatCooldown),
            Pick(setting, [IdleCooldownSetting, "fIdleBarkCooldown"], d.IdleCooldown),
            Pick(setting, [ProximityCooldownSetting], d.ProximityCooldown));
    }

    private static float Pick(Func<string, double?> setting, string[] names, float fallback)
    {
        foreach (var name in names)
        {
            double? value;
            try { value = setting(name); }
            catch (Exception) { continue; }
            if (value is { } read && double.IsFinite(read))
                return (float)read;
        }
        return fallback;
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
        _last[key] = nowSeconds;
        return true;
    }

    public void Cancel(string? reference, BarkKind kind)
    {
        if (string.IsNullOrEmpty(reference)) return;
        _last.Remove((reference.ToUpperInvariant(), kind));
    }

    public void Reset(string? reference = null)
    {
        if (string.IsNullOrEmpty(reference))
        {
            _last.Clear();
            return;
        }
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
