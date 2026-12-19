using System;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class PlayArrival
{
    private readonly string _tag;
    private readonly PlayExteriorAudio _audio;
    private readonly PlayHost _host;

    public PlayArrival(string tag, PlayExteriorAudio audio, PlayHost host)
    {
        _tag = tag;
        _audio = audio;
        _host = host;
    }

    public bool FellBack { get; set; }

    public PlayCellTravelHelper Travel => _host.Travel;

    public void EnterInterior<T>(T host, WorldspaceStreamer streamer, Node3D player, TravelStep step, Transform3D landing, string directory) where T : Node, IPlayInteriorHost
    {
        var cell = _audio.LoadInterior(() =>
        {
            using var packed = GD.Load<PackedScene>(step.ScenePath!);
            return packed?.Instantiate<Node3D>();
        });
        if (cell is null) { GD.PrintErr($"{_tag} could not load {step.ScenePath}."); return; }
        Travel.EnterInterior(host, streamer, player, step, cell, directory);
        BeginArrival(player, streamer, landing.Origin + Vector3.Up * 0.05f, (float)landing.Basis.GetEuler().Y, false);
        GD.Print($"{_tag} entered interior {step.CellKey} at {landing.Origin}");
    }

    public void ReturnToExterior(Node host, WorldspaceStreamer streamer, Node3D player, Transform3D landing, string directory)
    {
        Travel.ReturnToExterior(host, directory);
        BeginArrival(player, streamer, landing.Origin, (float)landing.Basis.GetEuler().Y, true);
        GD.Print($"{_tag} returned to the exterior at {landing.Origin}");
    }

    public void ReleasePlayer(Node host, WorldspaceStreamer streamer, Node3D player, Vector3 point)
    {
        PlayHost.TeleportPlayer(player, point, Travel.ArrivalYaw);
        player.ProcessMode = Node.ProcessModeEnum.Inherit;
        CompanionCarry.Arrived(player);
        PapyrusRuntime.Find(player)?.PlayerSession.RaisePlayerTeleport((long)Engine.GetProcessFrames());
        Travel.Traveling = false;
        if (Travel.ArrivalIsExterior) ReleaseIntoExterior(host, streamer, player, point);
        PlayTravelHost.CompleteArrival(true);
    }

    private void ReleaseIntoExterior(Node host, WorldspaceStreamer streamer, Node3D player, Vector3 point)
    {
        _audio.Clear();
        var grid = WorldGrid.ToGrid(point);
        _audio.SetGrid(grid);
        _audio.QueueAttach(host, streamer, player, grid, () => Travel.InInterior, () => Travel.Traveling);
    }

    private void BeginArrival(Node3D player, WorldspaceStreamer streamer, Vector3 point, float yaw, bool exterior)
    {
        FellBack = false;
        Travel.BeginArrival(player, streamer, point, yaw, exterior);
    }
}
