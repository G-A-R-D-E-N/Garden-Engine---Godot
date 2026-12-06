using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

// Constraint: acts on the cell holder nodes the compiler emits (groups doors / teleport_doors, metadata fo4_form_key, fo4_teleport_door, fo4_teleport_transform).
public sealed class DoorInteraction(DoorController doors)
{
    public const string OpenMeta = "fo4_door_open";
    public const string TeleportTransformMeta = "fo4_teleport_transform";
    public const string FormKeyMeta = "fo4_form_key";

    public DoorController Doors => doors;

    // Constraint: UNVERIFIED gate, must stay false until the random door landing direction, link lifetime and flag-bit match are evidenced (see opencw-interact-doors.md).
    public static bool RandomDestinationsVerified { get; set; }

    // Constraint: UNVERIFIED, off until the hinge pivot, axis and sign are checked in the game; turning it on also stops DoorToggle hiding the placeholder.
    public static bool SwingEnabled
    {
        get => DoorSwingPlayer.Enabled;
        set
        {
            DoorSwingPlayer.Enabled = value;
            DoorVisual.SwingReplacesPlaceholder = value;
        }
    }

    public static Func<string, bool> HoldsItem { get; set; } = key => PlayerItems.Current.CountOf(key) > 0;

    public event Action<Node3D, bool>? StateChanged;
    public event Action<Node3D>? LockpickRequested;
    public event Action<Node3D, string?, Transform3D>? TravelRequested;
    public Func<string?, bool>? HostAcceptsTravel;
    public event Action<Node3D>? Refused;

    private object? _sources;

    // Constraint: the reader follows the loaded environment, so a changed UiRecordSources instance rebuilds the controller.
    public static DoorInteraction? Create(DoorInteraction? current)
    {
        if (UiRecordSources.Current() is not { } sources) return null;
        if (current != null && ReferenceEquals(current._sources, sources)) return current;
        return new DoorInteraction(new DoorController(
            new RadicleDoorFacts(sources.Records, RadicleDoorLegs.Read, key => HoldsItem(key), RadicleDoorLegs.RandomDestinations,
                RadicleRandomDoors.Space, RadicleRandomDoors.Self, RadicleRandomDoors.Candidates),
            ContainerLedger.Current, RandomDestinationsVerified ? new Func<int, int>(System.Random.Shared.Next) : null)) { _sources = sources };
    }

    public static bool IsDoor(Node3D node) => node.IsInGroup("doors") || node.IsInGroup("teleport_doors");

    public (PromptLock Lock, bool Open) Peek(Node3D door) =>
        RefKey(door) is { } key ? (doors.PeekLock(key), doors.IsOpen(key)) : (PromptLock.None, false);

    public bool Activate(Node3D door, Node3D player, Action<Vector3, float> teleport)
    {
        if (RefKey(door) is not { } key) { Refused?.Invoke(door); return false; }
        var outcome = doors.Activate(key, door.IsInGroup("teleport_doors"));
        GD.Print($"[Door] {door.Name}: {outcome.Action}");
        switch (outcome.Action)
        {
            case DoorAction.Open or DoorAction.Close:
                door.SetMeta(OpenMeta, outcome.Action == DoorAction.Open);
                PlaySound(door, door, outcome.Action == DoorAction.Open ? InteractionSound.DoorOpen : InteractionSound.DoorClose);
                StateChanged?.Invoke(door, outcome.Action == DoorAction.Open);
                if (SwingEnabled) DoorSwingPlayer.Play(door, outcome.Action == DoorAction.Open, DoorBaseLookup.SwingPlanOf(door));
                return true;
            case DoorAction.Lockpick:
                LockpickRequested?.Invoke(door);
                if (!LockpickLauncher.Start(key, unlocked =>
                {
                    if (!unlocked) return;
                    doors.MarkPicked(key);
                    TrespassHost.Report(door);
                })) Refused?.Invoke(door);
                return false;
            case DoorAction.Teleport:
                if (door.HasMeta(TeleportTransformMeta)) PlaySound(player, door, InteractionSound.DoorOpen);
                return Travel(door, outcome, player, teleport);
            default: Refused?.Invoke(door); return false;
        }
    }

    private static void PlaySound(Node host, Node3D door, InteractionSound sound)
    {
        if (door.HasMeta("fo4_base_form_key")) InteractionSounds.Play(host, door.GetMeta("fo4_base_form_key").AsString(), sound);
    }

    // Requires: a door with no fo4_teleport_transform is a random-door outcome and lands where RandomTeleportRule.Landing says; without either it is refused.
    private bool Travel(Node3D door, DoorOutcome outcome, Node3D player, Action<Vector3, float> teleport)
    {
        var destination = outcome.Destination!;
        var landing = door.HasMeta(TeleportTransformMeta) ? door.GetMeta(TeleportTransformMeta).AsTransform3D()
            : outcome.Landing is { } random ? RandomLandingTransform(random) : (Transform3D?)null;
        if (landing is not { } place) { Refused?.Invoke(door); return false; }
        if (FindIn(door, destination.DoorKey) is { } target)
        {
            Node? cell = target;
            while (cell != null && !cell.HasMeta(CellCompiler.CellFormKeyMetadata)) cell = cell.GetParent();
            var root = cell?.HasMeta(CellCompiler.WorldspaceFormKeyMetadata) == true ? cell.GetParent() : cell;
            var world = (root as Node3D)?.GlobalTransform ?? Transform3D.Identity;
            place = world * place;
            if (door.GetTree().CurrentScene is { } scene) CompanionCarry.Rescue(scene, true);
            teleport(place.Origin, (float)place.Basis.GetEuler().Y);
            CompanionCarry.Arrived(player);
            return true;
        }
        if (PlayCellMain.TravelActive(destination.CellKey, destination.DoorKey, place) || HostAcceptsTravel?.Invoke(destination.CellKey) == true)
        {
            TravelRequested?.Invoke(door, destination.CellKey, place);
            return true;
        }
        Refused?.Invoke(door);
        return false;
    }

    private static Transform3D RandomLandingTransform(RandomLanding landing) =>
        new(CellTscnWriter.PlacementBasis(landing.Rotation.X, landing.Rotation.Y, landing.Rotation.Z, 1f),
            new Vector3(landing.Position.X, landing.Position.Z, -landing.Position.Y) * WorldScale.Fo4ToGodot);

    private static string? RefKey(Node3D node) =>
        node.HasMeta(FormKeyMeta) ? node.GetMeta(FormKeyMeta).AsString() : null;

    private static Node3D? FindIn(Node3D from, string key)
    {
        foreach (var group in new[] { "teleport_doors", "doors" })
            foreach (var node in from.GetTree().GetNodesInGroup(group))
                if (node is Node3D n && string.Equals(RefKey(n), key, StringComparison.OrdinalIgnoreCase)) return n;
        return null;
    }
}

// Requires: main thread only; a dropped item is a child of its cell root carrying the same fo4_ metas a placed reference has, and DroppedItemStates names its pose.
