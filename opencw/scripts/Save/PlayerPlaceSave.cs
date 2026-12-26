using Godot;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal readonly record struct PlayerPlace(string? Cell, double X, double Y, double Z, double Yaw, string? Worldspace = null);

internal enum PlayerPlaceRoute { Relocate, Travel, Stay }

internal static class PlayerPlaceSave
{
    public const string SectionName = "player.place.json";
    private const int Version = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(PlayerPlace? place)
    {
        if (place is not { } at || at.Cell is { } key && string.IsNullOrWhiteSpace(key) || !double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z) || !double.IsFinite(at.Yaw))
            return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = Version, ["cell"] = at.Cell, ["x"] = at.X, ["y"] = at.Y, ["z"] = at.Z, ["yaw"] = at.Yaw };
        if (!string.IsNullOrWhiteSpace(at.Worldspace)) root["world"] = at.Worldspace;
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static PlayerPlace? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player place is not an object");
            if (root["version"]?.GetValue<int>() != Version) throw new FormatException("player place has an unknown version");
            if (!root.ContainsKey("cell")) throw new FormatException("player place cell is missing");
            var place = new PlayerPlace(root["cell"]?.GetValue<string>(), Number(root, "x"), Number(root, "y"), Number(root, "z"), Number(root, "yaw"), root["world"]?.GetValue<string>());
            if (place.Cell is { } cell && string.IsNullOrWhiteSpace(cell)) throw new FormatException("player place cell is blank");
            return place;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("player place is malformed", ex);
        }
    }

    public static bool SameCell(string? left, string? right) =>
        left is null ? right is null : PlayTravelRouter.KeysEqual(left, right);

    public static PlayerPlaceRoute Plan(string? savedCell, string? currentCell, bool canTravel, bool otherWorld = false) =>
        !otherWorld && SameCell(savedCell, currentCell) ? PlayerPlaceRoute.Relocate : canTravel ? PlayerPlaceRoute.Travel : PlayerPlaceRoute.Stay;

    public static PlayerPlace? Pick(PlayerPlace? live, PlayerPlace? pending, string? currentCell, string? currentWorld = null) =>
        pending is { } target && !ArrivedAt(target, currentCell, currentWorld) ? target : live;

    public static bool ArrivedAt(PlayerPlace? pending, string? currentCell, string? currentWorld = null) =>
        pending is { } target && SameCell(target.Cell, currentCell)
        && (target.Worldspace is null || currentWorld is null || PlayTravelRouter.KeysEqual(target.Worldspace, currentWorld));

    private static double Number(JsonObject root, string name)
    {
        var value = root[name]?.GetValue<double>() ?? throw new FormatException($"player place {name} is missing");
        return double.IsFinite(value) ? value : throw new FormatException($"player place {name} is not a number");
    }
}

internal sealed class PlayerPlaceTracker
{
    private PlayerPlace? _pendingPlace;

    public void Reset() => _pendingPlace = null;

    public PlayerPlace? CapturePlace()
    {
        var player = ActorRegistry.Player?.Node;
        bool hasPlayer = player is not null && GodotObject.IsInstanceValid(player) && player.IsInsideTree();
        var cell = PlayTravelHost.CurrentInteriorCell;
        Vector3 livePos = hasPlayer ? player!.GlobalPosition : Vector3.Zero;
        double liveYaw = hasPlayer ? (player is PlayerController c ? c._yaw : player!.GlobalRotation.Y) : 0.0;
        if (cell is null && hasPlayer && TryCaptureSeamlessPlace(player!, out var seamlessCell, out var seamlessPos, out float seamlessYaw))
        {
            cell = seamlessCell;
            livePos = seamlessPos;
            liveYaw = seamlessYaw;
        }
        var world = PlayTravelHost.CurrentWorld;
        if (PlayerPlaceSave.ArrivedAt(_pendingPlace, cell, world)) _pendingPlace = null;
        PlayerPlace? live = hasPlayer ? new PlayerPlace(cell, livePos.X, livePos.Y, livePos.Z, liveYaw, cell is null ? world : null) : null;
        return PlayerPlaceSave.Pick(live, _pendingPlace, cell, world);
    }

    public void RestorePlace(PlayerPlace? saved)
    {
        _pendingPlace = null;
        var player = ActorRegistry.Player?.Node;
        if (saved is not { } place) return;
        if (player is null || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
        {
            GD.PushWarning($"[Save] there is no player in the scene to put back at the saved place in {place.Cell ?? "the exterior"}; the saved place is not applied.");
            return;
        }
        try
        {
            var point = new Vector3(place.X, place.Y, place.Z);
            var current = PlayTravelHost.CurrentInteriorCell;
            if (current is null && place.Cell is { } seamlessTarget && TryRestoreSeamlessPlace(player, seamlessTarget, point, (float)place.Yaw))
            {
                CancelFallRecovery(player);
                PinSpawn(player, player.GlobalPosition);
                return;
            }
            var world = place.Cell is null ? place.Worldspace ?? PlayTravelHost.HomeWorld : null;
            var otherWorld = PlayTravelHost.IsOtherWorld(world);
            var destination = otherWorld ? world : place.Cell;
            var route = PlayerPlaceSave.Plan(place.Cell, current, (otherWorld || !PlayerPlaceSave.SameCell(place.Cell, current)) && PlayTravelHost.CanTravel(destination), otherWorld);
            if (route == PlayerPlaceRoute.Travel && PlayTravelHost.TryTravel(destination, new Transform3D(new Basis(Vector3.Up, place.Yaw), point),
                cause: PlayTravelCause.Restore))
            {
                ExitActiveSeamlessInteriors();
                PapyrusRuntime.Find(player)?.PlayerSession.SkipNextPlayerTeleport();
                _pendingPlace = place with { Worldspace = world };
                PinSpawn(player, point);
            }
            else if (route == PlayerPlaceRoute.Relocate && (place.Cell is not null || HasGround(player, point)))
            {
                ExitActiveSeamlessInteriors();
                if (player is PlayerController controller) controller.TeleportTo(point, (float)place.Yaw); else player.GlobalPosition = point;
                PinSpawn(player, point);
            }
            else if (route == PlayerPlaceRoute.Relocate && place.Cell is null
                && PlayTravelHost.TryRelocateExterior(new Transform3D(new Basis(Vector3.Up, place.Yaw), point)))
            {
                ExitActiveSeamlessInteriors();
                PapyrusRuntime.Find(player)?.PlayerSession.SkipNextPlayerTeleport();
                PinSpawn(player, point);
            }
            else
                GD.PushWarning($"[Save] the saved player place in {place.Cell ?? "the exterior"} at {point} cannot be reached from here; the player stays put.");
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Save] could not put the player back at the saved place; the player stays put. {ex.Message}");
        }
    }

    public static string CaptureLocationName()
    {
        var player = ActorRegistry.Player?.Node;
        var named = player is not null && GodotObject.IsInstanceValid(player) ? UiRuntimeHost.Location(player) : null;
        return named ?? "";
    }

    public static string DetectHostScene(Node? cellRoot)
    {
        for (var node = cellRoot; node is not null; node = node.GetParent())
            if (node is IPlayHostIdentity host) return host.HostSceneName;
        return "";
    }

    private static bool TryCaptureSeamlessPlace(Node3D player, out string cellKey, out Vector3 interiorPos, out float interiorYaw)
    {
        var streamers = WorldspaceStreamer.InTree;
        for (int i = 0; i < streamers.Count; i++)
        {
            var streamer = streamers[i];
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree()
                && streamer.SeamlessPrestreamer.TryCapturePlayerPlace(player, out cellKey, out interiorPos, out interiorYaw))
                return true;
        }
        cellKey = "";
        interiorPos = Vector3.Zero;
        interiorYaw = 0f;
        return false;
    }

    private static bool TryRestoreSeamlessPlace(Node3D player, string cellKey, Vector3 interiorPos, float interiorYaw)
    {
        var streamers = WorldspaceStreamer.InTree;
        for (int i = 0; i < streamers.Count; i++)
        {
            var streamer = streamers[i];
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree()
                && streamer.SeamlessPrestreamer.TryRestorePlayerPlace(player, cellKey, interiorPos, interiorYaw))
                return true;
        }
        return false;
    }

    private static void ExitActiveSeamlessInteriors()
    {
        var streamers = WorldspaceStreamer.InTree;
        for (int i = 0; i < streamers.Count; i++)
        {
            var streamer = streamers[i];
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree())
                streamer.SeamlessPrestreamer.Host.ExitActiveInterior();
        }
    }

    private static void CancelFallRecovery(Node3D player)
    {
        for (Node? node = player; node is not null; node = node.GetParent())
            if (node is PrewarSanctuary sanctuary) { sanctuary.CancelPendingFallRecovery(); return; }
    }

    private static void PinSpawn(Node3D player, Vector3 point)
    {
        for (Node? node = player; node is not null; node = node.GetParent())
            if (node is IPlaySpawnHost host) { host.SpawnPoint = point; return; }
    }

    private static bool HasGround(Node3D player, Vector3 point)
    {
        using var query = PhysicsRayQueryParameters3D.Create(point + Vector3.Up * 0.5f, point + Vector3.Down * 10f, PhysicsLayers.PlayerMask);
        if (player is CollisionObject3D body) query.Exclude = [body.GetRid()];
        using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count > 0;
    }
}
