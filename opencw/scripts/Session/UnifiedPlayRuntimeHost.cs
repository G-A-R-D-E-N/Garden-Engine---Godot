using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal enum PlayHostMode { Cell, Sanctuary, World }

internal sealed class UnifiedPlayRuntimeHost(PlayHostMode mode, string tag)
{
    private readonly ExteriorAudioLifecycle<Node> _exteriorAudio = new(node => { node.GetParent()?.RemoveChild(node); node.Free(); });
    private Vector2I? _audioGrid;

    public PlayHostMode Mode { get; } = mode;
    public PlayHost Host { get; } = new(tag);
    public string SaveDirectory { get; set; } = GameSaveService.DefaultDirectory;
    public bool ArrivalFellBack { get; set; }

    private PlayCellTravelHelper Travel => Host.Travel;

    public static void AdoptPlayer(Node3D player)
    {
        player.ProcessMode = Node.ProcessModeEnum.Disabled;
        PlayHost.RegisterPlayer(player);
    }

    public bool Save(Node host, bool allowed, string slot) =>
        PlayHost.SaveSlot(allowed, true, slot, Travel.SaveRoot(host), SaveDirectory);

    public bool Load(Node host, bool allowed, WorldspaceStreamer streamer, string slot)
    {
        if (!PlayHost.SaveSlot(allowed, false, slot, Travel.SaveRoot(host), SaveDirectory)) return false;
        if (Travel.StreamerParked) streamer.ClearAll();
        return true;
    }

    public void Autosave(Node host, WorldspaceStreamer streamer) => Travel.Autosave(host, streamer, SaveDirectory);

    public void TickExteriorAudio(Node host, WorldspaceStreamer streamer, Node3D player)
    {
        if (Travel.InInterior || Travel.Traveling) return;
        var grid = WorldGrid.ToGrid(player.GlobalPosition);
        if (Mode == PlayHostMode.World && _audioGrid != grid && streamer.IsCellResident(grid.X, grid.Y))
        {
            _exteriorAudio.Clear();
            _audioGrid = grid;
        }
        AttachExteriorAudio(host, streamer, grid, player);
    }

    public void AttachExteriorAudio(Node host, WorldspaceStreamer streamer, Vector2I grid, Node3D player) =>
        _exteriorAudio.Attach(() => streamer.AttachCellAudio(host, grid, player as PlayerController, CellAudio.Attach));

    public void EnterInterior<T>(T host, WorldspaceStreamer streamer, Node3D player, TravelStep step, Transform3D landing) where T : Node, IPlayInteriorHost
    {
        var cell = _exteriorAudio.LoadInterior(() => GD.Load<PackedScene>(step.ScenePath!)?.Instantiate<Node3D>());
        if (cell is null) { GD.PrintErr($"{tag} could not load {step.ScenePath}."); return; }
        Travel.EnterInterior(host, streamer, player, step, cell, SaveDirectory);
        BeginArrival(player, streamer, landing.Origin + Vector3.Up * 0.05f, (float)landing.Basis.GetEuler().Y, false);
        GD.Print($"{tag} entered interior {step.CellKey} at {landing.Origin}");
    }

    public void ReturnToExterior(Node host, WorldspaceStreamer streamer, Node3D player, Transform3D landing)
    {
        Travel.ReturnToExterior(host, SaveDirectory);
        streamer.FocusOverride = landing.Origin;
        BeginArrival(player, streamer, landing.Origin, (float)landing.Basis.GetEuler().Y, true);
        GD.Print($"{tag} returned to the exterior at {landing.Origin}");
    }

    public void ReleasePlayer(Node host, WorldspaceStreamer streamer, Node3D player, Vector3 point)
    {
        PlayHost.Teleport(player, point, Travel.ArrivalYaw);
        player.ProcessMode = Node.ProcessModeEnum.Inherit;
        CompanionCarry.Arrived(player);
        if (Travel.ArrivalIsExterior)
        {
            _exteriorAudio.Clear();
            var grid = WorldGrid.ToGrid(point);
            _audioGrid = grid;
            Callable.From(() => AttachExteriorAudio(host, streamer, grid, player)).CallDeferred();
        }
        Travel.Traveling = false;
    }

    private void BeginArrival(Node3D player, WorldspaceStreamer streamer, Vector3 point, float yaw, bool exterior)
    {
        ArrivalFellBack = false;
        Travel.BeginArrival(player, streamer, point, yaw, exterior);
    }
}
