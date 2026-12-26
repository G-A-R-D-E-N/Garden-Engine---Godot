using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth;

public static class PapyrusPresentationBridge
{
    private static readonly (string? EnableName, string? DisableName, string QueryName, PlayerControlMask Flag)[] LayerFlagBindings =
    [
        ("EnableMovement", "DisableMovement", "IsMovementEnabled", PlayerControlMask.Movement),
        ("EnableFighting", "DisableFighting", "IsFightingEnabled", PlayerControlMask.Fighting),
        (null, "DisableCamSwitch", "IsCamSwitchEnabled", PlayerControlMask.CamSwitch),
        ("EnableLooking", "DisableLooking", "IsLookingEnabled", PlayerControlMask.Looking),
        ("EnableSneaking", "DisableSneaking", "IsSneakingEnabled", PlayerControlMask.Sneaking),
        ("EnableMenu", "DisableMenu", "IsMenuEnabled", PlayerControlMask.Menu),
        ("EnableActivate", "DisableActivate", "IsActivateEnabled", PlayerControlMask.Activate),
        ("EnableJournal", "DisableJournal", "IsJournalEnabled", PlayerControlMask.JournalTabs),
        ("EnableJournalTabs", null, "IsJournalTabsEnabled", PlayerControlMask.JournalTabs),
        ("EnableVATS", "DisableVATS", "IsVATSEnabled", PlayerControlMask.Vats),
        ("EnableFavorites", "DisableFavorites", "IsFavoritesEnabled", PlayerControlMask.Favorites),
        ("EnableRunning", "DisableRunning", "IsRunningEnabled", PlayerControlMask.Running),
        ("EnableSprinting", "DisableSprinting", "IsSprintingEnabled", PlayerControlMask.Sprinting),
        ("EnableZKey", "DisableZKey", "IsZKeyEnabled", PlayerControlMask.ZKey),
    ];

    public static readonly IReadOnlySet<NativeId> BoundNatives = BuildBoundNatives();

    public static void Bind(
        IScriptHost host,
        Func<FadeController?> fadeController,
        PlayerControlLock controlLock,
        Action<string> log,
        ImageSpaceModifierBlender? imageSpaces = null,
        Action<double, double>? shakeCamera = null,
        Action? forceFirstPerson = null)
    {
        var imad = imageSpaces ?? ImageSpaceModifierBlender.Current;
        controlLock.CameraShakeHandler = shakeCamera;
        controlLock.ForceFirstPersonHandler = forceFirstPerson;

        host.TryRegisterNative(new NativeId("Game", "ForceFirstPerson"), (_, _) =>
        {
            forceFirstPerson?.Invoke();
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("Game", "ForceThirdPerson"), (_, _) =>
        {
            controlLock.ForceThirdPersonHandler?.Invoke();
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("Game", "ShakeCamera"), (_, arguments) =>
        {
            shakeCamera?.Invoke(NumberArg(arguments, 1, 0.5), NumberArg(arguments, 2, 0.0));
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("Game", "FadeOutGame"), (_, arguments) =>
        {
            bool fadingOut = BoolArg(arguments, 0, true);
            bool blackFade = BoolArg(arguments, 1, true);
            double secsBefore = NumberArg(arguments, 2, 0.0);
            double fadeDuration = NumberArg(arguments, 3, 1.0);
            bool stayFaded = BoolArg(arguments, 4, false);
            if (fadeController() is { } controller)
                FadeOutPlan.Apply(controller, fadingOut, blackFade, secsBefore, fadeDuration, stayFaded);
            else
                log($"Game.FadeOutGame: no screen fade controller attached (fadingOut={fadingOut}, duration={fadeDuration:0.##}s)");
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("Game", "DisablePlayerControls"), (_, arguments) =>
        {
            controlLock.Disable(PlayerControlLock.GameLayerId, ParseMask(arguments));
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("Game", "EnablePlayerControls"), (_, arguments) =>
        {
            controlLock.Enable(PlayerControlLock.GameLayerId, ParseMask(arguments));
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("Game", "ShowFirstPersonGeometry"), (_, arguments) =>
        {
            controlLock.ShowFirstPersonGeometry = BoolArg(arguments, 0, true);
            return PapyrusValue.None;
        }, NativeTargetKind.Static);

        foreach (var (name, flag) in new[]
        {
            ("IsMovementControlsEnabled", PlayerControlMask.Movement),
            ("IsLookingControlsEnabled", PlayerControlMask.Looking),
            ("IsFightingControlsEnabled", PlayerControlMask.Fighting),
            ("IsCamSwitchControlsEnabled", PlayerControlMask.CamSwitch),
            ("IsSneakingControlsEnabled", PlayerControlMask.Sneaking),
            ("IsMenuControlsEnabled", PlayerControlMask.Menu),
            ("IsActivateControlsEnabled", PlayerControlMask.Activate),
            ("IsJournalControlsEnabled", PlayerControlMask.JournalTabs),
            ("IsVATSControlsEnabled", PlayerControlMask.Vats),
            ("IsFavoritesControlsEnabled", PlayerControlMask.Favorites),
            ("IsRunningControlsEnabled", PlayerControlMask.Running),
            ("IsSprintingControlsEnabled", PlayerControlMask.Sprinting),
        })
            host.TryRegisterNative(new NativeId("Game", name), (_, _) =>
                PapyrusValue.FromBool(controlLock.IsEnabled(flag)), NativeTargetKind.Static);

        host.TryRegisterNative(new NativeId("InputEnableLayer", "DisablePlayerControls"), (receiver, arguments) =>
        {
            if (ObjectId(receiver) is { } layerId)
                controlLock.Disable(layerId, ParseMask(arguments));
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("InputEnableLayer", "EnablePlayerControls"), (receiver, arguments) =>
        {
            if (ObjectId(receiver) is { } layerId)
                controlLock.Enable(layerId, ParseMask(arguments));
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("InputEnableLayer", "Reset"), (receiver, _) =>
        {
            if (ObjectId(receiver) is { } layerId)
                controlLock.Reset(layerId);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("InputEnableLayer", "Delete"), (receiver, _) =>
        {
            if (ObjectId(receiver) is { } layerId)
                controlLock.Delete(layerId);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        foreach (var binding in LayerFlagBindings)
        {
            var flag = binding.Flag;
            if (binding.EnableName is { } enableName) host.TryRegisterNative(new NativeId("InputEnableLayer", enableName), (receiver, arguments) =>
            {
                if (ObjectId(receiver) is { } layerId)
                    controlLock.SetFlag(layerId, flag, BoolArg(arguments, 0, true));
                return PapyrusValue.None;
            }, NativeTargetKind.EngineObject);

            if (binding.DisableName is { } disableName)
            {
                host.TryRegisterNative(new NativeId("InputEnableLayer", disableName), (receiver, _) =>
                {
                    if (ObjectId(receiver) is { } layerId)
                        controlLock.Disable(layerId, flag);
                    return PapyrusValue.None;
                }, NativeTargetKind.EngineObject);
            }

            host.TryRegisterNative(new NativeId("InputEnableLayer", binding.QueryName), (receiver, _) =>
            {
                var enabled = ObjectId(receiver) is not { } layerId || controlLock.IsLayerFlagEnabled(layerId, flag);
                return PapyrusValue.FromBool(enabled);
            }, NativeTargetKind.EngineObject);
        }

        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "Apply"), (receiver, arguments) =>
        {
            if (ObjectId(receiver) is { } key)
                imad.Apply(key, NumberArg(arguments, 0, 1.0));
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), (receiver, arguments) =>
        {
            if (ObjectId(receiver) is { } key)
                imad.ApplyCrossFade(key, NumberArg(arguments, 0, 1.0));
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "PopTo"), (receiver, arguments) =>
        {
            if (ObjectId(receiver) is { } fromKey)
            {
                var toKey = arguments.Count > 0 ? ObjectId(arguments[0]) : null;
                imad.PopTo(fromKey, toKey, NumberArg(arguments, 1, 1.0));
            }
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "Remove"), (receiver, _) =>
        {
            if (ObjectId(receiver) is { } key)
                imad.Remove(key);
            return PapyrusValue.None;
        }, NativeTargetKind.EngineObject);

        host.TryRegisterNative(new NativeId("ImageSpaceModifier", "RemoveCrossFade"), (_, arguments) =>
        {
            imad.RemoveCrossFade(NumberArg(arguments, 0, 1.0));
            return PapyrusValue.None;
        }, NativeTargetKind.Static);
    }

    private static HashSet<NativeId> BuildBoundNatives()
    {
        var set = new HashSet<NativeId>
        {
            new("Game", "FadeOutGame"),
            new("Game", "ShakeCamera"),
            new("Game", "ForceFirstPerson"),
            new("Game", "ForceThirdPerson"),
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
            new("InputEnableLayer", "Reset"),
            new("InputEnableLayer", "Delete"),
            new("ImageSpaceModifier", "Apply"),
            new("ImageSpaceModifier", "ApplyCrossFade"),
            new("ImageSpaceModifier", "PopTo"),
            new("ImageSpaceModifier", "Remove"),
            new("ImageSpaceModifier", "RemoveCrossFade"),
        };
        foreach (var binding in LayerFlagBindings)
        {
            if (binding.EnableName is { } enableName) set.Add(new NativeId("InputEnableLayer", enableName));
            if (binding.DisableName is { } disableName) set.Add(new NativeId("InputEnableLayer", disableName));
            set.Add(new NativeId("InputEnableLayer", binding.QueryName));
        }
        return set;
    }

    private static string? ObjectId(PapyrusValue receiver) =>
        receiver.Kind == PapyrusValueKind.Object && receiver.Reference is EngineObjectReference reference ? reference.Identity : null;

    private static PlayerControlMask ParseMask(IReadOnlyList<PapyrusValue> arguments)
    {
        var flags = new bool[arguments.Count];
        for (int i = 0; i < arguments.Count; i++)
            flags[i] = BoolArg(arguments, i, true);
        return PlayerControlLock.ParseFlags(flags);
    }

    private static bool BoolArg(IReadOnlyList<PapyrusValue> arguments, int index, bool fallback) =>
        index < arguments.Count && arguments[index].Kind == PapyrusValueKind.Bool ? arguments[index].Flag : fallback;

    private static double NumberArg(IReadOnlyList<PapyrusValue> arguments, int index, double fallback)
    {
        if (index >= arguments.Count) return fallback;
        return arguments[index].Kind switch
        {
            PapyrusValueKind.Float => arguments[index].Real,
            PapyrusValueKind.Int => arguments[index].Integer,
            _ => fallback,
        };
    }
}
