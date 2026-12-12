using Godot;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenuFlow;

namespace OpenCommonwealth;

internal static class PlayCellLifecycle
{
    public const string EnvironmentNodeName = "Environment";

    public static void DepartCell(Node host, Node3D cell, Node3D player, Node? audio, IPlaySaveHost saveHost, Action<Node, Node> detachCell)
    {
        GameSaveService.Remember(cell);
        saveHost.Autosave();
        CompanionCarry.Rescue(cell, true);
        detachCell(host, cell);
        NpcPuppetSpawner.DespawnAll(cell);
        ReferenceEnable.Forget(cell);
        PackageRefIndex.Forget(cell);
        audio?.QueueFree();
        player.Reparent(host, true);
        host.RemoveChild(cell);
        cell.QueueFree();
        SmokeStack.Instance?.ResetForTransition();
    }

    public static void BindWorldspace(Node host, string manifestPath)
    {
        host.GetNodeOrNull<Lighting.EnvironmentController>(EnvironmentNodeName)?.BindWorldspaceClimate(manifestPath);
        if (host.GetViewport() is { } viewport) Lighting.LightingQuality.ApplyViewport(viewport);
    }

    public static bool SaveSlot(bool allowed, bool writing, string slot, Node root, string directory) =>
        allowed && (writing ? GameSaveService.Save(slot, root, directory) : GameSaveService.Load(slot, root, directory));

    public static bool SaveBedSlot(bool allowed, string slot, Node root, string directory) =>
        allowed && GameSaveService.SaveAtBed(slot, root, directory);

    public static void SpawnCellActors(Node3D cell, bool restore) =>
        InteriorCellPipeline.SpawnCellActors(cell, restore);

    public static void PrepareInterior(Node host, Node3D cell, string scenePath, PlayerController? player, IPlayInteriorHost adapter, Action<Node, Node> cellLoaded) =>
        InteriorCellPipeline.PrepareInterior(host, cell, scenePath, player, adapter, cellLoaded);

    public static void EnsurePlayerRig(PlayerController? player, bool prewar)
    {
        if (player == null) return;
        var sex = player.BodySex;
        if (!PlayerRigBakerMain.EnsureRig(sex, prewar, out var baked)) return;
        var path = PlayerController.RigFor(sex, prewar);
        if (!player.IsWornBody && (baked || player.CharacterModelPath != path)) player.SetCharacterModel(path, baked);
        if (!prewar) player.RefreshWornBody();
    }

    public static void AbandonTitleLoad() => TitleLoadHandoff.AbandonIfArmed();

    public static void ApplyCharacterAppearance(IUiPlayer? player, CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (player is PlayerController controller && GodotObject.IsInstanceValid(controller))
            controller.ApplyAppearanceState(state);
    }
}
