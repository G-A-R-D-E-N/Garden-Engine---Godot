using System;
using System.Collections.Generic;
using System.Threading;

namespace OpenCommonwealth.Core;

public enum MenuModalMode
{
    None,
    PauseWorld,
    Overlay,
    SystemModal,
}

[Flags]
public enum InputLayerFlags
{
    None = 0,
    Movement = 1 << 0,
    Fighting = 1 << 1,
    CamSwitch = 1 << 2,
    Looking = 1 << 3,
    Sneaking = 1 << 4,
    Menu = 1 << 5,
    Activate = 1 << 6,
    JournalTabs = 1 << 7,
    Vats = 1 << 8,
    Favorites = 1 << 9,
    FastTravel = 1 << 10,
    Running = 1 << 11,
    Sprinting = 1 << 12,
    ZKey = 1 << 13,
    All = ~0,
}

public readonly record struct AudioPlayHandle(long InstanceId)
{
    public static AudioPlayHandle Invalid => new(0);

    public bool IsValid => InstanceId > 0;
}

public interface IInputLayerService
{
    int CreateLayer(InputLayerFlags disabledFlags, string ownerTag);
    bool ReleaseLayer(int layerId);
    bool SetLayerFlags(int layerId, InputLayerFlags disabledFlags);
    bool IsControlEnabled(InputLayerFlags control);
    InputLayerFlags GetEffectiveDisabledFlags();
    bool SetCameraSwitchEnabled(int layerId, bool enabled);
    bool SetPlayerMovementEnabled(int layerId, bool enabled);
    bool SetLayerControlEnabled(int layerId, InputLayerFlags control, bool enabled) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.SetLayerControlEnabled", "the service cannot change one control on a layer that may be missing", RefusalReason.MissingService);
    bool IsLayerControlEnabled(int layerId, InputLayerFlags control) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.IsLayerControlEnabled", "the service cannot read one control of a layer", RefusalReason.MissingService);
    bool SetPlayerControlsEnabled(InputLayerFlags controls, bool enabled) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.SetPlayerControlsEnabled", "the service has no game wide control layer", RefusalReason.MissingService);
    bool SetFirstPersonGeometryShown(bool shown) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.SetFirstPersonGeometryShown", "the service cannot show or hide first person geometry", RefusalReason.MissingService);
    bool ShakeCamera(double strength, double duration) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.ShakeCamera", "the service has no camera shake hook", RefusalReason.MissingService);
    bool ForceFirstPerson() => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.ForceFirstPerson", "the service has no first person camera hook", RefusalReason.MissingService);
    bool ForceThirdPerson() => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInputLayerService.ForceThirdPerson", "the service has no third person camera hook", RefusalReason.MissingService);
    bool SetFastTravelEnabled(bool enabled);
    bool IsFastTravelEnabled();
    void ClearAllLayers();
}

public interface IAudioVisualService
{
    AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null);
    bool StopSound(AudioPlayHandle handle);
    bool SetSoundVolume(AudioPlayHandle handle, float volume) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IAudioVisualService.SetSoundVolume", "the service cannot change the volume of a playing sound", RefusalReason.MissingService);
    OpenCommonwealth.Services.Audio.RadioBroadcaster PlayerRadio => OpenCommonwealth.Services.Audio.RadioBroadcaster.Shared;
    double? ListenerDistanceTo(string refKey) => null;
    void LoadRadioStations() { }
    bool SetMusicTypeActive(string musicTypeKey, bool active);
    bool SetRadioStationActive(string radioRefKey, bool active);
    bool IsRadioStationActive(string radioRefKey);
    bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0);
    bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IAudioVisualService.CrossFadeImageSpaceModifier", "the service cannot start a crossfade of any length", RefusalReason.MissingService);
    bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0);
    bool RemoveImageSpaceModifier(string imodKey);
    bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0);
    bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF);
    bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded) =>
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "IAudioVisualService.TriggerScreenFade",
            "the service cannot schedule a delayed or held screen fade", RefusalReason.MissingService);
    bool SetSoundSnapshotActive(string snapshotKey, bool active) => false;
    bool SetSoundCategoryActive(string categoryKey, bool active) => false;
    EffectShaderPlan? PlanEffectShader(string effectShaderKey, double durationSeconds) => null;
    bool ApplyEffectShader(string targetRefKey, EffectShaderPlan plan) => false;
    bool RemoveEffectShader(string targetRefKey, string effectShaderKey) => false;
    bool DispatchMagicEffectArt(MagicEffectDispatchEvent dispatch) => false;
    bool PlayParticleEffect(ParticleEffectEvent playback) => false;
    void AdvanceVisualEffects(double deltaSeconds) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IAudioVisualService.AdvanceVisualEffects", "the service has no visual effect clock", RefusalReason.MissingService);
    int ActiveEffectShaders => 0;
    int ActiveParticleEffects => 0;
}

public enum MagicEffectArtStage
{
    Casting,
    Hit,
    Enchant,
    Burst,
}

public sealed record EffectShaderParameters(
    double BaseColorScale,
    double FalloffStartAngle,
    double FalloffStopAngle,
    double FalloffStartOpacity,
    double FalloffStopOpacity,
    double SoftDepth,
    double EmissiveMultiple,
    uint Flags,
    double FillRed = 1.0,
    double FillGreen = 1.0,
    double FillBlue = 1.0,
    double FillAlpha = 1.0,
    double EdgeRed = 0.0,
    double EdgeGreen = 0.0,
    double EdgeBlue = 0.0,
    double EdgeAlpha = 1.0,
    double EmissiveRed = 0.0,
    double EmissiveGreen = 0.0,
    double EmissiveBlue = 0.0,
    double Alpha = 1.0)
{
    public static EffectShaderParameters Identity => new(1.0, 1.0, 1.0, 1.0, 1.0, 0.0, 0.0, 0u);
}

public sealed record EffectShaderPlan(
    string EffectShaderKey,
    EffectShaderParameters Parameters,
    double DurationSeconds,
    double FadeInSeconds,
    double FadeOutSeconds,
    bool RemoveOnExpire)
{
    public string? FillTexture { get; init; }

    public string? HolesTexture { get; init; }

    public double EdgeFalloff { get; init; } = 1.0;

    public double HolesAlphaTestThreshold { get; init; }

    public double PersistentAlphaRatio { get; init; } = 1.0;

    public float FadeFactorAt(double ageSeconds)
    {
        if (!double.IsFinite(ageSeconds) || ageSeconds < 0.0) return 1f;
        double fade = 1.0;
        if (FadeInSeconds > 0.0 && double.IsFinite(FadeInSeconds) && ageSeconds < FadeInSeconds)
            fade = Math.Min(fade, Math.Clamp(ageSeconds / FadeInSeconds, 0.0, 1.0));
        if (double.IsFinite(DurationSeconds) && DurationSeconds > 0.0 && FadeOutSeconds > 0.0 && double.IsFinite(FadeOutSeconds))
        {
            double remaining = DurationSeconds - ageSeconds;
            if (remaining <= 0.0) return 0f;
            if (remaining < FadeOutSeconds)
                fade = Math.Min(fade, Math.Clamp(remaining / FadeOutSeconds, 0.0, 1.0));
        }
        return (float)Math.Clamp(fade, 0.0, 1.0);
    }
}

public sealed record MagicEffectDispatchEvent(
    MagicEffectArtStage Stage,
    string MagicEffectKey,
    string? SourceRefKey,
    string? TargetRefKey,
    EngineVector3 Position,
    EngineVector3 Direction,
    double Magnitude,
    double DurationSeconds);

public sealed record ParticleEffectEvent(
    string ModelPath,
    string SourceRecordKey,
    string? TargetRefKey,
    EngineVector3 Position,
    EngineVector3 Direction,
    double DurationSeconds);

public interface IUiMenuService
{
    bool IsInMenuMode();
    bool IsMenuOpen(string menuName);
    bool OpenMenu(string menuName);
    bool CloseMenu(string menuName);
    MenuModalMode GetActiveModalMode();
    void ShowNotification(string text);
    void ShowMessageBox(string text);
    void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default);
    void ShowTerminalText(string text);
    bool ShowPipboyPlugin() => false;
    bool ShowPipboyBootSequence() => false;
    EngineValue GetMenuValue(string menuName, string memberPath);
    void SetMenuValue(string menuName, string memberPath, EngineValue value);
    EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments);
}
