using System;
using System.Collections.Generic;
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
    private static readonly List<string> _playerEffectsScratch = [];
    private static readonly Func<string, string?> _imadLookup = modifier => _triggerRecords?.ImadOfMagicEffect(modifier);
    private static double _lastHealthForHit = double.NaN;
    private static double _lastRadsForHit = double.NaN;
    private static ulong _lastTriggerSyncUsec;
    private static double _triggerSyncAccum = TriggerSyncInterval;
    private static PapyrusRuntime? _cachedRuntime;
    private static ActiveMagicEffects? _subscribedEffects;
    private static bool _effectsDirty = true;
    private const double TriggerSyncInterval = 1.0 / 60.0;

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
        ulong nowUsec = Time.GetTicksUsec();
        if (_lastTriggerSyncUsec != 0 && nowUsec >= _lastTriggerSyncUsec)
            _triggerSyncAccum += (nowUsec - _lastTriggerSyncUsec) * 1e-6;
        _lastTriggerSyncUsec = nowUsec;
        double prevHealth = _lastHealthForHit;
        double curHealth = vitals.Health;
        double prevRads = _lastRadsForHit;
        double curRads = vitals.Rads;
        _lastHealthForHit = curHealth;
        _lastRadsForHit = curRads;
        bool tookHit = double.IsFinite(prevHealth) && vitals.MaxHealth > 0 && curHealth < prevHealth;
        bool tookRads = double.IsFinite(prevRads) && curRads > prevRads;
        if (!tookHit && !tookRads && !_effectsDirty && _triggerSyncAccum < TriggerSyncInterval) return;
        _triggerSyncAccum = 0.0;
        var sync = TriggerSync();
        if (sync is null) return;
        if (tookHit)
            sync.OnPlayerHit((prevHealth - curHealth) / vitals.MaxHealth, scaleBySeverity: true);
        if (tookRads)
            sync.OnRadiationGain(curRads - prevRads);
        sync.SyncConcussion(PlayerLimbs.Current.IsCrippled(OpenCommonwealth.Services.Ui.PipBoy.LimbKind.Head));
        sync.SyncVitals(vitals);
        SyncActiveChemEffects(sync);
    }

    private static void SyncActiveChemEffects(ImageSpaceTriggerSync sync)
    {
        var runtime = ResolveRuntime();
        if (runtime is null) return;
        EnsureEffectsSubscription(runtime.ActiveMagicEffects);
        if (!_effectsDirty) return;
        _effectsDirty = false;
        var effects = LivePlayerMagicEffects(runtime);
        sync.SyncActiveEffects(PlayerIdentity.PlayerRefKey, effects, _imadLookup);
    }

    private static PapyrusRuntime? ResolveRuntime()
    {
        if (_cachedRuntime is { } cached && GodotObject.IsInstanceValid(cached) && cached.IsInsideTree())
            return cached;
        _cachedRuntime = null;
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }) return null;
        _cachedRuntime = PapyrusRuntime.Find(root);
        return _cachedRuntime;
    }

    private static void EnsureEffectsSubscription(ActiveMagicEffects effects)
    {
        if (ReferenceEquals(_subscribedEffects, effects)) return;
        if (_subscribedEffects is not null) _subscribedEffects.Changed -= OnEffectsChanged;
        _subscribedEffects = effects;
        _subscribedEffects.Changed += OnEffectsChanged;
        _effectsDirty = true;
    }

    private static void OnEffectsChanged(string target, string effect) => _effectsDirty = true;

    private static IReadOnlyList<string> LivePlayerMagicEffects(PapyrusRuntime runtime)
    {
        if (runtime.ActiveMagicEffects.Count == 0) return Array.Empty<string>();
        var active = runtime.ActiveMagicEffects.Capture();
        _playerEffectsScratch.Clear();
        for (int i = 0; i < active.Count; i++)
        {
            var effect = active[i];
            if (string.Equals(effect.Target, SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(effect.Target, LiveStateStore.PlayerKey, StringComparison.OrdinalIgnoreCase))
                _playerEffectsScratch.Add(effect.Effect);
        }
        return _playerEffectsScratch;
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

    internal static void SyncVatsTargeting(bool active, double fadeSeconds = 0.2) =>
        TriggerSync()?.SyncVatsTargeting(active, fadeSeconds);

    internal static void SyncConcussion(bool headCrippled) =>
        TriggerSync()?.SyncConcussion(headCrippled);

    public static void ResetOnRecordsAccepted()
    {
        Modifiers.ModifierResolver ??= ResolveImageSpaceModifier;
        Modifiers.ClearResolvedProfiles();
        _triggerSync?.Clear();
        _triggerSync = null;
        _triggerRecords = null;
        _lastHealthForHit = double.NaN;
        _lastRadsForHit = double.NaN;
        _lastTriggerSyncUsec = 0;
        _triggerSyncAccum = TriggerSyncInterval;
        _cachedRuntime = null;
        if (_subscribedEffects is not null)
        {
            _subscribedEffects.Changed -= OnEffectsChanged;
            _subscribedEffects = null;
        }
        _effectsDirty = true;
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
