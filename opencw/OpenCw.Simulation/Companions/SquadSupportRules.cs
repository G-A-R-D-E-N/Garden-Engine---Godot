using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Specialty modifiers and post-combat support planners: behind-camera catch-up teleporting
/// and automatic teammate-to-teammate medical sharing.
/// </summary>
public static class SquadSupportRules
{
    public const float DefaultCatchUpDistanceMeters = 55f;
    public const float CatchUpBehindMeters = 3.2f;

    public static readonly IReadOnlyDictionary<SquadSpecialty, string> SpecialtyBadges =
        new Dictionary<SquadSpecialty, string>
        {
            [SquadSpecialty.Balanced] = "",
            [SquadSpecialty.Pointman] = "PTM",
            [SquadSpecialty.Overwatch] = "OWT",
            [SquadSpecialty.Medic] = "MED",
            [SquadSpecialty.Scout] = "SCT",
            [SquadSpecialty.PackMule] = "MUL",
        };

    public static readonly IReadOnlyDictionary<SquadSandboxActivity, string> SandboxStatusLabels =
        new Dictionary<SquadSandboxActivity, string>
        {
            [SquadSandboxActivity.Sit] = "REST",
            [SquadSandboxActivity.Workbench] = "WORK",
            [SquadSandboxActivity.Lean] = "WATCH",
            [SquadSandboxActivity.Rest] = "CAMP",
            [SquadSandboxActivity.IdleMarker] = "IDLE",
            [SquadSandboxActivity.Patrol] = "PATROL",
            [SquadSandboxActivity.DogSniff] = "SNIFF",
        };

    public static SquadSpecialty NextSpecialty(SquadSpecialty current)
    {
        var values = (int)current + 1;
        return values > (int)SquadSpecialty.PackMule ? SquadSpecialty.Balanced : (SquadSpecialty)values;
    }

    public static float SpacingScaleFor(SquadSpecialty specialty)
    {
        if (specialty == SquadSpecialty.Pointman) return 0.75f;
        if (specialty == SquadSpecialty.Overwatch) return 1.45f;
        if (specialty == SquadSpecialty.Scout) return 1.25f;
        return 1.0f;
    }

    public static bool ShouldCatchUpTeleport(
        SquadMemberEntry member,
        Vector3 memberPosition,
        Vector3 playerPosition,
        SquadConfig config)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(config);
        if (!config.Enabled || !config.CatchUpTeleportEnabled) return false;
        if (member.Order is SquadTacticalOrder.Hold or SquadTacticalOrder.Move or SquadTacticalOrder.Flank) return false;

        var t = member.Telemetry ?? SquadMemberTelemetry.Empty;
        if (t.IsDowned || t.InVehicle || t.InCombat || !string.IsNullOrEmpty(member.VehicleMountKey)) return false;

        var threshold = float.IsFinite(config.CatchUpDistanceMeters) && config.CatchUpDistanceMeters >= 20f
            ? config.CatchUpDistanceMeters
            : DefaultCatchUpDistanceMeters;
        return Vector3.DistanceSquared(memberPosition, playerPosition) > threshold * threshold;
    }

    public static Vector3 CatchUpSpawnPosition(
        Vector3 playerPosition,
        float playerYawRadians,
        int slotIndex)
    {
        var forward = SquadDoorwayYield.HorizontalForward(playerYawRadians);
        var right = new Vector3(-forward.Z, 0f, forward.X);
        var side = (slotIndex % 2 == 0) ? 1f : -1f;
        var row = (slotIndex / 2) + 1;
        return playerPosition - forward * (CatchUpBehindMeters + (row - 1) * 1.4f) + right * (side * (0.9f + (row - 1) * 0.45f));
    }

    /// <summary>
    /// Plans ally-to-ally stimpak/repair-kit transfers after combat ends so Medics and stocked
    /// teammates keep the squad topped up without player micromanagement.
    /// </summary>
    public static IReadOnlyList<SquadTransferOp> PlanAutoShareMedical(
        IReadOnlyList<SquadMemberEntry> members,
        string? stimpakKey,
        string? repairKitKey,
        bool squadInCombat,
        bool autoShareEnabled)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (!autoShareEnabled || squadInCombat || members.Count < 2)
            return Array.Empty<SquadTransferOp>();

        var ops = new List<SquadTransferOp>();
        var stimCounts = new Dictionary<string, int>(members.Count, StringComparer.OrdinalIgnoreCase);
        var kitCounts = new Dictionary<string, int>(members.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var t = m.Telemetry ?? SquadMemberTelemetry.Empty;
            stimCounts[m.RefKey] = t.StimpakCount;
            kitCounts[m.RefKey] = t.RepairKitCount;
        }

        for (var i = 0; i < members.Count; i++)
        {
            var needy = members[i];
            var t = needy.Telemetry ?? SquadMemberTelemetry.Empty;
            var needsKit = t.NeedsRepairKit;
            var itemKey = needsKit ? repairKitKey : stimpakKey;
            if (string.IsNullOrWhiteSpace(itemKey)) continue;
            var counts = needsKit ? kitCounts : stimCounts;
            if (counts[needy.RefKey] > 0) continue;

            string? bestDonor = null;
            var bestScore = int.MinValue;
            for (var j = 0; j < members.Count; j++)
            {
                var donor = members[j];
                if (string.Equals(donor.RefKey, needy.RefKey, StringComparison.OrdinalIgnoreCase)) continue;
                var donorStock = counts[donor.RefKey];
                if (donorStock < 2) continue;
                var score = donorStock + (donor.Specialty == SquadSpecialty.Medic ? 10 : 0);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestDonor = donor.RefKey;
                }
            }
            if (bestDonor is null) continue;
            counts[bestDonor]--;
            counts[needy.RefKey]++;
            ops.Add(new SquadTransferOp(bestDonor, needy.RefKey, itemKey, 1, "Squad medical share"));
        }
        return ops;
    }
}
