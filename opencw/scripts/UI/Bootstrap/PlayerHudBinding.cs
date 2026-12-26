using System;
using System.Diagnostics;
using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Hud;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.UI.Bootstrap;

public static class PlayerHudBinding
{
    private static readonly long PushIntervalTicks = (long)(Stopwatch.Frequency / 60.0);
    private static long _lastPushTicks;
    private static HudState? _lastPushState;
    private static IUiPlayer? _lastPushPlayer;

    public static void Configure(HudState state, IUiPlayer player)
    {
        _lastPushTicks = 0;
        _lastPushState = null;
        _lastPushPlayer = null;
        state.Settings.SetEnabled(HudElement.Health, false);
        HudVitalsPush.Reset();
        if (player.PlayerNode.GetParent() is TestLevelHud)
            state.Settings.SetEnabled(HudElement.Crosshair, false);
    }

    public static void AdoptPlayer(HudRoot hud, IUiPlayer player)
    {
        Configure(hud.State, player);
        HudCombatIndicatorsPush.Attach(hud.State, player);
        player.HudActivationNoticed += text => hud.Toasts.Post(text, ToastKind.Info);
        hud.PowerArmorSource = player.HudArmorSession;
        if (player.HudArmorSession is { } session) session.KeyFor = GameSettings.FirstBindingText;
        if (player.HudArmorSession is { } armor && player.PlayerNode is PlayerController pc)
            armor.HeadlampOn = () => pc.IsFlashlightOn;
        hud.ScopeSource = player.HudScopeSource;
        if (player.PlayerNode is PlayerController vehiclePlayer)
            hud.VehicleSource = vehiclePlayer.VehicleSource;
        hud.FirstPersonProbe = () =>
        {
            if (!GodotObject.IsInstanceValid(player.PlayerNode)) return true;
            var rig = player.PlayerNode.GetNodeOrNull<CameraRig>("CameraRig");
            return rig is null || (!rig.ChoreographyActive && rig.Mode is CameraMode.FirstPerson or CameraMode.IronSights);
        };
        hud.PipBoyLightProbe = () =>
            GodotObject.IsInstanceValid(player.PlayerNode) && player.PlayerNode is PlayerController pc && pc.IsFlashlightOn;
        hud.FatigueProbe = () => OpenCommonwealth.Services.Combat.PlayerHealth.Current?.Fatigue ?? 0.0;
        hud.MaxFatigueProbe = () => OpenCommonwealth.Services.Combat.FatigueSettings.Rule is { LethalFatigue: > 0 } rule
            ? rule.LethalFatigue
            : PowerArmorDashModel.DefaultMaxFatigue;
        hud.CoreCountProbe = () => player.HudArmorSession?.FusionCoreCount() ?? 0;
        var floating = hud.GetNodeOrNull<FloatingQuestMarkers>(nameof(FloatingQuestMarkers));
        if (floating is null) hud.AddChild(floating = new FloatingQuestMarkers { Name = nameof(FloatingQuestMarkers), State = hud.State });
        floating.Player = player.PlayerNode;
    }

    public static void PushFrame(HudState state, IUiPlayer player, KeyBindingModel keys)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastPushTicks != 0
            && ReferenceEquals(state, _lastPushState)
            && ReferenceEquals(player, _lastPushPlayer)
            && now - _lastPushTicks < PushIntervalTicks)
            return;
        _lastPushTicks = now;
        _lastPushState = state;
        _lastPushPlayer = player;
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
        HudCombatIndicatorsPush.Push(state, player);
        SquadRuntime.PushHud(state, player);
    }

    public static IDisposable AttachQuestHud(HudRoot hud, GameSession session) =>
        new QuestHudSubscription(hud, session);
}
