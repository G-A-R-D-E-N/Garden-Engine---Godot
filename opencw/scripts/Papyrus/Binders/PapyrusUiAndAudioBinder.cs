using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal static class PapyrusUiAndAudioBinder
{
    internal static LooksMenuNativeAdapters BindLooks(
        GameSession session,
        EventRegistrations registrations,
        Action<CharGenResult> recordCharGenResult)
    {
        var looks = new LooksMenuNativeAdapters(session.Host, session.Gate, registrations, new PapyrusRuntimeWiring.LooksHost(recordCharGenResult));
        PapyrusBinderLog.PrintUnbound(looks.Bind());
        return looks;
    }

    internal static void BindPresentation(
        IScriptHost host,
        Action<IScriptHost, Func<FadeController?>, PlayerControlLock, Action<string>, ImageSpaceModifierBlender?, Action<double, double>?, Action?> bindBridge,
        Func<Node3D?> findPlayer) =>
        bindBridge(
            host,
            () => GameUI.Current?.Fade.Controller,
            PlayerControlLock.Current,
            PapyrusBinderLog.Print,
            PlayImageSpaceHost.Modifiers,
            (strength, duration) =>
            {
                if (findPlayer() is PlayerController player)
                    player.GetNodeOrNull<CameraRig>("CameraRig")?.Shake(strength, duration);
            },
            PlayerController.ApplyForceFirstPerson);

    internal static (ChargenNativeAdapters Adapters, AdapterReport Report) BindChargen(
        GameSession session,
        IChargenNativeHost host,
        IReadOnlySet<NativeId> presentationBoundNatives,
        AdapterReport? equipmentNatives)
    {
        session.ChargenHost = host;
        var chargen = new ChargenNativeAdapters(session.Host, session.Gate, host)
        {
            OpenCharGen = completed => UiRuntimeHost.Current?.OpenCharGen(completed) ?? false,
            PlayBink = (request, completed) => UiRuntimeHost.Current?.PlayScriptBink(request, completed) ?? false,
            OpenSpecialMenu = (name, completed) => UiRuntimeHost.Current?.OpenSpecialMenu(name, completed) ?? false,
        };
        chargen.CharGenChanged += PlayerController.ApplyCharGenActive;
        chargen.CharGenChanged += UiRuntimeHost.ApplyCharGenActive;
        chargen.CharGenHudModeChanged += UiRuntimeHost.ApplyCharGenHudMode;
        chargen.CharGenCompleted += _ => PlayerControlLock.Current.ReleaseAllLayers();
        var chargenSkip = new HashSet<NativeId>(presentationBoundNatives);
        if (equipmentNatives?.Natives.Any(outcome => outcome.Family.Native == EquipmentNativeAdapters.EquipFamily.Native && outcome.State == AdapterState.Bound) == true)
            chargenSkip.Add(EquipmentNativeAdapters.EquipFamily.Native);
        return (chargen, chargen.Bind(chargenSkip));
    }
}
