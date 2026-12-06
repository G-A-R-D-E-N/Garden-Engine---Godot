using Godot;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal interface IPlayerLoadSnapshot
{
    void Apply(int playerLevel);
}

internal interface IPlayerSaveProvider
{
    void WriteSections(IDictionary<string, byte[]> sections);
    IPlayerLoadSnapshot ParseLoad(IReadOnlyDictionary<string, byte[]> sections);
    bool HasAutosaveContent();
    void ResetForNewGame();
    string CapturePlayerName();
    string CaptureLocationName();
    string DetectHostScene(Node? cellRoot);
}

internal readonly record struct PlayerPlace(string? Cell, double X, double Y, double Z, double Yaw);

internal enum PlayerPlaceRoute { Teleport, Travel, Stay }

internal static class PlayerPlaceSave
{
    public const string SectionName = "player.place.json";
    private const int Version = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(PlayerPlace? place)
    {
        if (place is not { } at || at.Cell is { } key && string.IsNullOrWhiteSpace(key) || !double.IsFinite(at.X) || !double.IsFinite(at.Y) || !double.IsFinite(at.Z) || !double.IsFinite(at.Yaw))
            return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = Version, ["cell"] = at.Cell, ["x"] = at.X, ["y"] = at.Y, ["z"] = at.Z, ["yaw"] = at.Yaw };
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
            var place = new PlayerPlace(root["cell"]?.GetValue<string>(), Number(root, "x"), Number(root, "y"), Number(root, "z"), Number(root, "yaw"));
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

    public static PlayerPlaceRoute Plan(string? savedCell, string? currentCell, bool canTravel) =>
        SameCell(savedCell, currentCell) ? PlayerPlaceRoute.Teleport : canTravel ? PlayerPlaceRoute.Travel : PlayerPlaceRoute.Stay;

    public static PlayerPlace? Pick(PlayerPlace? live, PlayerPlace? pending, string? currentCell) =>
        pending is { } target && !SameCell(target.Cell, currentCell) ? target : live;

    private static double Number(JsonObject root, string name)
    {
        var value = root[name]?.GetValue<double>() ?? throw new FormatException($"player place {name} is missing");
        return double.IsFinite(value) ? value : throw new FormatException($"player place {name} is not a number");
    }
}

internal sealed class PlayerSaveSection : IPlayerSaveProvider
{
    private PlayerPlace? _pendingPlace;
    private ulong _pendingUntilFrame;

    private sealed class Snapshot(
        PlayerSaveSection owner,
        PlayerPlace? place,
        VitalsSave? vitals,
        ControllerActionSnapshot? actionState,
        string? bodySex,
        CharGenAppearanceState? appearance) : IPlayerLoadSnapshot
    {
        public void Apply(int playerLevel)
        {
            owner.RestorePlace(place);
            PlayerController.ApplyActionState(actionState);
            PlayerController.ApplyBodySex(bodySex);
            PlayerController.ApplySavedAppearance(appearance);
            PlayerHealth.ApplySnapshot(vitals?.Vitals, playerLevel);
            PlayerVitalsSave.Apply(vitals, null, PlayerLimbs.Current);
        }
    }

    public void WriteSections(IDictionary<string, byte[]> sections)
    {
        Copy(PlayerVitalsSave.Sections(PlayerHealth.Snapshot, PlayerLimbs.Current), sections);
        Copy(ControllerActionSave.Sections(PlayerController.CaptureActionState()), sections);
        Copy(PlayerBodySave.Sections(PlayerController.CaptureBodySex()), sections);
        Copy(PlayerBodySave.AppearanceSections(PlayerController.CaptureAppearance()), sections);
        Copy(PlayerPlaceSave.Sections(CapturePlace()), sections);
    }

    public IPlayerLoadSnapshot ParseLoad(IReadOnlyDictionary<string, byte[]> sections) =>
        new Snapshot(
            this,
            PlayerPlaceSave.Read(sections),
            PlayerVitalsSave.Read(sections),
            ControllerActionSave.Read(sections),
            PlayerBodySave.Read(sections),
            PlayerBodySave.ReadAppearance(sections));

    public bool HasAutosaveContent() =>
        PlayerController.HasActionStateForAutosave()
        || PlayerHealth.Snapshot is not null
        || PlayerLimbs.Current.All.Count > 0;

    public void ResetForNewGame()
    {
        _pendingPlace = null;
        PlayerLimbs.Current.Clear();
        PlayerHealth.Detach();
        PlayerController.ApplyActionState(null);
    }

    private PlayerPlace? CapturePlace()
    {
        var cell = PlayTravelHost.CurrentInteriorCell;
        if (Engine.GetProcessFrames() > _pendingUntilFrame) _pendingPlace = null;
        var player = ActorRegistry.Player?.Node;
        PlayerPlace? live = player is not null && GodotObject.IsInstanceValid(player) && player.IsInsideTree()
            ? new PlayerPlace(cell, player.GlobalPosition.X, player.GlobalPosition.Y, player.GlobalPosition.Z,
                player is PlayerController controller ? controller._yaw : player.GlobalRotation.Y)
            : null;
        return PlayerPlaceSave.Pick(live, _pendingPlace, cell);
    }

    private void RestorePlace(PlayerPlace? saved)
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
            var route = PlayerPlaceSave.Plan(place.Cell, current, !PlayerPlaceSave.SameCell(place.Cell, current) && PlayTravelHost.CanTravel(place.Cell));
            if (route == PlayerPlaceRoute.Travel && PlayTravelHost.TryTravel(place.Cell, new Transform3D(new Basis(Vector3.Up, place.Yaw), point)))
            {
                _pendingPlace = place;
                _pendingUntilFrame = Engine.GetProcessFrames() + 1;
                PinSpawn(player, point);
            }
            else if (route == PlayerPlaceRoute.Teleport && (place.Cell is not null || HasGround(player, point)))
            {
                if (player is PlayerController controller) controller.TeleportTo(point, (float)place.Yaw); else player.GlobalPosition = point;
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

    private static void PinSpawn(Node3D player, Vector3 point)
    {
        for (Node? node = player; node is not null; node = node.GetParent())
            if (node is IPlaySpawnHost host) { host.SpawnPoint = point; return; }
    }

    private static bool HasGround(Node3D player, Vector3 point)
    {
        var query = PhysicsRayQueryParameters3D.Create(point + Vector3.Up * 0.5f, point + Vector3.Down * 10f, PhysicsLayers.PlayerMask);
        if (player is CollisionObject3D body) query.Exclude = [body.GetRid()];
        return player.GetWorld3D().DirectSpaceState.IntersectRay(query).Count > 0;
    }

    public string CapturePlayerName() => PlayerController.CaptureAppearance()?.PlayerName ?? "";

    public string CaptureLocationName()
    {
        var player = ActorRegistry.Player?.Node;
        var named = player is not null && GodotObject.IsInstanceValid(player) ? UiRuntimeHost.Location(player) : null;
        return named ?? "";
    }

    public string DetectHostScene(Node? cellRoot)
    {
        for (var node = cellRoot; node is not null; node = node.GetParent())
            if (node is IPlayHostIdentity host) return host.HostSceneName;
        return "";
    }

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}
