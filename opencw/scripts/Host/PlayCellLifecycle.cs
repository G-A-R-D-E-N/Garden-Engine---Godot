using System;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenuFlow;

namespace OpenCommonwealth;

internal static class PlayCellLifecycle
{
    public const string EnvironmentNodeName = "Environment";
    private static readonly RigBakeFlightGate RigFlights = new();
    private static readonly object RigBakeSerial = new();

    public static int PendingRigBakeCount => RigFlights.PendingCount;

    public static void DepartCell(Node host, Node3D cell, Node3D player, Node? audio, IPlaySaveHost saveHost, Action<Node, Node> detachCell)
    {
        using var transition = AutosaveCellResetHost.BeginCellTransition();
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
        PlayTravelHost.BindWorld(host, WorldspaceCatalog.KeyOfManifest(manifestPath));
        LeveledSpawnHost.PlayerOutdoors(host, PlayTravelHost.CurrentWorld);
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
        EnsureFirstPersonArms(player);
        var sex = player.BodySex;
        if (PlayerRigBakerMain.IsRigCurrent(sex, prewar))
        {
            AttachCachedRigAsync(player, sex, prewar);
            return;
        }
        var request = PlayerRigBakerMain.CreateRuntimeRigRequest(sex, prewar);
        Action<bool, bool> onComplete = (ok, baked) =>
        {
            if (!ok)
            {
                GD.PushWarning($"[PlayerRigBaker] Skipped applying player rig ({sex}, prewar={prewar}): background rig bake failed.");
                return;
            }
            if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
            {
                GD.PushWarning($"[PlayerRigBaker] Skipped applying player rig ({sex}, prewar={prewar}): player is no longer in the scene tree.");
                return;
            }
            try
            {
                ApplyPlayerRig(player, sex, prewar, baked);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PushWarning($"[PlayerRigBaker] Failed to apply baked player rig ({sex}, prewar={prewar}): {ex.Message}");
            }
        };
        if (!RigFlights.TryJoinOrStart(request.Output, onComplete)) return;
        _ = Task.Run(() => RunBackgroundRigBake(request));
    }

    private static void EnsureFirstPersonArms(PlayerController player)
    {
        if (player.FirstPersonModelPath != PlayerRigBakerMain.FirstPersonOutput) return;
        var request = PlayerRigBakerMain.CreateRuntimeRigRequest("male", prewar: false, firstPerson: true);
        if (PlayerRigBakerMain.IsBakedRigCurrent(request.Output)) return;
        Action<bool, bool> onComplete = (_, baked) =>
        {
            if (baked && GodotObject.IsInstanceValid(player) && player.IsInsideTree()) player.ReplaceFirstPersonArms();
        };
        if (!RigFlights.TryJoinOrStart(request.Output, onComplete)) return;
        _ = Task.Run(() => RunBackgroundRigBake(request));
    }

    private static void RunBackgroundRigBake(PlayerRigBakerMain.RuntimeRigRequest request)
    {
        PlayerRigBakerMain.PreparedRuntimeRig prepared;
        try
        {
            lock (RigBakeSerial)
            {
                OpenCommonwealth.Services.Materials.OpenPbr.GiEmission.DeferReads = true;
                try { prepared = PlayerRigBakerMain.PrepareRuntimeRig(request); }
                finally { OpenCommonwealth.Services.Materials.OpenPbr.GiEmission.DeferReads = false; }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[PlayerRigBaker] Background rig bake failed: {ex.Message}");
            prepared = PlayerRigBakerMain.FailPrepared(request, ex.Message);
        }
        Callable.From(() => FinishBackgroundRigBake(request.Output, prepared)).CallDeferred();
    }

    private static void FinishBackgroundRigBake(string rigKey, PlayerRigBakerMain.PreparedRuntimeRig prepared)
    {
        bool ok = false;
        bool baked = false;
        try
        {
            if (prepared.Rig is { } readyRig && GodotObject.IsInstanceValid(readyRig.Root))
                OpenCommonwealth.Services.Hkx.NifSkinConverter.ApplyDeferredGi(readyRig.Root);
            ok = PlayerRigBakerMain.CommitPreparedRig(prepared, out baked);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[PlayerRigBaker] Main-thread rig commit failed: {ex.Message}");
        }
        finally
        {
            RigFlights.CompleteAndNotify(rigKey, ok, baked);
        }
    }

    private static void AttachCachedRigAsync(PlayerController player, string sex, bool prewar)
    {
        var path = PlayerController.RigFor(sex, prewar);
        if (string.IsNullOrWhiteSpace(path) || !ResourceLoader.Exists(path))
        {
            ApplyPlayerRig(player, sex, prewar, baked: false);
            return;
        }
        var status = ResourceLoader.LoadThreadedGetStatus(path);
        if (status == ResourceLoader.ThreadLoadStatus.Loaded)
        {
            ApplyPlayerRig(player, sex, prewar, baked: false);
            return;
        }
        if (status != ResourceLoader.ThreadLoadStatus.InProgress)
        {
            var err = ResourceLoader.LoadThreadedRequest(path);
            if (err != Error.Ok)
            {
                ApplyPlayerRig(player, sex, prewar, baked: false);
                return;
            }
        }
        if (player.GetNodeOrNull<PlayerRigLoadWaiter>(PlayerRigLoadWaiter.NodeName) is { } existing && GodotObject.IsInstanceValid(existing))
        {
            existing.Configure(player, sex, prewar, path);
            return;
        }
        var waiter = new PlayerRigLoadWaiter { Name = PlayerRigLoadWaiter.NodeName, ProcessMode = Node.ProcessModeEnum.Always };
        waiter.Configure(player, sex, prewar, path);
        player.AddChild(waiter);
    }

    internal static void ApplyPlayerRig(PlayerController player, string sex, bool prewar, bool baked)
    {
        var path = PlayerController.RigFor(sex, prewar);
        if ((prewar || !player.IsWornBody) && (baked || player.CharacterModelPath != path)) player.SetCharacterModel(path, baked);
        if (!prewar) player.RefreshWornBody();
    }

    public static void AbandonTitleLoad() => TitleLoadHandoff.AbandonIfArmed();

    public static void ApplyCharacterAppearance(IUiPlayer? player, CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (player is PlayerController controller && GodotObject.IsInstanceValid(controller))
            controller.ApplyAppearanceState(state);
    }

    public static void RecordUnchangedCharacterAppearance(IUiPlayer? player, CharGenAppearanceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (player is PlayerController controller && GodotObject.IsInstanceValid(controller))
            controller.RecordUnchangedAppearanceState(state);
    }

    public static void SetPlayerDisplayName(IUiPlayer? player, string? name)
    {
        if (player is PlayerController controller && GodotObject.IsInstanceValid(controller))
            controller.SetDisplayName(name);
    }
}

internal sealed partial class PlayerRigLoadWaiter : Node
{
    internal const string NodeName = "PlayerRigLoadWaiter";
    private PlayerController? _player;
    private string _sex = "";
    private bool _prewar;
    private string _path = "";
    internal bool IsPrewar => _prewar;

    internal void Configure(PlayerController player, string sex, bool prewar, string path)
    {
        _player = player;
        _sex = sex;
        _prewar = prewar;
        _path = path;
    }

    public override void _Process(double delta)
    {
        if (_player is null || !GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree())
        {
            QueueFree();
            return;
        }
        var status = ResourceLoader.LoadThreadedGetStatus(_path);
        if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            return;
        var player = _player;
        var sex = _sex;
        var prewar = _prewar;
        _player = null;
        QueueFree();
        try
        {
            PlayCellLifecycle.ApplyPlayerRig(player, sex, prewar, baked: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[PlayerRigBaker] Failed to apply threaded player rig ({sex}, prewar={prewar}): {ex.Message}");
        }
    }
}
