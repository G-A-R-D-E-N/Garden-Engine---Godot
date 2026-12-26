using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public sealed class DoorInteraction
{
    public const string TeleportTransformMeta = "fo4_teleport_transform";
    private readonly DoorController _doors;
    public DoorInteraction(DoorController doors) => _doors = doors;
    public DoorController Doors => _doors;
    public static bool RandomDestinationsVerified { get; set; }
    public static Func<string, bool> HoldsItem { get; set; } = key => PlayerItems.Current.CountOf(key) > 0;
    public event Action<Node3D, bool>? StateChanged;
    public event Action<Node3D>? LockpickRequested;
    public event Action<Node3D, string?, Transform3D>? TravelRequested;
    public Func<string?, bool>? HostAcceptsTravel;
    public event Action<Node3D>? Refused;
    private object? _sources;
    public static DoorInteraction? Create(DoorInteraction? current) => DoorInteractionFactory.Create(current);
    internal bool IsBoundTo(object sources) => ReferenceEquals(_sources, sources);
    internal void BindSources(object sources) => _sources = sources;
    public static bool IsDoor(Node3D node) => GodotObject.IsInstanceValid(node) && (node.IsInGroup("doors") || node.IsInGroup("teleport_doors"));

    public (PromptLock Lock, bool Open) Peek(Node3D door)
    {
        if (!GodotObject.IsInstanceValid(door)) return (PromptLock.None, false);
        if (DoorTravelStep.RefKeyOf(door) is not { } key) return (PromptLock.None, false);
        return (_doors.PeekLock(key), _doors.IsOpen(key));
    }

    public bool Activate(Node3D door, Node3D player, Action<Vector3, float> teleport)
    {
        if (!GodotObject.IsInstanceValid(door)) return false;
        if (DoorTravelStep.RefKeyOf(door) is not { } key) return Refuse(door);
        if (NetSessionController.Active is { IsClient: true } net && net.SendActivateRequest(key)) return true;
        if (UiRecordSources.Current() is { } sources && LockNotices.Stops(door, sources.Records, _doors.Facts, key)) return false;
        var outcome = _doors.Activate(key, door.IsInGroup("teleport_doors"));
        GD.Print($"[Door] {door.Name}: {outcome.Action}");
        return Dispatch(door, key, outcome, player, teleport);
    }

    private bool Refuse(Node3D door) { Refused?.Invoke(door); return false; }

    private bool Dispatch(Node3D door, string key, DoorOutcome outcome, Node3D player, Action<Vector3, float> teleport)
    {
        if (outcome.Action == DoorAction.Open) return ToggleDoor(door, outcome, player, true);
        if (outcome.Action == DoorAction.Close) return ToggleDoor(door, outcome, player, false);
        if (outcome.Action == DoorAction.Lockpick) return LockpickDoor(door, key);
        if (outcome.Action == DoorAction.Teleport) return TravelThrough(door, outcome, player, teleport);
        return Refuse(door);
    }
    private bool ToggleDoor(Node3D door, DoorOutcome outcome, Node3D player, bool open)
    {
        if (open && GodotObject.IsInstanceValid(door)) TrespassHost.Report(door);
        door.SetMeta(DoorToggle.OpenMeta, open);
        NavService.NotifyDoorStateChanged(door, open);
        PlaySound(door, door, SoundFor(open));
        StateChanged?.Invoke(door, open);
        NotifyOpen(outcome, door, player);
        return true;
    }
    private static InteractionSound SoundFor(bool open) => open ? InteractionSound.DoorOpen : InteractionSound.DoorClose;
    private bool LockpickDoor(Node3D door, string key)
    {
        LockpickRequested?.Invoke(door);
        var result = PlayerUi.StartLockpickMenu?.Invoke(key, unlocked => OnPicked(door, key, unlocked)) ?? LockpickStartResult.Failed;
        if (result == LockpickStartResult.Failed) Refused?.Invoke(door);
        return false;
    }
    private void OnPicked(Node3D door, string key, bool unlocked)
    {
        if (!unlocked) return;
        if (GodotObject.IsInstanceValid(door)) TrespassHost.Report(door);
        _doors.MarkPicked(key);
    }

    private static void NotifyOpen(DoorOutcome outcome, Node3D door, Node3D player) => ScriptRuntimeAccess.Of(door)?.OpenStateChanged(door, outcome.OpenStateChanged ?? false, player);
    private static void PlaySound(Node host, Node3D door, InteractionSound sound) { if (door.HasMeta("fo4_base_form_key")) InteractionSounds.Play(host, door.GetMeta("fo4_base_form_key").AsString(), sound); }

    private bool TravelThrough(Node3D door, DoorOutcome outcome, Node3D player, Action<Vector3, float> teleport)
    {
        var destination = outcome.Destination!;
        var landing = DoorTravelStep.LandingOf(door, outcome);
        if (landing is null) return Refuse(door);
        var target = DoorTravelStep.TargetOf(door, destination, landing);
        var reported = false;
        void ReportOnce()
        {
            if (!reported && GodotObject.IsInstanceValid(door))
            {
                reported = true;
                TrespassHost.Report(door);
            }
        }
        var actions = new DoorTravelActions(
            () => { ReportOnce(); OnTravelOpen(door, outcome, player); },
            () => { ReportOnce(); DoorTravelStep.TeleportInCell(door, player, teleport, landing.Value, target!); },
            () => { ReportOnce(); return RequestTravel(door, destination, landing.Value); },
            DoorTravelPlanner.SeamlessFor(DoorTravelStep.CellKeyOf(door), destination.CellKey, () =>
            {
                var ok = PlayTravelHost.TrySeamlessDoorIntercept(door, destination.CellKey);
                if (ok) ReportOnce();
                return ok;
            }));
        var moved = _doors.RunTravel(outcome, true, target is not null, () => HostAcceptsOf(destination, target), actions);
        return moved || Refuse(door);
    }

    private static void OnTravelOpen(Node3D door, DoorOutcome outcome, Node3D player)
    {
        if (door.HasMeta(TeleportTransformMeta)) PlaySound(player, door, InteractionSound.DoorOpen);
        NotifyOpen(outcome, door, player);
    }

    private bool HostAcceptsOf(DoorDestination destination, Node3D? target) =>
        target is null
        && (HostAcceptsTravel?.Invoke(destination.CellKey) == true
            || PlayTravelHost.CanTravel(destination.CellKey)
            || ActivePlayCell.CanTravelActive(destination.CellKey));

    private bool RequestTravel(Node3D door, DoorDestination destination, Transform3D landing)
    {
        if (ActivePlayCell.TravelActive(destination.CellKey, destination.DoorKey, landing)) return true;
        if (PlayTravelHost.TryTravel(destination.CellKey, landing)) return true;
        if (TravelRequested is null) return false;
        TravelRequested.Invoke(door, destination.CellKey, landing);
        return true;
    }
}
