namespace OpenCommonwealth.Services.Combat;

public static class NpcGroupAlertRules
{
    public const float DefaultCallForHelpRadiusMeters = 28f;

    public static bool Joins(int assistance, bool allyOfSource, bool friendOfSource, bool allyOrFriendOfTarget, bool inSight) =>
        inSight && !allyOrFriendOfTarget && (allyOfSource && assistance >= 1 || friendOfSource && assistance >= 2);

    public static bool Joins(int assistance, bool allyOfSource, bool friendOfSource, bool allyOrFriendOfTarget, bool inSight, bool withinHearingRadius) =>
        (inSight || withinHearingRadius) && !allyOrFriendOfTarget && (allyOfSource && assistance >= 1 || friendOfSource && assistance >= 2);
}
