using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class UiAudioServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "PrecacheCharGen"),
        new("Game", "ForceDisableSSRGodraysDirLight"),
        new("Game", "ShakeController"),
        new("Weather", "EnableAmbientParticles"),
        new("Game", "EnablePipboyHDRMask"),
        new("Game", "ShowPipboyPlugin"),
        new("Game", "ShowPipboyBootSequence"),
        new("Game", "AddAchievement"),
        new("Game", "IncrementStat"),
        new("Game", "QueryStat"),
        new("SoundCategory", "Push"),
        new("SoundCategory", "Remove"),
        new("SoundCategorySnapshot", "Push"),
        new("SoundCategorySnapshot", "Remove"),
        new("Actor", "PlayIdleWithTarget"),
        new("ObjectReference", "MoveTo"),
        new("ObjectReference", "TranslateTo"),
        new("ObjectReference", "TranslateToRef"),
        new("ObjectReference", "SplineTranslateTo"),
        new("ObjectReference", "SplineTranslateToRef"),
        new("ObjectReference", "StopTranslation"),
        new("ObjectReference", "GetBaseObject"),
        new("Game", "DisablePlayerControls"),
        new("Game", "EnablePlayerControls"),
        new("Game", "ShowFirstPersonGeometry"),
        new("Game", "IsMovementControlsEnabled"),
        new("Game", "IsLookingControlsEnabled"),
        new("Game", "IsFightingControlsEnabled"),
        new("Game", "IsCamSwitchControlsEnabled"),
        new("Game", "IsSneakingControlsEnabled"),
        new("Game", "IsMenuControlsEnabled"),
        new("Game", "IsActivateControlsEnabled"),
        new("Game", "IsJournalControlsEnabled"),
        new("Game", "IsVATSControlsEnabled"),
        new("Game", "IsFavoritesControlsEnabled"),
        new("Game", "IsRunningControlsEnabled"),
        new("Game", "IsSprintingControlsEnabled"),
        new("InputEnableLayer", "DisablePlayerControls"),
        new("InputEnableLayer", "EnablePlayerControls"),
        new("InputEnableLayer", "DisableMovement"),
        new("InputEnableLayer", "IsMovementEnabled"),
        new("InputEnableLayer", "EnableFighting"),
        new("InputEnableLayer", "DisableFighting"),
        new("InputEnableLayer", "IsFightingEnabled"),
        new("InputEnableLayer", "DisableCamSwitch"),
        new("InputEnableLayer", "IsCamSwitchEnabled"),
        new("InputEnableLayer", "EnableLooking"),
        new("InputEnableLayer", "DisableLooking"),
        new("InputEnableLayer", "IsLookingEnabled"),
        new("InputEnableLayer", "EnableSneaking"),
        new("InputEnableLayer", "DisableSneaking"),
        new("InputEnableLayer", "IsSneakingEnabled"),
        new("InputEnableLayer", "EnableMenu"),
        new("InputEnableLayer", "DisableMenu"),
        new("InputEnableLayer", "IsMenuEnabled"),
        new("InputEnableLayer", "EnableActivate"),
        new("InputEnableLayer", "DisableActivate"),
        new("InputEnableLayer", "IsActivateEnabled"),
        new("InputEnableLayer", "EnableJournal"),
        new("InputEnableLayer", "DisableJournal"),
        new("InputEnableLayer", "IsJournalEnabled"),
        new("InputEnableLayer", "EnableJournalTabs"),
        new("InputEnableLayer", "IsJournalTabsEnabled"),
        new("InputEnableLayer", "EnableVATS"),
        new("InputEnableLayer", "DisableVATS"),
        new("InputEnableLayer", "IsVATSEnabled"),
        new("InputEnableLayer", "EnableFavorites"),
        new("InputEnableLayer", "DisableFavorites"),
        new("InputEnableLayer", "IsFavoritesEnabled"),
        new("InputEnableLayer", "EnableRunning"),
        new("InputEnableLayer", "DisableRunning"),
        new("InputEnableLayer", "IsRunningEnabled"),
        new("InputEnableLayer", "EnableSprinting"),
        new("InputEnableLayer", "DisableSprinting"),
        new("InputEnableLayer", "IsSprintingEnabled"),
        new("InputEnableLayer", "EnableZKey"),
        new("InputEnableLayer", "DisableZKey"),
        new("InputEnableLayer", "IsZKeyEnabled"),
        new("Game", "ShakeCamera"),
        new("Game", "ForceFirstPerson"),
        new("Game", "ForceThirdPerson"),
    };

    private const string LayerPrefix = "InputEnableLayer:";

    private static readonly InputLayerFlags[] MaskOrder =
    {
        InputLayerFlags.Movement, InputLayerFlags.Fighting, InputLayerFlags.CamSwitch, InputLayerFlags.Looking, InputLayerFlags.Sneaking,
        InputLayerFlags.Menu, InputLayerFlags.Activate, InputLayerFlags.JournalTabs, InputLayerFlags.Vats, InputLayerFlags.Favorites,
        InputLayerFlags.Running,
    };

    [PapyrusNative("Game", "PrecacheCharGen", IsGlobal = true)]
    public static void PrecacheCharGen(IScriptHostStateService state) => Sink(state, "Game.PrecacheCharGen");

    [PapyrusNative("Game", "ForceDisableSSRGodraysDirLight", IsGlobal = true)]
    public static void ForceDisableSsrGodraysDirLight(IScriptHostStateService state) => Sink(state, "Game.ForceDisableSSRGodraysDirLight");

    [PapyrusNative("Game", "ShakeController", IsGlobal = true)]
    public static void ShakeController(IScriptHostStateService state) => Sink(state, "Game.ShakeController");

    [PapyrusNative("Weather", "EnableAmbientParticles", IsGlobal = true)]
    public static void EnableAmbientParticles(IScriptHostStateService state) => Sink(state, "Weather.EnableAmbientParticles");

    [PapyrusNative("Game", "EnablePipboyHDRMask", IsGlobal = true)]
    public static void EnablePipboyHdrMask(IScriptHostStateService state) => Sink(state, "Game.EnablePipboyHDRMask");

    [PapyrusNative("Game", "ShowPipboyPlugin", IsGlobal = true)]
    public static void ShowPipboyPlugin(IUiMenuService ui, IScriptHostStateService state)
    {
        if (!ui.ShowPipboyPlugin()) Sink(state, "Game.ShowPipboyPlugin");
    }

    [PapyrusNative("Game", "ShowPipboyBootSequence", IsGlobal = true)]
    public static void ShowPipboyBootSequence(IUiMenuService ui, IScriptHostStateService state)
    {
        if (!ui.ShowPipboyBootSequence()) Sink(state, "Game.ShowPipboyBootSequence");
    }

    [PapyrusNative("Game", "AddAchievement", IsGlobal = true)]
    public static void AddAchievement(IScriptHostStateService state) => Sink(state, "Game.AddAchievement");

    [PapyrusNative("Game", "IncrementStat", IsGlobal = true)]
    public static void IncrementStat(IScriptHostStateService state, string statName, int amount = 1)
    {
        if (!state.TryIncrementStat(statName, amount)) Sink(state, "Game.IncrementStat");
    }

    [PapyrusNative("Game", "QueryStat", IsGlobal = true)]
    public static int QueryStat(IScriptHostStateService state, string statName) => (int)Math.Min(state.QueryStat(statName), int.MaxValue);

    [PapyrusNative("SoundCategory", "Push")]
    public static void PushSoundCategory(IAudioVisualService av, IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver)
    {
        var key = receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsValid ? receiver.Reference.RefKey : string.Empty;
        if (key.Length > 0 && av.SetSoundCategoryActive(key, true)) return;
        Sink(state, "SoundCategory.Push");
    }

    [PapyrusNative("SoundCategory", "Remove")]
    public static void RemoveSoundCategory(IAudioVisualService av, IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver)
    {
        var key = receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsValid ? receiver.Reference.RefKey : string.Empty;
        if (key.Length > 0 && av.SetSoundCategoryActive(key, false)) return;
        Sink(state, "SoundCategory.Remove");
    }

    [PapyrusNative("SoundCategorySnapshot", "Push")]
    public static void PushSoundCategorySnapshot(IAudioVisualService av, IScriptHostStateService state, EngineFormKey snapshot) =>
        Snapshot(av, state, snapshot, true, "SoundCategorySnapshot.Push");

    [PapyrusNative("SoundCategorySnapshot", "Remove")]
    public static void RemoveSoundCategorySnapshot(IAudioVisualService av, IScriptHostStateService state, EngineFormKey snapshot) =>
        Snapshot(av, state, snapshot, false, "SoundCategorySnapshot.Remove");

    [PapyrusNative("Actor", "PlayIdleWithTarget")]
    public static bool PlayIdleWithTarget(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue idle, EngineValue target)
    {
        var actorKey = RefKey(receiver);
        if (idle.Kind != EngineValueKind.Reference)
        {
            state.ChargenLog($"Actor.PlayIdleWithTarget on {actorKey}: no idle was given");
            return false;
        }
        if (target.Kind != EngineValueKind.Reference)
        {
            state.ChargenLog($"Actor.PlayIdleWithTarget on {actorKey}: no target was given");
            return false;
        }
        var idleKey = idle.Reference.RefKey;
        var targetKey = RefKey(target);
        var played = state.ChargenPlayIdleWithTarget(actorKey, idleKey, targetKey);
        if (played is null) state.ChargenLog($"Actor.PlayIdleWithTarget {idleKey} on {actorKey} toward {targetKey}: no animation host configured");
        return played ?? false;
    }

    [PapyrusNative("ObjectReference", "MoveTo")]
    public static void MoveTo(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue target,
        double x = 0.0, double y = 0.0, double z = 0.0)
    {
        var mover = RefKey(receiver);
        var destination = RefKey(target);
        if (!state.ChargenMoveTo(mover, destination, new[] { x, y, z }))
            state.ChargenLog($"ObjectReference.MoveTo {mover} -> {destination}: move skipped because mover or target is unavailable");
    }

    [PapyrusNative("ObjectReference", "TranslateTo")]
    public static void TranslateTo(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver,
        double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed = 0.0)
    {
        var refKey = RefKey(receiver);
        if (state.ChargenTranslateTo(refKey, x, y, z, rx, ry, rz, speed, maxRotationSpeed) != true)
            state.ChargenLog($"ObjectReference.TranslateTo {refKey}: translation skipped because reference or driver is unavailable");
    }

    [PapyrusNative("ObjectReference", "TranslateToRef")]
    public static void TranslateToRef(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver,
        EngineValue target, double speed, double maxRotationSpeed = 0.0)
    {
        var refKey = RefKey(receiver);
        var targetKey = RefKey(target);
        if (state.ChargenTranslateToRef(refKey, targetKey, speed, maxRotationSpeed) != true)
            state.ChargenLog($"ObjectReference.TranslateToRef {refKey} -> {targetKey}: translation skipped because reference, target, or driver is unavailable");
    }

    [PapyrusNative("ObjectReference", "SplineTranslateTo")]
    public static void SplineTranslateTo(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver,
        double x, double y, double z, double rx, double ry, double rz, double tangentMagnitude, double speed, double maxRotationSpeed = 0.0)
    {
        var refKey = RefKey(receiver);
        if (state.ChargenSplineTranslateTo(refKey, x, y, z, rx, ry, rz, tangentMagnitude, speed, maxRotationSpeed) != true)
            state.ChargenLog($"ObjectReference.SplineTranslateTo {refKey}: translation skipped because reference or driver is unavailable");
    }

    [PapyrusNative("ObjectReference", "SplineTranslateToRef")]
    public static void SplineTranslateToRef(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver,
        EngineValue target, double tangentMagnitude, double speed, double maxRotationSpeed = 0.0)
    {
        var refKey = RefKey(receiver);
        var targetKey = RefKey(target);
        if (state.ChargenSplineTranslateToRef(refKey, targetKey, tangentMagnitude, speed, maxRotationSpeed) != true)
            state.ChargenLog($"ObjectReference.SplineTranslateToRef {refKey} -> {targetKey}: translation skipped because reference, target, or driver is unavailable");
    }

    [PapyrusNative("ObjectReference", "StopTranslation")]
    public static void StopTranslation(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver) =>
        state.ChargenStopTranslation(RefKey(receiver));

    [PapyrusNative("ObjectReference", "GetBaseObject")]
    public static EngineRefHandle GetBaseObject(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver)
    {
        if (receiver.Reference.OwnerKind is { } ownerKind
            && ownerKind is not (nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference) or nameof(PapyrusOwnerKind.Form)))
            throw new InvalidOperationException($"the receiver owner kind {ownerKind} has no reference key");
        var result = receiver.Reference.BaseKey ?? state.ChargenBaseObject(receiver.Reference.RefKey);
        return string.IsNullOrWhiteSpace(result)
            ? EngineRefHandle.Empty
            : NativeReferenceKeys.Handle(new EngineObjectReference(result) { ScriptType = state.ChargenFormType(result) });
    }

    [PapyrusNative("Game", "DisablePlayerControls", IsGlobal = true)]
    public static void DisableGameControls(IInputLayerService input, IReadOnlyList<EngineValue> arguments) =>
        input.SetPlayerControlsEnabled(Mask(arguments), false);

    [PapyrusNative("Game", "EnablePlayerControls", IsGlobal = true)]
    public static void EnableGameControls(IInputLayerService input, IReadOnlyList<EngineValue> arguments) =>
        input.SetPlayerControlsEnabled(Mask(arguments), true);

    [PapyrusNative("Game", "ShowFirstPersonGeometry", IsGlobal = true)]
    public static void ShowFirstPersonGeometry(IInputLayerService input, bool shown = true) => input.SetFirstPersonGeometryShown(shown);

    [PapyrusNative("Game", "IsMovementControlsEnabled", IsGlobal = true)]
    public static bool IsMovementControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Movement);

    [PapyrusNative("Game", "IsLookingControlsEnabled", IsGlobal = true)]
    public static bool IsLookingControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Looking);

    [PapyrusNative("Game", "IsFightingControlsEnabled", IsGlobal = true)]
    public static bool IsFightingControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Fighting);

    [PapyrusNative("Game", "IsCamSwitchControlsEnabled", IsGlobal = true)]
    public static bool IsCamSwitchControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.CamSwitch);

    [PapyrusNative("Game", "IsSneakingControlsEnabled", IsGlobal = true)]
    public static bool IsSneakingControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Sneaking);

    [PapyrusNative("Game", "IsMenuControlsEnabled", IsGlobal = true)]
    public static bool IsMenuControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Menu);

    [PapyrusNative("Game", "IsActivateControlsEnabled", IsGlobal = true)]
    public static bool IsActivateControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Activate);

    [PapyrusNative("Game", "IsJournalControlsEnabled", IsGlobal = true)]
    public static bool IsJournalControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.JournalTabs);

    [PapyrusNative("Game", "IsVATSControlsEnabled", IsGlobal = true)]
    public static bool IsVATSControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Vats);

    [PapyrusNative("Game", "IsFavoritesControlsEnabled", IsGlobal = true)]
    public static bool IsFavoritesControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Favorites);

    [PapyrusNative("Game", "IsRunningControlsEnabled", IsGlobal = true)]
    public static bool IsRunningControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Running);

    [PapyrusNative("Game", "IsSprintingControlsEnabled", IsGlobal = true)]
    public static bool IsSprintingControlsEnabled(IInputLayerService input) => input.IsControlEnabled(InputLayerFlags.Sprinting);

    [PapyrusNative("InputEnableLayer", "DisablePlayerControls")]
    public static void DisableLayerControls(PapyrusNativeContext context, IInputLayerService input, IReadOnlyList<EngineValue> arguments) =>
        input.SetLayerControlEnabled(Layer(context.Receiver.Reference, "InputEnableLayer.DisablePlayerControls"), Mask(arguments), false);

    [PapyrusNative("InputEnableLayer", "EnablePlayerControls")]
    public static void EnableLayerControls(PapyrusNativeContext context, IInputLayerService input, IReadOnlyList<EngineValue> arguments) =>
        input.SetLayerControlEnabled(Layer(context.Receiver.Reference, "InputEnableLayer.EnablePlayerControls"), Mask(arguments), true);

    [PapyrusNative("InputEnableLayer", "DisableMovement")]
    public static void DisableMovement(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableMovement"), InputLayerFlags.Movement, false);

    [PapyrusNative("InputEnableLayer", "IsMovementEnabled")]
    public static bool IsMovementEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsMovementEnabled"), InputLayerFlags.Movement);

    [PapyrusNative("InputEnableLayer", "EnableFighting")]
    public static void EnableFighting(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableFighting"), InputLayerFlags.Fighting, enabled);

    [PapyrusNative("InputEnableLayer", "DisableFighting")]
    public static void DisableFighting(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableFighting"), InputLayerFlags.Fighting, false);

    [PapyrusNative("InputEnableLayer", "IsFightingEnabled")]
    public static bool IsFightingEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsFightingEnabled"), InputLayerFlags.Fighting);

    [PapyrusNative("InputEnableLayer", "DisableCamSwitch")]
    public static void DisableCamSwitch(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableCamSwitch"), InputLayerFlags.CamSwitch, false);

    [PapyrusNative("InputEnableLayer", "IsCamSwitchEnabled")]
    public static bool IsCamSwitchEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsCamSwitchEnabled"), InputLayerFlags.CamSwitch);

    [PapyrusNative("InputEnableLayer", "EnableLooking")]
    public static void EnableLooking(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableLooking"), InputLayerFlags.Looking, enabled);

    [PapyrusNative("InputEnableLayer", "DisableLooking")]
    public static void DisableLooking(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableLooking"), InputLayerFlags.Looking, false);

    [PapyrusNative("InputEnableLayer", "IsLookingEnabled")]
    public static bool IsLookingEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsLookingEnabled"), InputLayerFlags.Looking);

    [PapyrusNative("InputEnableLayer", "EnableSneaking")]
    public static void EnableSneaking(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableSneaking"), InputLayerFlags.Sneaking, enabled);

    [PapyrusNative("InputEnableLayer", "DisableSneaking")]
    public static void DisableSneaking(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableSneaking"), InputLayerFlags.Sneaking, false);

    [PapyrusNative("InputEnableLayer", "IsSneakingEnabled")]
    public static bool IsSneakingEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsSneakingEnabled"), InputLayerFlags.Sneaking);

    [PapyrusNative("InputEnableLayer", "EnableMenu")]
    public static void EnableMenu(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableMenu"), InputLayerFlags.Menu, enabled);

    [PapyrusNative("InputEnableLayer", "DisableMenu")]
    public static void DisableMenu(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableMenu"), InputLayerFlags.Menu, false);

    [PapyrusNative("InputEnableLayer", "IsMenuEnabled")]
    public static bool IsMenuEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsMenuEnabled"), InputLayerFlags.Menu);

    [PapyrusNative("InputEnableLayer", "EnableActivate")]
    public static void EnableActivate(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableActivate"), InputLayerFlags.Activate, enabled);

    [PapyrusNative("InputEnableLayer", "DisableActivate")]
    public static void DisableActivate(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableActivate"), InputLayerFlags.Activate, false);

    [PapyrusNative("InputEnableLayer", "IsActivateEnabled")]
    public static bool IsActivateEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsActivateEnabled"), InputLayerFlags.Activate);

    [PapyrusNative("InputEnableLayer", "EnableJournal")]
    public static void EnableJournal(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableJournal"), InputLayerFlags.JournalTabs, enabled);

    [PapyrusNative("InputEnableLayer", "DisableJournal")]
    public static void DisableJournal(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableJournal"), InputLayerFlags.JournalTabs, false);

    [PapyrusNative("InputEnableLayer", "IsJournalEnabled")]
    public static bool IsJournalEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsJournalEnabled"), InputLayerFlags.JournalTabs);

    [PapyrusNative("InputEnableLayer", "EnableJournalTabs")]
    public static void EnableJournalTabs(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableJournalTabs"), InputLayerFlags.JournalTabs, enabled);

    [PapyrusNative("InputEnableLayer", "IsJournalTabsEnabled")]
    public static bool IsJournalTabsEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsJournalTabsEnabled"), InputLayerFlags.JournalTabs);

    [PapyrusNative("InputEnableLayer", "EnableVATS")]
    public static void EnableVATS(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableVATS"), InputLayerFlags.Vats, enabled);

    [PapyrusNative("InputEnableLayer", "DisableVATS")]
    public static void DisableVATS(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableVATS"), InputLayerFlags.Vats, false);

    [PapyrusNative("InputEnableLayer", "IsVATSEnabled")]
    public static bool IsVATSEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsVATSEnabled"), InputLayerFlags.Vats);

    [PapyrusNative("InputEnableLayer", "EnableFavorites")]
    public static void EnableFavorites(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableFavorites"), InputLayerFlags.Favorites, enabled);

    [PapyrusNative("InputEnableLayer", "DisableFavorites")]
    public static void DisableFavorites(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableFavorites"), InputLayerFlags.Favorites, false);

    [PapyrusNative("InputEnableLayer", "IsFavoritesEnabled")]
    public static bool IsFavoritesEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsFavoritesEnabled"), InputLayerFlags.Favorites);

    [PapyrusNative("InputEnableLayer", "EnableRunning")]
    public static void EnableRunning(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableRunning"), InputLayerFlags.Running, enabled);

    [PapyrusNative("InputEnableLayer", "DisableRunning")]
    public static void DisableRunning(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableRunning"), InputLayerFlags.Running, false);

    [PapyrusNative("InputEnableLayer", "IsRunningEnabled")]
    public static bool IsRunningEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsRunningEnabled"), InputLayerFlags.Running);

    [PapyrusNative("InputEnableLayer", "EnableSprinting")]
    public static void EnableSprinting(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableSprinting"), InputLayerFlags.Sprinting, enabled);

    [PapyrusNative("InputEnableLayer", "DisableSprinting")]
    public static void DisableSprinting(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableSprinting"), InputLayerFlags.Sprinting, false);

    [PapyrusNative("InputEnableLayer", "IsSprintingEnabled")]
    public static bool IsSprintingEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsSprintingEnabled"), InputLayerFlags.Sprinting);

    [PapyrusNative("InputEnableLayer", "EnableZKey")]
    public static void EnableZKey(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableZKey"), InputLayerFlags.ZKey, enabled);

    [PapyrusNative("InputEnableLayer", "DisableZKey")]
    public static void DisableZKey(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.DisableZKey"), InputLayerFlags.ZKey, false);

    [PapyrusNative("InputEnableLayer", "IsZKeyEnabled")]
    public static bool IsZKeyEnabled(IInputLayerService input, EngineRefHandle layer) =>
        input.IsLayerControlEnabled(Layer(layer, "InputEnableLayer.IsZKeyEnabled"), InputLayerFlags.ZKey);

    [PapyrusNative("Game", "ShakeCamera", IsGlobal = true)]
    public static void ShakeCamera(IInputLayerService input, IReadOnlyList<EngineValue> arguments) =>
        input.ShakeCamera(Number(arguments, 1, 0.5), Number(arguments, 2, 0.0));

    [PapyrusNative("Game", "ForceFirstPerson", IsGlobal = true)]
    public static void ForceFirstPerson(IInputLayerService input) => input.ForceFirstPerson();

    [PapyrusNative("Game", "ForceThirdPerson", IsGlobal = true)]
    public static void ForceThirdPerson(IInputLayerService input) => input.ForceThirdPerson();

    private static double Number(IReadOnlyList<EngineValue> arguments, int index, double fallback) =>
        index < arguments.Count && arguments[index].Kind is EngineValueKind.Float or EngineValueKind.Int
            ? arguments[index].AsDouble()
            : fallback;

    private static InputLayerFlags Mask(IReadOnlyList<EngineValue> arguments)
    {
        var mask = InputLayerFlags.None;
        for (var index = 0; index < MaskOrder.Length; index++)
            if (index >= arguments.Count || arguments[index].Kind != EngineValueKind.Bool || arguments[index].Flag) mask |= MaskOrder[index];
        return mask;
    }

    private static int Layer(EngineRefHandle layer, string operation)
    {
        if (layer.IsValid && layer.RefKey.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(layer.RefKey.AsSpan(LayerPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            return id;
        throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, "expected an input layer handle", RefusalReason.InvalidArgument);
    }

    private static void Snapshot(IAudioVisualService av, IScriptHostStateService state, EngineFormKey snapshot, bool active, string operation)
    {
        if (!snapshot.IsEmpty && av.SetSoundSnapshotActive(snapshot.ToString(), active)) return;
        Sink(state, operation);
    }

    private static void Sink(IScriptHostStateService state, string name)
    {
        state.ChargenRecordCosmeticNoop(name);
        state.ChargenLog($"{name}: presentation only, nothing is drawn");
    }

    private static string RefKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference) throw new InvalidOperationException("the receiver is not an object reference");
        var handle = value.Reference;
        if (handle.FormOwner == true) throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        if (handle.FormOwner is null && (!handle.RefKey.Contains(':') || handle.RefKey.Contains('#')))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return handle.RefKey;
    }
}
