using Godot;
using System;
using OpenCommonwealth.Services.Ui.MainMenuFlow;

namespace OpenCommonwealth;

internal sealed class SanctuaryTitleLoad
{
    private const double GiveUpSeconds = 120.0;
    private double _wait;

    internal bool Leaving { get; private set; }

    internal static bool TitleLoadArmed => TitleLoadHandoff.IsArmed;

    internal static string? PendingSlot() =>
        TitleLoadHandoff.Poll(TitleLoadReadiness.Loading, (_, _) => false, out var slot) == TitleLoadPoll.Waiting ? slot : null;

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
