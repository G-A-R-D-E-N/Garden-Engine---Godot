using OpenCommonwealth.Services.Ui.Swf;
using System;

namespace OpenCommonwealth.UI.Swf;

public static class SwfGfxLive
{
    public static SwfGfxRegistry Registry { get; } = new();

    public static void Register(string menuOrMovie, string movie, SwfGfxBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        Registry.Register(menuOrMovie, bridge);
        if (!string.Equals(menuOrMovie, movie, StringComparison.OrdinalIgnoreCase))
            Registry.Register(movie, bridge);
    }

    public static void RegisterView(string menuOrMovie, string movie, SwfStageView view)
    {
        view.RegisterGfx(menuOrMovie, movie);
    }

    public static void Unregister(SwfGfxBridge? bridge)
    {
        if (bridge is not null)
            Registry.Unregister(bridge);
    }

    public static void Clear() => Registry.Clear();
}
