using Godot;
using System;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class SanctuaryTitleLoad
{
    private const double GiveUpSeconds = 120.0;
    private double _wait;

    internal bool Leaving { get; private set; }

    internal static bool TitleLoadArmed => TitleLoadHandoff.IsArmed;

    internal static string? PendingSlot() =>
        TitleLoadHandoff.Poll(TitleLoadReadiness.Loading, (_, _) => false, out var slot) == TitleLoadPoll.Waiting ? slot : null;

    internal static SceneStart SavedSceneStart(string slot)
    {
        var read = GeSaveContainer.ReadFile(GameSaveService.FilePathFor(TitleLoadHandoff.PendingDirectory, slot));
        if (read.Status != GeSaveStatus.Ok) return new SceneStart(null, $"the save could not be read: {read.Message}");
        PlayerPlace? saved;
        try { saved = PlayerPlaceSave.Read(read.Sections); }
        catch (FormatException error) { return new SceneStart(null, error.Message); }
        if (saved is not { } place) return new SceneStart(null, "the save records no player place");

        var start = SavedStartResolver.Resolve(place.Cell, place.Worldspace,
            RadicleFormLookup.LinkedDoors, RadicleFormLookup.PlacementWithCell);
        return SavedSceneStartRules.Resolve(start, (place.X, place.Y, place.Z, place.Yaw), NewGameConfig.Current.Scene,
            WorldspaceCatalog.ManifestFor, Godot.FileAccess.GetFileAsString);
    }

    internal void ResumeTitleSlot(Node host, double delta, string slot, string? placementFailure, bool ready, Func<string, string, bool> apply, Action loaded)
    {
        if (placementFailure is { } failure)
        {
            ReturnToTitle(host, slot, failure);
            return;
        }
        if (!ready) return;
        bool scriptsLoading = PapyrusRuntime.Of(host) is { Loading: true };
        if (scriptsLoading) _wait += delta;
        var wait = TitleLoad.WaitForScripts(scriptsLoading, _wait, GiveUpSeconds);
        if (wait == ScriptWait.Waiting) return;
        if (wait == ScriptWait.TimedOut)
        {
            ReturnToTitle(host, slot, "scripts did not finish loading");
            return;
        }
        var result = TitleLoadHandoff.Poll(TitleLoadReadiness.Ready, apply, out _);
        if (result != TitleLoadPoll.Applied)
        {
            ReturnToTitle(host, slot, "the save was refused (the log has the reason)");
            return;
        }
        GD.Print($"[Sanctuary] loaded {slot} from the title menu.");
        loaded();
    }

    internal void ReturnToTitle(Node host, string slot, string reason)
    {
        Leaving = true;
        TitleLoadHandoff.Clear();
        GD.PrintErr($"[Sanctuary] could not load {slot} from the title menu: {reason}");
        TitleLoad.Current.Refuse(slot, reason);
        if (GodotObject.IsInstanceValid(host) && host.GetTree() is { } tree)
        {
            using var mainScene = ProjectSettings.GetSetting("application/run/main_scene");
            tree.CallDeferred(SceneTree.MethodName.ChangeSceneToFile, mainScene.AsString());
        }
    }
}
