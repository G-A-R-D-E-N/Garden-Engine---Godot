using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.MainMenuFlow;

namespace OpenCommonwealth;

internal static class PlayCellSceneSession
{
    public const string DefaultSaveDirectory = GameSaveService.DefaultDirectory;

    public static bool HasActiveRecords => GameLoader.ActiveRecords is not null;

    public static bool ArmTitleLoad(string slot, string directory) =>
        TitleLoadHandoff.TryArm(slot, directory);

    public static void ClearTitleLoad() => TitleLoadHandoff.Clear();

    public static bool CanUsePauseSlot(Node3D cellRoot, bool writing, PapyrusRuntime? activePapyrus) =>
        GameSaveService.LoadBlockReason(cellRoot) is null
        && (!writing || (PapyrusRuntime.Of(cellRoot) is { Session: not null } runtime
            && runtime == activePapyrus && runtime.IsInsideTree() && !runtime.IsQueuedForDeletion()));

    public static void OnCellExit(Node3D cellRoot, string directory) =>
        GameSaveService.OnCellExit(cellRoot, directory);

    public static void ApplyPlayerRigMaterials(Node3D player) =>
        Services.Materials.SkinScatterBake.ApplyToRig(player);

    public static void ResolveTitleLoad(Node3D cellRoot, Action<string> setSaveDirectory, out bool titleLoadWaiting, Action<string>? warned)
    {
        var papyrus = PapyrusRuntime.Of(cellRoot);
        var readiness = papyrus is null || (papyrus.Session is not null && !papyrus.Loading) ? TitleLoadReadiness.Ready
            : papyrus.LoadFailure is not null ? TitleLoadReadiness.Failed : TitleLoadReadiness.Loading;
        var poll = TitleLoadHandoff.Poll(readiness, (id, directory) =>
        {
            setSaveDirectory(directory);
            return GameSaveService.Load(id, cellRoot, directory);
        }, out var slot);
        if (poll == TitleLoadPoll.Waiting)
        {
            titleLoadWaiting = true;
            return;
        }
        titleLoadWaiting = false;
        if (poll == TitleLoadPoll.Applied) return;
        if (poll == TitleLoadPoll.Failed)
        {
            GD.PushWarning($"[PlayCell] Could not load save {slot}; restoring the cell instead.");
            warned?.Invoke($"Could not load save {slot}.");
        }
        GameSaveService.RestoreCell(cellRoot);
    }

    public static void BindCellEffects(Node3D cellRoot)
    {
        DecalMaterialHydrator.Hydrate(cellRoot);
        GlassMaterialHydrator.Hydrate(cellRoot);
        EffectMaterialHydrator.Hydrate(cellRoot);
        NifVisibilityRestStateApplier.Apply(cellRoot);
        ReferenceEnable.Register(cellRoot);
        Services.Effects.FxBinder.BindCell(cellRoot);
        Services.Audio.SoundMarkerEmitter.Bind(cellRoot);
    }

    public static void EnsurePlayerRig(Node3D? player) =>
        PlayHost.EnsurePlayerRig(player as PlayerController, prewar: false);

    public static Node? AttachStartupAudio(Node host, Node3D cellRoot, Node3D? player)
    {
        EngineLiveState.Readiness.Pending(Subsystem.Audio);
        Node? audio;
        try { audio = CellAudio.Attach(host, cellRoot, player as PlayerController); }
        catch (Exception ex)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Audio, ex);
            throw;
        }
        if (EngineLiveState.Readiness.StatusOf(Subsystem.Audio).State == ReadyState.Pending)
            EngineLiveState.Readiness.Ready(Subsystem.Audio);
        return audio;
    }

    public static Node? AttachAudio(Node host, Node3D cellRoot, Node3D? player) =>
        CellAudio.Attach(host, cellRoot, player as PlayerController);

    private static StringName? _cellFormKeyMetaSn;

    public static string? CellFormKeyOf(Node3D? root)
    {
        if (root is null || !GodotObject.IsInstanceValid(root))
            return null;
        var key = _cellFormKeyMetaSn ??= new(CellCompiler.CellFormKeyMetadata);
        if (!root.HasMeta(key))
            return null;
        using var meta = root.GetMeta(key);
        return meta.AsString();
    }

    public static void NotifyCompanionArrived(Node3D player) => CompanionCarry.Arrived(player);

    public static bool TryDoorLanding(SceneTree tree, string doorKey, Transform3D landing, out Vector3 position, out float yaw, out string doorName)
    {
        if (PlayCellSpawnSearch.DoorByKey(tree, doorKey) is { } door)
        {
            var world = (door.GetParent() as Node3D)?.GlobalTransform ?? Transform3D.Identity;
            var target = world * landing;
            position = target.Origin;
            yaw = (float)target.Basis.GetEuler().Y;
            doorName = door.Name;
            return true;
        }
        position = default;
        yaw = 0f;
        doorName = string.Empty;
        return false;
    }
}
