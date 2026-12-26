using System;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.UI.Character;

namespace OpenCommonwealth;

internal static class PapyrusChargenUiWiring
{
    internal static (LooksMenuNativeAdapters Adapter, AdapterReport Report) CreateLooksAdapter(
        GameSession session,
        EventRegistrations registrations,
        Action<CharGenResult> recordCharGenResult)
    {
        var looks = new LooksMenuNativeAdapters(
            session.Host,
            session.Gate,
            registrations,
            new PapyrusLooksHost(recordCharGenResult));
        GardenLooksMenu.FeaturePicked = looks.EnqueueLooksEvent;
        return (looks, looks.Bind());
    }

    internal static (ChargenNativeAdapters Adapter, AdapterReport Report) CreateChargenAdapter(
        GameSession session,
        IChargenNativeHost host)
    {
        ChargenNativeAdapters chargen = null!;
        chargen = new ChargenNativeAdapters(session.Host, session.Gate, host)
        {
            OpenCharGen = completed => UiRuntimeHost.Current?.OpenCharGen(completed) ?? false,
            PlayBink = (request, completed) => UiRuntimeHost.Current?.PlayScriptBink(request, completed) ?? false,
            GameHours = new EnvironmentGameHours(),
            OpenSpecialMenu = (name, completed) =>
            {
                var request = chargen.PendingSpecialMenu;
                return UiRuntimeHost.Current?.OpenSpecialMenu(name, request.HideName, request.BonusPoints, completed) ?? false;
            },
        };
        chargen.CharGenChanged += PlayerController.ApplyCharGenActive;
        chargen.CharGenChanged += UiRuntimeHost.ApplyCharGenActive;
        chargen.CharGenHudModeChanged += UiRuntimeHost.ApplyCharGenHudMode;
        chargen.CharGenCompleted += _ => PlayerControlLock.Current.ReleaseAllLayers();
        return (chargen, chargen.Bind(CoreServiceNativeAdapters.Adopted));
    }

    private sealed class EnvironmentGameHours : IGameHourSource
    {
        public double? TotalHours => OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock is { } clock ? clock.TotalHours : null;
    }

    internal static void DetachUi() => UiRuntimeHost.Current?.DetachPapyrus();

    internal static void ReleaseLooks(LooksMenuNativeAdapters? looks)
    {
        if (ReferenceEquals(GardenLooksMenu.FeaturePicked?.Target, looks))
            GardenLooksMenu.FeaturePicked = null;
    }
}
