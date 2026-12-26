using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

internal static class NotificationAudio
{
    public static void Discovered(Node host, int markerType)
    {
        Stinger(host, NotificationSounds.Discovery(markerType));
        MenuSounds.PlayEditorId(host, NotificationSounds.DiscoverLocation);
    }

    public static void Stinger(Node host, string editorId)
    {
        if (CellAudio.CombatMusicActive) return;
        void Fallback()
        {
            if (GodotObject.IsInstanceValid(host)) MenuSounds.PlayEditorId(host, editorId);
        }
        if (!CellAudio.PlayStinger(editorId, Fallback)) Fallback();
    }
}
