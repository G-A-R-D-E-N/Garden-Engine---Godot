using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal static class PapyrusAudioUiWiring
{
    internal static void SetRadioOn(LoopingRefs refLoops, string refKey, bool on)
    {
        WorldRadioReceivers.Choose(refKey, on);
        RefLoopAudio.Choose(refKey, on);
        refLoops.Set(refKey, on);
        GD.Print($"[Audio] radio {refKey} switched {(on ? "on" : "off")}");
    }

    internal static IAudioVisualService CreateAudioVisualService(
        LoopingRefs refLoops,
        Func<string, string?, int> playScriptSound,
        Func<int, bool> stopScriptSound,
        LiveVisualEffects? liveEffects = null,
        Func<int, float, bool>? setScriptSoundVolume = null,
        Action? loadRadioStations = null)
    {
        ScriptMusic.Shared.Clear();
        var sink = new LiveAudioVisualSink(
            PlayImageSpaceHost.Modifiers,
            () => GameUI.Current?.Fade.Controller,
            (sound, source) => new AudioPlayHandle(playScriptSound(sound, source)),
            handle => handle.InstanceId <= int.MaxValue && stopScriptSound((int)handle.InstanceId),
            (reference, on) => SetRadioOn(refLoops, reference, on),
            reference => refLoops.IsOn(reference),
            CellAudio.SetScriptMusic,
            SoundSnapshots.Set,
            liveEffects is null ? null : (target, plan) => liveEffects.ApplyShader(target, plan),
            liveEffects is null ? null : (target, shader) => liveEffects.RemoveShader(target, shader),
            liveEffects is null ? null : dispatch => liveEffects.DispatchArt(dispatch),
            liveEffects is null ? null : playback => liveEffects.PlayParticles(playback),
            null,
            (handle, volume) => handle.InstanceId <= int.MaxValue && setScriptSoundVolume is not null && setScriptSoundVolume((int)handle.InstanceId, volume),
            DistanceFromListener,
            loadRadioStations,
            PlanShader);
        var service = new AudioVisualService(sink);
        liveEffects?.Attach(service);
        return service;
    }

    private static EffectShaderPlan? PlanShader(string shaderKey, double duration) =>
        Services.GameLoader.ActiveRecords is { } records
            ? EffectShaderRecords.Read(new RadicleRecordReader(records), shaderKey,
                duration < 0 ? EffectShaderTiming.Held : new EffectShaderTiming(duration, 0.0, 0.0, true))
            : null;

    private static double? DistanceFromListener(string reference) =>
        (Engine.GetMainLoop() as SceneTree)?.Root.GetCamera3D() is { } camera && ReferenceEnable.Find(reference) is { } node
            ? camera.GlobalPosition.DistanceTo(node.GlobalPosition) * (double)Services.WorldScale.UnitsPerMeter
            : null;

    internal static void WirePresentationHandlers(Func<Node3D?> findPlayer)
    {
        var controlLock = PlayerControlLock.Current;
        controlLock.CameraShakeHandler = (strength, duration) =>
        {
            if (findPlayer() is PlayerController player)
                player.GetNodeOrNull<CameraRig>("CameraRig")?.Shake(strength, duration);
        };
        controlLock.ForceFirstPersonHandler = PlayerController.ApplyForceFirstPerson;
        controlLock.ForceThirdPersonHandler = PlayerController.ApplyForceThirdPerson;
    }

    internal static void SyncAudioSession() => RefLoopAudio.SyncSession();

    internal static void TickPresentation(double delta) => PlayImageSpaceHost.Tick(delta);

    internal static void TickVisualEffects(LiveVisualEffects? liveEffects, double delta)
    {
        if (!double.IsFinite(delta) || delta < 0) return;
        liveEffects?.Advance(delta);
    }
}
