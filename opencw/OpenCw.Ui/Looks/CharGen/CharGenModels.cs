using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;


namespace OpenCommonwealth.Services.Ui.Looks;

public static class SpecialAllocationFactory
{
    public const int TotalPoints = 28;
    public const int BasePerStat = 1;
    public const int MaxPerStat = 10;

    public static readonly IReadOnlyList<StatDef> Stats = new StatDef[]
    {
        new("Strength", "Strength", BasePerStat, MaxPerStat, 1, "Raw physical power. Affects carry weight and melee damage."),
        new("Perception", "Perception", BasePerStat, MaxPerStat, 1, "Environmental awareness. Affects weapon accuracy in V.A.T.S."),
        new("Endurance", "Endurance", BasePerStat, MaxPerStat, 1, "Overall physical fitness. Affects total Health and sprinting drain."),
        new("Charisma", "Charisma", BasePerStat, MaxPerStat, 1, "Ability to charm and convince others. Affects persuasion and barter prices."),
        new("Intelligence", "Intelligence", BasePerStat, MaxPerStat, 1, "Overall mental acuity. Affects Experience Points earned."),
        new("Agility", "Agility", BasePerStat, MaxPerStat, 1, "Finesse and reflexes. Affects Action Points in V.A.T.S. and stealth."),
        new("Luck", "Luck", BasePerStat, MaxPerStat, 1, "Measure of general good fortune. Affects Critical Hit recharge rate."),
    };

    public static readonly IReadOnlyDictionary<string, string> CanonicalFormKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Strength"] = "0002C2:Fallout4.esm",
        ["Perception"] = "0002C3:Fallout4.esm",
        ["Endurance"] = "0002C4:Fallout4.esm",
        ["Charisma"] = "0002C5:Fallout4.esm",
        ["Intelligence"] = "0002C6:Fallout4.esm",
        ["Agility"] = "0002C7:Fallout4.esm",
        ["Luck"] = "0002C8:Fallout4.esm",
        /* Constraint: engine-made actor values with no ESM record; ids from the xEdit F4SE hardcoded form dump. */
        ["Aggression"] = "0002BC:Fallout4.esm",
        ["Confidence"] = "0002BD:Fallout4.esm",
        ["Assistance"] = "0002C1:Fallout4.esm",
    };

    public static readonly IReadOnlyList<StatPreset> Presets = new StatPreset[]
    {
        new("Balanced", new Dictionary<string, int>
        {
            ["Strength"] = 4, ["Perception"] = 4, ["Endurance"] = 4, ["Charisma"] = 4,
            ["Intelligence"] = 4, ["Agility"] = 4, ["Luck"] = 4,
        }),
        new("Soldier", new Dictionary<string, int>
        {
            ["Strength"] = 6, ["Perception"] = 5, ["Endurance"] = 5, ["Charisma"] = 3,
            ["Intelligence"] = 3, ["Agility"] = 4, ["Luck"] = 2,
        }),
        new("Scientist", new Dictionary<string, int>
        {
            ["Strength"] = 2, ["Perception"] = 5, ["Endurance"] = 3, ["Charisma"] = 4,
            ["Intelligence"] = 8, ["Agility"] = 3, ["Luck"] = 3,
        }),
    };

    public static string FormKeyFor(string statId) =>
        CanonicalFormKeys.TryGetValue(statId, out var key) ? key : statId;

    public static string FormKeyFor(IRecordReader? records, string statId) =>
        records?.FindEditorId(statId, "AVIF") ?? FormKeyFor(statId);

    public static int PointTotal(IRecordReader? records) =>
        records is not null && GmstSettings.Int(records, "uSPECIALPoints") is { } total
        && total >= Stats.Count * BasePerStat && total <= Stats.Count * MaxPerStat ? total : TotalPoints;

    public static StatAllocationModel CreateModel(IRecordReader? records = null)
    {
        var total = PointTotal(records);
        return new(Stats.Select(stat => records?.Description(FormKeyFor(records, stat.Id)) is { Length: > 0 } text ? stat with { Description = text } : stat).ToArray(),
            total - Stats.Count * BasePerStat, requireAllSpent: true, Presets.Where(preset => preset.Values.Values.Sum() <= total).ToArray());
    }

    public static StatAllocationController CreateController(StatAllocationModel model, string? initialName = null) =>
        new(
            model,
            sheet: null,
            title: "Vault-Tec Registration Form",
            introduction: string.Create(CultureInfo.InvariantCulture, $"Allocate your S.P.E.C.I.A.L. attributes ({model.Pool + Stats.Count * BasePerStat} total points)."),
            name: new CharacterNameModel(string.IsNullOrWhiteSpace(initialName) ? CharGenDefaults.FallbackName : initialName, CharacterNameRules.Special));
}
