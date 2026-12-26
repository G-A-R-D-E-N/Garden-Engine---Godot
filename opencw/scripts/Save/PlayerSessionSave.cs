using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Vats;

namespace OpenCommonwealth;

internal readonly record struct PlayerViewState(bool Sneaking, bool ThirdPerson, bool Light);

internal readonly record struct PlayerSessionState(PlayerViewState? View, string? TrackedQuest, long SpawnCounter, VatsCritMeterState Crit = default, bool SurvivalOptedOut = false);

internal static class PlayerSessionSave
{
    public const string SectionName = "player.session.json";
    private const int Version = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(PlayerSessionState state)
    {
        var root = new JsonObject { ["version"] = Version, ["spawnCounter"] = state.SpawnCounter, ["critBanked"] = state.Crit.BankedCrits, ["critCharge"] = state.Crit.ChargeIntoNext, ["critThreshold"] = state.Crit.Threshold, ["critMax"] = state.Crit.MaxBanked };
        if (state.View is { } view)
        {
            root["sneaking"] = view.Sneaking;
            root["thirdPerson"] = view.ThirdPerson;
            root["light"] = view.Light;
        }
        if (state.TrackedQuest is { } quest) root["trackedQuest"] = quest;
        if (state.SurvivalOptedOut) root["survivalOptedOut"] = true;
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static PlayerSessionState? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player session state is not an object");
            if (root["version"]?.GetValue<int>() != Version) throw new FormatException("player session state has an unknown version");
            PlayerViewState? view = root.ContainsKey("sneaking")
                ? new PlayerViewState(Flag(root, "sneaking"), Flag(root, "thirdPerson"), Flag(root, "light"))
                : null;
            var crit = new VatsCritMeterState(root["critBanked"]?.GetValue<int>() ?? 0, root["critCharge"]?.GetValue<double>() ?? 0,
                root["critThreshold"]?.GetValue<double>() ?? 0, root["critMax"]?.GetValue<int>() ?? 0);
            if (crit.MaxBanked is < 0 or > VatsCritMeter.AbsoluteMaxBanked || (crit.MaxBanked > 0 && !Holds(crit)))
                throw new FormatException("player session state has an invalid crit meter");
            var survivalOptedOut = root["survivalOptedOut"]?.GetValue<bool>() ?? false;
            return new PlayerSessionState(view, root["trackedQuest"]?.GetValue<string>(), root["spawnCounter"]?.GetValue<long>() ?? 0, crit, survivalOptedOut);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("player session state is malformed", ex);
        }
    }

    // Only what the meter itself can write: a full bank carries no charge. Saves with no settings are not checked.
    private static bool Holds(VatsCritMeterState crit) =>
        crit.Threshold > 0 && crit.BankedCrits >= 0 && crit.BankedCrits <= crit.MaxBanked && crit.ChargeIntoNext >= 0
        && (crit.BankedCrits < crit.MaxBanked ? crit.ChargeIntoNext < crit.Threshold : crit.ChargeIntoNext == 0);

    private static bool Flag(JsonObject root, string name) =>
        root[name]?.GetValue<bool>() ?? throw new FormatException($"player session state {name} is missing");
}
