using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed record PlayerMotionView
{
    public PlayerMotionView(
        Func<MoveMode> mode,
        Func<float> speedRatio,
        Func<Vector2> planarVelocity,
        Func<bool> isWalking,
        Func<Vector2> moveDirection,
        Func<float> crouchBlend)
    {
        Mode = mode;
        SpeedRatio = speedRatio;
        PlanarVelocity = planarVelocity;
        IsWalking = isWalking;
        MoveDirection = moveDirection;
        CrouchBlend = crouchBlend;
    }

    public Func<MoveMode> Mode { get; }

    public Func<float> SpeedRatio { get; }

    public Func<Vector2> PlanarVelocity { get; }

    public Func<bool> IsWalking { get; }

    public Func<Vector2> MoveDirection { get; }

    public Func<float> CrouchBlend { get; }
}

internal sealed record PlayerPoseView
{
    public PlayerPoseView(
        Func<bool> isSwimming,
        Func<string> cameraName,
        Func<string> bodySex,
        Func<bool> isCharGenCameraActive,
        Func<MoveDriver, bool> driveMovement)
    {
        IsSwimming = isSwimming;
        CameraName = cameraName;
        BodySex = bodySex;
        IsCharGenCameraActive = isCharGenCameraActive;
        DriveMovement = driveMovement;
    }

    public Func<bool> IsSwimming { get; }

    public Func<string> CameraName { get; }

    public Func<string> BodySex { get; }

    public Func<bool> IsCharGenCameraActive { get; }

    public Func<MoveDriver, bool> DriveMovement { get; }
}

internal sealed record PlayerCombatGateView
{
    public PlayerCombatGateView(
        Func<bool> canAttack,
        Func<bool> isWeaponDrawn,
        Func<bool>? isAiming,
        Func<bool>? isPipBoyOpen,
        Func<bool>? isReloading,
        Func<float> actionPoints)
    {
        CanAttack = canAttack;
        IsWeaponDrawn = isWeaponDrawn;
        IsAiming = isAiming;
        IsPipBoyOpen = isPipBoyOpen;
        IsReloading = isReloading;
        ActionPoints = actionPoints;
    }

    public Func<bool> CanAttack { get; }

    public Func<bool> IsWeaponDrawn { get; }

    public Func<bool>? IsAiming { get; }

    public Func<bool>? IsPipBoyOpen { get; }

    public Func<bool>? IsReloading { get; }

    public Func<float> ActionPoints { get; }
}

internal sealed record PlayerWeaponIdentityView
{
    public PlayerWeaponIdentityView(
        Func<int?>? animationType,
        Func<string?>? key,
        Func<UpperBodyLayerProfile>? profile,
        Func<IReadOnlyList<string>?>? mods = null)
    {
        AnimationType = animationType;
        Key = key;
        Profile = profile;
        Mods = mods;
    }

    public Func<int?>? AnimationType { get; }

    public Func<string?>? Key { get; }

    public Func<UpperBodyLayerProfile>? Profile { get; }

    public Func<IReadOnlyList<string>?>? Mods { get; }
}

internal sealed record PlayerWeaponEventView
{
    public PlayerWeaponEventView(
        Action<Action<PlayerWeaponAnimEvent>>? subscribe,
        Action<Action<PlayerWeaponAnimEvent>>? unsubscribe)
    {
        Subscribe = subscribe;
        Unsubscribe = unsubscribe;
    }

    public Action<Action<PlayerWeaponAnimEvent>>? Subscribe { get; }

    public Action<Action<PlayerWeaponAnimEvent>>? Unsubscribe { get; }
}

internal sealed record PlayerWeaponView
{
    public PlayerWeaponView(PlayerWeaponIdentityView identity, PlayerWeaponEventView handlers)
    {
        Identity = identity;
        Handlers = handlers;
    }

    public PlayerWeaponIdentityView Identity { get; }

    public PlayerWeaponEventView Handlers { get; }

    public Func<double?>? FireSeconds { get; init; }

    public Func<PlayerWeaponAnimEvent, double?>? ActionSeconds { get; init; }

    public double? ClipSeconds(PlayerWeaponAnimEvent kind)
    {
        if (kind == PlayerWeaponAnimEvent.Fire) return FireSeconds?.Invoke();
        if (kind == PlayerWeaponAnimEvent.Reload) return ActionSeconds?.Invoke(kind);
        return null;
    }
}

internal sealed record PlayerAnimationEventHandlers
{
    public PlayerAnimationEventHandlers(
        Action<Action, Action?, Action> subscribe,
        Action<Action, Action?, Action> unsubscribe)
    {
        Subscribe = subscribe;
        Unsubscribe = unsubscribe;
    }

    public Action<Action, Action?, Action> Subscribe { get; }

    public Action<Action, Action?, Action> Unsubscribe { get; }
}

internal sealed record PlayerAnimationEvents
{
    public PlayerAnimationEvents(PlayerAnimationEventHandlers handlers, Func<float> actionPoints)
    {
        Handlers = handlers;
        ActionPoints = actionPoints;
    }

    public PlayerAnimationEventHandlers Handlers { get; }

    public Func<float> ActionPoints { get; }

    public Action<Action, Action?, Action> Subscribe => Handlers.Subscribe;

    public Action<Action, Action?, Action> Unsubscribe => Handlers.Unsubscribe;
}

internal sealed record PlayerMovementView
{
    public PlayerMovementView(PlayerMotionView motion, Func<bool> isSwimming)
    {
        Motion = motion;
        IsSwimming = isSwimming;
    }

    public PlayerMotionView Motion { get; }

    public Func<bool> IsSwimming { get; }

    public Func<MoveMode> Mode => Motion.Mode;

    public Func<float> SpeedRatio => Motion.SpeedRatio;

    public Func<Vector2> MoveDirection => Motion.MoveDirection;

    public Func<Vector2> PlanarVelocity => Motion.PlanarVelocity;

    public Func<bool> IsWalking => Motion.IsWalking;

    public Func<float> CrouchBlend => Motion.CrouchBlend;
}

internal sealed record PlayerCharacterView
{
    public PlayerCharacterView(PlayerPoseView pose)
    {
        Pose = pose;
    }

    public PlayerPoseView Pose { get; }

    public Func<string> CameraName => Pose.CameraName;

    public Func<string> BodySex => Pose.BodySex;

    public Func<bool> IsCharGenCameraActive => Pose.IsCharGenCameraActive;

    public Func<MoveDriver, bool> DriveMovement => Pose.DriveMovement;

    public Func<bool> IsSwimming => Pose.IsSwimming;
}

internal sealed record PlayerCombatView
{
    public PlayerCombatView(PlayerCombatGateView gates)
    {
        Gates = gates;
    }

    public PlayerCombatGateView Gates { get; }

    public Func<bool> CanAttack => Gates.CanAttack;

    public Func<bool> IsWeaponDrawn => Gates.IsWeaponDrawn;

    public Func<bool>? IsAiming => Gates.IsAiming;

    public Func<bool>? IsPipBoyOpen => Gates.IsPipBoyOpen;

    public Func<bool>? IsReloading => Gates.IsReloading;

    public Func<float> ActionPoints => Gates.ActionPoints;
}

internal sealed record PlayerRootView
{
    public PlayerRootView(CharacterBody3D body, PlayerMovementView movement, PlayerCharacterView character, PlayerCombatView combat)
    {
        Body = body;
        Movement = movement;
        Character = character;
        Combat = combat;
    }

    public CharacterBody3D Body { get; }

    public PlayerMovementView Movement { get; }

    public PlayerCharacterView Character { get; }

    public PlayerCombatView Combat { get; }
}

internal sealed record PlayerAnimationView
{
    public PlayerAnimationView(PlayerRootView root, PlayerAnimationEvents events)
    {
        Root = root;
        Events = events;
    }

    public PlayerRootView Root { get; }

    public PlayerAnimationEvents Events { get; }

    public PlayerWeaponView? Weapon { get; init; }

    public CharacterBody3D Body => Root.Body;

    public PlayerMovementView Movement => Root.Movement;

    public PlayerCharacterView Character => Root.Character;

    public PlayerCombatView Combat => Root.Combat;

    public Func<MoveMode> Mode => Movement.Mode;

    public Func<float> SpeedRatio => Movement.SpeedRatio;

    public Func<Vector2> MoveDirection => Movement.MoveDirection;

    public Func<Vector2> PlanarVelocity => Movement.PlanarVelocity;

    public Func<bool> IsWalking => Movement.IsWalking;

    public Func<bool> IsSwimming => Movement.IsSwimming;

    public Func<float> CrouchBlend => Movement.CrouchBlend;

    public Func<float> ActionPoints => Events.ActionPoints;

    public Func<bool> CanAttack => Combat.CanAttack;

    public Func<bool> IsWeaponDrawn => Combat.IsWeaponDrawn;

    public Func<bool> IsCharGenCameraActive => Character.IsCharGenCameraActive;

    public Func<string> CameraName => Character.CameraName;

    public Func<string> BodySex => Character.BodySex;

    public Func<MoveDriver, bool> DriveMovement => Character.DriveMovement;

    public Action<Action, Action?, Action> Subscribe => Events.Subscribe;

    public Action<Action, Action?, Action> Unsubscribe => Events.Unsubscribe;

    public Func<bool>? IsAiming => Combat.IsAiming;

    public Func<bool>? IsPipBoyOpen => Combat.IsPipBoyOpen;

    public Func<bool>? IsReloading => Combat.IsReloading;

    public Func<int?>? WeaponAnimationType => Weapon?.Identity.AnimationType;

    public Func<string?>? WeaponKey => Weapon?.Identity.Key;

    public Func<IReadOnlyList<string>?>? WeaponMods => Weapon?.Identity.Mods;

    public Func<UpperBodyLayerProfile>? UpperBodyProfile => Weapon?.Identity.Profile;

    public Action<Action<PlayerWeaponAnimEvent>>? SubscribeWeaponAnim => Weapon?.Handlers.Subscribe;

    public Action<Action<PlayerWeaponAnimEvent>>? UnsubscribeWeaponAnim => Weapon?.Handlers.Unsubscribe;

    public double? ClipSeconds(PlayerWeaponAnimEvent kind) => Weapon?.ClipSeconds(kind);

    public float PlanarSpeed() => (float)new Vector2((float)Body.Velocity.X, (float)Body.Velocity.Z).Length();
}
