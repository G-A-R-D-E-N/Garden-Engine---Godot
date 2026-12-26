using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.UI.Bootstrap;

namespace OpenCommonwealth;

internal enum PlayHostMode { Cell, Sanctuary, World }

internal sealed class UnifiedPlayRuntimeHost
{
    private readonly UnifiedPlaySaveHost _saves;
    private readonly PlayExteriorAudio _audio = new();
    private TickStepClamper? _tickSteps;

    public UnifiedPlayRuntimeHost(PlayHostMode mode, string tag)
    {
        Mode = mode;
        Host = new PlayHost(tag);
        _saves = new UnifiedPlaySaveHost(Host, tag);
        Arrival = new PlayArrival(tag, _audio, Host);
    }

    public PlayHostMode Mode { get; }

    public PlayHost Host { get; }

    public PlayArrival Arrival { get; }

    public NetSessionController? Network { get; private set; }

    public string SaveDirectory { get => _saves.SaveDirectory; set => _saves.SaveDirectory = value; }

    public bool ArrivalFellBack { get => Arrival.FellBack; set => Arrival.FellBack = value; }

    public ITickStepService TickSteps => _tickSteps ??= CreateTickSteps();

    private PlayCellTravelHelper Travel => Host.Travel;

    private static TickStepClamper CreateTickSteps()
    {
        var config = new TickStepConfig(
            ProjectSettings.GetSetting(TickStepConfig.MaxFrameDeltaSetting, TickStepConfig.DefaultMaxFrameDelta).AsDouble(),
            ProjectSettings.GetSetting(TickStepConfig.FixedStepSetting, TickStepConfig.DefaultFixedStep).AsDouble(),
            ProjectSettings.GetSetting(TickStepConfig.MaxAccumulatorSetting, TickStepConfig.DefaultMaxAccumulator).AsDouble(),
            ProjectSettings.GetSetting(TickStepConfig.MaxSubStepsSetting, TickStepConfig.DefaultMaxSubSteps).AsInt32());
        return new TickStepClamper { Config = config };
    }

    public static TickStepConfig ReadTickConfig() => CreateTickSteps().Config;

    public TickSteps AdvanceTick(double delta) => TickSteps.Advance(delta);

    public NetSessionController EnsureNetwork(Node host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (Network is { } existing && GodotObject.IsInstanceValid(existing))
        {
            existing.BindRuntimeHost(this);
            return existing;
        }

        if (NetSessionController.Active is { } active && GodotObject.IsInstanceValid(active))
        {
            Network = active;
            active.BindRuntimeHost(this);
            return active;
        }

        if (host.GetNodeOrNull<NetSessionController>("NetSessionController") is { } mounted && GodotObject.IsInstanceValid(mounted))
        {
            Network = mounted;
            mounted.BindRuntimeHost(this);
            return mounted;
        }

        var controller = new NetSessionController { Name = "NetSessionController" };
        controller.BindRuntimeHost(this);
        host.AddChild(controller);
        Network = controller;
        return controller;
    }

    public static void AdoptPlayer(Node3D player)
    {
        player.ProcessMode = Node.ProcessModeEnum.Disabled;
        PlayHost.RegisterPlayer(player);
    }

    public bool ToggleConsole(Node host) => UiBootstrap.Instance?.ToggleConsole() == true;

    public bool SaveSlotTo(Node host, bool allowed, string slot) => _saves.SaveSlotTo(host, allowed, slot);

    public bool SaveAtBedSlotTo(Node host, bool allowed, string slot) => _saves.SaveAtBedSlotTo(host, allowed, slot);

    public bool LoadSlot(Node host, bool allowed, WorldspaceStreamer streamer, string slot) =>
        _saves.LoadSlot(host, allowed, streamer, slot);

    public void Autosave(Node host, WorldspaceStreamer streamer) => _saves.Autosave(host, streamer);

    public void TickExteriorAudio(Node host, WorldspaceStreamer streamer, Node3D player)
    {
        if (!_audio.CanTick(Travel.Traveling, Travel.InInterior, player)) return;
        if (streamer.SeamlessPrestreamer.Host.Runtime.InsideCellKey != null)
        {
            _audio.ForgetGrid();
            return;
        }
        var grid = WorldGrid.ToGrid(player.GlobalPosition);
        if (Mode == PlayHostMode.World && _audio.TrySwitchCell(streamer, player, grid)) return;
        AttachExteriorAudio(host, streamer, grid, player);
    }

    public void AttachExteriorAudio(Node host, WorldspaceStreamer streamer, Vector2I grid, Node3D player) =>
        _audio.Attach(host, streamer, grid, player);

    public void ResetExteriorAudio() => _audio.Clear();

    public void EnterInterior<T>(T host, WorldspaceStreamer streamer, Node3D player, TravelStep step, Transform3D landing) where T : Node, IPlayInteriorHost =>
        Arrival.EnterInterior(host, streamer, player, step, landing, SaveDirectory);

    public void ReturnToExterior(Node host, WorldspaceStreamer streamer, Node3D player, Transform3D landing)
    {
        streamer.FocusOverride = landing.Origin;
        Arrival.ReturnToExterior(host, streamer, player, landing, SaveDirectory);
    }

    public void ReleasePlayer(Node host, WorldspaceStreamer streamer, Node3D player, Vector3 point) =>
        Arrival.ReleasePlayer(host, streamer, player, point);
}
