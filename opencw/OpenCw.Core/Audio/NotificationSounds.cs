namespace OpenCommonwealth.Services.Audio;

public static class NotificationSounds
{
    public const string DiscoverLocation = "UIDiscoverLocation";
    public const string QuestNew = "UIQuestNew";
    public const string QuestUpdate = "UIQuestUpdate";
    public const string QuestComplete = "UIQuestComplete";

    public static string Discovery(int markerType) => markerType switch
    {
        0 or 6 or 14 => "MUSDiscoveryDungeon",
        1 or 2 => "MUSDiscoveryCity",
        10 or 13 or 29 or 49 or (>= 66 and <= 80) => "MUSDiscoveryTown",
        12 => "MUSDiscoveryTownSanctuaryReturn",
        16 or 50 or 59 => "MUSDiscoveryBrotherhood",
        34 or 48 => "MUSDiscoveryInstitute",
        53 or 57 => "MUSDiscoveryMinutemen",
        60 => "MUSDiscoveryRailroad",
        _ => "MUSDiscoveryGeneric",
    };

    public static string Completed(int questType) => questType switch
    {
        1 => "MUSQuestCompleteMainQuest",
        2 => "MUSQuestCompleteBrotherhood",
        3 => "MUSQuestCompleteInstitute",
        4 => "MUSQuestCompleteMinutemen",
        5 => "MUSQuestCompleteRailroad",
        _ => QuestComplete,
    };
}
