using System.Collections.Generic;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public static class ScriptMovieHold
{
    private static readonly string[] GameAudio = [AudioBusNames.Effects, AudioBusNames.EffectsDry, AudioBusNames.Voice, AudioBusNames.Voice2D, AudioBusNames.Underwater, AudioBusNames.Ui];
    private static readonly string[] GameMusic = [AudioBusNames.Music, AudioBusNames.PipBoy];

    public static IEnumerable<string> MutedBuses(bool muteAudio, bool muteMusic)
    {
        if (muteAudio)
            foreach (var bus in GameAudio) yield return bus;
        if (muteMusic)
            foreach (var bus in GameMusic) yield return bus;
    }

    public static bool PausedAfter(bool pausedBefore, bool menuOpenBefore, bool menuOpenNow) =>
        menuOpenNow || (pausedBefore && !menuOpenBefore);

    public static bool ShouldRestorePause(bool treeValid, bool rootInsideTree, bool otherHoldActive) =>
        treeValid && rootInsideTree && !otherHoldActive;
}
