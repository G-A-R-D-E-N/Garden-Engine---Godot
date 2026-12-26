using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Serializes and restores multi-companion squad state in a standalone save section
/// (<c>squad.roster.json</c>) while keeping legacy single-companion saves fully compatible.
/// </summary>
public static class SquadSaveSection
{
    public const string SectionName = "squad.roster.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Write(SquadRoster roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var snapshot = roster.Capture();
        return WriteSnapshot(snapshot);
    }

    public static IReadOnlyDictionary<string, byte[]> WriteSnapshot(SquadSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Members.Count == 0 && snapshot.DisallowedRefKeys.Count == 0 && snapshot.HasBeenCompanionRefKeys.Count == 0)
            return new Dictionary<string, byte[]>();

        var root = new JsonObject
        {
            ["version"] = CurrentVersion,
            ["formation"] = snapshot.Formation.ToString(),
            ["members"] = WriteMembers(snapshot.Members),
            ["disallowed"] = WriteStrings(snapshot.DisallowedRefKeys),
            ["hasBeen"] = WriteStrings(snapshot.HasBeenCompanionRefKeys),
        };
        return new Dictionary<string, byte[]>
        {
            [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()),
        };
    }

    public static void Apply(IReadOnlyDictionary<string, byte[]> sections, SquadRoster roster)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(roster);
        if (!sections.TryGetValue(SectionName, out var payload))
        {
            roster.Clear();
            return;
        }
        var snapshot = ReadSnapshot(payload);
        roster.Restore(snapshot);
    }

    public static SquadSnapshot ReadSnapshot(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                ?? throw new FormatException("squad roster payload is not an object");
            var version = root["version"]?.GetValue<int>() ?? throw new FormatException("squad roster missing version");
            if (version != CurrentVersion)
                throw new FormatException($"unsupported squad roster version {version}");

            var formation = ParseEnum(root["formation"], SquadFormation.Wedge);
            var members = ReadMembers(root["members"] as JsonArray ?? new JsonArray());
            var disallowed = ReadStrings(root["disallowed"] as JsonArray);
            var hasBeen = ReadStrings(root["hasBeen"] as JsonArray);
            return new SquadSnapshot(version, formation, members, disallowed, hasBeen);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new FormatException("squad roster save is malformed: " + ex.Message, ex);
        }
    }

    private static JsonArray WriteMembers(IReadOnlyList<SquadMemberEntry> members)
    {
        var array = new JsonArray();
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var obj = new JsonObject
            {
                ["ref"] = m.RefKey,
                ["base"] = m.BaseKey,
                ["name"] = m.DisplayName,
                ["role"] = m.Role.ToString(),
                ["ownerPlayer"] = m.Owner.PlayerId,
                ["ownerPeer"] = m.Owner.PeerId,
                ["dogmeat"] = m.IsDogmeat,
                ["portrait"] = m.Portrait.ToString(),
                ["order"] = m.Order.ToString(),
                ["engagement"] = m.Engagement.ToString(),
                ["distance"] = m.Distance.ToString(),
                ["seatIndex"] = m.VehicleSeatIndex,
                ["seatRole"] = m.SeatRole.ToString(),
                ["specialty"] = m.Specialty.ToString(),
            };
            if (!string.IsNullOrWhiteSpace(m.TargetRefKey)) obj["target"] = m.TargetRefKey;
            if (m.OrderPoint is { } pt && IsFinite(pt))
                obj["orderPoint"] = new JsonObject { ["x"] = pt.X, ["y"] = pt.Y, ["z"] = pt.Z };
            if (m.WaitSpot is { } spot)
                obj["waitSpot"] = new JsonObject { ["cell"] = spot.Cell, ["x"] = spot.X, ["y"] = spot.Y, ["z"] = spot.Z };
            if (!string.IsNullOrWhiteSpace(m.HomeSettlementId)) obj["home"] = m.HomeSettlementId;
            if (m.Affinity is { } aff && double.IsFinite(aff)) obj["affinity"] = aff;
            if (!string.IsNullOrWhiteSpace(m.SharedPerkId)) obj["sharedPerk"] = m.SharedPerkId;
            if (!string.IsNullOrWhiteSpace(m.VehicleMountKey)) obj["mount"] = m.VehicleMountKey;
            array.Add(obj);
        }
        return array;
    }

    private static List<SquadMemberEntry> ReadMembers(JsonArray array)
    {
        var list = new List<SquadMemberEntry>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonObject obj)
                throw new FormatException("squad member row is malformed");
            var refKey = RequiredText(obj["ref"], "ref");
            var baseKey = RequiredText(obj["base"], "base");
            var name = obj["name"]?.GetValue<string>() ?? refKey;
            var role = ParseEnum(obj["role"], SquadRole.Ally);
            var ownerPlayer = obj["ownerPlayer"]?.GetValue<uint>() ?? SquadOwner.PrimaryPlayerId;
            var ownerPeer = obj["ownerPeer"]?.GetValue<uint>() ?? SquadOwner.LocalHostPeerId;
            var isDogmeat = obj["dogmeat"]?.GetValue<bool>() ?? false;
            var portrait = ParseEnum(obj["portrait"], isDogmeat ? SquadPortraitKind.Dog : SquadPortraitKind.Human);
            var order = ParseEnum(obj["order"], SquadTacticalOrder.Follow);
            var engagement = ParseEnum(obj["engagement"], SquadEngagementMode.Defensive);
            var distance = ParseEnum(obj["distance"], CompanionDistance.Medium);
            var seatIndex = obj["seatIndex"]?.GetValue<int>() ?? -1;
            var seatRole = ParseEnum(obj["seatRole"], SquadVehicleSeatRole.Passenger);
            var specialty = ParseEnum(obj["specialty"], SquadSpecialty.Balanced);
            var target = obj["target"]?.GetValue<string>();
            var home = obj["home"]?.GetValue<string>();
            var perk = obj["sharedPerk"]?.GetValue<string>();
            var mount = obj["mount"]?.GetValue<string>();
            double? affinity = null;
            if (obj["affinity"] is { } affNode)
            {
                var rawAff = affNode.GetValue<double>();
                if (!double.IsFinite(rawAff)) throw new FormatException("squad member affinity is not finite");
                affinity = rawAff;
            }
            Vector3? orderPoint = null;
            if (obj["orderPoint"] is JsonObject ptObj)
            {
                var pt = new Vector3(FiniteFloat(ptObj["x"]), FiniteFloat(ptObj["y"]), FiniteFloat(ptObj["z"]));
                orderPoint = pt;
            }
            CompanionSpot? waitSpot = null;
            if (obj["waitSpot"] is JsonObject spotObj)
            {
                waitSpot = new CompanionSpot(
                    RequiredText(spotObj["cell"], "waitSpot.cell"),
                    FiniteFloat(spotObj["x"]),
                    FiniteFloat(spotObj["y"]),
                    FiniteFloat(spotObj["z"]));
            }
            list.Add(new SquadMemberEntry(
                RefKey: refKey,
                BaseKey: baseKey,
                DisplayName: name,
                Role: role,
                Owner: new SquadOwner(ownerPlayer, ownerPeer),
                IsDogmeat: isDogmeat,
                Portrait: portrait,
                Order: order,
                Engagement: engagement,
                Distance: distance,
                TargetRefKey: target,
                OrderPoint: orderPoint,
                WaitSpot: waitSpot,
                HomeSettlementId: home,
                Affinity: affinity,
                SharedPerkId: perk,
                VehicleMountKey: mount,
                VehicleSeatIndex: seatIndex,
                SeatRole: seatRole,
                Specialty: specialty));
        }
        return list;
    }

    private static JsonArray WriteStrings(IReadOnlyList<string> values)
    {
        var arr = new JsonArray();
        for (var i = 0; i < values.Count; i++)
            arr.Add(values[i]);
        return arr;
    }

    private static List<string> ReadStrings(JsonArray? array)
    {
        if (array is null) return new List<string>();
        var result = new List<string>(array.Count);
        foreach (var node in array)
        {
            if (node?.GetValue<string>() is { Length: > 0 } text)
                result.Add(text);
        }
        return result;
    }

    private static string RequiredText(JsonNode? node, string field)
    {
        var text = node?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException($"squad field '{field}' is missing");
        return text;
    }

    private static float FiniteFloat(JsonNode? node)
    {
        var value = node?.GetValue<float>() ?? throw new FormatException("squad coordinate is missing");
        if (!float.IsFinite(value)) throw new FormatException("squad coordinate is not finite");
        return value;
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static T ParseEnum<T>(JsonNode? node, T fallback) where T : struct, Enum
    {
        if (node is null) return fallback;
        var text = node.GetValue<string>();
        return Enum.TryParse<T>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : fallback;
    }
}
