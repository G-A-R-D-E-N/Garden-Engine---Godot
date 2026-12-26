using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;

namespace OpenCommonwealth.UI.Terminals;

internal static class TerminalHolotapePlayer
{
    public const string HolotapeInSound = "UITerminalHolotapeIn";

    private static readonly Dictionary<string, bool> Playable = new(StringComparer.Ordinal);
    private static AudioStreamPlayer? _tape;
    private static (SceneRuntime Scenes, string Scene)? _tapeScene;

    public static void ClearCache() => Playable.Clear();

    public static void PlayTape(GameUI ui, IRecordReader reader, Holotape tape)
    {
        if (!GodotObject.IsInstanceValid(ui))
            return;
        MenuSounds.PlayEditorId(ui, HolotapeInSound, false, AudioSpatialClass.NonDiegeticPipBoy);
        if (tape.Kind == HolotapeKind.Program)
        {
            if (!PipBoy.HolotapeGameMenu.Open(ui, reader, tape.Program))
                GD.PushWarning($"[Terminal] holotape {tape.Key}: program could not be opened");
            return;
        }
        if (tape is { Kind: HolotapeKind.Scene, Target: { } scene } && ScriptRuntimeAccess.Of(ui)?.Scenes is { } scenes)
        {
            StopPlayback();
            var start = scenes.Start(scene);
            if (start.Outcome == SceneStartOutcome.Started)
                _tapeScene = (scenes, scene);
            else
                GD.PushWarning($"[Terminal] holotape {tape.Key}: {start.Detail}");
            return;
        }
        if (tape is not { Kind: HolotapeKind.Sound, Target: { } target })
            return;
        StopPlayback();
        _tape = reader.EditorId(target) is { } sound ? MenuSounds.PlayEditorId(ui, sound, false, AudioSpatialClass.NonDiegeticPipBoy) : null;
        if (_tape is null)
            GD.PushWarning($"[Terminal] holotape {tape.Key}: sound {target} could not be played");
    }

    public static void StopPlayback()
    {
        if (GodotObject.IsInstanceValid(_tape))
        {
            _tape!.Stop();
            _tape.QueueFree();
        }
        _tape = null;
        var tapeScene = _tapeScene;
        _tapeScene = null;
        tapeScene?.Scenes.Stop(tapeScene.Value.Scene);
    }

    public static bool CanPlay(Holotape tape)
    {
        if (tape.Kind == HolotapeKind.Sound)
            return true;
        if (tape is not { Kind: HolotapeKind.Scene, Target: { } scene })
            return false;
        if (Playable.TryGetValue(scene, out bool known))
            return known;
        var ui = GameUI.Current;
        if (ui is null || !GodotObject.IsInstanceValid(ui) || ScriptRuntimeAccess.Of(ui)?.Scenes is not { } scenes)
            return false;
        try
        {
            known = scenes.RunsAsTape(scene);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Terminal] holotape {tape.Key}: scene {scene} cannot be read: {ex.Message}");
            known = false;
        }
        return Playable[scene] = known;
    }
}
