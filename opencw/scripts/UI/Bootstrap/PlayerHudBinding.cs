using Godot;
using System;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Hud;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.UI.Bootstrap;

public static class PlayerHudBinding
{
    public static void Configure(HudState state, IUiPlayer player)
    {
        state.Settings.SetEnabled(HudElement.Health, false);
        HudVitalsPush.Reset();
        if (player.PlayerNode.GetParent() is TestLevelHud)
            state.Settings.SetEnabled(HudElement.Crosshair, false);
    }

    public static void AdoptPlayer(HudRoot hud, IUiPlayer player)
    {
        Configure(hud.State, player);
        player.HudActivationNoticed += text => hud.Toasts.Post(text, ToastKind.Info);
        hud.PowerArmorSource = player.HudArmorSession;
        hud.ScopeSource = player.HudScopeSource;
    }

    public static void PushFrame(HudState state, IUiPlayer player, KeyBindingModel keys)
    {
        Push(state, player, keys);
        PipBoyMapFeed.TrackRooms();
    }

    public static void Push(HudState state, IUiPlayer player, KeyBindingModel keys)
    {
        HudVitalsPush.PushVitals(state);
        state.SetActionPoints(player.HudActionPoints, player.HudMaxActionPoints);
        state.SetBreath(player.HudBreath, player.HudBreathMax, player.HudBreathVisible);
        HudVitalsPush.PushWeapon(state, player.HudWeapons, player.HudEquipment.Throwable);
        HudEnemyFeed.PushEnemy(state, player);
        HudEnemyFeed.PushSneak(state, player);
        HudVitalsPush.PushEffects(state);
        HudLocationPush.Push(state, player);
        state.SetHeading(-Mathf.RadToDeg(player.PlayerNode.Rotation.Y));
        HudQuestMarkerPush.Push(state, player);
        HudInteractionPush.Push(state, player, keys);
    }

    public static IDisposable AttachQuestHud(HudRoot hud, GameSession session) =>
        new QuestHudSubscription(hud, session);
}
