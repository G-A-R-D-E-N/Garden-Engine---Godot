using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Vats;

namespace OpenCommonwealth;

internal static class PlayerCombatUiFlows
{
    public static void OpenVats(
        Node3D owner,
        CameraRig rig,
        float activateRange,
        Func<float, Node3D?>? pickVatsTarget,
        Func<WeaponController> weapons,
        VatsCritMeter critMeter,
        Func<float> actionPoints,
        Func<float> maxActionPoints,
        Action<float> spendActionPoints)
    {
        if (!GodotObject.IsInstanceValid(owner) || !GodotObject.IsInstanceValid(rig)) return;
        VatsCameraFlow.Open<Node3D>(
            (done, focused) =>
            {
                if (!GodotObject.IsInstanceValid(owner) || !GodotObject.IsInstanceValid(rig)) return false;
                var camera = rig.Camera;
                if (camera is null || !GodotObject.IsInstanceValid(camera)) return false;
                var aimed = VatsAimed(activateRange, pickVatsTarget, weapons());
                return PlayerUi.Port?.BeginVatsRun(owner, weapons, critMeter, actionPoints, maxActionPoints, spendActionPoints, camera, aimed, done, focused) == true;
            },
            target =>
            {
                if (!GodotObject.IsInstanceValid(rig) || !GodotObject.IsInstanceValid(target)) return;
                var first = rig.Mode != CameraMode.Vats;
                rig.EnterVats(target);
                if (first) rig.ResetView();
                else rig.PostMove(0f);
            },
            () => LeaveVatsCamera(owner, rig));
    }

    private static Node3D? VatsAimed(float activateRange, Func<float, Node3D?>? pickVatsTarget, WeaponController weapons)
    {
        if (pickVatsTarget is null) return null;
        var weapon = weapons.Weapon;
        var ranged = weapon is { Kind: WeaponKind.Ranged };
        var range = VatsActivationRange.ForWeapon(ranged, ranged ? weapon!.MaxRange : 0, activateRange);
        return pickVatsTarget(range);
    }

    private static void LeaveVatsCamera(Node3D owner, CameraRig rig)
    {
        if (GodotObject.IsInstanceValid(owner) && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.Vats)
            rig.ExitTransient();
    }

    public static bool ShowDeathFlow(CollisionObject3D owner, Action rearm)
    {
        if (!GodotObject.IsInstanceValid(owner) || PlayerUi.Port is not { } port || owner is not Node3D player) return false;
        var directory = ActivePlayCell.PauseSaveDirectory(player);
        return port.ShowDeathScreen(directory, (choice, newest) =>
        {
            var load = ActivePlayCell.HasActive && GodotObject.IsInstanceValid(player)
                ? ActivePlayCell.PauseLoadReader(player, directory)
                : SaveRoute.Current.Loader;
            var error = PerformDeathChoice(choice, newest, load, () =>
            {
                var tree = GodotObject.IsInstanceValid(player) ? player.GetTree() : null;
                (tree ?? Engine.GetMainLoop() as SceneTree)?.Quit();
            });
            if (error is null) rearm();
            return error;
        });
    }

    internal static string? PerformDeathChoice(DeathChoice choice, string? newest, Func<string, bool>? load, Action quit)
    {
        switch (choice)
        {
            case DeathChoice.LoadLast:
                if (newest is null) return "There is no save to load.";
                if (load is null) return "Loading is not possible right now.";
                return load(newest) ? null : TitleLoad.Refusal(newest, "the save could not be read");
            case DeathChoice.Quit:
                quit();
                return null;
            default:
                return "Not available yet.";
        }
    }
}
