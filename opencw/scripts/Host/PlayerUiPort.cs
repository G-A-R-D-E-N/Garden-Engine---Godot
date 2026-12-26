using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Vats;

namespace OpenCommonwealth;

internal interface IPlayerUiPort
{
    bool MenuBlocksDialogue { get; }

    void PostDialogueWarning(string text);

    bool ShowDeathScreen(string saveDirectory, Func<DeathChoice, string?, string?> perform);

    bool OpenDeathLoadMenu(string saveDirectory, Func<string, bool> loadSlot, Action? onCancelled = null) => false;

    bool BeginVatsRun(
        Node3D owner,
        Func<WeaponController> weapons,
        VatsCritMeter critMeter,
        Func<float> actionPoints,
        Func<float> maxActionPoints,
        Action<float> spendActionPoints,
        Camera3D camera,
        Node3D? initial,
        Action<VatsOutcome> done,
        Action<Node3D>? focused);
}

internal interface ILootPort
{
    bool LootIsOpen { get; }

    void OpenContainerLoot(Node3D node);

    bool OpenActorLoot(Node3D node, bool dead = true);

    bool OpenPickpocketLoot(Node3D node);
}

public interface IUiPlayer
{
    Node3D PlayerNode { get; }

    bool HudSneaking { get; }

    bool HudFirstPerson => true;

    bool HudAiming => false;

    bool HudOnMount => false;

    bool HudCommandMode => false;

    float? HudEyeHeight => null;

    Node3D? HudAimedNode(float range);

    ActivationPromptText? HudPrompt();

    string HudCarriedName();

    double HudHoldProgress();

    float HudActionPoints { get; }

    float HudMaxActionPoints { get; }

    double HudBreath => 1;

    double HudBreathMax => 1;

    bool HudBreathVisible => false;

    WeaponController HudWeapons { get; }

    PlayerEquipment HudEquipment { get; }

    IScopeSource HudScopeSource { get; }

    PowerArmorSession? HudArmorSession { get; }

    bool HudPipBoyLightActive => false;

    void SetHudPipBoyLight(bool on) { }

    event Action<string> HudActivationNoticed;

    InventoryEquipBinding HudEquipBinding(UiDataSources sources, PipBoyHolotapeService? holotapes = null);

    float LookMouseSens { get; set; }

    bool LookInvertY { get; set; }

    (float MoveDead, float LookDead) StickDeadzones();

    bool ApplyStickDeadzones(float move, float look);

    string CharGenSex { get; }

    CharGenAppearanceState? CharGenAppearance { get; }

    bool CharGenRigAvailable(string sex);

    void CharGenSexPan(float direction);

    void CharGenTurn(float deltaRadians);

    void CharGenZoomTo(CharGenZoomMode mode);

    void CharGenMenuActive(bool active);

    void CharGenPapyrusActive(bool active);

    void CharGenHeadDrag(float dx, float dy);

    bool CharGenSexSwapInProgress { get; }

    bool CharGenInterruptBlocked => CharGenSexSwapInProgress;

    void CharGenSpouseAppearance(CharGenAppearanceState state) { }

    CharGenAppearanceState? CharGenSpouseAppearanceFor(string sex) => null;
}

internal static class PlayerUi
{
    public static Action<IUiPlayer>? EnteredTree { get; set; }

    public static Func<bool>? EscapeOwned { get; set; }

    public static Func<bool>? PipBoyOpenReader { get; set; }

    public static Action? HitLanded { get; set; }

    public static Func<Vector2, Vector2>? LookScaler { get; set; }

    public static Func<bool>? InvertLookReader { get; set; }

    public static Func<string?>? BodySexReader { get; set; }

    public static IPlayerUiPort? Port { get; set; }

    public static Func<string, ITagResolver?>? TagResolverFor { get; set; }

    public static Func<IActivationHandler, IActivationHandler>? BookWrap { get; set; }

    public static Func<IActivationHandler>? TerminalHandler { get; set; }

    public static Func<Node3D, CharacterBody3D?, Func<Node3D?>?, Action<Vector2>?, bool>? OpenWorkshopMenu { get; set; }

    public static Func<Node3D, bool>? OpenWorkbenchMenu { get; set; }


    public static Func<string, Action<bool>, LockpickStartResult>? StartLockpickMenu { get; set; }
}

public enum LockpickStartResult
{
    Failed,
    Refused,
    Opened,
}
