using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class SanctuaryPlacement
{
    private readonly System.Diagnostics.Stopwatch _loadWallClock = new();
    private double _waited;
    private double _fallRecoveryWaited;
    private bool _fallRecoveryRefused;
    private bool _fallRecoveryOwnsFocus;
    private Godot.Collections.Dictionary _placeHit = [];
    private int _placeResident;

    internal void StartClock()
    {
        _loadWallClock.Restart();
        _waited = 0;
        _fallRecoveryWaited = 0;
        _fallRecoveryRefused = false;
        _fallRecoveryOwnsFocus = false;
        ClearStagedPlacement();
    }

    internal void ClearStagedPlacement()
    {
        _placeHit.Dispose();
        _placeHit = [];
        _placeResident = 0;
    }

    internal static void ConfigurePlayerOnEnterTree(Node host)
    {
        var prewar = PlayerRigBakerMain.PrewarOutput("male");
        if (host.GetNodeOrNull<PlayerController>("Player") is { } player)
        {
            player.ProcessMode = Node.ProcessModeEnum.Disabled;
            if (ResourceLoader.Exists(prewar)) player.CharacterModelPath = prewar;
        }
    }

    internal static void HandleUncompiled(Node host, SanctuaryTitleLoad title, string manifestPath)
    {
        if (SanctuaryTitleLoad.PendingSlot() is { } slot)
        {
            host.SetProcess(false);
            host.SetPhysicsProcess(false);
            title.ReturnToTitle(host, slot, "the pre-war Sanctuary is not compiled");
            return;
        }
        GD.PushWarning($"Pre-war Sanctuary is not compiled ({manifestPath}); loading the test level instead.");
        LimitedModeBanner.ShowOnRoot(host.GetTree(), "TEST LEVEL: the pre-war Sanctuary is not compiled, so this is not the game.", host);
        host.SetProcess(false);
        host.GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, SanctuaryPlacementRules.FallbackScene);
        host.SetPhysicsProcess(false);
    }

    internal static void AttachDoors(Node host, PlayerController player)
    {
        var doors = new DoorToggle { Name = "DoorToggle" };
        host.AddChild(doors);
        player.GetNode<PlayerInteraction>("Interaction").Activated += doors.Activate;
    }

    internal bool TryCheckPlacement(
        Node3D host,
        WorldspaceStreamer streamer,
        Vector3 start,
        double delta,
        out bool startResident,
        out Godot.Collections.Dictionary hit,
        out int resident,
        out bool timedOut)
    {
        resident = streamer.ResidentCount;
        var startCell = WorldGrid.ToGrid(start);
        _waited = SanctuaryPlacementRules.AdvanceWait(_waited, delta, streamer.IsCellStillLoading(startCell.X, startCell.Y));
        startResident = streamer.IsCellResident(startCell.X, startCell.Y);
        timedOut = SanctuaryPlacementRules.IsTimedOut(_waited);
        if (!SanctuaryPlacementRules.ShouldProbeFloor(startResident, timedOut))
        {
            hit = [];
            return false;
        }
        if (host.GetWorld3D()?.DirectSpaceState is not { } space)
        {
            hit = [];
            return true;
        }
        using var query = PhysicsRayQueryParameters3D.Create(
            start + Vector3.Up * SanctuaryPlacementRules.ProbeAboveMeters,
            start + Vector3.Down * SanctuaryPlacementRules.ProbeBelowMeters,
            PhysicsLayers.PlayerMask);
        if (host.GetNodeOrNull<PhysicsBody3D>("Player") is { } player && GodotObject.IsInstanceValid(player))
            query.Exclude = [player.GetRid()];
        hit = space.IntersectRay(query);
        return true;
    }

    internal void StagePlacement(Godot.Collections.Dictionary hit, int resident)
    {
        if (!ReferenceEquals(_placeHit, hit)) _placeHit.Dispose();
        _placeHit = hit;
        _placeResident = resident;
    }

    internal void FinishStartup(Node3D host, UnifiedPlayRuntimeHost play, WorldspaceStreamer streamer, PlayerController player, Vector3 start, float yaw)
    {
        var (hit, resident) = (_placeHit, _placeResident);
        _placeHit = [];
        var point = start;
        var ground = "no floor under the saved start";
        using (hit)
        {
            if (hit.Count > 0)
            {
                using var posVar = hit["position"];
                point = (Vector3)posVar;
                using var colliderVar = hit["collider"];
                ground = $"floor found at y={point.Y:0.00} on {colliderVar.As<Node>()?.GetParent()?.Name}";
            }
        }
        var wallSeconds = _loadWallClock.Elapsed.TotalSeconds;
        GD.Print($"[Sanctuary] {resident} cells resident after {wallSeconds:0.0}s wall ({_waited:0.0}s sim); {ground} (start y={start.Y:0.00}).");
        StartupTimeline.Time("player placed", () => player.TeleportTo(point + Vector3.Up * SanctuaryPlacementRules.FloorClearanceMeters, yaw));
        StartupTimeline.Time("exterior audio attached", () => play.AttachExteriorAudio(host, streamer, WorldGrid.ToGrid(point), player));
        StartupTimeline.Time("world streaming ended", () => { streamer.LoadingMode = false; });
        streamer.MaxInflight = 1;
    }

    internal bool NeedsFallRecovery(bool inInterior, bool traveling, double playerY, double startY, float fallLimit) =>
        SanctuaryPlacementRules.NeedsFallRecovery(inInterior, traveling, _fallRecoveryRefused, playerY, startY, fallLimit);

    internal void ResetFallRecoveryWait() => _fallRecoveryWaited = 0;

    internal void MarkRecoveryFocusOwned() => _fallRecoveryOwnsFocus = true;

    internal void ClearRecoveryFocusOwnership() => _fallRecoveryOwnsFocus = false;

    internal void CancelFallRecovery(CanvasLayer? loading = null, WorldspaceStreamer? streamer = null, PlayerController? player = null)
    {
        bool ownedPlayer = _fallRecoveryRefused;
        _fallRecoveryRefused = false;
        _fallRecoveryWaited = 0;
        if (loading is not null) loading.Visible = false;
        if (_fallRecoveryOwnsFocus && streamer is not null)
        {
            streamer.FocusOverride = null;
            _fallRecoveryOwnsFocus = false;
        }
        if (ownedPlayer && player is not null)
            player.ProcessMode = Node.ProcessModeEnum.Inherit;
    }

    internal FallRecoveryOutcome RecoverFromFall(
        Node3D host,
        WorldspaceStreamer streamer,
        PlayerController player,
        CanvasLayer loading,
        (Vector3 Start, float Yaw) destination,
        double delta,
        bool awayFromHome,
        out Vector3? movedStart)
    {
        movedStart = null;
        var (start, yaw) = destination;
        var startCell = WorldGrid.ToGrid(start);
        bool resident = streamer.IsCellResident(startCell.X, startCell.Y);
        var space = host.GetWorld3D()?.DirectSpaceState;
        using var query = PhysicsRayQueryParameters3D.Create(
            start + Vector3.Up * SanctuaryPlacementRules.ProbeAboveMeters,
            start + Vector3.Down * SanctuaryPlacementRules.ProbeBelowMeters,
            PhysicsLayers.PlayerMask);
        if (GodotObject.IsInstanceValid(player))
            query.Exclude = [player.GetRid()];
        using var hit = space is not null ? space.IntersectRay(query) : new Godot.Collections.Dictionary();
        _fallRecoveryWaited = SanctuaryPlacementRules.AdvanceFallRecoveryWait(_fallRecoveryWaited, delta);
        var outcome = SanctuaryPlacementRules.DecideFallRecovery(resident, hit.Count > 0, awayFromHome, _fallRecoveryWaited);
        if (outcome == FallRecoveryOutcome.Wait)
        {
            if (!_fallRecoveryRefused)
            {
                GD.PrintErr("[Sanctuary] fall recovery refused: the start cell or floor is not ready; waiting for ground.");
                Show(loading, "RETURNING TO SAFETY\nWaiting for the start area to load.");
            }
            _fallRecoveryRefused = true;
            player.ProcessMode = Node.ProcessModeEnum.Disabled;
            streamer.FocusOverride = start;
            _fallRecoveryOwnsFocus = true;
            return outcome;
        }
        if (outcome == FallRecoveryOutcome.ReturnHome)
        {
            _fallRecoveryWaited = 0;
            _fallRecoveryRefused = true;
            player.ProcessMode = Node.ProcessModeEnum.Disabled;
            GD.PushWarning("[Sanctuary] away fall recovery timed out; returning to home worldspace.");
            Show(loading, "RETURNING TO SAFETY\nReturning to the home area.");
            return outcome;
        }
        Vector3 targetPoint;
        if (outcome == FallRecoveryOutcome.RecoverAtFloor)
        {
            using var posVar = hit["position"];
            targetPoint = (Vector3)posVar + Vector3.Up * SanctuaryPlacementRules.FloorClearanceMeters;
            GD.Print("[Sanctuary] player fell out of the world, returning to the start floor.");
        }
        else
        {
            if (resident && space is not null) movedStart = SurfaceInColumn(space, start, player);
            targetPoint = movedStart is { } surface ? surface + Vector3.Up * SanctuaryPlacementRules.FloorClearanceMeters : start;
            GD.PushWarning($"[Sanctuary] fall recovery timed out; releasing player at y={targetPoint.Y:0.00}.");
        }
        player.TeleportTo(targetPoint, yaw);
        player.ProcessMode = Node.ProcessModeEnum.Inherit;
        streamer.FocusOverride = null;
        _fallRecoveryOwnsFocus = false;
        loading.Visible = false;
        _fallRecoveryRefused = false;
        _fallRecoveryWaited = 0;
        return outcome;
    }

    private static Vector3? SurfaceInColumn(PhysicsDirectSpaceState3D space, Vector3 point, PlayerController player) =>
        SanctuaryPlacementRules.SurfaceInColumn<Vector3>((from, to) =>
        {
            using var query = PhysicsRayQueryParameters3D.Create(
                point + Vector3.Up * from,
                point + Vector3.Up * to,
                PhysicsLayers.PlayerMask);
            if (GodotObject.IsInstanceValid(player))
                query.Exclude = [player.GetRid()];
            using var hit = space.IntersectRay(query);
            if (hit.Count == 0) return null;
            using var position = hit["position"];
            return (Vector3)position;
        });

    internal static string Refuse(string refusal, WorldspaceStreamer streamer, CanvasLayer loading, Node3D host, PlayerController? player)
    {
        GD.PrintErr($"[Sanctuary] {refusal}");
        RestoreDefaults(streamer);
        streamer.SetProcess(false);
        Show(loading, refusal);
        host.SetPhysicsProcess(false);
        if (player is not null) player.ProcessMode = Node.ProcessModeEnum.Disabled;
        return refusal;
    }

    internal static string FailStartup(string reason, PlayHost host, PlayerController? player, CanvasLayer loading, WorldspaceStreamer? streamer = null)
    {
        if (streamer is not null) RestoreDefaults(streamer);
        var failure = SanctuaryPlacementRules.FormatStartupFailure(reason);
        host.FailStartup(player, failure);
        Show(loading, $"STARTUP FAILED\n{failure}");
        return failure;
    }

    private static void Show(CanvasLayer loading, string text) => LoadingCardMessage.Show(new GodotLoadingCard(loading), text);

    private readonly struct GodotLoadingCard(CanvasLayer layer) : ILoadingCard
    {
        public string Text { set => layer.GetNode<Label>("Text").Text = value; }
        public bool TextVisible { set => layer.GetNode<Label>("Text").Visible = value; }
        public float ShadeAlpha { set { if (layer.GetNodeOrNull<ColorRect>("Shade") is { } shade) shade.Color = shade.Color with { A = value }; } }
        public bool Visible { set => layer.Visible = value; }
    }

    private static void RestoreDefaults(WorldspaceStreamer streamer)
    {
        streamer.StartCellOnly = false;
        streamer.LoadingMode = false;
        streamer.MaxInflight = 2;
        streamer.FullRadius = 2;
    }

    internal string FormatPlacementFailure(string reason, int resident, WorldspaceStreamer streamer, bool first, CanvasLayer loading)
    {
        var failure = SanctuaryPlacementRules.FormatPlacementFailure(
            reason,
            resident,
            streamer.QueuedCount,
            streamer.InflightCount,
            streamer.DescribeOldestLoad(),
            _loadWallClock.Elapsed.TotalSeconds);
        if (first) GD.PrintErr($"[Sanctuary] PLACEMENT FAILED: {failure}; the player stays disabled and placement keeps retrying.");
        Show(loading, $"COULD NOT PLACE THE PLAYER\n{failure}");
        return failure;
    }
}
