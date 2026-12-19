using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PlayImageSpaceHost
{
    private static int _imadSessionId = -1;
    private static ImageSpaceTriggerSync? _triggerSync;
    private static RecordImageSpaceTriggers? _triggerRecords;
    private static double _lastHealthForHit = double.NaN;

    static PlayImageSpaceHost()
    {
        ImageSpaceModifierBlender.Current.ModifierResolver ??= ResolveImageSpaceModifier;
    }

    public static ImageSpaceModifierBlender Modifiers => ImageSpaceModifierBlender.Current;

    public static ImageSpaceBlendState ActiveBlend
    {
        get
        {
            RefreshSession();
            return Modifiers.Evaluate();
        }
    }

    public static void Tick(double delta)
    {
        Modifiers.Tick(delta);
        SyncPlayerTriggers();
    }

    private static void SyncPlayerTriggers()
    {
        var vitals = PlayerHealth.Current;
        if (vitals is null) return;
        var sync = TriggerSync();
        if (sync is null) return;
        if (double.IsFinite(_lastHealthForHit) && vitals.MaxHealth > 0 && vitals.Health < _lastHealthForHit)
            sync.OnPlayerHit((_lastHealthForHit - vitals.Health) / vitals.MaxHealth);
        _lastHealthForHit = vitals.Health;
        sync.SyncVitals(vitals);
        SyncActiveChemEffects(sync);
    }

    private static void SyncActiveChemEffects(ImageSpaceTriggerSync sync)
    {
        var effects = LivePlayerMagicEffects();
        if (effects is null) return;
        sync.SyncActiveEffects(PlayerIdentity.PlayerRefKey, effects, modifier =>
            _triggerRecords?.ImadOfMagicEffect(modifier));
    }

    private static string[]? LivePlayerMagicEffects()
    {
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }) return null;
        if (!root.HasMeta(PapyrusRuntimeLifecycle.RuntimeKey)) return null;
        if (root.GetMeta(PapyrusRuntimeLifecycle.RuntimeKey).AsGodotObject() is not PapyrusRuntime runtime) return null;
        if (!GodotObject.IsInstanceValid(runtime)) return null;
        return runtime.ActiveMagicEffects.Capture()
            .Where(effect => string.Equals(effect.Target, SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(effect.Target, LiveStateStore.PlayerKey, StringComparison.OrdinalIgnoreCase))
            .Select(effect => effect.Effect)
            .ToArray();
    }

    private static ImageSpaceTriggerSync? TriggerSync()
    {
        if (_triggerSync is not null) return _triggerSync;
        return PlayRecordAccess.TryReadActiveRecords(
            records => new RecordImageSpaceTriggers(new RadicleRecordReader(records)),
            out var triggers,
            onError: ex => GD.PushWarning($"[IMAD] trigger records failed: {ex.Message}"))
            ? (_triggerSync = new ImageSpaceTriggerSync(Modifiers, _triggerRecords = triggers))
            : null;
    }

    public static void ResetOnRecordsAccepted()
    {
        Modifiers.ModifierResolver ??= ResolveImageSpaceModifier;
        Modifiers.ClearResolvedProfiles();
        _triggerSync?.Clear();
        _triggerSync = null;
        _triggerRecords = null;
        _lastHealthForHit = double.NaN;
        _imadSessionId = PlayRecordAccess.RecordSessionId;
    }

    public static void EnsureResolver() =>
        Modifiers.ModifierResolver ??= ResolveImageSpaceModifier;

    private static void RefreshSession()
    {
        if (PlayRecordAccess.RecordSessionId == _imadSessionId) return;
        _imadSessionId = PlayRecordAccess.RecordSessionId;
        Modifiers.ClearResolvedProfiles();
    }

    private const string ImageSpaceModifierSignature = "IMAD";

    private static Radicle.Interop.ImageSpaceModifier? ResolveImageSpaceModifier(string key)
    {
        if (!PlayRecordAccess.TryParseFormKey(key, out var formKey)) return null;
        return PlayRecordAccess.TryReadActiveRecords(records =>
            records.Winner(formKey) is { } record && string.Equals(records.Info(record).Signature, ImageSpaceModifierSignature, StringComparison.Ordinal)
                ? records.Environment.ImageSpaceModifier(record)
                : (Radicle.Interop.ImageSpaceModifier?)null, out var profile,
            onError: ex => GD.PrintErr($"[IMAD] {key}: failed to decode ImageSpaceModifier ({ex.GetType().Name}: {ex.Message})."))
            ? profile
            : null;
    }
}
