using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

internal static class PipBoyHolotapePlayer
{
    public const string HolotapeInSound = "UITerminalHolotapeIn";

    private static readonly Dictionary<string, bool> Playable = new(StringComparer.Ordinal);
    private static AudioStreamPlayer? _tape;
    private static (SceneRuntime Scenes, string Scene)? _tapeScene;

    public static void ClearCache() => Playable.Clear();

    public static bool CanPlay(PipBoyHolotape tape)
    {
        if (tape.Kind == PipBoyHolotapeKind.Sound)
            return true;
        if (tape is not { Kind: PipBoyHolotapeKind.Scene, Target: { } scene })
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
            GD.PushWarning($"[PipBoy] holotape {tape.Id}: scene {scene} cannot be read: {ex.Message}");
            known = false;
        }
        return Playable[scene] = known;
    }

    public static bool Play(GameUI ui, IRecordReader reader, PipBoyHolotape tape)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(tape);
        if (!GodotObject.IsInstanceValid(ui))
            return false;
        MenuSounds.PlayEditorId(ui, HolotapeInSound, false, AudioSpatialClass.NonDiegeticPipBoy);
        if (tape is { Kind: PipBoyHolotapeKind.Scene, Target: { } scene } && ScriptRuntimeAccess.Of(ui)?.Scenes is { } scenes)
        {
            StopPlayback();
            var start = scenes.Start(scene);
            if (start.Outcome == SceneStartOutcome.Started)
            {
                _tapeScene = (scenes, scene);
                return true;
            }
            GD.PushWarning($"[PipBoy] holotape {tape.Id}: {start.Detail}");
            return false;
        }
        if (tape is not { Kind: PipBoyHolotapeKind.Sound, Target: { } target })
            return false;
        StopPlayback();
        _tape = reader.EditorId(target) is { } sound ? MenuSounds.PlayEditorId(ui, sound, false, AudioSpatialClass.NonDiegeticPipBoy) : null;
        if (_tape is null)
            GD.PushWarning($"[PipBoy] holotape {tape.Id}: sound {target} could not be played");
        return _tape is not null;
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

    public static bool TryPlay(PipBoyHolotape tape)
    {
        var ui = GameUI.Current;
        if (ui is null || !GodotObject.IsInstanceValid(ui))
            return false;
        var sources = UiRecordSources.Current();
        if (sources is null)
            return false;
        if (tape.IsGameProgram)
        {
            MenuSounds.PlayEditorId(ui, HolotapeInSound, false, AudioSpatialClass.NonDiegeticPipBoy);
            return HolotapeGameMenu.Open(ui, sources.Records, tape.Program);
        }
        if (!CanPlay(tape))
            return false;
        return Play(ui, sources.Records, tape);
    }

    public static bool PlayIf(GameUI? ui, IRecordReader? reader, PipBoyHolotapeEvent raised)
    {
        if (raised.Kind == PipBoyHolotapeEventKind.Stop)
            return Stop(raised.Tape);
        if (ui is null || !GodotObject.IsInstanceValid(ui) || reader is null)
            return false;
        return raised.Kind == PipBoyHolotapeEventKind.Play && Play(ui, reader, raised.Tape);
    }

    private static bool Stop(PipBoyHolotape tape)
    {
        StopPlayback();
        return true;
    }
}

internal sealed class LiveHolotapePlayback : IPipBoyHolotapePlayback
{
    public bool TryPlay(PipBoyHolotape tape) => PipBoyHolotapePlayer.TryPlay(tape);
}
