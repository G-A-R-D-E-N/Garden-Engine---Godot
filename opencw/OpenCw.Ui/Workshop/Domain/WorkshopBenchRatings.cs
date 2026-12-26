namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;

public static class WorkshopBenchRatings
{
    public const string HappinessTargetAvEditorId = "WorkshopRatingHappinessTarget";

    private static readonly (SettlementStat Stat, string EditorId)[] Stats =
    [
        (SettlementStat.People, SettlementResourceFacts.PopulationAvEditorId),
        (SettlementStat.Food, SettlementResourceFacts.FoodAvEditorId),
        (SettlementStat.Water, SettlementResourceFacts.WaterAvEditorId),
        (SettlementStat.Power, SettlementResourceFacts.PowerAvEditorId),
        (SettlementStat.Defense, SettlementResourceFacts.SafetyAvEditorId),
        (SettlementStat.Beds, SettlementResourceFacts.BedAvEditorId),
        (SettlementStat.Happiness, SettlementResourceFacts.HappinessAvEditorId),
    ];

    public static WorkshopSettlement? Over(WorkshopSettlement? counted, Func<string, double?> benchValue, int sharedFood = 0, int sharedWater = 0)
    {
        var values = counted is null ? new Dictionary<SettlementStat, int>() : new Dictionary<SettlementStat, int>(counted.Values);
        var written = new HashSet<SettlementStat>();
        foreach (var (stat, editorId) in Stats)
            if (benchValue(editorId) is { } value && double.IsFinite(value))
            {
                values[stat] = (int)Math.Round(value);
                written.Add(stat);
            }
        if (written.Count == 0) return counted;
        var alerts = counted is null ? new HashSet<SettlementStat>() : new HashSet<SettlementStat>(counted.Alerts);
        if (values.TryGetValue(SettlementStat.People, out var people))
            foreach (var stat in new[] { SettlementStat.Food, SettlementStat.Water, SettlementStat.Beds })
                if (written.Contains(stat))
                {
                    var available = values[stat] + stat switch
                    {
                        SettlementStat.Food => Math.Max(0, sharedFood),
                        SettlementStat.Water => Math.Max(0, sharedWater),
                        _ => 0,
                    };
                    if (people > 0 && available < people) alerts.Add(stat);
                    else alerts.Remove(stat);
                }
        var trend = written.Contains(SettlementStat.Happiness) && benchValue(HappinessTargetAvEditorId) is { } target
            ? Math.Sign((int)Math.Round(target) - values[SettlementStat.Happiness])
            : counted?.HappinessTrend ?? 0;
        return (counted ?? new WorkshopSettlement()) with { Values = values, Alerts = alerts, HappinessTrend = trend, ReadoutVisible = true };
    }
}
}
